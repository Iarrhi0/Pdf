using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace EpisodeSearchVideo.Services;

public sealed class CatalogSite
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Type { get; set; } = "Anime";
    public string Note { get; set; } = "";
    /// <summary>Inclus dans le moteur de recherche multi-sites.</summary>
    public bool Search { get; set; } = true;
    /// <summary>Adresse de recherche directe, {q} = mots cherchés (facultatif).</summary>
    public string SearchUrl { get; set; } = "";
    /// <summary>Moteur de recherche web (résultats vers d'autres sites), comme dans IDM.</summary>
    public bool Engine { get; set; }
}

/// <summary>Catalogue de sites (page d'accueil). Modifiable : ajoute tes propres sites.</summary>
public static class Catalog
{
    private static string FilePath => Path.Combine(AppPaths.Data, "catalog.json");

    // Sources gratuites et légales (certaines vidéos peuvent être protégées et non téléchargeables)
    public static List<CatalogSite> Defaults() => new()
    {
        new() { Name = "Google Vidéos", Url = "https://www.google.com", SearchUrl = "https://www.google.com/search?tbm=vid&hl=fr&q={q}", Engine = true, Type = "Moteur", Note = "Vidéos de tout le web" },
        new() { Name = "DuckDuckGo", Url = "https://html.duckduckgo.com", SearchUrl = "https://html.duckduckgo.com/html/?q={q}%20vid%C3%A9o%20streaming", Engine = true, Type = "Moteur", Note = "Recherche web, léger" },
        new() { Name = "Bing", Url = "https://www.bing.com", SearchUrl = "https://www.bing.com/search?setlang=fr&q={q}%20vid%C3%A9o", Engine = true, Search = false, Type = "Moteur", Note = "Recherche web" },
        new() { Name = "Brave Search", Url = "https://search.brave.com", SearchUrl = "https://search.brave.com/videos?q={q}", Engine = true, Type = "Moteur", Note = "Vidéos de tout le web" },
        new() { Name = "Yandex Vidéo", Url = "https://yandex.com", SearchUrl = "https://yandex.com/video/search?text={q}", Engine = true, Search = false, Type = "Moteur", Note = "Vidéos de tout le web" },
        new() { Name = "YouTube", Url = "https://www.youtube.com", SearchUrl = "https://www.youtube.com/results?search_query={q}", Type = "Tout", Note = "Chaînes officielles, épisodes gratuits" },
        new() { Name = "Muse Asia", Url = "https://www.youtube.com/@MuseAsia", SearchUrl = "https://www.youtube.com/@MuseAsia/search?query={q}", Type = "Anime", Note = "Chaîne officielle, épisodes gratuits" },
        new() { Name = "Ani-One Asia", Url = "https://www.youtube.com/@AniOneAsia", SearchUrl = "https://www.youtube.com/@AniOneAsia/search?query={q}", Type = "Anime", Note = "Chaîne officielle, épisodes gratuits" },
        new() { Name = "Gundam Info", Url = "https://www.youtube.com/@GundamInfo", SearchUrl = "https://www.youtube.com/@GundamInfo/search?query={q}", Type = "Anime", Note = "Séries Gundam officielles" },
        new() { Name = "Dailymotion", Url = "https://www.dailymotion.com", SearchUrl = "https://www.dailymotion.com/search/{q}/videos", Type = "Tout", Note = "Vidéos, extraits, chaînes officielles" },
        new() { Name = "Arte", Url = "https://www.arte.tv/fr/", SearchUrl = "https://www.arte.tv/fr/search/?q={q}", Type = "Séries / Films", Note = "Séries, films et animation en replay" },
        new() { Name = "France.tv", Url = "https://www.france.tv", SearchUrl = "https://www.france.tv/recherche/?q={q}", Type = "Séries / Anime", Note = "Replay gratuit, rubrique animation" },
        new() { Name = "Internet Archive", Url = "https://archive.org/details/movies", SearchUrl = "https://archive.org/search?query={q}&sin=&mediatype=movies", Type = "Films", Note = "Films et dessins animés du domaine public" },
        new() { Name = "Pluto TV", Url = "https://pluto.tv/fr", SearchUrl = "https://pluto.tv/fr/search/details?query={q}", Type = "Séries / Anime", Note = "Chaînes gratuites avec pubs" },
        new() { Name = "Tubi", Url = "https://tubitv.com", SearchUrl = "https://tubitv.com/search/{q}", Type = "Films / Anime", Note = "Gratuit avec pubs (selon le pays)" },
        new() { Name = "Crunchyroll", Url = "https://www.crunchyroll.com", SearchUrl = "https://www.crunchyroll.com/fr/search?q={q}", Type = "Anime", Note = "Lecture gratuite avec pubs (souvent protégé)" }
    };

    /// <summary>Ajoute les nouveaux sites par défaut et les adresses de recherche, sans toucher aux sites ajoutés par l'utilisateur.</summary>
    private static List<CatalogSite> Merge(List<CatalogSite> list)
    {
        foreach (var d in Defaults())
        {
            var same = list.Find(x => string.Equals(x.Url.TrimEnd('/'), d.Url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
            if (same == null) list.Add(d);
            else { if (same.SearchUrl.Length == 0 || d.Engine) same.SearchUrl = d.SearchUrl; same.Engine = d.Engine; }
        }
        return list;
    }

    public static List<CatalogSite> Load()
    {
        try { if (File.Exists(FilePath)) return Merge(JsonSerializer.Deserialize<List<CatalogSite>>(File.ReadAllText(FilePath)) ?? Defaults()); }
        catch { }
        return Defaults();
    }

    public static void Save(List<CatalogSite> list)
    {
        Directory.CreateDirectory(AppPaths.Data);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
    }
}
