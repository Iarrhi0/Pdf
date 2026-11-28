using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EpisodeSearchVideo.Models;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace EpisodeSearchVideo.Services;

/// <summary>
/// Navigateurs invisibles qui ouvrent la page d'un épisode, lancent le lecteur (iframes comprises)
/// et capturent le flux vidéo — pour télécharger toute une série sans ouvrir chaque épisode.
/// </summary>
public sealed class EpisodeResolver : IDisposable
{
    public const string AutoPlayJs = @"(function(){try{
document.querySelectorAll('video').forEach(function(v){try{v.muted=true;var p=v.play();if(p&&p.catch)p.catch(function(){});}catch(e){}});
var sel=['.vjs-big-play-button','.jw-display-icon-display','.jw-icon-display','.plyr__control--overlaid','.art-control-play','.dplayer-mobile-play','.fp-play','.mejs__overlay-button','.play-button','.btn-play','.player-play','#play','#playbtn','.play','button[aria-label*=""lay""]','button[title*=""lay""]','[class*=""play-btn""]','[class*=""playButton""]','[class*=""PlayButton""]'];
for(var i=0;i<sel.length;i++){var b=document.querySelector(sel[i]);if(b&&b.getBoundingClientRect().width>0){b.click();break;}}
if(window.jwplayer){try{var j=jwplayer();j.setMute(true);j.play();}catch(e){}}
}catch(e){}})();";

    private sealed class Slot
    {
        public WebView2 View = null!;
        public MediaSniffer Sniffer = new();
        public readonly List<CoreWebView2Frame> Frames = new();
    }

    private readonly Control _ui;
    private readonly CoreWebView2Environment _env;
    private readonly int _count;
    private Form? _host;
    private readonly List<Slot> _slots = new();
    private readonly SemaphoreSlim _free;
    private readonly Queue<Slot> _available = new();

    public EpisodeResolver(Control ui, CoreWebView2Environment env, int count = 2)
    {
        _ui = ui; _env = env; _count = Math.Clamp(count, 1, 3);
        _free = new SemaphoreSlim(_count, _count);
    }

    public async Task InitializeAsync()
    {
        _host = new HiddenHost
        {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new Point(-32000, -32000), Size = new Size(1280, 760), Text = "resolver"
        };
        _host.Show(); // hors écran mais « visible » : sinon le lecteur ne démarre pas
        for (int i = 0; i < _count; i++)
        {
            var slot = new Slot { View = new WebView2 { Size = new Size(1280, 720), Location = new Point(0, 0) } };
            _host.Controls.Add(slot.View);
            await slot.View.EnsureCoreWebView2Async(_env);
            var core = slot.View.CoreWebView2;
            core.IsMuted = true;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            slot.Sniffer.Attach(core);
            core.NavigationCompleted += async (_, _) => { try { await core.ExecuteScriptAsync(AutoPlayJs); } catch { } };
            core.FrameCreated += (_, e) => Hook(slot, e.Frame);
            _slots.Add(slot);
            _available.Enqueue(slot);
        }
    }

    private static void Hook(Slot slot, CoreWebView2Frame frame)
    {
        lock (slot.Frames) slot.Frames.Add(frame);
        frame.Destroyed += (_, _) => { lock (slot.Frames) slot.Frames.Remove(frame); };
        frame.NavigationCompleted += async (_, _) => { try { await frame.ExecuteScriptAsync(AutoPlayJs); } catch { } };
        frame.FrameCreated += (_, e) => Hook(slot, e.Frame);
    }

    /// <summary>Ouvre la page et renvoie les flux vidéo trouvés (vide si rien en ~35 s).</summary>
    public async Task<List<MediaInfo>> ResolveAsync(string url, CancellationToken token)
    {
        await _free.WaitAsync(token);
        Slot? slot = null;
        try
        {
            slot = await Ui(() => Task.FromResult(_available.Dequeue()));
            var s = slot;
            await Ui(() => { s.Sniffer.Reset(url); lock (s.Frames) s.Frames.Clear(); s.View.CoreWebView2.Navigate(url); return Task.FromResult(0); });
            var start = DateTime.Now;
            DateTime? firstFound = null;
            while ((DateTime.Now - start).TotalSeconds < 35)
            {
                await Task.Delay(2000, token);
                var found = s.Sniffer.Snapshot();
                if (found.Count > 0)
                {
                    firstFound ??= DateTime.Now;
                    bool good = found.Any(m => m.Kind == MediaKind.Hls || m.Kind == MediaKind.Dash || m.Size > 5_000_000);
                    if (good && (DateTime.Now - firstFound.Value).TotalSeconds >= 3) break; // laisse le temps aux autres qualités
                }
                // relance le lecteur dans la page et dans chaque iframe
                await Ui(async () =>
                {
                    try { await s.View.CoreWebView2.ExecuteScriptAsync(AutoPlayJs); } catch { }
                    List<CoreWebView2Frame> frames;
                    lock (s.Frames) frames = s.Frames.ToList();
                    foreach (var f in frames) { try { if (f.IsDestroyed() == 0) await f.ExecuteScriptAsync(AutoPlayJs); } catch { } }
                    return 0;
                });
            }
            return s.Sniffer.Snapshot();
        }
        finally
        {
            if (slot != null)
            {
                var s = slot;
                try { await Ui(() => { s.View.CoreWebView2.Navigate("about:blank"); _available.Enqueue(s); return Task.FromResult(0); }); }
                catch { }
            }
            _free.Release();
        }
    }

    private Task<T> Ui<T>(Func<Task<T>> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.BeginInvoke(new Action(async () =>
        {
            try { tcs.SetResult(await work()); } catch (Exception ex) { tcs.SetException(ex); }
        }));
        return tcs.Task;
    }

    /// <summary>Fenêtre hors écran, absente de la barre des tâches et d'Alt+Tab, jamais activée.</summary>
    private sealed class HiddenHost : Form
    {
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000; return cp; }
        }
    }

    public void Dispose()
    {
        try { foreach (var s in _slots) s.View.Dispose(); _host?.Dispose(); } catch { }
    }

    // ───────────────────────── Détection de série sur une page ─────────────────────────

    public const string SeriesJs = @"(function(){var out=[],seen={};var rx=/(?:episode|épisode|episodio|ep|e)[\s\-_.#:]*0*(\d{1,4}(?:[.,]\d)?)(?!\d)/i;
