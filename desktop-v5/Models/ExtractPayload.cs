using System.Collections.Generic;

namespace ChapterSearchPdf.Models;

public sealed class ExtractPayload
{
	public bool Ok { get; set; }

	public string Series { get; set; } = "Série";

	public string Chapter { get; set; } = "Chapitre";

	public double? Number { get; set; }

	public List<string> Images { get; set; } = new List<string>();

	public string Engine { get; set; } = "APK40";

	public string Reader { get; set; } = "";

	public string FinalUrl { get; set; } = "";

	public string CookieHeader { get; set; } = "";

	public string UserAgent { get; set; } = "Mozilla/5.0 (Linux; Android 13; Mobile) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Mobile Safari/537.36";
}
