package mg.iarrhi.esv;

import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Intent;
import android.media.MediaCodec;
import android.media.MediaExtractor;
import android.media.MediaFormat;
import android.media.MediaMetadataRetriever;
import android.media.MediaMuxer;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.provider.MediaStore;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.RandomAccessFile;
import java.net.HttpURLConnection;
import java.nio.ByteBuffer;
import java.nio.channels.FileChannel;
import java.util.ArrayList;
import java.util.BitSet;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLong;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import javax.crypto.Cipher;
import javax.crypto.spec.IvParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/** File de téléchargement : moteur multi-connexions (MP4 par morceaux, HLS en parallèle), reprise, vérification. */
public final class Downloader {
    public static final String WAIT = "En attente", FIND = "Analyse", DL = "Téléchargement", PAUSE = "En pause", DONE = "Terminé", ERR = "Erreur";

    public static final class Job {
        public int id;
        public String series = "", title = "", pageUrl = "", clickRef = "", mediaUrl = "", kind = "", referer = "";
        public double number = -1;
        public int quality = 720, serverTry = -1, tries;
        public String state = WAIT, phase = "", error = "", target = "";
        public long received, total, speed;
        public final Set<String> bad = new HashSet<>();
        public List<String> alternates = new ArrayList<>();
        volatile boolean stop;

        public int percent() { return total > 0 ? (int) Math.min(100, received * 100 / total) : 0; }

        JSONObject json() throws Exception {
            JSONObject o = new JSONObject();
            o.put("id", id); o.put("series", series); o.put("title", title); o.put("page", pageUrl); o.put("click", clickRef);
            o.put("media", mediaUrl); o.put("kind", kind); o.put("ref", referer); o.put("num", number); o.put("q", quality);
            o.put("state", state); o.put("err", error); o.put("target", target); o.put("rec", received); o.put("tot", total);
            return o;
        }

        static Job of(JSONObject o) {
            Job j = new Job();
            j.id = o.optInt("id"); j.series = o.optString("series"); j.title = o.optString("title"); j.pageUrl = o.optString("page");
            j.clickRef = o.optString("click"); j.mediaUrl = o.optString("media"); j.kind = o.optString("kind"); j.referer = o.optString("ref");
            j.number = o.optDouble("num", -1); j.quality = o.optInt("q", 720); j.state = o.optString("state", WAIT); j.error = o.optString("err");
            j.target = o.optString("target"); j.received = o.optLong("rec"); j.total = o.optLong("tot");
            if (j.state.equals(DL) || j.state.equals(FIND)) j.state = WAIT; // reprise après fermeture
            return j;
        }
    }

    private static Downloader instance;
    public static synchronized Downloader get() { if (instance == null) instance = new Downloader(); return instance; }

    private final List<Job> jobs = new ArrayList<>();
    private final Set<Integer> running = new HashSet<>();
    private int nextId = 1;
    public Runnable onChange;
    public final AtomicLong totalSpeed = new AtomicLong();
    private long lastSave;

    private Downloader() {
        try {
            File f = new File(Esv.app.getFilesDir(), "file.json");
            if (f.exists()) {
                JSONArray a = new JSONArray(new String(Esv.readAll(new FileInputStream(f), 4 << 20), "UTF-8"));
                for (int i = 0; i < a.length(); i++) { Job j = Job.of(a.getJSONObject(i)); jobs.add(j); nextId = Math.max(nextId, j.id + 1); }
            }
        } catch (Exception e) { Esv.log("FILE", "lecture impossible : " + e.getMessage()); }
        Thread t = new Thread(this::scheduler, "esv-file");
        t.setDaemon(true);
        t.start();
    }

    public synchronized List<Job> snapshot() { return new ArrayList<>(jobs); }

    public static int maxParallel() { return Esv.prefs().getInt("parallel", 3); }
    public static int connections() { return Esv.prefs().getInt("connections", 8); }

