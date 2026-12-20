using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace DjGopStudio
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            this.DispatcherUnhandledException += (s, ev) =>
            {
                LogCrash("UI", ev.Exception);
                ev.Handled = true;
            };

            AppDomain.CurrentDomain.UnhandledException += (s, ev) =>
            {
                LogCrash("AppDomain", ev.ExceptionObject as Exception);
            };

            TaskScheduler.UnobservedTaskException += (s, ev) =>
            {
                LogCrash("Task", ev.Exception);
                ev.SetObserved();
            };
        }

        public static void LogCrash(string source, Exception ex)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "DJ GOP Ovidiu Studio Profesional");
                Directory.CreateDirectory(dir);
                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex?.GetType().Name}: {ex?.Message}\n{ex?.StackTrace}\n---\n";
                File.AppendAllText(Path.Combine(dir, "crash.log"), line);
            }
            catch { }
        }
    }
}
