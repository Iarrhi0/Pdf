using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EpisodeSearchVideo.Models;

namespace EpisodeSearchVideo.Services;

/// <summary>Tout ce dont un moteur a besoin pour un téléchargement.</summary>
public sealed class DownloadContext
{
    public required DownloadJob Job { get; init; }
    public required HttpClient Http { get; init; }
    public required BandwidthLimiter Limiter { get; init; }
    public required int Connections { get; init; }
    public required string WorkDir { get; init; }
    public required Action<long> OnBytes { get; init; }
    public required Action Notify { get; init; }
    public string Cookie { get; init; } = "";
    public string UserAgent { get; init; } = "";
    public CancellationToken Token { get; init; }

    public HttpRequestMessage Request(string url, long? from = null, long? to = null)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(UserAgent)) r.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        r.Headers.TryAddWithoutValidation("Accept", "*/*");
        r.Headers.TryAddWithoutValidation("Accept-Language", "fr-FR,fr;q=0.9,en;q=0.8");
        string referer = string.IsNullOrEmpty(Job.Referer) ? Job.Url : Job.Referer;
        if (!string.IsNullOrEmpty(referer))
        {
            r.Headers.TryAddWithoutValidation("Referer", referer);
            if (Uri.TryCreate(referer, UriKind.Absolute, out var ru)) r.Headers.TryAddWithoutValidation("Origin", ru.GetLeftPart(UriPartial.Authority));
        }
        if (!string.IsNullOrEmpty(Cookie)) r.Headers.TryAddWithoutValidation("Cookie", Cookie);
        if (from.HasValue) r.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, to);
        return r;
    }
}

/// <summary>
/// Limite les connexions simultanées vers un même serveur, toutes vidéos confondues :
/// trop de connexions font ralentir ou bloquer les hébergeurs (erreurs 429/503, vitesse qui tombe à 0).
/// </summary>
public static class HostGate
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Gates = new();
    public static int PerHost { get; set; } = 12;

    public static async Task<IDisposable> EnterAsync(string url, CancellationToken token)
    {
        string host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "?";
        var sem = Gates.GetOrAdd(host, _ => new SemaphoreSlim(PerHost, PerHost));
        await sem.WaitAsync(token);
        return new Releaser(sem);
    }

    private sealed class Releaser : IDisposable
    {
        private SemaphoreSlim? _s;
        public Releaser(SemaphoreSlim s) => _s = s;
        public void Dispose() { Interlocked.Exchange(ref _s, null)?.Release(); }
    }
}

public sealed class ProtectedMediaException : Exception
{
    public ProtectedMediaException() : base("Vidéo protégée contre la copie (DRM) : téléchargement impossible.") { }
}

public sealed class NeedToolException : Exception
{
    public NeedToolException(string m) : base(m) { }
}

/// <summary>Mesure lissée de la vitesse d'un téléchargement.</summary>
internal sealed class SpeedMeter
{
    private long _last;
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    public void Tick(DownloadJob job)
    {
        double s = _sw.Elapsed.TotalSeconds;
        if (s < 0.8) return;
        long now = job.ReceivedBytes;
        double inst = (now - _last) / s;
        job.SpeedBps = job.SpeedBps <= 0 ? inst : job.SpeedBps * 0.6 + inst * 0.4;
        _last = now;
        _sw.Restart();
    }
}

// ═══════════════════════════════ MP4 direct : multi-connexion dynamique ═══════════════════════════════

public static class SegmentedDownloader
{
    private sealed class Seg { public long Start; public long End; public long Pos; public bool Active; }
    private sealed class State { public string Url { get; set; } = ""; public long Size { get; set; } public List<long[]> Segs { get; set; } = new(); }

    private const long MinSplit = 1_500_000;

    public static async Task<string> RunAsync(DownloadContext c, string url, string target)
    {
        var job = c.Job;
        string part = target + ".part";
        string stateFile = part + ".json";
        var token = c.Token;

        // 1) sonde : taille + prise en charge des plages
        long size = 0; bool ranges = false;
        using (var probe = c.Request(url, 0, 0))
        using (var res = await c.Http.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, token))
        {
            if (res.StatusCode == HttpStatusCode.Forbidden || res.StatusCode == HttpStatusCode.NotFound || res.StatusCode == HttpStatusCode.Gone)
                throw new HttpRequestException($"HTTP {(int)res.StatusCode} (lien expiré ?)");
            string media = res.Content.Headers.ContentType?.MediaType ?? "";
            if (media.Contains("html")) throw new InvalidDataException("Le lien renvoie une page web, pas une vidéo");
            if (res.StatusCode == HttpStatusCode.PartialContent && res.Content.Headers.ContentRange?.Length is long total) { size = total; ranges = true; }
            else if (res.IsSuccessStatusCode) size = res.Content.Headers.ContentLength ?? 0;
            else throw new HttpRequestException($"HTTP {(int)res.StatusCode}");
        }
        job.TotalBytes = size;