    public synchronized Job add(String series, String title, double number, String pageUrl, String clickRef, int quality, Media media, boolean paused) {
        for (Job o : jobs) // déjà dans la file
            if (o.pageUrl.equals(pageUrl) && o.clickRef.equals(clickRef) && o.number == number && !o.state.equals(ERR)) return o;
        Job j = new Job();
        j.id = nextId++; j.series = Esv.sanitize(series); j.title = Esv.sanitize(title); j.number = number; j.pageUrl = pageUrl;
        j.clickRef = clickRef == null ? "" : clickRef; j.quality = quality; j.state = paused ? PAUSE : WAIT;
        if (media != null) { j.mediaUrl = media.url; j.kind = media.kind; j.referer = media.referer; }
        jobs.add(j);
        changed(true);
        return j;
    }

    public synchronized void pause(Job j) { if (!j.state.equals(DONE)) { j.state = PAUSE; j.stop = true; changed(true); } }
    public synchronized void resume(Job j) { if (j.state.equals(PAUSE) || j.state.equals(ERR)) { j.state = WAIT; j.error = ""; j.tries = 0; j.stop = false; changed(true); } }
    public synchronized void remove(Job j) { j.stop = true; jobs.remove(j); deleteDir(work(j)); changed(true); }
    public synchronized void pauseAll() { for (Job j : jobs) if (!j.state.equals(DONE) && !j.state.equals(ERR)) { j.state = PAUSE; j.stop = true; } changed(true); }
    public synchronized void resumeAll() { for (Job j : jobs) if (j.state.equals(PAUSE) || j.state.equals(ERR)) { j.state = WAIT; j.error = ""; j.tries = 0; j.stop = false; } changed(true); }
    /** Efface l'historique (terminés et erreurs) sans supprimer les fichiers. */
    public synchronized void clearHistory() { List<Job> keep = new ArrayList<>(); for (Job j : jobs) if (!j.state.equals(DONE) && !j.state.equals(ERR)) keep.add(j); jobs.clear(); jobs.addAll(keep); changed(true); }

    public synchronized int active() { int n = 0; for (Job j : jobs) if (j.state.equals(DL) || j.state.equals(FIND) || j.state.equals(WAIT)) n++; return n; }

    void changed(boolean save) {
        long now = System.currentTimeMillis();
        if (save || now - lastSave > 4000) { lastSave = now; save(); }
        Runnable r = onChange;
        if (r != null) Esv.UI.post(r);
    }

    private synchronized void save() {
        try {
            JSONArray a = new JSONArray();
            for (Job j : jobs) a.put(j.json());
            File f = new File(Esv.app.getFilesDir(), "file.json.tmp");
            try (FileOutputStream o = new FileOutputStream(f)) { o.write(a.toString().getBytes("UTF-8")); }
            f.renameTo(new File(Esv.app.getFilesDir(), "file.json"));
        } catch (Exception ignored) {}
    }

    private void scheduler() {
        while (true) {
            Esv.sleep(700);
            Job next = null;
            synchronized (this) {
                if (running.size() < maxParallel()) for (Job j : jobs) if (j.state.equals(WAIT) && !running.contains(j.id)) { next = j; break; }
                if (next != null) { running.add(next.id); next.stop = false; }
                long sp = 0;
                for (Job j : jobs) if (j.state.equals(DL)) sp += j.speed;
                totalSpeed.set(sp);
            }
            if (next != null) {
                final Job j = next;
                if (Build.VERSION.SDK_INT >= 26) Esv.app.startForegroundService(new Intent(Esv.app, DlService.class));
                else Esv.app.startService(new Intent(Esv.app, DlService.class));
                Esv.IO.execute(() -> { try { run(j); } finally { synchronized (Downloader.this) { running.remove(j.id); } changed(true); } });
            }
        }
    }

    private void set(Job j, String state, String phase) { j.state = state; j.phase = phase; changed(false); }

    private File work(Job j) {
        File base = Esv.app.getExternalFilesDir(null);
        if (base == null) base = Esv.app.getFilesDir();
        return new File(base, "travail/" + j.id);
    }

    private static void deleteDir(File d) {
        File[] fs = d.listFiles();
        if (fs != null) for (File f : fs) { if (f.isDirectory()) deleteDir(f); else f.delete(); }
        d.delete();
    }

    private static final class Stopped extends RuntimeException {}

