package mg.iarrhi.esv;

import android.media.MediaMetadataRetriever;

import java.net.HttpURLConnection;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** Une vidéo vue passer dans le navigateur, avec sa vérification (durée, taille). */
public final class Media {
    public String url = "", kind = "", referer = "";
    public double seconds = -1;
    public long size = -1;
    public boolean sizeEstimated, checked;
    public int height;

    /** Adresses déjà reconnues comme pubs (toute l'appli). */
    public static final Set<String> AD_URLS = ConcurrentHashMap.newKeySet();

    public boolean looksReal() { return checked && (seconds >= 60 || seconds <= 0 && size > 15_000_000); }

    public String label() {
        StringBuilder b = new StringBuilder(kind.equals("hls") ? "HLS" : kind.equals("dash") ? "DASH" : "MP4");
        if (height > 0) b.append(" • ").append(height).append("p");
        if (seconds > 0) b.append(" • ").append(Esv.time(seconds));
        if (size > 0) b.append(" • ").append(sizeEstimated ? "≈" : "").append(Esv.size(size));
        if (checked) b.append(looksReal() ? " ✓" : seconds > 0 && seconds < 60 ? " • pub ?" : "");
        return b.toString();
    }

    private static final Pattern SEGMENT = Pattern.compile("(seg|frag|chunk|init|part)[-_]?\\d*\\.(mp4|m4s|m4v)", Pattern.CASE_INSENSITIVE);

    /** Type de flux d'après l'adresse (vide = pas une vidéo). */
    public static String kindOf(String url) {
        String u = url.toLowerCase(Locale.ROOT);
        String path = u.split("[?#]")[0];
        if (path.endsWith(".m3u8") || u.contains(".m3u8?") || u.contains("/hls/") && path.endsWith("/master") ) return "hls";
        if (path.endsWith(".mpd")) return "dash";
        if (SEGMENT.matcher(path).find()) return "";
        if (path.endsWith(".mp4") || path.endsWith(".webm") || path.endsWith(".mkv") || path.endsWith(".m4v") || path.endsWith(".mov")) return "mp4";
        if (u.contains("mime=video") || u.contains("mime_type=video_mp4")) return "mp4";
        return "";
    }

    // ───── vérification ─────

    /** Variante d'un HLS « maître ». */
    public static final class Variant { public String url; public long bandwidth; public int height; }

    public static List<Variant> variants(String master, String base) {
        List<Variant> list = new ArrayList<>();
        String[] lines = master.split("\r?\n");
        for (int i = 0; i < lines.length; i++) {
            if (!lines[i].startsWith("#EXT-X-STREAM-INF")) continue;
            Variant v = new Variant();
            Matcher bw = Pattern.compile("BANDWIDTH=(\\d+)").matcher(lines[i]);
            if (bw.find()) v.bandwidth = Long.parseLong(bw.group(1));
            Matcher rs = Pattern.compile("RESOLUTION=\\d+x(\\d+)").matcher(lines[i]);
            if (rs.find()) v.height = Integer.parseInt(rs.group(1));
            for (int j = i + 1; j < lines.length; j++) {
                String l = lines[j].trim();
                if (l.isEmpty() || l.startsWith("#")) continue;
                v.url = Esv.resolve(base, l);
                break;
            }
            if (v.url != null) list.add(v);
        }
        return list;
    }

    /** Choisit la variante : la plus proche sous la qualité demandée (0 = meilleure). */
    public static Variant pick(List<Variant> vs, int quality) {
        Variant best = null;
        for (Variant v : vs) {
            if (best == null) { best = v; continue; }
            int h = v.height > 0 ? v.height : (int) (v.bandwidth / 3000);
            int bh = best.height > 0 ? best.height : (int) (best.bandwidth / 3000);
            if (quality <= 0) { if (h > bh) best = v; }
            else if (h <= quality && (bh > quality || h > bh)) best = v;
            else if (bh > quality && h < bh) best = v;
        }
        return best;
    }

