package mg.iarrhi.esv;

import org.json.JSONArray;
import org.json.JSONObject;

import java.net.URI;
import java.net.URLDecoder;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** Lecture de la liste d'épisodes d'une page (même logique que la version Windows). */
public final class Series {
    private Series() {}

    public static final class Ep {
        public double n;
        public String title = "", url = "", clickRef = "", group = "", series = "";
        public boolean checked = true;
        public String num() { return n == Math.floor(n) ? String.valueOf((long) n) : String.valueOf(n); }
    }

    public static final class Result {
        public String series = "";
        public List<Ep> items = new ArrayList<>();
    }

    private static final int CI = Pattern.CASE_INSENSITIVE | Pattern.UNICODE_CASE;
    private static final Pattern EP_RX = Pattern.compile("(?:episode|épisode|episodio|oav|ova|ona|vol\\.?|volume|ตอนที่|ep|e)[\\s\\-_.#:]*0*(\\d{1,4}(?:[.,]\\d)?)(?!\\d)", CI);

    public static Double episode(String text) {
        String t = text == null ? "" : text;
        try { t = URLDecoder.decode(t, "UTF-8"); } catch (Exception ignored) {}
        Matcher m = EP_RX.matcher(t);
        if (!m.find()) return null;
        try { return Double.parseDouble(m.group(1).replace(',', '.')); } catch (Exception e) { return null; }
    }

    private static String path(String url) {
        try { String p = new URI(url).getRawPath(); return p == null ? "" : p; } catch (Exception e) { return ""; }
    }

    private static String hostOf(String url) {
        try { String h = new URI(url).getHost(); return h == null ? "" : h; } catch (Exception e) { return ""; }
    }

    static boolean sameUrl(String a, String b) {
        return strip(a).equalsIgnoreCase(strip(b));
    }

    private static String strip(String s) {
        s = s.split("#")[0];
        while (s.endsWith("/")) s = s.substring(0, s.length() - 1);
        return s;
    }

    static String stem(String url) {
        String p = strip(path(url));
        String last = p.substring(p.lastIndexOf('/') + 1);
        try { last = URLDecoder.decode(last, "UTF-8"); } catch (Exception ignored) {}
        last = last.replaceAll("(?i)\\.(html?|php)$", "");
        last = last.replaceAll("(?i)[-_]*(episode|ep|e)?[-_]*\\d+$", "");
        return last.toLowerCase(Locale.ROOT);
    }

    static String pattern(String url) { return hostOf(url) + path(url).replaceAll("\\d+", "#"); }

    static String loosePattern(String url) {
        StringBuilder b = new StringBuilder(hostOf(url));
        String[] segs = path(url).split("/", -1);
        for (int i = 0; i < segs.length; i++) {
            String g = segs[i];
            if (i > 0) b.append('/');
            if (g.matches("^(?=.*\\d)(?=.*[A-Za-z])[A-Za-z0-9_-]{6,}$") || g.matches("^(?=.*[A-Z])(?=.*[a-z])[A-Za-z0-9_-]{8,}$")) b.append('*');
            else b.append(g.replaceAll("\\d+", "#"));
        }
        return b.toString();
    }

    static String langTag(String t) {
        if (t == null) t = "";
        if (Pattern.compile("ซับไทย|พากย์ไทย|\\bthai\\b|sub[\\s-]?th\\b", CI).matcher(t).find()) return "Thaï";
        if (Pattern.compile("remove ?censored|uncensored", CI).matcher(t).find()) return "Non censuré";
        if (Pattern.compile("sub[\\s-]?eng|\\beng(lish)?\\b|vostA", CI).matcher(t).find()) return "Sub-Eng";
        if (Pattern.compile("\\bvostfr\\b", CI).matcher(t).find()) return "VOSTFR";
        if (Pattern.compile("\\bvf\\b", CI).matcher(t).find()) return "VF";
        return "";
    }

    static String guessSeries(String url) {
        String[] parts = path(url).split("/");
        String pick = null, first = null;
        for (String p : parts) {
            if (p.isEmpty() || p.matches("(?i)^(anime|animes|watch|serie|series|video|videos|vf|vostfr|streaming|fr|en|episode|episodes|saison.*|season.*)$")) continue;
            try { p = URLDecoder.decode(p, "UTF-8"); } catch (Exception ignored) {}
            if (first == null) first = p;
            if (pick == null && !EP_RX.matcher(p).find() && !p.matches("^[\\d-]+$") && p.length() > 2) pick = p;
        }
        if (pick == null) pick = first;
        if (pick == null) return hostOf(url).replace("www.", "");
        pick = pick.replaceAll("\\.(html?|php)$", "").replaceAll("^\\d+[-_]", "").replaceAll("[-_.]+", " ").trim();
        return titleCase(pick);
    }

