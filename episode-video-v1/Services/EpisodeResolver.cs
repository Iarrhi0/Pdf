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
if(window.jwplayer){try{var j=jwplayer();j.setMute(true);j.play();try{j.skipAd();}catch(e){}}catch(e){}}
var rxS=/^\s*(skip( ad| ads)?|passer( la pub| l'annonce)?|ignorer( la pub| l'annonce)?|skip\s*[>»›]+|fermer la pub|close ad)\s*[>»›]*\s*$/i;
document.querySelectorAll('button,a,div,span').forEach(function(b){if(b.children.length>2)return;var t=(b.innerText||'').trim();if(t.length>25||!rxS.test(t))return;var r=b.getBoundingClientRect();if(r.width>0&&r.height>0)b.click();});
document.querySelectorAll('.jw-skip,.videoAdUiSkipButton,.ytp-ad-skip-button,.vjs-ads-skip,[class*=""skip-ad""],[class*=""skipAd""],[class*=""ad-skip""],[class*=""skip_button""]').forEach(function(b){try{b.click();}catch(e){}});
document.querySelectorAll('video').forEach(function(v){try{var ad=(v.closest('[class*=""ad-""],[class*=""-ad""],[class*=""ads""],[class*=""preroll""],[class*=""vast""],[id*=""ad""]')||/vast|preroll|\/ads?\//i.test(v.currentSrc||''));if(ad&&isFinite(v.duration)&&v.duration>0&&v.duration<900)v.currentTime=v.duration-0.05;}catch(e){}});
}catch(e){}})();";

    /// <summary>La page (et ses iframes) se croit toujours affichée et active : sinon les lecteurs ne démarrent pas dans les fenêtres de travail cachées.</summary>
    public const string VisibleJs = @"(function(){try{var D=Document.prototype;
Object.defineProperty(D,'hidden',{get:function(){return false;},configurable:true});
Object.defineProperty(D,'webkitHidden',{get:function(){return false;},configurable:true});
Object.defineProperty(D,'visibilityState',{get:function(){return 'visible';},configurable:true});
Object.defineProperty(D,'webkitVisibilityState',{get:function(){return 'visible';},configurable:true});
D.hasFocus=function(){return true;};
var ae=EventTarget.prototype.addEventListener;EventTarget.prototype.addEventListener=function(t,f,o){if(t==='visibilitychange'||t==='webkitvisibilitychange'||(t==='blur'||t==='pagehide')&&this===window)return;return ae.call(this,t,f,o);};
}catch(e){}})();";

    /// <summary>Bouton « Skip / Passer la pub » visible (pour un vrai clic) — sinon chaîne vide.</summary>
    public const string SkipRectJs = @"(function(){var rx=/^\s*(skip( ad| ads)?|passer( la pub| l'annonce)?|ignorer( la pub| l'annonce)?|skip\s*[>»›]+|fermer la pub|close ad)\s*[>»›]*\s*$/i;
var all=[].slice.call(document.querySelectorAll('button,a,div,span,.jw-skip,[class*=skip]'));for(var i=0;i<all.length;i++){var b=all[i];if(b.children.length>3)continue;var t=(b.innerText||'').trim();if(!(rx.test(t)||(/skip/i.test(b.className||'')&&t.length<25&&!/\d/.test(t))))continue;var r=b.getBoundingClientRect();if(r.width<8||r.height<8)continue;return JSON.stringify({x:r.left+r.width/2,y:r.top+r.height/2});}var cx=/^\s*(×|✕|✖|✗|x|close|fermer|close ad|fermer la pub)\s*$/i;var cl=[].slice.call(document.querySelectorAll('button,a,div,span,i,svg,[aria-label],[class*=close]'));for(var j=0;j<cl.length;j++){var c=cl[j];if(c.children.length>2)continue;var tt=((c.innerText||'')+'').trim();var al=(c.getAttribute&&(c.getAttribute('aria-label')||c.getAttribute('title'))||'');var cn=typeof c.className==='string'?c.className:'';if(!(cx.test(tt)||/^(close|fermer)/i.test(al)||/(^|[\s_-])close([\s_-]|btn|$)/i.test(cn)&&tt.length<3))continue;var rr=c.getBoundingClientRect();if(rr.width<8||rr.height<8||rr.width>70||rr.height>70||rr.top<0||rr.left<0||rr.top>innerHeight)continue;var fx=false,pp=c;for(var q=0;pp&&q<6;q++,pp=pp.parentElement){var ps=getComputedStyle(pp).position;if(ps==='fixed'||ps==='absolute'){fx=true;break;}}if(!fx||getComputedStyle(c).visibility==='hidden')continue;return JSON.stringify({x:rr.left+rr.width/2,y:rr.top+rr.height/2,k:'x'});}return '';})()";

    private sealed class Slot
    {
        public WebView2 View = null!;
        public MediaSniffer Sniffer = new();
        public readonly List<CoreWebView2Frame> Frames = new();
        /// <summary>Fenêtres ouvertes par la page (pubs… ou la VRAIE vidéo) : écoutées elles aussi, fermées à la fin.</summary>
        public readonly List<WebView2> Popups = new();
        public string AllowedHost = "";
    }

    // Onglets « serveur / lecteur » au-dessus de la vidéo (ex. Vidzy, Uqload, Netu) : renvoie la position du n-ième
    internal const string ServerTabsJs = @"(function(n){var lx=/^(lecteur|serveur|server|player|source|link|lien)\s*#?\d{1,2}$|^((lecteur|serveur|server|player|source)\s+)?(vidzy|uqload|netu|voe|dood|doodstream|streamtape|filemoon|vidmoly|sibnet|mixdrop|upstream|lulustream|streamwish|vidoza|videoza|vidguard|myvi|sendvid|ok\.ru|vk|smoothpre|vidhide|mp4upload)$/i;
var ss=[].filter.call(document.querySelectorAll('select'),function(se){return se.options.length>=2&&[].filter.call(se.options,function(o){return lx.test(o.text.trim())||/^https?:\/\/.*(embed|shell|player|\/e\/|\/v\/)/i.test(o.value);}).length>=2;});
if(ss.length){var se=ss[0];if(n<0)return JSON.stringify({count:se.options.length,cur:se.selectedIndex,names:[].map.call(se.options,function(o){return o.text.trim().slice(0,30);})});var o=se.options[n];if(!o)return '';var before=[].map.call(document.querySelectorAll('iframe'),function(f){return f.src;}).join('|');se.selectedIndex=n;se.dispatchEvent(new Event('input',{bubbles:true}));se.dispatchEvent(new Event('change',{bubbles:true}));
if(/^https?:/.test(o.value)){var best=null,a=0;document.querySelectorAll('iframe').forEach(function(f){var r=f.getBoundingClientRect();if(r.width*r.height>a){a=r.width*r.height;best=f;}});if(best&&best.src!==o.value)best.src=o.value;}
return JSON.stringify({name:o.text.trim(),sel:true});}
var DU=function(e){return e.getAttribute('data-url')||e.getAttribute('data-embed')||e.getAttribute('data-link')||e.getAttribute('data-video')||e.getAttribute('data-iframe')||'';};
var bl=[].filter.call(document.querySelectorAll('[data-url],[data-embed],[data-link],[data-video],[data-iframe]'),function(e){var v=DU(e);return /^https?:\/\//.test(v)&&!/\.(jpe?g|png|gif|webp|svg|css|js|m3u8|mp4)(\?|$)/i.test(v)&&!/^(IMG|IFRAME|SCRIPT|LINK|A)$/.test(e.tagName)&&new URL(v).hostname!==location.hostname&&!/facebook|twitter|x\.com|whatsapp|telegram|pinterest|reddit|google|discord|instagram|tiktok/i.test(new URL(v).hostname)&&(/embed|\/e\/|\/v\/|player|iframe|video|watch/i.test(v)||lx.test((e.getAttribute('data-name')||'').trim()));});
if(bl.length>=2){if(n<0)return JSON.stringify({count:bl.length,names:bl.map(function(b){return (b.getAttribute('data-name')||b.getAttribute('title')||(b.innerText||'').trim().split('\n').pop()||'').trim().slice(0,30);})});var b=bl[n];if(!b)return '';var v=DU(b);var nm=(b.getAttribute('data-name')||b.getAttribute('title')||(b.innerText||'').trim().split('\n').pop()||'').trim().slice(0,30);
b.scrollIntoView({block:'center'});var rb=b.getBoundingClientRect();var ry=rb.top+Math.min(rb.height/2,Math.max(30,rb.height-62));
return JSON.stringify({x:rb.left+rb.width/2,y:ry,name:nm});}
var sel='[data-player],[data-server],[data-embed],[data-lecteur],[data-link],[class*=""server""],[class*=""lecteur""],[class*=""fsctab""],[class*=""player-option""],[class*=""source-btn""]';
var list=[];document.querySelectorAll(sel).forEach(function(e){var t=(e.innerText||'').trim();if(!t||t.length>24||e.tagName==='IFRAME'||e.tagName==='IMG')return;var r=e.getBoundingClientRect();if(r.width<10||r.height<8)return;
if(list.some(function(o){return o.contains(e)||e.contains(o);}))return;list.push(e);});
if(list.length<2){var rx=/^(lecteur|serveur|server|player|source|link|lien)\s*#?\d{1,2}$|^((lecteur|serveur|server|player|source)\s+)?(vidzy|uqload|netu|voe|dood|doodstream|streamtape|filemoon|vidmoly|sibnet|mixdrop|upstream|lulustream|streamwish|vidoza|videoza|vidguard|myvi|sendvid|ok\.ru|vk|smoothpre|vidhide|mp4upload)$/i;
document.querySelectorAll('body *').forEach(function(e){if(e.children.length>2||e.tagName==='SCRIPT'||e.tagName==='STYLE'||e.tagName==='OPTION')return;var t=(e.innerText||'').trim();if(!t||t.length>20||!rx.test(t))return;var r=e.getBoundingClientRect();if(r.width<10||r.height<8)return;
if(list.some(function(o){return o.contains(e)||e.contains(o);}))return;list.push(e);});}
if(n<0)return JSON.stringify({count:list.length,names:list.map(function(e){return (e.innerText||'').trim().slice(0,30);})});if(!list[n])return '';var e=list[n];e.scrollIntoView({block:'center'});var r=e.getBoundingClientRect();return JSON.stringify({x:r.left+r.width/2,y:r.top+r.height/2,name:(e.innerText||'').trim()});})";

    /// <summary>Lien vers la page de la série depuis la page d'un épisode (« nom-1 » → « …/series/nom »).</summary>
    public const string SeriesPageJs = @"(function(){var p=location.pathname.replace(/\/+$/,'');var last=p.split('/').pop().replace(/\.(html?|php)$/i,'');var stem=last.replace(/[-_]*(episode|ep|e)?[-_]*\d+$/i,'').toLowerCase();if(stem.length<3)return '';var best='',alt='';
