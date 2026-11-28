namespace ChapterSearchPdf.Models;

public sealed class ChapterCandidate
{
	public double Number { get; set; }

	public string Title { get; set; } = "Chapitre";

	public string Url { get; set; } = "";

	public string Series { get; set; } = "Série";

	public string Source { get; set; } = "";

	/// <summary>URL de la page de la série (pour le suivi).</summary>
	public string SeriesUrl { get; set; } = "";
}