    private void checkStop(Job j) { if (j.stop) throw new Stopped(); }

    // ───── un épisode du début à la fin ─────
    private void run(Job j) {
        try {
            int autoRetry = Esv.prefs().getInt("retry", 3);
            while (true) {
                try {
                    once(j);
                    return;
                } catch (Stopped s) {
                    if (!j.state.equals(PAUSE)) j.state = PAUSE;
                    return;
                } catch (Exception e) {
                    if (j.stop) { j.state = PAUSE; return; }
                    Esv.log("DL", j.series + " " + j.title + " : " + e.getMessage());
                    j.tries++;
                    if (j.tries > autoRetry || j.stop) { j.state = ERR; j.error = e.getMessage() == null ? e.toString() : e.getMessage(); j.phase = ""; changed(true); return; }
                    // autre source : on oublie la vidéo choisie et on essaie le lecteur suivant
                    if (j.mediaUrl.length() > 0) j.bad.add(j.mediaUrl);
                    j.mediaUrl = ""; j.kind = "";
                    j.serverTry = j.serverTry < 0 ? 1 : j.serverTry + 1;
                    set(j, FIND, "Essai " + (j.tries + 1) + " • autre source…");
                    Esv.sleep(1500);
                }
            }
        } catch (Throwable t) {
            j.state = ERR; j.error = String.valueOf(t); changed(true);
        }
    }

    private void once(Job j) throws Exception {
        checkStop(j);
        if (j.mediaUrl.isEmpty()) resolve(j);
        checkStop(j);
        choose(j);
        File dir = work(j);
        dir.mkdirs();
        set(j, DL, "Téléchargement…");
        File out;
        if (j.kind.equals("hls")) out = hls(j, dir);
        else out = mp4(j, dir);
        checkStop(j);
        // vérification : jamais « Terminé » pour une pub ou un aperçu
        double secs = duration(out);
        double min = Esv.minSeconds(j.pageUrl, 60);
        Esv.log("DL", j.series + " " + j.title + " : fichier " + out.length() / 1048576 + " Mo, " + (int) secs + " s, " + j.kind + " " + j.mediaUrl);
        if (out.length() < 400_000 || secs >= 0 && secs < 60 && out.length() < 15_000_000) {
            Media.AD_URLS.add(j.mediaUrl); out.delete(); deleteDir(dir);
            throw new Exception("Vidéo de " + (int) Math.max(secs, 0) + " s seulement : c'était une pub. Nouvelle recherche…");
        }
        if (secs >= 60 && secs < min) {
            out.delete(); deleteDir(dir);
            throw new Exception("Vidéo de " + (int) secs + " s alors qu'un épisode dure ~" + (int) (min / 0.4) + " s : aperçu ou pub.");
        }
        set(j, DL, "Enregistrement…");
        j.target = publish(j, out);
        deleteDir(dir);
        j.received = j.total = Math.max(j.total, out.length());
        j.state = DONE; j.phase = ""; j.error = "";
        changed(true);
        Esv.log("DL", "terminé : " + j.target);
    }

