using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ChapterSearchPdf.Models;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ChapterSearchPdf.Services;

public sealed class RendererPool : IAsyncDisposable
{
	public const string AndroidUserAgent = "Mozilla/5.0 (Linux; Android 13; Mobile) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Mobile Safari/537.36";

	private readonly Control _uiOwner;

	private readonly int _size;

	private readonly SemaphoreSlim _slots;

	private readonly ConcurrentQueue<WebView2> _available = new ConcurrentQueue<WebView2>();

	private readonly List<WebView2> _all = new List<WebView2>();

	private Form? _host;

	private CoreWebView2Environment? _environment;

	private string _lazy = "";

	private string _apk = "";

	private string _engine5 = "";

	private string _series = "";

	private string _findSeries = "";

	public CoreWebView2Environment Environment => _environment ?? throw new InvalidOperationException("RendererPool non initialisé");

	public RendererPool(Control uiOwner, int size = 3, CoreWebView2Environment? environment = null)
	{
		_uiOwner = uiOwner;
		_size = Math.Max(1, size);
		_slots = new SemaphoreSlim(_size, _size);
		_environment = environment;
	}

	public async Task InitializeAsync()
	{
		string assets = Path.Combine(AppContext.BaseDirectory, "Assets");
		_lazy = await File.ReadAllTextAsync(Path.Combine(assets, "lazy.js"));
		_apk = await File.ReadAllTextAsync(Path.Combine(assets, "apk40-extract.js"));
		_engine5 = await File.ReadAllTextAsync(Path.Combine(assets, "engine5-java.js"));
		_series = await File.ReadAllTextAsync(Path.Combine(assets, "series-analyzer.js"));
		_findSeries = await File.ReadAllTextAsync(Path.Combine(assets, "find-series-page.js"));
		if (_environment == null)
		{
			string text = AppPaths.WebViewData;
			Directory.CreateDirectory(text);
			_environment = await CoreWebView2Environment.CreateAsync(null, text, new CoreWebView2EnvironmentOptions("--autoplay-policy=user-gesture-required"));
		}
		await OnUiAsync(async delegate
		{
			_host = new Form
			{
				ShowInTaskbar = false,
				FormBorderStyle = (FormBorderStyle)0,
				StartPosition = (FormStartPosition)0,
				Location = new Point(-32000, -32000),
				Size = new Size(16, 16),
				Opacity = 0.01
			};
			((Control)_host).Show();
			for (int i = 0; i < _size; i++)
			{
				WebView2 webView = new WebView2();
				((Control)webView).Dock = (DockStyle)5;
				((Control)webView).Visible = true;
				WebView2 web = webView;
				((Control)_host).Controls.Add((Control)(object)web);
				await web.EnsureCoreWebView2Async(_environment);
				Configure(web);
				_all.Add(web);
				_available.Enqueue(web);
			}
		});
	}

