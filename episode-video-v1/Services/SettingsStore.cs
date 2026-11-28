using System;
using System.IO;
using System.Text.Json;
using EpisodeSearchVideo.Models;

namespace EpisodeSearchVideo.Services;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.Settings))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.Settings), Options);
                if (s != null) { s.Normalize(); return s; }
            }
        }
        catch (Exception ex) { StartupLogger.Log("SETTINGS", ex); }
        var d = new AppSettings();
        d.Normalize();
        return d;
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings, Options), Options)!;
            if (copy.EndAction == EndOfQueueAction.ShutdownPc) copy.EndAction = EndOfQueueAction.Nothing;
            string tmp = AppPaths.Settings + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(copy, Options));
            File.Move(tmp, AppPaths.Settings, true);
        }
        catch (Exception ex) { StartupLogger.Log("SETTINGS", ex); }
    }
}