document.querySelectorAll('a[href]').forEach(function(a){var u;try{u=new URL(a.href);}catch(e){return;}if(u.hostname!==location.hostname)return;var q=u.pathname.replace(/\/+$/,'');if(q===p||q.indexOf(p+'/')===0)return;var l=q.split('/').pop().replace(/\.(html?|php)$/i,'').toLowerCase();
if(l===stem){if(!best)best=u.href;}else if(/\/(series|serie|anime|show|shows|tv|catalogue|watch)\//i.test(q)&&l.indexOf(stem.slice(0,12))===0&&!/\d+$/.test(l)){if(!alt)alt=u.href;}});return best||alt;})()";

    private const string FramesSigJs = @"(function(){var a=[];document.querySelectorAll('iframe,video,source').forEach(function(f){a.push(f.src||f.currentSrc||'');});var act=document.querySelector('.active,.selected,[aria-selected=true],[aria-current]');return a.join('|')+'#'+(act?(act.innerText||'').trim().slice(0,30):'');})()";

    private const string PlayerRectJs = @"(function(){var best=null,a=0;document.querySelectorAll('iframe,video').forEach(function(e){var r=e.getBoundingClientRect();var s=r.width*r.height;if(s>a&&r.width>200&&r.height>120){a=s;best=e;}});
if(!best)return '';best.scrollIntoView({block:'center'});var r=best.getBoundingClientRect();return JSON.stringify({x:r.left+r.width/2,y:r.top+r.height/2,l:r.left,t:r.top});})()";

    /// <summary>Vrai clic souris (comme un humain) : les lecteurs qui refusent les clics simulés démarrent quand même.</summary>
    private static async Task TrustedClick(CoreWebView2 core, string rectJson)
    {
        try
        {
            string inner = JsonSerializer.Deserialize<string>(rectJson) ?? "";
            if (inner.Length == 0) return;
            using var d = JsonDocument.Parse(inner);
            string x = d.RootElement.GetProperty("x").GetDouble().ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            string y = d.RootElement.GetProperty("y").GetDouble().ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var t in new[] { "mouseMoved", "mousePressed", "mouseReleased" })
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"{t}\",\"x\":{x},\"y\":{y},\"button\":\"left\",\"clickCount\":1}}");
        }
        catch { }
    }

    private readonly Control _ui;
    private readonly CoreWebView2Environment _env;
    private readonly int _count;
    private Form? _host;
    private readonly List<Slot> _slots = new();
    private readonly SemaphoreSlim _free;
    private readonly Queue<Slot> _available = new();
    private readonly Queue<Slot> _searchAvail = new();
    private readonly SemaphoreSlim _searchFree = new(2, 2);
    /// <summary>Lecteur qui vient de marcher sur un site : les autres épisodes en cours y passent tout de suite.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> LiveGood = new();
    private static readonly System.Net.Http.HttpClient Probe = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly System.Net.Http.HttpClient PlayerHttp = new(new System.Net.Http.SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(20) };
    private const string ChromeUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    /// <summary>Voie rapide : la page du lecteur (iframe) contient souvent l'adresse de la vidéo en clair ou « packée ».
    /// On la lit directement (2 requêtes, aucune pub), sans attendre que le lecteur démarre.</summary>
    private static async Task ExtractFromPlayerAsync(string frameUrl, string pageUrl, MediaSniffer sniffer, int depth, CancellationToken token)
    {
        try
        {
            using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, frameUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", ChromeUa);
            req.Headers.TryAddWithoutValidation("Referer", pageUrl);
            req.Headers.TryAddWithoutValidation("Accept", "text/html,*/*");
            using var r = await PlayerHttp.SendAsync(req, token);
            if (!r.IsSuccessStatusCode) return;
            string html = await r.Content.ReadAsStringAsync(token);
            if (html.Length > 3_000_000) html = html[..3_000_000];
            html = Unpack(html) + "\n" + html;
            html = html.Replace("\\/", "/").Replace("\\u002F", "/", StringComparison.OrdinalIgnoreCase);
            int n = 0;
            foreach (Match m in Regex.Matches(html, @"https?://[^""'\s<>()\\]+?\.(m3u8|mp4|mpd)(\?[^""'\s<>()\\]*)?", RegexOptions.IgnoreCase))
            {
                string u = m.Value;
                if (Regex.IsMatch(u, @"(ads?|vast|preroll|promo|banner)[/_.-]", RegexOptions.IgnoreCase)) continue;
                var kind = m.Groups[1].Value.ToLowerInvariant() switch { "m3u8" => MediaKind.Hls, "mpd" => MediaKind.Dash, _ => MediaKind.Direct };
                sniffer.AddFound(u, kind, frameUrl);
                if (++n >= 6) break;
            }
            if (n > 0) StartupLogger.Log("RESOLVE", $"voie rapide : {n} flux lus dans la page du lecteur {new Uri(frameUrl).Host}");
            // lecteur dans un lecteur : un niveau de plus
            if (n == 0 && depth < 1)
                foreach (Match f in Regex.Matches(html, @"<iframe[^>]+src=[""'](https?://[^""']+)[""']", RegexOptions.IgnoreCase).Take(2))
                    await ExtractFromPlayerAsync(f.Groups[1].Value, frameUrl, sniffer, depth + 1, token);
        }
        catch { }
    }

    /// <summary>Décode les scripts « eval(function(p,a,c,k,e,d)… » (P.A.C.K.E.R.) utilisés par beaucoup de lecteurs.</summary>
    private static string Unpack(string html)
    {
        var sb = new System.Text.StringBuilder();
        foreach (Match m in Regex.Matches(html, @"}\('(.*?)',\s*(\d+),\s*(\d+),\s*'(.*?)'\.split\('\|'\)", RegexOptions.Singleline))
        {
            try
            {
                string p = m.Groups[1].Value.Replace("\\'", "'"); int a = int.Parse(m.Groups[2].Value), c = int.Parse(m.Groups[3].Value);
                string[] k = m.Groups[4].Value.Split('|');
                string Base(int v) { const string d = "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ"; if (v == 0) return "0"; var s2 = ""; while (v > 0) { s2 = d[v % a] + s2; v /= a; } return s2; }
                var dict = new Dictionary<string, string>();
                for (int i = c - 1; i >= 0; i--) { string key = Base(i); dict[key] = i < k.Length && k[i].Length > 0 ? k[i] : key; }
                sb.AppendLine(Regex.Replace(p, @"\b\w+\b", w => dict.TryGetValue(w.Value, out var v2) ? v2 : w.Value));
            }
            catch { }
        }
        return sb.ToString();
    }

    /// <summary>Durée d'un flux HLS (en secondes) — une pub dure quelques secondes, un épisode plusieurs minutes.</summary>
    private static async Task<double> HlsSeconds(MediaInfo m)
    {
        try
        {
            async Task<string> Get(string u)
            {
                // comme le navigateur : sans User-Agent ni Origin, les serveurs vidéo (vmpx, vidmoly…) refusent la lecture
                using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, u);
                req.Headers.TryAddWithoutValidation("User-Agent", ChromeUa);
                req.Headers.TryAddWithoutValidation("Accept", "*/*");
                if (m.Referer.Length > 0)
                {
                    req.Headers.TryAddWithoutValidation("Referer", m.Referer);
                    if (Uri.TryCreate(m.Referer, UriKind.Absolute, out var ru)) req.Headers.TryAddWithoutValidation("Origin", ru.GetLeftPart(UriPartial.Authority));
                }
                using var res = await Probe.SendAsync(req);
                if (!res.IsSuccessStatusCode) throw new System.Net.Http.HttpRequestException($"{(int)res.StatusCode}");
                return await res.Content.ReadAsStringAsync();
            }
            string t = await Get(m.Url);
            if (t.Contains("#EXT-X-STREAM-INF"))
            {
                var lines = t.Split('\n').Select(l => l.Trim()).ToList();
                int i = lines.FindIndex(l => l.StartsWith("#EXT-X-STREAM-INF"));
                string v = lines.Skip(i + 1).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#')) ?? "";
                if (v.Length == 0) return 0;
                t = await Get(new Uri(new Uri(m.Url), v).AbsoluteUri);
            }
            double s = 0;
            foreach (var l in t.Split('\n'))
                if (l.StartsWith("#EXTINF:") && double.TryParse(l[8..].Split(',')[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)) s += d;
            return s > 0 ? s : -1;
        }
        catch (Exception ex) { StartupLogger.Log("RESOLVE", $"durée illisible ({ex.Message}) : {m.Url}"); return -1; } // -1 = inconnue (≠ pub)
    }

    public EpisodeResolver(Control ui, CoreWebView2Environment env, int count = 2)
    {
        _ui = ui; _env = env; _count = Math.Clamp(count, 1, 5);
        _free = new SemaphoreSlim(_count, _count);
    }

    public async Task InitializeAsync(AdBlocker? ads = null)
    {
        _host = new HiddenHost
        {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new Point(-32000, -32000), Size = new Size(1280, 760), Text = "resolver"
        };
        _host.Show(); // hors écran mais « visible » : sinon le lecteur ne démarre pas
        for (int i = 0; i < _count; i++) { var slot = await CreateSlot(ads, true); _available.Enqueue(slot); }
        for (int i = 0; i < 2; i++) { var slot = await CreateSlot(ads, false); _searchAvail.Enqueue(slot); }
    }

    private async Task<Slot> CreateSlot(AdBlocker? ads, bool autoPlay)
    {
            var slot = new Slot { View = new WebView2 { Size = new Size(1280, 720), Location = new Point(0, 0) } };
            _host!.Controls.Add(slot.View);
            await slot.View.EnsureCoreWebView2Async(_env);
            var core = slot.View.CoreWebView2;
            core.IsMuted = true;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(VisibleJs);
            // fenêtre cachée : ni images ni polices → pages chargées bien plus vite (la vidéo n'en a pas besoin)
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Image);
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Font);
            core.WebResourceRequested += (_, e) =>
            {
                if (e.ResourceContext is CoreWebView2WebResourceContext.Image or CoreWebView2WebResourceContext.Font)
                    try { e.Response = core.Environment.CreateWebResourceResponse(null, 204, "No Content", ""); } catch { }
            };
            core.Settings.AreDevToolsEnabled = true; // nécessaire aux vrais clics (protocole DevTools)
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            var sl = slot;
            core.NewWindowRequested += async (_, e) =>
            {
                // fenêtre ouverte par la page : une pub… ou la page qui contient la VRAIE vidéo (certains sites passent par là).
                // On l'ouvre en cachette, on écoute ses vidéos comme la page principale, et on la ferme à la fin.
                // même site que la page de l'épisode : c'est la page de la vidéo → on y va directement (comme un humain qui passe à la 2e fenêtre)
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var pu) && sl.AllowedHost.Length > 0 && SiteRoot(pu.Host) == SiteRoot(sl.AllowedHost))
                {
                    e.Handled = true;
                    StartupLogger.Log("RESOLVE", $"2e fenêtre du même site → ouverte à la place de la page : {e.Uri}");
                    try { core.Navigate(e.Uri); } catch { }
                    return;
                }
                var def = e.GetDeferral();
                WebView2? sink = null;
                try
                {
                    sink = new WebView2 { Size = new Size(1280, 720), Location = new Point(0, 0) };
                    _host!.Controls.Add(sink);
                    await sink.EnsureCoreWebView2Async(_env);
                    var pc = sink.CoreWebView2;
                    pc.IsMuted = true;
                    await pc.AddScriptToExecuteOnDocumentCreatedAsync(VisibleJs);
                    pc.Settings.AreDefaultScriptDialogsEnabled = false;
                    sl.Sniffer.Attach(pc, false);
                    if (ads != null) ads.Attach(pc, _env!);
                    pc.NewWindowRequested += (_, x) => x.Handled = true;
                    pc.NavigationCompleted += async (_, _) => { try { await pc.ExecuteScriptAsync(AutoPlayJs); } catch { } };
                    pc.FrameCreated += (_, f) => Hook(sl, f.Frame);
                    lock (sl.Popups) { sl.Popups.Add(sink); if (sl.Popups.Count > 4) { var old = sl.Popups[0]; sl.Popups.RemoveAt(0); try { old.Dispose(); } catch { } } }
                    e.NewWindow = pc;
                    StartupLogger.Log("RESOLVE", $"fenêtre ouverte par la page : {e.Uri}");
                }
                catch { e.Handled = true; }
                finally { def.Complete(); }
            };
            slot.Sniffer.Attach(core, false); // la recherche vide la liste elle-même quand il faut
            if (ads != null) ads.Attach(core, _env);
            core.NavigationStarting += (_, e) =>
            {
                // une pub qui tente d'emmener la page ailleurs : refusé
                if (sl.AllowedHost.Length == 0 || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) || !u.Scheme.StartsWith("http")) return;
                string h = u.Host.Replace("www.", "");
                if (!h.EndsWith(sl.AllowedHost, StringComparison.OrdinalIgnoreCase) && !sl.AllowedHost.EndsWith(h, StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
            };
            if (autoPlay)
            {
                core.NavigationCompleted += async (_, _) => { try { await core.ExecuteScriptAsync(AutoPlayJs); } catch { } };
                core.FrameCreated += (_, e) => Hook(slot, e.Frame);
            }
            _slots.Add(slot);
            return slot;
    }

    private static void Hook(Slot slot, CoreWebView2Frame frame)
    {
        lock (slot.Frames) slot.Frames.Add(frame);
        frame.Destroyed += (_, _) => { lock (slot.Frames) slot.Frames.Remove(frame); };
        frame.NavigationCompleted += async (_, _) => { try { await frame.ExecuteScriptAsync(AutoPlayJs); } catch { } };
        frame.FrameCreated += (_, e) => Hook(slot, e.Frame);
    }

    /// <summary>Ouvre la page et renvoie les flux vidéo trouvés (vide si rien en ~35 s).</summary>
    public async Task<List<MediaInfo>> ResolveAsync(string url, CancellationToken token, string clickRef = "", int startServer = 0, Action<int, string>? onServer = null, Action<string>? onStatus = null)
    {
        if (_free.CurrentCount == 0) onStatus?.Invoke($"En attente : {_count} épisodes sont déjà en recherche…");
        await _free.WaitAsync(token);
        onStatus?.Invoke("Ouverture de la page de l'épisode…");
        Slot? slot = null;
        try
        {
            slot = await Ui(() => Task.FromResult(_available.Dequeue()));
            var s = slot;
            await Ui(() => { s.AllowedHost = ""; s.Sniffer.Reset(url); lock (s.Frames) s.Frames.Clear(); s.View.CoreWebView2.Navigate(url); return Task.FromResult(0); });
            s.AllowedHost = new Uri(url).Host.Replace("www.", "");
            if (clickRef.Length > 0)
            {
                // épisode sans lien : on attend la page, on retrouve le bouton « Épisode N » et on clique dessus
                var parts = clickRef.Split(':');
                bool clicked = false;
                for (int t = 0; t < 12 && !clicked; t++)
                {
                    await Task.Delay(1500, token);
                    string res = await Ui(async () =>
                    {
                        try
                        {
                            await s.View.CoreWebView2.ExecuteScriptAsync(SeriesJs);
                            string rect = await s.View.CoreWebView2.ExecuteScriptAsync($"(function(){{var g=(window.__esvEp||[])[{int.Parse(parts[0])}];if(!g||!g[{int.Parse(parts[1])}])return '';var el=g[{int.Parse(parts[1])}];el.scrollIntoView({{block:'center'}});var r=el.getBoundingClientRect();return JSON.stringify({{x:r.left+r.width/2,y:r.top+r.height/2}});}})()");
                            if (rect.Length < 5) return "no";
                            string before = await s.View.CoreWebView2.ExecuteScriptAsync(FramesSigJs);
                            s.Sniffer.Reset(url); // ignore ce qui a été vu avant le clic (pubs)
                            await TrustedClick(s.View.CoreWebView2, rect);
                            // 1er clic souvent avalé par une pub : on vérifie que le lecteur a changé, sinon on reclique
                            for (int k = 0; k < 3; k++)
                            {
                                await Task.Delay(1500);
                                string after = await s.View.CoreWebView2.ExecuteScriptAsync(FramesSigJs);
                                if (after != before) { StartupLogger.Log("RESOLVE", $"épisode {clickRef} : lecteur changé (essai {k + 1})"); break; }
                                s.Sniffer.Reset(url);
                                rect = await s.View.CoreWebView2.ExecuteScriptAsync($"(function(){{var g=(window.__esvEp||[])[{int.Parse(parts[0])}];if(!g||!g[{int.Parse(parts[1])}])return '';var el=g[{int.Parse(parts[1])}];el.scrollIntoView({{block:'center'}});var r=el.getBoundingClientRect();return JSON.stringify({{x:r.left+r.width/2,y:r.top+r.height/2}});}})()");
                                if (rect.Length > 5) await TrustedClick(s.View.CoreWebView2, rect);
                                if (k == 2) StartupLogger.Log("RESOLVE", $"épisode {clickRef} : lecteur inchangé après 4 clics");
                            }
                            return "ok";
                        }
                        catch { return "no"; }
                    });
                    if (res.Contains("ok")) clicked = true;
                }
                if (!clicked) return new List<MediaInfo>();
            }
            var start = DateTime.Now;
            DateTime? firstFound = null;
            int round = 0, server = 0, serverRounds = 0, serverCount = -1, tried = 1;
            string serverName = "", lastSig = "";
            DateTime? lastSkip = null;
            DateTime serverStart = DateTime.Now;
            var triedFrames = new HashSet<string>();
            string siteKey = Uri.TryCreate(url, UriKind.Absolute, out var su) ? SiteRoot(su.Host) : url;
            int closes = 0;
            double minSec = Math.Max(45, Recipes.MinSeconds(url, 45));
            var durations = new Dictionary<string, double>();
            async Task<int> CountServers()
            {
                string c = await Ui(async () => { try { return await s.View.CoreWebView2.ExecuteScriptAsync(ServerTabsJs + "(-1)"); } catch { return ""; } });
                try { using var d = JsonDocument.Parse(JsonSerializer.Deserialize<string>(c) ?? "{}"); return d.RootElement.TryGetProperty("count", out var cc) ? cc.GetInt32() : 0; } catch { return 0; }
            }
            async Task ClickServer(int idx)
            {
                lastSig = await Ui(async () => { try { return await s.View.CoreWebView2.ExecuteScriptAsync(FramesSigJs); } catch { return ""; } });
                string r = await Ui(async () =>
                {
                    try { string rect = await s.View.CoreWebView2.ExecuteScriptAsync(ServerTabsJs + $"({idx})"); await TrustedClick(s.View.CoreWebView2, rect); return rect; } catch { return ""; }
                });
                try { using var d = JsonDocument.Parse(JsonSerializer.Deserialize<string>(r) ?? "{}"); serverName = d.RootElement.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : ""; } catch { }
                StartupLogger.Log("RESOLVE", $"{url} {clickRef} : lecteur {idx + 1}/{serverCount} « {serverName} »");
                // clic avalé par une pub : on reclique une fois si le lecteur n'a pas bougé
                await Task.Delay(1500, token);
                string sig2 = await Ui(async () => { try { return await s.View.CoreWebView2.ExecuteScriptAsync(FramesSigJs); } catch { return ""; } });
                if (sig2 == lastSig) { s.Sniffer.Reset(url); await Ui(async () => { try { await TrustedClick(s.View.CoreWebView2, await s.View.CoreWebView2.ExecuteScriptAsync(ServerTabsJs + $"({idx})")); } catch { } return 0; }); }
            }
            // réparation : on commence directement par une autre source (celle qui a marché, ou la suivante)
            // on choisit toujours un lecteur au départ : certains sites n'en chargent aucun tant qu'on n'a pas cliqué
            {
                await Task.Delay(2500, token);
                serverCount = await CountServers();
                if (LiveGood.TryGetValue(siteKey, out int lg)) startServer = lg;
                if (serverCount > 1) { server = Math.Max(0, startServer) % serverCount; s.Sniffer.Reset(url); await ClickServer(server); }
                serverStart = DateTime.Now;
            }
            double limit = Math.Max(120, Math.Max(1, serverCount) * 35);
            while ((DateTime.Now - start).TotalSeconds < limit)
            {
                round++;
                try { onStatus?.Invoke($"Recherche de la vidéo • lecteur {server + 1}/{Math.Max(serverCount, 1)}{(serverName.Length > 0 ? " « " + serverName + " »" : "")} • {(int)(DateTime.Now - serverStart).TotalSeconds} s"); } catch { }
                serverRounds++;
                await Task.Delay(2000, token);
                // pub avant la vidéo (« Skip in 8… ») : vrai clic sur « Skip » dès qu'il apparaît, et la vraie vidéo démarre
                bool skipped = await Ui(async () =>
                {
                    try
                    {
                        var core = s.View.CoreWebView2;
                        string sk = await core.ExecuteScriptAsync(SkipRectJs);
                        bool isClose = sk.Contains('k');
                        if (isClose && closes >= 4) sk = "";
                        if (sk.Length <= 6)
                        {
                            // « Skip » dans le lecteur intégré (iframe) : position dans l'iframe + position de l'iframe dans la page
                            List<CoreWebView2Frame> fr; lock (s.Frames) fr = s.Frames.ToList();
                            foreach (var f in fr)
                            {
                                string inner = ""; try { inner = await f.ExecuteScriptAsync(SkipRectJs); } catch { }
                                if (inner.Length <= 6) continue;
                                isClose = inner.Contains('k');
                                if (isClose && closes >= 4) { isClose = false; continue; }
                                string off = await core.ExecuteScriptAsync(PlayerRectJs);
                                try
                                {
                                    using var a = JsonDocument.Parse(JsonSerializer.Deserialize<string>(inner) ?? "{}");
                                    using var b = JsonDocument.Parse(JsonSerializer.Deserialize<string>(off) ?? "{}");
                                    double x = a.RootElement.GetProperty("x").GetDouble() + (b.RootElement.TryGetProperty("l", out var l) ? l.GetDouble() : 0);
                                    double y = a.RootElement.GetProperty("y").GetDouble() + (b.RootElement.TryGetProperty("t", out var t) ? t.GetDouble() : 0);
                                    sk = JsonSerializer.Serialize(JsonSerializer.Serialize(new { x, y }));
                                }
                                catch { }
                                break;
                            }
                        }
                        if (sk.Length > 6) await TrustedClick(core, sk);
                        await core.ExecuteScriptAsync(AutoPlayJs);
                        // croix de fermeture d'une pub : on la compte à part (elle ne retarde pas la fin)
                        if (sk.Length > 6 && isClose) { closes++; StartupLogger.Log("RESOLVE", $"{url} : pub fermée (croix {closes})"); return false; }
                        return sk.Length > 6;
                    }
                    catch { return false; }
                });
                if (skipped) { lastSkip = DateTime.Now; firstFound = null; StartupLogger.Log("RESOLVE", $"{url} : pub passée (Skip)"); }
                // voie rapide : on lit directement la page de chaque nouveau lecteur (iframe) au lieu d'attendre qu'il joue
                if (triedFrames.Count < 8)
                {
                    string fr = await Ui(async () => { try { return await s.View.CoreWebView2.ExecuteScriptAsync("JSON.stringify([].map.call(document.querySelectorAll('iframe'),function(f){return f.src;}).filter(function(u){return /^https?:/.test(u);}))"); } catch { return ""; } });
                    try
                    {
                        foreach (var src in JsonSerializer.Deserialize<string[]>(JsonSerializer.Deserialize<string>(fr) ?? "[]") ?? Array.Empty<string>())
                            if (triedFrames.Add(src) && !src.Contains("about:")) await ExtractFromPlayerAsync(src, url, s.Sniffer, 0, token);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
                var found = s.Sniffer.Snapshot();
                // un seul lecteur et toujours aucune vidéo après 50 s : inutile d'attendre 2 minutes
                // la liste des lecteurs peut arriver tard (page lente, vérification Cloudflare) : on recompte
                if (serverCount <= 1 && round % 3 == 0)
                {
                    int c2 = await CountServers();
                    if (c2 > 1)
                    {
                        serverCount = c2;
                        if (LiveGood.TryGetValue(siteKey, out int lg2)) startServer = lg2;
                        server = Math.Max(0, startServer) % serverCount;
                        StartupLogger.Log("RESOLVE", $"{url} {clickRef} : {c2} lecteurs apparus → lecteur {server + 1}");
                        s.Sniffer.Reset(url); await ClickServer(server);
                        serverStart = DateTime.Now; serverRounds = 0; tried = 1;
                        continue;
                    }
                }
                if (found.Count == 0 && serverCount >= 0 && serverCount <= 1 && (DateTime.Now - start).TotalSeconds > 50) { StartupLogger.Log("RESOLVE", $"{url} : aucune vidéo après 50 s, un seul lecteur"); break; }
                // une vidéo n'est « trouvée » que si elle est assez longue : une pub de quelques secondes ne compte pas
                foreach (var m in found.Where(m => m.Kind == MediaKind.Hls && !durations.ContainsKey(m.Url)).ToList())
                {
                    double hs = await HlsSeconds(m);
                    if (hs > 0) durations[m.Url] = hs; // durée illisible : on ne conclut pas « pub », on réessaiera
                }
                // une pub MP4 de 6 Mo n'est plus prise pour l'épisode : un MP4 ne compte que s'il est gros (≥ 40 Mo)
                // ou s'il vient du même hébergeur que la vraie vidéo vue dans le navigateur
                bool learned = Recipes.Get(url) != null;
                bool good = found.Any(m => !DownloadManager.AdUrls.ContainsKey(m.Url) && ((m.Kind == MediaKind.Hls && durations.TryGetValue(m.Url, out double d) && d >= minSec)
                    || m.Kind == MediaKind.Dash || m.Kind != MediaKind.Hls && !learned && m.Size >= 40_000_000 || Recipes.SameHost(url, m.Url) && m.Kind != MediaKind.Hls
                    || Recipes.SameHost(url, m.Url) && !durations.ContainsKey(m.Url)));
                if (good)
                {
                    firstFound ??= DateTime.Now;
                    // une pub avant la vidéo a été passée : on attend que la vraie vidéo arrive (la plus longue sera choisie)
                    double wait = lastSkip.HasValue ? Math.Max(3, 14 - (DateTime.Now - lastSkip.Value).TotalSeconds) : 3;
                    if ((DateTime.Now - firstFound.Value).TotalSeconds >= wait && (!lastSkip.HasValue || (DateTime.Now - lastSkip.Value).TotalSeconds >= 12)) break;
                }
                // relance le lecteur dans la page et dans chaque iframe ; vrai clic sur le lecteur tant que rien de valable
                bool clickPlayer = !good && (serverRounds == 1 || serverRounds % 3 == 0);
                if (good && serverCount > 1) LiveGood[siteKey] = server;
                // un autre épisode vient de trouver la vidéo sur un autre lecteur : on y va directement
                double onSrv = (DateTime.Now - serverStart).TotalSeconds;
                if (!good && serverCount > 1 && onSrv > 6 && LiveGood.TryGetValue(siteKey, out int other) && other != server && other < serverCount)
                {
                    server = other; tried++;
                    StartupLogger.Log("RESOLVE", $"{url} {clickRef} : le lecteur {other + 1} a marché pour un autre épisode → on y passe");
                    await ClickServer(server);
                    serverStart = DateTime.Now; lastSkip = null; firstFound = null; serverRounds = 0;
                    continue;
                }
                // lecteur mort (aucune vidéo ni pub au bout de 8 s) ou rien de valable après 25 s (40 s si une pub a été passée) : lecteur suivant
                bool activity = s.Sniffer.Snapshot().Any(m => m.FoundAt > serverStart) || lastSkip > serverStart;
                bool skippedHere = lastSkip > serverStart;
                if (!good && serverCount > 1 && (onSrv >= (skippedHere ? 40 : 25) || onSrv >= 15 && !activity)) serverRounds = 12;
                // rien de valable : on essaie le serveur suivant (Vidzy en panne → Uqload…)
                if (!good && serverRounds >= 12)
                {
                    if (serverCount < 0) serverCount = await CountServers();
                    if (tried >= serverCount)
                    {
                        if ((DateTime.Now - start).TotalSeconds > 70) break; // plus de serveur à essayer
                        serverRounds = 0;
                        continue;
                    }
                    server = (server + 1) % serverCount; tried++;
                    StartupLogger.Log("RESOLVE", $"{url} {clickRef} : rien sur ce lecteur après {onSrv:0} s → lecteur suivant");
                    await ClickServer(server);
                    serverStart = DateTime.Now; lastSkip = null; firstFound = null;
                    serverRounds = 0;
                    continue;
                }
                await Ui(async () =>
                {
                    try { await s.View.CoreWebView2.ExecuteScriptAsync(AutoPlayJs); } catch { }
                    if (clickPlayer) { try { await TrustedClick(s.View.CoreWebView2, await s.View.CoreWebView2.ExecuteScriptAsync(PlayerRectJs)); } catch { } }
                    List<CoreWebView2Frame> frames;
                    lock (s.Frames) frames = s.Frames.ToList();
                    foreach (var f in frames) { try { if (f.IsDestroyed() == 0) await f.ExecuteScriptAsync(AutoPlayJs); } catch { } }
                    return 0;
                });
            }
            StartupLogger.Log("RESOLVE", $"{url} {clickRef} : fin, lecteur {server + 1}/{Math.Max(serverCount, 1)} « {serverName} », {s.Sniffer.Snapshot().Count} flux vus");
            try { onServer?.Invoke(server, serverName); } catch { }
            return s.Sniffer.Snapshot();
        }
        finally
        {
            if (slot != null)
            {
                var s = slot;
                try { await Ui(() => { s.AllowedHost = ""; lock (s.Popups) { foreach (var p in s.Popups) try { p.Dispose(); } catch { } s.Popups.Clear(); } s.View.CoreWebView2.Navigate("about:blank"); _available.Enqueue(s); return Task.FromResult(0); }); }
                catch { }
            }
            _free.Release();
        }
    }

    // ───────────────────────── Moteur de recherche multi-sites ─────────────────────────

    private const string SearchSubmitJs = @"(function(q){var sel='input[type=search],input[name=q],input[name=s],input[name=story],input[name=search],input[name=keyword],input[name=keywords],input[name=query],input[name=k],input[name=search_query],input[placeholder*=""echerch""],input[placeholder*=""earch""],input[placeholder*=""itre""],input[id*=""search""],input[class*=""search""]';
var els=[].slice.call(document.querySelectorAll(sel)).filter(function(e){return e.type!=='hidden'&&e.type!=='submit'&&e.type!=='checkbox';});
if(!els.length)return /dle_|DLEPlayer|do=search/.test(document.documentElement.innerHTML)?'dle':'none';var e=els[0];
try{var st=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set;st.call(e,q);}catch(x){e.value=q;}
e.dispatchEvent(new Event('input',{bubbles:true}));e.dispatchEvent(new Event('change',{bubbles:true}));
var f=e.form;if(f){try{if(f.requestSubmit)f.requestSubmit();else f.submit();return 'form';}catch(x){try{f.submit();return 'form';}catch(y){}}}
['keydown','keypress','keyup'].forEach(function(t){e.dispatchEvent(new KeyboardEvent(t,{key:'Enter',code:'Enter',keyCode:13,which:13,bubbles:true}));});return 'enter';})";

    private const string SearchExtractJs = @"(function(q,EXT){function n(s){return (s||'').toLowerCase().normalize('NFD').replace(/[̀-ͯ]/g,'');}