    private void resolve(Job j) throws Exception {
        String path = j.pageUrl.toLowerCase(Locale.ROOT).split("[?#]")[0];
        String k = Media.kindOf(j.pageUrl);
        if (!k.isEmpty() && (path.endsWith(".m3u8") || path.endsWith(".mp4") || path.endsWith(".mpd") || path.endsWith(".webm") || path.endsWith(".mkv"))) { j.mediaUrl = j.pageUrl; j.kind = k; return; }
        Resolver r = Resolver.get();
        if (r == null) throw new Exception("Ouvre l'appli pour chercher la vidéo de cet épisode.");
        set(j, FIND, j.clickRef.length() > 0 ? "Ouverture de l'épisode sur la page…" : "Recherche de la vidéo sur la page…");
        int start = j.serverTry >= 0 ? j.serverTry : Esv.prefs().getInt("server_" + Esv.root(j.pageUrl), 0);
        int[] srv = {0};
        List<Media> found = r.resolve(j.pageUrl, j.clickRef, start, srv, s -> { j.phase = (j.tries > 0 ? "Essai " + (j.tries + 1) + " • " : "") + s; changed(false); });
        checkStop(j);
        List<Media> ok = new ArrayList<>(), known = new ArrayList<>();
        for (Media m : found) if (!Media.AD_URLS.contains(m.url) && !j.bad.contains(m.url)) { ok.add(m); if (Esv.sameRecipeHost(j.pageUrl, m.url)) known.add(m); }
        if (ok.isEmpty()) throw new Exception("Aucune vidéo trouvée : lance l'épisode toi-même dans le navigateur puis « Télécharger cette vidéo ».");
        List<Media> pool = known.isEmpty() ? ok : known;
        Media best = null;
        for (Media m : pool) if (best == null || m.seconds > best.seconds + 1 || Math.abs(m.seconds - best.seconds) <= 1 && m.kind.equals("hls") && !best.kind.equals("hls")) best = m;
        j.mediaUrl = best.url; j.kind = best.kind; j.referer = best.referer;
        j.alternates.clear();
        for (Media m : ok) if (m != best) j.alternates.add(m.url);
        Esv.prefs().edit().putInt("server_" + Esv.root(j.pageUrl), srv[0]).apply();
        set(j, DL, "Vidéo trouvée • " + best.label());
    }

    /** Écarte pubs et aperçus avant de télécharger (durée vérifiée). */
    private void choose(Job j) throws Exception {
        double min = Esv.minSeconds(j.pageUrl, 60);
        List<String> cands = new ArrayList<>();
        cands.add(j.mediaUrl);
        for (String a : j.alternates) if (!cands.contains(a)) cands.add(a);
        String best = ""; double bestDur = -2; String bestKind = "";
        set(j, DL, "Choix du bon flux…");
        for (String u : cands) {
            if (Media.AD_URLS.contains(u) || j.bad.contains(u)) continue;
            Media m = new Media();
            m.url = u; m.kind = Media.kindOf(u).isEmpty() ? j.kind : Media.kindOf(u); m.referer = j.referer.isEmpty() ? j.pageUrl : j.referer;
            m.check();
            if (m.seconds >= 0 && m.seconds < 60) { Media.AD_URLS.add(u); continue; }
            if (m.seconds > 0 && m.seconds < min) { j.bad.add(u); continue; }
            if (m.seconds < 0 && !Esv.recipeHost(j.pageUrl).isEmpty() && !Esv.sameRecipeHost(j.pageUrl, u) && !u.equals(j.mediaUrl)) continue;
            if (m.seconds > bestDur) { bestDur = m.seconds; best = u; bestKind = m.kind; }
        }
        if (best.isEmpty()) throw new Exception("Pas de vraie vidéo sur ce lecteur (pub seulement) : essai du lecteur suivant…");
        j.mediaUrl = best; j.kind = bestKind;
    }

