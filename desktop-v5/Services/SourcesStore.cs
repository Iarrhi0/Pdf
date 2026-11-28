using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using ChapterSearchPdf.Models;

namespace ChapterSearchPdf.Services;

/// <summary>Sources de recherche : celles d'origine (Assets) ou la liste personnalisée de l'utilisateur.</summary>
public static class SourcesStore
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public static string Builtin => Path.Combine(AppContext.BaseDirectory, "Assets", "sources.json");

    public static List<SearchSource> Load()
    {
        foreach (var path in new[] { AppPaths.UserSources, Builtin })
        {
            try
            {
                if (File.Exists(path))
                {
                    var list = JsonSerializer.Deserialize<List<SearchSource>>(File.ReadAllText(path), Json);
                    if (list != null && list.Count > 0) return list;
                }
            }
            catch (Exception ex) { StartupLogger.Log("SOURCES", ex); }
        }
        return new List<SearchSource>();
    }

    public static List<SearchSource> LoadBuiltin()
    {
        try { return JsonSerializer.Deserialize<List<SearchSource>>(File.ReadAllText(Builtin), Json) ?? new(); }
        catch { return new(); }
    }

    public static void Save(List<SearchSource> list)
    {
        Directory.CreateDirectory(AppPaths.Data);
        File.WriteAllText(AppPaths.UserSources, JsonSerializer.Serialize(list, Json));
    }

    public static void ResetToBuiltin()
    {
        try { if (File.Exists(AppPaths.UserSources)) File.Delete(AppPaths.UserSources); } catch { }
    }

    public static string CleanDomain(string d)
    {
        d = (d ?? "").Trim().ToLowerInvariant();
        if (d.Contains("://") && Uri.TryCreate(d, UriKind.Absolute, out var u)) d = u.Host;
        return d.Trim('/').Replace("www.", "");
    }

    /// <summary>Télécharge une liste de sources et ajoute celles qui manquent (les réglages existants sont gardés).</summary>
    public static async Task<(int Added, int Total)> UpdateFromUrlAsync(string url, List<SearchSource> current)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ChapterSearchPdf/5");
        string json = await http.GetStringAsync(url);
        var remote = JsonSerializer.Deserialize<List<SearchSource>>(json, Json) ?? new();
        int added = 0;
        foreach (var r in remote)
        {
            r.Domain = CleanDomain(r.Domain);
            if (string.IsNullOrWhiteSpace(r.Domain)) continue;
            if (current.Any(c => CleanDomain(c.Domain) == r.Domain)) continue;
            if (string.IsNullOrWhiteSpace(r.Name)) r.Name = r.Domain;
            current.Add(r);
            added++;
        }
        return (added, remote.Count);
    }
}
