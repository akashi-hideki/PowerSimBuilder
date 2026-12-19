using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PowerSimBuilder
{
    /// <summary>
    /// Metadata recorded alongside each project's generated simulation script
    /// and each immutable snapshot under runs/.
    /// Enables exact detection of canvas changes vs manual Python edits and
    /// reproducibility across sessions.
    /// </summary>
    public sealed class RunManifest
    {
        public string SchemaVersion { get; set; } = "1.0";
        public string ProjectName { get; set; } = "";
        public string ProjectFilePath { get; set; } = "";
        public string WorkspaceDir { get; set; } = "";
        public string GeneratedScriptPath { get; set; } = "";
        public string CanvasHash { get; set; } = "";
        public string GeneratedScriptSha256 { get; set; } = "";
        public string CurrentScriptSha256 { get; set; } = "";
        public double TEnd { get; set; } = 5.0;
        public double Dt { get; set; } = 0.001;
        public string GeneratedAtUtc { get; set; } = "";
        public string LastRunAtUtc { get; set; } = "";
        public bool? LastRunSuccess { get; set; }
        public int? LastRunExitCode { get; set; }
        public string LastRunPlotPath { get; set; } = "";
        public int ComponentCount { get; set; }
        public int ConnectionCount { get; set; }
        public List<string> ControllerFiles { get; set; } = new List<string>();
        public string Notes { get; set; } = "";
    }

    public sealed class RunSnapshotInfo
    {
        public string SnapshotId { get; set; } = "";
        public string SnapshotDir { get; set; } = "";
        public string ScriptPath { get; set; } = "";
        public string PlotPath { get; set; } = "";
        public bool HasScript { get; set; }
        public bool HasPlot { get; set; }
        public RunManifest Manifest { get; set; } = new RunManifest();
    }

    /// <summary>
    /// Manages the per-project folder holding generated Python code,
    /// project-local controller/subsystem copies, run manifests, plots, and
    /// immutable timestamped simulation snapshots.
    /// </summary>
    public sealed class ProjectSimulationWorkspace
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
        };

        public string ProjectFilePath { get; private set; } = "";
        public string ProjectName { get; private set; } = "Untitled";
        public string RootDir { get; private set; }
        public bool IsDraft => string.IsNullOrEmpty(ProjectFilePath);

        public string GeneratedDir => Path.Combine(RootDir, "generated");
        public string ComponentsDir => Path.Combine(RootDir, "components");
        public string UserComponentsDir => Path.Combine(RootDir, "user_components");
        public string RunsDir => Path.Combine(RootDir, "runs");
        public string MainScriptPath => Path.Combine(GeneratedDir, "demo_main.py");
        public string ManifestPath => Path.Combine(GeneratedDir, "run_manifest.json");
        public string LatestPlotPath => Path.Combine(GeneratedDir, "simulation_signals.png");

        public ProjectSimulationWorkspace(string rootDir, string projectFilePath = "", string projectName = "Untitled")
        {
            if (string.IsNullOrWhiteSpace(rootDir))
                throw new ArgumentException("Workspace root directory must not be empty.", nameof(rootDir));

            RootDir = Path.GetFullPath(rootDir);
            ProjectFilePath = projectFilePath ?? "";
            ProjectName = string.IsNullOrWhiteSpace(projectName) ? "Untitled" : SanitizeFolderName(projectName);
        }

        public static ProjectSimulationWorkspace CreateDraft(string draftId = null, string workspaceRoot = null)
        {
            var id = string.IsNullOrWhiteSpace(draftId)
                ? DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N").Substring(0, 6)
                : SanitizeFolderName(draftId);
            var rootBase = string.IsNullOrWhiteSpace(workspaceRoot) ? AppSettings.WorkspaceRoot : workspaceRoot;
            var rootDir = Path.Combine(rootBase, "projects", "_unsaved_" + id);
            return new ProjectSimulationWorkspace(rootDir, "", "Untitled");
        }

        public static ProjectSimulationWorkspace ForProjectFile(string projectFilePath, string workspaceRoot = null)
        {
            if (string.IsNullOrWhiteSpace(projectFilePath))
                return CreateDraft(null, workspaceRoot);

            var full = Path.GetFullPath(projectFilePath);
            var parentDir = Path.GetDirectoryName(full) ?? Directory.GetCurrentDirectory();
            var projName = SanitizeFolderName(Path.GetFileNameWithoutExtension(full));

            string targetRoot;
            if (ShouldUseWorkspaceShadow(parentDir))
            {
                var rootBase = string.IsNullOrWhiteSpace(workspaceRoot) ? AppSettings.WorkspaceRoot : workspaceRoot;
                targetRoot = Path.Combine(rootBase, "projects", "_samples", projName);
            }
            else
            {
                targetRoot = Path.Combine(parentDir, projName);
            }

            return new ProjectSimulationWorkspace(targetRoot, full, projName);
        }

        public static ProjectSimulationWorkspace ForSubsystem(
            string subsystemName,
            string projectFilePath = "",
            string workspaceRoot = null)
        {
            var safe = string.IsNullOrWhiteSpace(subsystemName)
                ? "Subsystem"
                : SanitizeFolderName(subsystemName);
            var rootBase = string.IsNullOrWhiteSpace(workspaceRoot) ? AppSettings.WorkspaceRoot : workspaceRoot;
            var targetRoot = Path.Combine(rootBase, "projects", "_subsystems", safe);
            return new ProjectSimulationWorkspace(targetRoot, projectFilePath ?? "", safe);
        }

        public void EnsureDirectories()
        {
            Directory.CreateDirectory(RootDir);
            Directory.CreateDirectory(GeneratedDir);
            Directory.CreateDirectory(ComponentsDir);
            Directory.CreateDirectory(RunsDir);
        }

        public void MigrateFrom(ProjectSimulationWorkspace source, bool overwriteExisting = false)
        {
            if (source == null || string.IsNullOrEmpty(source.RootDir)) return;
            if (string.Equals(Path.GetFullPath(source.RootDir), RootDir, StringComparison.OrdinalIgnoreCase))
                return;

            EnsureDirectories();
            CopyDirectoryRecursive(source.GeneratedDir, GeneratedDir, overwriteExisting);
            CopyDirectoryRecursive(source.ComponentsDir, ComponentsDir, overwriteExisting);
            CopyDirectoryRecursive(source.UserComponentsDir, UserComponentsDir, overwriteExisting);
            CopyDirectoryRecursive(source.RunsDir, RunsDir, overwriteExisting);

            var manifest = LoadManifest();
            if (manifest != null)
            {
                manifest.ProjectName = ProjectName;
                manifest.ProjectFilePath = ProjectFilePath;
                manifest.WorkspaceDir = RootDir;
                if (File.Exists(MainScriptPath))
                {
                    manifest.GeneratedScriptPath = MainScriptPath;
                    manifest.CurrentScriptSha256 = ComputeFileSha256(MainScriptPath);
                }
                SaveManifest(manifest);
            }
        }

        public void SyncGeneratedArtifactsFrom(string sourceGeneratedDir, bool overwriteExisting = true)
        {
            if (string.IsNullOrWhiteSpace(sourceGeneratedDir) || !Directory.Exists(sourceGeneratedDir))
                return;
            if (string.Equals(Path.GetFullPath(sourceGeneratedDir), GeneratedDir, StringComparison.OrdinalIgnoreCase))
                return;

            EnsureDirectories();
            foreach (var file in Directory.GetFiles(sourceGeneratedDir))
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith("temp_", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (name.Equals("simulation_signals_live.png", StringComparison.OrdinalIgnoreCase))
                    continue;
                var dst = Path.Combine(GeneratedDir, name);
                if (overwriteExisting || !File.Exists(dst))
                    File.Copy(file, dst, overwriteExisting);
            }
        }

        public void LocalizeProjectDependencies(CanvasManager manager, string fallbackRepoRoot = null)
        {
            if (manager == null) return;
            EnsureDirectories();

            var repoRoot = !string.IsNullOrWhiteSpace(fallbackRepoRoot) ? fallbackRepoRoot : FindRepoRoot();
            var cwd = Directory.GetCurrentDirectory();

            foreach (var comp in manager.GetAllComponents())
            {
                if (comp?.Descriptor == null) continue;

                // 1. Copy ControllerBox *_powersim.py into project's generated/
                if (comp.Parameters != null && comp.Parameters.TryGetValue("generated_path", out var rawGenPath))
                {
                    var genPathStr = AsStringOrNull(rawGenPath);
                    var resolved = ResolveExistingFile(genPathStr, repoRoot, cwd);
                    if (!string.IsNullOrEmpty(resolved) && File.Exists(resolved))
                    {
                        var dest = Path.Combine(GeneratedDir, Path.GetFileName(resolved));
                        if (!PathsEqual(resolved, dest) && !File.Exists(dest))
                            File.Copy(resolved, dest, false);
                    }
                }

                // 2. Copy Subsystems into project's user_components/<Name>/
                if (string.Equals(comp.Descriptor.Type, "Subsystem", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(comp.Descriptor.Name))
                {
                    var subName = comp.Descriptor.Name;
                    var destSub = Path.Combine(UserComponentsDir, subName);
                    var srcSub = (!string.IsNullOrWhiteSpace(comp.Descriptor.SubsystemDir) &&
                                  Directory.Exists(comp.Descriptor.SubsystemDir))
                        ? comp.Descriptor.SubsystemDir
                        : FindExistingSubdir(new[] { cwd, repoRoot }, Path.Combine("user_components", subName));
                    if (string.IsNullOrEmpty(srcSub) && !string.IsNullOrWhiteSpace(AppSettings.SharedSubsystemsRoot))
                    {
                        var sharedCandidate = Path.Combine(AppSettings.SharedSubsystemsRoot, subName);
                        if (Directory.Exists(sharedCandidate))
                            srcSub = sharedCandidate;
                    }
                    if (!string.IsNullOrEmpty(srcSub))
                    {
                        bool shouldCopy = !Directory.Exists(destSub);
                        if (!shouldCopy)
                        {
                            var srcPy = Path.Combine(srcSub, "subsystem.py");
                            var dstPy = Path.Combine(destSub, "subsystem.py");
                            try
                            {
                                if (File.Exists(srcPy) && File.Exists(dstPy) &&
                                    File.ReadAllText(srcPy).Contains("_BoundaryInputDict") &&
                                    !File.ReadAllText(dstPy).Contains("_BoundaryInputDict"))
                                {
                                    shouldCopy = true;
                                }
                            }
                            catch { }
                        }
                        if (shouldCopy)
                            CopyDirectoryRecursive(srcSub, destSub, true);

                        // Also localize any bundled ControllerBox scripts from controllers/ into GeneratedDir
                        var subControllersDir = Path.Combine(destSub, "controllers");
                        if (Directory.Exists(subControllersDir))
                        {
                            foreach (var ctrlFile in Directory.GetFiles(subControllersDir, "*.py"))
                            {
                                var dstCtrl = Path.Combine(GeneratedDir, Path.GetFileName(ctrlFile));
                                if (!File.Exists(dstCtrl))
                                    File.Copy(ctrlFile, dstCtrl, false);
                            }
                        }
                    }
                }

                // 3. Copy FMU wrapper .py files (<Type>.py) into project's generated/
                var typeName = comp.Descriptor.Type;
                if (!string.IsNullOrWhiteSpace(typeName) &&
                    !string.Equals(typeName, "Subsystem", StringComparison.OrdinalIgnoreCase))
                {
                    var destPy = Path.Combine(GeneratedDir, typeName + ".py");
                    if (!File.Exists(destPy))
                    {
                        var candidate = FindExistingFile(new[] { cwd, repoRoot },
                            Path.Combine("generated", typeName + ".py"),
                            typeName + ".py");
                        if (!string.IsNullOrEmpty(candidate) &&
                            File.ReadAllText(candidate).Contains("fmu_wrapper"))
                        {
                            File.Copy(candidate, destPy, false);
                        }
                    }
                }
            }
        }

        public void RefreshLocalizedSubsystem(string subsystemName, string sourceSubsystemDir)
        {
            if (string.IsNullOrWhiteSpace(subsystemName) || string.IsNullOrWhiteSpace(sourceSubsystemDir))
                return;
            if (!Directory.Exists(sourceSubsystemDir))
                return;

            EnsureDirectories();
            var destSub = Path.Combine(UserComponentsDir, subsystemName);
            if (PathsEqual(sourceSubsystemDir, destSub))
                return;
            CopyDirectoryRecursive(sourceSubsystemDir, destSub, true);
        }

        public RunManifest LoadManifest()
        {
            try
            {
                if (!File.Exists(ManifestPath)) return null;
                var json = File.ReadAllText(ManifestPath, Encoding.UTF8);
                return JsonSerializer.Deserialize<RunManifest>(json, JsonOptions);
            }
            catch
            {
                return null;
            }
        }

        public void SaveManifest(RunManifest manifest)
        {
            if (manifest == null) return;
            EnsureDirectories();
            var json = JsonSerializer.Serialize(manifest, JsonOptions);
            File.WriteAllText(ManifestPath, json, Encoding.UTF8);
        }

        public RunManifest UpdateGenerationManifest(CanvasManager manager, double tEnd, string scriptPath = null)
        {
            EnsureDirectories();
            var targetScript = string.IsNullOrWhiteSpace(scriptPath) ? MainScriptPath : Path.GetFullPath(scriptPath);
            var existing = LoadManifest();
            var scriptSha = File.Exists(targetScript) ? ComputeFileSha256(targetScript) : "";
            var controllerFiles = CollectControllerFileNames(manager);

            var manifest = new RunManifest
            {
                ProjectName = ProjectName,
                ProjectFilePath = ProjectFilePath,
                WorkspaceDir = RootDir,
                GeneratedScriptPath = targetScript,
                CanvasHash = ComputeCanvasHash(manager, tEnd),
                GeneratedScriptSha256 = scriptSha,
                CurrentScriptSha256 = scriptSha,
                TEnd = tEnd,
                Dt = existing != null && existing.Dt > 0 ? existing.Dt : 0.001,
                GeneratedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                LastRunAtUtc = existing?.LastRunAtUtc ?? "",
                LastRunSuccess = existing?.LastRunSuccess,
                LastRunExitCode = existing?.LastRunExitCode,
                LastRunPlotPath = existing?.LastRunPlotPath ?? "",
                ComponentCount = manager?.GetAllComponents()?.Count ?? 0,
                ConnectionCount = manager?.Connections?.Count ?? 0,
                ControllerFiles = controllerFiles,
                Notes = existing?.Notes ?? "",
            };
            SaveManifest(manifest);
            return manifest;
        }

        public bool HasScriptLocalEdits(string scriptPath = null)
        {
            var path = string.IsNullOrWhiteSpace(scriptPath) ? MainScriptPath : scriptPath;
            if (!File.Exists(path)) return false;
            var manifest = LoadManifest();
            if (manifest == null || string.IsNullOrEmpty(manifest.GeneratedScriptSha256))
                return false;
            var actual = ComputeFileSha256(path);
            return !string.Equals(actual, manifest.GeneratedScriptSha256, StringComparison.OrdinalIgnoreCase);
        }

        public bool HasCanvasChanged(CanvasManager manager, double tEnd)
        {
            var manifest = LoadManifest();
            if (manifest == null || string.IsNullOrEmpty(manifest.CanvasHash))
                return true;
            var nowHash = ComputeCanvasHash(manager, tEnd);
            return !string.Equals(nowHash, manifest.CanvasHash, StringComparison.OrdinalIgnoreCase);
        }

        public static bool ScriptSupportsLivePlot(string scriptPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(scriptPath) || !File.Exists(scriptPath))
                    return false;
                var txt = File.ReadAllText(scriptPath, Encoding.UTF8);
                return txt.Contains("LivePlotSession", StringComparison.Ordinal)
                    || txt.Contains("PSB_LIVE:", StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        public bool ShouldReuseSavedScript(
            CanvasManager manager,
            double tEnd,
            out bool canvasChanged,
            out bool hasLocalEdits)
        {
            canvasChanged = true;
            hasLocalEdits = false;
            if (!File.Exists(MainScriptPath))
                return false;

            var manifest = LoadManifest();
            if (manifest == null || string.IsNullOrEmpty(manifest.CanvasHash))
            {
                // Pre-manifest / legacy archive: only reuse directly if it already supports LivePlotSession;
                // otherwise caller can back it up into runs/ and upgrade to latest LivePlot template.
                bool hasLive = ScriptSupportsLivePlot(MainScriptPath);
                canvasChanged = !hasLive;
                hasLocalEdits = hasLive;
                return hasLive;
            }

            canvasChanged = HasCanvasChanged(manager, tEnd);
            hasLocalEdits = HasScriptLocalEdits(MainScriptPath);

            // If disk demo_main.py is a pre-LivePlot script (e.g. extracted from an older .psbproj
            // over a stale manifest, or left over before v1.17.0), upgrade cleanly unless the user
            // explicitly restored a legacy snapshot from Run History.
            if (!ScriptSupportsLivePlot(MainScriptPath) &&
                !string.Equals(manifest.Notes, "user_restored_legacy", StringComparison.Ordinal))
            {
                canvasChanged = true;
                hasLocalEdits = false;
                return false;
            }

            return !canvasChanged;
        }

        public string RecordRunCompletion(
            bool success,
            int exitCode,
            double tEnd,
            string executedScriptPath = null,
            string label = "")
        {
            EnsureDirectories();
            var manifest = LoadManifest() ?? new RunManifest
            {
                ProjectName = ProjectName,
                ProjectFilePath = ProjectFilePath,
                WorkspaceDir = RootDir,
                GeneratedScriptPath = MainScriptPath,
            };

            var sourceScript = (!string.IsNullOrWhiteSpace(executedScriptPath) && File.Exists(executedScriptPath))
                ? Path.GetFullPath(executedScriptPath)
                : MainScriptPath;

            // Keep demo_main.py synced if user ran directly without temp script or after saving
            manifest.TEnd = tEnd;
            manifest.LastRunAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            manifest.LastRunSuccess = success;
            manifest.LastRunExitCode = exitCode;
            manifest.CurrentScriptSha256 = File.Exists(sourceScript) ? ComputeFileSha256(sourceScript) : "";
            if (File.Exists(LatestPlotPath))
                manifest.LastRunPlotPath = LatestPlotPath;
            if (!string.IsNullOrWhiteSpace(label))
                manifest.Notes = label;

            SaveManifest(manifest);
            return ArchiveRunSnapshot(label, success, exitCode, tEnd, sourceScript);
        }

        public string ArchiveRunSnapshot(
            string label,
            bool success,
            int exitCode,
            double tEnd,
            string sourceScriptPath = null)
        {
            EnsureDirectories();
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            var suffix = string.IsNullOrWhiteSpace(label) ? "" : "_" + SanitizeFolderName(label);
            var snapDir = Path.Combine(RunsDir, stamp + suffix);
            Directory.CreateDirectory(snapDir);

            var scriptSrc = (!string.IsNullOrWhiteSpace(sourceScriptPath) && File.Exists(sourceScriptPath))
                ? sourceScriptPath
                : MainScriptPath;
            if (File.Exists(scriptSrc))
                File.Copy(scriptSrc, Path.Combine(snapDir, "demo_main.py"), overwrite: true);

            if (Directory.Exists(GeneratedDir))
            {
                foreach (var file in Directory.GetFiles(GeneratedDir))
                {
                    var name = Path.GetFileName(file);
                    if (name.EndsWith("_powersim.py", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("simulation_signals.png", StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(file, Path.Combine(snapDir, name), overwrite: true);
                    }
                }
            }

            var snapManifest = LoadManifest() ?? new RunManifest();
            snapManifest.ProjectName = ProjectName;
            snapManifest.ProjectFilePath = ProjectFilePath;
            snapManifest.WorkspaceDir = snapDir;
            snapManifest.GeneratedScriptPath = Path.Combine(snapDir, "demo_main.py");
            snapManifest.TEnd = tEnd;
            snapManifest.LastRunSuccess = success;
            snapManifest.LastRunExitCode = exitCode;
            snapManifest.LastRunAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            if (File.Exists(Path.Combine(snapDir, "demo_main.py")))
                snapManifest.CurrentScriptSha256 = ComputeFileSha256(Path.Combine(snapDir, "demo_main.py"));
            if (File.Exists(Path.Combine(snapDir, "simulation_signals.png")))
                snapManifest.LastRunPlotPath = Path.Combine(snapDir, "simulation_signals.png");
            if (!string.IsNullOrWhiteSpace(label))
                snapManifest.Notes = label;

            File.WriteAllText(
                Path.Combine(snapDir, "run_manifest.json"),
                JsonSerializer.Serialize(snapManifest, JsonOptions),
                Encoding.UTF8);

            return snapDir;
        }

        public List<RunSnapshotInfo> ListRunSnapshots()
        {
            var result = new List<RunSnapshotInfo>();
            if (!Directory.Exists(RunsDir)) return result;

            foreach (var dir in Directory.GetDirectories(RunsDir).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal))
            {
                var id = Path.GetFileName(dir);
                if (id.StartsWith("_tmp", StringComparison.OrdinalIgnoreCase))
                    continue;

                var script = Path.Combine(dir, "demo_main.py");
                var plot = Path.Combine(dir, "simulation_signals.png");
                var manifestFile = Path.Combine(dir, "run_manifest.json");
                RunManifest manifest = null;
                if (File.Exists(manifestFile))
                {
                    try
                    {
                        manifest = JsonSerializer.Deserialize<RunManifest>(File.ReadAllText(manifestFile, Encoding.UTF8), JsonOptions);
                    }
                    catch { }
                }

                result.Add(new RunSnapshotInfo
                {
                    SnapshotId = id,
                    SnapshotDir = dir,
                    ScriptPath = script,
                    PlotPath = plot,
                    HasScript = File.Exists(script),
                    HasPlot = File.Exists(plot),
                    Manifest = manifest ?? new RunManifest { WorkspaceDir = dir },
                });
            }
            return result;
        }

        public bool RestoreRunSnapshot(string snapshotDir)
        {
            if (string.IsNullOrWhiteSpace(snapshotDir) || !Directory.Exists(snapshotDir))
                return false;

            var snapScript = Path.Combine(snapshotDir, "demo_main.py");
            if (!File.Exists(snapScript))
                return false;

            EnsureDirectories();
            if (HasScriptLocalEdits(MainScriptPath))
            {
                ArchiveRunSnapshot("pre_restore_backup", true, 0, LoadManifest()?.TEnd ?? 5.0, MainScriptPath);
            }

            File.Copy(snapScript, MainScriptPath, overwrite: true);
            foreach (var file in Directory.GetFiles(snapshotDir))
            {
                var name = Path.GetFileName(file);
                if (name.EndsWith("_powersim.py", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("simulation_signals.png", StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(file, Path.Combine(GeneratedDir, name), overwrite: true);
                }
            }

            var snapManifestPath = Path.Combine(snapshotDir, "run_manifest.json");
            RunManifest restored = null;
            if (File.Exists(snapManifestPath))
            {
                try
                {
                    restored = JsonSerializer.Deserialize<RunManifest>(File.ReadAllText(snapManifestPath, Encoding.UTF8), JsonOptions);
                }
                catch { }
            }
            restored = restored ?? new RunManifest();
            restored.ProjectName = ProjectName;
            restored.ProjectFilePath = ProjectFilePath;
            restored.WorkspaceDir = RootDir;
            restored.GeneratedScriptPath = MainScriptPath;
            restored.CurrentScriptSha256 = ComputeFileSha256(MainScriptPath);
            restored.LastRunPlotPath = File.Exists(LatestPlotPath) ? LatestPlotPath : "";
            if (!ScriptSupportsLivePlot(MainScriptPath))
                restored.Notes = "user_restored_legacy";
            SaveManifest(restored);
            return true;
        }

        public static string ComputeCanvasHash(CanvasManager manager, double tEnd)
        {
            if (manager == null)
                return ComputeStringSha256("empty|" + tEnd.ToString("R", CultureInfo.InvariantCulture));

            var components = manager.GetAllComponents() ?? new List<ComponentControl>();
            var connections = manager.Connections ?? new List<Connection>();

            var canonical = new
            {
                tEnd = Math.Round(tEnd, 9),
                components = components
                    .Where(c => c != null)
                    .OrderBy(c => c.InstanceName ?? "", StringComparer.Ordinal)
                    .Select(c => new
                    {
                        instance = c.InstanceName ?? "",
                        type = c.Descriptor?.Type ?? "",
                        name = c.Descriptor?.Name ?? "",
                        physics = c.Descriptor?.PhysicsModelPath ?? "",
                        fmi = c.Descriptor?.FmiType ?? "",
                        parameters = (c.Parameters ?? new Dictionary<string, object>())
                            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                            .Select(kv => kv.Key + "=" + FormatParamValue(kv.Value))
                            .ToList(),
                    })
                    .ToList(),
                connections = connections
                    .Where(cn => cn != null)
                    .Select(cn =>
                        (cn.StartComponent?.InstanceName ?? "") + "." + (cn.StartPort ?? "") +
                        "->" +
                        (cn.EndComponent?.InstanceName ?? "") + "." + (cn.EndPort ?? ""))
                    .OrderBy(s => s, StringComparer.Ordinal)
                    .ToList(),
                plotSignals = (manager.PlotSignals ?? new List<PlotSignalConfig>())
                    .Where(ps => ps != null)
                    .Select(ps =>
                        (ps.Component ?? "") + "." + (ps.Section ?? "outputs") + "." + (ps.Port ?? "") +
                        ":" + ps.Enabled + ":" + (ps.Name ?? "") + ":" + (ps.Color ?? "") + ":" + (ps.LineStyle ?? "") +
                        ((ps.YMin.HasValue || ps.YMax.HasValue)
                            ? ":" + (ps.YMin?.ToString("R", CultureInfo.InvariantCulture) ?? "") + "," + (ps.YMax?.ToString("R", CultureInfo.InvariantCulture) ?? "")
                            : ""))
                    .ToList(),
            };

            var payload = JsonSerializer.Serialize(canonical);
            if (manager.PlotSettings != null && !manager.PlotSettings.IsDefault())
            {
                payload += "|plotSettings=" + JsonSerializer.Serialize(manager.PlotSettings.Clone());
            }
            return ComputeStringSha256(payload);
        }

        public static string ComputeFileSha256(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return "";
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(path);
            return BytesToHex(sha.ComputeHash(stream));
        }

        public static string ComputeStringSha256(string text)
        {
            using var sha = SHA256.Create();
            return BytesToHex(sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? "")));
        }

        public static string SanitizeFolderName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Untitled";
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (var ch in name.Trim())
            {
                sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
            }
            var s = sb.ToString().Trim(' ', '.');
            return string.IsNullOrEmpty(s) ? "Untitled" : s;
        }

        private static bool ShouldUseWorkspaceShadow(string parentDir)
        {
            try
            {
                var full = Path.GetFullPath(parentDir).Replace('\\', '/').TrimEnd('/') + "/";
                if (full.IndexOf("/examples/", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                var progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
                    .Replace('\\', '/').TrimEnd('/') + "/";
                var progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                    .Replace('\\', '/').TrimEnd('/') + "/";
                if (!string.IsNullOrWhiteSpace(progFiles) && full.StartsWith(progFiles, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!string.IsNullOrWhiteSpace(progFilesX86) && full.StartsWith(progFilesX86, StringComparison.OrdinalIgnoreCase))
                    return true;

                // Also probe write permission cleanly
                var probe = Path.Combine(parentDir, ".psb_write_probe_" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static List<string> CollectControllerFileNames(CanvasManager manager)
        {
            var list = new List<string>();
            if (manager == null) return list;
            foreach (var comp in manager.GetAllComponents())
            {
                if (comp?.Parameters != null && comp.Parameters.TryGetValue("generated_path", out var raw))
                {
                    var s = AsStringOrNull(raw);
                    if (!string.IsNullOrWhiteSpace(s))
                        list.Add(Path.GetFileName(s));
                }
            }
            return list.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string FormatParamValue(object val)
        {
            if (val == null) return "null";
            if (val is JsonElement je) return je.ToString();
            if (val is IFormattable fmt) return fmt.ToString(null, CultureInfo.InvariantCulture);
            return val.ToString() ?? "";
        }

        private static string AsStringOrNull(object value)
        {
            if (value == null) return null;
            if (value is string s) return s;
            if (value is JsonElement je)
                return je.ValueKind == JsonValueKind.String ? je.GetString() : je.ToString();
            return value.ToString();
        }

        private static string BytesToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes)
                sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static bool PathsEqual(string a, string b)
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }

        private static string FindRepoRoot()
        {
            foreach (var start in new[] { Directory.GetCurrentDirectory(), AppDomain.CurrentDomain.BaseDirectory })
            {
                var dir = start;
                while (!string.IsNullOrEmpty(dir))
                {
                    if (File.Exists(Path.Combine(dir, "PowerSimBuilder.sln")))
                        return dir;
                    var parent = Path.GetDirectoryName(dir);
                    if (parent == dir) break;
                    dir = parent;
                }
            }
            return "";
        }

        private static string ResolveExistingFile(string rawPath, string repoRoot, string cwd)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return "";
            if (Path.IsPathRooted(rawPath) && File.Exists(rawPath)) return Path.GetFullPath(rawPath);
            var candidates = new List<string> { rawPath };
            if (!string.IsNullOrEmpty(cwd)) candidates.Add(Path.Combine(cwd, rawPath));
            if (!string.IsNullOrEmpty(repoRoot)) candidates.Add(Path.Combine(repoRoot, rawPath));
            foreach (var c in candidates)
                if (File.Exists(c)) return Path.GetFullPath(c);
            return "";
        }

        private static string FindExistingFile(IEnumerable<string> roots, params string[] relPaths)
        {
            foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r)))
            {
                foreach (var rel in relPaths)
                {
                    var p = Path.Combine(root, rel);
                    if (File.Exists(p)) return Path.GetFullPath(p);
                }
            }
            return "";
        }

        private static string FindExistingSubdir(IEnumerable<string> roots, string relPath)
        {
            foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r)))
            {
                var p = Path.Combine(root, relPath);
                if (Directory.Exists(p)) return Path.GetFullPath(p);
            }
            return "";
        }

        private static void CopyDirectoryRecursive(string srcDir, string dstDir, bool overwrite)
        {
            if (string.IsNullOrWhiteSpace(srcDir) || !Directory.Exists(srcDir)) return;
            Directory.CreateDirectory(dstDir);
            foreach (var file in Directory.GetFiles(srcDir))
            {
                var name = Path.GetFileName(file);
                var target = Path.Combine(dstDir, name);
                if (overwrite || !File.Exists(target))
                    File.Copy(file, target, overwrite);
            }
            foreach (var sub in Directory.GetDirectories(srcDir))
            {
                var name = Path.GetFileName(sub);
                if (string.Equals(name, "__pycache__", StringComparison.OrdinalIgnoreCase))
                    continue;
                CopyDirectoryRecursive(sub, Path.Combine(dstDir, name), overwrite);
            }
        }
    }
}