    // ───── MP4 : morceaux téléchargés en parallèle, reprise possible ─────
    private File mp4(Job j, File dir) throws Exception {
        File out = new File(dir, "video.mp4");
        long total = -1; boolean ranges = false;
        HttpURLConnection c = Esv.open(j.mediaUrl, j.referer, "GET");
        c.setRequestProperty("Range", "bytes=0-0");
        try {
            String cr = c.getHeaderField("Content-Range");
            if (c.getResponseCode() == 206 && cr != null && cr.contains("/")) { total = Long.parseLong(cr.substring(cr.lastIndexOf('/') + 1).trim()); ranges = true; }
            else total = c.getContentLength();
        } finally { c.disconnect(); }
        j.total = total;
        if (!ranges || total <= 0) { single(j, out); return out; }
        final long piece = 2L << 20;
        final int count = (int) ((total + piece - 1) / piece);
        File map = new File(dir, "morceaux.bin");
        BitSet done = new BitSet(count);
        if (map.exists() && out.exists() && out.length() == total) {
            try { done = BitSet.valueOf(Esv.readAll(new FileInputStream(map), 1 << 20)); } catch (Exception ignored) {}
        }
        try (RandomAccessFile raf = new RandomAccessFile(out, "rw")) { raf.setLength(total); }
        long have = 0;
        for (int i = done.nextSetBit(0); i >= 0; i = done.nextSetBit(i + 1)) have += Math.min(piece, total - i * piece);
        j.received = have;
        final BitSet fdone = done;
        final AtomicInteger cursor = new AtomicInteger(0);
        final long ftotal = total;
        final Exception[] fail = {null};
        List<Thread> ts = new ArrayList<>();
        final AtomicLong win = new AtomicLong();
        long[] t0 = {System.currentTimeMillis()};
        try (FileChannel ch = new RandomAccessFile(out, "rw").getChannel()) {
            for (int t = 0; t < Math.min(connections(), count); t++) {
                Thread th = new Thread(() -> {
                    byte[] buf = new byte[65536];
                    while (fail[0] == null && !j.stop) {
                        int i;
                        synchronized (fdone) {
                            i = cursor.getAndIncrement();
                            while (i < count && fdone.get(i)) i = cursor.getAndIncrement();
                        }
                        if (i >= count) return;
                        long s = i * piece, e = Math.min(ftotal, s + piece) - 1;
                        for (int attempt = 0; ; attempt++) {
                            long pos = s;
                            try {
                                HttpURLConnection k = Esv.open(j.mediaUrl, j.referer, "GET");
                                k.setRequestProperty("Range", "bytes=" + s + "-" + e);
                                try (InputStream in = k.getInputStream()) {
                                    int n;
                                    while (pos <= e && (n = in.read(buf, 0, (int) Math.min(buf.length, e - pos + 1))) > 0) {
                                        ch.write(ByteBuffer.wrap(buf, 0, n), pos);
                                        pos += n;
                                        synchronized (j) { j.received += n; }
                                        win.addAndGet(n);
                                        if (j.stop) return;
                                    }
                                } finally { k.disconnect(); }
                                if (pos <= e) throw new java.io.IOException("morceau incomplet");
                                synchronized (fdone) { fdone.set(i); }
                                break;
                            } catch (Exception ex) {
                                synchronized (j) { j.received -= (pos - s); }
                                if (attempt >= 4) { fail[0] = ex; return; }
                                Esv.sleep(1500L * (attempt + 1));
                            }
                        }
                    }
                });
                ts.add(th); th.start();
            }
            while (true) {
                boolean alive = false;
                for (Thread th : ts) if (th.isAlive()) alive = true;
                long now = System.currentTimeMillis();
                if (now - t0[0] >= 1000) { j.speed = win.getAndSet(0) * 1000 / (now - t0[0]); t0[0] = now; j.phase = "Téléchargement • " + connections() + " connexions"; changed(false);
                    synchronized (fdone) { try (FileOutputStream mo = new FileOutputStream(map)) { mo.write(fdone.toByteArray()); } } }
                if (!alive) break;
                Esv.sleep(300);
            }
        }
        j.speed = 0;
        synchronized (fdone) { try (FileOutputStream mo = new FileOutputStream(map)) { mo.write(fdone.toByteArray()); } }
        checkStop(j);
        if (fail[0] != null) throw new Exception("Morceau en échec : " + fail[0].getMessage());
        if (fdone.cardinality() < count) throw new Exception("Téléchargement incomplet");
        return out;
    }

    private void single(Job j, File out) throws Exception {
        HttpURLConnection c = Esv.open(j.mediaUrl, j.referer, "GET");
        j.received = 0;
        try (InputStream in = c.getInputStream(); OutputStream o = new FileOutputStream(out)) {
            byte[] b = new byte[65536]; int n; long w = 0, t = System.currentTimeMillis();
            while ((n = in.read(b)) > 0) {
                o.write(b, 0, n); j.received += n; w += n;
                long now = System.currentTimeMillis();
                if (now - t >= 1000) { j.speed = w * 1000 / (now - t); w = 0; t = now; changed(false); }
                checkStop(j);
            }
        } finally { c.disconnect(); }
    }

    // ───── HLS : segments en parallèle (AES-128 géré), puis remise en MP4 ─────
    private static final class Seg { String url; byte[] key; byte[] iv; }

