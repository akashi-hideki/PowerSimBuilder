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
                process.StartInfo.CreateNoWindow = true;

                // Task 3-C-11: GUI 起動時の作業ディレクトリ
                var scriptDir = Path.GetDirectoryName(scriptPath);
                if (!string.IsNullOrEmpty(scriptDir))
                    process.StartInfo.WorkingDirectory = scriptDir;

                // Task 3-C-11: PYTHONPATH に src/ を追加
                // Force matplotlib Agg backend (headless-safe, avoids plt.show() blocking)
                if (ForceHeadlessBackend)
                {
                    process.StartInfo.EnvironmentVariables["MPLBACKEND"] = "Agg";
                }

                var srcDir = FindSrcDirectory();
                if (!string.IsNullOrEmpty(srcDir))
                {
                    var existing = Environment.GetEnvironmentVariable("PYTHONPATH") ?? "";
                    process.StartInfo.EnvironmentVariables["PYTHONPATH"] =
                        string.IsNullOrEmpty(existing) ? srcDir : srcDir + Path.PathSeparator + existing;
                }
                _stderrBuffer.Clear();
                _stdoutBuffer.Clear();
                LastOutput = "";
                LastExitCode = null;

                process.OutputDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        lock (_stdoutBuffer) { _stdoutBuffer.AppendLine(e.Data); }
                        if (!SilentMode) Console.WriteLine($"出力: {e.Data}");
                    }
                };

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
        /// Raised when a Python run completes (success, exitCode, stderrTail).
        /// </summary>
        public event Action<bool, int, string>? Completed;

        /// <summary>
        /// Last process stdout+stderr captured by the OutputDataReceived/ErrorDataReceived handlers.
        /// Useful for diagnosing headless runs.
        /// </summary>
        public string LastOutput { get; private set; } = "";

        /// <summary>
        /// Last Python process exit code. Null means not yet collected.
        /// </summary>
        public int? LastExitCode { get; private set; }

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