        if (!ranges || size <= 0)
        {
            job.Connections = 1;
            await SingleStreamAsync(c, url, part);
        }
        else
        {
            // 2) reprise depuis l'état sauvegardé ou nouveau découpage
            var segs = LoadState(stateFile, url, size, part) ?? Split(size, c.Connections);
            job.ReceivedBytes = segs.Sum(s => s.Pos - s.Start);
            using (var fs = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
                if (fs.Length != size) fs.SetLength(size);

            var gate = new object();
            var meter = new SpeedMeter();
            Seg? Take()
            {
                lock (gate)
                {
                    var free = segs.FirstOrDefault(s => !s.Active && s.Pos <= s.End);
                    if (free != null) { free.Active = true; return free; }
                    // redécoupage : on aide le morceau actif qui a le plus de reste
                    var big = segs.Where(s => s.Active && s.End - s.Pos > MinSplit * 2).OrderByDescending(s => s.End - s.Pos).FirstOrDefault();
                    if (big == null) return null;
                    long mid = big.Pos + (big.End - big.Pos) / 2;
                    var n = new Seg { Start = mid + 1, End = big.End, Pos = mid + 1, Active = true };
                    big.End = mid;
                    segs.Add(n);
                    return n;
                }
            }

            async Task Worker()
            {
                using var fs = new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1 << 16);
                Seg? seg;
                while ((seg = Take()) != null)
                {
                    int fails = 0;
                    while (true)
                    {
                        long pos, end;
                        lock (gate) { pos = seg.Pos; end = seg.End; }
                        if (pos > end) break;
                        try
                        {
                            await job.PauseGate.WaitAsync(token);
                            using var slot = await HostGate.EnterAsync(url, token);
                            using var req = c.Request(url, pos, end);
                            using var res = await c.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
                            if ((int)res.StatusCode is 429 or 503) { await Task.Delay(5000 * (fails + 1), token); fails++; continue; } // serveur saturé : on ralentit
                            if (res.StatusCode != HttpStatusCode.PartialContent) throw new HttpRequestException($"HTTP {(int)res.StatusCode}");
                            await using var input = await res.Content.ReadAsStreamAsync(token);
                            byte[] buf = new byte[65536];
                            fs.Seek(pos, SeekOrigin.Begin);
                            int n;
                            while ((n = await input.ReadAsync(buf, token)) > 0)
                            {
                                long allowed;
                                lock (gate) allowed = seg.End - seg.Pos + 1;
                                int w = (int)Math.Min(n, Math.Max(0, allowed));
                                if (w > 0)
                                {
                                    await fs.WriteAsync(buf.AsMemory(0, w), token);
                                    lock (gate) { seg.Pos += w; job.ReceivedBytes += w; }
                                    c.OnBytes(w);
                                    await c.Limiter.ConsumeAsync(w, token);
                                }
                                if (w < n || allowed <= w) break; // morceau raccourci par un redécoupage
                                if (job.PauseGate.IsPaused) break;
                            }
                            fails = 0;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            if (++fails > 6) throw new HttpRequestException("Connexion perdue : " + ex.Message);
                            await Task.Delay(1000 * fails, token); // reconnexion automatique
                        }
                    }
                    lock (gate) seg.Active = false;
                }
            }

            var workers = Enumerable.Range(0, Math.Max(1, c.Connections)).Select(_ => Task.Run(Worker)).ToList();
            var all = Task.WhenAll(workers);
            while (!all.IsCompleted)
            {
                await Task.WhenAny(all, Task.Delay(1000));
                lock (gate)
                {
                    job.Connections = segs.Count(s => s.Active);
                    SaveState(stateFile, url, size, segs);
                }
                meter.Tick(job);
                c.Notify();
            }
            await all;
            if (segs.Any(s => s.Pos <= s.End)) throw new IOException("Téléchargement incomplet");
        }

        File.Move(part, target, true);
        try { File.Delete(stateFile); } catch { }
        return target;
    }

    private static async Task SingleStreamAsync(DownloadContext c, string url, string part)
    {
        var job = c.Job;
        job.ReceivedBytes = 0;
        var meter = new SpeedMeter();
        using var req = c.Request(url);
        using var res = await c.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, c.Token);
        res.EnsureSuccessStatusCode();
        await using var input = await res.Content.ReadAsStreamAsync(c.Token);
        await using var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        byte[] buf = new byte[65536];
        int n;
        while ((n = await input.ReadAsync(buf, c.Token)) > 0)
        {
            await job.PauseGate.WaitAsync(c.Token);
            await fs.WriteAsync(buf.AsMemory(0, n), c.Token);
            job.ReceivedBytes += n;
            c.OnBytes(n);
            await c.Limiter.ConsumeAsync(n, c.Token);
            meter.Tick(job);
        }
    }

    private static List<Seg> Split(long size, int n)
    {
        n = (int)Math.Max(1, Math.Min(n, size / MinSplit + 1));
        long chunk = size / n;
        var list = new List<Seg>();
        for (int i = 0; i < n; i++)
        {
            long s = i * chunk, e = i == n - 1 ? size - 1 : (i + 1) * chunk - 1;
            list.Add(new Seg { Start = s, End = e, Pos = s });
        }
        return list;
    }

    private static List<Seg>? LoadState(string file, string url, long size, string part)
    {
        try
        {
            if (!File.Exists(file) || !File.Exists(part)) return null;
            var st = JsonSerializer.Deserialize<State>(File.ReadAllText(file));
            if (st == null || st.Size != size || st.Segs.Count == 0) return null;
            return st.Segs.Select(a => new Seg { Start = a[0], End = a[1], Pos = a[2] }).ToList();
        }
        catch { return null; }
    }

    private static void SaveState(string file, string url, long size, List<Seg> segs)
    {
        try
        {
            var st = new State { Url = url, Size = size, Segs = segs.Select(s => new[] { s.Start, s.End, s.Pos }).ToList() };
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(st));
            File.Move(file + ".tmp", file, true);
        }
        catch { }
    }
}

