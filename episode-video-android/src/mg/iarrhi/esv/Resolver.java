package mg.iarrhi.esv;

import android.annotation.SuppressLint;
import android.content.Context;
import android.graphics.Bitmap;
import android.os.Message;
import android.os.SystemClock;
import android.view.InputDevice;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.webkit.CookieManager;
import android.webkit.JavascriptInterface;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.FrameLayout;

import org.json.JSONObject;

import java.io.ByteArrayInputStream;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.BlockingQueue;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

/**
 * Fenêtres de travail cachées (sous le navigateur) : chacune ouvre un épisode, lance le lecteur
 * par de vrais touchers, passe les pubs (Skip / croix), suit la 2e fenêtre et capte la vraie vidéo.
 */
public final class Resolver {
    public interface Status { void on(String s); }

    private static Resolver instance;
    public static Resolver get() { return instance; }

    private final FrameLayout host;
    /** Lecteur qui vient de marcher sur un site : les autres épisodes en cours y passent tout de suite. */
    private static final java.util.concurrent.ConcurrentHashMap<String, Integer> GOOD = new java.util.concurrent.ConcurrentHashMap<>();
    private final BlockingQueue<Worker> free;
    private final List<Worker> all = new ArrayList<>();

    /** Script injecté dans chaque page et iframe des fenêtres de travail (avant les scripts du site). */
    private static String frameScript() {
        return "<script>" + Esv.asset("VisibleJs.js") + "(function(){var n=0;setInterval(function(){try{n++;"
                + "document.querySelectorAll('video,audio').forEach(function(v){v.muted=true;v.volume=0;});"
                + Esv.asset("AutoPlayJs.js")
                + "var r=" + Esv.asset("SkipRectJs.js") + ";if(r&&window.ESVB&&window.top!==window)ESVB.skip(r,innerWidth,innerHeight);"
                + "}catch(e){}},1500);})();</script>";
    }

    final class Worker {
        WebView view;
        final Media.Sniffer sniff = new Media.Sniffer();
        volatile String allowedRoot = "";
        final List<WebView> popups = new ArrayList<>();
        volatile String frameSkip = "";
        volatile long frameSkipAt;

        @JavascriptInterface public void skip(String rect, int iw, int ih) {
            if (frameSkip.isEmpty()) Esv.log("RESOLVE", "Skip vu dans l'iframe du lecteur : " + rect);
            frameSkip = rect + "|" + iw + "|" + ih;
            frameSkipAt = SystemClock.uptimeMillis();
        }
    }

    private Resolver(FrameLayout host, int count) {
        this.host = host;
        free = new ArrayBlockingQueue<>(count);
        for (int i = 0; i < count; i++) { Worker w = create(host.getContext()); all.add(w); free.add(w); }
    }

    public static void init(FrameLayout host, int count) {
        if (instance == null || instance.host != host) instance = new Resolver(host, count);
    }

    /** L'appli se ferme : les fenêtres de travail disparaissent avec elle. */
    public static void release(FrameLayout host) {
        if (instance != null && instance.host == host) {
            for (Worker w : instance.all) try { w.view.destroy(); } catch (Throwable ignored) {}
            instance = null;
        }
    }

