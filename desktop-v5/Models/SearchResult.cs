namespace ChapterSearchPdf.Models;

public sealed class SearchResult
{
	public string Source { get; set; } = "";

	public string Title { get; set; } = "";

	public string Url { get; set; } = "";

	public double Score { get; set; }

	public string Method { get; set; } = "";
}