    private File hls(Job j, File dir) throws Exception {
        String text = Esv.getText(j.mediaUrl, j.referer);
        String base = j.mediaUrl;
        if (text.contains("#EXT-X-STREAM-INF")) {
            Media.Variant v = Media.pick(Media.variants(text, base), j.quality);
            if (v == null) throw new Exception("Liste HLS vide");
            base = v.url;
            text = Esv.getText(base, j.referer);
        }
        String[] lines = text.split("\r?\n");
        List<Seg> segs = new ArrayList<>();
        byte[] key = null, iv = null; String mapUri = null;
        long seq = 0;
        java.util.Map<String, byte[]> keys = new java.util.HashMap<>();
        for (String l0 : lines) {
            String l = l0.trim();
            if (l.startsWith("#EXT-X-MEDIA-SEQUENCE:")) try { seq = Long.parseLong(l.substring(22).trim()); } catch (Exception ignored) {}
            else if (l.startsWith("#EXT-X-KEY")) {
                if (l.contains("METHOD=NONE")) { key = null; iv = null; continue; }
                Matcher u = Pattern.compile("URI=\"([^\"]+)\"").matcher(l);
                if (u.find()) {
                    String ku = Esv.resolve(base, u.group(1));
                    if (!keys.containsKey(ku)) {
                        HttpURLConnection c = Esv.open(ku, j.referer, "GET");
                        try (InputStream in = c.getInputStream()) { keys.put(ku, Esv.readAll(in, 1024)); } finally { c.disconnect(); }
                    }
                    key = keys.get(ku);
                }
                Matcher ivm = Pattern.compile("IV=0[xX]([0-9a-fA-F]+)").matcher(l);
                iv = ivm.find() ? hex(ivm.group(1)) : null;
            } else if (l.startsWith("#EXT-X-MAP")) {
                Matcher u = Pattern.compile("URI=\"([^\"]+)\"").matcher(l);
                if (u.find()) mapUri = Esv.resolve(base, u.group(1));
            } else if (!l.isEmpty() && !l.startsWith("#")) {
                Seg s = new Seg();
                s.url = Esv.resolve(base, l);
                s.key = key;
                if (key != null) {
                    if (iv != null) s.iv = iv;
                    else { s.iv = new byte[16]; long n = seq + segs.size(); for (int b = 15; b >= 8; b--) { s.iv[b] = (byte) (n & 0xff); n >>= 8; } }
                }
                segs.add(s);
            }
        }
        if (segs.isEmpty()) throw new Exception("Aucun segment dans la liste HLS");
        final int count = segs.size();
        final AtomicInteger cursor = new AtomicInteger(0), doneCount = new AtomicInteger(0);
        for (int i = 0; i < count; i++) if (new File(dir, "s" + i).exists()) doneCount.incrementAndGet();
        double secs = Media.playlistSeconds(text);
        final Exception[] fail = {null};
        final AtomicLong win = new AtomicLong(), bytes = new AtomicLong();
        List<Thread> ts = new ArrayList<>();
        final List<Seg> fsegs = segs;
        for (int t = 0; t < Math.min(Math.max(4, connections()), count); t++) {
            Thread th = new Thread(() -> {
                while (fail[0] == null && !j.stop) {
                    int i = cursor.getAndIncrement();
                    if (i >= count) return;
                    File f = new File(dir, "s" + i);
                    if (f.exists()) { bytes.addAndGet(f.length()); continue; }
                    Seg s = fsegs.get(i);
                    for (int attempt = 0; ; attempt++) {
                        try {
                            HttpURLConnection c = Esv.open(s.url, j.referer, "GET");
                            byte[] data;
                            try (InputStream in = c.getInputStream()) { data = Esv.readAll(in, 200 << 20); } finally { c.disconnect(); }
                            if (s.key != null) {
                                Cipher ci = Cipher.getInstance("AES/CBC/PKCS5Padding");
                                ci.init(Cipher.DECRYPT_MODE, new SecretKeySpec(s.key, "AES"), new IvParameterSpec(s.iv));
                                data = ci.doFinal(data);
                            }
                            data = stripDisguise(data);
                            File tmp = new File(dir, "s" + i + ".tmp");
                            try (FileOutputStream o = new FileOutputStream(tmp)) { o.write(data); }
                            tmp.renameTo(f);
                            win.addAndGet(data.length); bytes.addAndGet(data.length);
                            doneCount.incrementAndGet();
                            break;
                        } catch (Exception ex) {
                            if (attempt >= 4 || j.stop) { if (!j.stop) fail[0] = ex; return; }
                            Esv.sleep(1500L * (attempt + 1));
                        }
                    }
                }
            });
            ts.add(th); th.start();
        }
        long t0 = System.currentTimeMillis();
        while (true) {
            boolean alive = false;
            for (Thread th : ts) if (th.isAlive()) alive = true;
            long now = System.currentTimeMillis();
            int d = doneCount.get();
            j.received = bytes.get();
            j.total = d > 0 ? (long) (bytes.get() * (double) count / d) : 0;
            if (now - t0 >= 1000) { j.speed = win.getAndSet(0) * 1000 / (now - t0); t0 = now; j.phase = "HLS • " + d + "/" + count + " segments" + (secs > 0 ? " • " + Esv.time(secs) : ""); changed(false); }
            if (!alive) break;
            Esv.sleep(300);
        }
        j.speed = 0;
        checkStop(j);
        if (fail[0] != null) throw new Exception("Segment en échec : " + fail[0].getMessage());
        // assemblage
        set(j, DL, "Assemblage de la vidéo…");
        boolean fmp4 = mapUri != null;
        File joined = new File(dir, fmp4 ? "joint.mp4" : "joint.ts");
        try (FileOutputStream o = new FileOutputStream(joined)) {
            if (fmp4) { HttpURLConnection c = Esv.open(mapUri, j.referer, "GET"); try (InputStream in = c.getInputStream()) { o.write(Esv.readAll(in, 20 << 20)); } finally { c.disconnect(); } }
            byte[] b = new byte[65536];
            for (int i = 0; i < count; i++) {
                File f = new File(dir, "s" + i);
                if (!f.exists()) throw new Exception("Segment manquant " + i);
                try (InputStream in = new FileInputStream(f)) { int n; while ((n = in.read(b)) > 0) o.write(b, 0, n); }
            }
        }
        for (int i = 0; i < count; i++) new File(dir, "s" + i).delete();
        if (fmp4) return joined;
        File mp4 = new File(dir, "video.mp4");
        try {
            remux(joined, mp4);
            if (mp4.length() > joined.length() / 3) { joined.delete(); return mp4; }
        } catch (Exception e) { Esv.log("DL", "remise en MP4 impossible (" + e.getMessage() + ") : fichier .ts gardé"); }
        mp4.delete();
        return joined;
    }