    static String titleCase(String s) {
        StringBuilder b = new StringBuilder();
        for (String w : s.split(" ")) {
            if (w.isEmpty()) continue;
            if (b.length() > 0) b.append(' ');
            b.append(Character.toUpperCase(w.charAt(0))).append(w.substring(1));
        }
        return b.toString();
    }

    public static String ensureSeason(String series, String pageUrl, String pageTitle) {
        if (series == null || series.trim().isEmpty()) return series;
        boolean has = Pattern.compile("\\b(saison|season|s)\\s*\\d+\\b|\\bpart(ie)?\\s*\\d+\\b", CI).matcher(series).find();
        String url = path(pageUrl);
        try { url = URLDecoder.decode(url, "UTF-8"); } catch (Exception ignored) {}
        if (!has) for (String src : new String[]{pageTitle == null ? "" : pageTitle, url}) {
            Matcher m = Pattern.compile("(?:saison|season)[\\s\\-_]*0*(\\d{1,2})(?!\\d)", CI).matcher(src);
            boolean ok = m.find();
            if (!ok) { m = Pattern.compile("(?:^|[\\s\\-_/])s0*(\\d{1,2})(?=[\\s\\-_.]|e\\d|$)", CI).matcher(src); ok = m.find(); }
            if (ok) { series = series + " - Saison " + Integer.parseInt(m.group(1)); break; }
        }
        Matcher lang = Pattern.compile("(?:^|[/\\-_])(vostfr|vf)(?=[/\\-_.]|$)", CI).matcher(url);
        if (lang.find() && !Pattern.compile("\\b(vostfr|vf)\\b", CI).matcher(series).find()) series += " (" + lang.group(1).toUpperCase(Locale.ROOT) + ")";
        return Esv.sanitize(series);
    }

    public static String cleanTitle(String title, String pageUrl) {
        String label = "";
        String h = hostOf(pageUrl).replace("www.", "");
        if (h.contains(".")) label = h.substring(0, h.indexOf('.')).toLowerCase(Locale.ROOT);
        if (title == null) title = "";
        if (label.length() >= 3) {
            List<String> keep = new ArrayList<>();
            for (String p : title.split("\\s+[|\\-–—]\\s+")) if (!p.toLowerCase(Locale.ROOT).contains(label)) keep.add(p);
            if (!keep.isEmpty()) title = join(" - ", keep);
        }
        title = title.replaceAll("(?i)\\s*\\b(vol\\.?|volume)\\s*\\d+.*$", "");
        title = title.replaceAll("(?i)\\s*[\\[(]?\\b(sub[\\s-]?(eng|thai|fr|esp)|raw|remove ?censored|uncensored)\\b[\\])]?", "").trim();
        String t = title.replaceAll("(?iu)\\s*[|\\-–—:]\\s*(regarder|voir|streaming|vostfr|vf|anime|en ligne|watch|online|episode|épisode|oav|ova|ona)\\b.*$", "").trim();
        t = t.replaceAll("(?i)^\\s*(watch|regarder|voir)\\s+", "");
        t = t.replaceAll("(?i)\\s+(on|sur|in)\\s+[\\w\\-]+\\.(moe|tv|com|net|org|ws|lol|to|cc|io|me|fr|si)\\b.*$", "").trim();
        t = t.replaceAll("(?iu)\\s*[\\-–—]?\\s*\\b(épisode|episode|ep|oav|ova|ona)\\s*\\d+.*$", "").trim();
        t = t.replaceAll("(?i)[\\s\\-–(\\[]*(vostfr|vf|vosta|multi)[\\s)\\]]*$", "").trim();
        t = t.replaceAll("[\\s,;:|\\-–—]+$", "").trim();
        Matcher tail = Pattern.compile("[-_](\\d{1,3})/?(?:[?#].*)?$").matcher(pageUrl == null ? "" : pageUrl);
        if (tail.find()) t = t.replaceAll("\\s+0*" + tail.group(1) + "$", "").trim();
        if (t.length() < 2 || t.length() > 80) t = guessSeries(pageUrl);
        return ensureSeason(Esv.sanitize(t), pageUrl, title);
    }

