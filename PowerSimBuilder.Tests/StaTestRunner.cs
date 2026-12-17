using System;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace PowerSimBuilder.Tests
{
    /// <summary>
    /// Runs WinForms/GDI+ test bodies on a dedicated STA thread so controls that
    /// create window handles, pump messages, or call DrawToBitmap never deadlock
    /// on xUnit's default MTA threadpool threads.
    /// </summary>
    internal static class StaTestRunner
    {
        public static void Run(Action action, int timeoutMs = 30000)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                action();
                return;
            }

            Exception captured = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();

            if (!thread.Join(timeoutMs))
            {
                throw new TimeoutException($"STA test action timed out after {timeoutMs} ms.");
            }

            if (captured != null)
            {
                ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }
    }
}
