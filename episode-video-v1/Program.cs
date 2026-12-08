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
        Tools.KillOrphans(); // ffmpeg restés ouverts par une ancienne version : ils bloquaient Windows (0xc0000142)
        Application.ApplicationExit += (_, _) => Tools.KillOrphans();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => StartupLogger.Log("UI", e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { StartupLogger.Log("TASK", e.Exception); e.SetObserved(); };
        // erreur hors de la fenêtre : on écrit un rapport (montré et copiable au prochain démarrage)
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(StartupLogger.LogDirectory, "plantage.txt"),
                    $"Episode Search Video V3.5 • {DateTime.Now:dd/MM/yyyy HH:mm:ss} • Windows {Environment.OSVersion.Version}\r\n{e.ExceptionObject}");
                StartupLogger.Log("PLANTAGE", e.ExceptionObject?.ToString() ?? "?");
            }
            catch { }
        };
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.Run(new MainForm());
    }
}