    private static String join(String sep, List<String> l) {
        StringBuilder b = new StringBuilder();
        for (String s : l) { if (b.length() > 0) b.append(sep); b.append(s); }
        return b.toString();
    }

    private static int distinct(List<Ep> l) {
        Set<Double> s = new HashSet<>();
        for (Ep e : l) s.add(e.n);
        return s.size();
    }

    private static List<Ep> dedupByNumber(List<Ep> l) {
        Map<Double, Ep> m = new LinkedHashMap<>();
        for (Ep e : l) if (!m.containsKey(e.n)) m.put(e.n, e);
        List<Ep> r = new ArrayList<>(m.values());
        Collections.sort(r, (a, b) -> Double.compare(a.n, b.n));
        return r;
    }

    private static double span(List<Ep> l) {
        double mn = Double.MAX_VALUE, mx = -Double.MAX_VALUE;
        for (Ep e : l) { mn = Math.min(mn, e.n); mx = Math.max(mx, e.n); }
        return l.isEmpty() ? 0 : mx - mn;
    }

    private static boolean allStem(List<Ep> l, String st) {
        for (Ep e : l) if (!stem(e.url).equals(st)) return false;
        return true;
    }

    /** Analyse le JSON renvoyé par SeriesJs. */
    public static Result parse(String jsResult, String pageUrl) {
        Result r = new Result();
        String raw = Esv.unq(jsResult);
        JSONObject doc;
        try { doc = new JSONObject(raw); } catch (Exception e) { return r; }
        String title = doc.optString("title", "");
        String pageTitle = title + " | " + doc.optString("dt", "");
        String stem = stem(pageUrl);
        Map<String, Integer> box = new HashMap<>();
        List<Ep> items = new ArrayList<>();
        JSONArray it = doc.optJSONArray("items");
        if (it != null) for (int i = 0; i < it.length(); i++) {
            JSONObject o = it.optJSONObject(i);
            Ep e = new Ep();
            e.n = o.optDouble("n"); e.title = o.optString("t"); e.url = o.optString("u");
            if (o.optInt("g", -1) >= 0) box.put(e.url, o.optInt("g"));
            items.add(e);
        }
        // la page ouverte est elle-même un épisode (« nom-1 »)
        Matcher pt = Pattern.compile("[/\\-_](\\d{1,4})(?:\\.html?)?/?$").matcher(path(pageUrl));
        Double pn = episode(pageUrl);
        if (pn == null && pt.find()) pn = Double.parseDouble(pt.group(1));
        Ep self = null;
        if (pn != null && pn < 2000) { self = new Ep(); self.n = pn; self.title = "Épisode " + fmt(pn); self.url = pageUrl.split("#")[0]; }
        if (self != null) { boolean has = false; for (Ep e : items) if (sameUrl(e.url, pageUrl)) has = true; if (!has) items.add(self); }

        // groupes de même forme d'adresse ; la liste qui contient la page ouverte passe d'abord
        Map<String, List<Ep>> byPat = new LinkedHashMap<>();
        for (Ep e : items) { String k = pattern(e.url); if (!byPat.containsKey(k)) byPat.put(k, new ArrayList<>()); byPat.get(k).add(e); }
        List<List<Ep>> groups = new ArrayList<>(byPat.values());
        final String fs = stem;
        Collections.sort(groups, (a, b) -> {
            int ka = distinct(a) >= 2 && containsPage(a, pageUrl, fs) ? 1 : 0, kb = distinct(b) >= 2 && containsPage(b, pageUrl, fs) ? 1 : 0;
            if (ka != kb) return kb - ka;
            return distinct(b) - distinct(a);
        });
        List<Ep> best = groups.isEmpty() ? new ArrayList<>() : new ArrayList<>(groups.get(0));

        // même bloc de la page, adresses de forme différente (« 3-piece-1 », « master-piece-1 ») : on les reprend tous
        if (!best.isEmpty()) {
            Map<Integer, List<Ep>> byBox = new LinkedHashMap<>();
            for (Ep e : items) if (box.containsKey(e.url)) { int g = box.get(e.url); if (!byBox.containsKey(g)) byBox.put(g, new ArrayList<>()); byBox.get(g).add(e); }
            List<Ep> whole = null;
            for (List<Ep> g0 : byBox.values()) {
                List<Ep> g = dedupByNumber(g0);
                boolean all = true, any = false;
                for (Ep b : best) {
                    boolean in = false;
                    for (Ep x : g) if (x.url.equals(b.url)) in = true;
                    if (in) any = true; else if (box.containsKey(b.url)) all = false;
                }
                if (!all || !any || g.size() <= distinct(best) || span(g) > g.size() * 2) continue;
                if (whole == null || g.size() > whole.size()) whole = g;
            }
            if (whole != null) { Esv.log("SERIE", "liste complétée par bloc : " + best.size() + " → " + whole.size()); best = whole; }
        }

        String series = cleanTitle(title, pageUrl);
        if (best.size() >= 3 && !containsPage(best, pageUrl, stem)) {
            String other = stem(best.get(0).url);
            if (other.length() > 2 && allStem(best, other)) series = Esv.sanitize(titleCase(other.replace('-', ' ').replace('_', ' ').trim()));
        }
        String gstem = best.isEmpty() ? "" : stem(best.get(0).url);
        boolean seriesLike = best.size() >= 2 && gstem.length() > 2 && allStem(best, gstem);
        if (seriesLike && !gstem.equals(stem)) for (Ep e : best) if (!Pattern.compile("\\b(ep|épisode|episode)\\b", CI).matcher(e.title).find()) { seriesLike = false; break; }
        int need = seriesLike ? 2 : 3;
        // série d'un seul épisode : la liste qui porte le nom de la page suffit
        if (distinct(best) < need && stem.length() > 2) for (List<Ep> g : groups) if (allStem(g, stem) && g.size() >= 1) { best = new ArrayList<>(g); need = 1; break; }

        // épisodes en boutons (sans lien)
        JSONArray btns = doc.optJSONArray("buttons");
        if (distinct(best) < need && btns != null && btns.length() > 0) {
            Map<String, List<Ep>> byG = new LinkedHashMap<>();
            for (int i = 0; i < btns.length(); i++) {
                JSONObject o = btns.optJSONObject(i);
                Ep e = new Ep();
                e.n = o.optDouble("n"); e.title = o.optString("t").trim().matches("\\d+") ? "Épisode " + fmt(o.optDouble("n")) : o.optString("t"); e.url = pageUrl; e.series = series;
                e.clickRef = o.optInt("g") + ":" + o.optInt("i"); e.group = o.optString("l", "").trim();
                String g = String.valueOf(o.optInt("g"));
                if (!byG.containsKey(g)) byG.put(g, new ArrayList<>());
                byG.get(g).add(e);
            }
            List<Ep> res = new ArrayList<>();
            for (Map.Entry<String, List<Ep>> en : byG.entrySet()) {
                List<Ep> g = en.getValue();
                int d = distinct(g);
                boolean labels = true;
                for (Ep e : g) if (!Pattern.compile("^\\s*(episode|épisode|ep|oav|ova)\\b", CI).matcher(e.title).find()) labels = false;
                if (!(d >= 3 || d >= 2 && labels)) continue;
                for (Ep e : dedupByNumber(g)) { if (e.group.isEmpty()) e.group = "Liste " + (Integer.parseInt(en.getKey()) + 1); res.add(e); }
            }
            if (!res.isEmpty()) { r.series = ensureSeason(series, pageUrl, pageTitle); for (Ep e : res) e.series = r.series; r.items = res; return r; }
        }
        // liens « …/nom/12 » sans le mot « épisode »
        JSONArray tl = doc.optJSONArray("tails");
        if (distinct(best) < need && tl != null) {
            List<Ep> ti = new ArrayList<>();
            for (int i = 0; i < tl.length(); i++) { JSONObject o = tl.optJSONObject(i); Ep e = new Ep(); e.n = o.optDouble("n"); e.title = o.optString("t"); e.url = o.optString("u"); ti.add(e); }
            if (self != null) { boolean has = false; for (Ep e : ti) if (sameUrl(e.url, pageUrl)) has = true; if (!has) ti.add(self); }
            List<Ep> pick = null; boolean pickPage = false;
            Map<String, List<Ep>> bp = new LinkedHashMap<>();
            for (Ep e : ti) { String k = pattern(e.url); if (!bp.containsKey(k)) bp.put(k, new ArrayList<>()); bp.get(k).add(e); }
            for (List<Ep> g0 : bp.values()) {
                List<Ep> g = dedupByNumber(g0);
                if (!(g.size() >= 3 || g.size() >= 2 && stem.length() > 2 && allStem(g, stem))) continue;
                if (span(g) > g.size() * 3) continue;
                boolean hp = containsPage(g, pageUrl, stem);
                if (pick == null || hp && !pickPage || hp == pickPage && g.size() > pick.size()) { pick = g; pickPage = hp; }
            }
            if (pick != null) best = pick;
        }
        // liste numérotée « 1 Titre… 2 Titre… » avec adresses à identifiant
        JSONArray ld = doc.optJSONArray("lead");
        if (distinct(best) < need && ld != null) {
            Map<String, List<Ep>> bp = new LinkedHashMap<>();
            for (int i = 0; i < ld.length(); i++) {
                JSONObject o = ld.optJSONObject(i); Ep e = new Ep(); e.n = o.optDouble("n"); e.title = o.optString("t"); e.url = o.optString("u");
                String k = loosePattern(e.url); if (!bp.containsKey(k)) bp.put(k, new ArrayList<>()); bp.get(k).add(e);
            }
            List<Ep> pick = null;
            for (List<Ep> g0 : bp.values()) {
                List<Ep> g = dedupByNumber(g0);
                if (g.size() < 2 || span(g) > g.size() * 2) continue;
                if (pick == null || g.size() > pick.size()) pick = g;
            }
            if (pick != null && (pick.size() >= 3 || containsPage(pick, pageUrl, ""))) { best = pick; need = 2; }
        }
        // cartes dont les titres commencent par le nom de la série
        JSONArray cd = doc.optJSONArray("cards");
        if (distinct(best) < need && cd != null) {
            String base = cleanTitle(title, pageUrl).toLowerCase(Locale.ROOT);
            Map<String, List<String[]>> bp = new LinkedHashMap<>();
            for (int i = 0; i < cd.length(); i++) {
                JSONObject o = cd.optJSONObject(i);
                String k = loosePattern(o.optString("u"));
                if (!bp.containsKey(k)) bp.put(k, new ArrayList<>());
                bp.get(k).add(new String[]{o.optString("t"), o.optString("u")});
            }
            List<Ep> picked = new ArrayList<>();
            for (List<String[]> g : bp.values()) {
                List<String[]> same = new ArrayList<>();
                for (String[] c : g) if (base.length() >= 4 && c[0].toLowerCase(Locale.ROOT).startsWith(base)) same.add(c);
                if (same.size() < 2 || same.size() <= picked.size()) continue;
                picked = new ArrayList<>();
                int k = 0;
                for (String[] c : same) {
                    k++;
                    Matcher m = Pattern.compile("(\\d{1,4})").matcher(c[0].substring(Math.min(base.length(), c[0].length())));
                    Ep e = new Ep(); e.n = m.find() ? Double.parseDouble(m.group(1)) : k; e.title = c[0]; e.url = c[1];
                    picked.add(e);
                }
            }
            if (picked.size() >= 2) { best = picked; need = 1; }
        }
        if (distinct(best) < need && !(best.size() >= 2 && stem(best.get(0).url).length() > 2 && allStem(best, stem(best.get(0).url)))) { r.series = title; return r; }

        // même épisode en plusieurs versions : une liste par version
        for (Ep e : best) if (e.group.isEmpty()) e.group = langTag(e.title);
        Map<String, Ep> uniq = new LinkedHashMap<>();
        for (Ep e : best) { String k = e.n + "|" + e.group; if (!uniq.containsKey(k)) uniq.put(k, e); }
        List<Ep> list = new ArrayList<>(uniq.values());
        Collections.sort(list, (a, b) -> a.group.equals(b.group) ? Double.compare(a.n, b.n) : a.group.compareTo(b.group));
        Set<String> gs = new HashSet<>();
        for (Ep e : list) gs.add(e.group);
        if (gs.size() < 2) for (Ep e : list) e.group = "";
        series = ensureSeason(series, pageUrl, pageTitle);
        for (Ep e : list) {
            e.series = series;
            String t = e.title.replaceAll("(?i)\\b(coming soon|bientôt|prochainement|new|nouveau)\\b", " ");
            t = t.replaceAll("(?iu)^\\s*((ep|épisode|episode|ép)\\.?\\s*\\d+(?:[.,]\\d)?[\\s:\\-–|]*)+", "").trim().replaceAll("\\s+", " ");
            if (t.length() >= 3) e.title = t;
            if (e.title.trim().length() < 3) e.title = "Épisode " + e.num();
        }
        r.series = series;
        r.items = list;
        return r;
    }

    private static boolean containsPage(List<Ep> g, String pageUrl, String stem) {
        for (Ep e : g) if (sameUrl(e.url, pageUrl) || stem.length() > 2 && stem(e.url).equals(stem)) return true;
        return false;
    }

    static String fmt(double n) { return n == Math.floor(n) ? String.valueOf((long) n) : String.valueOf(n); }
}
