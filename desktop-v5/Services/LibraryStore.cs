using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChapterSearchPdf.Models;

namespace ChapterSearchPdf.Services;

public sealed class SeriesInfo
{
    public string Name { get; set; } = "";
    public string SeriesUrl { get; set; } = "";
    public bool Followed { get; set; }
    public bool AutoDownload { get; set; }
    /// <summary>Plus grand numéro de chapitre connu (téléchargé ou déjà vu au suivi).</summary>
    public double LastNumber { get; set; }
    public DateTime? LastCheck { get; set; }
    public string LastError { get; set; } = "";
    /// <summary>Nouveaux chapitres trouvés et pas encore ajoutés à la file.</summary>
    public List<ChapterCandidate> Pending { get; set; } = new();
    public DateTime AddedAt { get; set; } = DateTime.Now;
}

public sealed class LibraryData
{
    public Dictionary<string, SeriesInfo> Series { get; set; } = new();
    public HashSet<string> Read { get; set; } = new();
}

public sealed record LibraryItem(string Path, string Series, string Name, long Size, DateTime Date, double? Number, string Format);

/// <summary>Bibliothèque : séries connues, suivi, état lu/non lu, couvertures.</summary>
public sealed class LibraryStore
{
    private readonly object _lock = new();
    private LibraryData _data = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public event Action? Changed;

    public LibraryStore() { Load(); }

    public static string Key(string series) => DownloadManager.Sanitize(series).ToLowerInvariant();

    public static string CoverPath(string series)
        => Path.Combine(AppPaths.Covers, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(Key(series))), 0, 8) + ".jpg");

    public List<SeriesInfo> AllSeries() { lock (_lock) return _data.Series.Values.ToList(); }
    public List<SeriesInfo> Followed() { lock (_lock) return _data.Series.Values.Where(s => s.Followed).OrderBy(s => s.Name).ToList(); }
    public int PendingCount() { lock (_lock) return _data.Series.Values.Where(s => s.Followed).Sum(s => s.Pending.Count); }

    public SeriesInfo? Find(string series) { lock (_lock) return _data.Series.TryGetValue(Key(series), out var s) ? s : null; }

    public SeriesInfo GetOrAdd(string series)
    {
        lock (_lock)
        {
            string k = Key(series);
            if (!_data.Series.TryGetValue(k, out var s))
                _data.Series[k] = s = new SeriesInfo { Name = DownloadManager.Sanitize(series) };
            return s;
        }
    }

    /// <summary>Appelé quand un chapitre est enregistré.</summary>
    public void RecordDownloaded(string series, double? number, string seriesUrl)
    {
        lock (_lock)
        {
            var s = GetOrAdd(series);
            if (number is double n && n > s.LastNumber) s.LastNumber = n;
            if (string.IsNullOrWhiteSpace(s.SeriesUrl) && !string.IsNullOrWhiteSpace(seriesUrl)) s.SeriesUrl = seriesUrl;
            if (number is double m) s.Pending.RemoveAll(c => Math.Abs(c.Number - m) < 0.0001);
        }
        Save();
    }

    public SeriesInfo Follow(string series, string seriesUrl, bool autoDownload, IEnumerable<LibraryItem>? files = null)
    {
        SeriesInfo s;
        lock (_lock)
        {
            s = GetOrAdd(series);
            s.Followed = true;
            s.AutoDownload = autoDownload;
            if (!string.IsNullOrWhiteSpace(seriesUrl)) s.SeriesUrl = seriesUrl;
            if (files != null)
            {
                double max = files.Where(f => Key(f.Series) == Key(series) && f.Number.HasValue).Select(f => f.Number!.Value).DefaultIfEmpty(0).Max();
                if (max > s.LastNumber) s.LastNumber = max;
            }
        }
        Save();
        return s;
    }

    public void Unfollow(string series)
    {
        lock (_lock) { var s = Find(series); if (s != null) { s.Followed = false; s.Pending.Clear(); } }
        Save();
    }

    public bool IsRead(string path) { lock (_lock) return _data.Read.Contains(path.ToLowerInvariant()); }

    public void SetRead(string path, bool read)
    {
        lock (_lock) { if (read) _data.Read.Add(path.ToLowerInvariant()); else _data.Read.Remove(path.ToLowerInvariant()); }
        Save();
    }

    /// <summary>Liste les PDF/CBZ/EPUB du dossier de téléchargement.</summary>
    public static List<LibraryItem> Scan(string root)
    {
        var list = new List<LibraryItem>();
        if (!Directory.Exists(root)) return list;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories).ToList(); }
        catch { return list; }
        string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var f in files)
        {
            string ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext is not (".pdf" or ".cbz" or ".epub")) continue;
            try
            {
                var fi = new FileInfo(f);
                string name = Path.GetFileNameWithoutExtension(f);
                string rel = Path.GetFullPath(f).StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(f)[rootFull.Length..] : name;
                string series = rel.Contains(Path.DirectorySeparatorChar) ? rel.Split(Path.DirectorySeparatorChar)[0]
                              : name.Contains(" - ") ? name[..name.IndexOf(" - ", StringComparison.Ordinal)] : "Divers";
                list.Add(new LibraryItem(fi.FullName, series, name, fi.Length, fi.LastWriteTime, UrlTools.ExtractNumber(name), ext.TrimStart('.').ToUpperInvariant()));
            }
            catch { }
        }
        return list;
    }

    public void Load()
    {
        try
        {
            if (File.Exists(AppPaths.Library))
            {
                var d = JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(AppPaths.Library), Json);
                if (d != null)
                {
                    // clés normalisées (insensibles à la casse)
                    d.Series = d.Series.Values.GroupBy(s => Key(s.Name)).ToDictionary(g => g.Key, g => g.First());
                    d.Read = new HashSet<string>(d.Read.Select(r => r.ToLowerInvariant()));
                    foreach (var s in d.Series.Values) s.Pending ??= new();
                    _data = d;
                }
            }
        }
        catch (Exception ex) { StartupLogger.Log("LIBRARY", ex); }
    }

    public void Save()
    {
        try
        {
            string json;
            lock (_lock) json = JsonSerializer.Serialize(_data, Json);
            Directory.CreateDirectory(AppPaths.Data);
            string tmp = AppPaths.Library + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.Library, true);
        }
        catch (Exception ex) { StartupLogger.Log("LIBRARY", ex); }
        try { Changed?.Invoke(); } catch { }
    }
}
