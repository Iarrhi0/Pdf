using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EpisodeSearchVideo.Models;

namespace EpisodeSearchVideo.Services;

/// <summary>Vérifie une vidéo détectée : durée, taille (réelle ou estimée), qualité. Une pub courte se voit tout de suite.</summary>
public static class MediaCheck
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly ConcurrentDictionary<string, byte> Running = new();
    private static readonly SemaphoreSlim Gate = new(3, 3);

    public static async Task<bool> RunAsync(MediaInfo m, string userAgent, Tools tools)
    {
        if (m.Checked || !Running.TryAdd(m.Url, 0)) return false;
        await Gate.WaitAsync();
        try
        {
            if (m.Kind == MediaKind.Hls) await Hls(m, userAgent);
            else if (m.Kind == MediaKind.Direct)
            {
                if (m.Size <= 0)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Head, m.Url);
                    Headers(req, m, userAgent);
                    try { using var r = await Http.SendAsync(req); if (r.Content.Headers.ContentLength is long l) m.Size = l; } catch { }
                }
                double d = await tools.DurationAsync(m.Url, m.Referer, userAgent, CancellationToken.None);
                if (d > 0) m.Seconds = d;
            }
            m.Checked = true;
            return true;
        }
        catch { m.Checked = true; return true; }
        finally { Gate.Release(); Running.TryRemove(m.Url, out _); }
    }

    private static void Headers(HttpRequestMessage req, MediaInfo m, string ua)
    {
        if (ua.Length > 0) req.Headers.TryAddWithoutValidation("User-Agent", ua);
        if (m.Referer.Length > 0) req.Headers.TryAddWithoutValidation("Referer", m.Referer);
    }

    private static async Task<string> Get(string url, MediaInfo m, string ua)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        Headers(req, m, ua);
        using var r = await Http.SendAsync(req);
        return await r.Content.ReadAsStringAsync();
    }

    private static async Task Hls(MediaInfo m, string ua)
    {
        string text = await Get(m.Url, m, ua);
        string mediaUrl = m.Url; long bandwidth = 0;
        if (text.Contains("#EXT-X-STREAM-INF"))
        {
            // master : on prend la meilleure variante vidéo
            var lines = text.Split('\n').Select(x => x.Trim()).ToList();
            int bestH = -1;
            for (int i = 0; i < lines.Count - 1; i++)
            {
                if (!lines[i].StartsWith("#EXT-X-STREAM-INF")) continue;
                var bw = Regex.Match(lines[i], @"BANDWIDTH=(\d+)"); var res = Regex.Match(lines[i], @"RESOLUTION=\d+x(\d+)");
                int h = res.Success ? int.Parse(res.Groups[1].Value) : 0;
                lock (m.Variants) if (!m.Variants.Any(v => v.H == h && v.Bw == (bw.Success ? long.Parse(bw.Groups[1].Value) : 0))) m.Variants.Add((h, bw.Success ? long.Parse(bw.Groups[1].Value) : 0));
                string next = lines.Skip(i + 1).FirstOrDefault(x => x.Length > 0 && !x.StartsWith("#")) ?? "";
                if (next.Length == 0 || h < bestH) continue;
                bestH = h; bandwidth = bw.Success ? long.Parse(bw.Groups[1].Value) : 0;
                mediaUrl = new Uri(new Uri(m.Url), next).AbsoluteUri;
            }
            if (bestH > 0 && m.Height == 0) m.Height = bestH;
            text = await Get(mediaUrl, m, ua);
        }
        double secs = Regex.Matches(text, @"#EXTINF:\s*([\d.]+)").Sum(x => double.Parse(x.Groups[1].Value, CultureInfo.InvariantCulture));
        if (secs > 0) m.Seconds = secs;
        if (bandwidth > 0 && secs > 0) { m.Size = (long)(bandwidth / 8.0 * secs); m.SizeEstimated = true; }
        else if (secs > 0)
        {
            // pas de débit annoncé : taille d'un morceau × nombre de morceaux
            var segs = text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0 && !x.StartsWith("#")).ToList();
            if (segs.Count > 0)
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, new Uri(new Uri(mediaUrl), segs[segs.Count / 2]));
                Headers(req, m, ua);
                try { using var r = await Http.SendAsync(req); if (r.Content.Headers.ContentLength is long l) { m.Size = l * segs.Count; m.SizeEstimated = true; } } catch { }
            }
        }
    }
}