// ═══════════════════════════════ HLS (.m3u8) : morceaux en parallèle ═══════════════════════════════

public static class HlsDownloader
{
    private sealed record Variant(string Uri, long Bandwidth, int Height, string Audio);
    private sealed record Segment(int Index, string Uri, string? KeyUri, byte[]? Iv, long Sequence);

    /// <summary>Durée (secondes) de la variante choisie : sert à écarter les pubs et faux flux.</summary>
    public static async Task<double> ProbeAsync(DownloadContext c, string url)
    {
        try
        {
            string text = await GetText(c, url);
            string mediaUrl = url;
            if (text.Contains("#EXT-X-STREAM-INF"))
            {
                var (variants, _) = ParseMaster(text, url);
                if (variants.Count == 0) return 0;
                mediaUrl = variants.OrderByDescending(v => v.Bandwidth).First().Uri;
                text = await GetText(c, mediaUrl);
            }
            double total = 0;
            foreach (var l in text.Split('\n'))
                if (l.StartsWith("#EXTINF:") && double.TryParse(l[8..].Split(',')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) total += d;
            return total;
        }
        catch { return 0; }
    }

    public static async Task<string> RunAsync(DownloadContext c, string url, string targetNoExt, Tools tools, bool remux)
    {
        var job = c.Job;
        string text = await GetText(c, url);
        string mediaUrl = url;
        string? audioUrl = null;

        if (text.Contains("#EXT-X-STREAM-INF"))
        {
            var (variants, audios) = ParseMaster(text, url);
            if (variants.Count == 0) throw new InvalidDataException("Liste HLS vide");
            Variant pick;
            if (job.Quality > 0)
                pick = variants.Where(v => v.Height > 0 && v.Height <= job.Quality).OrderByDescending(v => v.Height).ThenByDescending(v => v.Bandwidth).FirstOrDefault()
                       ?? variants.OrderBy(v => v.Height == 0 ? int.MaxValue : v.Height).ThenBy(v => v.Bandwidth).First();
            else pick = variants.OrderByDescending(v => v.Height).ThenByDescending(v => v.Bandwidth).First();
            job.QualityLabel = pick.Height > 0 ? pick.Height + "p" : $"{pick.Bandwidth / 1000} kb/s";
            mediaUrl = pick.Uri;
            if (!string.IsNullOrEmpty(pick.Audio) && audios.TryGetValue(pick.Audio, out var a)) audioUrl = a;
            text = await GetText(c, mediaUrl);
        }

        var (segs, init) = ParseMedia(text, mediaUrl);
        if (segs.Count == 0) throw new InvalidDataException("Aucun morceau vidéo dans la liste HLS");
        if (audioUrl != null && tools.Ffmpeg == null) throw new NeedToolException("Cette vidéo a le son séparé : installe ffmpeg (Paramètres → Outils).");

        string dir = Path.Combine(c.WorkDir, "v");
        Directory.CreateDirectory(dir);
        List<Segment> audioSegs = new(); string? audioInit = null;
        if (audioUrl != null)
        {
            (audioSegs, audioInit) = ParseMedia(await GetText(c, audioUrl), audioUrl);
            Directory.CreateDirectory(Path.Combine(c.WorkDir, "a"));
        }

        job.Segments = segs.Count + audioSegs.Count;
        job.SegmentsDone = 0;
        job.TotalBytes = 0;
        var keys = new Dictionary<string, byte[]>();
        var keyLock = new SemaphoreSlim(1, 1);
        var meter = new SpeedMeter();
        var counter = new int[1];
        void Done() { job.SegmentsDone = Interlocked.Increment(ref counter[0]); }

        async Task Fetch(Segment s, string folder)
        {
            string file = Path.Combine(folder, $"{s.Index:D5}.seg");
            if (File.Exists(file)) { Done(); lock (counter) job.ReceivedBytes += new FileInfo(file).Length; return; }
            int fails = 0;
            while (true)
            {
                try
                {
                    await job.PauseGate.WaitAsync(c.Token);
                    byte[] data = await GetBytes(c, s.Uri);
                    if (s.KeyUri != null)
                    {
                        byte[] key;
                        await keyLock.WaitAsync(c.Token);
                        try
                        {
                            if (!keys.TryGetValue(s.KeyUri, out key!)) { key = await GetBytes(c, s.KeyUri); keys[s.KeyUri] = key; }
                        }
                        finally { keyLock.Release(); }
                        if (key.Length != 16) throw new InvalidDataException("Clé HLS invalide");
                        using var aes = Aes.Create();
                        aes.Key = key;
                        data = aes.DecryptCbc(data, s.Iv ?? SeqIv(s.Sequence), PaddingMode.PKCS7);
                    }
                    if (init == null) data = StripPrefix(data);
                    await File.WriteAllBytesAsync(file + ".tmp", data, c.Token);
                    File.Move(file + ".tmp", file, true);
                    Done();
                    lock (counter) job.ReceivedBytes += data.Length;
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (ProtectedMediaException) { throw; }
                catch (Exception ex)
                {
                    if (++fails > 6) throw new HttpRequestException($"Morceau {s.Index + 1} : {ex.Message}");
                    await Task.Delay(800 * fails, c.Token);
                }
            }
        }

        var sem = new SemaphoreSlim(Math.Max(1, c.Connections));
        var tasks = segs.Select(s => (s, dir)).Concat(audioSegs.Select(s => (s, Path.Combine(c.WorkDir, "a")))).Select(async t =>
        {
            await sem.WaitAsync(c.Token);
            try { await Fetch(t.s, t.Item2); } finally { sem.Release(); }
        }).ToList();
        var all = Task.WhenAll(tasks);
        while (!all.IsCompleted)
        {
            await Task.WhenAny(all, Task.Delay(1000));
            job.Connections = Math.Max(0, c.Connections - sem.CurrentCount);
            meter.Tick(job);
            c.Notify();
        }
        await all;

        // assemblage
        job.Phase = "Assemblage de la vidéo…";
        c.Notify();
        string video = Path.Combine(c.WorkDir, init != null ? "video.mp4" : "video.ts");
        await Concat(c, init, dir, segs.Count, video);
        string? audio = null;
        if (audioUrl != null)
        {
            audio = Path.Combine(c.WorkDir, audioInit != null ? "audio.mp4" : "audio.aac");
            await Concat(c, audioInit, Path.Combine(c.WorkDir, "a"), audioSegs.Count, audio);
        }

        bool isTs = init == null;
        if (tools.Ffmpeg != null && (audio != null || (isTs && remux)))
        {
            string outMp4 = targetNoExt + ".mp4";
            try
            {
                await tools.RunFfmpegAsync(video, audio, outMp4, c.Token);
                return outMp4;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && audio == null)
            {
                // conversion impossible : on garde la vidéo telle quelle plutôt que de tout perdre
                StartupLogger.Log("FFMPEG", ex.Message);
                try { if (File.Exists(outMp4)) File.Delete(outMp4); } catch { }
            }
        }
        string final = targetNoExt + (isTs ? ".ts" : ".mp4");
        File.Move(video, final, true);
        return final;
    }

    private static async Task Concat(DownloadContext c, string? init, string dir, int count, string output)
    {
        await using var fs = new FileStream(output, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        if (init != null) await fs.WriteAsync(await GetBytes(c, init), c.Token);
        for (int i = 0; i < count; i++)
        {
            await using var s = File.OpenRead(Path.Combine(dir, $"{i:D5}.seg"));
            await s.CopyToAsync(fs, c.Token);
        }
    }

    private static (List<Variant>, Dictionary<string, string>) ParseMaster(string text, string baseUrl)
    {
        var list = new List<Variant>();
        var audios = new Dictionary<string, string>();
        var lines = text.Split('\n').Select(l => l.Trim()).ToList();
        for (int i = 0; i < lines.Count; i++)
        {
            string l = lines[i];
            if (l.StartsWith("#EXT-X-MEDIA:") && Attr(l, "TYPE") == "AUDIO")
            {
                string g = Attr(l, "GROUP-ID"), u = Attr(l, "URI");
                if (g.Length > 0 && u.Length > 0 && (!audios.ContainsKey(g) || Attr(l, "DEFAULT") == "YES")) audios[g] = Resolve(baseUrl, u);
            }
            else if (l.StartsWith("#EXT-X-STREAM-INF:"))
            {
                int j = i + 1;
                while (j < lines.Count && (lines[j].Length == 0 || lines[j].StartsWith('#'))) j++;
                if (j >= lines.Count) break;
                long.TryParse(Attr(l, "BANDWIDTH"), out long bw);
                int h = 0;
                string res = Attr(l, "RESOLUTION");
                if (res.Contains('x')) int.TryParse(res[(res.IndexOf('x') + 1)..], out h);
                if (h == 0) h = UrlTools.QualityIn(lines[j]);
                string codecs = Attr(l, "CODECS").ToLowerInvariant();
                bool audioOnly = codecs.Length > 0 && !codecs.Contains("avc") && !codecs.Contains("hvc") && !codecs.Contains("hev") && !codecs.Contains("vp0") && !codecs.Contains("vp9") && !codecs.Contains("av01");
                if (audioOnly) continue; // variante « son seul »
                if (h == 0 && bw > 0) h = bw < 450_000 ? 240 : bw < 1_000_000 ? 360 : bw < 1_800_000 ? 480 : bw < 4_000_000 ? 720 : 1080; // estimation
                list.Add(new Variant(Resolve(baseUrl, lines[j]), bw, h, Attr(l, "AUDIO")));
                i = j;
            }
        }
        return (list, audios);
    }

    private static (List<Segment>, string?) ParseMedia(string text, string baseUrl)
    {
        var segs = new List<Segment>();
        string? keyUri = null; byte[]? iv = null; string? init = null;
        long seq = 0;
        foreach (var raw in text.Split('\n'))
        {
            string l = raw.Trim();
            if (l.Length == 0) continue;
            if (l.StartsWith("#EXT-X-MEDIA-SEQUENCE:")) long.TryParse(l[22..], out seq);
            else if (l.StartsWith("#EXT-X-KEY:"))
            {
                string method = Attr(l, "METHOD");
                string format = Attr(l, "KEYFORMAT");
                if (method == "NONE") { keyUri = null; iv = null; }
                else if (method == "AES-128" && (format.Length == 0 || format == "identity"))
                {
                    keyUri = Resolve(baseUrl, Attr(l, "URI"));
                    string ivs = Attr(l, "IV");
                    iv = ivs.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.FromHexString(ivs[2..].PadLeft(32, '0')) : null;
                }
                else throw new ProtectedMediaException(); // SAMPLE-AES / Widevine / FairPlay
            }
            else if (l.StartsWith("#EXT-X-MAP:"))
            {
                if (Attr(l, "BYTERANGE").Length > 0) throw new NotSupportedException("HLS à plages d'octets");
                init = Resolve(baseUrl, Attr(l, "URI"));
            }
            else if (l.StartsWith("#EXT-X-BYTERANGE")) throw new NotSupportedException("HLS à plages d'octets");
            else if (!l.StartsWith('#'))
            {
                segs.Add(new Segment(segs.Count, Resolve(baseUrl, l), keyUri, iv, seq));
                seq++;
            }
        }
        return (segs, init);
    }

    /// <summary>Certains hébergeurs cachent les morceaux derrière une fausse image : on retrouve le début du flux MPEG-TS.</summary>
    private static byte[] StripPrefix(byte[] d)
    {
        if (d.Length > 0 && d[0] == 0x47) return d;
        int max = Math.Min(d.Length - 188 * 3, 65536);
        for (int i = 1; i < max; i++)
            if (d[i] == 0x47 && d[i + 188] == 0x47 && d[i + 376] == 0x47) return d[i..];
        return d;
    }

    private static byte[] SeqIv(long seq)
    {
        var iv = new byte[16];
        for (int i = 15; i >= 8; i--) { iv[i] = (byte)(seq & 0xFF); seq >>= 8; }
        return iv;
    }

    private static string Attr(string line, string name)
    {
        var m = Regex.Match(line, $@"(?:^|[:,]){Regex.Escape(name)}=(""[^""]*""|[^,]*)");
        return m.Success ? m.Groups[1].Value.Trim('"') : "";
    }

    private static string Resolve(string baseUrl, string rel) => new Uri(new Uri(baseUrl), rel).AbsoluteUri;

    private static async Task<string> GetText(DownloadContext c, string url)
    {
        var b = await GetBytes(c, url);
        string t = Encoding.UTF8.GetString(b);
        if (!t.TrimStart('﻿', ' ', '\r', '\n').StartsWith("#EXTM3U")) throw new InvalidDataException("Liste HLS illisible (lien expiré ?)");
        return t;
    }

    private static async Task<byte[]> GetBytes(DownloadContext c, string url)
    {
        using var slot = await HostGate.EnterAsync(url, c.Token);
        using var req = c.Request(url);
        // délai d'INACTIVITÉ (pas de durée totale) : un morceau lent mais qui avance n'est jamais coupé ;
        // un morceau bloqué lève TimeoutException → il est retenté (avant : l'épisode passait en « Arrêté »)
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(c.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            using var res = await c.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if ((int)res.StatusCode is 429 or 503) { await Task.Delay(4000, c.Token); throw new HttpRequestException($"HTTP {(int)res.StatusCode} (serveur saturé)"); }
            if (!res.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)res.StatusCode}");
            await using var input = await res.Content.ReadAsStreamAsync(timeout.Token);
            using var ms = new MemoryStream();
            byte[] buf = new byte[65536];
            int n;
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            while ((n = await input.ReadAsync(buf, timeout.Token)) > 0)
            {
                ms.Write(buf, 0, n);
                c.OnBytes(n);
                await c.Limiter.ConsumeAsync(n, c.Token);
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
            }
            return ms.ToArray();
        }
        catch (OperationCanceledException) when (!c.Token.IsCancellationRequested)
        {
            throw new TimeoutException("aucune donnée reçue depuis 3 min (réseau lent)");
        }
    }
}

// ═══════════════════════════════ Outils externes : yt-dlp et ffmpeg ═══════════════════════════════

public sealed class Tools
{
    public const string YtDlpUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    public const string FfmpegUrl = "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";

    public string YtDlpPath => Path.Combine(AppPaths.Tools, "yt-dlp.exe");
    public string FfmpegPath => Path.Combine(AppPaths.Tools, "ffmpeg.exe");
    public string? YtDlp => File.Exists(YtDlpPath) ? YtDlpPath : null;
    public string? Ffmpeg => File.Exists(FfmpegPath) ? FfmpegPath : null;
    public string Aria2cPath => Path.Combine(AppPaths.Tools, "aria2c.exe");
    public string? Aria2c => File.Exists(Aria2cPath) ? Aria2cPath : null;

    public async Task InstallAsync(bool ffmpeg, IProgress<string> progress, CancellationToken token)
    {
        Directory.CreateDirectory(AppPaths.Tools);
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "EpisodeSearchVideo/1.0");
        string url = ffmpeg ? FfmpegUrl : YtDlpUrl;
        string tmp = Path.Combine(AppPaths.Tools, ffmpeg ? "ffmpeg.zip.part" : "yt-dlp.exe.part");
        using (var res = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token))
        {
            res.EnsureSuccessStatusCode();
            long total = res.Content.Headers.ContentLength ?? 0, got = 0;
            await using var input = await res.Content.ReadAsStreamAsync(token);
            await using var fs = File.Create(tmp);
            byte[] buf = new byte[81920];
            int n;
            var sw = Stopwatch.StartNew();
            while ((n = await input.ReadAsync(buf, token)) > 0)
            {
                await fs.WriteAsync(buf.AsMemory(0, n), token);
                got += n;
                if (sw.ElapsedMilliseconds > 400)
                {
                    progress.Report(total > 0 ? $"{(ffmpeg ? "ffmpeg" : "yt-dlp")} : {got * 100 / total} % ({got / 1048576} / {total / 1048576} Mo)" : $"{got / 1048576} Mo");
                    sw.Restart();
                }
            }
        }
        if (!ffmpeg) { File.Move(tmp, YtDlpPath, true); progress.Report("yt-dlp installé ✓"); return; }
        using (var zip = ZipFile.OpenRead(tmp))
        {
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("ffmpeg.exe introuvable dans l'archive");
            entry.ExtractToFile(FfmpegPath, true);
        }
        File.Delete(tmp);
        progress.Report("ffmpeg installé ✓");
    }

