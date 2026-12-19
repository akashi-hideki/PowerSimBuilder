#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PowerSimBuilder
{
    /// <summary>
    /// Standalone, vendor-extensible MCU pack metadata and chip clock/timer profile model.
    /// Silicon vendors or users can drop &lt;pack&gt;.json files into %APPDATA%\PowerSimBuilder\mcu_vendors
    /// or &lt;project&gt;\mcu_vendors (e.g. Renesas RA/RZ, GD32, AT32, etc.) without rebuilding PowerSimBuilder.
    /// </summary>
    public sealed class McuChipProfile
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("display_name")]
        public string DisplayName { get; set; } = "";

        [JsonPropertyName("family")]
        public string Family { get; set; } = "";

        [JsonPropertyName("clock_hz")]
        public double ClockHz { get; set; } = 72_000_000.0;

        [JsonPropertyName("default_prescaler")]
        public int DefaultPrescaler { get; set; } = 72;

        [JsonPropertyName("allowed_prescalers")]
        public List<int> AllowedPrescalers { get; set; } = new List<int>();

        [JsonPropertyName("count_modes")]
        public List<string> CountModes { get; set; } = new List<string> { "up", "up_down" };

        [JsonPropertyName("default_top_ticks")]
        public int DefaultTopTicks { get; set; } = 1000;

        [JsonPropertyName("default_tgr_ticks")]
        public int DefaultTgrTicks { get; set; } = 500;

        [JsonPropertyName("adc_bits_options")]
        public List<int> AdcBitsOptions { get; set; } = new List<int> { 10, 12 };

        [JsonPropertyName("default_adc_period_ms")]
        public double DefaultAdcPeriodMs { get; set; } = 1.0;

        [JsonPropertyName("timer_label")]
        public string TimerLabel { get; set; } = "TIM (PSC / ARR / CCR)";

        [JsonPropertyName("ext_irq_label")]
        public string ExtIrqLabel { get; set; } = "EXTI";

        [JsonPropertyName("hal_hint")]
        public string HalHint { get; set; } = "";

        [JsonIgnore]
        public string Vendor { get; set; } = "";

        [JsonIgnore]
        public string PackId { get; set; } = "";

        [JsonIgnore]
        public string SourcePath { get; set; } = "";
    }

    public sealed class McuVendorPack
    {
        [JsonPropertyName("schema_version")]
        public int SchemaVersion { get; set; } = 1;

        [JsonPropertyName("pack_id")]
        public string PackId { get; set; } = "";

        [JsonPropertyName("vendor")]
        public string Vendor { get; set; } = "";

        [JsonPropertyName("pack_version")]
        public string PackVersion { get; set; } = "1.0.0";

        [JsonPropertyName("description")]
        public string Description { get; set; } = "";

        [JsonPropertyName("homepage")]
        public string Homepage { get; set; } = "";

        [JsonPropertyName("ai_hal_hints")]
        public List<string> AiHalHints { get; set; } = new List<string>();

        [JsonPropertyName("profiles")]
        public List<McuChipProfile> Profiles { get; set; } = new List<McuChipProfile>();

        [JsonIgnore]
        public string SourcePath { get; set; } = "";
    }

    public sealed class VendorPackImportResult
    {
        public bool Ok { get; set; }
        public int PacksInstalled { get; set; }
        public int CustomComponentsInstalled { get; set; }
        public List<string> InstalledPackIds { get; } = new List<string>();
        public List<string> InstalledComponentNames { get; } = new List<string>();
        public string ErrorMessage { get; set; } = "";
    }

    public static class McuVendorPackLoader
    {
        private static readonly Regex SafeIdRegex = new Regex(@"^[A-Za-z_][A-Za-z0-9_-]*$", RegexOptions.Compiled);
        private static readonly Regex SafePythonIdentRegex = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            WriteIndented = true,
        };

        public static string ResolveEffectiveVendorsRoot(string? explicitRoot = null)
        {
            if (!string.IsNullOrWhiteSpace(explicitRoot)) return explicitRoot!;
            var env = Environment.GetEnvironmentVariable("PSB_MCU_VENDORS_DIR");
            if (!string.IsNullOrWhiteSpace(env)) return env;
            return string.IsNullOrWhiteSpace(AppSettings.McuVendorsRoot)
                ? AppSettings.DefaultMcuVendorsRoot
                : AppSettings.McuVendorsRoot;
        }

        public static List<string> GetSearchDirectories(string projectDir, string? sharedVendorsRoot = null)
        {
            var dirs = new List<string>();

            // 1) Built-in Resources/mcu_vendors next to executable or repo root
            var appVendors = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "mcu_vendors");
            if (Directory.Exists(appVendors)) dirs.Add(appVendors);

            var cur = Directory.GetCurrentDirectory();
            var repoVendors = Path.Combine(cur, "Resources", "mcu_vendors");
            if (Directory.Exists(repoVendors) && !dirs.Contains(repoVendors, StringComparer.OrdinalIgnoreCase))
                dirs.Add(repoVendors);

            // Walk up from BaseDirectory to support dotnet test bin/Release/...
            var walk = AppDomain.CurrentDomain.BaseDirectory;
            while (!string.IsNullOrEmpty(walk))
            {
                var candidate = Path.Combine(walk, "Resources", "mcu_vendors");
                if (Directory.Exists(candidate) && !dirs.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                {
                    dirs.Add(candidate);
                    break;
                }
                var parent = Path.GetDirectoryName(walk);
                if (parent == walk) break;
                walk = parent ?? "";
            }

            // 2) User / Manufacturer shared directory (%APPDATA%\PowerSimBuilder\mcu_vendors or explicit)
            var shared = ResolveEffectiveVendorsRoot(sharedVendorsRoot);
            if (!string.IsNullOrWhiteSpace(shared) && Directory.Exists(shared) && !dirs.Contains(shared, StringComparer.OrdinalIgnoreCase))
                dirs.Add(shared);

            // 3) Project-local mcu_vendors directory
            if (!string.IsNullOrWhiteSpace(projectDir))
            {
                var projVendors = Path.Combine(projectDir, "mcu_vendors");
                if (Directory.Exists(projVendors) && !dirs.Contains(projVendors, StringComparer.OrdinalIgnoreCase))
                    dirs.Add(projVendors);
            }

            return dirs;
        }

        public static List<McuVendorPack> LoadAllPacks(string projectDir, string? sharedVendorsRoot = null)
        {
            var byPackId = new Dictionary<string, McuVendorPack>(StringComparer.OrdinalIgnoreCase);

            foreach (var dir in GetSearchDirectories(projectDir, sharedVendorsRoot))
            {
                string[] files;
                try
                {
                    files = Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly)
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }
                catch
                {
                    continue;
                }

                foreach (var file in files)
                {
                    var pack = TryParsePackFile(file);
                    if (pack == null || pack.Profiles.Count == 0) continue;
                    string key = !string.IsNullOrWhiteSpace(pack.PackId)
                        ? pack.PackId
                        : Path.GetFileNameWithoutExtension(file);
                    byPackId[key] = pack;
                }
            }

            if (byPackId.Count == 0)
            {
                var fallback = CreateBuiltInArmFallbackPack();
                byPackId[fallback.PackId] = fallback;
            }

            return byPackId.Values.ToList();
        }

        public static List<McuChipProfile> GetAllProfiles(IEnumerable<McuVendorPack> packs)
        {
            var list = new List<McuChipProfile>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pack in packs)
            {
                if (pack?.Profiles == null) continue;
                foreach (var p in pack.Profiles)
                {
                    if (p == null) continue;
                    p.Vendor = string.IsNullOrWhiteSpace(p.Vendor) ? pack.Vendor : p.Vendor;
                    p.PackId = string.IsNullOrWhiteSpace(p.PackId) ? pack.PackId : p.PackId;
                    p.SourcePath = string.IsNullOrWhiteSpace(p.SourcePath) ? pack.SourcePath : p.SourcePath;
                    if (string.IsNullOrWhiteSpace(p.HalHint) && pack.AiHalHints.Count > 0)
                        p.HalHint = string.Join(", ", pack.AiHalHints);

                    string pid = string.IsNullOrWhiteSpace(p.Id) ? p.DisplayName : p.Id;
                    if (seenIds.Add(pid))
                        list.Add(p);
                }
            }
            return list;
        }

        public static McuVendorPack? TryParsePackFile(string filePath)
        {
            try
            {
                var json = File.ReadAllText(filePath, Encoding.UTF8);
                return TryParsePackJson(json, filePath);
            }
            catch
            {
                return null;
            }
        }

        public static McuVendorPack? TryParsePackJson(string json, string sourcePath = "")
        {
            try
            {
                var pack = JsonSerializer.Deserialize<McuVendorPack>(json, JsonOpts);
                if (pack == null || pack.Profiles == null || pack.Profiles.Count == 0)
                    return null;

                pack.SourcePath = sourcePath;
                if (string.IsNullOrWhiteSpace(pack.PackId) && !string.IsNullOrWhiteSpace(sourcePath))
                    pack.PackId = Path.GetFileNameWithoutExtension(sourcePath);

                foreach (var p in pack.Profiles)
                {
                    p.Vendor = pack.Vendor;
                    p.PackId = pack.PackId;
                    p.SourcePath = sourcePath;
                    if (string.IsNullOrWhiteSpace(p.DisplayName))
                        p.DisplayName = string.IsNullOrWhiteSpace(p.Family) ? p.Id : $"{p.Family} ({p.ClockHz / 1e6:0.#} MHz)";
                    if (p.ClockHz <= 0) p.ClockHz = 72_000_000.0;
                    if (p.DefaultPrescaler < 1) p.DefaultPrescaler = 1;
                    if (p.DefaultTopTicks < 1) p.DefaultTopTicks = 1000;
                    if (p.CountModes == null || p.CountModes.Count == 0)
                        p.CountModes = new List<string> { "up", "up_down" };
                    if (p.AdcBitsOptions == null || p.AdcBitsOptions.Count == 0)
                        p.AdcBitsOptions = new List<int> { 10, 12 };
                }

                return pack;
            }
            catch
            {
                return null;
            }
        }

        public static VendorPackImportResult ImportVendorPack(
            string sourceFilePath,
            string targetVendorsDir,
            string? targetUserComponentsDir = null,
            bool overwrite = true)
        {
            var res = new VendorPackImportResult();
            if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            {
                res.ErrorMessage = "Source file does not exist.";
                return res;
            }
            if (string.IsNullOrWhiteSpace(targetVendorsDir))
            {
                res.ErrorMessage = "Target vendors directory is required.";
                return res;
            }

            Directory.CreateDirectory(targetVendorsDir);
            string ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();

            if (ext == ".json")
            {
                var pack = TryParsePackFile(sourceFilePath);
                if (pack == null)
                {
                    res.ErrorMessage = "Invalid MCU Vendor Pack JSON (missing 'profiles' list).";
                    return res;
                }
                string safeId = SanitizePackFileStem(pack.PackId, Path.GetFileNameWithoutExtension(sourceFilePath));
                string destPath = Path.Combine(targetVendorsDir, safeId + ".json");
                if (File.Exists(destPath) && !overwrite)
                {
                    res.ErrorMessage = $"Vendor pack '{safeId}' already exists.";
                    return res;
                }
                File.Copy(sourceFilePath, destPath, overwrite: true);
                res.Ok = true;
                res.PacksInstalled = 1;
                res.InstalledPackIds.Add(safeId);
                return res;
            }

            if (ext == ".zip")
            {
                try
                {
                    using var archive = ZipFile.OpenRead(sourceFilePath);
                    string? fullUcRoot = !string.IsNullOrWhiteSpace(targetUserComponentsDir)
                        ? Path.GetFullPath(targetUserComponentsDir!)
                        : null;

                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
                        var norm = entry.FullName.Replace('\\', '/').TrimStart('/');
                        if (norm.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(norm))
                            continue;

                        // Case A: vendor pack JSON (at zip root or under mcu_vendors/)
                        if (norm.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                            (!norm.Contains('/') || norm.StartsWith("mcu_vendors/", StringComparison.OrdinalIgnoreCase)))
                        {
                            using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
                            var json = sr.ReadToEnd();
                            var pack = TryParsePackJson(json, norm);
                            if (pack == null) continue;

                            string safeId = SanitizePackFileStem(pack.PackId, Path.GetFileNameWithoutExtension(norm));
                            string destPath = Path.Combine(targetVendorsDir, safeId + ".json");
                            if (File.Exists(destPath) && !overwrite) continue;
                            File.WriteAllText(destPath, json, new UTF8Encoding(false));
                            res.PacksInstalled++;
                            res.InstalledPackIds.Add(safeId);
                        }
                        // Case B: vendor custom Python component(s) under user_components/<CompName>/...
                        else if (fullUcRoot != null && norm.StartsWith("user_components/", StringComparison.OrdinalIgnoreCase))
                        {
                            var rel = norm.Substring("user_components/".Length);
                            var parts = rel.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length < 2) continue;
                            string compName = parts[0];
                            if (!SafePythonIdentRegex.IsMatch(compName)) continue;

                            string destFile = Path.GetFullPath(Path.Combine(fullUcRoot, compName, parts[parts.Length - 1]));
                            if (parts.Length > 2)
                                destFile = Path.GetFullPath(Path.Combine(new[] { fullUcRoot }.Concat(parts).ToArray()));

                            if (!destFile.StartsWith(fullUcRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                                continue;

                            if (File.Exists(destFile) && !overwrite) continue;
                            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
                            using (var inStream = entry.Open())
                            using (var outStream = File.Create(destFile))
                            {
                                inStream.CopyTo(outStream);
                            }

                            if (!res.InstalledComponentNames.Contains(compName, StringComparer.Ordinal))
                            {
                                res.InstalledComponentNames.Add(compName);
                                res.CustomComponentsInstalled++;
                            }
                        }
                    }

                    res.Ok = res.PacksInstalled > 0 || res.CustomComponentsInstalled > 0;
                    if (!res.Ok)
                        res.ErrorMessage = "No valid vendor pack .json or user_components/* found in ZIP.";
                    return res;
                }
                catch (Exception ex)
                {
                    res.ErrorMessage = "ZIP import failed: " + ex.Message;
                    return res;
                }
            }

            res.ErrorMessage = $"Unsupported vendor pack format '{ext}'. Expected .json or .zip.";
            return res;
        }

        public static string BuildTemplatePackJson(
            string packId = "renesas_ra_rz_template",
            string vendorName = "Silicon Vendor (e.g. Renesas RA / RZ)")
        {
            var pack = new McuVendorPack
            {
                SchemaVersion = 1,
                PackId = string.IsNullOrWhiteSpace(packId) ? "vendor_mcu_pack" : packId,
                Vendor = string.IsNullOrWhiteSpace(vendorName) ? "Silicon Vendor" : vendorName,
                PackVersion = "1.0.0",
                Description = "Standalone vendor MCU pack template. Add chip profiles and drop into %APPDATA%/PowerSimBuilder/mcu_vendors or import via GUI.",
                AiHalHints = new List<string>
                {
                    "Vendor FSP / HAL (e.g. Renesas FSP R_GPT_*, R_ADC_*, R_ICU_*)",
                },
                Profiles = new List<McuChipProfile>
                {
                    new McuChipProfile
                    {
                        Id = "ra6m5_gpt_100mhz",
                        DisplayName = "Example RA6M5 GPT (PCLKD=100 MHz, PSC=100)",
                        Family = "RA6M5",
                        ClockHz = 100_000_000.0,
                        DefaultPrescaler = 100,
                        AllowedPrescalers = new List<int> { 1, 2, 4, 8, 16, 32, 64, 100, 128, 256, 512, 1024 },
                        CountModes = new List<string> { "up", "up_down" },
                        DefaultTopTicks = 1000,
                        DefaultTgrTicks = 500,
                        AdcBitsOptions = new List<int> { 12 },
                        DefaultAdcPeriodMs = 1.0,
                        TimerLabel = "GPT32 (GTPR / GTCCR)",
                        ExtIrqLabel = "ICU IRQ",
                        HalHint = "Renesas FSP r_gpt / r_adc / r_icu",
                    },
                    new McuChipProfile
                    {
                        Id = "rzt2m_mtu3_gpt_200mhz",
                        DisplayName = "Example RZ/T2M GPT/MTU3 (200 MHz, PSC=200)",
                        Family = "RZ/T2M",
                        ClockHz = 200_000_000.0,
                        DefaultPrescaler = 200,
                        AllowedPrescalers = new List<int>(),
                        CountModes = new List<string> { "up", "up_down" },
                        DefaultTopTicks = 1000,
                        DefaultTgrTicks = 500,
                        AdcBitsOptions = new List<int> { 12 },
                        DefaultAdcPeriodMs = 0.5,
                        TimerLabel = "GPT / MTU3",
                        ExtIrqLabel = "ICU IRQ",
                        HalHint = "Renesas RZ FSP r_gpt / r_mtu3",
                    }
                }
            };
            return JsonSerializer.Serialize(pack, JsonOpts);
        }

        private static string SanitizePackFileStem(string? packId, string? fallbackStem)
        {
            string raw = !string.IsNullOrWhiteSpace(packId) ? packId! : (fallbackStem ?? "vendor_pack");
            var clean = Regex.Replace(raw.Trim(), @"[^A-Za-z0-9_-]", "_");
            if (clean.Length == 0 || (!char.IsLetter(clean[0]) && clean[0] != '_'))
                clean = "pack_" + clean;
            return SafeIdRegex.IsMatch(clean) ? clean : "vendor_pack";
        }

        private static McuVendorPack CreateBuiltInArmFallbackPack()
        {
            return new McuVendorPack
            {
                PackId = "arm_cortex_m_popular",
                Vendor = "STM32 / GD32 / AT32 / APM32 (ARM Cortex-M)",
                PackVersion = "1.0.0",
                AiHalHints = new List<string>
                {
                    "STM32Cube HAL (HAL_TIM_*)",
                    "GigaDevice GD32 StdPeriph (timer_*)",
                    "Artery AT32 (tmr_*)",
                },
                Profiles = new List<McuChipProfile>
                {
                    new McuChipProfile
                    {
                        Id = "stm32f1_gd32f1_72mhz",
                        DisplayName = "STM32F1 / GD32F1 / APM32F1 (72 MHz, PSC=72)",
                        Family = "STM32F1 / GD32F1 / APM32F1",
                        ClockHz = 72_000_000.0,
                        DefaultPrescaler = 72,
                        TimerLabel = "TIM (PSC / ARR / CCR)",
                        ExtIrqLabel = "EXTI",
                        HalHint = "STM32F1 HAL / GD32F10x timer_* / APM32F1 TMR",
                    },
                    new McuChipProfile
                    {
                        Id = "gd32f303_120mhz",
                        DisplayName = "GD32F303 (120 MHz, PSC=120)",
                        Family = "GD32F3",
                        ClockHz = 120_000_000.0,
                        DefaultPrescaler = 120,
                        TimerLabel = "TIMER (PSC / CAR / CHxCV)",
                        ExtIrqLabel = "EXTI",
                        HalHint = "GD32F30x StdPeriph (timer_init)",
                    },
                    new McuChipProfile
                    {
                        Id = "at32f403a_gd32f470_240mhz",
                        DisplayName = "AT32F403A / GD32F470 (240 MHz, PSC=240)",
                        Family = "AT32F4 / GD32F4",
                        ClockHz = 240_000_000.0,
                        DefaultPrescaler = 240,
                        TimerLabel = "TMR / TIMER (DIV / PR / CxDT)",
                        ExtIrqLabel = "EXINT / EXTI",
                        HalHint = "Artery AT32F403A tmr_* / GigaDevice GD32F4xx timer_*",
                    }
                }
            };
        }
    }
}
