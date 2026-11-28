using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace ChapterSearchPdf.Services;

public static class UrlTools
{
    private static readonly Regex ChapterRx = new(@"(?:tome|volume|vol\.?|chapter|chapitre|chap|ch\.?|episode|ep\.?|scan)[-_:# /]*(\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static double? ExtractNumber(string text)
    {
        var m = ChapterRx.Match(text ?? "");
        if (!m.Success) return null;
        return double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
    }

    /// <summary>Devine le nom de série depuis l'URL (ex. /manga/one-piece/chapitre-1100 → « One Piece »).</summary>
    public static string GuessSeries(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "Série";
        var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !Regex.IsMatch(p, @"^(manga|mangas|series|serie|comic|comics|webtoon|title|read|lecture|scan|scans|chapter|chapitre|ch|fr|en)$", RegexOptions.IgnoreCase))
            .ToList();
        string? pick = parts.FirstOrDefault(p => !ChapterRx.IsMatch(p) && !Regex.IsMatch(p, @"^[\d-]+$") && p.Length > 2);
        if (pick == null) return u.Host.Replace("www.", "");
        pick = Regex.Replace(pick, @"[-_.]+", " ");
        pick = Regex.Replace(pick, @"\s+\d{3,}$", "").Trim();
        return CultureInfo.GetCultureInfo("fr-FR").TextInfo.ToTitleCase(pick.ToLowerInvariant());
    }
}