    /** Morceaux déguisés (fausse image PNG/JPG devant le flux) : on coupe jusqu'au vrai début du MPEG-TS. */
    static byte[] stripDisguise(byte[] d) {
        if (d.length < 400 || d[0] == 0x47 && d[188] == 0x47) return d;
        int lim = Math.min(d.length - 377, 65536);
        for (int i = 1; i < lim; i++)
            if (d[i] == 0x47 && d[i + 188] == 0x47 && d[i + 376] == 0x47) return java.util.Arrays.copyOfRange(d, i, d.length);
        return d;
    }

    private static byte[] hex(String h) {
        if (h.length() % 2 == 1) h = "0" + h;
        byte[] b = new byte[16];
        int off = 16 - h.length() / 2;
        for (int i = 0; i < h.length() / 2 && off + i < 16; i++) if (off + i >= 0) b[off + i] = (byte) Integer.parseInt(h.substring(i * 2, i * 2 + 2), 16);
        return b;
    }

    /** .ts → .mp4 sans réencodage (MediaExtractor + MediaMuxer). */
    private static void remux(File in, File out) throws Exception {
        MediaExtractor ex = new MediaExtractor();
        ex.setDataSource(in.getAbsolutePath());
        MediaMuxer mux = new MediaMuxer(out.getAbsolutePath(), MediaMuxer.OutputFormat.MUXER_OUTPUT_MPEG_4);
        int n = ex.getTrackCount();
        int[] map = new int[n];
        int maxSize = 1 << 20;
        for (int i = 0; i < n; i++) {
            MediaFormat f = ex.getTrackFormat(i);
            String mime = f.getString(MediaFormat.KEY_MIME);
            map[i] = -1;
            if (mime != null && (mime.startsWith("video/") || mime.startsWith("audio/"))) {
                ex.selectTrack(i);
                map[i] = mux.addTrack(f);
                if (f.containsKey(MediaFormat.KEY_MAX_INPUT_SIZE)) maxSize = Math.max(maxSize, f.getInteger(MediaFormat.KEY_MAX_INPUT_SIZE));
            }
        }
        mux.start();
        ByteBuffer buf = ByteBuffer.allocate(Math.max(maxSize, 4 << 20));
        MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
        long first = -1;
        while (true) {
            int size = ex.readSampleData(buf, 0);
            if (size < 0) break;
            int t = ex.getSampleTrackIndex();
            long pts = ex.getSampleTime();
            if (first < 0) first = pts;
            if (t >= 0 && map[t] >= 0) {
                info.set(0, size, Math.max(0, pts - first), (ex.getSampleFlags() & MediaExtractor.SAMPLE_FLAG_SYNC) != 0 ? MediaCodec.BUFFER_FLAG_KEY_FRAME : 0);
                mux.writeSampleData(map[t], buf, info);
            }
            ex.advance();
        }
        mux.stop(); mux.release(); ex.release();
    }

