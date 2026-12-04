package mg.iarrhi.esv;

import android.content.Context;
import android.content.SharedPreferences;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;
import android.util.TypedValue;
import android.view.Gravity;
import android.widget.TextView;

import org.json.JSONArray;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** Outils communs : couleurs, réglages, journal, réseau, petites vues. */
public final class Esv {
    private Esv() {}

    public static Context app;
    public static final Handler UI = new Handler(Looper.getMainLooper());
    public static final ExecutorService IO = Executors.newCachedThreadPool();

    // thème sombre (comme la maquette)
    public static final int BG = 0xFF0B1020, CARD = 0xFF151B33, CARD2 = 0xFF1E2645, LINE = 0xFF2A3355;
    public static final int ACCENT = 0xFF4865FF, VIOLET = 0xFF7C4DFF, GREEN = 0xFF22C38E, ORANGE = 0xFFF5A524, RED = 0xFFE5484D;
    public static final int TEXT = 0xFFE8ECF8, SUB = 0xFF8C95B5;

    public static String UA = "";

    public static int dp(float v) {
        return Math.round(TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, v, app.getResources().getDisplayMetrics()));
    }

    public static SharedPreferences prefs() { return app.getSharedPreferences("esv", Context.MODE_PRIVATE); }

    private static final Map<String, String> ASSETS = new HashMap<>();

    public static synchronized String asset(String name) {
        String s = ASSETS.get(name);
        if (s != null) return s;
        try (InputStream in = app.getAssets().open(name)) {
            s = new String(readAll(in, 1 << 20), "UTF-8");
        } catch (Exception e) { s = ""; }
        ASSETS.put(name, s);
        return s;
    }

    public static byte[] readAll(InputStream in, int max) throws java.io.IOException {
        ByteArrayOutputStream bo = new ByteArrayOutputStream();
        byte[] b = new byte[16384];
        int n;
        while ((n = in.read(b)) > 0) { bo.write(b, 0, n); if (bo.size() > max) break; }
        return bo.toByteArray();
    }

    // ───── journal (copiable depuis l'appli) ─────
    private static final Object LOG_GATE = new Object();

    public static File logFile() { File d = app.getExternalFilesDir(null); return new File(d != null ? d : app.getFilesDir(), "journal.txt"); }

    public static void log(String tag, String msg) {
        Log.i("ESV", tag + ": " + msg);
        if (app == null) return;
        synchronized (LOG_GATE) {
            try {
                File f = logFile();
                if (f.length() > 600_000) { File old = new File(f.getParentFile(), "journal-ancien.txt"); old.delete(); f.renameTo(old); }
                try (FileOutputStream o = new FileOutputStream(f, true)) {
                    o.write(("[" + new SimpleDateFormat("HH:mm:ss", Locale.ROOT).format(new Date()) + "] " + tag + ": " + msg + "\n").getBytes("UTF-8"));
                }
            } catch (Exception ignored) {}
        }
    }

    /** Résultat d'evaluateJavascript (JSON) → texte. */
    public static String unq(String r) {
        if (r == null || r.equals("null")) return "";
        try { Object o = new JSONArray("[" + r + "]").get(0); return o instanceof String ? (String) o : String.valueOf(o); }
        catch (Exception e) { return r; }
    }

    public static String sanitize(String s) {
        if (s == null) s = "";
        String t = s.replaceAll("[\\\\/:*?\"<>|\\p{Cntrl}]", " ").replaceAll("\\s+", " ").trim();
        while (t.endsWith(".")) t = t.substring(0, t.length() - 1).trim();
        if (t.length() > 110) t = t.substring(0, 110).trim();
        return t.isEmpty() ? "Vidéo" : t;
    }

    public static String host(String url) {
        try { return new URL(url).getHost().toLowerCase(Locale.ROOT).replace("www.", ""); } catch (Exception e) { return ""; }
    }

    /** « cdn3.site.com » → « site.com ». */
    public static String root(String urlOrHost) {
        String h = urlOrHost.contains("://") ? host(urlOrHost) : urlOrHost.toLowerCase(Locale.ROOT).replace("www.", "");
        String[] p = h.split("\\.");
        return p.length >= 2 ? p[p.length - 2] + "." + p[p.length - 1] : h;
    }

    public static HttpURLConnection open(String url, String referer, String method) throws java.io.IOException {
        HttpURLConnection c = (HttpURLConnection) new URL(url).openConnection();
        c.setConnectTimeout(15000);
        c.setReadTimeout(30000);
        c.setInstanceFollowRedirects(true);
        if (method != null) c.setRequestMethod(method);
        if (UA.length() > 0) c.setRequestProperty("User-Agent", UA);
        if (referer != null && referer.startsWith("http")) {
            c.setRequestProperty("Referer", referer);
            try { URL r = new URL(referer); c.setRequestProperty("Origin", r.getProtocol() + "://" + r.getHost() + (r.getPort() > 0 ? ":" + r.getPort() : "")); } catch (Exception ignored) {}
        }
        try {
            String ck = android.webkit.CookieManager.getInstance().getCookie(url);
            if (ck != null && ck.length() > 0) c.setRequestProperty("Cookie", ck);
        } catch (Throwable ignored) {}
        return c;
    }

    public static String getText(String url, String referer) throws java.io.IOException {
        HttpURLConnection c = open(url, referer, "GET");
        try (InputStream in = c.getInputStream()) { return new String(readAll(in, 8 << 20), "UTF-8"); }
        finally { c.disconnect(); }
    }

    public static String resolve(String base, String rel) {
        try { return new URL(new URL(base), rel.trim()).toString(); } catch (Exception e) { return rel; }
    }

    // ───── recette apprise sur l'épisode lancé à la main : hébergeur de la vraie vidéo + durée ─────
    public static void learn(String pageUrl, Media m) {
        if (!pageUrl.startsWith("http") || !m.checked || m.seconds < 120) return;
        String key = "recette_" + root(pageUrl), val = root(m.url) + "|" + (int) m.seconds;
        if (val.equals(prefs().getString(key, ""))) return;
        prefs().edit().putString(key, val).apply();
        log("RECETTE", root(pageUrl) + " : vraie vidéo chez " + root(m.url) + ", " + (int) m.seconds + " s");
    }

    public static String recipeHost(String pageUrl) {
        String v = prefs().getString("recette_" + root(pageUrl), "");
        return v.contains("|") ? v.substring(0, v.indexOf('|')) : "";
    }

    /** Durée minimale d'un vrai épisode sur ce site (40 % de l'épisode appris, au moins « floor »). */
    public static double minSeconds(String pageUrl, double floor) {
        String v = prefs().getString("recette_" + root(pageUrl), "");
        if (!v.contains("|")) return floor;
        try { return Math.max(floor, Double.parseDouble(v.substring(v.indexOf('|') + 1)) * 0.4); } catch (Exception e) { return floor; }
    }

    public static boolean sameRecipeHost(String pageUrl, String mediaUrl) {
        String h = recipeHost(pageUrl);
        return h.length() > 0 && root(mediaUrl).equals(h);
    }

    // ───── petites vues ─────
    public static GradientDrawable round(int color, float radiusDp, int stroke) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(color);
        g.setCornerRadius(dp(radiusDp));
        if (stroke != 0) g.setStroke(dp(1), stroke);
        return g;
    }

    public static TextView text(Context c, String s, float sp, int color, boolean bold) {
        TextView t = new TextView(c);
        t.setText(s);
        t.setTextSize(sp);
        t.setTextColor(color);
        if (bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        return t;
    }

    /** Gros bouton arrondi facile à toucher. */
    public static TextView button(Context c, String s, int color) {
        TextView t = text(c, s, 15, 0xFFFFFFFF, true);
        t.setGravity(Gravity.CENTER);
        t.setBackground(round(color, 12, 0));
        t.setPadding(dp(14), dp(12), dp(14), dp(12));
        t.setClickable(true);
        return t;
    }

    public static String time(double s) {
        if (s <= 0) return "";
        int t = (int) Math.round(s);
        return t >= 3600 ? String.format(Locale.ROOT, "%d:%02d:%02d", t / 3600, t / 60 % 60, t % 60) : String.format(Locale.ROOT, "%d:%02d", t / 60, t % 60);
    }

    public static String size(long b) {
        if (b <= 0) return "";
        if (b >= 1L << 30) return String.format(Locale.FRANCE, "%.2f Go", b / 1073741824.0);
        if (b >= 1L << 20) return String.format(Locale.FRANCE, "%.0f Mo", b / 1048576.0);
        return String.format(Locale.FRANCE, "%.0f Ko", b / 1024.0);
    }

    public static void sleep(long ms) { try { Thread.sleep(ms); } catch (InterruptedException ignored) {} }
}