	private void Configure(WebView2 web)
	{
		CoreWebView2 coreWebView = web.CoreWebView2;
		coreWebView.Settings.UserAgent = "Mozilla/5.0 (Linux; Android 13; Mobile) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Mobile Safari/537.36";
		coreWebView.Settings.AreDevToolsEnabled = false;
		coreWebView.Settings.AreDefaultContextMenusEnabled = false;
		coreWebView.Settings.IsStatusBarEnabled = false;
		coreWebView.Settings.IsZoomControlEnabled = false;
		coreWebView.IsMuted = true;
		coreWebView.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
		coreWebView.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Media);
		coreWebView.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Font);
		coreWebView.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
		coreWebView.WebResourceRequested += delegate(object? _, CoreWebView2WebResourceRequestedEventArgs e)
		{
			try
			{
				string text = e.Request.Uri.ToLowerInvariant();
				bool flag = text.Contains("doubleclick.net") || text.Contains("googlesyndication.com") || text.Contains("googleadservices.com") || text.Contains("adservice.google.") || text.Contains("scorecardresearch.com") || text.Contains("googletagmanager.com") || text.Contains("facebook.net/tr") || text.Contains("hotjar.com") || text.Contains("clarity.ms/collect");
				CoreWebView2WebResourceContext resourceContext = e.ResourceContext;
				bool flag2 = (uint)(resourceContext - 4) <= 1u;
				if (flag2 || flag)
				{
					e.Response = _environment.CreateWebResourceResponse(null, 204, "Blocked", "Content-Type: text/plain");
				}
			}
			catch
			{
			}
		};
	}

	public async Task<ExtractPayload> RenderChapterAsync(string url, CancellationToken token)
	{
		await _slots.WaitAsync(token);
		if (!_available.TryDequeue(out WebView2 web))
		{
			_slots.Release();
			throw new InvalidOperationException("Renderer indisponible");
		}
		ExtractPayload result;
		try
		{
			await OnUiAsync(delegate
			{
				web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
				return Task.CompletedTask;
			});
			result = await OnUiAsync(() => RenderChapterOnUiAsync(web, url, token));
		}
		finally
		{
			try
			{
				await OnUiAsync(delegate
				{
					web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
					return Task.CompletedTask;
				});
			}
			catch
			{
			}
			_available.Enqueue(web);
			_slots.Release();
		}
		return result;
	}

	public async Task<List<ChapterCandidate>> AnalyzeSeriesAsync(string url, CancellationToken token = default(CancellationToken))
	{
		await _slots.WaitAsync(token);
		if (!_available.TryDequeue(out WebView2 web))
		{
			_slots.Release();
			throw new InvalidOperationException("Renderer indisponible");
		}
		List<ChapterCandidate> result;
		try
		{
			await OnUiAsync(delegate
			{
				web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
				return Task.CompletedTask;
			});
			result = await OnUiAsync(async delegate
			{
				List<ChapterCandidate> combined = new List<ChapterCandidate>(await AnalyzeSeriesPageOnUiAsync(web, url, token));
				string seriesPage = url;
				try
				{
					using JsonDocument jsonDocument = JsonDocument.Parse(DecodeScriptString(await web.CoreWebView2.ExecuteScriptAsync(_findSeries)));
					seriesPage = GetString(jsonDocument.RootElement, "url") ?? url;
				}
				catch
				{
				}
				if (Uri.TryCreate(seriesPage, UriKind.Absolute, out Uri result2) && Uri.TryCreate(url, UriKind.Absolute, out Uri result3) && (result2.Scheme == "http" || result2.Scheme == "https") && string.Equals(result2.Host, result3.Host, StringComparison.OrdinalIgnoreCase) && !string.Equals(result2.AbsoluteUri.TrimEnd('/'), result3.AbsoluteUri.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
				{
					try
					{
						combined.AddRange(await AnalyzeSeriesPageOnUiAsync(web, result2.AbsoluteUri, token));
					}
					catch
					{
					}
				}
				return MergeChapterCandidates(combined);
			});
		}
		finally
		{
			try
			{
				await OnUiAsync(delegate
				{
					web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
					return Task.CompletedTask;
				});
			}
			catch
			{
			}
			_available.Enqueue(web);
			_slots.Release();
		}
		return result;
	}

	private async Task<List<ChapterCandidate>> AnalyzeSeriesPageOnUiAsync(WebView2 web, string url, CancellationToken token)
	{
		await NavigateToDomAsync(web, url, token);
		await web.CoreWebView2.ExecuteScriptAsync(_lazy);
		await Task.Delay(450, token);
		using JsonDocument jsonDocument = JsonDocument.Parse(DecodeScriptString(await web.CoreWebView2.ExecuteScriptAsync(_series)));
		List<ChapterCandidate> list = new List<ChapterCandidate>();
		if (jsonDocument.RootElement.TryGetProperty("chapters", out var value) && value.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in value.EnumerateArray())
			{
				ChapterCandidate chapterCandidate = new ChapterCandidate
				{
					Number = GetDouble(item, "number").GetValueOrDefault(),
					Title = (GetString(item, "title") ?? "Chapitre"),
					Url = (GetString(item, "url") ?? ""),
					Series = (GetString(item, "series") ?? "Série"),
					Source = (GetString(item, "source") ?? "MULTI")
				};
				if (!(chapterCandidate.Number < 0.0) && Uri.TryCreate(chapterCandidate.Url, UriKind.Absolute, out Uri result) && (result.Scheme == "http" || result.Scheme == "https"))
				{
					list.Add(chapterCandidate);
				}
			}
		}
		return list;
	}

	private static List<ChapterCandidate> MergeChapterCandidates(IEnumerable<ChapterCandidate> items)
	{
		Dictionary<double, ChapterCandidate> dictionary = new Dictionary<double, ChapterCandidate>();
		foreach (ChapterCandidate item in items.Where((ChapterCandidate x) => x.Number >= 0.0 && Uri.IsWellFormedUriString(x.Url, UriKind.Absolute)))
		{
			if (!dictionary.TryGetValue(item.Number, out var value) || Rank(item.Source) > Rank(value.Source))
			{
				dictionary[item.Number] = item;
			}
		}
		return dictionary.Values.OrderBy((ChapterCandidate x) => x.Number).ToList();
		static int Rank(string source)
		{
			if (source.StartsWith("S2", StringComparison.OrdinalIgnoreCase))
			{
				return 5;
			}
			if (source.StartsWith("S1", StringComparison.OrdinalIgnoreCase))
			{
				return 4;
			}
			if (source.StartsWith("S4", StringComparison.OrdinalIgnoreCase))
			{
				return 3;
			}
			if (source.StartsWith("S3", StringComparison.OrdinalIgnoreCase))
			{
				return 2;
			}
			if (source.StartsWith("S5", StringComparison.OrdinalIgnoreCase))
			{
				return 1;
			}
			return 0;
		}
	}

	public async Task<(string Series, string Url)> FindSeriesPageAsync(string url, CancellationToken token = default(CancellationToken))
	{
		await _slots.WaitAsync(token);
		if (!_available.TryDequeue(out WebView2 web))
		{
			_slots.Release();
			throw new InvalidOperationException("Renderer indisponible");
		}
		(string Series, string Url) result;
		try
		{
			await OnUiAsync(delegate
			{
				web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
				return Task.CompletedTask;
			});
			result = await OnUiAsync(async delegate
			{
				await NavigateToDomAsync(web, url, token);
				using JsonDocument jsonDocument = JsonDocument.Parse(DecodeScriptString(await web.CoreWebView2.ExecuteScriptAsync(_findSeries)));
				return (GetString(jsonDocument.RootElement, "series") ?? "Série", GetString(jsonDocument.RootElement, "url") ?? url);
			});
		}
		finally
		{
			try
			{
				await OnUiAsync(delegate
				{
					web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
					return Task.CompletedTask;
				});
			}
			catch
			{
			}
			_available.Enqueue(web);
			_slots.Release();
		}
		return result;
	}

	private async Task<ExtractPayload> RenderChapterOnUiAsync(WebView2 web, string url, CancellationToken token)
	{
		await NavigateToDomAsync(web, url, token);
		await web.CoreWebView2.ExecuteScriptAsync(_lazy);
		await Task.Delay(550, token);
		ExtractPayload apkPayload = ParsePayload(await web.CoreWebView2.ExecuteScriptAsync(_apk), "APK40");
		ExtractPayload extractPayload = ParsePayload(await web.CoreWebView2.ExecuteScriptAsync(_engine5), "ENGINE5-JAVA");
		if (Math.Max(apkPayload.Images.Count, extractPayload.Images.Count) < 2)
		{
			await web.CoreWebView2.ExecuteScriptAsync(_lazy);
			await Task.Delay(900, token);
			apkPayload = ParsePayload(await web.CoreWebView2.ExecuteScriptAsync(_apk), "APK40");
			extractPayload = ParsePayload(await web.CoreWebView2.ExecuteScriptAsync(_engine5), "ENGINE5-JAVA");
		}
		ExtractPayload chosen = ((extractPayload.Images.Count > apkPayload.Images.Count) ? extractPayload : apkPayload);
		if (chosen.Images.Count < 2)
		{
			throw new InvalidOperationException($"Extraction insuffisante : {chosen.Images.Count} page(s)");
		}
		chosen.FinalUrl = web.Source?.ToString() ?? url;
		chosen.UserAgent = "Mozilla/5.0 (Linux; Android 13; Mobile) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Mobile Safari/537.36";
		chosen.CookieHeader = string.Join("; ", (await web.CoreWebView2.CookieManager.GetCookiesAsync(chosen.FinalUrl)).Select((CoreWebView2Cookie c) => c.Name + "=" + c.Value));
		return chosen;
	}

	private static async Task NavigateToDomAsync(WebView2 web, string url, CancellationToken token)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out Uri result) || (result.Scheme != "http" && result.Scheme != "https"))
		{
			throw new InvalidOperationException("URL de chapitre invalide");
		}
		TaskCompletionSource<bool> dom = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource<string> fatal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
		web.CoreWebView2.DOMContentLoaded += DomHandler;
		web.CoreWebView2.NavigationCompleted += NavHandler;
		try
		{
			web.CoreWebView2.Navigate(result.AbsoluteUri);
			Task timeout = Task.Delay(TimeSpan.FromSeconds(120.0), token);
			Task done = await Task.WhenAny(dom.Task, fatal.Task, timeout);
			token.ThrowIfCancellationRequested();
			if (done == fatal.Task && await Task.WhenAny(dom.Task, Task.Delay(1200, token)) != dom.Task)
			{
				throw new InvalidOperationException(await fatal.Task);
			}
			if (done == timeout)
			{
				throw new TimeoutException("LOAD: aucun DOM principal après 120 s");
			}
		}
		finally
		{
			web.CoreWebView2.DOMContentLoaded -= DomHandler;
			web.CoreWebView2.NavigationCompleted -= NavHandler;
		}
		void DomHandler(object? s, CoreWebView2DOMContentLoadedEventArgs e)
		{
			dom.TrySetResult(result: true);
		}
		void NavHandler(object? s, CoreWebView2NavigationCompletedEventArgs e)
		{
			if (!e.IsSuccess)
			{
				string text = e.WebErrorStatus.ToString();
				if ((!(text == "ConnectionAborted") && !(text == "OperationCanceled")) || 1 == 0)
				{
					fatal.TrySetResult("LOAD: " + text);
				}
			}
		}
	}

	private static ExtractPayload ParsePayload(string raw, string fallbackEngine)
	{
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(DecodeScriptString(raw));
			JsonElement rootElement = jsonDocument.RootElement;
			JsonElement value;
			ExtractPayload extractPayload = new ExtractPayload
			{
				Ok = (rootElement.TryGetProperty("ok", out value) && value.ValueKind == JsonValueKind.True),
				Series = (GetString(rootElement, "series") ?? "Série"),
				Chapter = (GetString(rootElement, "chapter") ?? "Chapitre"),
				Number = GetDouble(rootElement, "number"),
				Reader = (GetString(rootElement, "reader") ?? ""),
				Engine = (GetString(rootElement, "engine") ?? fallbackEngine)
			};
			if (rootElement.TryGetProperty("images", out var value2) && value2.ValueKind == JsonValueKind.Array)
			{
				extractPayload.Images.AddRange(from x in value2.EnumerateArray()
					where x.ValueKind == JsonValueKind.String
					select x.GetString() into x
					where Uri.IsWellFormedUriString(x, UriKind.Absolute)
					select x);
			}
			if (rootElement.TryGetProperty("candidates", out var value3) && value3.ValueKind == JsonValueKind.Array)
			{
				foreach (JsonElement item in value3.EnumerateArray())
				{
					JsonElement value4;
					if (item.ValueKind == JsonValueKind.String)
					{
						extractPayload.Images.Add(item.GetString());
					}
					else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("url", out value4) && value4.ValueKind == JsonValueKind.String)
					{
						extractPayload.Images.Add(value4.GetString());
					}
				}
			}
			extractPayload.Images = extractPayload.Images.Where((string x) => Uri.TryCreate(x, UriKind.Absolute, out Uri result) && (result.Scheme == "http" || result.Scheme == "https")).Distinct<string>(StringComparer.OrdinalIgnoreCase).ToList();
			return extractPayload;
		}
		catch
		{
			return new ExtractPayload
			{
				Ok = false,
				Engine = fallbackEngine
			};
		}
	}

	private static string DecodeScriptString(string raw)
	{
		if (string.IsNullOrWhiteSpace(raw) || raw == "null")
		{
			return "{}";
		}
		try
		{
			return JsonSerializer.Deserialize<string>(raw) ?? raw;
		}
		catch
		{
			return raw;
		}
	}

	private static string? GetString(JsonElement e, string name)
	{
		if (!e.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
		{
			return null;
		}
		return value.GetString();
	}

	private static double? GetDouble(JsonElement e, string name)
	{
		if (!e.TryGetProperty(name, out var value))
		{
			return null;
		}
		if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var value2))
		{
			return value2;
		}
		if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), CultureInfo.InvariantCulture, out value2))
		{
			return value2;
		}
		return null;
	}

	private Task OnUiAsync(Func<Task> work)
	{
		if (!_uiOwner.InvokeRequired)
		{
			return work();
		}
		TaskCompletionSource<bool> tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		_uiOwner.BeginInvoke((Action)async delegate
		{
			try
			{
				await work();
				tcs.TrySetResult(result: true);
			}
			catch (Exception exception)
			{
				tcs.TrySetException(exception);
			}
		});
		return tcs.Task;
	}

	private Task<T> OnUiAsync<T>(Func<Task<T>> work)
	{
		if (!_uiOwner.InvokeRequired)
		{
			return work();
		}
		TaskCompletionSource<T> tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
		_uiOwner.BeginInvoke((Action)async delegate
		{
			try
			{
				TaskCompletionSource<T> taskCompletionSource = tcs;
				taskCompletionSource.TrySetResult(await work());
			}
			catch (Exception exception)
			{
				tcs.TrySetException(exception);
			}
		});
		return tcs.Task;
	}

	public async ValueTask DisposeAsync()
	{
		await OnUiAsync(delegate
		{
			foreach (WebView2 item in _all)
			{
				((Component)(object)item).Dispose();
			}
			Form? host = _host;
			if (host != null)
			{
				host.Close();
			}
			((Component)(object)_host)?.Dispose();
			return Task.CompletedTask;
		});
		_slots.Dispose();
	}
}