    static double duration(File f) {
        MediaMetadataRetriever r = new MediaMetadataRetriever();
        try { r.setDataSource(f.getAbsolutePath()); String d = r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION); return d == null ? -1 : Long.parseLong(d) / 1000.0; }
        catch (Exception e) { return -1; }
        finally { try { r.release(); } catch (Exception ignored) {} }
    }

    public static String fileName(Job j, String ext) {
        String num = j.number >= 0 ? (j.number == Math.floor(j.number) ? String.format(Locale.ROOT, "%02d", (long) j.number) : String.valueOf(j.number)) : "";
        String t = j.series + (num.isEmpty() ? "" : " - Épisode " + num);
        if (j.title.length() > 0 && !j.title.matches("(?i)^(é|e)pisode\\s*\\d+.*") && !j.title.equalsIgnoreCase(j.series)) t += " - " + j.title;
        return Esv.sanitize(t) + ext;
    }

    /** Range le fichier dans Téléchargements/EpisodeSearchVideo/<Série>/. */
    private String publish(Job j, File f) throws Exception {
        String ext = f.getName().endsWith(".ts") ? ".ts" : ".mp4";
        String name = fileName(j, ext);
        String sub = "EpisodeSearchVideo/" + Esv.sanitize(j.series);
        if (Build.VERSION.SDK_INT >= 29) {
            ContentResolver cr = Esv.app.getContentResolver();
            ContentValues v = new ContentValues();
            v.put(MediaStore.Downloads.DISPLAY_NAME, name);
            v.put(MediaStore.Downloads.MIME_TYPE, ext.equals(".ts") ? "video/mp2t" : "video/mp4");
            v.put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/" + sub);
            v.put(MediaStore.Downloads.IS_PENDING, 1);
            Uri uri = cr.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, v);
            if (uri == null) throw new Exception("Impossible de créer le fichier dans Téléchargements");
            try (OutputStream o = cr.openOutputStream(uri); InputStream in = new FileInputStream(f)) {
                byte[] b = new byte[1 << 16]; int n; while ((n = in.read(b)) > 0) o.write(b, 0, n);
            }
            v.clear(); v.put(MediaStore.Downloads.IS_PENDING, 0);
            cr.update(uri, v, null, null);
            f.delete();
            return Environment.DIRECTORY_DOWNLOADS + "/" + sub + "/" + name + "|" + uri;
        }
        File dir = new File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), sub);
        dir.mkdirs();
        File dest = new File(dir, name);
        if (!f.renameTo(dest)) {
            try (InputStream in = new FileInputStream(f); OutputStream o = new FileOutputStream(dest)) { byte[] b = new byte[1 << 16]; int n; while ((n = in.read(b)) > 0) o.write(b, 0, n); }
            f.delete();
        }
        return dest.getAbsolutePath();
    }
}
