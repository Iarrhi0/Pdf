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
}

/// <summary>Catalogue de sites (page d'accueil). Modifiable : ajoute tes propres sites.</summary>
public static class Catalog
{
    private static string FilePath => Path.Combine(AppPaths.Data, "catalog.json");

    // Sources gratuites et légales (certaines vidéos peuvent être protégées et non téléchargeables)
    public static List<CatalogSite> Defaults() => new()
    {
        new() { Name = "Muse Asia", Url = "https://www.youtube.com/@MuseAsia", Type = "Anime", Note = "Chaîne officielle, épisodes gratuits" },
        new() { Name = "Ani-One Asia", Url = "https://www.youtube.com/@AniOneAsia", Type = "Anime", Note = "Chaîne officielle, épisodes gratuits" },
        new() { Name = "Gundam Info", Url = "https://www.youtube.com/@GundamInfo", Type = "Anime", Note = "Séries Gundam officielles" },
        new() { Name = "Arte", Url = "https://www.arte.tv/fr/", Type = "Séries / Films", Note = "Séries, films et animation en replay" },
        new() { Name = "Internet Archive", Url = "https://archive.org/details/movies", Type = "Films", Note = "Films et dessins animés du domaine public" },
        new() { Name = "Pluto TV", Url = "https://pluto.tv/fr", Type = "Séries / Anime", Note = "Chaînes gratuites avec pubs" },
        new() { Name = "Tubi", Url = "https://tubitv.com", Type = "Films / Anime", Note = "Gratuit avec pubs (selon le pays)" },
        new() { Name = "Crunchyroll", Url = "https://www.crunchyroll.com", Type = "Anime", Note = "Lecture gratuite avec pubs (souvent protégé)" }
    };

    public static List<CatalogSite> Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<CatalogSite>>(File.ReadAllText(FilePath)) ?? Defaults(); }
        catch { }
        return Defaults();
    }

    public static void Save(List<CatalogSite> list)
    {
        Directory.CreateDirectory(AppPaths.Data);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
    }
}
