using System.IO;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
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

    /// <param name="resetOnNavigate">false pour une fenêtre de pub ou une fenêtre cachée : sa navigation ne doit JAMAIS
    /// effacer les vidéos déjà trouvées (c'était le bug : chaque pub ouverte vidait la liste → « 0 flux vus »).</param>
    public void Attach(CoreWebView2 core, bool resetOnNavigate = true)
    {
        if (resetOnNavigate) core.NavigationStarting += (_, e) => { if (!e.IsRedirected) Reset(e.Uri); };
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

    /// <summary>Vidéo trouvée autrement (lue dans la page du lecteur) : ajoutée comme si elle était passée sur le réseau.</summary>
    public void AddFound(string url, MediaKind kind, string referer)
    {
        var info = new MediaInfo { Url = url, Kind = kind, Referer = referer, PageUrl = PageUrl, Height = UrlTools.QualityIn(url) };
        lock (_lock)
        {
            if (_found.Any(m => m.Url == url)) return;
            _found.Add(info);
        }
        try { Found?.Invoke(info); } catch { }
    }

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

        NetLog.Add(type, url, Header(resp.Headers, "Content-Length"));
        MediaKind kind = MediaKind.Unknown;
        if (path.EndsWith(".m3u8") || type.Contains("mpegurl")) kind = MediaKind.Hls;
        else if (path.EndsWith(".mpd") || type.Contains("dash+xml")) kind = MediaKind.Dash;
        else if (type.StartsWith("video/") && !type.Contains("mp2t") || path.EndsWith(".mp4") || path.EndsWith(".webm") || path.EndsWith(".mkv"))
        {
            if (path.EndsWith(".ts") || path.EndsWith(".m4s")) return; // morceaux de flux
            kind = MediaKind.Direct;
        }
        if (kind == MediaKind.Unknown)
        {
            // playlist HLS déguisée (servie en text/plain, octet-stream, .txt, .png…) : on lit le début de la réponse
            bool maybe = type.Length == 0 || type.Contains("text/plain") || type.Contains("octet-stream") || type.Contains("binary") || type.Contains("x-mpeg") || type.Contains("vnd.") || type.StartsWith("image/") && !path.Contains("/thumb");
            if (maybe && !Regex.IsMatch(path, @"\.(css|js|woff2?|ttf|svg|ico|ts|m4s|aac)$")) _ = SniffBodyAsync(e, url);
            return;
        }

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

    private async Task SniffBodyAsync(CoreWebView2WebResourceResponseReceivedEventArgs e, string url)
    {
        try
        {
            long len = 0;
            long.TryParse(Header(e.Response.Headers, "Content-Length"), out len);
            if (len > 3_000_000) return;
            using var st = await e.Response.GetContentAsync();
            if (st == null) return;
            var buf = new byte[64];
            int n = await st.ReadAsync(buf, 0, buf.Length);
            string head = System.Text.Encoding.UTF8.GetString(buf, 0, n).TrimStart('\uFEFF', ' ', '\r', '\n');
            if (!head.StartsWith("#EXTM3U")) return;
            string referer = "";
            try { if (e.Request.Headers.Contains("Referer")) referer = e.Request.Headers.GetHeader("Referer"); } catch { }
            var info = new MediaInfo { Url = url, Kind = MediaKind.Hls, Referer = referer, PageUrl = PageUrl, Height = UrlTools.QualityIn(url) };
            lock (_lock)
            {
                if (_found.Any(m => Key(m.Url) == Key(url))) return;
                _found.Add(info);
            }
            Found?.Invoke(info);
        }
        catch { }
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


/// <summary>Journal réseau léger (Logs\reseau.log) : ce que les lecteurs chargent, pour diagnostiquer un site qui « ne trouve rien ».</summary>
public static class NetLog
{
    private static readonly object Gate = new();
    private static int _lines;
    public static void Add(string type, string url, string len)
    {
        if (type.StartsWith("text/html") || type.StartsWith("text/css") || type.Contains("javascript") || type.Contains("font") || type.Contains("svg")
            || type.StartsWith("image/") && (!long.TryParse(len, out long l) || l < 50_000)) return;
        if (_lines > 3000) return;
        try
        {
            string u = url.Length > 220 ? url[..220] : url;
            lock (Gate)
            {
                _lines++;
                Directory.CreateDirectory(StartupLogger.LogDirectory);
                string f = Path.Combine(StartupLogger.LogDirectory, "reseau.log");
                if (_lines == 1 && File.Exists(f)) File.Delete(f); // un journal neuf à chaque lancement
                File.AppendAllText(f, $"{DateTime.Now:HH:mm:ss} {type,-28} {len,10} {u}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