document.querySelectorAll('a[href]').forEach(function(a){var h=a.href;if(!/^https?:/.test(h))return;var t=(a.textContent||'').trim().replace(/\s+/g,' ');
var p='';try{p=decodeURIComponent(h.split('?')[0].split('/').slice(3).join('/'));}catch(e){p=h;}
var m=rx.exec(t)||rx.exec(p);if(!m)return;var n=parseFloat(m[1].replace(',','.'));if(isNaN(n)||n>5000)return;var k=h.split('#')[0];if(seen[k])return;seen[k]=1;out.push({n:n,t:t.slice(0,90),u:k});});
var h1=document.querySelector('h1');return JSON.stringify({title:((h1&&h1.textContent)||document.title||'').trim().slice(0,120),items:out});})()";

    /// <summary>Analyse le résultat de SeriesJs : garde le plus grand groupe de liens d'épisodes de même forme.</summary>
    public static (string Series, List<EpisodeItem> Items) ParseSeries(string json, string pageUrl)
    {
        try
        {
            string raw = JsonSerializer.Deserialize<string>(json) ?? "{}";
            using var doc = JsonDocument.Parse(raw);
            string title = doc.RootElement.GetProperty("title").GetString() ?? "";
            var items = doc.RootElement.GetProperty("items").EnumerateArray().Select(e => new EpisodeItem
            {
                Number = e.GetProperty("n").GetDouble(),
                Title = e.GetProperty("t").GetString() ?? "",
                Url = e.GetProperty("u").GetString() ?? ""
            }).ToList();
            string host = Uri.TryCreate(pageUrl, UriKind.Absolute, out var pu) ? pu.Host : "";
            var groups = items.GroupBy(i => Pattern(i.Url)).OrderByDescending(g => g.Select(x => x.Number).Distinct().Count()).ToList();
            var best = groups.FirstOrDefault()?.ToList() ?? new();
            if (best.Select(x => x.Number).Distinct().Count() < 3) return (title, new());
            string series = CleanTitle(title, pageUrl);
            var list = best.GroupBy(i => i.Number).Select(g => g.First()).OrderBy(i => i.Number).ToList();
            foreach (var i in list)
            {
                i.Series = series;
                if (string.IsNullOrWhiteSpace(i.Title) || i.Title.Length < 3) i.Title = $"Épisode {i.Number:g}";
            }
            return (series, list);
        }
        catch { return ("", new()); }
    }

    private static string Pattern(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
        return u.Host + Regex.Replace(u.AbsolutePath, @"\d+", "#");
    }

    public static string CleanTitle(string title, string pageUrl)
    {
        string t = Regex.Replace(title ?? "", @"\s*[|\-–—:]\s*(regarder|voir|streaming|vostfr|vf|anime|en ligne|watch|online|episode|épisode).*$", "", RegexOptions.IgnoreCase).Trim();
        t = Regex.Replace(t, @"\b(saison|season)\s*\d+\b", m => m.Value, RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s*(épisode|episode|ep)\s*\d+.*$", "", RegexOptions.IgnoreCase).Trim();
        t = Regex.Replace(t, @"[\s\-–(\[]*(vostfr|vf|vosta|multi)[\s)\]]*$", "", RegexOptions.IgnoreCase).Trim();
        if (t.Length < 2 || t.Length > 80) t = UrlTools.GuessSeries(pageUrl);
        return UrlTools.Sanitize(t);
    }
}
