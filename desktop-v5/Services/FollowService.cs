using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ChapterSearchPdf.Models;

namespace ChapterSearchPdf.Services;

/// <summary>Suivi des séries : vérifie régulièrement les nouveaux chapitres des séries suivies.</summary>
public sealed class FollowService : IDisposable
{
    private readonly RendererPool _renderers;
    private readonly LibraryStore _library;
    private readonly DownloadManager _downloads;
    private readonly AppSettings _settings;
    private readonly CancellationTokenSource _life = new();
    private readonly SemaphoreSlim _one = new(1, 1);
    private DateTime _lastFullCheck = DateTime.MinValue;

    public bool IsChecking { get; private set; }
    public string Status { get; private set; } = "";

    public event Action? Changed;
    /// <summary>Nouveaux chapitres trouvés (série, nombre, ajoutés automatiquement ?).</summary>
    public event Action<SeriesInfo, int, bool>? NewChapters;

    public FollowService(RendererPool renderers, LibraryStore library, DownloadManager downloads, AppSettings settings)
    {
        _renderers = renderers;
        _library = library;
        _downloads = downloads;
        _settings = settings;
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(90), _life.Token); // laisser l'appli démarrer
            while (!_life.IsCancellationRequested)
            {
                int hours = _settings.FollowCheckHours;
                bool due = hours > 0 && (DateTime.Now - _lastFullCheck).TotalHours >= hours;
                if (due && _library.Followed().Count > 0) await CheckAllAsync();
                await Task.Delay(TimeSpan.FromMinutes(1), _life.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StartupLogger.Log("FOLLOW-LOOP", ex); }
    }

    public async Task CheckAllAsync()
    {
        _lastFullCheck = DateTime.Now;
        var list = _library.Followed();
        int i = 0;
        foreach (var s in list)
        {
            if (_life.IsCancellationRequested) break;
            i++;
            await CheckAsync(s, $"({i}/{list.Count}) ");
        }
        SetStatus(list.Count == 0 ? "Aucune série suivie" : $"Vérification terminée • {DateTime.Now:HH:mm}");
    }

    public async Task<int> CheckAsync(SeriesInfo s, string prefix = "")
    {
        if (string.IsNullOrWhiteSpace(s.SeriesUrl))
        {
            s.LastError = "Adresse de la série inconnue";
            _library.Save();
            return 0;
        }
        await _one.WaitAsync(_life.Token);
        IsChecking = true;
        try
        {
            SetStatus($"{prefix}Vérification de « {s.Name} »…");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var chapters = await _renderers.AnalyzeSeriesAsync(s.SeriesUrl, timeout.Token);
            s.LastCheck = DateTime.Now;
            if (chapters.Count == 0) { s.LastError = "Aucun chapitre détecté"; _library.Save(); return 0; }
            s.LastError = "";

            double max = chapters.Max(c => c.Number);
            if (s.LastNumber <= 0)
            {
                // 1er contrôle sans historique : on prend l'état actuel comme point de départ
                s.LastNumber = max;
                _library.Save();
                return 0;
            }

            var fresh = chapters.Where(c => c.Number > s.LastNumber + 0.0001)
                                .GroupBy(c => c.Number).Select(g => g.First())
                                .OrderBy(c => c.Number).ToList();
            foreach (var c in fresh) { c.Series = s.Name; c.SeriesUrl = s.SeriesUrl; }
            if (fresh.Count == 0) { _library.Save(); return 0; }

            s.LastNumber = Math.Max(s.LastNumber, max);
            if (s.AutoDownload)
            {
                _downloads.Add(fresh);
                s.Pending.Clear();
            }
            else
            {
                foreach (var c in fresh)
                    if (!s.Pending.Any(p => Math.Abs(p.Number - c.Number) < 0.0001)) s.Pending.Add(c);
            }
            _library.Save();
            try { NewChapters?.Invoke(s, fresh.Count, s.AutoDownload); } catch { }
            return fresh.Count;
        }
        catch (OperationCanceledException) { s.LastError = "Délai dépassé"; _library.Save(); return 0; }
        catch (Exception ex)
        {
            s.LastError = ex.Message;
            _library.Save();
            StartupLogger.Log("FOLLOW", $"{s.Name}: {ex.Message}");
            return 0;
        }
        finally
        {
            IsChecking = false;
            _one.Release();
            try { Changed?.Invoke(); } catch { }
        }
    }

    /// <summary>Ajoute à la file les nouveaux chapitres en attente d'une série.</summary>
    public int DownloadPending(SeriesInfo s)
    {
        if (s.Pending.Count == 0) return 0;
        int n = _downloads.Add(s.Pending.ToList());
        s.Pending.Clear();
        _library.Save();
        try { Changed?.Invoke(); } catch { }
        return n;
    }

    private void SetStatus(string text)
    {
        Status = text;
        try { Changed?.Invoke(); } catch { }
    }

    public void Dispose()
    {
        _life.Cancel();
    }
}