    @SuppressLint({"SetJavaScriptEnabled", "AddJavascriptInterface"})
    private WebView configure(Context c, Worker w) {
        WebView v = new WebView(c);
        WebSettings s = v.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setMediaPlaybackRequiresUserGesture(false);
        s.setSupportMultipleWindows(true);
        s.setJavaScriptCanOpenWindowsAutomatically(true);
        s.setMixedContentMode(WebSettings.MIXED_CONTENT_ALWAYS_ALLOW);
        s.setLoadWithOverviewMode(true);
        s.setUseWideViewPort(true);
        CookieManager.getInstance().setAcceptThirdPartyCookies(v, true);
        v.addJavascriptInterface(w, "ESVB");
        host.addView(v, 0, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        return v;
    }

    private Worker create(Context c) {
        Worker w = new Worker();
        w.view = configure(c, w);
        w.view.setWebViewClient(new WorkerClient(w, false));
        w.view.setWebChromeClient(new WebChromeClient() {
            @Override public boolean onCreateWindow(WebView view, boolean isDialog, boolean gesture, Message msg) {
                // fenêtre ouverte par la page : pub… ou la 2e fenêtre qui contient la vraie vidéo
                WebView sink = configure(view.getContext(), w);
                sink.setWebViewClient(new WorkerClient(w, true));
                synchronized (w.popups) {
                    w.popups.add(sink);
                    if (w.popups.size() > 4) { WebView old = w.popups.remove(0); destroy(old); }
                }
                ((WebView.WebViewTransport) msg.obj).setWebView(sink);
                msg.sendToTarget();
                return true;
            }
        });
        return w;
    }

    private void destroy(WebView v) {
        try { host.removeView(v); v.stopLoading(); v.destroy(); } catch (Throwable ignored) {}
    }

    private final class WorkerClient extends WebViewClient {
        final Worker w; final boolean popup; boolean first = true;
        WorkerClient(Worker w, boolean popup) { this.w = w; this.popup = popup; }

        @Override public void onPageStarted(WebView view, String url, Bitmap favicon) {
            if (popup && first && url != null && url.startsWith("http")) {
                first = false;
                if (w.allowedRoot.length() > 0 && Esv.root(url).equals(w.allowedRoot)) {
                    // même site : c'est la page de la vidéo → on y va directement (comme un humain qui passe à la 2e fenêtre)
                    Esv.log("RESOLVE", "2e fenêtre du même site → ouverte à la place de la page : " + url);
                    w.view.loadUrl(url);
                    Esv.UI.post(() -> { synchronized (w.popups) { w.popups.remove(view); } destroy(view); });
                } else Esv.log("RESOLVE", "fenêtre ouverte en arrière-plan : " + url);
            }
        }

        @Override public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest r) {
            if (popup || !r.isForMainFrame()) return false;
            String u = r.getUrl().toString();
            // une pub qui tente d'emmener la page ailleurs : refusé
            return w.allowedRoot.length() > 0 && u.startsWith("http") && !Esv.root(u).equals(w.allowedRoot);
        }

        @Override public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest r) {
            String u = r.getUrl().toString();
            if (AdBlock.blocked(u)) { AdBlock.blockedCount++; return new WebResourceResponse("text/plain", "utf-8", new ByteArrayInputStream(new byte[0])); }
            w.sniff.see(u, r.getRequestHeaders() != null ? r.getRequestHeaders().get("Referer") : "");
            // fenêtre cachée : ni images ni polices (réseau lent) — la vidéo n'en a pas besoin
            String lp = u.toLowerCase(Locale.ROOT).split("[?#]")[0];
            if (lp.matches(".*\\.(jpe?g|png|gif|webp|avif|svg|ico|woff2?|ttf|otf|eot)$")) return new WebResourceResponse("image/gif", null, new ByteArrayInputStream(new byte[0]));
            if (!"GET".equalsIgnoreCase(r.getMethod()) || !u.startsWith("http")) return null;
            return inject(r, u);
        }
    }

    /** Page HTML (page ou iframe) : on la charge soi-même pour y glisser le script avant ceux du site. */
    private WebResourceResponse inject(WebResourceRequest r, String u) {
        Map<String, String> rh = r.getRequestHeaders();
        String accept = rh == null ? null : rh.get("Accept");
        String p = r.getUrl().getPath() == null ? "" : r.getUrl().getPath().toLowerCase(Locale.ROOT);
        String ext = p.contains(".") && p.lastIndexOf('.') > p.lastIndexOf('/') ? p.substring(p.lastIndexOf('.')) : "";
        boolean doc = r.isForMainFrame() || accept != null && accept.contains("text/html")
                || accept == null && (ext.isEmpty() || ext.matches("\\.(html?|php|aspx?)"));
        if (!doc || accept != null && !accept.contains("text/html") || p.contains("/api/") || ext.equals(".json")) return null;
        HttpURLConnection c = null;
        try {
            c = (HttpURLConnection) new java.net.URL(u).openConnection();
            c.setConnectTimeout(15000); c.setReadTimeout(20000);
            if (rh != null) for (Map.Entry<String, String> e : rh.entrySet()) c.setRequestProperty(e.getKey(), e.getValue());
            String ck = CookieManager.getInstance().getCookie(u);
            if (ck != null) c.setRequestProperty("Cookie", ck);
            c.setRequestProperty("Accept-Encoding", "identity");
            int code = c.getResponseCode();
            if (!c.getURL().toString().equals(u) || code >= 300 && code < 400) { c.disconnect(); return null; }
            Map<String, List<String>> hf = c.getHeaderFields();
            List<String> sc = hf.get("Set-Cookie");
            if (sc != null) for (String s : sc) CookieManager.getInstance().setCookie(u, s);
            String ct = c.getContentType() == null ? "" : c.getContentType().toLowerCase(Locale.ROOT);
            InputStream in = code >= 400 ? c.getErrorStream() : c.getInputStream();
            byte[] body = in == null ? new byte[0] : Esv.readAll(in, 6 << 20);
            String charset = "utf-8";
            int ci = ct.indexOf("charset=");
            if (ci >= 0) charset = ct.substring(ci + 8).split(";")[0].trim();
            if (ct.startsWith("text/html")) {
                String html = new String(body, charset);
                String scr = frameScript();
                int hi = html.toLowerCase(Locale.ROOT).indexOf("<head");
                int end = hi >= 0 ? html.indexOf('>', hi) : -1;
                html = end > 0 ? html.substring(0, end + 1) + scr + html.substring(end + 1) : scr + html;
                body = html.getBytes(charset);
                Esv.log("PAGE", (r.isForMainFrame() ? "page" : "iframe") + " préparée : " + u);
            }
            Map<String, String> out = new HashMap<>();
            for (Map.Entry<String, List<String>> e : hf.entrySet()) {
                String k = e.getKey();
                if (k == null || e.getValue().isEmpty()) continue;
                String kl = k.toLowerCase(Locale.ROOT);
                if (kl.startsWith("content-security-policy") || kl.equals("x-frame-options") || kl.equals("content-length") || kl.equals("content-encoding")
                        || kl.equals("transfer-encoding") || kl.equals("set-cookie") || kl.equals("content-type")) continue;
                out.put(k, e.getValue().get(0));
            }
            String mime = ct.isEmpty() ? "text/html" : ct.split(";")[0].trim();
            String reason = c.getResponseMessage() == null || c.getResponseMessage().isEmpty() ? "OK" : c.getResponseMessage();
            return new WebResourceResponse(mime, charset, code, reason, out, new ByteArrayInputStream(body));
        } catch (Exception e) {
            return null;
        } finally { if (c != null) try { c.disconnect(); } catch (Exception ignored) {} }
    }

    // ───── outils (appelés depuis un fil de travail) ─────

    private String js(WebView v, String code) {
        final String[] res = {""};
        CountDownLatch l = new CountDownLatch(1);
        Esv.UI.post(() -> {
            try { v.evaluateJavascript(code, x -> { res[0] = x; l.countDown(); }); } catch (Throwable t) { l.countDown(); }
        });
        try { l.await(10, TimeUnit.SECONDS); } catch (InterruptedException ignored) {}
        return Esv.unq(res[0]);
    }

    /** Vrai toucher (isTrusted) aux coordonnées de la page (pixels CSS). */
    private void tap(WebView v, double cssX, double cssY) {
        String iw = js(v, "window.innerWidth");
        double f = 1;
        try { double w = Double.parseDouble(iw); if (w > 0) f = v.getWidth() / w; } catch (Exception ignored) {}
        final float x = (float) (cssX * f), y = (float) (cssY * f);
        Esv.UI.post(() -> {
            long t = SystemClock.uptimeMillis();
            MotionEvent d = MotionEvent.obtain(t, t, MotionEvent.ACTION_DOWN, x, y, 0);
            d.setSource(InputDevice.SOURCE_TOUCHSCREEN);
            v.dispatchTouchEvent(d); d.recycle();
            MotionEvent u = MotionEvent.obtain(t, t + 70, MotionEvent.ACTION_UP, x, y, 0);
            u.setSource(InputDevice.SOURCE_TOUCHSCREEN);
            v.dispatchTouchEvent(u); u.recycle();
        });
        Esv.sleep(150);
    }

    private boolean tapRect(WebView v, String rectJson) {
        try {
            JSONObject o = new JSONObject(rectJson);
            String at = js(v, "(function(){var e=document.elementFromPoint(" + o.getDouble("x") + "," + o.getDouble("y") + ");return e?(e.tagName+'#'+(e.id||'')+'.'+(e.className||'')).slice(0,60):'rien';})()");
            Esv.log("TOUCHER", (int) o.getDouble("x") + "," + (int) o.getDouble("y") + " → " + at);
            tap(v, o.getDouble("x"), o.getDouble("y"));
            return true;
        } catch (Exception e) { return false; }
    }

    private static final String PLAYER_BOX = "(function(){var best=null,a=0;document.querySelectorAll('iframe,video').forEach(function(e){var r=e.getBoundingClientRect();var s=r.width*r.height;if(s>a&&r.width>120&&r.height>80){a=s;best=e;}});"
            + "if(!best)return '';best.scrollIntoView({block:'center'});var r=best.getBoundingClientRect();return JSON.stringify({x:r.left+r.width/2,y:r.top+r.height/2,l:r.left,t:r.top,w:r.width,h:r.height});})()";

    private static String epRect(String clickRef) {
        String[] p = clickRef.split(":");
        return "(function(){var g=(window.__esvEp||[])[" + Integer.parseInt(p[0]) + "];if(!g||!g[" + Integer.parseInt(p[1]) + "])return '';var el=g[" + Integer.parseInt(p[1])
                + "];el.scrollIntoView({block:'center'});var r=el.getBoundingClientRect();return JSON.stringify({x:r.left+r.width/2,y:r.top+r.height/2});})()";
    }

    /** Ouvre l'épisode et renvoie les vidéos vues (vide si rien). Bloquant : à appeler hors du fil d'affichage. */
    public List<Media> resolve(String url, String clickRef, int startServer, int[] serverOut, Status status) throws InterruptedException {
        Worker w0 = free.poll();
        if (w0 == null) {
            if (status != null) status.on("En attente : " + all.size() + " épisodes sont déjà en recherche…");
            w0 = free.take();
        }
        final Worker w = w0;
        if (status != null) status.on("Ouverture de la page…");
        WebView v = w.view;
        try {
            w.sniff.reset(url);
            w.allowedRoot = Esv.root(url);
            w.frameSkip = "";
            Esv.UI.post(() -> v.loadUrl(url));
            // réseau lent : on attend que la page soit chargée (60 s au plus) avant de compter
            Esv.sleep(1500);
            for (int t = 0; t < 40 && !js(v, "document.readyState").equals("complete"); t++) {
                if (status != null && t % 3 == 0) status.on("Chargement de la page… " + (t * 1.5 > 0 ? (int) (t * 1.5) + " s" : ""));
                Esv.sleep(1500);
            }
            if (clickRef.length() > 0) {
                // épisode sans lien : on retrouve le bouton « Épisode N » et on le touche
                boolean clicked = false;
                for (int t = 0; t < 12 && !clicked; t++) {
                    Esv.sleep(1500);
                    js(v, Esv.asset("SeriesJs.js"));
                    String rect = js(v, epRect(clickRef));
                    if (rect.length() < 5) continue;
                    String before = js(v, Esv.asset("FramesSigJs.js"));
                    w.sniff.reset(url);
                    tapRect(v, rect);
                    for (int k = 0; k < 3; k++) {
                        Esv.sleep(1500);
                        if (!js(v, Esv.asset("FramesSigJs.js")).equals(before)) { Esv.log("RESOLVE", "épisode " + clickRef + " : lecteur changé (essai " + (k + 1) + ")"); break; }
                        w.sniff.reset(url);
                        rect = js(v, epRect(clickRef));
                        if (rect.length() > 5) tapRect(v, rect);
                    }
                    clicked = true;
                }
                if (!clicked) return new ArrayList<>();
            }
            long start = SystemClock.uptimeMillis(), serverStart = start;
            double minSec = Math.max(45, Esv.minSeconds(url, 45));
            int round = 0, server = 0, serverRounds = 0, tried = 1, closes = 0;
            Long firstFound = null, lastSkip = null;
            String serverName = "";
            Esv.sleep(2500);
            int serverCount = countServers(v);
            Integer known = GOOD.get(Esv.root(url));
            if (known != null) startServer = known;
            if (serverCount > 1) { server = Math.max(0, startServer) % serverCount; w.sniff.reset(url); serverName = clickServer(v, w, url, server, serverCount); serverStart = SystemClock.uptimeMillis(); }
            // 25 s par lecteur (+15 s si une pub vient d'être passée), tous les lecteurs essayés
            long limit = Math.max(120_000, Math.max(1, serverCount) * 40_000L);
            while (SystemClock.uptimeMillis() - start < limit) {
                round++; serverRounds++;
                long el = (SystemClock.uptimeMillis() - start) / 1000;
                if (status != null) status.on("Recherche de la vidéo • lecteur " + (server + 1) + "/" + Math.max(serverCount, 1) + (serverName.isEmpty() ? "" : " « " + serverName + " »") + " • " + (SystemClock.uptimeMillis() - serverStart) / 1000 + " s");
                Esv.sleep(2000);
                // pub avant la vidéo : vrai toucher sur « Skip » (page ou iframe), ou sur la croix
                String sk = js(v, Esv.asset("SkipRectJs.js"));
                boolean isClose = sk.contains("\"k\"");
                if (isClose && closes >= 4) sk = "";
                if (sk.length() < 6 && w.frameSkip.length() > 0 && SystemClock.uptimeMillis() - w.frameSkipAt < 4000) sk = frameToPage(v, w);
                if (sk.length() > 6 && tapRect(v, sk)) {
                    if (sk.contains("\"k\"")) { closes++; Esv.log("RESOLVE", url + " : pub fermée (croix " + closes + ")"); }
                    else { lastSkip = SystemClock.uptimeMillis(); firstFound = null; w.frameSkip = ""; Esv.log("RESOLVE", url + " : pub passée (Skip)"); }
                }
                js(v, Esv.asset("AutoPlayJs.js"));
                List<Media> found = w.sniff.snapshot();
                for (Media m : found) if (!m.checked) m.check();
                if (found.isEmpty() && serverCount <= 1 && el > 60) { Esv.log("RESOLVE", url + " : aucune vidéo après 50 s, un seul lecteur"); break; }
                boolean good = false;
                for (Media m : found) {
                    if (Media.AD_URLS.contains(m.url)) continue;
                    if (m.kind.equals("hls") && m.seconds >= minSec || m.kind.equals("dash") || m.kind.equals("mp4") && (m.seconds >= minSec || m.seconds <= 0 && m.size > 5_000_000) || Esv.sameRecipeHost(url, m.url)) good = true;
                }
                if (good) {
                    if (serverCount > 1) GOOD.put(Esv.root(url), server);
                    if (firstFound == null) firstFound = SystemClock.uptimeMillis();
                    long now = SystemClock.uptimeMillis();
                    long wait = lastSkip != null ? Math.max(3000, 14000 - (now - lastSkip)) : 3000;
                    if (now - firstFound >= wait && (lastSkip == null || now - lastSkip >= 12000)) break;
                    continue;
                }
                // rien de valable après 25 s sur ce lecteur (40 s si une pub vient d'être passée) : lecteur suivant
                long onServer = SystemClock.uptimeMillis() - serverStart;
                // un autre épisode vient de trouver la vidéo sur un autre lecteur : on y va directement
                Integer g = GOOD.get(Esv.root(url));
                if (g != null && g != server && serverCount > 1 && g < serverCount && onServer > 6000) {
                    server = g; tried++;
                    Esv.log("RESOLVE", url + " : lecteur " + (g + 1) + " a marché pour un autre épisode → on y passe");
                    serverName = clickServer(v, w, url, server, serverCount);
                    serverStart = SystemClock.uptimeMillis(); lastSkip = null; firstFound = null; serverRounds = 0;
                    continue;
                }
                boolean skippedHere = lastSkip != null && lastSkip > serverStart;
                if (onServer > (skippedHere ? 40_000 : 25_000)) {
                    if (serverCount <= 1) serverCount = countServers(v);
                    if (serverCount <= 1 || tried >= serverCount) { if (el > 60) break; serverStart = SystemClock.uptimeMillis(); serverRounds = 0; continue; }
                    server = (server + 1) % serverCount; tried++;
                    Esv.log("RESOLVE", url + " : rien sur ce lecteur après " + onServer / 1000 + " s → lecteur suivant");
                    serverName = clickServer(v, w, url, server, serverCount);
                    serverStart = SystemClock.uptimeMillis();
                    lastSkip = null; firstFound = null;
                    serverRounds = 0;
                    continue;
                }
                // vrai toucher sur le lecteur tant que rien ne joue
                if (serverRounds == 1 || serverRounds % 3 == 0) {
                    String box = js(v, PLAYER_BOX);
                    tapRect(v, box);
                } else if (serverRounds % 3 == 2 && lastSkip == null) {
                    // pub en cours dans le lecteur : « Skip » est souvent dans un coin (haut ou bas, à droite)
                    try {
                        JSONObject b = new JSONObject(js(v, PLAYER_BOX));
                        double l = b.getDouble("l"), t0 = b.getDouble("t"), bw = b.getDouble("w"), bh = b.getDouble("h");
                        double[][] corners = {{l + bw - 45, t0 + 30}, {l + bw - 60, t0 + bh - 45}};
                        double[] c = corners[(serverRounds / 3) % 2];
                        Esv.log("TOUCHER", "coin du lecteur (Skip ?)");
                        tap(v, c[0], c[1]);
                    } catch (Exception ignored) {}
                }
            }
            Esv.log("RESOLVE", url + " " + clickRef + " : fin, lecteur " + (server + 1) + "/" + Math.max(serverCount, 1) + " « " + serverName + " », " + w.sniff.snapshot().size() + " flux vus");
            if (serverOut != null && serverOut.length > 0) serverOut[0] = server;
            return w.sniff.snapshot();
        } finally {
            w.allowedRoot = "";
            Esv.UI.post(() -> {
                synchronized (w.popups) { for (WebView p : w.popups) destroy(p); w.popups.clear(); }
                v.loadUrl("about:blank");
                free.offer(w);
            });
        }
    }

    /** « Skip » vu dans l'iframe du lecteur → coordonnées dans la page. */
    private String frameToPage(WebView v, Worker w) {
        try {
            String[] p = w.frameSkip.split("\\|");
            JSONObject r = new JSONObject(p[0]);
            double iw = Double.parseDouble(p[1]), ih = Double.parseDouble(p[2]);
            JSONObject b = new JSONObject(js(v, PLAYER_BOX));
            double sx = iw > 0 ? b.getDouble("w") / iw : 1, sy = ih > 0 ? b.getDouble("h") / ih : 1;
            JSONObject o = new JSONObject();
            o.put("x", b.getDouble("l") + r.getDouble("x") * sx);
            o.put("y", b.getDouble("t") + r.getDouble("y") * sy);
            if (r.has("k")) o.put("k", "x");
            return o.toString();
        } catch (Exception e) { return ""; }
    }

    private int countServers(WebView v) {
        try { return new JSONObject(js(v, Esv.asset("ServerTabsJs.js") + "(-1)")).optInt("count", 0); } catch (Exception e) { return 0; }
    }

    private String clickServer(WebView v, Worker w, String url, int idx, int count) {
        String before = js(v, Esv.asset("FramesSigJs.js"));
        String rect = js(v, Esv.asset("ServerTabsJs.js") + "(" + idx + ")");
        tapRect(v, rect);
        String name = "";
        try { name = new JSONObject(rect).optString("name", ""); } catch (Exception ignored) {}
        Esv.log("RESOLVE", url + " : lecteur " + (idx + 1) + "/" + count + " « " + name + " »");
        Esv.sleep(1500);
        if (js(v, Esv.asset("FramesSigJs.js")).equals(before)) { w.sniff.reset(url); tapRect(v, js(v, Esv.asset("ServerTabsJs.js") + "(" + idx + ")")); }
        return name;
    }
}
