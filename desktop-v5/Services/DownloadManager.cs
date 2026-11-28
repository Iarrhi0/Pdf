using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ChapterSearchPdf.Models;

namespace ChapterSearchPdf.Services;

/// <summary>
/// File de téléchargement V5 : pause/reprise réelles (y compris après fermeture de l'appli grâce au cache de pages),
/// priorités, limite de vitesse, réessais automatiques, réglages en direct.
/// </summary>
public sealed class DownloadManager : IDisposable
{
    private readonly RendererPool _renderers;
    private readonly AppSettings _settings;
    private readonly LibraryStore? _library;
    private readonly object _gate = new();
    private readonly List<DownloadJob> _jobs = new();
    private readonly ConcurrentDictionary<int, Task> _active = new();
    private readonly SemaphoreSlim _convert = new(2, 2);
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _scheduler;
    private int _nextId = 1;
    private long _lastPersistTicks;
    private long _lastNotifyTicks;
    private long _totalBytes;
    private bool _wasBusy;
    private int _savedSinceDrain;
    private int _errorsSinceDrain;
    private volatile bool _disposing;
    private volatile bool _restored;

    public BandwidthLimiter Limiter { get; } = new();
    public long TotalBytes => Interlocked.Read(ref _totalBytes);

    public event Action? Changed;
    public event Action<DownloadJob>? JobSaved;
    /// <summary>La file vient de se vider (nombre de chapitres enregistrés, nombre d'erreurs).</summary>
    public event Action<int, int>? QueueDrained;

    public DownloadManager(RendererPool renderers, AppSettings settings, LibraryStore? library = null)
    {
        _renderers = renderers;
        _settings = settings;
        _library = library;
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 20,
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(18),
            UseCookies = false,
            AllowAutoRedirect = true
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        // IMPORTANT : restaurer la file AVANT toute sauvegarde (sinon le fichier serait écrasé par une file vide)
        RestoreQueue();
        _restored = true;
        _settings.Normalize();
        Limiter.BytesPerSecond = (long)_settings.SpeedLimitKBps * 1024;
        _scheduler = Task.Run(SchedulerLoopAsync);
    }

    public void ApplySettings()
    {
        _settings.Normalize();
        Limiter.BytesPerSecond = (long)_settings.SpeedLimitKBps * 1024;
        Notify();
    }

    // ───────────────────────── Lecture ─────────────────────────

    public IReadOnlyList<DownloadJob> Snapshot()
    {
        lock (_gate)
            return _jobs.Where(j => j.State != JobState.Removed).OrderBy(j => j.Order).ThenBy(j => j.Id).ToList();
    }

    public DownloadJob? Find(int id)
    {
        lock (_gate) return _jobs.FirstOrDefault(x => x.Id == id);
    }

    public bool IsActive(int id) => _active.ContainsKey(id);

    // ───────────────────────── Ajout ─────────────────────────

