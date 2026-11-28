using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EpisodeSearchVideo.Services;
using EpisodeSearchVideo.UI;

namespace EpisodeSearchVideo;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, "EpisodeSearchVideo_SingleInstance", out bool first);
        if (!first) { MessageBox.Show("Episode Search Video est déjà ouvert.", "Episode Search Video"); return; }
        StartupLogger.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => StartupLogger.Log("UI", e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { StartupLogger.Log("TASK", e.Exception); e.SetObserved(); };
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.Run(new MainForm());
    }
}
