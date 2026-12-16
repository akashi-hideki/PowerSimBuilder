using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerSimBuilder
{
    public sealed class SimulationZipOptions
    {
        public bool IncludePythonRuntime { get; set; } = true;
        public bool IncludeRunHistory { get; set; } = false;
        public bool IncludePlots { get; set; } = true;
        public bool IncludeProjectArchive { get; set; } = true;
        public string CustomMainScriptPath { get; set; } = "";
        public string CustomScriptContent { get; set; } = "";
        public string SourceRootOverride { get; set; } = "";
    }

    public sealed class SimulationZipResult
    {
        public string ZipPath { get; set; } = "";
        public string TopFolderName { get; set; } = "";
        public int FileCount { get; set; }
        public long TotalUncompressedBytes { get; set; }
        public bool RuntimeIncluded { get; set; }
        public List<string> BundledScripts { get; set; } = new List<string>();
    }

    /// <summary>
    /// Exports a project's simulation (generated demo_main.py, controller
    /// *_powersim.py modules, subsystems, FMU wrappers, run_manifest.json,
    /// plots, optional history, and python_runtime) into a standalone
    /// reproducible ZIP package.
    /// </summary>
    public static class SimulationZipExporter
    {
        private static readonly Regex GeneratedPathAssignRegex = new Regex(
            @"(parameters\[[""']generated_path[""']\]\s*=\s*)([""'])([^""']*)\2",
            RegexOptions.Compiled);

        private static readonly Regex SubsystemImportRegex = new Regex(
            @"^\s*from\s+user_components\.([A-Za-z_][A-Za-z0-9_]*)\b",
            RegexOptions.Multiline | RegexOptions.Compiled);

        public static SimulationZipResult Export(
            string outputZipPath,
            ProjectSimulationWorkspace workspace,
            CanvasManager manager = null,
            SimulationZipOptions options = null)
        {
            if (string.IsNullOrWhiteSpace(outputZipPath))
                throw new ArgumentException("Output ZIP path must not be empty.", nameof(outputZipPath));
            if (workspace == null)
                throw new ArgumentNullException(nameof(workspace));

            options = options ?? new SimulationZipOptions();
            var fullZipPath = Path.GetFullPath(outputZipPath);
            var outParent = Path.GetDirectoryName(fullZipPath);
            if (!string.IsNullOrEmpty(outParent))
                Directory.CreateDirectory(outParent);

            var topFolder = ProjectSimulationWorkspace.SanitizeFolderName(workspace.ProjectName) + "_simulation";
            var addedEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new SimulationZipResult
            {
                ZipPath = fullZipPath,
                TopFolderName = topFolder,
            };

            // Determine main script content
            string scriptText = "";
            if (!string.IsNullOrEmpty(options.CustomScriptContent))
            {
                scriptText = options.CustomScriptContent;
            }
            else if (!string.IsNullOrWhiteSpace(options.CustomMainScriptPath) && File.Exists(options.CustomMainScriptPath))
            {
                scriptText = File.ReadAllText(options.CustomMainScriptPath, Encoding.UTF8);
            }
            else if (File.Exists(workspace.MainScriptPath))
            {
                scriptText = File.ReadAllText(workspace.MainScriptPath, Encoding.UTF8);
            }
            else
            {
                throw new FileNotFoundException(
                    "No simulation script (demo_main.py) exists in the project workspace yet.",
                    workspace.MainScriptPath);
            }

            // Write atomically via temp file
            var tmpZip = fullZipPath + ".tmp_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            try
            {
                using (var fs = new FileStream(tmpZip, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8))
                {
                    // 1. Collect and bundle generated/ auxiliary scripts (*_powersim.py, FMU wrappers, manifest, plots)
                    var bundledPowersimNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    // Collect powersim referenced in scriptText
                    foreach (Match m in GeneratedPathAssignRegex.Matches(scriptText))
                    {
                        var rawPath = m.Groups[3].Value.Replace("\\\\", "\\");
                        if (string.IsNullOrWhiteSpace(rawPath)) continue;
                        var resolved = ResolveReferencedFile(rawPath, workspace);
                        if (!string.IsNullOrEmpty(resolved) && File.Exists(resolved))
                        {
                            var fileName = Path.GetFileName(resolved);
                            AddFileEntry(zip, addedEntries, topFolder + "/generated/" + fileName, resolved, result);
                            bundledPowersimNames.Add(fileName);
                            result.BundledScripts.Add("generated/" + fileName);
                        }
                    }

                    // Bundle files inside workspace.GeneratedDir
                    if (Directory.Exists(workspace.GeneratedDir))
                    {
                        foreach (var file in Directory.GetFiles(workspace.GeneratedDir))
                        {
                            var name = Path.GetFileName(file);
                            if (name.Equals("demo_main.py", StringComparison.OrdinalIgnoreCase)) continue;
                            if (name.StartsWith("temp_", StringComparison.OrdinalIgnoreCase)) continue;
                            if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !options.IncludePlots) continue;
                            AddFileEntry(zip, addedEntries, topFolder + "/generated/" + name, file, result);
                            if (name.EndsWith("_powersim.py", StringComparison.OrdinalIgnoreCase))
                                bundledPowersimNames.Add(name);
                            if (name.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
                                result.BundledScripts.Add("generated/" + name);
                        }
                    }

                    // 2. Patch demo_main.py for portable standalone execution & write it
                    var portableScript = MakePortableMainScript(scriptText, bundledPowersimNames);
                    AddTextEntry(zip, addedEntries, topFolder + "/generated/demo_main.py", portableScript, result);
                    result.BundledScripts.Insert(0, "generated/demo_main.py");

                    // 3. Bundle project components/ & user_components/
                    AddDirectoryEntries(zip, addedEntries, workspace.ComponentsDir, topFolder + "/components", result, skipTemp: true);
                    AddDirectoryEntries(zip, addedEntries, workspace.UserComponentsDir, topFolder + "/user_components", result, skipTemp: true);

                    // Also ensure subsystems imported by scriptText are bundled if found globally
                    foreach (Match m in SubsystemImportRegex.Matches(scriptText))
                    {
                        var subName = m.Groups[1].Value;
                        var globalSub = FindGlobalSubdir(Path.Combine("user_components", subName));
                        if (!string.IsNullOrEmpty(globalSub))
                            AddDirectoryEntries(zip, addedEntries, globalSub, topFolder + "/user_components/" + subName, result, skipTemp: true);
                    }

                    // 4. Bundle FMUs referenced by canvas or workspace user_physics_models/
                    AddDirectoryEntries(zip, addedEntries, Path.Combine(workspace.RootDir, "user_physics_models"), topFolder + "/user_physics_models", result, skipTemp: false);
                    if (manager != null)
                    {
                        var physicsRoot = ResolvePhysicsModelsRoot();
                        if (!string.IsNullOrEmpty(physicsRoot))
                        {
                            foreach (var comp in manager.GetAllComponents())
                            {
                                var rel = comp?.Descriptor?.PhysicsModelPath;
                                if (string.IsNullOrWhiteSpace(rel)) continue;
                                var fmuFull = Path.Combine(physicsRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                                if (File.Exists(fmuFull))
                                {
                                    var normRel = rel.Replace('\\', '/').TrimStart('/');
                                    AddFileEntry(zip, addedEntries, topFolder + "/user_physics_models/" + normRel, fmuFull, result);
                                }
                            }
                        }
                    }

                    // 5. Bundle python_runtime (src/python_runtime/) for zero-config standalone run
                    if (options.IncludePythonRuntime)
                    {
                        var srcRoot = ResolveSrcDirectory(options.SourceRootOverride);
                        var pyRuntime = !string.IsNullOrEmpty(srcRoot) ? Path.Combine(srcRoot, "python_runtime") : "";
                        if (!string.IsNullOrEmpty(pyRuntime) && Directory.Exists(pyRuntime))
                        {
                            AddDirectoryEntries(zip, addedEntries, pyRuntime, topFolder + "/src/python_runtime", result, skipTemp: true);
                            result.RuntimeIncluded = true;
                        }
                    }

                    // 6. Optional run history & source .psbproj
                    if (options.IncludeRunHistory && Directory.Exists(workspace.RunsDir))
                    {
                        AddDirectoryEntries(zip, addedEntries, workspace.RunsDir, topFolder + "/runs", result, skipTemp: true);
                    }
                    if (options.IncludeProjectArchive && !string.IsNullOrWhiteSpace(workspace.ProjectFilePath) && File.Exists(workspace.ProjectFilePath))
                    {
                        AddFileEntry(zip, addedEntries, topFolder + "/" + Path.GetFileName(workspace.ProjectFilePath), workspace.ProjectFilePath, result);
                    }

                    // 7. Launchers + requirements.txt + README
                    var bat = "@echo off\r\n" +
                              "setlocal\r\n" +
                              "cd /d \"%~dp0generated\"\r\n" +
                              "set \"PYTHONPATH=%~dp0src;%~dp0generated;%~dp0components;%~dp0;%PYTHONPATH%\"\r\n" +
                              "python demo_main.py %*\r\n" +
                              "if errorlevel 1 (\r\n" +
                              "  echo Simulation exited with error code %errorlevel%.\r\n" +
                              "  pause\r\n" +
                              ")\r\n";
                    AddTextEntry(zip, addedEntries, topFolder + "/run_simulation.bat", bat, result);

                    var sh = "#!/usr/bin/env bash\n" +
                             "set -e\n" +
                             "ROOT=\"$(cd \"$(dirname \"$0\")\" && pwd)\"\n" +
                             "cd \"$ROOT/generated\"\n" +
                             "export PYTHONPATH=\"$ROOT/src:$ROOT/generated:$ROOT/components:$ROOT:${PYTHONPATH:-}\"\n" +
                             "python3 demo_main.py \"$@\"\n";
                    AddTextEntry(zip, addedEntries, topFolder + "/run_simulation.sh", sh, result);

                    AddTextEntry(zip, addedEntries, topFolder + "/requirements.txt", "numpy>=1.24\nmatplotlib>=3.7\n", result);

                    var manifest = workspace.LoadManifest();
                    var readme = BuildReadmeText(workspace, manifest, result);
                    AddTextEntry(zip, addedEntries, topFolder + "/README_SIMULATION.txt", readme, result);
                }

                if (File.Exists(fullZipPath)) File.Delete(fullZipPath);
                File.Move(tmpZip, fullZipPath);
                result.BundledScripts = result.BundledScripts.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return result;
            }
            catch
            {
                try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
                throw;
            }
        }

        public static string MakePortableMainScript(string scriptText, ISet<string> bundledPowersimNames)
        {
            if (string.IsNullOrEmpty(scriptText)) return "";
            var nl = scriptText.Contains("\r\n") ? "\r\n" : "\n";

            // Rewrite generated_path assignments when the controller file is bundled under generated/
            var updated = GeneratedPathAssignRegex.Replace(scriptText, m =>
            {
                var raw = m.Groups[3].Value.Replace("\\\\", "\\");
                var fileName = Path.GetFileName(raw);
                if (!string.IsNullOrEmpty(fileName) && bundledPowersimNames != null && bundledPowersimNames.Contains(fileName))
                {
                    var safeName = fileName.Replace("\\", "\\\\").Replace("\"", "\\\"");
                    return m.Groups[1].Value + $"_psb_os.path.join(_psb_here, \"{safeName}\")";
                }
                return m.Value;
            });

            if (updated.Contains("import os as _psb_os"))
                return updated;

            var bootstrap =
                "import os as _psb_os, sys as _psb_sys" + nl +
                "_psb_here = _psb_os.path.dirname(_psb_os.path.abspath(__file__))" + nl +
                "_psb_root = _psb_os.path.dirname(_psb_here)" + nl +
                "for _psb_p in (_psb_here, _psb_root, _psb_os.path.join(_psb_root, \"src\"), _psb_os.path.join(_psb_root, \"components\"), _psb_os.path.join(_psb_root, \"user_components\")):" + nl +
                "    if _psb_os.path.isdir(_psb_p) and _psb_p not in _psb_sys.path:" + nl +
                "        _psb_sys.path.insert(0, _psb_p)" + nl + nl;

            // Insert strictly AFTER any leading docstring/comments and `from __future__ import ...`
            var lines = updated.Replace("\r\n", "\n").Split('\n').ToList();
            int insertIdx = 0;
            bool inDocstring = false;
            for (int i = 0; i < lines.Count; i++)
            {
                var trimmed = lines[i].Trim();
                if (i == 0 && (trimmed.StartsWith("\"\"\"") || trimmed.StartsWith("'''")))
                {
                    var quote = trimmed.StartsWith("\"\"\"") ? "\"\"\"" : "'''";
                    if (trimmed.Length == 3 || !trimmed.Substring(3).Contains(quote))
                    {
                        inDocstring = true;
                        insertIdx = i + 1;
                        continue;
                    }
                    insertIdx = i + 1;
                    continue;
                }
                if (inDocstring)
                {
                    insertIdx = i + 1;
                    if (trimmed.Contains("\"\"\"") || trimmed.Contains("'''"))
                        inDocstring = false;
                    continue;
                }
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("#") || trimmed.StartsWith("from __future__"))
                {
                    insertIdx = i + 1;
                    continue;
                }
                break;
            }

            var bootLines = bootstrap.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            lines.InsertRange(insertIdx, bootLines);
            lines.Insert(insertIdx + bootLines.Length, "");
            return string.Join(nl, lines);
        }

        private static string ResolveReferencedFile(string rawPath, ProjectSimulationWorkspace workspace)
        {
            var fileName = Path.GetFileName(rawPath);
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(fileName))
            {
                candidates.Add(Path.Combine(workspace.GeneratedDir, fileName));
                candidates.Add(Path.Combine(workspace.ComponentsDir, fileName));
            }
            if (Path.IsPathRooted(rawPath))
            {
                candidates.Add(rawPath);
            }
            else
            {
                candidates.Add(Path.Combine(workspace.RootDir, rawPath));
                candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), rawPath));
            }
            var repo = FindRepoRoot();
            if (!string.IsNullOrEmpty(repo))
            {
                if (!Path.IsPathRooted(rawPath)) candidates.Add(Path.Combine(repo, rawPath));
                if (!string.IsNullOrEmpty(fileName)) candidates.Add(Path.Combine(repo, "generated", fileName));
            }

            foreach (var c in candidates)
            {
                if (!string.IsNullOrWhiteSpace(c) && File.Exists(c))
                    return Path.GetFullPath(c);
            }
            return "";
        }

        private static void AddFileEntry(
            ZipArchive zip,
            HashSet<string> addedEntries,
            string entryPath,
            string sourceFile,
            SimulationZipResult result)
        {
            var norm = entryPath.Replace('\\', '/');
            if (!addedEntries.Add(norm)) return;
            zip.CreateEntryFromFile(sourceFile, norm, CompressionLevel.Optimal);
            result.FileCount++;
            try { result.TotalUncompressedBytes += new FileInfo(sourceFile).Length; } catch { }
        }

        private static void AddTextEntry(
            ZipArchive zip,
            HashSet<string> addedEntries,
            string entryPath,
            string content,
            SimulationZipResult result)
        {
            var norm = entryPath.Replace('\\', '/');
            if (!addedEntries.Add(norm)) return;
            var entry = zip.CreateEntry(norm, CompressionLevel.Optimal);
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content ?? "");
            using (var es = entry.Open())
                es.Write(bytes, 0, bytes.Length);
            result.FileCount++;
            result.TotalUncompressedBytes += bytes.Length;
        }

        private static void AddDirectoryEntries(
            ZipArchive zip,
            HashSet<string> addedEntries,
            string srcDir,
            string zipPrefix,
            SimulationZipResult result,
            bool skipTemp)
        {
            if (string.IsNullOrWhiteSpace(srcDir) || !Directory.Exists(srcDir)) return;
            foreach (var file in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(srcDir, file).Replace('\\', '/');
                if (rel.IndexOf("__pycache__/", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var name = Path.GetFileName(file);
                if (name.EndsWith(".pyc", StringComparison.OrdinalIgnoreCase)) continue;
                if (skipTemp && name.StartsWith("temp_", StringComparison.OrdinalIgnoreCase)) continue;
                AddFileEntry(zip, addedEntries, zipPrefix.TrimEnd('/') + "/" + rel, file, result);
            }
        }

        private static string ResolveSrcDirectory(string overrideDir)
        {
            if (!string.IsNullOrWhiteSpace(overrideDir) && Directory.Exists(overrideDir))
                return Path.GetFullPath(overrideDir);

            foreach (var start in new[] { Directory.GetCurrentDirectory(), AppDomain.CurrentDomain.BaseDirectory })
            {
                var dir = start;
                while (!string.IsNullOrEmpty(dir))
                {
                    var candidate = Path.Combine(dir, "src");
                    if (Directory.Exists(Path.Combine(candidate, "python_runtime")))
                        return Path.GetFullPath(candidate);
                    var parent = Path.GetDirectoryName(dir);
                    if (parent == dir) break;
                    dir = parent;
                }
            }
            return "";
        }

        private static string ResolvePhysicsModelsRoot()
        {
            if (!string.IsNullOrWhiteSpace(AppSettings.UserPhysicsModelsRoot) && Directory.Exists(AppSettings.UserPhysicsModelsRoot))
                return AppSettings.UserPhysicsModelsRoot;
            var repo = FindRepoRoot();
            if (!string.IsNullOrEmpty(repo))
            {
                var p = Path.Combine(repo, "user_physics_models");
                if (Directory.Exists(p)) return p;
            }
            return "";
        }

        private static string FindGlobalSubdir(string relPath)
        {
            foreach (var start in new[] { Directory.GetCurrentDirectory(), FindRepoRoot() })
            {
                if (string.IsNullOrWhiteSpace(start)) continue;
                var p = Path.Combine(start, relPath);
                if (Directory.Exists(p)) return p;
            }
            return "";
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

        private static string BuildReadmeText(
            ProjectSimulationWorkspace workspace,
            RunManifest manifest,
            SimulationZipResult result)
        {
            var sb = new StringBuilder();
            sb.AppendLine("PowerSimBuilder Portable Simulation Archive");
            sb.AppendLine("==========================================");
            sb.AppendLine($"Project Name : {workspace.ProjectName}");
            sb.AppendLine($"Exported At  : {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}");
            if (manifest != null)
            {
                sb.AppendLine($"t_end (s)    : {manifest.TEnd.ToString(CultureInfo.InvariantCulture)}");
                sb.AppendLine($"Canvas Hash  : {manifest.CanvasHash}");
                sb.AppendLine($"Script SHA256: {manifest.CurrentScriptSha256}");
                if (!string.IsNullOrEmpty(manifest.LastRunAtUtc))
                    sb.AppendLine($"Last Run UTC : {manifest.LastRunAtUtc} (exit={manifest.LastRunExitCode})");
            }
            sb.AppendLine();
            sb.AppendLine("How to Reproduce:");
            sb.AppendLine("1. Install Python 3.10+ with dependencies: pip install -r requirements.txt");
            sb.AppendLine("2. Windows: double-click run_simulation.bat (or run `python generated/demo_main.py`)");
            sb.AppendLine("3. Linux/macOS: ./run_simulation.sh (or `python3 generated/demo_main.py`)");
            sb.AppendLine();
            sb.AppendLine("Bundled Scripts:");
            foreach (var s in result.BundledScripts)
                sb.AppendLine("  - " + s);
            return sb.ToString();
        }
    }
}