    public static double playlistSeconds(String text) {
        double s = 0;
        Matcher m = Pattern.compile("#EXTINF:\\s*([\\d.]+)").matcher(text);
        while (m.find()) try { s += Double.parseDouble(m.group(1)); } catch (Exception ignored) {}
        return s;
    }

    /** Lit la durée et la taille (estimée pour HLS). Appelé hors du fil d'affichage. */
    public void check() {
        try {
            if (kind.equals("hls")) {
                String text = Esv.getText(url, referer);
                long bw = 0;
                if (text.contains("#EXT-X-STREAM-INF")) {
                    List<Variant> vs = variants(text, url);
                    Variant v = pick(vs, 0);
                    if (v != null) { bw = v.bandwidth; height = v.height; text = Esv.getText(v.url, referer); }
                }
                seconds = playlistSeconds(text);
                if (bw > 0 && seconds > 0) { size = (long) (bw / 8.0 * seconds); sizeEstimated = true; }
            } else if (kind.equals("mp4")) {
                HttpURLConnection c = Esv.open(url, referer, "GET");
                c.setRequestProperty("Range", "bytes=0-0");
                try {
                    String cr = c.getHeaderField("Content-Range");
                    if (cr != null && cr.contains("/")) size = Long.parseLong(cr.substring(cr.lastIndexOf('/') + 1).trim());
                    else size = c.getContentLength();
                } catch (Exception ignored) {} finally { c.disconnect(); }
                MediaMetadataRetriever r = new MediaMetadataRetriever();
                try {
                    Map<String, String> h = new HashMap<>();
                    if (referer.startsWith("http")) h.put("Referer", referer);
                    if (Esv.UA.length() > 0) h.put("User-Agent", Esv.UA);
                    r.setDataSource(url, h);
                    String d = r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION);
                    if (d != null) seconds = Long.parseLong(d) / 1000.0;
                    String hh = r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_VIDEO_HEIGHT);
                    if (hh != null) height = Integer.parseInt(hh);
                } catch (Exception ignored) {} finally { try { r.release(); } catch (Exception ignored) {} }
            }
        } catch (Exception e) {
            Esv.log("CHECK", "échec " + url + " : " + e.getMessage());
        }
        checked = true;
        if (seconds > 0 && seconds < 60 && (size < 15_000_000)) AD_URLS.add(url);
    }

    /** Liste des vidéos vues sur une page (et ses iframes / fenêtres). */
    public static final class Sniffer {
        private final List<Media> list = new ArrayList<>();
        public volatile String page = "";
        public Runnable onChange;

        public synchronized void reset(String pageUrl) { list.clear(); page = pageUrl; }

        public synchronized List<Media> snapshot() { return new ArrayList<>(list); }

        public void see(String url, String referer) {
            String k = kindOf(url);
            if (k.isEmpty() || AD_URLS.contains(url) || AdBlock.blocked(url)) return;
            Media m;
            synchronized (this) {
                for (Media x : list) if (x.url.equals(url)) return;
                // l'index d'une variante déjà vue via le maître : inutile de l'afficher deux fois
                m = new Media();
                m.url = url; m.kind = k; m.referer = referer == null || referer.isEmpty() ? page : referer;
                list.add(m);
            }
            Esv.log("VU", k + " " + url);
            final Media mm = m;
            Esv.IO.execute(() -> { mm.check(); Runnable r = onChange; if (r != null) Esv.UI.post(r); });
            Runnable r = onChange;
            if (r != null) Esv.UI.post(r);
        }

        /** La meilleure vraie vidéo vue (la plus longue). */
        public Media best() {
            Media best = null;
            for (Media m : snapshot()) {
                if (AD_URLS.contains(m.url)) continue;
                if (best == null) { best = m; continue; }
                boolean r1 = m.looksReal(), r2 = best.looksReal();
                if (r1 != r2) { if (r1) best = m; continue; }
                if (m.seconds > best.seconds + 1 || Math.abs(m.seconds - best.seconds) <= 1 && m.size > best.size) best = m;
            }
            return best;
        }

        public int count() { int n = 0; for (Media m : snapshot()) if (!AD_URLS.contains(m.url)) n++; return n; }
    }
}
