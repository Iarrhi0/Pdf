using System;
using System.Collections.Generic;
using System.IO;

namespace EpisodeSearchVideo.Models;

public sealed class FavoriteItem { public string Name { get; set; } = ""; public string Url { get; set; } = ""; }

public enum EndOfQueueAction { Nothing, OpenFolder, CloseApp, ShutdownPc }

public sealed class AppSettings
{
    public string DownloadFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos", "Episode Search Video");
    public bool FolderPerSeries { get; set; } = true;
    public string FileNameTemplate { get; set; } = "{serie} - {titre}";
    public bool SkipExisting { get; set; } = true;

    public int MaxParallel { get; set; } = 3;
    /// <summary>Connexions simultanées par fichier (moteur multi-connexion).</summary>
    public int Connections { get; set; } = 16;
    /// <summary>Connexions max vers un même serveur, toutes vidéos confondues (évite les blocages).</summary>
    public int ConnectionsPerHost { get; set; } = 48;
    public bool Compact { get; set; }
    public int SettingsVersion { get; set; }
    public int SpeedLimitKBps { get; set; } = 0;
    public int AutoRetry { get; set; } = 5;
    public bool StartPaused { get; set; }
    /// <summary>Qualité par défaut : hauteur en pixels (0 = meilleure disponible).</summary>
    public int DefaultQuality { get; set; } = 240;
    public bool RemuxToMp4 { get; set; } = true;

    public bool WatchClipboard { get; set; } = true;
    public bool DetectSeries { get; set; } = true;
    public bool NotifyEach { get; set; } = true;
    public bool SoundWhenQueueDone { get; set; } = true;
    public bool MinimizeToTray { get; set; }
    public bool BlockAds { get; set; } = true;
    /// <summary>Pare-pubs : les redirections vers un autre site partent dans une 2ᵉ fenêtre.</summary>
    public bool BlockRedirects { get; set; } = true;
    /// <summary>Si le site n'a pas la qualité choisie (ex. 360p), la vidéo est réduite à l'enregistrement (fichier bien plus léger).</summary>
    public bool ReduceSize { get; set; }

    public string HomeUrl { get; set; } = "";
    public List<FavoriteItem> Favorites { get; set; } = new();
    public List<string> History { get; set; } = new();
    public int WindowWidth { get; set; } = 1500;
    public int WindowHeight { get; set; } = 900;
    public bool WindowMaximized { get; set; }
    public int SplitterDistance { get; set; }
    public EndOfQueueAction EndAction { get; set; }

    public void Normalize()
    {
        MaxParallel = Math.Clamp(MaxParallel, 1, 8);
        if (SettingsVersion < 2) { if (Connections < 16) Connections = 16; if (ConnectionsPerHost < 48) ConnectionsPerHost = 48; SettingsVersion = 2; } // moteur accéléré
        if (SettingsVersion < 3) { if (AutoRetry < 5) AutoRetry = 5; SettingsVersion = 3; } // plus d'essais = plus de lecteurs essayés
        if (SettingsVersion < 4) { ReduceSize = false; SettingsVersion = 4; }
        if (SettingsVersion < 5) { DefaultQuality = 240; ReduceSize = true; SettingsVersion = 5; } // 240p par défaut, réduction cochée (case « Réduire » à côté de la qualité) // téléchargement normal, sans réencodage (choisir 240p/360p pour des fichiers plus légers)
        Connections = Math.Clamp(Connections, 1, 32);
        ConnectionsPerHost = Math.Clamp(ConnectionsPerHost, 2, 96);
        SpeedLimitKBps = Math.Clamp(SpeedLimitKBps, 0, 1_000_000);
        AutoRetry = Math.Clamp(AutoRetry, 0, 6);
        if (DefaultQuality is not (0 or 240 or 360 or 480 or 720 or 1080)) DefaultQuality = 240;
        if (string.IsNullOrWhiteSpace(FileNameTemplate)) FileNameTemplate = "{serie} - {titre}";
        if (string.IsNullOrWhiteSpace(DownloadFolder))
            DownloadFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos", "Episode Search Video");
        Favorites ??= new(); History ??= new();
    }

    public static string QualityText(int q) => q <= 0 ? "Meilleure" : q + "p";
}
