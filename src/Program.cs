using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace HoverBright
{
    static class Program
    {
        public static bool AfterUpdate;

        [STAThread]
        static void Main(string[] args)
        {
            AfterUpdate = args.Contains("--after-update");
            using (var mutex = new Mutex(false, @"Local\HoverBright.SingleInstance"))
            {
                bool owned;
                // 업데이트 직후에는 이전 버전이 끝날 때까지 기다린다
                try { owned = mutex.WaitOne(AfterUpdate ? 15000 : 0); }
                catch (AbandonedMutexException) { owned = true; }
                if (!owned) return;
                try
                {
                    try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { } // Per-monitor v2
                    // 예상 못한 오류로 .NET 오류 대화상자가 뜨지 않게: 기록만 하고 계속 실행
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Application.ThreadException += (s, e) => LogError(e.Exception);
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new App());
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        static void LogError(Exception ex)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Settings.Dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.Dir, "error.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + "v" + Updater.CurrentText + " " + ex + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }
    }
}
