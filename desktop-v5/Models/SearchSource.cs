namespace ChapterSearchPdf.Models;

public sealed class SearchSource
{
	public string Name { get; set; } = "";

	public string Domain { get; set; } = "";

	public string Lang { get; set; } = "";

	public string Type { get; set; } = "";

	public bool Enabled { get; set; } = true;
}
