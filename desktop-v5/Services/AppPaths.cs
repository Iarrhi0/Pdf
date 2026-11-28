using System;
using System.IO;

namespace ChapterSearchPdf.Services;

public static class AppPaths
{
    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Données V5 (réglages, file, cache des pages).</summary>
    public static string Data { get; } = Path.Combine(Local, "ChapterSearchPdfV5");
    /// <summary>Profil navigateur partagé avec la V4 : connexions et cookies conservés.</summary>
    public static string WebViewData { get; } = Path.Combine(Local, "ChapterSearchPdfV4", "WebView2");
    public static string LegacyQueue { get; } = Path.Combine(Local, "ChapterSearchPdfV4", "download-queue.json");
    public static string Queue => Path.Combine(Data, "download-queue.json");
    public static string Settings => Path.Combine(Data, "settings.json");
    public static string PageCache => Path.Combine(Data, "PageCache");
    public static string Covers => Path.Combine(Data, "Covers");
    public static string Library => Path.Combine(Data, "library.json");
    public static string UserSources => Path.Combine(Data, "sources.json");

    public static void Ensure()
    {
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(WebViewData);
        Directory.CreateDirectory(PageCache);
        Directory.CreateDirectory(Covers);
    }
}
