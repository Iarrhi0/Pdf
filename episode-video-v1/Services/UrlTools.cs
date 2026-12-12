using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace EpisodeSearchVideo.Services;

public static class UrlTools
{
    private static readonly Regex EpRx = new(@"(?:(?<=[?&])(?:episode|ep)=|episode|épisode|episodio|oav|ova|ona|vol\.?|volume|ตอนที่|ep|e)[\s\-_.#:]*0*(\d{1,4}(?:[.,]\d)?)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex QualRx = new(@"(?<!\d)(2160|1440|1080|720|480|360|240)p?(?!\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static EpisodeSearchVideo.Models.MediaKind KindOf(string url)
    {
        string u = url.ToLowerInvariant();
        if (u.Contains(".m3u8")) return EpisodeSearchVideo.Models.MediaKind.Hls;
        if (u.Contains(".mpd")) return EpisodeSearchVideo.Models.MediaKind.Dash;
        return EpisodeSearchVideo.Models.MediaKind.Direct;
    }

    public static double? Episode(string text)
    {
        var m = EpRx.Match(Uri.UnescapeDataString(text ?? ""));
        return m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
    }

    public static int QualityIn(string text)
    {
        var m = QualRx.Match(text ?? "");
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    public static string GuessSeries(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "Vidéos";
        var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !Regex.IsMatch(p, @"^(anime|animes|watch|serie|series|video|videos|vf|vostfr|streaming|fr|en|episode|episodes|saison.*|season.*)$", RegexOptions.IgnoreCase))
            .ToList();
        string? pick = parts.FirstOrDefault(p => !EpRx.IsMatch(p) && !Regex.IsMatch(p, @"^[\d-]+$") && p.Length > 2) ?? parts.FirstOrDefault();
        if (pick == null) return u.Host.Replace("www.", "");
        pick = Regex.Replace(pick, @"\.(html?|php)$", "");
        pick = Regex.Replace(pick, @"^\d+[-_]", "");
        pick = Regex.Replace(pick, @"[-_.]+", " ").Trim();
        pick = Regex.Replace(pick, @"\s+(vf|vostfr)$", "", RegexOptions.IgnoreCase);
        return CultureInfo.GetCultureInfo("fr-FR").TextInfo.ToTitleCase(pick.ToLowerInvariant());
    }

    public static string Sanitize(string? s)
    {
        string t = string.Join(" ", (s ?? "Vidéo").Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
        if (t.Length > 120) t = t[..120].Trim();
        return t.Length == 0 ? "Vidéo" : t;
    }

    public static bool LooksLikeVideoLink(string text)
    {
        if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return false;
        string p = u.AbsolutePath.ToLowerInvariant();
        return p.EndsWith(".mp4") || p.EndsWith(".m3u8") || p.EndsWith(".mkv") || p.EndsWith(".webm") || Episode(u.AbsoluteUri) != null;
    }
}
