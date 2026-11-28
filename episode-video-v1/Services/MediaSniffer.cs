using System;
using System.Collections.Generic;
using System.Linq;
using EpisodeSearchVideo.Models;
using Microsoft.Web.WebView2.Core;

namespace EpisodeSearchVideo.Services;

/// <summary>Capture les flux vidéo (MP4, HLS, DASH) chargés par une page, iframes comprises — comme IDM.</summary>
public sealed class MediaSniffer
{
    private readonly object _lock = new();
    private readonly List<MediaInfo> _found = new();
    private static readonly string[] AdHints = { "doubleclick", "googlesyndication", "adserver", "/ads/", "advert", "preroll", "vast", "imasdk", "popads", "exoclick", "juicyads" };

    public event Action<MediaInfo>? Found;
    public string PageUrl { get; private set; } = "";

    public void Attach(CoreWebView2 core)
    {
        core.NavigationStarting += (_, e) => { if (!e.IsRedirected) Reset(e.Uri); };
        core.WebResourceResponseReceived += (_, e) =>
        {
            try { Inspect(e); } catch { }
        };
    }

    public void Reset(string page)
    {
        lock (_lock) { _found.Clear(); PageUrl = page; }
    }

    public List<MediaInfo> Snapshot() { lock (_lock) return _found.ToList(); }

    private void Inspect(CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        string url = e.Request.Uri;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        string lower = url.ToLowerInvariant();
        if (AdHints.Any(lower.Contains)) return;
        var resp = e.Response;
        if (resp == null || resp.StatusCode >= 400) return;
        string type = Header(resp.Headers, "Content-Type").ToLowerInvariant();
        string path = new Uri(url).AbsolutePath.ToLowerInvariant();

        MediaKind kind = MediaKind.Unknown;
        if (path.EndsWith(".m3u8") || type.Contains("mpegurl")) kind = MediaKind.Hls;
        else if (path.EndsWith(".mpd") || type.Contains("dash+xml")) kind = MediaKind.Dash;
        else if (type.StartsWith("video/") && !type.Contains("mp2t") || path.EndsWith(".mp4") || path.EndsWith(".webm") || path.EndsWith(".mkv"))
        {
            if (path.EndsWith(".ts") || path.EndsWith(".m4s")) return; // morceaux de flux
            kind = MediaKind.Direct;
        }
        if (kind == MediaKind.Unknown) return;

        long size = 0;
        string range = Header(resp.Headers, "Content-Range");
        if (range.Contains('/') && long.TryParse(range[(range.LastIndexOf('/') + 1)..], out long total)) size = total;
        else if (long.TryParse(Header(resp.Headers, "Content-Length"), out long len)) size = len;
        if (kind == MediaKind.Direct && size > 0 && size < 2_000_000) return; // trop petit : pub / aperçu

        string referer = "";
        try { if (e.Request.Headers.Contains("Referer")) referer = e.Request.Headers.GetHeader("Referer"); } catch { }

        var info = new MediaInfo { Url = url, Kind = kind, Referer = referer, PageUrl = PageUrl, Size = size, Height = UrlTools.QualityIn(url) };
        lock (_lock)
        {
            // même flux (sans paramètres de plage) : on garde la plus grande taille connue
            string key = Key(url);
            var existing = _found.FirstOrDefault(m => Key(m.Url) == key);
            if (existing != null) { if (size > existing.Size) existing.Size = size; return; }
            // un m3u8 « média » chargé après son « master » : on garde le master
            if (kind == MediaKind.Hls && _found.Count(m => m.Kind == MediaKind.Hls) >= 1 && lower.Contains("chunklist")) return;
            _found.Add(info);
        }
        Found?.Invoke(info);
    }

    private static string Key(string url)
    {
        int q = url.IndexOf('?');
        return (q > 0 ? url[..q] : url).ToLowerInvariant();
    }

    private static string Header(CoreWebView2HttpResponseHeaders h, string name)
    {
        try { return h.Contains(name) ? h.GetHeader(name) ?? "" : ""; } catch { return ""; }
    }

    /// <summary>Choisit le meilleur flux pour une qualité voulue (0 = meilleure).</summary>
    public static MediaInfo? Pick(IEnumerable<MediaInfo> list, int quality)
    {
        var all = list.ToList();
        if (all.Count == 0) return null;
        // HLS master > DASH > MP4 le plus gros ; on préfère la qualité exacte si l'URL l'indique
        var exact = all.Where(m => quality > 0 && m.Height == quality).ToList();
        if (exact.Count > 0) return exact.OrderByDescending(m => m.Size).First();
        var hls = all.Where(m => m.Kind == MediaKind.Hls).ToList();
        if (hls.Count > 0) return hls.OrderBy(m => m.Url.Contains("master", StringComparison.OrdinalIgnoreCase) ? 0 : 1).First();
        var direct = all.Where(m => m.Kind == MediaKind.Direct).ToList();
        if (direct.Count > 0)
        {
            if (quality > 0)
            {
                var below = direct.Where(m => m.Height > 0 && m.Height <= quality).OrderByDescending(m => m.Height).FirstOrDefault();
                if (below != null) return below;
            }
            return direct.OrderByDescending(m => m.Size).First();
        }
        return all.First();
    }
}
