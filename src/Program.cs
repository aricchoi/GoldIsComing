using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace GoldIsComing
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            NativeWin32.EnablePhysicalPixels();
            bool smoke = args.Length == 2 && args[0] == "--smoke-test";
            try
            {
                if (!smoke && args.Length != 0)
                    throw new ArgumentException("用法：GoldIsComing.exe [--smoke-test <png_path>]");
                string smokePath = smoke ? Path.GetFullPath(args[1]) : null;
                if (smokePath != null && (!string.Equals(Path.GetExtension(smokePath), ".png", StringComparison.OrdinalIgnoreCase)
                    || !Directory.Exists(Path.GetDirectoryName(smokePath))))
                    throw new ArgumentException("烟雾测试需要一个既有目录中的 PNG 路径。");

                using (Mutex single = new Mutex(false, @"Local\GoldIsComing.DesktopRain"))
                {
                    bool acquired;
                    try { acquired = single.WaitOne(0); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                    {
                        Console.Error.WriteLine("GoldIsComing is already running in this Windows session.");
                        return smoke ? 3 : 0;
                    }
                    try
                    {
                        Application.EnableVisualStyles();
                        Application.SetCompatibleTextRenderingDefault(false);
                        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                        using (TrayAndApp app = new TrayAndApp(smokePath))
                        {
                            Application.Run(app);
                            if (app.Failure != null)
                                throw new InvalidOperationException("叠层运行失败。", app.Failure);
                        }
                    }
                    finally
                    {
                        single.ReleaseMutex();
                    }
                }
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                if (!smoke)
                    MessageBox.Show(error.GetBaseException().Message, "工位暴富雨", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }
    }
}

