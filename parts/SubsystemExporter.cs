// parts/SubsystemExporter.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerSimBuilder
{
    /// <summary>
    /// Wrapper around tools/export_subsystem.py
    /// Input : .psbproj (zip archive; project.json inside)
    /// Output: subsystem.py + subsystem.yaml + demo_main.py in outputDir
    /// </summary>
    public static class SubsystemExporter
    {
        private static string ResolveExporterPath()
        {
            // 1) published layout: <app>/tools/export_subsystem.py
            var baseDir = AppContext.BaseDirectory;
            var p1 = Path.Combine(baseDir, "tools", "export_subsystem.py");
            if (File.Exists(p1)) return p1;

            // 2) dev tree: walk up (bin/Debug/netXX -> repo root)
            var dir = new DirectoryInfo(baseDir);
            while (dir != null)
            {
                var c = Path.Combine(dir.FullName, "tools", "export_subsystem.py");
                if (File.Exists(c)) return c;
                dir = dir.Parent;
            }
            throw new FileNotFoundException(
                "tools/export_subsystem.py not found (searched from " + baseDir + ")");
        }

        public static ExportResult Export(
            string psbprojPath,
            string subsystemName,
            string outputDir,
            int timeoutMs = 60_000,
            string description = "",
            IReadOnlyList<SubsystemPortSpec> portMappings = null,
            string version = "",
            string changelog = "")
        {
            if (!File.Exists(psbprojPath))
                throw new FileNotFoundException("psbproj not found", psbprojPath);
            if (string.IsNullOrWhiteSpace(subsystemName))
                throw new ArgumentException("subsystem name is required", nameof(subsystemName));

            var parentDir = Path.GetDirectoryName(Path.GetFullPath(outputDir));
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            var py = ResolveExporterPath();
            var userComponentsDir = Path.GetDirectoryName(Path.GetFullPath(outputDir));
            var psi = new ProcessStartInfo
            {
                FileName = "python",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(py);
            psi.ArgumentList.Add(psbprojPath);
            psi.ArgumentList.Add("--name");
            psi.ArgumentList.Add(subsystemName);
            psi.ArgumentList.Add("--output");
            psi.ArgumentList.Add(outputDir);
            if (!string.IsNullOrWhiteSpace(description))
            {
                psi.ArgumentList.Add("--description");
                psi.ArgumentList.Add(description.Trim());
            }
            if (!string.IsNullOrWhiteSpace(version))
            {
                psi.ArgumentList.Add("--version");
                psi.ArgumentList.Add(version.Trim());
            }
            if (!string.IsNullOrWhiteSpace(changelog))
            {
                psi.ArgumentList.Add("--changelog");
                psi.ArgumentList.Add(changelog.Trim());
            }
            if (!string.IsNullOrWhiteSpace(userComponentsDir))
            {
                psi.ArgumentList.Add("--user-components-dir");
                psi.ArgumentList.Add(userComponentsDir);
            }

            string tmpPortMap = null;
            try
            {
                if (portMappings != null && portMappings.Count > 0)
                {
                    tmpPortMap = Path.Combine(
                        Path.GetTempPath(), $"psb_portmap_{Guid.NewGuid():N}.json");
                    var payload = new
                    {
                        inputs = portMappings
                            .Where(p => string.Equals(p.Direction, "input", StringComparison.OrdinalIgnoreCase))
                            .Select(p => new
                            {
                                internalPort = p.InternalPort,
                                externalPort = p.ExternalPort,
                                description = p.Description ?? "",
                                unit = p.Unit ?? "",
                            }),
                        outputs = portMappings
                            .Where(p => string.Equals(p.Direction, "output", StringComparison.OrdinalIgnoreCase))
                            .Select(p => new
                            {
                                internalPort = p.InternalPort,
                                externalPort = p.ExternalPort,
                                description = p.Description ?? "",
                                unit = p.Unit ?? "",
                            }),
                    };
                    File.WriteAllText(tmpPortMap, JsonSerializer.Serialize(payload));
                    psi.ArgumentList.Add("--port-map");
                    psi.ArgumentList.Add(tmpPortMap);
                }

                using var proc = Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start python");

                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();

                if (!proc.WaitForExit(timeoutMs))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException(
                        $"export_subsystem.py timed out after {timeoutMs} ms");
                }

                var stdout = stdoutTask.GetAwaiter().GetResult();
                var stderr = stderrTask.GetAwaiter().GetResult();

            if (proc.ExitCode != 0)
                throw new Exception(
                    $"export_subsystem.py failed (exit {proc.ExitCode})\n" +
                    $"[STDOUT]\n{stdout}\n[STDERR]\n{stderr}");

            var pyOut   = Path.Combine(outputDir, "subsystem.py");
            var yamlOut = Path.Combine(outputDir, "subsystem.yaml");
            if (!File.Exists(pyOut))
                throw new Exception("subsystem.py was not generated. STDOUT:\n" + stdout);
                if (!File.Exists(yamlOut))
                    throw new Exception("subsystem.yaml was not generated. STDOUT:\n" + stdout);

                return new ExportResult(pyOut, yamlOut, outputDir, stdout);
            }
            finally
            {
                if (!string.IsNullOrEmpty(tmpPortMap))
                {
                    try { if (File.Exists(tmpPortMap)) File.Delete(tmpPortMap); } catch { }
                }
            }
        }

        public static string SuggestNextPatchVersion(string currentVersion)
        {
            if (string.IsNullOrWhiteSpace(currentVersion)) return "1.0.0";
            var clean = currentVersion.Trim().TrimStart('v', 'V');
            var parts = clean.Split('.');
            if (parts.Length >= 2 &&
                int.TryParse(parts[0], out var maj) &&
                int.TryParse(parts[1], out var min))
            {
                var pat = (parts.Length >= 3 && int.TryParse(parts[2], out var p)) ? p : 0;
                return $"{maj}.{min}.{pat + 1}";
            }
            return "1.0.1";
        }

        public static void RestoreVersion(string outputDir, string version, int timeoutMs = 60_000)
        {
            if (string.IsNullOrWhiteSpace(outputDir) || !Directory.Exists(outputDir))
                throw new DirectoryNotFoundException("Subsystem directory not found: " + outputDir);
            if (string.IsNullOrWhiteSpace(version))
                throw new ArgumentException("version is required", nameof(version));

            var py = ResolveExporterPath();
            var psi = new ProcessStartInfo
            {
                FileName = "python",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(py);
            psi.ArgumentList.Add("--restore-version");
            psi.ArgumentList.Add(version.Trim());
            psi.ArgumentList.Add("--output");
            psi.ArgumentList.Add(outputDir);

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start python");
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException($"Restore timed out after {timeoutMs} ms");
            }
            if (proc.ExitCode != 0)
                throw new Exception($"Restore failed (exit {proc.ExitCode}): {stderr}\n{stdout}");
        }

        private static string ResolvePackagerPath()
        {
            var baseDir = AppContext.BaseDirectory;
            var p1 = Path.Combine(baseDir, "tools", "package_subsystem.py");
            if (File.Exists(p1)) return p1;

            var dir = new DirectoryInfo(baseDir);
            while (dir != null)
            {
                var c = Path.Combine(dir.FullName, "tools", "package_subsystem.py");
                if (File.Exists(c)) return c;
                dir = dir.Parent;
            }
            throw new FileNotFoundException(
                "tools/package_subsystem.py not found (searched from " + baseDir + ")");
        }

        public static string ExportPackage(
            string subsystemName,
            string outputPathOrDir,
            string userComponentsDir,
            bool includeDependencies = true,
            int timeoutMs = 60_000)
        {
            return ExportPackage(
                subsystemName,
                outputPathOrDir,
                userComponentsDir,
                new SubsystemPackageExportOptions { IncludeDependencies = includeDependencies },
                timeoutMs);
        }

        public static string ExportPackage(
            string subsystemName,
            string outputPathOrDir,
            string userComponentsDir,
            SubsystemPackageExportOptions options,
            int timeoutMs = 60_000)
        {
            options ??= new SubsystemPackageExportOptions();
            var py = ResolvePackagerPath();
            var psi = new ProcessStartInfo
            {
                FileName = "python",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(py);
            psi.ArgumentList.Add(subsystemName);
            psi.ArgumentList.Add("--user-components-dir");
            psi.ArgumentList.Add(userComponentsDir);
            psi.ArgumentList.Add("--output");
            psi.ArgumentList.Add(outputPathOrDir);
            if (!options.IncludeDependencies)
                psi.ArgumentList.Add("--no-deps");
            if (!options.IncludeSourceProject)
                psi.ArgumentList.Add("--runtime-only");
            if (!string.IsNullOrWhiteSpace(options.Vendor))
            {
                psi.ArgumentList.Add("--vendor");
                psi.ArgumentList.Add(options.Vendor.Trim());
            }
            if (!string.IsNullOrWhiteSpace(options.License))
            {
                psi.ArgumentList.Add("--license");
                psi.ArgumentList.Add(options.License.Trim());
            }
            if (!string.IsNullOrWhiteSpace(options.Homepage))
            {
                psi.ArgumentList.Add("--homepage");
                psi.ArgumentList.Add(options.Homepage.Trim());
            }
            if (!string.IsNullOrWhiteSpace(options.Tags))
            {
                psi.ArgumentList.Add("--tags");
                psi.ArgumentList.Add(options.Tags.Trim());
            }

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start python");
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException($"package_subsystem.py timed out after {timeoutMs} ms");
            }
            if (proc.ExitCode != 0)
                throw new Exception($"package_subsystem.py export failed (exit {proc.ExitCode}): {stderr}\n{stdout}");

            bool isExplicitArchive =
                outputPathOrDir.EndsWith(".psbsubsystem", StringComparison.OrdinalIgnoreCase) ||
                outputPathOrDir.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            return isExplicitArchive
                ? outputPathOrDir
                : Path.Combine(outputPathOrDir, subsystemName + ".psbsubsystem");
        }

        public static SubsystemPackageInspection InspectPackage(
            string packagePath,
            int timeoutMs = 60_000)
        {
            if (!File.Exists(packagePath))
                throw new FileNotFoundException("Package not found", packagePath);

            var py = ResolvePackagerPath();
            var psi = new ProcessStartInfo
            {
                FileName = "python",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
                CreateNoWindow = true,
            };
            psi.EnvironmentVariables["PYTHONUTF8"] = "1";
            psi.ArgumentList.Add(py);
            psi.ArgumentList.Add(packagePath);
            psi.ArgumentList.Add("--inspect");
            psi.ArgumentList.Add("--json");

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start python");
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException($"package_subsystem.py inspect timed out after {timeoutMs} ms");
            }
            if (proc.ExitCode != 0)
                throw new Exception($"package_subsystem.py inspect failed (exit {proc.ExitCode}): {stderr}\n{stdout}");

            var inspected = JsonSerializer.Deserialize<SubsystemPackageInspection>(stdout, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            });
            return inspected ?? throw new InvalidOperationException("Failed to deserialize package inspection report.");
        }

        public static bool LooksLikeSubsystemPackage(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return false;
            var ext = Path.GetExtension(filePath);
            if (!string.Equals(ext, ".psbsubsystem", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            try
            {
                using var archive = ZipFile.OpenRead(filePath);
                return archive.Entries.Any(e =>
                    string.Equals(e.FullName, "subsystem.py", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        public static string ImportPackage(
            string packagePath,
            string userComponentsDir,
            bool overwrite = false,
            int timeoutMs = 60_000)
        {
            return ImportPackage(
                packagePath,
                userComponentsDir,
                new SubsystemPackageImportOptions { Overwrite = overwrite },
                timeoutMs);
        }

        public static string ImportPackage(
            string packagePath,
            string userComponentsDir,
            SubsystemPackageImportOptions options,
            int timeoutMs = 60_000)
        {
            if (!File.Exists(packagePath))
                throw new FileNotFoundException("Package not found", packagePath);

            options ??= new SubsystemPackageImportOptions();
            var py = ResolvePackagerPath();
            var psi = new ProcessStartInfo
            {
                FileName = "python",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(py);
            psi.ArgumentList.Add(packagePath);
            psi.ArgumentList.Add("--import");
            psi.ArgumentList.Add("--user-components-dir");
            psi.ArgumentList.Add(userComponentsDir);
            if (options.Overwrite)
                psi.ArgumentList.Add("--overwrite");
            if (!string.IsNullOrWhiteSpace(options.Alias))
            {
                psi.ArgumentList.Add("--alias");
                psi.ArgumentList.Add(options.Alias.Trim());
            }
            if (options.AllowUnverified)
                psi.ArgumentList.Add("--allow-unverified");

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start python");
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException($"package_subsystem.py timed out after {timeoutMs} ms");
            }
            if (proc.ExitCode != 0)
                throw new Exception($"package_subsystem.py import failed (exit {proc.ExitCode}): {stderr}\n{stdout}");

            return stdout;
        }

        public static SavedSubsystemMetadata LoadSavedMetadata(string subsystemDir)
        {
            var meta = new SavedSubsystemMetadata
            {
                SubsystemDir = subsystemDir,
                SourceProjectPath = Path.Combine(subsystemDir, "source_project.psbproj"),
            };

            var portMapPath = Path.Combine(subsystemDir, "port_map.json");
            if (File.Exists(portMapPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(portMapPath));
                    void ReadSide(string propName, string dir)
                    {
                        if (!doc.RootElement.TryGetProperty(propName, out var arr) ||
                            arr.ValueKind != JsonValueKind.Array) return;
                        foreach (var el in arr.EnumerateArray())
                        {
                            var internalPort = el.TryGetProperty("internal", out var ip) ? (ip.GetString() ?? "") : "";
                            var externalPort = el.TryGetProperty("external", out var ep) ? (ep.GetString() ?? "") : internalPort;
                            var unit = el.TryGetProperty("unit", out var u) ? (u.GetString() ?? "") : "";
                            var desc = el.TryGetProperty("description", out var d) ? (d.GetString() ?? "") : "";
                            if (!string.IsNullOrEmpty(internalPort))
                            {
                                meta.SavedPortMappings.Add(new SubsystemPortSpec
                                {
                                    Direction = dir,
                                    InternalPort = internalPort,
                                    ExternalPort = externalPort,
                                    Unit = unit,
                                    Description = desc,
                                });
                            }
                        }
                    }
                    ReadSide("inputs", "input");
                    ReadSide("outputs", "output");
                }
                catch { }
            }

            var yamlPath = Path.Combine(subsystemDir, "subsystem.yaml");
            if (File.Exists(yamlPath))
            {
                var lines = File.ReadAllLines(yamlPath);
                bool inHistory = false;
                bool inDeps = false;
                HistoryEntry currentHist = null;
                void FlushHist()
                {
                    if (currentHist != null && !string.IsNullOrEmpty(currentHist.Version))
                    {
                        var verDir = Path.Combine(subsystemDir, "versions", "v" + currentHist.Version.TrimStart('v', 'V'));
                        currentHist.HasSnapshot = Directory.Exists(verDir) && File.Exists(Path.Combine(verDir, "subsystem.py"));
                        meta.History.Add(currentHist);
                    }
                    currentHist = null;
                }

                foreach (var raw in lines)
                {
                    var line = raw.TrimEnd();
                    if (!line.StartsWith(" ") && !line.StartsWith("\t"))
                    {
                        if (inHistory) FlushHist();
                        inHistory = line.Trim() == "history:";
                        inDeps = line.Trim() == "dependencies:";
                        if (line.StartsWith("version:"))
                            meta.Version = UnquoteScalar(line.Substring("version:".Length).Trim());
                        else if (line.StartsWith("description:"))
                            meta.Description = UnquoteScalar(line.Substring("description:".Length).Trim());
                        continue;
                    }
                    if (inDeps)
                    {
                        var dt = line.Trim();
                        if (dt.StartsWith("- "))
                        {
                            var depName = UnquoteScalar(dt.Substring(2).Trim());
                            if (!string.IsNullOrEmpty(depName)) meta.Dependencies.Add(depName);
                        }
                        continue;
                    }
                    if (!inHistory) continue;
                    var t = line.Trim();
                    if (t.StartsWith("- "))
                    {
                        FlushHist();
                        currentHist = new HistoryEntry();
                        var rest = t.Substring(2).Trim();
                        var idx = rest.IndexOf(':');
                        if (idx > 0)
                        {
                            var k = rest.Substring(0, idx).Trim();
                            var v = UnquoteScalar(rest.Substring(idx + 1).Trim());
                            if (k == "version") currentHist.Version = v;
                            else if (k == "timestamp") currentHist.Timestamp = v;
                            else if (k == "note") currentHist.Note = v;
                        }
                    }
                    else if (currentHist != null)
                    {
                        var idx = t.IndexOf(':');
                        if (idx > 0)
                        {
                            var k = t.Substring(0, idx).Trim();
                            var v = UnquoteScalar(t.Substring(idx + 1).Trim());
                            if (k == "version") currentHist.Version = v;
                            else if (k == "timestamp") currentHist.Timestamp = v;
                            else if (k == "note") currentHist.Note = v;
                        }
                    }
                }
                if (inHistory) FlushHist();
            }

            return meta;
        }

        private static string UnquoteScalar(string s)
        {
            if (s.Length >= 2 && s.StartsWith("\"") && s.EndsWith("\""))
            {
                try { return JsonSerializer.Deserialize<string>(s) ?? s.Substring(1, s.Length - 2); }
                catch { return s.Substring(1, s.Length - 2); }
            }
            if (s.Length >= 2 && s.StartsWith("'") && s.EndsWith("'"))
                return s.Substring(1, s.Length - 2).Replace("''", "'");
            return s;
        }

        public sealed class SavedSubsystemMetadata
        {
            public string SubsystemDir { get; set; } = "";
            public string SourceProjectPath { get; set; } = "";
            public string Version { get; set; } = "1.0.0";
            public string Description { get; set; } = "";
            public List<SubsystemPortSpec> SavedPortMappings { get; } = new List<SubsystemPortSpec>();
            public List<HistoryEntry> History { get; } = new List<HistoryEntry>();
            public List<string> Dependencies { get; } = new List<string>();
        }

        public sealed class HistoryEntry
        {
            public string Version { get; set; } = "";
            public string Timestamp { get; set; } = "";
            public string Note { get; set; } = "";
            public bool HasSnapshot { get; set; }
        }

        public sealed class SubsystemPortSpec
        {
            public string Direction { get; set; } = "input";
            public string InternalPort { get; set; } = "";
            public string ExternalPort { get; set; } = "";
            public string Unit { get; set; } = "";
            public string Description { get; set; } = "";
        }

        public sealed class ExportResult
        {
            public string PyPath { get; }
            public string YamlPath { get; }
            public string OutputDir { get; }
            public string Stdout { get; }
            public ExportResult(string py, string yaml, string dir, string stdout)
            { PyPath = py; YamlPath = yaml; OutputDir = dir; Stdout = stdout; }
        }

        public sealed class SubsystemPackageExportOptions
        {
            public bool IncludeDependencies { get; set; } = true;
            public bool IncludeSourceProject { get; set; } = true;
            public string Vendor { get; set; } = "";
            public string License { get; set; } = "";
            public string Homepage { get; set; } = "";
            public string Tags { get; set; } = "";
        }

        public sealed class SubsystemPackageImportOptions
        {
            public bool Overwrite { get; set; }
            public string Alias { get; set; } = "";
            public bool AllowUnverified { get; set; }
        }

        public sealed class SubsystemPackageSafetyWarning
        {
            [JsonPropertyName("file")]
            public string File { get; set; } = "";
            [JsonPropertyName("line")]
            public int Line { get; set; }
            [JsonPropertyName("symbol")]
            public string Symbol { get; set; } = "";
            [JsonPropertyName("reason")]
            public string Reason { get; set; } = "";
        }

        public sealed class SubsystemPackageInspection
        {
            [JsonPropertyName("package_path")]
            public string PackagePath { get; set; } = "";
            [JsonPropertyName("package_id")]
            public string PackageId { get; set; } = "";
            [JsonPropertyName("name")]
            public string Name { get; set; } = "";
            [JsonPropertyName("class_name")]
            public string ClassName { get; set; } = "";
            [JsonPropertyName("version")]
            public string Version { get; set; } = "1.0.0";
            [JsonPropertyName("description")]
            public string Description { get; set; } = "";
            [JsonPropertyName("vendor")]
            public string Vendor { get; set; } = "";
            [JsonPropertyName("license")]
            public string License { get; set; } = "";
            [JsonPropertyName("homepage")]
            public string Homepage { get; set; } = "";
            [JsonPropertyName("tags")]
            public List<string> Tags { get; set; } = new List<string>();
            [JsonPropertyName("ip_mode")]
            public string IpMode { get; set; } = "open";
            [JsonPropertyName("has_source_project")]
            public bool HasSourceProject { get; set; }
            [JsonPropertyName("checksum_status")]
            public string ChecksumStatus { get; set; } = "legacy_no_manifest";
            [JsonPropertyName("mismatched_files")]
            public List<string> MismatchedFiles { get; set; } = new List<string>();
            [JsonPropertyName("safety_level")]
            public string SafetyLevel { get; set; } = "clean";
            [JsonPropertyName("safety_warnings")]
            public List<SubsystemPackageSafetyWarning> SafetyWarnings { get; set; } = new List<SubsystemPackageSafetyWarning>();
            [JsonPropertyName("inputs")]
            public List<string> Inputs { get; set; } = new List<string>();
            [JsonPropertyName("outputs")]
            public List<string> Outputs { get; set; } = new List<string>();
            [JsonPropertyName("dependencies")]
            public List<string> Dependencies { get; set; } = new List<string>();
            [JsonPropertyName("bundled_controllers")]
            public List<string> BundledControllers { get; set; } = new List<string>();
            [JsonPropertyName("readme")]
            public string Readme { get; set; } = "";
            [JsonPropertyName("file_count")]
            public int FileCount { get; set; }
        }
    }
}