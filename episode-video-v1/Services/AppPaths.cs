using System;
using System.IO;

namespace EpisodeSearchVideo.Services;

public static class AppPaths
{
    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string Data { get; } = Path.Combine(Local, "EpisodeSearchVideo");
    public static string WebViewData => Path.Combine(Data, "WebView2");
    public static string Queue => Path.Combine(Data, "download-queue.json");
    public static string Settings => Path.Combine(Data, "settings.json");
    public static string Parts => Path.Combine(Data, "Parts");
    public static string Tools => Path.Combine(Data, "Tools");

    public static void Ensure()
    {
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(WebViewData);
        Directory.CreateDirectory(Parts);
        Directory.CreateDirectory(Tools);
    }
}
