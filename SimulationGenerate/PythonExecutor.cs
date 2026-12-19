using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    /// <summary>
    /// Pythonスクリプト実行クラス
    /// </summary>
    public class PythonExecutor
    {
        /// <summary>
        /// Pythonスクリプトを実行するメソッドのデリゲート
        /// </summary>
        /// <param name="scriptPath">実行するPythonスクリプトのパス</param>
        /// <returns>実行が成功した場合はtrue、失敗した場合はfalse</returns>
        public delegate bool ExecutePythonScriptDelegate(string scriptPath);

        /// <summary>
        /// Python実行メソッド
        /// </summary>
        public ExecutePythonScriptDelegate ExecuteMethod { get; private set; }

        // Task 3-C-12: 実行中プロセスの参照（HasExited で生存判定）
        private static Process _lastProcess = null;

        private readonly StringBuilder _stdoutBuffer = new StringBuilder();
        private readonly StringBuilder _stderrBuffer = new StringBuilder();

        /// <summary>
        /// コンストラクタ
        /// </summary>
        public PythonExecutor(ExecutePythonScriptDelegate executeMethod = null)
        {
            ExecuteMethod = executeMethod ?? DefaultExecutePythonScript;
        }

        /// <summary>
        /// Returns true if "python" is available on PATH.
        /// </summary>
        public static bool IsPythonAvailable()
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("python", "--version")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using var p = System.Diagnostics.Process.Start(psi);
                if (p == null) return false;
                p.WaitForExit(3000);
                return p.HasExited && p.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// デフォルトのPython実行メソッド（Processを使用）
        /// </summary>
        private bool DefaultExecutePythonScript(string scriptPath)
        {
            try
            {
                if (!File.Exists(scriptPath))
                {
                    MessageBox.Show(I18n.T("PythonExecutor.MsgScriptNotFound", scriptPath), I18n.T("Common.MsgTitleError"),
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }

                var process = new Process();
                process.StartInfo.FileName = "python";
                process.StartInfo.Arguments = $"\"{scriptPath}\"";
                process.StartInfo.UseShellExecute = false;
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.RedirectStandardError = true;
                process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
                process.StartInfo.StandardErrorEncoding = Encoding.UTF8;
                process.StartInfo.CreateNoWindow = true;
                process.StartInfo.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
                process.StartInfo.EnvironmentVariables["PYTHONUTF8"] = "1";

                // Task 3-C-11: GUI 起動時の作業ディレクトリ
                var scriptDir = Path.GetDirectoryName(scriptPath);
                if (!string.IsNullOrEmpty(scriptDir))
                    process.StartInfo.WorkingDirectory = scriptDir;

                // Task 3-C-11: PYTHONPATH に src/ を追加
                var (useAgg, useLiveStream, usePyLivePlot, suppressFinalShow) = ResolvePlotEnvironment(
                    scriptPath, EnableLiveMonitor, EnablePythonLivePlot, ForceHeadlessBackend);

                if (useAgg)
                {
                    process.StartInfo.EnvironmentVariables["MPLBACKEND"] = "Agg";
                }
                if (useLiveStream)
                {
                    process.StartInfo.EnvironmentVariables["PSB_LIVE_STREAM"] = "1";
                }
                if (usePyLivePlot)
                {
                    process.StartInfo.EnvironmentVariables["PSB_LIVE_PLOT"] = "1";
                }
                if (suppressFinalShow)
                {
                    process.StartInfo.EnvironmentVariables["PSB_SUPPRESS_FINAL_SHOW"] = "1";
                }

                var pathEntries = new System.Collections.Generic.List<string>();
                void AddPyPath(string dirPath)
                {
                    if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath)) return;
                    var full = Path.GetFullPath(dirPath);
                    foreach (var p in pathEntries)
                        if (string.Equals(p, full, StringComparison.OrdinalIgnoreCase)) return;
                    pathEntries.Add(full);
                }

                AddPyPath(scriptDir);
                var projRoot = !string.IsNullOrWhiteSpace(ProjectDirectory)
                    ? ProjectDirectory
                    : (!string.IsNullOrEmpty(scriptDir) &&
                       string.Equals(Path.GetFileName(scriptDir), "generated", StringComparison.OrdinalIgnoreCase)
                        ? Path.GetDirectoryName(scriptDir)
                        : null);
                if (!string.IsNullOrEmpty(projRoot))
                {
                    AddPyPath(projRoot);
                    AddPyPath(Path.Combine(projRoot, "components"));
                }

                var srcDir = FindSrcDirectory();
                AddPyPath(srcDir);
                if (!string.IsNullOrEmpty(srcDir))
                {
                    var repoRoot = Path.GetDirectoryName(srcDir);
                    AddPyPath(repoRoot);
                    if (!string.IsNullOrEmpty(repoRoot))
                        AddPyPath(Path.Combine(repoRoot, "generated"));
                }

                var existing = Environment.GetEnvironmentVariable("PYTHONPATH") ?? "";
                if (!string.IsNullOrEmpty(existing))
                {
                    foreach (var part in existing.Split(Path.PathSeparator))
                    {
                        if (!string.IsNullOrWhiteSpace(part))
                            pathEntries.Add(part);
                    }
                }
                if (pathEntries.Count > 0)
                {
                    process.StartInfo.EnvironmentVariables["PYTHONPATH"] =
                        string.Join(Path.PathSeparator.ToString(), pathEntries);
                }
                try
                {
                    _controlFilePath = Path.Combine(Path.GetTempPath(), $"psb_ctrl_{Guid.NewGuid():N}.txt");
                    File.WriteAllText(_controlFilePath, "run");
                    process.StartInfo.EnvironmentVariables["PSB_CONTROL_FILE"] = _controlFilePath;
                    _eventQueueFilePath = _controlFilePath + ".events";
                    File.WriteAllText(_eventQueueFilePath, "");
                    process.StartInfo.EnvironmentVariables["PSB_EVENT_QUEUE_FILE"] = _eventQueueFilePath;
                    if (EventSchedule != null)
                    {
                        string schedPath = _controlFilePath + ".schedule.json";
                        File.WriteAllText(schedPath, System.Text.Json.JsonSerializer.Serialize(EventSchedule), Encoding.UTF8);
                        process.StartInfo.EnvironmentVariables["PSB_EVENT_SCHEDULE_FILE"] = schedPath;
                    }
                }
                catch { }
                IsPaused = false;
                _stderrBuffer.Clear();
                _stdoutBuffer.Clear();
                LastOutput = "";
                LastExitCode = null;

                process.OutputDataReceived += (s, e) => ProcessStdoutLine(e.Data);

                process.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        lock (_stderrBuffer) { _stderrBuffer.AppendLine(e.Data); }
                        if (!SilentMode) Console.WriteLine($"エラー: {e.Data}");
                    }
                };

                process.EnableRaisingEvents = true;
                process.Exited += (s, e) =>
                {
                    try
                    {
                        var exitCode = -1;
                        try { exitCode = process.ExitCode; } catch { }

                        string errTail;
                        lock (_stderrBuffer) { errTail = _stderrBuffer.ToString(); }
                        string outAll;
                        lock (_stdoutBuffer) { outAll = _stdoutBuffer.ToString(); }
                        try { LastOutput = outAll + errTail; } catch { }
                        LastExitCode = exitCode;

                        var msg = exitCode == 0
                            ? I18n.T("PythonExecutor.MsgCompleted") : I18n.T("PythonExecutor.MsgExitedWithCode", exitCode) + "" +
                              (string.IsNullOrEmpty(errTail)
                                  ? ""
                                  : errTail.Substring(0, Math.Min(500, errTail.Length)));

                        try
                        {
                            var cf = _controlFilePath;
                            if (!string.IsNullOrEmpty(cf) && File.Exists(cf)) File.Delete(cf);
                        }
                        catch { }
                        IsPaused = false;
                        try { Completed?.Invoke(exitCode == 0, exitCode, errTail); } catch { }
                        if (!SilentMode && Application.OpenForms.Count > 0)
                        {
                            var form = Application.OpenForms[0];
                            form.BeginInvoke((Action)(() =>
                                MessageBox.Show(msg, I18n.T("Common.MsgTitleInfo"),
                                    MessageBoxButtons.OK,
                                    exitCode == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning)));
                        }
                    }
                    catch { /* best-effort */ }
                };

                _lastProcess = process;
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                return true;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 2)
            {
                MessageBox.Show(I18n.T("PythonExecutor.MsgPythonNotFound"),
                    I18n.T("Common.MsgTitleError"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            catch (Exception ex)
            {
                MessageBox.Show(I18n.T("PythonExecutor.MsgExecFail", ex.Message),
                    I18n.T("Common.MsgTitleError"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        /// <summary>
        /// Pythonスクリプトを実行する
        /// Task 3-C-12: HasExited ベースの二重起動防止（フラグ固着なし）
        /// </summary>
        /// <summary>
        /// Headless/test mode: suppresses MessageBox popups (Exited notification,
        /// "still running") and sets MPLBACKEND=Agg to avoid plt.show() hanging.
        /// </summary>
        public bool SilentMode { get; set; } = false;

        /// <summary>
        /// Force matplotlib Agg backend (headless). Used by xUnit/CLI.
        /// GUI Run keeps this false so plt.show() opens a window.
        /// </summary>
        public bool ForceHeadlessBackend { get; set; } = false;

        /// <summary>
        /// Per-project root directory (parent of generated/, components/, user_components/).
        /// Added to PYTHONPATH before global fallbacks so per-project modules win.
        /// </summary>
        public string ProjectDirectory { get; set; } = "";

        /// <summary>
        /// Raised when a Python run completes (success, exitCode, stderrTail).
        /// </summary>
        public event Action<bool, int, string>? Completed;
        public event Action<string> LivePacketReceived;
        public bool EnableLiveMonitor { get; set; } = true;
        public bool EnablePythonLivePlot { get; set; } = false;

        /// <summary>
        /// Last process stdout+stderr captured by the OutputDataReceived/ErrorDataReceived handlers.
        /// Useful for diagnosing headless runs.
        /// </summary>
        public string LastOutput { get; private set; } = "";

        /// <summary>
        /// Last Python process exit code. Null means not yet collected.
        /// </summary>
        public int? LastExitCode { get; private set; }

        public bool ProcessStdoutLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return false;
            if (line.StartsWith("PSB_LIVE:", StringComparison.Ordinal))
            {
                var payload = line.Substring("PSB_LIVE:".Length);
                try { LivePacketReceived?.Invoke(payload); } catch { }
                return true;
            }
            lock (_stdoutBuffer)
            {
                _stdoutBuffer.AppendLine(line);
                LastOutput = _stdoutBuffer.ToString();
            }
            if (!SilentMode) Console.WriteLine($"出力: {line}");
            return false;
        }

        internal bool Test_ProcessStdoutLine(string line) => ProcessStdoutLine(line);

        private string _controlFilePath = "";
        public bool IsPaused { get; private set; }
        public bool IsRunning
        {
            get
            {
                var p = _lastProcess;
                if (p == null) return false;
                try { return !p.HasExited; }
                catch { return false; }
            }
        }

        private string _eventQueueFilePath = "";
        public System.Collections.Generic.List<EventScheduleEntry> EventSchedule { get; set; }

        private void WriteControlCommand(string cmd)
        {
            var cf = _controlFilePath;
            if (string.IsNullOrEmpty(cf)) return;
            try { File.WriteAllText(cf, cmd); } catch { }
        }

        public void SendLiveEvent(string layer, string eventName, string targetComponent = "")
        {
            var ef = _eventQueueFilePath;
            if (string.IsNullOrEmpty(ef) || string.IsNullOrWhiteSpace(eventName)) return;
            try
            {
                string json = System.Text.Json.JsonSerializer.Serialize(new
                {
                    kind = "event",
                    target = targetComponent ?? "",
                    layer = layer ?? "",
                    @event = eventName,
                });
                File.AppendAllText(ef, json + "\n", new UTF8Encoding(false));
            }
            catch { }
        }

        public void SendLiveInput(string targetComponent, string portName, double value)
        {
            var ef = _eventQueueFilePath;
            if (string.IsNullOrEmpty(ef) || string.IsNullOrWhiteSpace(targetComponent) || string.IsNullOrWhiteSpace(portName)) return;
            try
            {
                string json = System.Text.Json.JsonSerializer.Serialize(new
                {
                    kind = "input",
                    target = targetComponent,
                    port = portName,
                    value,
                });
                File.AppendAllText(ef, json + "\n", new UTF8Encoding(false));
            }
            catch { }
        }

        public void SendLiveGlobal(string varName, double value)
        {
            var ef = _eventQueueFilePath;
            if (string.IsNullOrEmpty(ef) || string.IsNullOrWhiteSpace(varName)) return;
            try
            {
                string json = System.Text.Json.JsonSerializer.Serialize(new
                {
                    kind = "global",
                    port = varName,
                    value,
                });
                File.AppendAllText(ef, json + "\n", new UTF8Encoding(false));
            }
            catch { }
        }

        public void SendLiveEntry(EventScheduleEntry entry)
        {
            if (entry == null) return;
            string kind = (entry.Kind ?? "event").ToLowerInvariant();
            if (kind == "input")
                SendLiveInput(entry.TargetComponent, entry.PortName, entry.Value);
            else if (kind == "global")
                SendLiveGlobal(!string.IsNullOrWhiteSpace(entry.PortName) ? entry.PortName : entry.EventName, entry.Value);
            else
                SendLiveEvent(entry.Layer, entry.EventName, entry.TargetComponent);
        }

        public void PauseCurrentProcess()
        {
            if (!IsRunning) return;
            WriteControlCommand("pause");
            IsPaused = true;
        }

        public void ResumeCurrentProcess()
        {
            WriteControlCommand("run");
            IsPaused = false;
        }

        public bool StopCurrentProcess()
        {
            var p = _lastProcess;
            if (p == null) return false;
            IsPaused = false;
            WriteControlCommand("stop");
            try
            {
                if (!p.HasExited)
                {
                    System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            if (!p.WaitForExit(1500) && !p.HasExited)
                                p.Kill(true);
                        }
                        catch { }
                    });
                    return true;
                }
            }
            catch { }
            return false;
        }

        public bool StopAndWaitForExit(int timeoutMs = 3000)
        {
            var p = _lastProcess;
            if (p == null) return true;
            IsPaused = false;
            WriteControlCommand("stop");
            try
            {
                if (!p.WaitForExit(timeoutMs) && !p.HasExited)
                {
                    p.Kill(true);
                    p.WaitForExit(1000);
                }
                return p.HasExited;
            }
            catch { return true; }
        }

        public bool Run(string scriptPath)
        {
            // 前回プロセスがまだ生きていれば拒否。終了していれば許可。
            var prev = _lastProcess;
            if (prev != null)
            {
                bool alive;
                try { alive = !prev.HasExited; }
                catch { alive = false; }  // 破棄済み等は終了扱い
                if (alive)
                {
                    if (!SilentMode)
                    {
                        MessageBox.Show(
                            I18n.T("PythonExecutor.MsgStillRunning"),
                            I18n.T("Common.MsgTitleInfo"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    return false;
                }
            }
            return ExecuteMethod(scriptPath);
        }

        /// <summary>
        /// Wait for the last started Python process to exit.
        /// Returns true if the process exited with code 0 within timeout.
        /// GUI path uses the Exited event (async); this method is for tests.
        /// </summary>
        public bool WaitForExit(int timeoutMs = 60000)
        {
            var p = _lastProcess;
            if (p == null) return false;
            try
            {
                if (!p.HasExited)
                {
                    if (!p.WaitForExit(timeoutMs)) return false;
                }
                // Wait for asynchronous stdout/stderr event handlers to drain.
                p.WaitForExit();
                lock (_stdoutBuffer) { LastOutput = _stdoutBuffer.ToString(); }
                lock (_stderrBuffer) { LastOutput += _stderrBuffer.ToString(); }
                LastExitCode = p.ExitCode;
                return LastExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// exe から上方探索して "src/python_runtime" を含む "src" ディレクトリを返す。
        /// 見つからなければ null。
        /// </summary>
        internal static (bool UseAgg, bool UseLiveStream, bool UsePythonLivePlot, bool SuppressFinalShow)
            ResolvePlotEnvironment(string scriptPath, bool enableLiveMonitor, bool enablePythonLivePlot, bool forceHeadlessBackend)
        {
            bool scriptHasLivePlot = false;
            try
            {
                if (!string.IsNullOrWhiteSpace(scriptPath) && File.Exists(scriptPath))
                {
                    var scriptText = File.ReadAllText(scriptPath, Encoding.UTF8);
                    scriptHasLivePlot = scriptText.Contains("LivePlotSession", StringComparison.Ordinal)
                                     || scriptText.Contains("PSB_LIVE:", StringComparison.Ordinal);
                }
            }
            catch { }

            bool useLiveMonitorEnv = enableLiveMonitor && scriptHasLivePlot && !forceHeadlessBackend;
            bool usePythonLivePlotEnv = enablePythonLivePlot && scriptHasLivePlot && !forceHeadlessBackend;
            bool useAgg = forceHeadlessBackend || (useLiveMonitorEnv && !usePythonLivePlotEnv);
            bool suppressFinalShow = (useLiveMonitorEnv || usePythonLivePlotEnv) && !forceHeadlessBackend;
            return (useAgg, useLiveMonitorEnv, usePythonLivePlotEnv, suppressFinalShow);
        }

        private static string FindSrcDirectory()
        {
            try
            {
                var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                while (dir != null)
                {
                    var candidate = Path.Combine(dir.FullName, "src");
                    if (Directory.Exists(candidate)
                        && Directory.Exists(Path.Combine(candidate, "python_runtime")))
                        return candidate;
                    dir = dir.Parent;
                }
            }
            catch { /* best-effort */ }
            return null;
        }
    }
}