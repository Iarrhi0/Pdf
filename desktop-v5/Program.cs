using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ChapterSearchPdf.Services;
using ChapterSearchPdf.UI;

namespace ChapterSearchPdf;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Une seule instance : évite deux files qui écrivent les mêmes fichiers
        using var mutex = new Mutex(true, "ChapterSearchPdfV5_SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("Chapter Search PDF est déjà ouvert.", "Chapter Search PDF", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        StartupLogger.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => StartupLogger.Fatal("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => StartupLogger.Fatal("APPDOMAIN", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, e) => { StartupLogger.Log("TASK", e.Exception); e.SetObserved(); };
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            StartupLogger.Log("BOOT", "V5 démarrage");
            Application.Run(new MainForm());
        }
        catch (Exception ex)
        {
            StartupLogger.Fatal("STARTUP", ex);
        }
    }
}