    /// <summary>Durée (s) d'un fichier ou d'une URL via ffmpeg ; -1 si inconnue.</summary>
    /// <summary>Jamais plus de 2 petits ffmpeg (lecture de durée) en même temps, et 1 seule réduction : sinon Windows
    /// manque de ressources et plus aucun programme ne démarre (erreur 0xc0000142, même pour Chrome).</summary>
    private static readonly SemaphoreSlim ProbeGate = new(2, 2), ReduceGate = new(2, 2);
    private static bool _qsvBroken;

    /// <summary>Ferme les ffmpeg / yt-dlp restés ouverts (anciennes versions, plantage).</summary>
    public static void KillOrphans()
    {
        foreach (var name in new[] { "ffmpeg", "yt-dlp", "aria2c" })
            foreach (var p in Process.GetProcessesByName(name))
                try
                {
                    string path = p.MainModule?.FileName ?? "";
                    if (path.StartsWith(AppPaths.Tools, StringComparison.OrdinalIgnoreCase)) { p.Kill(true); StartupLogger.Log("OUTILS", $"{name} resté ouvert fermé (pid {p.Id})"); }
                }
                catch { }
                finally { p.Dispose(); }
    }

    public async Task<double> DurationAsync(string input, string referer, string userAgent, CancellationToken token)
    {
        if (Ffmpeg == null) return -1;
        await ProbeGate.WaitAsync(token);
        try { return await DurationCoreAsync(input, referer, userAgent, token); } finally { ProbeGate.Release(); }
    }

