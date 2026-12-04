using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace EpisodeSearchVideo.Services;

/// <summary>Bloqueur de pubs : domaines publicitaires, pop-ups, redirections forcées et calques invisibles « piège à clic ».</summary>
public sealed class AdBlocker
{
    public const string UpdateUrl = "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts";
    private HashSet<string> _domains = new(StringComparer.OrdinalIgnoreCase);
    private int _blocked;
    public int Blocked => _blocked;
    public int DomainCount => _domains.Count;
    private static string ListFile => Path.Combine(AppPaths.Data, "blocklist.txt");

    private static readonly string[] Builtin =
    {
        "doubleclick.net","googlesyndication.com","googleadservices.com","adservice.google.com","googletagservices.com","google-analytics.com","googletagmanager.com",
        "adnxs.com","criteo.com","criteo.net","taboola.com","outbrain.com","scorecardresearch.com","hotjar.com","quantserve.com","amazon-adsystem.com","adsrvr.org",
        "popads.net","popcash.net","propellerads.com","propellerclick.com","adsterra.com","adsterratools.com","exoclick.com","exosrv.com","juicyads.com","trafficjunky.net",
        "onclickads.net","onclkds.com","clickadu.com","hilltopads.net","hilltopads.com","adcash.com","a-ads.com","admaven.com","ad-maven.com","monetag.com","mnaspm.com",
        "richpush.co","pushground.com","pushame.com","evadav.com","galaksion.com","clickaine.com","adspyglass.com","yllix.com","bidvertiser.com","revcontent.com","mgid.com",
        "zeropark.com","trafficstars.com","tsyndicate.com","plugrush.com","ero-advertising.com","adxxx.com","crazyegg.com","inpage-push.com","notix.io","pushwhy.com",
        "whos.amung.us","histats.com","statcounter.com","yandex.ru/metrika","mc.yandex.ru","an.yandex.ru","adskeeper.com","adskeeper.co.uk","bebi.com","acint.net",
        "realsrv.com","magsrv.com","syndication.realsrv.com","dtscout.com","dtscdn.com","lijit.com","sovrn.com","pubmatic.com","rubiconproject.com","openx.net","casalemedia.com",
        "smartadserver.com","teads.tv","yieldmo.com","33across.com","sharethrough.com","media.net","adform.net","adroll.com","bidswitch.net","contextweb.com","spotxchange.com",
        "imasdk.googleapis.com","vidoomy.com","aniview.com","connatix.com","primis.tech","springserve.com","jads.co","jsdelivr.net/npm/disable-devtool",
        "highperformanceformat.com","profitablegatecpm.com","displayvertising.com","effectiveratecpm.com","highcpmgate.com","toprevenuegate.com","wbilvnmool.com"
    };

    public AdBlocker() { Load(); }

    public void Load()
    {
        var set = new HashSet<string>(Builtin.Where(d => !d.Contains('/')), StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(ListFile))
                foreach (var d in File.ReadLines(ListFile)) if (d.Length > 3) set.Add(d.Trim());
        }
        catch { }
        _domains = set;
    }

    /// <summary>Jamais bloqués : les briques des lecteurs vidéo (sans elles, la vidéo ne démarre pas du tout).</summary>
    private static readonly string[] PlayerAllow =
    {
        "jwplayer.com", "jwpsrv.com", "jwpcdn.com", "jwplatform.com", "jwpltx.com",
        "zencdn.net", "plyr.io", "fluidplayer.com", "flowplayer.com", "flowplayer.org", "dplayer.js.org",
        "jsdelivr.net", "cdnjs.cloudflare.com", "unpkg.com", "bitmovin.com", "theoplayer.com", "videojs.com",
        "googlevideo.com", "ytimg.com", "akamaihd.net", "akamaized.net", "cloudfront.net", "b-cdn.net", "bunnycdn.com"
    };

    public bool IsBlocked(string host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        string h = host.ToLowerInvariant();
        foreach (var a in PlayerAllow) if (h == a || h.EndsWith("." + a)) return false;
        while (true)
        {
            if (_domains.Contains(h)) return true;
            int dot = h.IndexOf('.');
            if (dot < 0 || h.IndexOf('.', dot + 1) < 0) return false;
            h = h[(dot + 1)..];
        }
    }

    /// <summary>Télécharge la grande liste publique (≈ 100 000 domaines publicitaires et pisteurs).</summary>
    public async Task<int> UpdateAsync(CancellationToken token)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        string text = await http.GetStringAsync(UpdateUrl, token);
        var list = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            string l = raw.Trim();
            if (!l.StartsWith("0.0.0.0 ")) continue;
            string d = l[8..].Split('#')[0].Trim();
            if (d.Length > 3 && d != "0.0.0.0") list.Add(d);
        }
        Directory.CreateDirectory(AppPaths.Data);
        await File.WriteAllLinesAsync(ListFile, list, token);
        Load();
        return list.Count;
    }

    // Masque les emplacements pub courants et retire les calques transparents qui détournent les clics
    public const string CosmeticJs = @"(function(){try{if(window.top!==window)return;
var css='ins.adsbygoogle,[id^=""google_ads""],[id*=""_ad_""],[class*=""ad-banner""],[class*=""adsbox""],[class*=""ads-container""],[class^=""ad_""],iframe[src*=""ads""],iframe[src*=""doubleclick""],.ad,.ads,.advert,.advertisement,.sponsored{display:none!important}';
var st=document.createElement('style');st.textContent=css;(document.head||document.documentElement).appendChild(st);
function sweep(){var vw=innerWidth,vh=innerHeight;document.querySelectorAll('body *').forEach(function(el){var s=getComputedStyle(el);
if((s.position==='fixed'||s.position==='absolute')&&parseInt(s.zIndex||0)>999){var r=el.getBoundingClientRect();
if(r.width>vw*0.6&&r.height>vh*0.6&&!el.querySelector('video,iframe')&&(el.innerText||'').trim().length<3&&(parseFloat(s.opacity)<0.1||s.backgroundColor==='rgba(0, 0, 0, 0)')){el.remove();}}});}
setInterval(sweep,1500);document.addEventListener('DOMContentLoaded',sweep);
}catch(e){}})();";

    public void Attach(CoreWebView2 core, CoreWebView2Environment env)
    {
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            try
            {
                if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u) && IsBlocked(u.Host))
                {
                    e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
                    Interlocked.Increment(ref _blocked);
                }
            }
            catch { }
        };
        // redirection automatique (sans clic) vers un domaine publicitaire : annulée
        core.NavigationStarting += (_, e) =>
        {
            try
            {
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && IsBlocked(u.Host)) { e.Cancel = true; Interlocked.Increment(ref _blocked); }
            }
            catch { }
        };
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(CosmeticJs);
    }
}
