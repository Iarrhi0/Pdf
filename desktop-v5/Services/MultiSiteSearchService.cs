using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ChapterSearchPdf.Models;

namespace ChapterSearchPdf.Services;

public sealed class MultiSiteSearchService : IDisposable
{
	private readonly HttpClient _http;

	private readonly List<SearchSource> _sources;

	private readonly SemaphoreSlim _parallel = new SemaphoreSlim(8, 8);

	public IReadOnlyList<SearchSource> Sources => _sources;

	public MultiSiteSearchService()
	{
		SocketsHttpHandler handler = new SocketsHttpHandler
		{
			AutomaticDecompression = DecompressionMethods.All,
			MaxConnectionsPerServer = 8,
			PooledConnectionLifetime = TimeSpan.FromMinutes(5.0),
			ConnectTimeout = TimeSpan.FromSeconds(5.0),
			UseCookies = false
		};
		_http = new HttpClient(handler)
		{
			Timeout = TimeSpan.FromSeconds(7.0)
		};
		_http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Linux; Android 13; Mobile) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Mobile Safari/537.36");
		_http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "fr-FR,fr;q=0.9,en;q=0.8");
		string path = Path.Combine(AppContext.BaseDirectory, "Assets", "sources.json");
		_sources = JsonSerializer.Deserialize<List<SearchSource>>(File.ReadAllText(path), new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? new List<SearchSource>();
	}

	public async Task<List<SearchResult>> SearchAsync(string query, IEnumerable<SearchSource>? selected = null, CancellationToken token = default(CancellationToken))
	{
		query = query.Trim();
		if (query.Length < 2)
		{
			return new List<SearchResult>();
		}
		return (from g in (await Task.WhenAll((selected ?? _sources.Where((SearchSource s) => s.Enabled)).ToList().Select(async delegate(SearchSource source)
			{
				await _parallel.WaitAsync(token);
				try
				{
					return await SearchSourceAsync(source, query, token);
				}
				catch
				{
					return new List<SearchResult>();
				}
				finally
				{
					_parallel.Release();
				}
			}))).SelectMany((List<SearchResult> x) => x).GroupBy<SearchResult, string>((SearchResult x) => Canon(x.Url), StringComparer.OrdinalIgnoreCase)
			select g.OrderByDescending((SearchResult x) => x.Score).First() into x
			orderby x.Score descending, x.Source
			select x).Take(80).ToList();
	}

	private async Task<List<SearchResult>> SearchSourceAsync(SearchSource source, string query, CancellationToken token)
	{
		if (source.Domain.Equals("mangadex.org", StringComparison.OrdinalIgnoreCase))
		{
			return await SearchMangaDex(source, query, token);
		}
		if (source.Domain.Equals("comick.io", StringComparison.OrdinalIgnoreCase))
		{
			return await SearchComick(source, query, token);
		}
		List<SearchResult> results = new List<SearchResult>();
		foreach (string url in SearchUrls(source, query).Take(2))
		{
			try
			{
				results.AddRange(ParseAnchors(source, query, await _http.GetStringAsync(url, token), url));
				if (results.Count >= 5)
				{
					break;
				}
			}
			catch
			{
			}
		}
		return results.OrderByDescending((SearchResult x) => x.Score).Take(5).ToList();
	}

	private async Task<List<SearchResult>> SearchMangaDex(SearchSource s, string q, CancellationToken token)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(await _http.GetStringAsync("https://api.mangadex.org/manga?title=" + Uri.EscapeDataString(q) + "&limit=5", token));
		List<SearchResult> list = new List<SearchResult>();
		if (!jsonDocument.RootElement.TryGetProperty("data", out var value))
		{
			return list;
		}
		foreach (JsonElement item in value.EnumerateArray())
		{
			string text = item.GetProperty("id").GetString();
			JsonElement property = item.GetProperty("attributes").GetProperty("title");
			string text2 = null;
			JsonElement value3;
			if (property.TryGetProperty("fr", out var value2))
			{
				text2 = value2.GetString();
			}
			else if (property.TryGetProperty("en", out value3))
			{
				text2 = value3.GetString();
			}
			else
			{
				using JsonElement.ObjectEnumerator objectEnumerator = property.EnumerateObject().GetEnumerator();
				if (objectEnumerator.MoveNext())
				{
					text2 = objectEnumerator.Current.Value.GetString();
				}
			}
			if (text != null && text2 != null)
			{
				string url = "https://mangadex.org/title/" + text;
				list.Add(new SearchResult
				{
					Source = s.Name,
					Title = text2,
					Url = url,
					Score = Score(q, text2, url) + 40.0,
					Method = "API"
				});
			}
		}
		return list;
	}

	private async Task<List<SearchResult>> SearchComick(SearchSource s, string q, CancellationToken token)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(await _http.GetStringAsync("https://api.comick.fun/v1.0/search/?q=" + Uri.EscapeDataString(q) + "&limit=5&page=1&t=false", token));
		JsonElement rootElement = jsonDocument.RootElement;
		List<SearchResult> list = new List<SearchResult>();
		if (rootElement.ValueKind != JsonValueKind.Array)
		{
			return list;
		}
		foreach (JsonElement item in rootElement.EnumerateArray())
		{
			JsonElement value;
			string text = (item.TryGetProperty("title", out value) ? value.GetString() : null);
			JsonElement value2;
			JsonElement value3;
			string text2 = (item.TryGetProperty("slug", out value2) ? value2.GetString() : (item.TryGetProperty("hid", out value3) ? value3.GetString() : null));
			if (text != null && text2 != null)
			{
				string url = "https://comick.io/comic/" + text2;
				list.Add(new SearchResult
				{
					Source = s.Name,
					Title = text,
					Url = url,
					Score = Score(q, text, url) + 35.0,
					Method = "API"
				});
			}
		}
		return list;
	}

	private static IEnumerable<string> SearchUrls(SearchSource s, string q)
	{
		string text = Uri.EscapeDataString(q);
		string text2 = Slug(q);
		string text3 = "https://" + s.Domain;
		return s.Domain switch
		{
			"sushiscan.fr" => new string[2]
			{
				text3 + "/?s=" + text,
				text3 + "/catalogue/list-mode/"
			}, 
			"mangabuddy.com" => new string[2]
			{
				text3 + "/search?q=" + text,
				text3 + "/" + text2
			}, 
			"mangapill.com" => new string[2]
			{
				text3 + "/search?q=" + text,
				text3 + "/manga/" + text2
			}, 
			"mangafire.to" => new string[2]
			{
				text3 + "/filter?keyword=" + text,
				text3 + "/manga/" + text2
			}, 
			"toonily.com" => new string[2]
			{
				text3 + "/?s=" + text,
				text3 + "/webtoon/" + text2
			}, 
			"readallcomics.com" => new string[1] { text3 + "/?s=" + text }, 
			_ => new string[2]
			{
				text3 + "/?s=" + text,
				text3 + "/search?q=" + text
			}, 
		};
	}

	private static List<SearchResult> ParseAnchors(SearchSource s, string q, string html, string baseUrl)
	{
		List<SearchResult> list = new List<SearchResult>();
		foreach (Match item in Regex.Matches(html, "<a\\b[^>]*?href\\s*=\\s*[\\\"']([^\\\"']+)[\\\"'][^>]*>([\\s\\S]*?)</a>", RegexOptions.IgnoreCase))
		{
			if (Uri.TryCreate(new Uri(baseUrl), WebUtility.HtmlDecode(item.Groups[1].Value), out Uri result) && StripWww(result.Host).EndsWith(StripWww(s.Domain), StringComparison.OrdinalIgnoreCase))
			{
				string input = Regex.Replace(WebUtility.HtmlDecode(item.Groups[2].Value), "<[^>]+>", " ");
				input = Regex.Replace(input, "\\s+", " ").Trim();
				double num = Score(q, input, result.AbsoluteUri);
				if (!(num < 36.0))
				{
					list.Add(new SearchResult
					{
						Source = s.Name,
						Title = ((input.Length > 0) ? input : q),
						Url = result.AbsoluteUri,
						Score = num,
						Method = "Interne"
					});
				}
			}
		}
		return (from x in list
			group x by Canon(x.Url) into g
			select g.OrderByDescending((SearchResult x) => x.Score).First() into x
			orderby x.Score descending
			select x).Take(5).ToList();
	}

	private static double Score(string q, string title, string url)
	{
		string text = Norm(q);
		string text2 = Norm(title);
		string text3 = Norm(url);
		string[] array = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		if (array.Length == 0)
		{
			return 0.0;
		}
		double num = 0.0;
		int num2 = 0;
		string[] array2 = array;
		foreach (string value in array2)
		{
			if (text2.Contains(value))
			{
				num += 18.0;
				num2++;
			}
			else if (text3.Contains(value))
			{
				num += 8.0;
				num2++;
			}
		}
		if (text2 == text)
		{
			num += 90.0;
		}
		else if (text2.StartsWith(text))
		{
			num += 65.0;
		}
		else if (text2.Contains(text))
		{
			num += 50.0;
		}
		if (num2 == array.Length)
		{
			num += 30.0;
		}
		if ((double)num2 < Math.Ceiling((double)array.Length * 0.6))
		{
			return 0.0;
		}
		return num;
	}

	private static string StripWww(string s)
	{
		if (!s.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
		{
			return s;
		}
		return s.Substring(4);
	}

	private static string Norm(string s)
	{
		return Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]+", " ").Trim();
	}

	private static string Slug(string s)
	{
		return Regex.Replace(Norm(s), "\\s+", "-");
	}

	private static string Canon(string s)
	{
		try
		{
			return new UriBuilder(s)
			{
				Fragment = ""
			}.Uri.AbsoluteUri.TrimEnd('/');
		}
		catch
		{
			return s;
		}
	}

	public void Dispose()
	{
		_http.Dispose();
		_parallel.Dispose();
	}
}