    private async Task<double> DurationCoreAsync(string input, string referer, string userAgent, CancellationToken token)
    {
        try
        {
            var psi = new ProcessStartInfo(Ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            psi.ArgumentList.Add("-nostdin"); psi.ArgumentList.Add("-hide_banner");
            if (input.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                if (userAgent.Length > 0) { psi.ArgumentList.Add("-user_agent"); psi.ArgumentList.Add(userAgent); }
                if (referer.Length > 0) { psi.ArgumentList.Add("-headers"); psi.ArgumentList.Add("Referer: " + referer + "\r\n"); }
            }
            psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(input);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromSeconds(25));
            using var p = Process.Start(psi)!;
            string err;
            try { err = await p.StandardError.ReadToEndAsync(cts.Token); await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } token.ThrowIfCancellationRequested(); return -1; }
            var m = Regex.Match(err, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
            if (!m.Success) return -1;
            return int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        }
        catch (OperationCanceledException) { throw; }
        catch { return -1; }
    }

    /// <summary>Hauteur de l'image (ex. 1080) d'un fichier vidéo, -1 si inconnue.</summary>
    public async Task<int> HeightAsync(string file, CancellationToken token)
    {
        if (Ffmpeg == null) return -1;
        await ProbeGate.WaitAsync(token);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            var psi = new ProcessStartInfo(Ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            psi.ArgumentList.Add("-nostdin"); psi.ArgumentList.Add("-hide_banner"); psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(file);
            using var p = Process.Start(psi)!;
            string err;
            try { err = await p.StandardError.ReadToEndAsync(cts.Token); await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } token.ThrowIfCancellationRequested(); return -1; }
            var m = Regex.Match(err, @"Video:.*?,\s*(\d{2,5})x(\d{2,5})");
            return m.Success ? int.Parse(m.Groups[2].Value) : -1;
        }
        catch (OperationCanceledException) { throw; }
        catch { return -1; }
        finally { ProbeGate.Release(); }
    }

    /// <summary>Réduit la vidéo à la hauteur voulue (H.264 CRF 28 + AAC 96 kb/s) : 20 min en 360p ≈ 60 à 100 Mo.</summary>
    public async Task<bool> ReduceAsync(string input, string output, int height, double seconds, Action<int> progress, CancellationToken token)
    {
        if (Ffmpeg == null) return false;
        await ReduceGate.WaitAsync(token);
        try
        {
            // 1) puce vidéo Intel (Quick Sync) : 5 à 10 fois plus rapide, presque sans processeur ; 2) sinon logiciel (x264)
            if (!_qsvBroken)
            {
                if (await ReduceCoreAsync(input, output, height, seconds, progress, true, token)) return true;
                _qsvBroken = true; StartupLogger.Log("DL", "Quick Sync indisponible : réduction logicielle");
            }
            return await ReduceCoreAsync(input, output, height, seconds, progress, false, token);
        }
        finally { ReduceGate.Release(); }
    }

    private async Task<bool> ReduceCoreAsync(string input, string output, int height, double seconds, Action<int> progress, bool qsv, CancellationToken token)
    {
        // -nostdin : sinon ffmpeg peut attendre le clavier et rester bloqué à 0 Ko (lancé depuis une appli sans console)
        var psi = new ProcessStartInfo(Ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardInput = true };
        int kb = height <= 240 ? 220 : height <= 360 ? 300 : height <= 480 ? 450 : height <= 720 ? 900 : 1700;
        var video = qsv
            ? new[] { "-vf", $"scale=-2:{height},format=nv12", "-c:v", "h264_qsv", "-preset", "veryfast", "-b:v", $"{kb}k", "-maxrate", $"{kb * 3 / 2}k", "-bufsize", $"{kb * 3}k" }
            : new[] { "-vf", $"scale=-2:{height}", "-c:v", "libx264", "-preset", "veryfast", "-crf", "24", "-threads", "0" };
        foreach (var a in new[] { "-nostdin", "-y", "-hide_banner", "-i", input }.Concat(video).Concat(new[] { "-c:a", "aac", "-b:a", "96k", "-ac", "2", "-movflags", "+faststart", output }))
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        try { p.StandardInput.Close(); } catch { }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var last = DateTime.Now;
        // garde-fou : plus aucune progression pendant 2 min → arrêt, le fichier d'origine est gardé
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested && !p.HasExited)
            {
                await Task.Delay(5000);
                if ((DateTime.Now - last).TotalSeconds > 120) { StartupLogger.Log("DL", "réduction bloquée depuis 2 min : arrêt"); try { p.Kill(true); } catch { } break; }
            }
        });
        var tail = new System.Text.StringBuilder();
        try
        {
            var rx = new Regex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)");
            var buf = new char[4096];
            int n;
            var line = new System.Text.StringBuilder();
            while ((n = await p.StandardError.ReadAsync(buf.AsMemory(), cts.Token)) > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    char ch = buf[i];
                    if (ch != '\r' && ch != '\n') { line.Append(ch); continue; }
                    string l = line.ToString(); line.Clear();
                    if (l.Length == 0) continue;
                    tail.AppendLine(l); if (tail.Length > 4000) tail.Remove(0, tail.Length - 4000);
                    var m = rx.Match(l);
                    if (m.Success && seconds > 0)
                    {
                        last = DateTime.Now;
                        progress((int)Math.Min(99, (int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)) * 100 / seconds));
                    }
                }
            }
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } try { File.Delete(output); } catch { } throw; }
        finally { cts.Cancel(); }
        bool ok = p.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 100_000;
        if (!ok) StartupLogger.Log("DL", "réduction en échec : " + tail.ToString().Split('\n').LastOrDefault(x => x.Trim().Length > 0));
        return ok;
    }

    public async Task RunFfmpegAsync(string video, string? audio, string output, CancellationToken token)
    {
        var args = new List<string> { "-nostdin", "-y", "-hide_banner", "-loglevel", "error", "-i", video };
        if (audio != null) { args.Add("-i"); args.Add(audio); args.AddRange(new[] { "-map", "0:v:0", "-map", "1:a:0" }); }
        args.AddRange(new[] { "-c", "copy", "-bsf:a", "aac_adtstoasc", "-movflags", "+faststart", output });
        var psi = new ProcessStartInfo(Ffmpeg!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = await p.StandardError.ReadToEndAsync(token);
        await p.WaitForExitAsync(token);
        if (p.ExitCode != 0 || !File.Exists(output))
        {
            // nouvel essai sans le filtre audio (flux déjà en AAC brut / sans audio)
            psi.ArgumentList.Clear();
            foreach (var a in args.Where(a => a != "-bsf:a" && a != "aac_adtstoasc")) psi.ArgumentList.Add(a);
            using var p2 = Process.Start(psi)!;
            string err2 = await p2.StandardError.ReadToEndAsync(token);
            await p2.WaitForExitAsync(token);
            if (p2.ExitCode != 0 || !File.Exists(output)) throw new IOException("ffmpeg : " + (err2.Length > 0 ? err2 : err).Trim().Split('\n').LastOrDefault());
        }
    }
}