    public int Add(IEnumerable<ChapterCandidate> chapters, bool? startPaused = null, bool seriesGuessed = false)
    {
        bool paused = startPaused ?? _settings.StartPaused;
        int added = 0;
        lock (_gate)
        {
            double order = _jobs.Count == 0 ? 0 : _jobs.Max(j => j.Order);
            foreach (var c in chapters)
            {
                if (!Uri.TryCreate(c.Url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https")) continue;
                if (_jobs.Any(j => j.State != JobState.Removed && (SameIdentity(j, c) || string.Equals(j.Url, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))) continue;
                _jobs.Add(new DownloadJob
                {
                    Id = _nextId++,
                    Series = Sanitize(c.Series),
                    SeriesGuessed = seriesGuessed,
                    Title = string.IsNullOrWhiteSpace(c.Title) ? $"Chapitre {c.Number.ToString("g", CultureInfo.InvariantCulture)}" : c.Title,
                    Number = c.Number,
                    Url = uri.AbsoluteUri,
                    SeriesUrl = c.SeriesUrl ?? "",
                    State = paused ? JobState.Paused : JobState.Queued,
                    ResumeState = JobState.Queued,
                    Phase = paused ? "En pause" : "En attente",
                    Order = ++order
                });
                added++;
            }
        }
        Notify(force: true);
        return added;
    }

    // ───────────────────────── Contrôles par tâche ─────────────────────────

    public void Pause(int id)
    {
        var job = Find(id);
        if (job == null) return;
        if (job.State == JobState.Queued)
        {
            job.ResumeState = JobState.Queued;
            job.State = JobState.Paused;
            job.Phase = "En pause";
        }
        else if (job.State.IsRunning())
        {
            job.PauseGate.Pause();
            job.ResumeState = job.State;
            job.State = JobState.Paused;
            job.SpeedMbps = 0;
            job.Phase = job.Pages > 0 ? $"En pause • page {job.Page}/{job.Pages}" : "En pause";
        }
        else return;
        Notify(force: true);
    }

    public void Resume(int id)
    {
        var job = Find(id);
        if (job == null) return;
        switch (job.State)
        {
            case JobState.Paused:
                job.PauseGate.Resume();
                if (_active.ContainsKey(id) && job.ResumeState.IsRunning())
                {
                    job.State = job.ResumeState;
                    job.Phase = "Reprise…";
                }
                else
                {
                    job.State = JobState.Queued;
                    job.Phase = "En attente";
                }
                break;
            case JobState.Stopped:
            case JobState.Error:
                Requeue(job, resetCache: false);
                job.Phase = job.CachedPages > 0 ? $"En attente • reprise page {job.CachedPages + 1}" : "En attente";
                break;
            default:
                return;
        }
        Notify(force: true);
    }

    /// <summary>Arrête la tâche. Les pages déjà reçues sont gardées : « Reprendre » repart d'où elle s'était arrêtée.</summary>
    public void Stop(int id)
    {
        var job = Find(id);
        if (job == null || job.State is JobState.Saved or JobState.Removed or JobState.Stopped) return;
        job.Generation++;
        try { job.Cancellation.Cancel(); } catch { }
        job.PauseGate.Resume();
        job.State = JobState.Stopped;
        job.SpeedMbps = 0;
        job.Phase = job.Page > 0 ? $"Arrêté • {job.Page}/{job.Pages} pages gardées" : "Arrêté";
        Notify(force: true);
    }

    public void Remove(int id, bool deleteFile = false)
    {
        var job = Find(id);
        if (job == null) return;
        job.Generation++;
        try { job.Cancellation.Cancel(); } catch { }
        job.PauseGate.Resume();
        job.State = JobState.Removed;
        job.Phase = "Supprimé";
        string target = job.Target;
        string cache = CacheDir(job);
        Task running = _active.TryGetValue(id, out var t) ? t : Task.CompletedTask;
        running.ContinueWith(_ =>
        {
            TryDeleteDirectory(cache);
            if (deleteFile && !string.IsNullOrWhiteSpace(target))
            {
                try { if (File.Exists(target)) File.Delete(target); } catch { }
            }
        }, TaskScheduler.Default);
        Notify(force: true);
    }

    /// <summary>Recommence le chapitre depuis zéro (cache vidé).</summary>
    public void Retry(int id)
    {
        var job = Find(id);
        if (job == null || job.State == JobState.Removed) return;
        Requeue(job, resetCache: true);
        job.Phase = "En attente • nouveau départ";
        Notify(force: true);
    }

    public void MoveToTop(IEnumerable<int> ids) => Reorder(ids, top: true);
    public void MoveToBottom(IEnumerable<int> ids) => Reorder(ids, top: false);

    public void MoveBy(int id, int delta)
    {
        lock (_gate)
        {
            var list = _jobs.Where(j => j.State != JobState.Removed).OrderBy(j => j.Order).ThenBy(j => j.Id).ToList();
            int i = list.FindIndex(j => j.Id == id);
            int k = i + delta;
            if (i < 0 || k < 0 || k >= list.Count) return;
            (list[i].Order, list[k].Order) = (list[k].Order, list[i].Order);
            if (Math.Abs(list[i].Order - list[k].Order) < 1e-9) { list[i].Order += delta * 0.5; }
        }
        Notify(force: true);
    }

    // ───────────────────────── Contrôles globaux ─────────────────────────

    public void PauseAll() { foreach (var j in Snapshot().Where(x => x.State == JobState.Queued || x.State.IsRunning())) Pause(j.Id); }
    public void ResumeAll() { foreach (var j in Snapshot().Where(x => x.State == JobState.Paused)) Resume(j.Id); }
    public void StopAll() { foreach (var j in Snapshot().Where(x => x.State == JobState.Queued || x.State == JobState.Paused || x.State.IsRunning())) Stop(j.Id); }
    public void RetryErrors() { foreach (var j in Snapshot().Where(x => x.State == JobState.Error)) Resume(j.Id); }
    public void ClearFinished() { foreach (var j in Snapshot().Where(x => x.State == JobState.Saved)) Remove(j.Id); }

    public (int Active, int Queued, int Paused, int Saved, int Errors, int Total) Counts()
    {
        var s = Snapshot();
        return (s.Count(j => j.State.IsRunning()), s.Count(j => j.State == JobState.Queued), s.Count(j => j.State == JobState.Paused),
                s.Count(j => j.State == JobState.Saved), s.Count(j => j.State == JobState.Error), s.Count);
    }

    // ───────────────────────── Planificateur ─────────────────────────

    private async Task SchedulerLoopAsync()
    {
        while (!_lifetime.IsCancellationRequested)
        {
            try
            {
                List<DownloadJob> start;
                bool busy;
                lock (_gate)
                {
                    int running = _active.Keys.Count(id => _jobs.FirstOrDefault(j => j.Id == id) is { State: not JobState.Paused });
                    int free = _settings.MaxParallel - running;
                    start = free <= 0 ? new List<DownloadJob>() :
                        _jobs.Where(j => j.State == JobState.Queued && !_active.ContainsKey(j.Id))
                             .OrderBy(j => j.Order).ThenBy(j => j.Id).Take(free).ToList();
                    foreach (var j in start) { j.State = JobState.Render; j.Phase = "Démarrage…"; }
                    busy = _jobs.Any(j => j.State == JobState.Queued || j.State.IsRunning()) || start.Count > 0;
                }

                foreach (var job in start)
                {
                    int generation = job.Generation;
                    var task = Task.Run(() => RunJobAsync(job, generation));
                    _active[job.Id] = task;
                    _ = task.ContinueWith(_ => { _active.TryRemove(job.Id, out Task? _); Notify(force: true); }, TaskScheduler.Default);
                }
                if (start.Count > 0) Notify(force: true);

                if (_wasBusy && !busy && _active.IsEmpty && (_savedSinceDrain > 0 || _errorsSinceDrain > 0))
                {
                    int saved = _savedSinceDrain, errors = _errorsSinceDrain;
                    _savedSinceDrain = 0; _errorsSinceDrain = 0;
                    try { QueueDrained?.Invoke(saved, errors); } catch { }
                }
                _wasBusy = busy || !_active.IsEmpty;
                await Task.Delay(150, _lifetime.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { StartupLogger.Log("SCHEDULER", ex); await Task.Delay(400); }
        }
    }

    private async Task RunJobAsync(DownloadJob job, int generation)
    {
        var token = job.Cancellation.Token;
        string? temp = null;
        try
        {
            await job.PauseGate.WaitAsync(token);
            Set(job, generation, JobState.Render, "Analyse de la page…");
            var payload = await _renderers.RenderChapterAsync(job.Url, token);
            EnsureGeneration(job, generation);

            if (job.SeriesGuessed && !string.IsNullOrWhiteSpace(payload.Series))
            {
                job.Series = Sanitize(payload.Series);
                job.SeriesGuessed = false;
            }
            if (job.Title.StartsWith("Chapitre courant", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(payload.Chapter))
                job.Title = payload.Chapter;

            string target = BuildTarget(job);
            job.Target = target;
            if (_settings.SkipExisting && File.Exists(target))
            {
                job.FinishedAt = DateTime.Now;
                Set(job, generation, JobState.Saved, "Déjà présent • ignoré");
                return;
            }

            string cache = CacheDir(job);
            if (job.Pages < 0) { TryDeleteDirectory(cache); }
            PrepareCache(cache, payload.Images);
            job.Pages = payload.Images.Count;
            Set(job, generation, JobState.Engine5, $"{payload.Engine} • {payload.Images.Count} pages trouvées");

            var (valid, skipped) = await DownloadPagesAsync(job, generation, payload, cache, token);
            if (valid < _settings.MinValidPages)
            {
                Set(job, generation, JobState.Render, "Récupération • nouvelle analyse…");
                var retry = await _renderers.RenderChapterAsync(job.Url, token);
                EnsureGeneration(job, generation);
                if (retry.Images.Count > 0)
                {
                    PrepareCache(cache, retry.Images);
                    job.Pages = retry.Images.Count;
                    (valid, skipped) = await DownloadPagesAsync(job, generation, retry, cache, token);
                }
            }
            if (valid < _settings.MinValidPages)
                throw new InvalidDataException($"Chapitre rejeté : {valid}/{job.Pages} vraie(s) page(s), {skipped} ignorée(s)");

            await job.PauseGate.WaitAsync(token);
            SaveCoverIfMissing(job.Series, cache);
            string fmt = _settings.Format switch { OutputFormat.Cbz => "CBZ", OutputFormat.Epub => "EPUB", _ => "PDF" };
            Set(job, generation, JobState.Pdf, $"Création du {fmt} • {valid} pages");
            temp = target + ".part";
            BuildOutput(cache, temp, job, token);
            EnsureGeneration(job, generation);
            File.Move(temp, target, true);
            temp = null;
            TryDeleteDirectory(cache);

            job.CachedPages = 0;
            job.SpeedMbps = 0;
            job.FinishedAt = DateTime.Now;
            job.Error = skipped > 0 ? $"{skipped} page(s) ignorée(s)" : "";
            Set(job, generation, JobState.Saved, skipped > 0 ? $"Terminé • {valid}/{job.Pages} pages" : $"Terminé • {valid} pages");
            Interlocked.Increment(ref _savedSinceDrain);
            try { _library?.RecordDownloaded(job.Series, job.Number, job.SeriesUrl); } catch { }
            try { JobSaved?.Invoke(job); } catch { }
        }
        catch (OperationCanceledException)
        {
            if (job.Generation == generation && job.State != JobState.Removed)
            {
                job.State = JobState.Stopped;
                job.Phase = "Arrêté";
                Notify(force: true);
            }
        }
        catch (Exception ex)
        {
            if (job.Generation == generation && job.State != JobState.Removed)
            {
                job.SpeedMbps = 0;
                if (job.AutoRetries < _settings.AutoRetry && !_lifetime.IsCancellationRequested)
                {
                    job.AutoRetries++;
                    job.Error = ex.Message;
                    job.Phase = $"Erreur • nouvel essai {job.AutoRetries}/{_settings.AutoRetry} dans 5 s";
                    Notify(force: true);
                    try { await Task.Delay(5000, token); } catch (OperationCanceledException) { }
                    if (job.Generation == generation && job.State.IsRunning())
                    {
                        job.State = JobState.Queued;
                        job.Phase = "En attente • nouvel essai";
                        Notify(force: true);
                    }
                }
                else
                {
                    job.Error = ex.Message;
                    job.State = JobState.Error;
                    job.Phase = "Erreur";
                    Interlocked.Increment(ref _errorsSinceDrain);
                    StartupLogger.Log("JOB", $"#{job.Id} {job.Url} : {ex.Message}");
                    Notify(force: true);
                }
            }
        }
        finally
        {
            if (temp != null) { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        }
    }

    private async Task<(int Valid, int Skipped)> DownloadPagesAsync(DownloadJob job, int generation, ExtractPayload payload, string cache, CancellationToken token)
    {
        int total = payload.Images.Count;
        int valid = 0, skipped = 0, fetched = 0;
        job.Pages = total;
        job.CachedPages = CountCached(cache, total);
        Set(job, generation, JobState.Download, job.CachedPages > 0 ? $"Reprise • {job.CachedPages} page(s) déjà reçues" : "Téléchargement…");
        var clock = Stopwatch.StartNew();

        for (int i = 0; i < total; i++)
        {
            token.ThrowIfCancellationRequested();
            EnsureGeneration(job, generation);
            await job.PauseGate.WaitAsync(token);
            EnsureGeneration(job, generation);

            if (FindCachedPage(cache, i) != null)
            {
                valid++;
            }
            else
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    byte[] bytes = await FetchWithRetryAsync(payload.Images[i], payload, token);
                    await _convert.WaitAsync(token);
                    try
                    {
                        var page = ImageCodec.ToJpeg(bytes, _settings.JpegQuality, _settings.MaxPageWidth, _settings.Grayscale);
                        string file = Path.Combine(cache, $"{i:D4}_{page.Width}x{page.Height}.jpg");
                        await File.WriteAllBytesAsync(file + ".tmp", page.Bytes, token);
                        File.Move(file + ".tmp", file, true);
                    }
                    finally { _convert.Release(); }
                    valid++;
                    fetched++;
                    double mb = bytes.LongLength / 1024.0 / 1024.0;
                    double inst = sw.Elapsed.TotalSeconds > 0 ? mb / sw.Elapsed.TotalSeconds : 0;
                    job.SpeedMbps = job.SpeedMbps <= 0 ? inst : job.SpeedMbps * 0.6 + inst * 0.4;
                    job.BytesDownloaded += bytes.LongLength;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    skipped++;
                    StartupLogger.Log("PAGE", $"#{job.Id} page {i + 1}: {ex.Message}");
                }
            }

            job.Page = i + 1;
            job.ValidPages = valid;
            job.SkippedPages = skipped;
            job.PagesPerSecond = fetched > 0 && clock.Elapsed.TotalSeconds > 0.5 ? fetched / clock.Elapsed.TotalSeconds : 0;
            if (job.State != JobState.Paused)
                job.Phase = skipped > 0 ? $"Page {job.Page}/{total} • {skipped} ignorée(s)" : $"Page {job.Page}/{total}";
            NotifyThrottled();
        }
        job.SpeedMbps = 0;
        return (valid, skipped);
    }

    private async Task<byte[]> FetchWithRetryAsync(string url, ExtractPayload payload, CancellationToken token)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try { return await FetchPhoneStyleAsync(url, payload, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (InvalidDataException) { throw; } // contenu invalide : inutile d'insister
            catch (Exception ex) { last = ex; await Task.Delay(800 * (attempt + 1), token); }
        }
        throw last ?? new HttpRequestException("Téléchargement impossible");
    }

    private async Task<byte[]> FetchPhoneStyleAsync(string url, ExtractPayload payload, CancellationToken token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", payload.UserAgent);
        req.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        req.Headers.TryAddWithoutValidation("Accept-Language", "fr-FR,fr;q=0.9,en;q=0.8");
        if (!string.IsNullOrWhiteSpace(payload.FinalUrl)) req.Headers.TryAddWithoutValidation("Referer", payload.FinalUrl);
        if (!string.IsNullOrWhiteSpace(payload.CookieHeader)) req.Headers.TryAddWithoutValidation("Cookie", payload.CookieHeader);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(_settings.SpeedLimitKBps > 0 ? 120 : 40));
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)res.StatusCode}");
        string media = res.Content.Headers.ContentType?.MediaType ?? "";
        if (media.Contains("html", StringComparison.OrdinalIgnoreCase) || media.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Réponse non-image");
        if (res.Content.Headers.ContentLength is > 40L * 1024 * 1024) throw new InvalidDataException("Image trop volumineuse");

        await using var input = await res.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream();
        byte[] buffer = new byte[32768];
        long total = 0;
        int n;
        while ((n = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), timeout.Token)) > 0)
        {
            total += n;
            if (total > 40L * 1024 * 1024) throw new InvalidDataException("Image trop volumineuse");
            output.Write(buffer, 0, n);
            Interlocked.Add(ref _totalBytes, n);
            await Limiter.ConsumeAsync(n, timeout.Token);
        }
        var data = output.ToArray();
        if (data.Length < 512) throw new InvalidDataException("Image trop petite");
        return data;
    }

    // ───────────────────────── Cache de pages (reprise) ─────────────────────────

    private static string CacheDir(DownloadJob job)
    {
        byte[] h = SHA1.HashData(Encoding.UTF8.GetBytes(job.Url));
        return Path.Combine(AppPaths.PageCache, Convert.ToHexString(h, 0, 8));
    }

    private static void PrepareCache(string cache, List<string> images)
    {
        Directory.CreateDirectory(cache);
        string manifest = Path.Combine(cache, "pages.json");
        try
        {
            if (File.Exists(manifest))
            {
                var old = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(manifest)) ?? new();
                if (old.Count != images.Count)
                {
                    foreach (var f in Directory.GetFiles(cache, "*.jpg")) File.Delete(f);
                }
            }
            File.WriteAllText(manifest, JsonSerializer.Serialize(images));
        }
        catch (Exception ex) { StartupLogger.Log("CACHE", ex); }
    }

