using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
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

/// <summary>File de téléchargement vidéo : priorités, pause/reprise réelles, reprise après fermeture, réessais, limite de vitesse.</summary>
public sealed class DownloadManager : IDisposable
{
    private readonly AppSettings _settings;
    private readonly EpisodeResolver _resolver;
    private readonly Tools _tools;
    private readonly Func<string, Task<string>> _cookies;
    private readonly string _userAgent;
    private readonly object _gate = new();
    /// <summary>Flux reconnus comme pubs (durée trop courte) : jamais repris, pour aucun épisode.</summary>
    public static readonly ConcurrentDictionary<string, byte> AdUrls = new();
    private const double MinEpisodeSeconds = 60;
    private const long AdMaxBytes = 15_000_000;
    /// <summary>Par site : la source (Vidzy/Uqload/Netu…) qui a marché en dernier → essayée en premier pour les épisodes suivants.</summary>
    private static readonly ConcurrentDictionary<string, int> GoodServer = LoadGoodServers();
    private static string GoodServerFile => Path.Combine(AppPaths.Data, "sources-ok.json");
    private static ConcurrentDictionary<string, int> LoadGoodServers()
    {
        try { if (File.Exists(GoodServerFile)) return new(JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(GoodServerFile)) ?? new()); } catch { }
        return new();
    }
    /// <summary>Lecteur que l'utilisateur a choisi et qui marche (vu dans le navigateur) : les épisodes commencent par lui.</summary>
    /// <summary>Lecteur retenu pour ce site (-1 si aucun).</summary>
    public static int KnownServer(string pageUrl) => GoodServer.TryGetValue(HostOf(pageUrl), out int i) ? i : -1;

    public static void RememberServer(string pageUrl, int idx)
    {
        string h = HostOf(pageUrl);
        if (h.Length == 0 || idx < 0 || GoodServer.TryGetValue(h, out int old) && old == idx) return;
        GoodServer[h] = idx; SaveGoodServers();
        StartupLogger.Log("RESOLVE", $"{h} : lecteur {idx + 1} retenu (celui qui marche dans le navigateur)");
    }

    private static void SaveGoodServers() { try { File.WriteAllText(GoodServerFile, JsonSerializer.Serialize(GoodServer)); } catch { } }
    private static string HostOf(string url) { try { return new Uri(url).Host.Replace("www.", ""); } catch { return ""; } }
    /// <summary>Échec sur cette source : le prochain essai part de la source suivante.</summary>
    private static void NextSource(DownloadJob job) { if (job.ClickRef.Length > 0 || job.Url.Length > 0) job.ServerTry = job.LastServer + 1; }
    private readonly List<DownloadJob> _jobs = new();
    private readonly ConcurrentDictionary<int, Task> _active = new();
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _life = new();
    private readonly Task _scheduler;
    private int _nextId = 1;
    private long _totalBytes, _lastPersist, _lastNotify;
    private bool _wasBusy, _restored, _disposing;
    private int _savedSinceDrain, _errorsSinceDrain;

    public BandwidthLimiter Limiter { get; } = new();
    public long TotalBytes => Interlocked.Read(ref _totalBytes);
    public event Action? Changed;
    public event Action<DownloadJob>? JobSaved;
    public event Action<int, int>? QueueDrained;

    public DownloadManager(AppSettings settings, EpisodeResolver resolver, Tools tools, Func<string, Task<string>> cookies, string userAgent)
    {
        _settings = settings; _resolver = resolver; _tools = tools; _cookies = cookies; _userAgent = userAgent;
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            MaxConnectionsPerServer = 256,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(20),
            UseCookies = false
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        RestoreQueue();
        _restored = true;
        // anciens dossiers de morceaux (partagés entre épisodes avant la v1.1) : supprimés, chaque épisode repart proprement
        try
        {
            var keep = new HashSet<string>(_jobs.Select(WorkDir), StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(AppPaths.Parts))
                foreach (var d in Directory.GetDirectories(AppPaths.Parts)) if (!keep.Contains(d)) TryDelete(d);
        }
        catch { }
        ApplySettings();
        _scheduler = Task.Run(SchedulerAsync);
    }

    public void ApplySettings()
    {
        _settings.Normalize();
        Limiter.BytesPerSecond = (long)_settings.SpeedLimitKBps * 1024;
        HostGate.PerHost = Math.Max(_settings.ConnectionsPerHost, _settings.Connections * _settings.MaxParallel); // plusieurs épisodes sur le même serveur vidéo : chacun garde ses connexions
        Notify(true);
    }

    public IReadOnlyList<DownloadJob> Snapshot() { lock (_gate) return _jobs.Where(j => j.State != JobState.Removed).OrderBy(j => j.Order).ThenBy(j => j.Id).ToList(); }
    public DownloadJob? Find(int id) { lock (_gate) return _jobs.FirstOrDefault(j => j.Id == id); }

    public (int Active, int Queued, int Paused, int Saved, int Errors) Counts()
    {
        var s = Snapshot();
        return (s.Count(j => j.State.IsRunning()), s.Count(j => j.State == JobState.Queued), s.Count(j => j.State == JobState.Paused), s.Count(j => j.State == JobState.Saved), s.Count(j => j.State == JobState.Error));
    }

    public int Add(IEnumerable<(string Url, string Series, string Title, double? Number, MediaInfo? Media)> items, int quality, bool? paused = null)
        => Add(items.Select(i => (i.Url, i.Series, i.Title, i.Number, i.Media, new List<string>(), "")), quality, paused);

    /// <summary>Ajoute un épisode (page, bouton à cliquer) ou un flux déjà capturé, avec les autres flux vus.</summary>
    public int Add(IEnumerable<(string Url, string Series, string Title, double? Number, MediaInfo? Media, List<string> Alternates, string ClickRef)> items, int quality, bool? paused = null)
    {
        bool p = paused ?? _settings.StartPaused;
        int added = 0;
        lock (_gate)
        {
            double order = _jobs.Count == 0 ? 0 : _jobs.Max(j => j.Order);
            foreach (var it in items)
            {
                if (!Uri.TryCreate(it.Url, UriKind.Absolute, out var u)) continue;
                string media = it.Media?.Url ?? "";
                if (_jobs.Any(j => j.State != JobState.Removed && string.Equals(j.Url, u.AbsoluteUri, StringComparison.OrdinalIgnoreCase) && j.MediaUrl == media && j.ClickRef == it.ClickRef)) continue;
                _jobs.Add(new DownloadJob
                {
                    Id = _nextId++, Url = u.AbsoluteUri, Series = UrlTools.Sanitize(it.Series), Title = UrlTools.Sanitize(it.Title), Number = it.Number,
                    MediaUrl = media, Kind = it.Media?.Kind ?? MediaKind.Unknown, Referer = it.Media?.Referer ?? "", Alternates = it.Alternates ?? new(), ClickRef = it.ClickRef ?? "",
                    Quality = quality, QualityLabel = AppSettings.QualityText(quality),
                    State = p ? JobState.Paused : JobState.Queued, ResumeState = JobState.Queued, Phase = p ? "En pause" : "En attente", Order = ++order
                });
                added++;
            }
        }
        Notify(true);
        return added;
    }

    // ───────── contrôles ─────────

    public void Pause(int id)
    {
        var j = Find(id); if (j == null) return;
        if (j.State == JobState.Queued) { j.ResumeState = JobState.Queued; j.State = JobState.Paused; j.Phase = "En pause"; }
        else if (j.State.IsRunning()) { j.PauseGate.Pause(); j.ResumeState = j.State; j.State = JobState.Paused; j.SpeedBps = 0; j.Phase = $"En pause • {(int)(j.Progress * 100)} %"; }
        Notify(true);
    }

    public void Resume(int id)
    {
        var j = Find(id); if (j == null) return;
        if (j.State == JobState.Paused)
        {
            j.PauseGate.Resume();
            if (_active.ContainsKey(id) && j.ResumeState.IsRunning()) { j.State = j.ResumeState; j.Phase = "Reprise…"; }
            else { j.State = JobState.Queued; j.Phase = "En attente"; }
        }
        else if (j.State is JobState.Stopped or JobState.Error) { Requeue(j, false); j.Phase = "En attente • reprise"; }
        Notify(true);
    }

    public void Stop(int id)
    {
        var j = Find(id); if (j == null || j.State is JobState.Saved or JobState.Removed or JobState.Stopped) return;
        j.Generation++; try { j.Cancellation.Cancel(); } catch { }
        j.PauseGate.Resume(); j.State = JobState.Stopped; j.SpeedBps = 0; j.Phase = "Arrêté • reprise possible";
        Notify(true);
    }

    public void Retry(int id) { var j = Find(id); if (j == null) return; Requeue(j, true); j.Phase = "En attente • nouveau départ"; Notify(true); }

    public void Remove(int id, bool deleteFile = false)
    {
        var j = Find(id); if (j == null) return;
        j.Generation++; try { j.Cancellation.Cancel(); } catch { }
        j.PauseGate.Resume(); j.State = JobState.Removed;
        string work = WorkDir(j), target = j.Target;
        (_active.TryGetValue(id, out var t) ? t : Task.CompletedTask).ContinueWith(_ =>
        {
            TryDelete(work);
            if (deleteFile && target.Length > 0) { try { File.Delete(target); } catch { } }
        });
        Notify(true);
    }

    public void MoveToTop(IEnumerable<int> ids)
    {
        var set = ids.ToHashSet();
        lock (_gate)
        {
            double min = _jobs.Count == 0 ? 0 : _jobs.Min(j => j.Order);
            foreach (var j in _jobs.Where(j => set.Contains(j.Id)).OrderByDescending(j => j.Order)) j.Order = --min;
        }
        Notify(true);
    }

    public void MoveBy(int id, int delta)
    {
        lock (_gate)
        {
            var list = _jobs.Where(j => j.State != JobState.Removed).OrderBy(j => j.Order).ThenBy(j => j.Id).ToList();
            int i = list.FindIndex(j => j.Id == id), k = i + delta;
            if (i < 0 || k < 0 || k >= list.Count) return;
            (list[i].Order, list[k].Order) = (list[k].Order, list[i].Order);
        }
        Notify(true);
    }

    public void PauseAll() { foreach (var j in Snapshot().Where(x => x.State == JobState.Queued || x.State.IsRunning())) Pause(j.Id); }
    public void ResumeAll() { foreach (var j in Snapshot().Where(x => x.State == JobState.Paused)) Resume(j.Id); }
    public void StopAll() { foreach (var j in Snapshot().Where(x => x.State is JobState.Queued or JobState.Paused || x.State.IsRunning())) Stop(j.Id); }
    public void RetryErrors() { foreach (var j in Snapshot().Where(x => x.State == JobState.Error)) Resume(j.Id); }
    /// <summary>Vide l'historique de la file (terminés, erreurs, arrêtés) — les fichiers téléchargés restent sur le disque.</summary>
    public void ClearHistory() { foreach (var j in Snapshot().Where(x => x.State is JobState.Saved or JobState.Error or JobState.Stopped)) Remove(j.Id, false); }
    public void ClearFinished() { foreach (var j in Snapshot().Where(x => x.State == JobState.Saved)) Remove(j.Id); }

    // ───────── planificateur ─────────

    private async Task SchedulerAsync()
    {
        while (!_life.IsCancellationRequested)
        {
            try
            {
                List<DownloadJob> start; bool busy;
                lock (_gate)
                {
                    int running = _active.Keys.Count(id => _jobs.FirstOrDefault(j => j.Id == id) is { State: not JobState.Paused });
                    int free = _settings.MaxParallel - running;
                    start = free <= 0 ? new() : _jobs.Where(j => j.State == JobState.Queued && !_active.ContainsKey(j.Id)).OrderBy(j => j.Order).Take(free).ToList();
                    foreach (var j in start) { j.State = JobState.Render; j.Phase = "Démarrage…"; }
                    busy = _jobs.Any(j => j.State == JobState.Queued || j.State.IsRunning());
                }
                foreach (var j in start)
                {
                    int gen = j.Generation;
                    var t = Task.Run(() => RunAsync(j, gen));
                    _active[j.Id] = t;
                    _ = t.ContinueWith(_ => { _active.TryRemove(j.Id, out Task? _); Notify(true); });
                }
                if (_wasBusy && !busy && _active.IsEmpty && (_savedSinceDrain + _errorsSinceDrain) > 0)
                {
                    int s = _savedSinceDrain, e = _errorsSinceDrain; _savedSinceDrain = _errorsSinceDrain = 0;
                    try { QueueDrained?.Invoke(s, e); } catch { }
                }
                _wasBusy = busy || !_active.IsEmpty;
                await Task.Delay(200, _life.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { StartupLogger.Log("SCHEDULER", ex); await Task.Delay(500); }
        }
    }

    private async Task RunAsync(DownloadJob job, int gen)
    {
        var token = job.Cancellation.Token;
        try
        {
            await job.PauseGate.WaitAsync(token);
            string folder = _settings.FolderPerSeries ? Path.Combine(_settings.DownloadFolder, UrlTools.Sanitize(job.Series)) : _settings.DownloadFolder;
            Directory.CreateDirectory(folder);
            string baseName = UrlTools.Sanitize(_settings.FileNameTemplate
                .Replace("{serie}", job.Series, StringComparison.OrdinalIgnoreCase)
                .Replace("{titre}", job.Title, StringComparison.OrdinalIgnoreCase)
                .Replace("{numero}", job.Number?.ToString("00") ?? "", StringComparison.OrdinalIgnoreCase)
                .Replace("{qualite}", job.QualityLabel, StringComparison.OrdinalIgnoreCase));
            if (baseName.StartsWith(job.Series + " - " + job.Series, StringComparison.OrdinalIgnoreCase)) baseName = baseName[(job.Series.Length + 3)..];
            string targetNoExt = Path.Combine(folder, baseName);
            if (_settings.SkipExisting)
            {
                var existing = new[] { ".mp4", ".ts", ".mkv", ".webm" }.Select(e => targetNoExt + e).FirstOrDefault(File.Exists);
                if (existing != null && new FileInfo(existing).Length < AdMaxBytes && await _tools.DurationAsync(existing, "", "", token) is >= 0 and < MinEpisodeSeconds) { try { File.Delete(existing); } catch { } existing = null; } // ancienne pub enregistrée par erreur
                if (existing != null) { job.Target = existing; job.FinishedAt = DateTime.Now; Set(job, gen, JobState.Saved, "Déjà présent • ignoré"); return; }
            }
            // ancien fichier verrouillé (ouvert dans VLC / l'aperçu de l'Explorateur) : on écrit à côté sous un autre nom
            if (new[] { ".mp4", ".ts", ".mkv", ".webm" }.Any(e => File.Exists(targetNoExt + e)))
                targetNoExt += $" ({job.Id})";

            // 1) trouver le flux si besoin
            bool leftover = Directory.Exists(WorkDir(job)) && Directory.GetFiles(WorkDir(job), "source.*").Any(f => new FileInfo(f).Length > 1_000_000);
            if (!leftover && (string.IsNullOrEmpty(job.MediaUrl) || job.Kind == MediaKind.Unknown)) await ResolveAsync(job, gen, token);

            string cookie = "";
            try { cookie = await _cookies(job.MediaUrl.Length > 0 ? job.MediaUrl : job.Url); } catch { }
            string work = WorkDir(job);
            Directory.CreateDirectory(work);
            var ctx = new DownloadContext
            {
                Job = job, Http = _http, Limiter = Limiter, Connections = _settings.Connections, WorkDir = work, Token = token, Cookie = cookie, UserAgent = _userAgent,
                OnBytes = n => Interlocked.Add(ref _totalBytes, n),
                Notify = () => NotifyThrottled()
            };

            string final;
            try
            {
                // vidéo déjà téléchargée dont la réduction a été interrompue : on la reprend sans retélécharger
                string? left = Directory.GetFiles(work, "source.*").FirstOrDefault(f => new FileInfo(f).Length > 1_000_000);
                if (left != null)
                {
                    final = targetNoExt + Path.GetExtension(left);
                    File.Move(left, final, true);
                    StartupLogger.Log("DL", $"{job.Title} : vidéo déjà reçue, reprise à la réduction");
                }
                else
                {
                    await ChooseBestStreamAsync(job, ctx);
                    KeepOrClearWork(job, work);
                    CheckNotOtherEpisode(job);
                    Set(job, gen, JobState.Download, $"Téléchargement • {job.Kind} • {job.QualityLabel}");
                    final = await Download(job, ctx, targetNoExt);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException && !token.IsCancellationRequested && job.Kind != MediaKind.YtDlp)
            {
                // lien expiré ou capture incomplète : nouvelle recherche du flux puis 2e essai (yt-dlp en dernier recours)
                // morceau refusé (lien expiré) : mêmes source + nouveaux liens, on garde les morceaux déjà reçus ; sinon source suivante
                bool refresh = ex is HttpRequestException && ex.Message.StartsWith("Morceau") && job.ReceivedBytes > 0;
                if (refresh) { job.ServerTry = job.LastServer; Set(job, gen, JobState.Render, "Lien expiré • nouveaux liens, reprise sans perte…"); }
                else { NextSource(job); Set(job, gen, JobState.Render, "Source en échec • essai d'une autre source…"); TryDelete(work); Directory.CreateDirectory(work); job.WorkSource = -1; }
                job.MediaUrl = ""; job.Kind = MediaKind.Unknown; job.ReceivedBytes = 0; job.TotalBytes = 0; job.Segments = job.SegmentsDone = 0;
                await ResolveAsync(job, gen, token);
                await ChooseBestStreamAsync(job, ctx);
                KeepOrClearWork(job, work);
                CheckNotOtherEpisode(job);
                Set(job, gen, JobState.Download, $"Téléchargement • {job.Kind} • {job.QualityLabel}");
                final = await Download(job, ctx, targetNoExt);
            }
            // jamais « Terminé » pour un fichier vide ou une pub
            long len = new FileInfo(final).Length;
            if (len < 400_000)
            {
                try { File.Delete(final); } catch { }
                if (job.MediaUrl.Length > 0) AdUrls.TryAdd(job.MediaUrl, 0);
                throw new InvalidDataException($"Fichier trop petit ({len} o) : c'était une pub ou un faux flux. Lance la vraie vidéo puis réessaie.");
            }

            double secs = await _tools.DurationAsync(final, "", "", token);
            StartupLogger.Log("DL", $"{job.Series} {job.Title} : fichier {len / 1048576.0:0.0} Mo, {secs:0} s, {job.Kind} {job.MediaUrl}");
            double minOk = Recipes.MinSeconds(job.Url, MinEpisodeSeconds);
            if (secs >= MinEpisodeSeconds && secs < minOk)
            {
                if (job.MediaUrl.Length > 0) job.BadMedia.Add(job.MediaUrl);
                try { File.Delete(final); } catch { }
                throw new InvalidDataException($"Vidéo de {secs:0} s alors qu'un épisode dure ~{minOk / 0.4:0} s : aperçu ou pub. Nouvelle recherche…");
            }
            if (secs >= 0 && secs < MinEpisodeSeconds && len < AdMaxBytes) // une pub est courte ET légère : un gros fichier n'est jamais une pub
            {
                if (job.MediaUrl.Length > 0) AdUrls.TryAdd(job.MediaUrl, 0);
                try { File.Delete(final); } catch { }
                throw new InvalidDataException($"Vidéo de {secs:0} s seulement : c'était une pub. Nouvelle recherche du vrai épisode…");
            }

            // même fichier (au octet près) qu'un autre épisode de la série : le lecteur n'avait pas changé d'épisode
            var twin = Snapshot().FirstOrDefault(o => o.Id != job.Id && o.State == JobState.Saved && o.Series == job.Series && o.Number != job.Number
                                                   && o.Target.Length > 0 && File.Exists(o.Target) && new FileInfo(o.Target).Length == len);
            if (twin != null)
            {
                if (job.MediaUrl.Length > 0) job.BadMedia.Add(job.MediaUrl);
                try { File.Delete(final); } catch { }
                throw new InvalidDataException($"Même vidéo que « {twin.Title} » : le lecteur n'avait pas changé d'épisode. Nouvel essai…");
            }

            // le site n'a pas la qualité choisie (ex. que du 1080p) : réduction à la qualité voulue → fichier léger
            if (_settings.ReduceSize && job.Quality > 0 && _tools.Ffmpeg != null && secs > 0) // case « Réduire » cochée : version légère même si le site n'a pas la qualité choisie
            {
                int h = await _tools.HeightAsync(final, token);
                if (h > job.Quality + 40)
                {
                    // tout se fait dans le dossier de travail : dans ton dossier, il n'y a jamais qu'UNE vidéo, déjà réduite
                    try { File.Delete(Path.Combine(Path.GetDirectoryName(final)!, Path.GetFileNameWithoutExtension(final) + ".reduit.mp4")); } catch { }
                    Directory.CreateDirectory(work);
                    string src = Path.Combine(work, "source" + Path.GetExtension(final));
                    string small = Path.Combine(work, "reduit.mp4");
                    File.Move(final, src, true);
                    Set(job, gen, JobState.Pdf, $"Réduction {h}p → {job.Quality}p : en attente de son tour (2 à la fois)…");
                    job.TotalBytes = 100; job.ReceivedBytes = 0;
                    long before = len;
                    bool ok = false;
                    try { ok = await _tools.ReduceAsync(src, small, job.Quality, secs, pct => { if (job.Generation == gen) { job.Phase = $"Réduction {h}p → {job.Quality}p • {pct} %"; job.ReceivedBytes = pct; NotifyThrottled(); } }, token); }
                    catch { File.Move(src, final, true); throw; }
                    string dest = Path.ChangeExtension(final, ".mp4");
                    if (ok)
                    {
                        File.Move(small, dest, true);
                        try { File.Delete(src); } catch { }
                        if (!string.Equals(dest, final, StringComparison.OrdinalIgnoreCase)) try { File.Delete(final); } catch { }
                        final = dest; len = new FileInfo(final).Length; job.ReceivedBytes = job.TotalBytes = len;
                        job.QualityLabel = job.Quality + "p";
                        StartupLogger.Log("DL", $"{job.Title} : réduit {h}p → {job.Quality}p, {before / 1048576} Mo → {len / 1048576} Mo");
                    }
                    else { job.ReceivedBytes = job.TotalBytes = len; try { File.Delete(small); } catch { } File.Move(src, final, true); StartupLogger.Log("DL", $"{job.Title} : réduction impossible, fichier d'origine gardé"); }
                }
            }

            EnsureGen(job, gen);
            if (job.ClickRef.Length > 0 || job.ServerName.Length > 0) { GoodServer[HostOf(job.Url)] = job.LastServer; SaveGoodServers(); }
            job.ServerTry = -1; job.WorkSource = -1;
            job.Target = final;
            TryDelete(work);
            job.SpeedBps = 0; job.Connections = 0; job.FinishedAt = DateTime.Now; job.Error = "";
            if (job.TotalBytes <= 0) job.TotalBytes = job.ReceivedBytes = new FileInfo(final).Length;
            Set(job, gen, JobState.Saved, $"Terminé • {Path.GetExtension(final).TrimStart('.').ToUpperInvariant()} • {job.QualityLabel}");
            Interlocked.Increment(ref _savedSinceDrain);
            try { JobSaved?.Invoke(job); } catch { }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // « Arrêté » seulement si TU as arrêté (ou mis en pause) ; un délai réseau dépassé est une erreur retentée
            if (job.Generation == gen && job.State != JobState.Removed) { job.State = JobState.Stopped; job.Phase = "Arrêté"; Notify(true); }
        }
        catch (Exception ex)
        {
            if (job.Generation != gen || job.State == JobState.Removed) return;
            job.SpeedBps = 0;
            bool fatal = ex is ProtectedMediaException or NeedToolException;
            if (ex is InvalidDataException or HttpRequestException or IOException or NeedToolException) { job.MediaUrl = ""; job.Kind = MediaKind.Unknown; job.Alternates.Clear(); NextSource(job); } // prochain essai : autre source
            if (ex is NeedToolException && job.AutoRetries < 1) fatal = false; // une seule nouvelle tentative : sinon l'épisode resterait des minutes en « Analyse »
            StartupLogger.Log("DL", $"{job.Series} {job.Title} : erreur {ex.GetType().Name} : {ex.Message}");
            // VOSTFR introuvable après 2 essais : on essaie la VF (ou l'inverse), la vidéo qui existe
            string? otherLang = job.LangTried || job.AutoRetries < 2 ? null : SwitchLang(job.Url);
            if (otherLang != null && !_life.IsCancellationRequested)
            {
                bool toVf = Regex.IsMatch(otherLang, @"(^|[/\-_])vf([/\-_.]|$)", RegexOptions.IgnoreCase);
                StartupLogger.Log("DL", $"{job.Title} : {(toVf ? "VOSTFR" : "VF")} introuvable → essai en {(toVf ? "VF" : "VOSTFR")} : {otherLang}");
                job.LangTried = true; job.Url = otherLang; job.AutoRetries = 0; job.ServerTry = -1;
                if (!job.Title.Contains(toVf ? "(VF)" : "(VOSTFR)")) job.Title += toVf ? " (VF)" : " (VOSTFR)";
                job.Error = ""; job.State = JobState.Queued; job.Phase = toVf ? "VOSTFR introuvable → essai en VF" : "VF introuvable → essai en VOSTFR";
                Notify(true);
                return;
            }
            if (!fatal && job.AutoRetries < _settings.AutoRetry && !_life.IsCancellationRequested)
            {
                job.AutoRetries++;
                job.Error = ex.Message;
                job.Phase = $"Erreur • nouvel essai {job.AutoRetries}/{_settings.AutoRetry} dans 5 s";
                Notify(true);
                try { await Task.Delay(5000, token); } catch { }
                if (job.Generation == gen && job.State.IsRunning()) { job.State = JobState.Queued; job.Phase = "En attente • nouvel essai"; Notify(true); }
                return;
            }
            job.Error = ex.Message; job.State = JobState.Error; job.Phase = "Erreur";
            Interlocked.Increment(ref _errorsSinceDrain);
            StartupLogger.Log("JOB", $"#{job.Id} {job.Url} : {ex.Message}");
            Notify(true);
        }
    }

    /// <summary>« …/saison1-vostfr/… » ↔ « …/saison1-vf/… » (même épisode dans l'autre langue), null si rien à changer.</summary>
    private static string? SwitchLang(string url)
    {
        var m = Regex.Match(url, @"(?<=[/\-_])vostfr(?=[/\-_.?#]|$)", RegexOptions.IgnoreCase);
        if (m.Success) return url[..m.Index] + "vf" + url[(m.Index + m.Length)..];
        m = Regex.Match(url, @"(?<=[/\-_])vf(?=[/\-_.?#]|$)", RegexOptions.IgnoreCase);
        if (m.Success) return url[..m.Index] + "vostfr" + url[(m.Index + m.Length)..];
        return null;
    }

    private async Task<string> Download(DownloadJob job, DownloadContext ctx, string targetNoExt)
    {
        switch (job.Kind)
        {
            case MediaKind.Hls:
                try { return await HlsDownloader.RunAsync(ctx, job.MediaUrl, targetNoExt, _tools, _settings.RemuxToMp4); }
                catch (NotSupportedException) when (_tools.YtDlp != null) { job.Kind = MediaKind.YtDlp; return await YtDlpDownloader.RunAsync(ctx, job.MediaUrl, targetNoExt, _tools, _settings.SpeedLimitKBps); }
            case MediaKind.Direct:
                {
                    string ext = Path.GetExtension(new Uri(job.MediaUrl).AbsolutePath).ToLowerInvariant();
                    if (ext is not (".mp4" or ".webm" or ".mkv" or ".mov")) ext = ".mp4";
                    if (job.QualityLabel is "" or "Meilleure") { int h = UrlTools.QualityIn(job.MediaUrl); if (h > 0) job.QualityLabel = h + "p"; }
                    return await SegmentedDownloader.RunAsync(ctx, job.MediaUrl, targetNoExt + ext);
                }
            case MediaKind.Dash:
            case MediaKind.YtDlp:
            default:
                return await YtDlpDownloader.RunAsync(ctx, string.IsNullOrEmpty(job.MediaUrl) ? job.Url : job.MediaUrl, targetNoExt, _tools, _settings.SpeedLimitKBps);
        }
    }

    /// <summary>Parmi les flux HLS vus sur la page, garde le plus long (une pub dure quelques secondes).</summary>
    /// <summary>Les morceaux déjà reçus ne sont gardés que s'ils viennent de la même source (sinon vidéo mélangée).</summary>
    /// <summary>Le flux trouvé est déjà celui d'un autre épisode de la même série : mauvais épisode, on cherche ailleurs.</summary>
    private void CheckNotOtherEpisode(DownloadJob job)
    {
        if (job.MediaUrl.Length == 0) return;
        var other = Snapshot().FirstOrDefault(o => o.Id != job.Id && o.Series == job.Series && o.Number != job.Number && o.MediaUrl == job.MediaUrl
                                                 && o.State is JobState.Download or JobState.Saved or JobState.Engine5);
        if (other == null) return;
        job.BadMedia.Add(job.MediaUrl);
        throw new InvalidDataException($"Flux identique à « {other.Title} » : mauvais épisode capté. Nouvel essai…");
    }

    private void KeepOrClearWork(DownloadJob job, string work)
    {
        if (job.WorkSource >= 0 && job.WorkSource != job.LastServer) { TryDelete(work); Directory.CreateDirectory(work); job.ReceivedBytes = 0; }
        job.WorkSource = job.LastServer;
    }

    private async Task ChooseBestStreamAsync(DownloadJob job, DownloadContext ctx)
    {
        job.Alternates.RemoveAll(a => AdUrls.ContainsKey(a) || job.BadMedia.Contains(a));
        if (job.MediaUrl.Length > 0 && (AdUrls.ContainsKey(job.MediaUrl) || job.BadMedia.Contains(job.MediaUrl))) { job.MediaUrl = job.Alternates.FirstOrDefault() ?? ""; job.Kind = job.MediaUrl.Length == 0 ? MediaKind.Unknown : UrlTools.KindOf(job.MediaUrl); }
        if (job.MediaUrl.Length == 0) throw new InvalidDataException("Aucune vidéo valable vue sur ce lecteur : essai du lecteur suivant…");
        // durée minimale d'un vrai épisode sur ce site (apprise sur l'épisode lancé à la main) : en dessous = pub ou aperçu
        double min = Recipes.MinSeconds(job.Url, MinEpisodeSeconds);
        bool learned = Recipes.Get(job.Url) != null;
        // vidéo directe (mp4…) : pubs pré-roll souvent en mp4 → vérifier la durée avant de télécharger
        if (job.Kind == MediaKind.Direct && _tools.Ffmpeg != null)
        {
            var direct = new List<string> { job.MediaUrl };
            direct.AddRange(job.Alternates.Where(a => UrlTools.KindOf(a) == MediaKind.Direct && !direct.Contains(a)));
            string bestD = ""; double bestDurD = -1;
            job.Phase = "Choix du bon flux…"; Notify(true);
            foreach (var u in direct.Take(6))
            {
                double d = await _tools.DurationAsync(u, job.Referer, ctx.UserAgent, ctx.Token);
                StartupLogger.Log("DL", $"{job.Title} : flux direct {d:0} s {u}");
                if (d >= 0 && d < MinEpisodeSeconds) { AdUrls.TryAdd(u, 0); continue; }
                if (d >= 0 && d < min) { job.BadMedia.Add(u); StartupLogger.Log("DL", $"{job.Title} : {d:0} s < {min:0} s attendues → aperçu/pub écarté"); continue; }
                // durée illisible et autre hébergeur que la vraie vidéo connue : pas sûr → on ne le prend pas
                if (d < 0 && learned && !Recipes.SameHost(job.Url, u)) continue;
                if (d > bestDurD) { bestDurD = d; bestD = u; }
            }
            if (bestD.Length == 0 && job.Alternates.All(a => UrlTools.KindOf(a) != MediaKind.Hls))
                throw new InvalidDataException("Aucune vidéo valable vue sur ce lecteur : essai du lecteur suivant…");
            if (bestD.Length > 0) { job.MediaUrl = bestD; return; }
            job.MediaUrl = ""; job.Kind = MediaKind.Unknown;
        }
        var hls = new List<string>();
        if (job.Kind == MediaKind.Hls && job.MediaUrl.Length > 0) hls.Add(job.MediaUrl);
        hls.AddRange(job.Alternates.Where(a => a.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) && !hls.Contains(a)));
        if (hls.Count == 0) return;
        job.Phase = "Choix du bon flux…"; Notify(true);
        string best = ""; double bestDur = 0;
        foreach (var u in hls)
        {
            double d = await HlsDownloader.ProbeAsync(ctx, u);
            StartupLogger.Log("DL", $"{job.Title} : flux HLS {d:0} s {u}");
            if (d > bestDur) { bestDur = d; best = u; }
        }
        if (best.Length == 0) return;
        if (bestDur < MinEpisodeSeconds) throw new InvalidDataException($"Seul un flux de {bestDur:0} s a été vu (pub). Lance la vraie vidéo puis réessaie.");
        if (bestDur < min) { foreach (var u in hls) job.BadMedia.Add(u); throw new InvalidDataException($"Flux de {bestDur:0} s seulement ({min:0} s attendues) : aperçu ou pub. Essai du lecteur suivant…"); }
        job.MediaUrl = best; job.Kind = MediaKind.Hls;
    }

    private async Task ResolveAsync(DownloadJob job, int gen, CancellationToken token)
    {
        // lien direct collé (mp4 / m3u8) : rien à chercher
        string path = new Uri(job.Url).AbsolutePath.ToLowerInvariant();
        if (path.EndsWith(".m3u8")) { job.MediaUrl = job.Url; job.Kind = MediaKind.Hls; return; }
        if (path.EndsWith(".mp4") || path.EndsWith(".webm") || path.EndsWith(".mkv")) { job.MediaUrl = job.Url; job.Kind = MediaKind.Direct; return; }
        if (path.EndsWith(".mpd")) { job.MediaUrl = job.Url; job.Kind = MediaKind.Dash; return; }

        Set(job, gen, JobState.Render, job.ClickRef.Length > 0 ? "Ouverture de l'épisode sur la page…" : "Recherche de la vidéo sur la page…");
        int startServer = job.ServerTry >= 0 ? job.ServerTry : GoodServer.GetValueOrDefault(HostOf(job.Url), 0);
        if (startServer > 0) Set(job, gen, JobState.Render, $"Essai d'une autre source (n° {startServer + 1})…");
        // garde-fou : une recherche ne peut jamais bloquer plus de 5 min (la fenêtre cachée est alors libérée)
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(token);
        guard.CancelAfter(TimeSpan.FromMinutes(5));
        List<MediaInfo> found;
        try
        {
            found = await _resolver.ResolveAsync(job.Url, guard.Token, job.ClickRef, startServer, (idx, name) => { job.LastServer = idx; job.ServerName = name; }, msg => { if (job.Generation == gen) { job.Phase = (job.AutoRetries > 0 ? $"Essai {job.AutoRetries + 1}/{_settings.AutoRetry + 1} • " : "") + msg; NotifyThrottled(); } });
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            StartupLogger.Log("RESOLVE", $"{job.Url} {job.ClickRef} : recherche arrêtée au bout de 5 min");
            throw new InvalidDataException("Recherche trop longue (5 min) : essai d'une autre source…");
        }
        EnsureGen(job, gen);
        found = found.Where(m => !AdUrls.ContainsKey(m.Url) && !job.BadMedia.Contains(m.Url)).ToList();
        // même hébergeur que la vraie vidéo apprise sur ce site : ces flux passent en premier (les autres = pubs probables)
        var known = found.Where(m => Recipes.SameHost(job.Url, m.Url)).ToList();
        var pick = MediaSniffer.Pick(known.Count > 0 ? known : found, job.Quality);
        if (pick != null)
        {
            job.MediaUrl = pick.Url; job.Kind = pick.Kind; job.Referer = pick.Referer;
            job.Alternates = found.Where(m => m.Url != pick.Url).OrderByDescending(m => Recipes.SameHost(job.Url, m.Url)).Select(m => m.Url).ToList();
            Set(job, gen, JobState.Engine5, $"Vidéo trouvée • {pick.Label}{(job.ServerName.Length > 0 ? " • source " + job.ServerName : "")}");
            return;
        }
        if (_tools.YtDlp != null) { job.MediaUrl = ""; job.Kind = MediaKind.YtDlp; Set(job, gen, JobState.Engine5, "Passage par yt-dlp…"); return; }
        throw new NeedToolException("Aucune vidéo trouvée : le lecteur de ce site ne s'est pas lancé (site protégé ?). Lance l'épisode toi-même dans le navigateur puis « Télécharger la vidéo ».");
    }

    // ───────── utilitaires ─────────

    // un dossier par épisode : les épisodes d'une même page (boutons) ne doivent jamais partager leurs morceaux
    private static string WorkDir(DownloadJob j) => Path.Combine(AppPaths.Parts, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(j.Url + "|" + j.ClickRef + "|" + j.Quality + "|" + j.Id)), 0, 8));
    private static void TryDelete(string dir) { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }

    private void Requeue(DownloadJob j, bool reset)
    {
        j.Generation++; try { j.Cancellation.Cancel(); } catch { }
        j.Cancellation = new CancellationTokenSource(); j.PauseGate.Resume();
        j.Error = ""; j.SpeedBps = 0; j.AutoRetries = 0;
        if (reset)
        {
            string w = WorkDir(j);
            (_active.TryGetValue(j.Id, out var t) ? t : Task.CompletedTask).ContinueWith(_ => TryDelete(w)).Wait(3000);
            j.ReceivedBytes = j.TotalBytes = 0; j.Segments = j.SegmentsDone = 0; j.MediaUrl = ""; j.Kind = MediaKind.Unknown; j.Target = ""; j.Alternates.Clear();
        }
        j.State = JobState.Queued;
    }

    private void Set(DownloadJob j, int gen, JobState state, string phase)
    {
        EnsureGen(j, gen);
        if (j.PauseGate.IsPaused && state.IsRunning()) { j.ResumeState = state; j.State = JobState.Paused; j.Phase = "En pause • " + phase; }
        else { j.State = state; j.Phase = phase; }
        Notify(true);
    }

    private static void EnsureGen(DownloadJob j, int gen) { if (j.Generation != gen) throw new OperationCanceledException(); }

    private void NotifyThrottled()
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastNotify) < 300) return;
        Interlocked.Exchange(ref _lastNotify, now);
        Notify(false);
    }

    private void Notify(bool force)
    {
        Persist(false);
        try { Changed?.Invoke(); } catch { }
    }

    public void Persist(bool force)
    {
        if (_disposing || !_restored) return;
        long now = Environment.TickCount64;
        if (!force && now - Interlocked.Read(ref _lastPersist) < 1000) return;
        Interlocked.Exchange(ref _lastPersist, now);
        try
        {
            List<object> list;
            lock (_gate)
                list = _jobs.Where(j => j.State != JobState.Removed).Select(j => (object)new
                {
                    j.Id, j.Series, j.Title, j.Number, j.Url, j.MediaUrl, Kind = j.Kind.ToString(), j.Referer, j.Quality, j.QualityLabel, j.ClickRef, j.ServerTry, j.LastServer, j.Alternates,
                    State = j.State.ToString(), j.Error, j.ReceivedBytes, j.TotalBytes, j.Target, j.Order, j.AddedAt
                }).ToList();
            Directory.CreateDirectory(AppPaths.Data);
            File.WriteAllText(AppPaths.Queue + ".tmp", JsonSerializer.Serialize(new { nextId = _nextId, jobs = list }));
            File.Move(AppPaths.Queue + ".tmp", AppPaths.Queue, true);
        }
        catch { }
    }

    private void RestoreQueue()
    {
        try
        {
            if (!File.Exists(AppPaths.Queue)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(AppPaths.Queue));
            var root = doc.RootElement;
            if (root.TryGetProperty("nextId", out var n) && n.TryGetInt32(out int ni)) _nextId = ni;
            foreach (var e in root.GetProperty("jobs").EnumerateArray())
            {
                string S(string k, string d = "") => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? d : d;
                long L(string k, long def = 0) => e.TryGetProperty(k, out var v) && v.TryGetInt64(out long x) ? x : def;
                Enum.TryParse(S("State", "Queued"), out JobState st);
                if (st.IsRunning()) st = JobState.Queued;
                Enum.TryParse(S("Kind", "Unknown"), out MediaKind kind);
                var j = new DownloadJob
                {
                    Id = (int)L("Id"), Series = S("Series", "Vidéos"), Title = S("Title", "Vidéo"), Url = S("Url"), MediaUrl = S("MediaUrl"), Kind = kind, Referer = S("Referer"), ClickRef = S("ClickRef"), ServerTry = (int)L("ServerTry", -1), LastServer = (int)L("LastServer"),
                    Alternates = e.TryGetProperty("Alternates", out var al) && al.ValueKind == JsonValueKind.Array ? al.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : new(),
                    Quality = (int)L("Quality"), QualityLabel = S("QualityLabel"), State = st, Phase = st.Label(), Error = S("Error"),
                    ReceivedBytes = L("ReceivedBytes"), TotalBytes = L("TotalBytes"), Target = S("Target"),
                    Order = e.TryGetProperty("Order", out var o) && o.TryGetDouble(out double od) ? od : _jobs.Count,
                    Number = e.TryGetProperty("Number", out var nm) && nm.ValueKind == JsonValueKind.Number ? nm.GetDouble() : null
                };
                if (st == JobState.Saved && (j.Target.Length == 0 || !File.Exists(j.Target))) { j.State = JobState.Queued; j.Phase = "En attente"; }
                if (j.Url.Length > 0) _jobs.Add(j);
                _nextId = Math.Max(_nextId, j.Id + 1);
            }
        }
        catch (Exception ex) { StartupLogger.Log("QUEUE", ex); }
    }

    public void Dispose()
    {
        Persist(true);
        _disposing = true;
        _life.Cancel();
        foreach (var j in Snapshot()) { try { j.Cancellation.Cancel(); } catch { } }
        _http.Dispose();
    }
}