// ═══════════════════════════════ Secours : yt-dlp ═══════════════════════════════

public static class YtDlpDownloader
{
    // sortie aria2c : [#ab12 12MiB/350MiB(3%) CN:16 DL:4.2MiB ETA:1m]
    private static readonly Regex Aria = new(@"\[#\w+\s+([\d.]+)([KMG]i?B)/([\d.]+)([KMG]i?B)\((\d+)%\)\s+CN:(\d+)(?:\s+DL:([\d.]+)([KMG]i?B))?", RegexOptions.Compiled);
    private static readonly Regex Progress = new(@"\[download\]\s+([\d.]+)%\s+of\s+~?\s*([\d.]+)\s*([KMG]i?B)(?:\s+at\s+([\d.]+)\s*([KMG]i?B)/s)?", RegexOptions.Compiled);

    public static async Task<string> RunAsync(DownloadContext c, string url, string targetNoExt, Tools tools, int speedLimitKBps)
    {
        string exe = tools.YtDlp ?? throw new NeedToolException("Aucun flux trouvé sur la page. Installe yt-dlp (Paramètres → Outils) pour les sites difficiles.");
        var job = c.Job;
        int q = job.Quality;
        string h = q > 0 ? $"[height<={q}]" : "";
        string format = tools.Ffmpeg != null ? $"bv*{h}+ba/b{h}/bv*+ba/b" : $"b{h}/b";
        Directory.CreateDirectory(Path.GetDirectoryName(targetNoExt)!);

        while (true)
        {
            await job.PauseGate.WaitAsync(c.Token);
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
            foreach (var a in new[] { "--newline", "--no-playlist", "--no-mtime", "-N", c.Connections.ToString(), "-f", format, "-o", targetNoExt + ".%(ext)s" }) psi.ArgumentList.Add(a);
            if (tools.Aria2c != null && speedLimitKBps <= 0)
            {   // moteur multi-connexions type IDM/MDM : 16 connexions par fichier, morceaux de 1 Mo
                psi.ArgumentList.Add("--downloader"); psi.ArgumentList.Add("http:" + tools.Aria2c);
                psi.ArgumentList.Add("--downloader-args"); psi.ArgumentList.Add("aria2c:-x16 -s16 -k1M --file-allocation=none --summary-interval=1");
            }
            if (tools.Ffmpeg != null) { psi.ArgumentList.Add("--ffmpeg-location"); psi.ArgumentList.Add(tools.Ffmpeg); psi.ArgumentList.Add("--merge-output-format"); psi.ArgumentList.Add("mp4"); }
            if (speedLimitKBps > 0) { psi.ArgumentList.Add("-r"); psi.ArgumentList.Add(speedLimitKBps + "K"); }
            if (!string.IsNullOrEmpty(job.Referer)) { psi.ArgumentList.Add("--referer"); psi.ArgumentList.Add(job.Referer); }
            if (!string.IsNullOrEmpty(c.UserAgent)) { psi.ArgumentList.Add("--user-agent"); psi.ArgumentList.Add(c.UserAgent); }
            if (!string.IsNullOrEmpty(c.Cookie)) { psi.ArgumentList.Add("--add-header"); psi.ArgumentList.Add("Cookie:" + c.Cookie); }
            psi.ArgumentList.Add(url);

            using var p = Process.Start(psi)!;
            var errors = new StringBuilder();
            _ = Task.Run(async () => { string? l; while ((l = await p.StandardError.ReadLineAsync()) != null) errors.AppendLine(l); });
            bool pausedKill = false;
            using var reg = c.Token.Register(() => { try { p.Kill(true); } catch { } });
            var watch = Task.Run(async () =>
            {
                while (!p.HasExited)
                {
                    if (job.PauseGate.IsPaused) { pausedKill = true; try { p.Kill(true); } catch { } break; }
                    await Task.Delay(300);
                }
            });
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync()) != null)
            {
                var m = Progress.Match(line);
                if (m.Success)
                {
                    double pct = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    double size = Bytes(m.Groups[2].Value, m.Groups[3].Value);
                    job.TotalBytes = (long)size;
                    long received = (long)(size * pct / 100);
                    if (received > job.ReceivedBytes) c.OnBytes(received - job.ReceivedBytes);
                    job.ReceivedBytes = received;
                    if (m.Groups[4].Success) job.SpeedBps = Bytes(m.Groups[4].Value, m.Groups[5].Value);
                    c.Notify();
                }
                else if (Aria.Match(line) is { Success: true } a)
                {
                    double total = Bytes(a.Groups[3].Value, a.Groups[4].Value);
                    long received = (long)Bytes(a.Groups[1].Value, a.Groups[2].Value);
                    job.TotalBytes = (long)total;
                    if (received > job.ReceivedBytes) c.OnBytes(received - job.ReceivedBytes);
                    job.ReceivedBytes = received;
                    job.Connections = int.Parse(a.Groups[6].Value);
                    if (a.Groups[7].Success) job.SpeedBps = Bytes(a.Groups[7].Value, a.Groups[8].Value);
                    c.Notify();
                }
                else if (line.Contains("[Merger]") || line.Contains("[FixupM3u8]")) { job.Phase = "Assemblage…"; c.Notify(); }
            }
            await p.WaitForExitAsync();
            c.Token.ThrowIfCancellationRequested();
            if (pausedKill) continue; // reprise : yt-dlp continue le fichier .part
            if (p.ExitCode != 0)
            {
                string e = errors.ToString();
                if (e.Contains("DRM", StringComparison.OrdinalIgnoreCase)) throw new ProtectedMediaException();
                throw new IOException("yt-dlp : " + (e.Split('\n').LastOrDefault(l => l.Contains("ERROR")) ?? "échec").Replace("ERROR:", "").Trim());
            }
            break;
        }
        var dir = Path.GetDirectoryName(targetNoExt)!;
        string baseName = Path.GetFileName(targetNoExt);
        var file = Directory.GetFiles(dir, baseName + ".*").Where(f => !f.EndsWith(".part") && !f.EndsWith(".ytdl")).OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
        return file ?? throw new IOException("Fichier final introuvable");
    }

    private static double Bytes(string v, string unit)
    {
        double x = double.Parse(v, CultureInfo.InvariantCulture);
        return unit[0] switch { 'K' => x * 1024, 'M' => x * 1048576, 'G' => x * 1073741824, _ => x };
    }
}