    private static string? FindCachedPage(string cache, int index)
    {
        try { return Directory.GetFiles(cache, $"{index:D4}_*.jpg").FirstOrDefault(); }
        catch { return null; }
    }

    private static int CountCached(string cache, int total)
    {
        try { return Directory.GetFiles(cache, "*.jpg").Count(f => int.TryParse(Path.GetFileName(f).AsSpan(0, 4), out int i) && i < total); }
        catch { return 0; }
    }

    private static List<ComicWriters.Page> CachedPages(string cache)
    {
        var pages = new List<ComicWriters.Page>();
        foreach (var f in Directory.GetFiles(cache, "*.jpg").OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal))
        {
            string name = Path.GetFileNameWithoutExtension(f);
            if (name.Length < 8) continue;
            var dims = name.Substring(5).Split('x');
            if (dims.Length != 2 || !int.TryParse(dims[0], out int w) || !int.TryParse(dims[1], out int h)) continue;
            pages.Add(new ComicWriters.Page(f, w, h));
        }
        return pages;
    }

    private void BuildOutput(string cache, string temp, DownloadJob job, CancellationToken token)
    {
        var pages = CachedPages(cache);
        switch (_settings.Format)
        {
            case OutputFormat.Cbz:
                ComicWriters.WriteCbz(pages, temp, job.Series, job.Title, job.Number);
                break;
            case OutputFormat.Epub:
                ComicWriters.WriteEpub(pages, temp, job.Series, job.Title);
                break;
            default:
                using (var pdf = new StreamingPdfWriter(temp, $"{job.Series} - {job.Title}"))
                {
                    foreach (var p in pages)
                    {
                        token.ThrowIfCancellationRequested();
                        pdf.AddJpeg(File.ReadAllBytes(p.File), p.Width, p.Height);
                    }
                    pdf.Complete();
                }
                break;
        }
    }

    /// <summary>Couverture de la bibliothèque : 1re page du premier chapitre reçu.</summary>
    private static void SaveCoverIfMissing(string series, string cache)
    {
        try
        {
            string cover = LibraryStore.CoverPath(series);
            if (File.Exists(cover)) return;
            var first = CachedPages(cache).FirstOrDefault();
            if (first == null) return;
            var small = ImageCodec.ToJpeg(File.ReadAllBytes(first.File), 82, 240);
            Directory.CreateDirectory(Path.GetDirectoryName(cover)!);
            File.WriteAllBytes(cover, small.Bytes);
        }
        catch (Exception ex) { StartupLogger.Log("COVER", ex); }
    }

    private static void TryDeleteDirectory(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    // ───────────────────────── Utilitaires ─────────────────────────

    private void Requeue(DownloadJob job, bool resetCache)
    {
        job.Generation++;
        try { job.Cancellation.Cancel(); } catch { }
        job.Cancellation.Dispose();
        job.Cancellation = new CancellationTokenSource();
        job.PauseGate.Resume();
        job.Error = "";
        job.SpeedMbps = 0;
        job.PagesPerSecond = 0;
        job.AutoRetries = 0;
        if (resetCache)
        {
            job.Page = 0; job.ValidPages = 0; job.SkippedPages = 0; job.CachedPages = 0;
            job.Pages = -1; // signal : vider le cache au prochain démarrage
            job.Target = "";
        }
        job.State = JobState.Queued;
    }

    private void Reorder(IEnumerable<int> ids, bool top)
    {
        var set = ids.ToHashSet();
        lock (_gate)
        {
            var list = _jobs.Where(j => j.State != JobState.Removed).ToList();
            if (list.Count == 0) return;
            double edge = top ? list.Min(j => j.Order) : list.Max(j => j.Order);
            var moving = list.Where(j => set.Contains(j.Id)).OrderBy(j => j.Order).ToList();
            if (top) moving.Reverse();
            foreach (var j in moving) j.Order = top ? --edge : ++edge;
        }
        Notify(force: true);
    }

    private void Set(DownloadJob job, int generation, JobState state, string phase)
    {
        EnsureGeneration(job, generation);
        if (job.PauseGate.IsPaused && state.IsRunning())
        {
            job.ResumeState = state;
            job.State = JobState.Paused;
            job.Phase = "En pause • " + phase;
        }
        else
        {
            job.State = state;
            job.Phase = phase;
        }
        Notify(force: true);
    }

    private static void EnsureGeneration(DownloadJob job, int generation)
    {
        if (job.Generation != generation) throw new OperationCanceledException();
    }

    private static bool SameIdentity(DownloadJob j, ChapterCandidate c)
        => !j.SeriesGuessed && c.Number > 0 && string.Equals(j.Series, c.Series, StringComparison.OrdinalIgnoreCase)
           && Math.Abs((j.Number ?? -1) - c.Number) < 0.0001;

    public static string Sanitize(string? s)
    {
        string t = string.Join(" ", (s ?? "Série").Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
        if (t.Length > 120) t = t[..120].Trim();
        return t.Length == 0 ? "Série" : t;
    }

    private string BuildTarget(DownloadJob job)
    {
        string series = Sanitize(job.Series);
        string chapter = Sanitize(job.Title);
        string folder = _settings.FolderPerSeries ? Path.Combine(_settings.DownloadFolder, series) : _settings.DownloadFolder;
        Directory.CreateDirectory(folder);
        string number = job.Number is double n && n > 0
            ? (n % 1 == 0 ? ((int)n).ToString("D4") : n.ToString("0000.##", CultureInfo.InvariantCulture))
            : "";
        string template = _settings.FileNameTemplate;
        string name;
        if (template.Trim() == "{serie} - {chapitre}" && chapter.StartsWith(series, StringComparison.OrdinalIgnoreCase))
            name = chapter;
        else
            name = template.Replace("{serie}", series, StringComparison.OrdinalIgnoreCase)
                           .Replace("{chapitre}", chapter, StringComparison.OrdinalIgnoreCase)
                           .Replace("{numero}", number, StringComparison.OrdinalIgnoreCase)
                           .Replace("{date}", DateTime.Now.ToString("yyyy-MM-dd"), StringComparison.OrdinalIgnoreCase);
        name = Sanitize(name);
        string ext = _settings.Format switch { OutputFormat.Cbz => ".cbz", OutputFormat.Epub => ".epub", _ => ".pdf" };
        return Path.Combine(folder, name + ext);
    }

    private void NotifyThrottled()
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastNotifyTicks) < 250) return;
        Interlocked.Exchange(ref _lastNotifyTicks, now);
        Notify();
    }

    private void Notify(bool force = false)
    {
        Persist(force: false);
        try { Changed?.Invoke(); } catch { }
    }

    public void Persist(bool force)
    {
        if (_disposing || !_restored) return;
        long now = Environment.TickCount64;
        if (!force && now - Interlocked.Read(ref _lastPersistTicks) < 1000) return;
        Interlocked.Exchange(ref _lastPersistTicks, now);
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            List<object> jobs;
            lock (_gate)
            {
                jobs = _jobs.Where(j => j.State != JobState.Removed).Select(j => (object)new
                {
                    j.Id, j.Series, j.SeriesGuessed, j.Title, j.Number, j.Url, j.SeriesUrl,
                    State = (j.State == JobState.Paused ? JobState.Paused : j.State).ToString(),
                    j.Phase, j.Error, j.Page, j.Pages, j.ValidPages, j.SkippedPages, j.Target, j.AddedAt, j.Order, j.BytesDownloaded
                }).ToList();
            }
            string json = JsonSerializer.Serialize(new { nextId = _nextId, jobs }, new JsonSerializerOptions { WriteIndented = true });
            string tmp = AppPaths.Queue + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.Queue, true);
        }
        catch { }
    }

    private void RestoreQueue()
    {
        try
        {
            string path = File.Exists(AppPaths.Queue) ? AppPaths.Queue : AppPaths.LegacyQueue;
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.TryGetProperty("nextId", out var nid) && nid.TryGetInt32(out int n)) _nextId = Math.Max(1, n);
            if (!root.TryGetProperty("jobs", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
            double order = 0;
            foreach (var e in arr.EnumerateArray())
            {
                Enum.TryParse(Str(e, "State", "Queued"), true, out JobState state);
                string target = Str(e, "Target", "");
                if (state.IsRunning()) state = JobState.Queued;
                if (state == JobState.Saved && !string.IsNullOrWhiteSpace(target) && !File.Exists(target)) state = JobState.Queued;
                if (state == JobState.Removed) continue;
                var job = new DownloadJob
                {
                    Id = Int(e, "Id", _nextId++),
                    Series = Str(e, "Series", "Série"),
                    SeriesGuessed = e.TryGetProperty("SeriesGuessed", out var sg) && sg.ValueKind == JsonValueKind.True,
                    Title = Str(e, "Title", "Chapitre"),
                    Number = e.TryGetProperty("Number", out var num) && num.ValueKind == JsonValueKind.Number && num.TryGetDouble(out double d) ? d : null,
                    Url = Str(e, "Url", ""),
                    SeriesUrl = Str(e, "SeriesUrl", ""),
                    State = state,
                    ResumeState = JobState.Queued,
                    Phase = state.Label(),
                    Error = Str(e, "Error", ""),
                    Page = Int(e, "Page", 0),
                    Pages = Int(e, "Pages", 0),
                    ValidPages = Int(e, "ValidPages", 0),
                    SkippedPages = Int(e, "SkippedPages", 0),
                    Target = target,
                    AddedAt = e.TryGetProperty("AddedAt", out var at) && at.TryGetDateTime(out var dt) ? dt : DateTime.Now,
                    Order = e.TryGetProperty("Order", out var o) && o.TryGetDouble(out double od) ? od : ++order,
                    BytesDownloaded = e.TryGetProperty("BytesDownloaded", out var bd) && bd.TryGetInt64(out long b) ? b : 0
                };
                if (job.Pages < 0) job.Pages = 0;
                if (Uri.TryCreate(job.Url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
                {
                    if (state is JobState.Queued or JobState.Paused or JobState.Stopped)
                    {
                        job.CachedPages = CountCached(CacheDir(job), int.MaxValue);
                        if (job.CachedPages > 0) job.Phase = $"{state.Label()} • {job.CachedPages} page(s) en cache";
                    }
                    _jobs.Add(job);
                }
                _nextId = Math.Max(_nextId, job.Id + 1);
            }
        }
        catch (Exception ex) { StartupLogger.Log("QUEUE-RESTORE", ex); }

        static string Str(JsonElement e, string name, string def) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? def : def;
        static int Int(JsonElement e, string name, int def) => e.TryGetProperty(name, out var v) && v.TryGetInt32(out int i) ? i : def;
    }

    public void Dispose()
    {
        Persist(force: true);
        _disposing = true;
        _lifetime.Cancel();
        foreach (var j in Snapshot()) { try { j.Cancellation.Cancel(); } catch { } }
        try { _scheduler.Wait(1000); } catch { }
        _http.Dispose();
        _convert.Dispose();
        _lifetime.Dispose();
    }
}
