using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using EpisodeSearchVideo.Models;

namespace EpisodeSearchVideo.Services;

/// <summary>
/// « Recette » apprise sur l'épisode que l'utilisateur a lancé lui-même : d'où vient la vraie vidéo
/// (hébergeur du flux) et combien de temps elle dure. Les autres épisodes du même site sont ensuite
/// cherchés de la même façon et les fichiers trop courts (pubs, aperçus) ou d'ailleurs sont écartés.
/// </summary>
public static class Recipes
{
    public sealed class Recipe
    {
        public string MediaHost { get; set; } = "";
        public double Seconds { get; set; }
        public string Kind { get; set; } = "";
        public DateTime Learned { get; set; }
    }

    private static readonly string FilePath = Path.Combine(AppPaths.Data, "recettes.json");
    private static readonly object Gate = new();
    private static Dictionary<string, Recipe>? _map;

    public static string Root(string urlOrHost)
    {
        string host = urlOrHost;
        if (Uri.TryCreate(urlOrHost, UriKind.Absolute, out var u)) host = u.Host;
        var p = host.ToLowerInvariant().Replace("www.", "").Split('.');
        return p.Length >= 2 ? p[^2] + "." + p[^1] : host.ToLowerInvariant();
    }

    private static Dictionary<string, Recipe> Map()
    {
        if (_map != null) return _map;
        try { _map = File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, Recipe>>(File.ReadAllText(FilePath)) : null; } catch { }
        return _map ??= new();
    }

    /// <summary>Retient la vraie vidéo vue sur la page (durée vérifiée).</summary>
    public static void Learn(string pageUrl, MediaInfo m)
    {
        if (!pageUrl.StartsWith("http") || !m.Checked || m.Seconds < 120) return;
        lock (Gate)
        {
            var map = Map();
            string site = Root(pageUrl);
            var r = new Recipe { MediaHost = Root(m.Url), Seconds = m.Seconds, Kind = m.Kind.ToString(), Learned = DateTime.Now };
            if (map.TryGetValue(site, out var old) && old.MediaHost == r.MediaHost && Math.Abs(old.Seconds - r.Seconds) < 5) return;
            map[site] = r;
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true })); } catch { }
            StartupLogger.Log("RECETTE", $"{site} : vraie vidéo chez {r.MediaHost}, {r.Seconds:0} s ({r.Kind})");
        }
    }

    public static Recipe? Get(string pageUrl)
    {
        lock (Gate) return Map().TryGetValue(Root(pageUrl), out var r) ? r : null;
    }

    /// <summary>Durée minimale d'un vrai épisode sur ce site (40 % de l'épisode appris, au moins 60 s).</summary>
    public static double MinSeconds(string pageUrl, double floor = 60)
    {
        var r = Get(pageUrl);
        return r == null ? floor : Math.Max(floor, r.Seconds * 0.4);
    }

    public static bool SameHost(string pageUrl, string mediaUrl)
    {
        var r = Get(pageUrl);
        return r != null && r.MediaHost.Length > 0 && Root(mediaUrl) == r.MediaHost;
    }
}