var w=n(q).split(/[\s\-:']+/).filter(function(x){return x.length>=2;});var host=location.hostname.replace('www.','');var out=[],seen={};
document.querySelectorAll('a[href]').forEach(function(a){var h=a.href;try{var U0=new URL(h);var r=U0.searchParams.get('uddg')||(U0.pathname==='/url'?U0.searchParams.get('q')||U0.searchParams.get('url'):null);var bu=U0.hostname.indexOf('bing.')>=0?U0.searchParams.get('u'):null;if(bu&&bu.indexOf('a1')===0){try{var b=bu.slice(2).replace(/-/g,'+').replace(/_/g,'/');while(b.length%4)b+='=';r=atob(b);}catch(e){}}if(r&&/^https?:/.test(r))h=r;}catch(e){}h=h.split('#')[0];if(!/^https?:/.test(h)||seen[h])return;var hh='';try{hh=new URL(h).hostname.replace('www.','');}catch(e){return;}
if(!EXT){if(hh!==host&&!hh.endsWith('.'+host)&&!host.endsWith('.'+hh))return;}else if(hh===host||/(^|\.)(google|googleusercontent|gstatic|bing|microsoft|msn|duckduckgo|yandex|brave|yahoo|baidu|startpage|w3\.org|schema\.org)\./.test(hh+'.'))return;if(/[?&](s|q|story|do|search|keyword)=|\/(search|recherche|tag|tags|genre|genres|category|categorie|page|login|register)\b/i.test(h))return;
var img=a.querySelector('img');var t=(a.getAttribute('title')||(img&&img.getAttribute('alt'))||a.innerText||'').trim().replace(/\s+/g,' ');
if(!t||t.length<2){var c=a.closest('article,li,.item,.movie,.film,[class*=card],[class*=item]');if(c){var hd=c.querySelector('h1,h2,h3,h4,[class*=title]');if(hd)t=(hd.innerText||'').trim();}}
if(!t||t.length<2||t.length>160)return;var p='';try{p=decodeURIComponent(h);}catch(e){p=h;}var nt=n(t+' '+p.replace(/[-_\/.]/g,' '));var sc=0;w.forEach(function(x){if(nt.indexOf(x)>=0)sc++;});
if(w.length&&sc<Math.max(1,Math.ceil(w.length*0.6)))return;if(!img){var c2=a.closest('article,li,[class*=card],[class*=item]');if(c2)img=c2.querySelector('img');}
seen[h]=1;var src=img?(img.getAttribute('data-src')||img.getAttribute('data-lazy-src')||img.currentSrc||img.src||''):'';out.push({t:t.slice(0,120),u:h,i:src,s:sc*2+(img?1:0)});});
out.sort(function(a,b){return b.s-a.s;});return JSON.stringify(out.slice(0,25));})";

    /// <summary>Cherche « query » sur un site (via son propre champ de recherche) et renvoie les fiches trouvées.</summary>
    public async Task<List<SearchHit>> SearchAsync(string siteUrl, string siteName, string query, CancellationToken token, string searchUrl = "", bool external = false)
    {
        var hits = new List<SearchHit>();
        if (!Uri.TryCreate(siteUrl, UriKind.Absolute, out var site)) return hits;
        await _searchFree.WaitAsync(token);
        Slot? slot = null;
        try
        {
            slot = await Ui(() => Task.FromResult(_searchAvail.Dequeue()));
            var s = slot;
            string qJs = JsonSerializer.Serialize(query);
            async Task<string> Js(string code) => await Ui(async () => { try { return await s.View.CoreWebView2.ExecuteScriptAsync(code); } catch { return ""; } });
            async Task Go(string u) { await Ui(() => { s.View.CoreWebView2.Navigate(u); return Task.FromResult(0); }); }
            s.AllowedHost = site.Host.Replace("www.", "");
            string origin = site.GetLeftPart(UriPartial.Authority);
            string mode;
            if (searchUrl.Contains("{q}"))
            {   // adresse de recherche connue (YouTube, Dailymotion…) : direct
                await Go(searchUrl.Replace("{q}", Uri.EscapeDataString(query)));
                await Task.Delay(2500, token);
                mode = "url";
            }
            else
            {
                await Go(origin + "/");
                await Task.Delay(3500, token);
                mode = (await Js(SearchSubmitJs + $"({qJs})")).Trim('"');
            }
            if (mode is "none" or "dle" or "")
            {
                string q = Uri.EscapeDataString(query);
                await Go(mode == "dle" ? $"{origin}/index.php?do=search&subaction=search&story={q}" : $"{origin}/?s={q}");
            }
            // attend les résultats (recherche instantanée ou nouvelle page)
            string last = "";
            for (int t = 0; t < 8; t++)
            {
                await Task.Delay(1200, token);
                string json = await Js(SearchExtractJs + $"({qJs},{(external ? "true" : "false")})");
                if (json.Length > 6 && json == last) break;
                last = json;
            }
            if (last.Length < 6 && mode is "form" or "enter")
            {   // le champ n'a rien donné : essai par adresse de recherche classique
                string q = Uri.EscapeDataString(query);
                await Go($"{origin}/?s={q}");
                await Task.Delay(4000, token);
                last = await Js(SearchExtractJs + $"({qJs},{(external ? "true" : "false")})");
            }
            try
            {
                string raw = JsonSerializer.Deserialize<string>(last) ?? "[]";
                using var doc = JsonDocument.Parse(raw);
                foreach (var e in doc.RootElement.EnumerateArray())
                    hits.Add(new SearchHit { Title = e.GetProperty("t").GetString() ?? "", Url = e.GetProperty("u").GetString() ?? "", Image = e.GetProperty("i").GetString() ?? "", Site = siteName, Score = e.GetProperty("s").GetInt32() });
            }
            catch { }
            return hits;
        }
        finally
        {
            if (slot != null)
            {
                var s = slot;
                try { await Ui(() => { s.AllowedHost = ""; s.View.CoreWebView2.Navigate("about:blank"); _searchAvail.Enqueue(s); return Task.FromResult(0); }); } catch { }
            }
            _searchFree.Release();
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

    public const string SeriesJs = @"(function(){var out=[],seen={};var rx=/(?:episode|épisode|episodio|oav|ova|ona|vol\.?|volume|ตอนที่|ตอน|第|ep|e)[\s\-_.#:]*0*(\d{1,4}(?:[.,]\d)?)(?!\d)/i;
document.querySelectorAll('a[href]').forEach(function(a){var h=a.href;if(!/^https?:/.test(h))return;var t=(a.textContent||'').trim().replace(/\s+/g,' ').replace(/\d{1,2}:\d{2}(?::\d{2})?(?!\d)/g,' ').replace(/[\d.,]+\s*[kmb]?\s*(views|vues|vue)\b/ig,' ').replace(/[·•]\s*\d{4}\b/g,' ').replace(/\s+/g,' ').trim();
var p='';try{p=decodeURIComponent(h.split('?')[0].split('/').slice(3).join('/'));}catch(e){p=h;}
var m=rx.exec(t)||rx.exec(p);if(!m)return;var n=parseFloat(m[1].replace(',','.'));if(isNaN(n)||n>5000)return;var k=h.split('#')[0];if(seen[k]){var o0=out[seen[k]-1];if(o0&&t.length>o0.t.length)o0.t=t.slice(0,150);return;}out.push({n:n,t:t.slice(0,150),u:k,e:a});seen[k]=out.length;});
document.querySelectorAll('select').forEach(function(se){var ok=[].filter.call(se.options,function(o){return rx.test(o.text)&&/^https?:/.test(o.value);});if(ok.length<2)return;ok.forEach(function(o){var m=rx.exec(o.text);var n=parseFloat(m[1].replace(',','.'));var k=o.value.split('#')[0];if(isNaN(n)||seen[k])return;out.push({n:n,t:o.text.trim().slice(0,90),u:k});seen[k]=out.length;});});document.querySelectorAll('select').forEach(function(se){var opts=[].filter.call(se.options,function(o){return /^\s*0*\d{1,4}\s*$/.test(o.text)||/^\s*\d{1,4}\s*$/.test(o.value);});if(opts.length<2||opts.length<se.options.length*0.8)return;var cur=se.options[se.selectedIndex];if(!cur)return;var cv=(cur.value||cur.text).trim();var key=null;try{new URL(location.href).searchParams.forEach(function(v,k){if(!key&&v===cv)key=k;});}catch(e){}if(!key)return;opts.forEach(function(o){var v=(o.value||o.text).trim();var n=parseInt(v,10);if(isNaN(n))return;var uu=new URL(location.href);uu.searchParams.set(key,v);var k=uu.href.split('#')[0];if(seen[k])return;out.push({n:n,t:'Épisode '+n,u:k});seen[k]=out.length;});});var els=out.map(function(o){return o.e;}),boxes=[];out.forEach(function(o){var g=-1;if(o.e){var a=o.e.parentElement;while(a&&a!==document.body){var c=0;for(var i=0;i<els.length;i++)if(els[i]&&els[i]!==o.e&&a.contains(els[i])){c=1;break;}if(c){g=boxes.indexOf(a);if(g<0){g=boxes.length;boxes.push(a);}break;}a=a.parentElement;}}o.g=g;delete o.e;});
var rxT=/^\s*(?:episode|épisode|oav|ova|ona|ep\.?|e)\s*0*(\d{1,4}(?:[.,]\d)?)\s*(?:vostfr|vf)?\s*$/i,cand=[];
document.querySelectorAll('body *').forEach(function(el){if(el.children.length>4||el.tagName==='A'||el.tagName==='OPTION'||el.tagName==='SELECT'||el.closest('a[href],select,nav,header,footer,[class*=menu],[id*=menu]'))return;var t=(el.innerText||'').trim();if(!t||t.length>30)return;var m=rxT.exec(t);if(m)cand.push({el:el,n:parseFloat(m[1].replace(',','.'))});});
// boutons d'épisodes en simples numéros (« 1 2 3 … ») sous un titre « Épisodes » (anime-sama)
(function(){function lab(el){for(var a=el,i=0;a&&i<7;i++,a=a.parentElement){var p=a.previousElementSibling;for(var j=0;p&&j<3;j++,p=p.previousElementSibling){var tx=(p.innerText||'').trim();if(tx&&tx.length<60&&/[ée]pisod|\bep\b|ตอน|話/i.test(tx)&&!/^\s*[ée]pisode\s*\d/i.test(tx))return true;}}return false;}var num=[];document.querySelectorAll('button,a,div,span,li,[role=button],[onclick]').forEach(function(el){if(el.children.length>2||el.closest('select,nav,header,footer,[class*=pagin],[class*=menu],[id*=menu]'))return;if(el.tagName==='A'&&/^https?:/.test(el.getAttribute('href')||'')&&el.href.split('#')[0]!==location.href.split('#')[0])return;var t=(el.innerText||'').trim();var m=/^0*(\d{1,4})$/.exec(t);if(!m)return;var r=el.getBoundingClientRect();if(r.width<12||r.height<12)return;var clk=el.tagName==='BUTTON'||el.tagName==='A'||el.getAttribute('role')==='button'||el.hasAttribute('onclick')||getComputedStyle(el).cursor==='pointer';if(!clk)return;if(!lab(el))return;num.push({el:el,n:parseInt(m[1],10)});});if(num.length>=2)num.forEach(function(c){if(!cand.some(function(o){return o.el===c.el||o.el.contains(c.el)||c.el.contains(o.el);}))cand.push(c);});})();
cand=cand.filter(function(c){return !cand.some(function(o){return o!==c&&c.el.contains(o.el);});});
var groups=[],keys=[],btn=[];cand.forEach(function(c){var a=c.el.parentElement;while(a&&a!==document.body){var k=0;for(var i=0;i<cand.length;i++)if(a.contains(cand[i].el))k++;if(k>=3)break;a=a.parentElement;}if(!a)return;var gi=keys.indexOf(a);if(gi<0){gi=keys.length;keys.push(a);groups.push([]);}groups[gi].push(c.el);
var lab='';var ps=a.previousElementSibling;if(ps)lab=(ps.innerText||'').trim().split('\n')[0];if(!lab&&a.parentElement)lab=(a.parentElement.innerText||'').trim().split('\n')[0];
btn.push({n:c.n,t:(c.el.innerText||'').trim(),g:gi,i:groups[gi].length-1,l:lab.slice(0,20)});});
window.__esvEp=groups;
var tails=[],ts={};document.querySelectorAll('a[href]').forEach(function(a){var h=a.href.split('#')[0];if(!/^https?:/.test(h)||ts[h]||h.split('?')[0]===location.href.split('?')[0].split('#')[0]&&false)return;var u;try{u=new URL(h);}catch(e){return;}if(u.hostname!==location.hostname)return;var m=/[\/\-_](\d{1,4})(?:\.html?)?\/?$/.exec(u.pathname);if(!m)return;var n=parseInt(m[1],10);if(n>2000||/\/(page|tag|genre|category|year|annee)\//i.test(u.pathname))return;ts[h]=1;tails.push({n:n,t:(a.textContent||a.title||'').trim().replace(/\s+/g,' ').slice(0,90),u:h});});
var lead=[],ls={};document.querySelectorAll('a[href]').forEach(function(a){var h=a.href.split('#')[0];if(!/^https?:/.test(h)||ls[h])return;var u;try{u=new URL(h);}catch(e){return;}if(u.hostname!==location.hostname)return;var t=(a.innerText||a.textContent||'').trim().replace(/\s+/g,' ');var m=/^0*(\d{1,4})[\s.\-:)]+(\S.{1,150})$/.exec(t);if(!m)return;ls[h]=1;lead.push({n:parseInt(m[1],10),t:m[2].slice(0,100),u:h});});
var cards=[],cs={};document.querySelectorAll('a[href]').forEach(function(a){var h=a.href.split('#')[0];if(!/^https?:/.test(h)||cs[h])return;var u;try{u=new URL(h);}catch(e){return;}if(u.hostname!==location.hostname||u.pathname.length<2||a.closest('nav,header,footer,[class*=menu]'))return;var t=(a.innerText||a.getAttribute('title')||(a.querySelector('img')||{}).alt||'').trim().replace(/\s+/g,' ');if(t.length<3||t.length>150)return;cs[h]=1;cards.push({t:t,u:h});});
var h1=document.querySelector('h1');return JSON.stringify({title:((h1&&h1.textContent)||document.title||'').trim().slice(0,120),dt:(document.title||'').slice(0,160),items:out,buttons:btn,tails:tails,lead:lead,cards:cards.slice(0,300)});})()";

    /// <summary>Analyse le résultat de SeriesJs : garde le plus grand groupe de liens d'épisodes de même forme.</summary>
    public static (string Series, List<EpisodeItem> Items) ParseSeries(string json, string pageUrl)
    {
        var r = ParseSeriesCore(json, pageUrl);
        string pageTitle = "";
        try { using var d = JsonDocument.Parse(JsonSerializer.Deserialize<string>(json) ?? "{}"); pageTitle = (d.RootElement.GetProperty("title").GetString() ?? "") + " | " + (d.RootElement.TryGetProperty("dt", out var dt) ? dt.GetString() : ""); } catch { }
        string series = EnsureSeason(r.Series, pageUrl, pageTitle);
        foreach (var it in r.Items) if (it.Series == r.Series) it.Series = series;
        return (series, r.Items);
    }

    /// <summary>Ajoute « Saison N » au nom de la série s'il manque (sinon S2 et S3 tombent dans le même dossier et passent pour des doublons).</summary>
    public static string EnsureSeason(string series, string pageUrl, string pageTitle = "")
    {
        if (string.IsNullOrWhiteSpace(series)) return series;
        bool hasSeason = Regex.IsMatch(series, @"\b(saison|season|s)\s*\d+\b|\bpart(ie)?\s*\d+\b", RegexOptions.IgnoreCase);
        string url = pageUrl;
        try { url = Uri.UnescapeDataString(new Uri(pageUrl).AbsolutePath); } catch { }
        foreach (var src in hasSeason ? Array.Empty<string>() : new[] { pageTitle, url })
        {
            var m = Regex.Match(src ?? "", @"(?:saison|season)[\s\-_]*0*(\d{1,2})(?!\d)", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(src ?? "", @"(?:^|[\s\-_/])s0*(\d{1,2})(?=[\s\-_.]|e\d|$)", RegexOptions.IgnoreCase);
            if (m.Success) { series = $"{series} - Saison {int.Parse(m.Groups[1].Value)}"; break; }
        }
        // VF et VOSTFR d'une même saison : deux dossiers différents
        var lang = Regex.Match(url, @"(?:^|[/\-_])(vostfr|vf)(?=[/\-_.]|$)", RegexOptions.IgnoreCase);
        if (lang.Success && !Regex.IsMatch(series, @"\b(vostfr|vf)\b", RegexOptions.IgnoreCase)) series += $" ({lang.Groups[1].Value.ToUpperInvariant()})";
        return UrlTools.Sanitize(series);
    }

    private static (string Series, List<EpisodeItem> Items) ParseSeriesCore(string json, string pageUrl)
    {
        try
        {
            string raw = JsonSerializer.Deserialize<string>(json) ?? "{}";
            using var doc = JsonDocument.Parse(raw);
            string title = doc.RootElement.GetProperty("title").GetString() ?? "";
            var box = new Dictionary<string, int>();
            var items = doc.RootElement.GetProperty("items").EnumerateArray().Select(e =>
            {
                var it = new EpisodeItem { Number = e.GetProperty("n").GetDouble(), Title = e.GetProperty("t").GetString() ?? "", Url = e.GetProperty("u").GetString() ?? "" };
                if (e.TryGetProperty("g", out var g) && g.GetInt32() >= 0) box[it.Url] = g.GetInt32();
                return it;
            }).ToList();
            // la page ouverte est elle-même un épisode (« nom-1 ») : elle compte dans la liste, même si elle n'y a pas de lien
            var pageTail = Regex.Match(Uri.TryCreate(pageUrl, UriKind.Absolute, out var pu) ? pu.AbsolutePath : "", @"[/\-_](\d{1,4})(?:\.html?)?/?$");
            double? pageNum = UrlTools.Episode(pageUrl) ?? (pageTail.Success ? double.Parse(pageTail.Groups[1].Value) : null);
            EpisodeItem? self = pageNum is double pn && pn < 2000 ? new EpisodeItem { Number = pn, Title = $"Épisode {pn:g}", Url = pageUrl.Split('#')[0] } : null;
            if (self != null && !items.Any(x => SameUrl(x.Url, pageUrl))) items.Add(self);
            // la liste qui contient la page ouverte passe avant les listes « vidéos similaires » d'à côté
            string stem = Stem(pageUrl);
            var groups = items.GroupBy(i => Pattern(i.Url))
                .OrderByDescending(g => g.Select(x => x.Number).Distinct().Count() >= 2 && g.Any(x => SameUrl(x.Url, pageUrl) || (stem.Length > 2 && Stem(x.Url) == stem)))
                .ThenByDescending(g => g.Select(x => x.Number).Distinct().Count()).ToList();
            var best = groups.FirstOrDefault()?.ToList() ?? new();
            // même bloc de la page (liste d'épisodes) mais adresses de forme différente (« 3-piece-1 », « master-piece-1 »…) : on les reprend tous
            if (best.Count > 0)
            {
                var whole = items.Where(i => box.ContainsKey(i.Url)).GroupBy(i => box[i.Url])
                    .Select(g => g.GroupBy(x => x.Number).Select(x => x.First()).ToList())
                    .Where(g => best.All(b => !box.ContainsKey(b.Url) || g.Any(x => x.Url == b.Url)) && best.Any(b => g.Any(x => x.Url == b.Url)))
                    .Where(g => g.Count > best.Select(x => x.Number).Distinct().Count() && g.Max(x => x.Number) - g.Min(x => x.Number) <= g.Count * 2)
                    .OrderByDescending(g => g.Count).FirstOrDefault();
                if (whole != null) { StartupLogger.Log("SERIE", $"liste complétée par bloc : {best.Count} → {whole.Count}"); best = whole; }
            }
            string series = CleanTitle(title, pageUrl);
            // liste d'une AUTRE série que la vidéo ouverte : on la nomme d'après ses propres liens
            if (best.Count >= 3 && !best.Any(x => SameUrl(x.Url, pageUrl) || (stem.Length > 2 && Stem(x.Url) == stem)))
            {
                string other = Stem(best[0].Url);
                if (other.Length > 2 && best.All(x => Stem(x.Url) == other))
                    series = UrlTools.Sanitize(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(other.Replace('-', ' ').Replace('_', ' ').Trim()));
            }
            // 2 épisodes suffisent quand la liste est clairement une série (mêmes adresses « nom-1, nom-2 » ou libellés « Épisode N »)
            string gstem = best.Count > 0 ? Stem(best[0].Url) : "";
            bool seriesLike = best.Count >= 2 && gstem.Length > 2 && best.All(x => Stem(x.Url) == gstem)
                              && (gstem == stem || best.All(x => Regex.IsMatch(x.Title, @"\b(ep|épisode|episode)\b", RegexOptions.IgnoreCase)));
            int need = seriesLike ? 2 : 3;
            // série d'un seul épisode (« 1 of 1 ») : la liste qui porte le nom de la page suffit
            var own = groups.Select(g => g.ToList()).FirstOrDefault(g => stem.Length > 2 && g.All(x => Stem(x.Url) == stem));
            if (best.Select(x => x.Number).Distinct().Count() < need && own != null && own.Count >= 1) { best = own; need = 1; }
            if (best.Select(x => x.Number).Distinct().Count() < need && doc.RootElement.TryGetProperty("buttons", out var btns))
            {
                // épisodes affichés en boutons (sans lien) : un élément par bouton, regroupés par liste (VF, VOSTFR…)
                var bl = btns.EnumerateArray().Select(e => new EpisodeItem
                {
                    Number = e.GetProperty("n").GetDouble(),
                    Title = e.GetProperty("t").GetString() ?? "",
                    Url = pageUrl,
                    Series = series,
                    ClickRef = $"{e.GetProperty("g").GetInt32()}:{e.GetProperty("i").GetInt32()}",
                    Group = (e.GetProperty("l").GetString() ?? "").Trim()
                }).ToList();
                var byGroup = bl.GroupBy(b => b.ClickRef.Split(':')[0]).Where(g => { int d = g.Select(x => x.Number).Distinct().Count(); return d >= 3 || (d >= 2 && g.All(x => Regex.IsMatch(x.Title, @"^\s*(episode|épisode|ep|oav|ova)\b", RegexOptions.IgnoreCase))); }).ToList();
                if (byGroup.Count > 0)
                {
                var res = byGroup.SelectMany(g => g.GroupBy(x => x.Number).Select(x => x.First()).OrderBy(x => x.Number)).ToList();
                foreach (var r in res) { if (string.IsNullOrWhiteSpace(r.Group)) r.Group = "Liste " + (int.Parse(r.ClickRef.Split(':')[0]) + 1); if (Regex.IsMatch(r.Title, @"^\s*\d+\s*$")) r.Title = $"Épisode {r.Number:g}"; }
                return (series, res);
                }
            }
            if (best.Select(x => x.Number).Distinct().Count() < need && doc.RootElement.TryGetProperty("tails", out var tl))
            {
                // dernier recours : liens « …/nom/12 » ou « nom-12.html » sans le mot « épisode »
                var tItems = tl.EnumerateArray().Select(e => new EpisodeItem { Number = e.GetProperty("n").GetDouble(), Title = e.GetProperty("t").GetString() ?? "", Url = e.GetProperty("u").GetString() ?? "" }).ToList();
                if (self != null && !tItems.Any(x => SameUrl(x.Url, pageUrl))) tItems.Add(self);
                var tg = tItems.GroupBy(i => Pattern(i.Url))
                    .Select(g => g.GroupBy(x => x.Number).Select(x => x.First()).OrderBy(x => x.Number).ToList())
                    .Where(g => g.Count >= 3 || (g.Count >= 2 && stem.Length > 2 && g.All(x => Stem(x.Url) == stem)))
                    // une vraie liste d'épisodes : numéros proches et suivis (1,2,3…), pas des identifiants au hasard
                    .Where(g => g.Max(x => x.Number) - g.Min(x => x.Number) <= g.Count * 3)
                    .OrderByDescending(g => g.Any(x => SameUrl(x.Url, pageUrl) || (stem.Length > 2 && Stem(x.Url) == stem)))
                    .ThenByDescending(g => g.Count).FirstOrDefault();
                if (tg != null) best = tg;
            }
            if (best.Select(x => x.Number).Distinct().Count() < need && doc.RootElement.TryGetProperty("lead", out var ld))
            {
                // liste numérotée « 1 Titre… 2 Titre… » avec des adresses à identifiant (…/watch/sOMo4KewLn/)
                var lItems = ld.EnumerateArray().Select(e => new EpisodeItem { Number = e.GetProperty("n").GetDouble(), Title = e.GetProperty("t").GetString() ?? "", Url = e.GetProperty("u").GetString() ?? "" }).ToList();
                var lg = lItems.GroupBy(i => LoosePattern(i.Url))
                    .Select(g => g.GroupBy(x => x.Number).Select(x => x.First()).OrderBy(x => x.Number).ToList())
                    .Where(g => g.Count >= 2 && g.Max(x => x.Number) - g.Min(x => x.Number) <= g.Count * 2)
                    .OrderByDescending(g => g.Any(x => SameUrl(x.Url, pageUrl)))
                    .ThenByDescending(g => g.Count).FirstOrDefault();
                if (lg != null && (lg.Count >= 3 || lg.Any(x => SameUrl(x.Url, pageUrl)))) { best = lg; need = 2; }
            }
            if (best.Select(x => x.Number).Distinct().Count() < need && doc.RootElement.TryGetProperty("cards", out var cd))
            {
                // dernier recours : cartes dont les titres commencent par le même nom (« Oni Chichi Vol 1 », « Oni Chichi ตอนที่ 1 »…)
                var cItems = cd.EnumerateArray().Select(e => (T: e.GetProperty("t").GetString() ?? "", U: e.GetProperty("u").GetString() ?? "")).ToList();
                string baseName = CleanTitle(title, pageUrl).ToLowerInvariant();
                var picked = new List<EpisodeItem>();
                foreach (var g in cItems.GroupBy(c => LoosePattern(c.U)))
                {
                    var same = g.Where(c => baseName.Length >= 4 && c.T.ToLowerInvariant().StartsWith(baseName)).ToList();
                    if (same.Count < 2 || same.Count <= picked.Count) continue;
                    int k = 0;
                    picked = same.Select(c =>
                    {
                        k++;
                        var m = Regex.Match(c.T.Substring(Math.Min(baseName.Length, c.T.Length)), @"(\d{1,4})");
                        return new EpisodeItem { Number = m.Success ? double.Parse(m.Groups[1].Value) : k, Title = c.T, Url = c.U };
                    }).ToList();
                }
                if (picked.Count >= 2) { best = picked; need = 1; }
            }
            if (best.Select(x => x.Number).Distinct().Count() < need && !(best.Count >= 2 && best.All(x => Stem(x.Url) == Stem(best[0].Url)) && Stem(best[0].Url).Length > 2)) return (title, new());
            // même épisode en plusieurs versions (Sub-Eng, sous-titres thaï, VF/VOSTFR…) : une liste par version
            foreach (var i in best) if (string.IsNullOrEmpty(i.Group)) i.Group = LangTag(i.Title);
            var list = best.GroupBy(i => (i.Number, i.Group)).Select(g => g.First()).OrderBy(i => i.Group).ThenBy(i => i.Number).ToList();
            if (list.Select(x => x.Group).Distinct().Count() < 2) foreach (var i in list) i.Group = "";
            foreach (var i in list)
            {
                i.Series = series;
                // « EP 2 EPISODE 2 Master Piece 1 Coming soon » → « Master Piece 1 »
                string t = Regex.Replace(i.Title, @"\b(coming soon|bientôt|prochainement|new|nouveau)\b", " ", RegexOptions.IgnoreCase);
                t = Regex.Replace(t, @"^\s*((ep|épisode|episode|ép)\.?\s*\d+(?:[.,]\d)?[\s:\-–|]*)+", "", RegexOptions.IgnoreCase).Trim();
                if (t.Length >= 3) i.Title = Regex.Replace(t, @"\s+", " ");
                if (string.IsNullOrWhiteSpace(i.Title) || i.Title.Length < 3) i.Title = $"Épisode {i.Number:g}";
            }
            return (series, list);
        }
        catch { return ("", new()); }
    }

    internal static bool SameUrl(string a, string b) => string.Equals(a.TrimEnd('/').Split('#')[0], b.TrimEnd('/').Split('#')[0], StringComparison.OrdinalIgnoreCase);

    /// <summary>Dernier segment de l'adresse sans numéro ni extension : « imaria-2 » → « imaria ».</summary>
    internal static string SiteRoot(string host)
    {
        var p = host.ToLowerInvariant().Replace("www.", "").Split('.');
        return p.Length >= 2 ? p[^2] + "." + p[^1] : host.ToLowerInvariant();
    }

    private static string Stem(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "";
        string last = u.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault() ?? "";
        last = Regex.Replace(last, @"\.(html?|php)$", "", RegexOptions.IgnoreCase);
        last = Regex.Replace(last, @"[-_]*(episode|ep|e)?[-_]*\d+$", "", RegexOptions.IgnoreCase);
        return last.ToLowerInvariant();
    }

    /// <summary>Adresse « modèle » où chiffres ET identifiants aléatoires (sOMo4KewLn) sont remplacés.</summary>
    private static string LangTag(string title)
    {
        string t = title ?? "";
        if (Regex.IsMatch(t, @"ซับไทย|พากย์ไทย|\bthai\b|sub[\s-]?th\b", RegexOptions.IgnoreCase)) return "Thaï";
        if (Regex.IsMatch(t, @"remove ?censored|uncensored", RegexOptions.IgnoreCase)) return "Non censuré";
        if (Regex.IsMatch(t, @"sub[\s-]?eng|\beng(lish)?\b|vostA", RegexOptions.IgnoreCase)) return "Sub-Eng";
        if (Regex.IsMatch(t, @"\bvostfr\b", RegexOptions.IgnoreCase)) return "VOSTFR";
        if (Regex.IsMatch(t, @"\bvf\b", RegexOptions.IgnoreCase)) return "VF";
        return "";
    }

    private static string LoosePattern(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
        var segs = u.AbsolutePath.Split('/').Select(g => (Regex.IsMatch(g, @"^(?=.*\d)(?=.*[A-Za-z])[A-Za-z0-9_-]{6,}$") || Regex.IsMatch(g, @"^(?=.*[A-Z])(?=.*[a-z])[A-Za-z0-9_-]{8,}$")) ? "*" : Regex.Replace(g, @"\d+", "#"));
        return u.Host + string.Join("/", segs);
    }

    private static string Pattern(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
        return u.Host + Regex.Replace(u.AbsolutePath, @"\d+", "#");
    }

    public static string CleanTitle(string title, string pageUrl)
    {
        // « Titre - NomDuSite … » : on retire les morceaux qui portent le nom du site
        string label = "";
        try { label = new Uri(pageUrl).Host.Replace("www.", "").Split('.')[0].ToLowerInvariant(); } catch { }
        if (label.Length >= 3 && title != null)
        {
            var parts = Regex.Split(title, @"\s+[|\-–—]\s+").Where(x => !x.ToLowerInvariant().Contains(label)).ToList();
            if (parts.Count > 0) title = string.Join(" - ", parts);
        }
        title = Regex.Replace(title ?? "", @"\s*\b(vol\.?|volume)\s*\d+.*$", "", RegexOptions.IgnoreCase);
        title = Regex.Replace(title, @"\s*[\[(]?\b(sub[\s-]?(eng|thai|fr|esp)|raw|remove ?censored|uncensored)\b[\])]?", "", RegexOptions.IgnoreCase).Trim();
        string t = Regex.Replace(title ?? "", @"\s*[|\-–—:]\s*(regarder|voir|streaming|vostfr|vf|anime|en ligne|watch|online|episode|épisode|oav|ova|ona)\b.*$", "", RegexOptions.IgnoreCase).Trim();
        t = Regex.Replace(t, @"^\s*(watch|regarder|voir)\s+", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+(on|sur|in)\s+[\w\-]+\.(moe|tv|com|net|org|ws|lol|to|cc|io|me|fr|si)\b.*$", "", RegexOptions.IgnoreCase).Trim();
        t = Regex.Replace(t, @"\b(saison|season)\s*\d+\b", m => m.Value, RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s*[\-–—]?\s*\b(épisode|episode|ep|oav|ova|ona)\s*\d+.*$", "", RegexOptions.IgnoreCase).Trim();
        t = Regex.Replace(t, @"[\s\-–(\[]*(vostfr|vf|vosta|multi)[\s)\]]*$", "", RegexOptions.IgnoreCase).Trim();
        t = Regex.Replace(t, @"[\s,;:|\-–—]+$", "").Trim();
        // page d'une seule vidéo « nom-3 » : le « 3 » final est le numéro, pas le nom de la série
        var tail = Regex.Match(pageUrl ?? "", @"[-_](\d{1,3})/?(?:[?#].*)?$");
        if (tail.Success) t = Regex.Replace(t, @"\s+0*" + tail.Groups[1].Value + @"$", "").Trim();
        if (t.Length < 2 || t.Length > 80) t = UrlTools.GuessSeries(pageUrl);
        return EnsureSeason(UrlTools.Sanitize(t), pageUrl, title);
    }
}
