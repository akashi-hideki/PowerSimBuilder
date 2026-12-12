// parts/SubsystemExporter.cs
using System;
using System.Diagnostics;
using System.IO;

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
            int timeoutMs = 60_000)
        {
            if (!File.Exists(psbprojPath))
                throw new FileNotFoundException("psbproj not found", psbprojPath);
            if (string.IsNullOrWhiteSpace(subsystemName))
                throw new ArgumentException("subsystem name is required", nameof(subsystemName));

            Directory.CreateDirectory(outputDir);

            var py = ResolveExporterPath();
            var psi = new ProcessStartInfo
            {
                FileName = "python",
                Arguments =
                    $"\"{py}\" \"{psbprojPath}\" " +
                    $"--name \"{subsystemName}\" " +
                    $"--output \"{outputDir}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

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

        public sealed class ExportResult
        {
            public string PyPath { get; }
            public string YamlPath { get; }
            public string OutputDir { get; }
            public string Stdout { get; }
            public ExportResult(string py, string yaml, string dir, string stdout)
            { PyPath = py; YamlPath = yaml; OutputDir = dir; Stdout = stdout; }
        }
    }
}