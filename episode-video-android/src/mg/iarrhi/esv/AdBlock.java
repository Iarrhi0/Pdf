package mg.iarrhi.esv;

import java.util.Arrays;
import java.util.HashSet;
import java.util.Locale;
import java.util.Set;

/** Bloqueur de pubs léger : régies connues (les lecteurs vidéo ne sont jamais bloqués). */
public final class AdBlock {
    private AdBlock() {}

    public static volatile boolean enabled = true;
    public static int blockedCount;

    private static final Set<String> HOSTS = new HashSet<>(Arrays.asList(
            "doubleclick.net", "googlesyndication.com", "googleadservices.com", "google-analytics.com", "googletagmanager.com",
            "adservice.google.com", "popads.net", "popcash.net", "propellerads.com", "propellerclick.com", "adsterra.com",
            "adsterratech.com", "exoclick.com", "exosrv.com", "juicyads.com", "trafficjunky.com", "trafficjunky.net",
            "hilltopads.net", "hilltopads.com", "clickadu.com", "adcash.com", "a-ads.com", "mgid.com", "taboola.com",
            "outbrain.com", "revcontent.com", "onclickads.net", "onclkds.com", "pushame.com", "richpush.co", "pushnami.com",
            "monetag.com", "galaksion.com", "admaven.com", "ad-maven.com", "realsrv.com", "tsyndicate.com", "magsrv.com",
            "ero-advertising.com", "crakrevenue.com", "adspyglass.com", "bidvertiser.com", "yllix.com", "zeroredirect1.com",
            "dolohen.com", "acint.net", "adskeeper.com", "adnxs.com", "criteo.com", "criteo.net", "amazon-adsystem.com",
            "scorecardresearch.com", "quantserve.com", "hotjar.com", "yandex.ru/ads", "an.yandex.ru", "mc.yandex.ru",
            "pubmatic.com", "rubiconproject.com", "openx.net", "smartadserver.com", "adform.net", "casalemedia.com",
            "inmobi.com", "applovin.com", "unityads.unity3d.com", "vungle.com", "chartboost.com", "ads.yahoo.com",
            "imasdk.googleapis.com", "pagead2.googlesyndication.com", "s.magsrv.com", "a.realsrv.com", "syndication.realsrv.com",
            "pemsrv.com", "trafficstars.com", "tsyndicate.com", "dtscout.com", "adtng.com", "aucdn.net", "cdn.tsyndicate.com"));

    /** Lecteurs vidéo et CDN qui ressemblent à des pubs mais n'en sont pas. */
    private static final String[] ALLOW = {"jwplayer", "jwpsrv", "jwpcdn", "videojs", "plyr", "hlsjs", "cloudflare", "jsdelivr", "googlevideo", "youtube", "ytimg", "gstatic"};

    public static boolean blocked(String url) {
        if (!enabled) return false;
        String h = Esv.host(url);
        if (h.isEmpty()) return false;
        String low = url.toLowerCase(Locale.ROOT);
        for (String a : ALLOW) if (h.contains(a)) return false;
        String x = h;
        while (true) {
            if (HOSTS.contains(x)) return true;
            int i = x.indexOf('.');
            if (i < 0 || x.indexOf('.', i + 1) < 0) break;
            x = x.substring(i + 1);
        }
        return low.contains("/pagead/") || low.contains("/vast.xml") || low.contains("popunder") || low.contains("/ads/vast");
    }
}
