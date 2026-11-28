namespace EpisodeSearchVideo.Models;

public enum JobState
{
    Queued,
    Render,
    Engine5,
    Download,
    Pdf,
    Paused,
    Saved,
    Error,
    Stopped,
    Removed
}

public static class JobStateExtensions
{
    public static bool IsRunning(this JobState s) => s is JobState.Render or JobState.Engine5 or JobState.Download or JobState.Pdf;
    public static bool IsFinished(this JobState s) => s is JobState.Saved or JobState.Error or JobState.Stopped;

    public static string Label(this JobState s) => s switch
    {
        JobState.Queued => "En attente",
        JobState.Render => "Analyse",
        JobState.Engine5 => "Préparation",
        JobState.Download => "Téléchargement",
        JobState.Pdf => "Création PDF",
        JobState.Paused => "En pause",
        JobState.Saved => "Terminé",
        JobState.Error => "Erreur",
        JobState.Stopped => "Arrêté",
        _ => "Supprimé"
    };
}
