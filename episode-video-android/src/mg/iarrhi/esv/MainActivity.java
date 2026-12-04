package mg.iarrhi.esv;

import android.Manifest;
import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Bitmap;
import android.graphics.Color;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Message;
import android.text.InputType;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputMethodManager;
import android.webkit.CookieManager;
import android.webkit.URLUtil;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.ArrayAdapter;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Spinner;
import android.widget.TextView;
import android.widget.Toast;

import org.json.JSONArray;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.PrintWriter;
import java.io.StringWriter;
import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;

/** Navigateur à plusieurs fenêtres (panneau qui glisse, comme 1DM) + détection vidéo + « Télécharger tout ». */
public final class MainActivity extends Activity {
    private static final int[] QUALS = {360, 480, 720, 1080, 0};
    private static final String[] QUAL_TXT = {"360p", "480p", "720p", "1080p", "Meilleure"};

    private final class Tab {
        WebView web;
        final Media.Sniffer sniff = new Media.Sniffer();
        String title = "Nouvelle fenêtre", url = "";
        boolean home = true;
        Series.Result detected;
        String detectedUrl = "";
    }

    private final List<Tab> tabs = new ArrayList<>();
    private Tab cur;
    private FrameLayout root, workers, holder, fullscreen;
    private EditText urlBar;
    private TextView countBtn, dlBtn, starBtn, seriesBtn, qualBtn, statusLine;
    private View progress;
    private LinearLayout sheet, drawer, dlPanel, dlList;
    private TextView sheetInfo, sheetAll, sheetOne;
    private View scrim;
    private ScrollView homeView;
    private int bgPopups;
    private boolean autoRun;
    private View customView;
    private WebChromeClient.CustomViewCallback customCb;

    // ───────────────────────── démarrage ─────────────────────────

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        Esv.app = getApplicationContext();
        final Thread.UncaughtExceptionHandler prev = Thread.getDefaultUncaughtExceptionHandler();
        Thread.setDefaultUncaughtExceptionHandler((t, e) -> {
            try (PrintWriter w = new PrintWriter(new FileOutputStream(new File(getFilesDir(), "plantage.txt")))) {
                StringWriter sw = new StringWriter(); e.printStackTrace(new PrintWriter(sw));
                w.println("Episode Search Video " + version() + " • Android " + Build.VERSION.RELEASE + " • " + Build.MODEL);
                w.println(sw);
            } catch (Exception ignored) {}
            if (prev != null) prev.uncaughtException(t, e);
        });
        getWindow().setStatusBarColor(Esv.BG);
        getWindow().setNavigationBarColor(Esv.BG);
        getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        AdBlock.enabled = Esv.prefs().getBoolean("adblock", true);
        buildUi();
        Esv.UA = new WebSettings_UA(this).ua;
        Resolver.init(workers, 2);
        Downloader.get().onChange = this::onQueueChanged;
        String start = getIntent().getDataString();
        if (start == null) start = getIntent().getStringExtra("url");
        autoRun = getIntent().getBooleanExtra("auto", false);
        if (getIntent().hasExtra("popups")) Esv.prefs().edit().putString("popups", getIntent().getStringExtra("popups")).apply();
        newTab(start, true);
        askPermissions();
        showCrashIfAny();
        onQueueChanged();
        if (getIntent().getBooleanExtra("downloads", false)) showDownloads(true);
    }

    /** User-Agent du WebView (pour que le moteur de téléchargement se présente comme le navigateur). */
    private static final class WebSettings_UA { final String ua; WebSettings_UA(Activity a) { ua = WebSettings.getDefaultUserAgent(a); } }

    private String version() {
        try { return getPackageManager().getPackageInfo(getPackageName(), 0).versionName; } catch (Exception e) { return "?"; }
    }

    @Override protected void onNewIntent(Intent i) {
        super.onNewIntent(i);
        String panel = i.getStringExtra("panel");
        if (i.getBooleanExtra("downloads", false) || "downloads".equals(panel)) showDownloads(true);
        else if ("drawer".equals(panel)) { showDownloads(false); openDrawer(true); }
        else if ("choose".equals(panel)) { showDownloads(false); analyze(false); }
        else if ("workers".equals(panel)) { workers.setTranslationZ(Esv.dp(100)); } // test : montre les fenêtres de travail
        else if ("close".equals(panel)) { workers.setTranslationZ(0); showDownloads(false); if (drawer.getVisibility() == View.VISIBLE) openDrawer(false); }
        else if (i.getDataString() != null) { showDownloads(false); newTab(i.getDataString(), true); }
    }

    private void askPermissions() {
        List<String> p = new ArrayList<>();
        if (Build.VERSION.SDK_INT >= 23 && Build.VERSION.SDK_INT <= 28 && checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED) p.add(Manifest.permission.WRITE_EXTERNAL_STORAGE);
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission("android.permission.POST_NOTIFICATIONS") != PackageManager.PERMISSION_GRANTED) p.add("android.permission.POST_NOTIFICATIONS");
        if (!p.isEmpty() && Build.VERSION.SDK_INT >= 23) requestPermissions(p.toArray(new String[0]), 1);
    }

    private void showCrashIfAny() {
        File f = new File(getFilesDir(), "plantage.txt");
        if (!f.exists()) return;
        String txt;
        try { txt = new String(Esv.readAll(new FileInputStream(f), 200_000), "UTF-8"); } catch (Exception e) { txt = ""; }
        f.delete();
        final String t = txt;
        new AlertDialog.Builder(this).setTitle("L'appli s'est fermée la dernière fois")
                .setMessage("Le rapport peut être copié pour me l'envoyer.")
                .setPositiveButton("Copier le rapport", (d, w) -> copy(t)).setNegativeButton("OK", null).show();
    }

    private void copy(String t) {
        ((ClipboardManager) getSystemService(CLIPBOARD_SERVICE)).setPrimaryClip(ClipData.newPlainText("ESV", t));
        toast("Copié");
    }

    private void toast(String s) { Toast.makeText(this, s, Toast.LENGTH_SHORT).show(); }

    private int quality() { return Esv.prefs().getInt("quality", 720); }

    private String qualText(int q) { for (int i = 0; i < QUALS.length; i++) if (QUALS[i] == q) return QUAL_TXT[i]; return q + "p"; }

    // ───────────────────────── interface ─────────────────────────

    private static LinearLayout.LayoutParams lp(int w, int h, float weight) { LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(w, h); p.weight = weight; return p; }

    private TextView iconBtn(String s, View.OnClickListener l) {
        TextView t = Esv.text(this, s, 18, Esv.TEXT, true);
        t.setGravity(Gravity.CENTER);
        t.setBackground(Esv.round(Esv.CARD2, 10, 0));
        t.setOnClickListener(l);
        return t;
    }

    private void buildUi() {
        root = new FrameLayout(this);
        root.setBackgroundColor(Esv.BG);
        workers = new FrameLayout(this);
        root.addView(workers, new FrameLayout.LayoutParams(-1, -1));

        LinearLayout main = new LinearLayout(this);
        main.setOrientation(LinearLayout.VERTICAL);
        main.setBackgroundColor(Esv.BG);
        root.addView(main, new FrameLayout.LayoutParams(-1, -1));

        // barre du haut : ☰ • adresse • ★ • fenêtres • téléchargements
        LinearLayout top = new LinearLayout(this);
        top.setGravity(Gravity.CENTER_VERTICAL);
        top.setPadding(Esv.dp(8), Esv.dp(8), Esv.dp(8), Esv.dp(6));
        int s = Esv.dp(42);
        top.addView(iconBtn("☰", v -> openDrawer(true)), lp(s, s, 0));
        urlBar = new EditText(this);
        urlBar.setSingleLine(true);
        urlBar.setTextSize(14);
        urlBar.setTextColor(Esv.TEXT);
        urlBar.setHintTextColor(Esv.SUB);
        urlBar.setHint("Adresse ou titre à chercher");
        urlBar.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        urlBar.setImeOptions(EditorInfo.IME_ACTION_GO);
        urlBar.setSelectAllOnFocus(true);
        urlBar.setBackground(Esv.round(Esv.CARD, 21, Esv.LINE));
        urlBar.setPadding(Esv.dp(14), 0, Esv.dp(10), 0);
        urlBar.setOnEditorActionListener((v, a, e) -> { go(urlBar.getText().toString()); return true; });
        LinearLayout.LayoutParams ul = lp(0, s, 1); ul.setMargins(Esv.dp(6), 0, Esv.dp(6), 0);
        top.addView(urlBar, ul);
        starBtn = iconBtn("☆", v -> toggleFav());
        top.addView(starBtn, lp(Esv.dp(38), s, 0));
        countBtn = iconBtn("1", v -> openDrawer(true));
        countBtn.setTextSize(15);
        countBtn.setBackground(Esv.round(Esv.CARD2, 10, Esv.TEXT));
        LinearLayout.LayoutParams cl = lp(Esv.dp(38), s, 0); cl.setMargins(Esv.dp(6), 0, Esv.dp(6), 0);
        top.addView(countBtn, cl);
        dlBtn = iconBtn("↓", v -> showDownloads(true));
        top.addView(dlBtn, lp(Esv.dp(44), s, 0));
        main.addView(top);

        // options série toujours visibles
        HorizontalScrollView hs = new HorizontalScrollView(this);
        hs.setHorizontalScrollBarEnabled(false);
        LinearLayout row = new LinearLayout(this);
        row.setPadding(Esv.dp(8), 0, Esv.dp(8), Esv.dp(6));
        TextView an = chip("≣  Analyser la série", Esv.VIOLET, v -> analyze(false));
        seriesBtn = chip("↓↓  Toute la série", Esv.GREEN, v -> analyze(true));
        qualBtn = chip(qualText(quality()) + " ▾", Esv.CARD2, v -> chooseQuality());
        row.addView(an); row.addView(seriesBtn); row.addView(qualBtn);
        hs.addView(row);
        main.addView(hs);

        progress = new View(this);
        progress.setBackgroundColor(Esv.ACCENT);
        main.addView(progress, new LinearLayout.LayoutParams(0, Esv.dp(2)));

        holder = new FrameLayout(this);
        main.addView(holder, lp(-1, 0, 1));

        statusLine = Esv.text(this, "", 12, Esv.SUB, false);
        statusLine.setPadding(Esv.dp(12), Esv.dp(4), Esv.dp(12), Esv.dp(6));
        statusLine.setSingleLine(true);
        main.addView(statusLine);

        buildSheet();
        buildDrawer();
        buildDownloads();
        fullscreen = new FrameLayout(this);
        fullscreen.setBackgroundColor(Color.BLACK);
        fullscreen.setVisibility(View.GONE);
        root.addView(fullscreen, new FrameLayout.LayoutParams(-1, -1));
        setContentView(root);
    }

    private TextView chip(String s, int color, View.OnClickListener l) {
        TextView t = Esv.text(this, s, 14, 0xFFFFFFFF, true);
        t.setBackground(Esv.round(color, 18, 0));
        t.setPadding(Esv.dp(14), Esv.dp(9), Esv.dp(14), Esv.dp(9));
        t.setOnClickListener(l);
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(-2, -2);
        p.setMargins(0, 0, Esv.dp(8), 0);
        t.setLayoutParams(p);
        return t;
    }

    /** Panneau qui remonte du bas quand une vidéo est trouvée (comme 1DM). */
    private void buildSheet() {
        sheet = new LinearLayout(this);
        sheet.setOrientation(LinearLayout.VERTICAL);
        sheet.setBackground(Esv.round(Esv.CARD, 18, Esv.LINE));
        sheet.setPadding(Esv.dp(14), Esv.dp(12), Esv.dp(14), Esv.dp(14));
        sheet.setElevation(Esv.dp(12));
        LinearLayout head = new LinearLayout(this);
        head.setGravity(Gravity.CENTER_VERTICAL);
        sheetInfo = Esv.text(this, "", 14, Esv.TEXT, true);
        head.addView(sheetInfo, lp(0, -2, 1));
        TextView x = Esv.text(this, "✕", 18, Esv.SUB, true);
        x.setPadding(Esv.dp(12), Esv.dp(4), Esv.dp(4), Esv.dp(4));
        x.setOnClickListener(v -> sheet.setVisibility(View.GONE));
        head.addView(x);
        sheet.addView(head);
        sheetOne = Esv.button(this, "↓  Télécharger cette vidéo", Esv.ACCENT);
        sheetOne.setOnClickListener(v -> downloadCurrent());
        sheetAll = Esv.button(this, "↓↓  Télécharger tout", Esv.GREEN);
        sheetAll.setOnClickListener(v -> analyze(true));
        TextView pick = Esv.button(this, "Choisir les épisodes…", Esv.CARD2);
        pick.setOnClickListener(v -> analyze(false));
        for (TextView t : new TextView[]{sheetOne, sheetAll, pick}) {
            LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(-1, -2);
            p.setMargins(0, Esv.dp(10), 0, 0);
            sheet.addView(t, p);
        }
        FrameLayout.LayoutParams fp = new FrameLayout.LayoutParams(-1, -2, Gravity.BOTTOM);
        fp.setMargins(Esv.dp(8), 0, Esv.dp(8), Esv.dp(30));
        sheet.setVisibility(View.GONE);
        root.addView(sheet, fp);
    }

    // ───── panneau des fenêtres (glisse depuis la gauche) ─────
    private void buildDrawer() {
        scrim = new View(this);
        scrim.setBackgroundColor(0x99000000);
        scrim.setVisibility(View.GONE);
        scrim.setOnClickListener(v -> openDrawer(false));
        root.addView(scrim, new FrameLayout.LayoutParams(-1, -1));
        drawer = new LinearLayout(this);
        drawer.setOrientation(LinearLayout.VERTICAL);
        drawer.setBackgroundColor(Esv.CARD);
        drawer.setElevation(Esv.dp(16));
        drawer.setClickable(true);
        int w = Math.min(Esv.dp(340), (int) (getResources().getDisplayMetrics().widthPixels * 0.86));
        drawer.setVisibility(View.GONE);
        root.addView(drawer, new FrameLayout.LayoutParams(w, -1, Gravity.START));
    }

    private void openDrawer(boolean open) {
        hideKeyboard();
        if (open) {
            fillDrawer();
            scrim.setVisibility(View.VISIBLE);
            drawer.setVisibility(View.VISIBLE);
            drawer.setTranslationX(-drawer.getLayoutParams().width);
            drawer.animate().translationX(0).setDuration(180).start();
        } else {
            drawer.animate().translationX(-drawer.getWidth()).setDuration(160).withEndAction(() -> { drawer.setVisibility(View.GONE); scrim.setVisibility(View.GONE); }).start();
        }
    }

    private void fillDrawer() {
        drawer.removeAllViews();
        ScrollView sv = new ScrollView(this);
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        c.setPadding(Esv.dp(14), Esv.dp(18), Esv.dp(14), Esv.dp(18));
        sv.addView(c);
        drawer.addView(sv, new LinearLayout.LayoutParams(-1, -1));

        LinearLayout head = new LinearLayout(this);
        head.setGravity(Gravity.CENTER_VERTICAL);
        head.addView(Esv.text(this, "Fenêtres (" + tabs.size() + ")", 20, Esv.TEXT, true), lp(0, -2, 1));
        TextView plus = Esv.button(this, "+ Nouvelle", Esv.ACCENT);
        plus.setTextSize(14);
        plus.setOnClickListener(v -> { newTab(null, true); openDrawer(false); });
        head.addView(plus);
        c.addView(head);

        int found = 0;
        for (Tab t : tabs) {
            Media best = t.sniff.best();
            if (best != null) found++;
            LinearLayout r = new LinearLayout(this);
            r.setOrientation(LinearLayout.HORIZONTAL);
            r.setGravity(Gravity.CENTER_VERTICAL);
            r.setPadding(Esv.dp(12), Esv.dp(12), Esv.dp(6), Esv.dp(12));
            r.setBackground(Esv.round(t == cur ? 0xFF22305E : Esv.CARD2, 14, t == cur ? Esv.ACCENT : 0));
            LinearLayout txt = new LinearLayout(this);
            txt.setOrientation(LinearLayout.VERTICAL);
            TextView tt = Esv.text(this, t.home ? "Accueil" : t.title, 15, Esv.TEXT, true);
            tt.setSingleLine(true);
            txt.addView(tt);
            String st = t.home ? "Nouvelle fenêtre" : best != null ? "Vidéo trouvée • " + best.label() : Esv.host(t.url);
            TextView ss = Esv.text(this, st, 12, best != null ? Esv.GREEN : Esv.SUB, false);
            ss.setSingleLine(true);
            txt.addView(ss);
            r.addView(txt, lp(0, -2, 1));
            TextView x = Esv.text(this, "✕", 18, Esv.SUB, true);
            x.setPadding(Esv.dp(12), Esv.dp(6), Esv.dp(10), Esv.dp(6));
            x.setOnClickListener(v -> { closeTab(t); fillDrawer(); });
            r.addView(x);
            r.setOnClickListener(v -> { show(t); openDrawer(false); });
            LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(-1, -2);
            p.setMargins(0, Esv.dp(10), 0, 0);
            c.addView(r, p);
        }

        TextView all = Esv.button(this, "↓  Tout télécharger (" + found + " vidéo" + (found > 1 ? "s" : "") + " trouvée" + (found > 1 ? "s" : "") + ")", found > 0 ? Esv.GREEN : Esv.CARD2);
        all.setOnClickListener(v -> { downloadAllTabs(); openDrawer(false); });
        LinearLayout.LayoutParams ap = new LinearLayout.LayoutParams(-1, -2);
        ap.setMargins(0, Esv.dp(16), 0, 0);
        c.addView(all, ap);

        // pop-ups : arrière-plan / autoriser / bloquer
        TextView ph = Esv.text(this, "Fenêtres pop-up", 15, Esv.TEXT, true);
        ph.setPadding(0, Esv.dp(22), 0, Esv.dp(4));
        c.addView(ph);
        TextView pe = Esv.text(this, "Arrière-plan : la pub s'ouvre et se ferme toute seule, sans quitter ta vidéo.", 12, Esv.SUB, false);
        c.addView(pe);
        LinearLayout modes = new LinearLayout(this);
        modes.setPadding(0, Esv.dp(8), 0, 0);
        String cm = Esv.prefs().getString("popups", "bg");
        String[][] ms = {{"bg", "Arrière-plan"}, {"allow", "Autoriser"}, {"block", "Bloquer"}};
        for (String[] m : ms) {
            TextView b = Esv.text(this, m[1], 13, 0xFFFFFFFF, true);
            b.setGravity(Gravity.CENTER);
            b.setPadding(0, Esv.dp(10), 0, Esv.dp(10));
            b.setBackground(Esv.round(m[0].equals(cm) ? Esv.ACCENT : Esv.CARD2, 10, 0));
            b.setOnClickListener(v -> { Esv.prefs().edit().putString("popups", m[0]).apply(); fillDrawer(); });
            LinearLayout.LayoutParams p = lp(0, -2, 1);
            p.setMargins(0, 0, Esv.dp(6), 0);
            modes.addView(b, p);
        }
        c.addView(modes);

        String[][] links = {{"↓  Téléchargements", "dl"}, {"★  Favoris", "home"}, {"⚙  Réglages", "set"}, {"📋  Copier le journal", "log"}};
        for (String[] l : links) {
            TextView t = Esv.text(this, l[0], 15, Esv.TEXT, false);
            t.setPadding(Esv.dp(4), Esv.dp(14), 0, Esv.dp(4));
            t.setOnClickListener(v -> {
                openDrawer(false);
                switch (l[1]) {
                    case "dl": showDownloads(true); break;
                    case "home": newTab(null, true); break;
                    case "set": settings(); break;
                    default:
                        try { copy(new String(Esv.readAll(new FileInputStream(Esv.logFile()), 300_000), "UTF-8")); } catch (Exception e) { toast("Journal vide"); }
                }
            });
            c.addView(t);
        }
        TextView ver = Esv.text(this, "Episode Search Video " + version() + " • By Iarrhi", 11, Esv.SUB, false);
        ver.setPadding(Esv.dp(4), Esv.dp(20), 0, 0);
        c.addView(ver);
    }

    // ───────────────────────── fenêtres (onglets) ─────────────────────────

    @SuppressLint("SetJavaScriptEnabled")
    private WebView makeWeb(Tab t) {
        WebView w = new WebView(this);
        WebSettings s = w.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setSupportMultipleWindows(true);
        s.setJavaScriptCanOpenWindowsAutomatically(true);
        s.setMediaPlaybackRequiresUserGesture(false);
        s.setMixedContentMode(WebSettings.MIXED_CONTENT_ALWAYS_ALLOW);
        s.setLoadWithOverviewMode(true);
        s.setUseWideViewPort(true);
        s.setBuiltInZoomControls(true);
        s.setDisplayZoomControls(false);
        CookieManager.getInstance().setAcceptThirdPartyCookies(w, true);
        t.sniff.onChange = () -> { if (t == cur) refreshSheet(); };
        w.setWebViewClient(new WebViewClient() {
            @Override public WebResourceResponse shouldInterceptRequest(WebView v, WebResourceRequest r) {
                String u = r.getUrl().toString();
                if (AdBlock.blocked(u)) { AdBlock.blockedCount++; return new WebResourceResponse("text/plain", "utf-8", new ByteArrayInputStream(new byte[0])); }
                t.sniff.see(u, r.getRequestHeaders() != null ? r.getRequestHeaders().get("Referer") : "");
                return null;
            }

            @Override public boolean shouldOverrideUrlLoading(WebView v, WebResourceRequest r) {
                String u = r.getUrl().toString();
                if (!u.startsWith("http")) return true; // intent:, market: … (pubs)
                if (!r.isForMainFrame() || r.hasGesture() || t.url.isEmpty() || Esv.root(u).equals(Esv.root(t.url))) return false;
                // redirection vers un autre site sans toucher : pub
                String mode = Esv.prefs().getString("popups", "bg");
                if (mode.equals("allow")) return false;
                if (mode.equals("bg")) backgroundPopup(t, u);
                else status("Redirection bloquée : " + Esv.host(u));
                return true;
            }

            @Override public void onPageStarted(WebView v, String u, Bitmap f) {
                t.url = u; t.home = false;
                if (!Series.sameUrl(t.sniff.page, u)) t.sniff.reset(u);
                if (t == cur) { urlBar.setText(u); updateStar(); refreshSheet(); }
            }

            @Override public void onPageFinished(WebView v, String u) {
                rememberSite(u);
                t.url = u;
                t.title = v.getTitle() == null || v.getTitle().isEmpty() ? Esv.host(u) : v.getTitle();
                detectLater(t, u);
            }

            @Override public void doUpdateVisitedHistory(WebView v, String u, boolean reload) {
                // sites qui changent de vidéo sans recharger la page
                if (!u.equals(t.url)) { t.url = u; if (t == cur) urlBar.setText(u); detectLater(t, u); }
            }
        });
        w.setWebChromeClient(new WebChromeClient() {
            @Override public void onProgressChanged(WebView v, int p) {
                if (t != cur) return;
                ViewGroup.LayoutParams l = progress.getLayoutParams();
                l.width = p >= 100 ? 0 : root.getWidth() * p / 100;
                progress.setLayoutParams(l);
            }

            @Override public void onReceivedTitle(WebView v, String title) { t.title = title; }

            @Override public boolean onCreateWindow(WebView v, boolean dialog, boolean gesture, Message msg) {
                String mode = Esv.prefs().getString("popups", "bg");
                if (mode.equals("block")) { status("Pop-up bloquée"); return false; }
                WebView target;
                if (mode.equals("allow")) { Tab nt = newTab(null, false); nt.home = false; nt.url = "about:blank"; show(nt); target = nt.web; }
                else target = popupSink(t, true);
                ((WebView.WebViewTransport) msg.obj).setWebView(target);
                msg.sendToTarget();
                return true;
            }

            @Override public void onShowCustomView(View view, CustomViewCallback cb) {
                customView = view; customCb = cb;
                fullscreen.addView(view, new FrameLayout.LayoutParams(-1, -1));
                fullscreen.setVisibility(View.VISIBLE);
                getWindow().addFlags(WindowManager.LayoutParams.FLAG_FULLSCREEN);
            }

            @Override public void onHideCustomView() { exitFullscreen(); }
        });
        w.setDownloadListener((url, ua, cd, mime, len) -> {
            // fichier proposé par le site : direct dans la file
            String name = URLUtil.guessFileName(url, cd, mime);
            Media m = new Media(); m.url = url; m.kind = "mp4"; m.referer = t.url;
            Downloader.get().add(Series.cleanTitle(t.title, t.url), name, -1, t.url.isEmpty() ? url : t.url, "", quality(), m, false);
            toast("Ajouté : " + name);
        });
        return w;
    }

    private void exitFullscreen() {
        if (customView == null) return;
        fullscreen.removeAllViews();
        fullscreen.setVisibility(View.GONE);
        getWindow().clearFlags(WindowManager.LayoutParams.FLAG_FULLSCREEN);
        if (customCb != null) customCb.onCustomViewHidden();
        customView = null; customCb = null;
    }

    /** Fenêtre de pub ouverte en arrière-plan (invisible), écoutée puis fermée toute seule. */
    @SuppressLint("SetJavaScriptEnabled")
    private WebView popupSink(Tab t, boolean fromPopup) {
        WebView p = new WebView(this);
        p.getSettings().setJavaScriptEnabled(true);
        p.getSettings().setDomStorageEnabled(true);
        p.getSettings().setMediaPlaybackRequiresUserGesture(false);
        workers.addView(p, 0, new FrameLayout.LayoutParams(-1, -1));
        final boolean[] decided = {false};
        p.setWebViewClient(new WebViewClient() {
            @Override public WebResourceResponse shouldInterceptRequest(WebView v, WebResourceRequest r) {
                String u = r.getUrl().toString();
                if (AdBlock.blocked(u)) return new WebResourceResponse("text/plain", "utf-8", new ByteArrayInputStream(new byte[0]));
                t.sniff.see(u, t.url);
                return null;
            }

            @Override public void onPageStarted(WebView v, String u, Bitmap f) {
                if (decided[0] || u == null || !u.startsWith("http")) return;
                decided[0] = true;
                // 2e fenêtre du même site = la vraie vidéo : elle s'ouvre dans une fenêtre normale
                if (Esv.root(u).equals(Esv.root(t.url))) {
                    Esv.UI.post(() -> { destroySink(v); Tab nt = newTab(u, false); status("2e fenêtre du site ouverte dans « Fenêtres » : " + Esv.host(u)); fillCount(); });
                }
            }

            @Override public boolean shouldOverrideUrlLoading(WebView v, WebResourceRequest r) { return !r.getUrl().toString().startsWith("http"); }
        });
        bgPopups++;
        status("Pub ouverte et fermée en arrière-plan (" + bgPopups + ") • la vidéo reste ici");
        Esv.UI.postDelayed(() -> destroySink(p), fromPopup ? 30000 : 4000);
        return p;
    }

    private void backgroundPopup(Tab t, String url) {
        WebView p = popupSink(t, false);
        p.loadUrl(url);
    }

    private void destroySink(WebView p) {
        try { workers.removeView(p); p.stopLoading(); p.destroy(); } catch (Throwable ignored) {}
    }

    private Tab newTab(String url, boolean foreground) {
        Tab t = new Tab();
        t.web = makeWeb(t);
        tabs.add(t);
        if (url != null && url.length() > 0) { t.home = false; t.url = url; t.title = Esv.host(url); t.web.loadUrl(url); }
        if (foreground || cur == null) show(t);
        fillCount();
        return t;
    }

    private void show(Tab t) {
        cur = t;
        holder.removeAllViews();
        if (t.home && t.url.isEmpty()) holder.addView(homeView(), new FrameLayout.LayoutParams(-1, -1));
        else holder.addView(t.web, new FrameLayout.LayoutParams(-1, -1));
        urlBar.setText(t.url);
        updateStar();
        refreshSheet();
        updateSeriesBtn();
        fillCount();
    }

    private void closeTab(Tab t) {
        tabs.remove(t);
        try { t.web.stopLoading(); t.web.destroy(); } catch (Throwable ignored) {}
        if (tabs.isEmpty()) newTab(null, true);
        else if (t == cur) show(tabs.get(tabs.size() - 1));
        fillCount();
    }

    private void fillCount() { countBtn.setText(String.valueOf(tabs.size())); }

    private void go(String text) {
        hideKeyboard();
        String s = text.trim();
        if (s.isEmpty()) return;
        String url;
        if (s.matches("(?i)^https?://.*")) url = s;
        else if (!s.contains(" ") && s.matches("(?i)^[\\w.-]+\\.[a-z]{2,}(/.*)?$")) url = "https://" + s;
        else url = "https://www.google.com/search?q=" + Uri.encode(s + " streaming");
        if (cur.home) { cur.home = false; holder.removeAllViews(); holder.addView(cur.web, new FrameLayout.LayoutParams(-1, -1)); }
        cur.url = url;
        cur.web.loadUrl(url);
    }

    private void hideKeyboard() {
        try { ((InputMethodManager) getSystemService(INPUT_METHOD_SERVICE)).hideSoftInputFromWindow(urlBar.getWindowToken(), 0); urlBar.clearFocus(); } catch (Exception ignored) {}
    }

    private void status(String s) { statusLine.setText(s); }

    // ───── accueil + favoris ─────
    private List<String[]> favs() {
        List<String[]> l = new ArrayList<>();
        try {
            JSONArray a = new JSONArray(Esv.prefs().getString("favs", "[]"));
            for (int i = 0; i < a.length(); i++) l.add(new String[]{a.getJSONArray(i).getString(0), a.getJSONArray(i).getString(1)});
        } catch (Exception ignored) {}
        return l;
    }

    private void saveFavs(List<String[]> l) {
        JSONArray a = new JSONArray();
        for (String[] f : l) a.put(new JSONArray().put(f[0]).put(f[1]));
        Esv.prefs().edit().putString("favs", a.toString()).apply();
    }

    private void toggleFav() {
        if (cur == null || cur.url.isEmpty()) return;
        String site = Uri.parse(cur.url).getScheme() + "://" + Uri.parse(cur.url).getHost() + "/";
        List<String[]> l = favs();
        for (String[] f : l) if (f[1].equals(site)) { l.remove(f); saveFavs(l); updateStar(); toast("Retiré des favoris"); return; }
        l.add(new String[]{Esv.host(site), site});
        saveFavs(l);
        updateStar();
        toast("Ajouté aux favoris");
    }

    private void updateStar() {
        boolean on = false;
        if (cur != null && !cur.url.isEmpty()) for (String[] f : favs()) if (Esv.host(f[1]).equals(Esv.host(cur.url))) on = true;
        starBtn.setText(on ? "★" : "☆");
        starBtn.setTextColor(on ? Esv.ORANGE : Esv.TEXT);
    }

    private View homeView() {
        homeView = new ScrollView(this);
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        c.setPadding(Esv.dp(18), Esv.dp(26), Esv.dp(18), Esv.dp(26));
        homeView.addView(c);
        c.addView(Esv.text(this, "Episode Search Video", 24, Esv.TEXT, true));
        c.addView(Esv.text(this, "Ouvre un site, lance un épisode : la vidéo est détectée et toute la série peut être téléchargée.", 13, Esv.SUB, false));
        TextView fh = Esv.text(this, "★ Mes sites", 16, Esv.TEXT, true);
        fh.setPadding(0, Esv.dp(22), 0, Esv.dp(6));
        c.addView(fh);
        List<String[]> l = favs();
        if (l.isEmpty()) c.addView(Esv.text(this, "Ouvre un site puis touche ☆ en haut pour l'ajouter ici.", 13, Esv.SUB, false));
        for (String[] f : l) c.addView(siteRow(f[0], f[1], true));
        TextView paste = Esv.button(this, "📋  Coller mes sites (liste d'adresses)", Esv.CARD2);
        paste.setTextSize(14);
        paste.setOnClickListener(v -> pasteSites());
        LinearLayout.LayoutParams pp = new LinearLayout.LayoutParams(-1, -2);
        pp.setMargins(0, Esv.dp(10), 0, 0);
        c.addView(paste, pp);
        List<String> rec = recents();
        if (!rec.isEmpty()) {
            TextView rh = Esv.text(this, "🕘 Sites récents", 16, Esv.TEXT, true);
            rh.setPadding(0, Esv.dp(22), 0, Esv.dp(6));
            c.addView(rh);
            for (String u : rec) c.addView(siteRow(Esv.host(u), u, false));
        }
        TextView ph = Esv.text(this, "Sites gratuits et légaux", 16, Esv.TEXT, true);
        ph.setPadding(0, Esv.dp(22), 0, Esv.dp(6));
        c.addView(ph);
        String[][] pre = {{"YouTube", "https://m.youtube.com/"}, {"Dailymotion", "https://www.dailymotion.com/"}, {"Internet Archive (films libres)", "https://archive.org/details/movies"},
                {"Arte", "https://www.arte.tv/fr/"}, {"Google Vidéos", "https://www.google.com/search?tbm=vid&q=anime"}};
        for (String[] f : pre) c.addView(siteRow(f[0], f[1], false));
        return homeView;
    }

    private List<String> recents() {
        List<String> l = new ArrayList<>();
        try { JSONArray a = new JSONArray(Esv.prefs().getString("recents", "[]")); for (int i = 0; i < a.length(); i++) l.add(a.getString(i)); } catch (Exception ignored) {}
        return l;
    }

    /** Chaque site ouvert reste sur l'accueil (les 12 derniers), sans rien faire. */
    private void rememberSite(String u) {
        if (u == null || !u.startsWith("http") || u.contains("google.") || u.contains("duckduckgo.")) return;
        Uri x = Uri.parse(u);
        String site = x.getScheme() + "://" + x.getHost() + "/";
        List<String> l = recents();
        l.remove(site);
        l.add(0, site);
        while (l.size() > 12) l.remove(l.size() - 1);
        JSONArray a = new JSONArray();
        for (String s : l) a.put(s);
        Esv.prefs().edit().putString("recents", a.toString()).apply();
    }

    /** Colle une liste d'adresses (une par ligne, ou séparées par des espaces) → toutes dans « Mes sites ». */
    private void pasteSites() {
        EditText in = new EditText(this);
        in.setHint("https://site1…\nsite2.com…");
        in.setMinLines(4);
        try {
            ClipData cd = ((ClipboardManager) getSystemService(CLIPBOARD_SERVICE)).getPrimaryClip();
            if (cd != null && cd.getItemCount() > 0 && cd.getItemAt(0).getText() != null) in.setText(cd.getItemAt(0).getText());
        } catch (Exception ignored) {}
        new AlertDialog.Builder(this).setTitle("Coller mes sites").setView(in).setPositiveButton("Ajouter", (d, w) -> {
            List<String[]> l = favs();
            int n = 0;
            java.util.regex.Matcher m = java.util.regex.Pattern.compile("(?i)(https?://)?((?:[a-z0-9-]+\\.)+[a-z]{2,})(/[^\\s]*)?").matcher(in.getText().toString());
            while (m.find()) {
                String host = m.group(2).toLowerCase(Locale.ROOT);
                String site = "https://" + host + "/";
                boolean has = false;
                for (String[] f : l) if (Esv.host(f[1]).equals(host.replace("www.", ""))) has = true;
                if (!has) { l.add(new String[]{host.replace("www.", ""), site}); n++; }
            }
            saveFavs(l);
            toast(n + " site(s) ajouté(s)");
            if (cur != null && cur.home) show(cur);
        }).setNegativeButton("Annuler", null).show();
    }

    private View siteRow(String name, String url, boolean mine) {
        LinearLayout r = new LinearLayout(this);
        r.setOrientation(LinearLayout.VERTICAL);
        r.setPadding(Esv.dp(14), Esv.dp(12), Esv.dp(14), Esv.dp(12));
        r.setBackground(Esv.round(Esv.CARD, 12, 0));
        r.addView(Esv.text(this, name, 15, Esv.TEXT, true));
        r.addView(Esv.text(this, url, 12, Esv.SUB, false));
        r.setOnClickListener(v -> go(url));
        if (mine) r.setOnLongClickListener(v -> {
            new AlertDialog.Builder(this).setTitle("Retirer " + name + " ?").setPositiveButton("Retirer", (d, w) -> {
                List<String[]> l = favs();
                for (String[] f : l) if (f[1].equals(url)) { l.remove(f); break; }
                saveFavs(l);
                show(cur);
            }).setNegativeButton("Annuler", null).show();
            return true;
        });
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(-1, -2);
        p.setMargins(0, Esv.dp(8), 0, 0);
        r.setLayoutParams(p);
        return r;
    }

    // ───────────────────────── vidéo trouvée ─────────────────────────

    private void refreshSheet() {
        if (cur == null) return;
        Media best = cur.sniff.best();
        int n = cur.sniff.count();
        if (best == null || cur.home) { sheet.setVisibility(View.GONE); return; }
        if (best.looksReal()) Esv.learn(cur.url, best);
        sheetInfo.setText((best.looksReal() ? "Vidéo trouvée • vérifiée ✓\n" : best.checked ? "Vidéo trouvée\n" : "Vidéo trouvée • vérification…\n") + best.label() + (n > 1 ? "  (" + n + " flux)" : ""));
        int eps = cur.detected != null ? countFirstGroup(cur.detected) : 0;
        sheetAll.setText(eps >= 2 ? "↓↓  Télécharger tout (" + eps + " épisodes)" : "↓↓  Télécharger toute la série");
        if (sheet.getVisibility() != View.VISIBLE && !best.checked) return; // on attend la vérification
        if (sheet.getVisibility() != View.VISIBLE && Media.AD_URLS.contains(best.url)) return;
        if (sheet.getVisibility() != View.VISIBLE) {
            sheet.setVisibility(View.VISIBLE);
            sheet.setTranslationY(Esv.dp(300));
            sheet.animate().translationY(0).setDuration(220).start();
        }
    }

    private static int countFirstGroup(Series.Result r) {
        if (r.items.isEmpty()) return 0;
        String g = r.items.get(0).group; int n = 0;
        for (Series.Ep e : r.items) if (e.group.equals(g)) n++;
        return n;
    }

    private void updateSeriesBtn() {
        int n = cur != null && cur.detected != null ? countFirstGroup(cur.detected) : 0;
        seriesBtn.setText(n >= 2 ? "↓↓  Toute la série (" + n + ")" : "↓↓  Toute la série");
    }

    private double pageNumber(String url) {
        Double d = Series.episode(url);
        return d == null ? -1 : d;
    }

    private void downloadCurrent() {
        Media best = cur.sniff.best();
        if (best == null) { toast("Lance d'abord la vidéo"); return; }
        String series = cur.detected != null && !cur.detected.series.isEmpty() ? cur.detected.series : Series.cleanTitle(cur.title, cur.url);
        double num = pageNumber(cur.url);
        String title = num >= 0 ? "Épisode " + Series.fmt(num) : cur.title;
        Downloader.get().add(series, title, num, cur.url, "", quality(), best, false);
        toast("Ajouté à la file : " + series + (num >= 0 ? " • Ép. " + Series.fmt(num) : ""));
        sheet.setVisibility(View.GONE);
    }

    private void downloadAllTabs() {
        int n = 0;
        for (Tab t : tabs) {
            Media best = t.sniff.best();
            if (best == null || t.home) continue;
            double num = pageNumber(t.url);
            Downloader.get().add(Series.cleanTitle(t.title, t.url), num >= 0 ? "Épisode " + Series.fmt(num) : t.title, num, t.url, "", quality(), best, false);
            n++;
        }
        toast(n == 0 ? "Aucune vidéo trouvée dans les fenêtres" : n + " vidéo(s) ajoutée(s) à la file");
    }

    // ───────────────────────── séries ─────────────────────────

    private void detectLater(Tab t, String url) {
        t.detected = null;
        if (t == cur) updateSeriesBtn();
        for (int d : new int[]{1200, 3500, 6000}) {
            Esv.UI.postDelayed(() -> {
                if (!url.equals(t.url) || t.detected != null && t.detected.items.size() >= 2) return;
                t.web.evaluateJavascript(Esv.asset("SeriesJs.js"), r -> {
                    Series.Result res = Series.parse(r, url);
                    if (res.items.size() >= 2) {
                        t.detected = res; t.detectedUrl = url;
                        if (t == cur) { updateSeriesBtn(); refreshSheet(); status("Série détectée : " + res.series + " — " + countFirstGroup(res) + " épisodes"); }
                        if (autoRun && t == cur) { autoRun = false; analyze(true); }
                    }
                });
            }, d);
        }
    }

    /** Analyse la page ; « all » = tout mettre dans la file, sinon fenêtre de choix. */
    private void analyze(boolean all) {
        if (cur == null || cur.home) { toast("Ouvre d'abord la page de la série"); return; }
        final Tab t = cur;
        status("Analyse de la série…");
        t.web.evaluateJavascript(Esv.asset("SeriesJs.js"), r -> {
            Series.Result res = Series.parse(r, t.url);
            if (res.items.size() < 2 && t.detected != null && t.detectedUrl.equals(t.url)) res = t.detected;
            if (res.items.size() >= 2) { t.detected = res; afterAnalyze(t, res, all); return; }
            // page d'un seul épisode : on ouvre la page de la série qu'elle indique
            t.web.evaluateJavascript(Esv.asset("SeriesPageJs.js"), pr -> {
                String parent = Esv.unq(pr);
                if (!parent.startsWith("http")) {
                    if (t.sniff.best() != null) { downloadCurrent(); status("Pas de liste d'épisodes : la vidéo de cette page a été ajoutée"); }
                    else status("Aucune liste d'épisodes sur cette page (ouvre la page de la série)");
                    return;
                }
                status("Ouverture de la page de la série…");
                t.web.loadUrl(parent);
                Esv.UI.postDelayed(() -> t.web.evaluateJavascript(Esv.asset("SeriesJs.js"), r2 -> {
                    Series.Result res2 = Series.parse(r2, t.url);
                    if (res2.items.size() >= 1) { t.detected = res2; afterAnalyze(t, res2, all); }
                    else status("Aucune liste d'épisodes trouvée");
                }), 6000);
            });
        });
    }

    private void afterAnalyze(Tab t, Series.Result res, boolean all) {
        updateSeriesBtn();
        if (all) {
            String g = res.items.get(0).group;
            List<Series.Ep> pick = new ArrayList<>();
            for (Series.Ep e : res.items) if (e.group.equals(g)) pick.add(e);
            enqueue(t, res.series, pick, quality(), false);
        } else episodesDialog(t, res);
    }

    private void enqueue(Tab t, String series, List<Series.Ep> pick, int q, boolean paused) {
        Media curMedia = t.sniff.best();
        int n = 0;
        for (Series.Ep e : pick) {
            // l'épisode ouvert dans le navigateur garde la vidéo déjà trouvée
            Media m = e.clickRef.isEmpty() && Series.sameUrl(e.url, t.url) && curMedia != null && curMedia.looksReal() ? curMedia : null;
            Downloader.get().add(series, e.title, e.n, e.url, e.clickRef, q, m, paused);
            n++;
        }
        status(n + " épisode(s) de « " + series + " » ajouté(s) à la file");
        toast(n + " épisodes ajoutés • " + qualText(q));
        sheet.setVisibility(View.GONE);
    }

    private void episodesDialog(Tab t, Series.Result res) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        c.setPadding(Esv.dp(18), Esv.dp(8), Esv.dp(18), 0);
        EditText name = new EditText(this);
        name.setText(res.series);
        name.setSingleLine(true);
        c.addView(Esv.text(this, "Série", 12, 0xFF666666, false));
        c.addView(name);
        Spinner qs = new Spinner(this);
        qs.setAdapter(new ArrayAdapter<>(this, android.R.layout.simple_spinner_dropdown_item, QUAL_TXT));
        for (int i = 0; i < QUALS.length; i++) if (QUALS[i] == quality()) qs.setSelection(i);
        c.addView(qs);
        LinkedHashSet<String> groups = new LinkedHashSet<>();
        for (Series.Ep e : res.items) groups.add(e.group);
        final List<CheckBox> boxes = new ArrayList<>();
        LinearLayout list = new LinearLayout(this);
        list.setOrientation(LinearLayout.VERTICAL);
        double curNum = pageNumber(t.url);
        for (Series.Ep e : res.items) {
            CheckBox cb = new CheckBox(this);
            cb.setText((groups.size() > 1 ? "[" + e.group + "] " : "") + e.num() + " • " + e.title);
            cb.setChecked(groups.size() <= 1 || e.group.equals(res.items.get(0).group));
            cb.setTag(e);
            if (curNum >= 0 && e.n == curNum) cb.setTextColor(Esv.ACCENT);
            boxes.add(cb);
            list.addView(cb);
        }
        LinearLayout tools = new LinearLayout(this);
        TextView allB = Esv.text(this, "Tout", 14, Esv.ACCENT, true), none = Esv.text(this, "Aucun", 14, Esv.ACCENT, true);
        allB.setPadding(0, Esv.dp(8), Esv.dp(20), Esv.dp(8)); none.setPadding(0, Esv.dp(8), Esv.dp(20), Esv.dp(8));
        allB.setOnClickListener(v -> { for (CheckBox b : boxes) b.setChecked(true); });
        none.setOnClickListener(v -> { for (CheckBox b : boxes) b.setChecked(false); });
        tools.addView(allB); tools.addView(none);
        c.addView(tools);
        ScrollView sv = new ScrollView(this);
        sv.addView(list);
        c.addView(sv, new LinearLayout.LayoutParams(-1, Math.min(Esv.dp(380), Esv.dp(48) * res.items.size() + Esv.dp(10))));
        new AlertDialog.Builder(this).setTitle(res.items.size() + " épisodes détectés").setView(c)
                .setPositiveButton("Ajouter à la file", (d, w) -> {
                    List<Series.Ep> pick = new ArrayList<>();
                    for (CheckBox b : boxes) if (b.isChecked()) pick.add((Series.Ep) b.getTag());
                    int q = QUALS[qs.getSelectedItemPosition()];
                    if (!pick.isEmpty()) enqueue(t, Esv.sanitize(name.getText().toString()), pick, q, false);
                }).setNegativeButton("Annuler", null).show();
    }

    private void chooseQuality() {
        new AlertDialog.Builder(this).setTitle("Qualité des téléchargements").setItems(QUAL_TXT, (d, i) -> {
            Esv.prefs().edit().putInt("quality", QUALS[i]).apply();
            qualBtn.setText(QUAL_TXT[i] + " ▾");
        }).show();
    }

    private void settings() {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        c.setPadding(Esv.dp(20), Esv.dp(10), Esv.dp(20), 0);
        final String[] par = {"1", "2", "3", "4", "5"}, con = {"4", "8", "12", "16"}, ret = {"0", "1", "2", "3", "5"};
        Spinner sp = spinner(c, "Téléchargements en même temps", par, String.valueOf(Downloader.maxParallel()));
        Spinner sc = spinner(c, "Connexions par fichier", con, String.valueOf(Downloader.connections()));
        Spinner sr = spinner(c, "Nouveaux essais automatiques (autres sources)", ret, String.valueOf(Esv.prefs().getInt("retry", 3)));
        CheckBox ab = new CheckBox(this);
        ab.setText("Bloquer les pubs");
        ab.setChecked(Esv.prefs().getBoolean("adblock", true));
        c.addView(ab);
        TextView where = Esv.text(this, "Dossier : Téléchargements/EpisodeSearchVideo/<Série>", 12, 0xFF777777, false);
        where.setPadding(0, Esv.dp(10), 0, 0);
        c.addView(where);
        new AlertDialog.Builder(this).setTitle("Réglages").setView(c).setPositiveButton("OK", (d, w) -> {
            Esv.prefs().edit().putInt("parallel", Integer.parseInt(par[sp.getSelectedItemPosition()]))
                    .putInt("connections", Integer.parseInt(con[sc.getSelectedItemPosition()]))
                    .putInt("retry", Integer.parseInt(ret[sr.getSelectedItemPosition()]))
                    .putBoolean("adblock", ab.isChecked()).apply();
            AdBlock.enabled = ab.isChecked();
        }).setNegativeButton("Annuler", null).show();
    }

    private Spinner spinner(LinearLayout c, String label, String[] vals, String cur) {
        TextView t = Esv.text(this, label, 13, 0xFF666666, false);
        t.setPadding(0, Esv.dp(8), 0, 0);
        c.addView(t);
        Spinner s = new Spinner(this);
        s.setAdapter(new ArrayAdapter<>(this, android.R.layout.simple_spinner_dropdown_item, vals));
        for (int i = 0; i < vals.length; i++) if (vals[i].equals(cur)) s.setSelection(i);
        c.addView(s);
        return s;
    }

    // ───────────────────────── téléchargements ─────────────────────────

    private TextView dlSummary;

    private void buildDownloads() {
        dlPanel = new LinearLayout(this);
        dlPanel.setOrientation(LinearLayout.VERTICAL);
        dlPanel.setBackgroundColor(Esv.BG);
        dlPanel.setClickable(true);
        dlPanel.setVisibility(View.GONE);
        LinearLayout head = new LinearLayout(this);
        head.setGravity(Gravity.CENTER_VERTICAL);
        head.setPadding(Esv.dp(8), Esv.dp(10), Esv.dp(12), Esv.dp(6));
        head.addView(iconBtn("←", v -> showDownloads(false)), lp(Esv.dp(42), Esv.dp(42), 0));
        TextView title = Esv.text(this, "  Téléchargements", 20, Esv.TEXT, true);
        head.addView(title, lp(0, -2, 1));
        dlPanel.addView(head);
        dlSummary = Esv.text(this, "", 13, Esv.SUB, false);
        dlSummary.setPadding(Esv.dp(16), 0, Esv.dp(16), Esv.dp(8));
        dlPanel.addView(dlSummary);
        HorizontalScrollView hs = new HorizontalScrollView(this);
        hs.setHorizontalScrollBarEnabled(false);
        LinearLayout acts = new LinearLayout(this);
        acts.setPadding(Esv.dp(12), 0, Esv.dp(12), Esv.dp(8));
        acts.addView(chip("❚❚  Tout en pause", Esv.ORANGE, v -> Downloader.get().pauseAll()));
        acts.addView(chip("▶  Tout reprendre", Esv.GREEN, v -> Downloader.get().resumeAll()));
        acts.addView(chip("✕  Effacer l'historique", Esv.CARD2, v -> new AlertDialog.Builder(this).setTitle("Effacer l'historique ?")
                .setMessage("Les terminés et les erreurs disparaissent de la liste. Les fichiers téléchargés restent sur le téléphone.")
                .setPositiveButton("Effacer", (d, w) -> Downloader.get().clearHistory()).setNegativeButton("Annuler", null).show()));
        hs.addView(acts);
        dlPanel.addView(hs);
        ScrollView sv = new ScrollView(this);
        dlList = new LinearLayout(this);
        dlList.setOrientation(LinearLayout.VERTICAL);
        dlList.setPadding(Esv.dp(12), 0, Esv.dp(12), Esv.dp(20));
        sv.addView(dlList);
        dlPanel.addView(sv, lp(-1, 0, 1));
        root.addView(dlPanel, new FrameLayout.LayoutParams(-1, -1));
    }

    private void showDownloads(boolean on) {
        hideKeyboard();
        dlPanel.setVisibility(on ? View.VISIBLE : View.GONE);
        if (on) { dlPanel.bringToFront(); fillDownloads(); }
    }

    private long lastFill;

    private void onQueueChanged() {
        List<Downloader.Job> js = Downloader.get().snapshot();
        int act = 0;
        for (Downloader.Job j : js) if (j.state.equals(Downloader.DL) || j.state.equals(Downloader.FIND)) act++;
        dlBtn.setText(act > 0 ? "↓" + act : "↓");
        dlBtn.setBackground(Esv.round(act > 0 ? Esv.ACCENT : Esv.CARD2, 10, 0));
        if (dlPanel.getVisibility() == View.VISIBLE && System.currentTimeMillis() - lastFill > 700) fillDownloads();
    }

    private void fillDownloads() {
        lastFill = System.currentTimeMillis();
        List<Downloader.Job> js = Downloader.get().snapshot();
        int act = 0, wait = 0, done = 0, err = 0, pause = 0;
        for (Downloader.Job j : js) {
            if (j.state.equals(Downloader.DL) || j.state.equals(Downloader.FIND)) act++;
            else if (j.state.equals(Downloader.WAIT)) wait++;
            else if (j.state.equals(Downloader.DONE)) done++;
            else if (j.state.equals(Downloader.ERR)) err++;
            else pause++;
        }
        dlSummary.setText(act + " actifs • " + wait + " en attente • " + pause + " en pause • " + done + " terminés • " + err + " erreurs" + (Downloader.get().totalSpeed.get() > 0 ? " • " + Esv.size(Downloader.get().totalSpeed.get()) + "/s" : "") + " • pubs bloquées " + AdBlock.blockedCount);
        dlList.removeAllViews();
        if (js.isEmpty()) {
            TextView e = Esv.text(this, "Rien pour l'instant.\nOuvre un épisode : quand la vidéo est trouvée, touche « Télécharger cette vidéo » ou « Télécharger tout ».", 14, Esv.SUB, false);
            e.setPadding(Esv.dp(6), Esv.dp(30), Esv.dp(6), 0);
            dlList.addView(e);
        }
        for (int i = js.size() - 1; i >= 0; i--) dlList.addView(jobRow(js.get(i)));
    }

    private View jobRow(Downloader.Job j) {
        LinearLayout r = new LinearLayout(this);
        r.setOrientation(LinearLayout.VERTICAL);
        r.setPadding(Esv.dp(14), Esv.dp(12), Esv.dp(14), Esv.dp(12));
        r.setBackground(Esv.round(Esv.CARD, 14, 0));
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(-1, -2);
        p.setMargins(0, Esv.dp(10), 0, 0);
        r.setLayoutParams(p);
        TextView t = Esv.text(this, j.series + (j.number >= 0 ? " • Ép. " + Series.fmt(j.number) : ""), 15, Esv.TEXT, true);
        t.setSingleLine(true);
        r.addView(t);
        if (j.title.length() > 0 && !j.title.matches("(?i)^(é|e)pisode\\s*[\\d.]+$")) { TextView st = Esv.text(this, j.title, 12, Esv.SUB, false); st.setSingleLine(true); r.addView(st); }
        int color = j.state.equals(Downloader.DONE) ? Esv.GREEN : j.state.equals(Downloader.ERR) ? Esv.RED : j.state.equals(Downloader.PAUSE) ? Esv.ORANGE : j.state.equals(Downloader.FIND) ? Esv.VIOLET : Esv.ACCENT;
        // barre de progression
        FrameLayout bar = new FrameLayout(this);
        bar.setBackground(Esv.round(Esv.CARD2, 4, 0));
        View fill = new View(this);
        fill.setBackground(Esv.round(color, 4, 0));
        int pct = j.state.equals(Downloader.DONE) ? 100 : j.percent();
        bar.addView(fill, new FrameLayout.LayoutParams(0, -1));
        LinearLayout.LayoutParams bp = new LinearLayout.LayoutParams(-1, Esv.dp(7));
        bp.setMargins(0, Esv.dp(8), 0, Esv.dp(6));
        r.addView(bar, bp);
        bar.post(() -> { ViewGroup.LayoutParams l = fill.getLayoutParams(); l.width = bar.getWidth() * pct / 100; fill.setLayoutParams(l); });
        String info = j.state + (pct > 0 && !j.state.equals(Downloader.DONE) ? " • " + pct + "%" : "")
                + (j.total > 0 ? " • " + Esv.size(j.received) + " / " + Esv.size(j.total) : "")
                + (j.state.equals(Downloader.DL) && j.speed > 0 ? " • " + Esv.size(j.speed) + "/s" : "");
        r.addView(Esv.text(this, info, 12, color, true));
        String sub = j.state.equals(Downloader.ERR) ? j.error : j.state.equals(Downloader.DONE) ? j.target.split("\\|")[0] : j.phase;
        if (sub != null && sub.length() > 0) { TextView s = Esv.text(this, sub, 12, Esv.SUB, false); s.setMaxLines(3); r.addView(s); }
        LinearLayout acts = new LinearLayout(this);
        acts.setPadding(0, Esv.dp(8), 0, 0);
        if (j.state.equals(Downloader.DONE)) acts.addView(small("▶ Ouvrir", Esv.GREEN, v -> openFile(j)));
        else if (j.state.equals(Downloader.PAUSE) || j.state.equals(Downloader.ERR)) acts.addView(small(j.state.equals(Downloader.ERR) ? "↻ Réessayer" : "▶ Reprendre", Esv.GREEN, v -> Downloader.get().resume(j)));
        else acts.addView(small("❚❚ Pause", Esv.ORANGE, v -> Downloader.get().pause(j)));
        acts.addView(small("🗑 Retirer", Esv.CARD2, v -> new AlertDialog.Builder(this).setTitle("Retirer de la liste ?")
                .setMessage(j.state.equals(Downloader.DONE) ? "Le fichier reste sur le téléphone." : "Le téléchargement en cours est abandonné.")
                .setPositiveButton("Retirer", (d, w) -> Downloader.get().remove(j)).setNegativeButton("Annuler", null).show()));
        r.addView(acts);
        return r;
    }

    private TextView small(String s, int color, View.OnClickListener l) {
        TextView t = Esv.text(this, s, 13, 0xFFFFFFFF, true);
        t.setBackground(Esv.round(color, 10, 0));
        t.setPadding(Esv.dp(14), Esv.dp(8), Esv.dp(14), Esv.dp(8));
        t.setOnClickListener(l);
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(-2, -2);
        p.setMargins(0, 0, Esv.dp(8), 0);
        t.setLayoutParams(p);
        return t;
    }

    private void openFile(Downloader.Job j) {
        try {
            String[] parts = j.target.split("\\|");
            Uri u;
            if (parts.length > 1) u = Uri.parse(parts[1]);
            else {
                // Android 9 et moins : chemin de fichier → on passe par le MediaStore
                android.media.MediaScannerConnection.scanFile(this, new String[]{parts[0]}, null, null);
                u = Uri.parse("file://" + parts[0]);
                android.os.StrictMode.setVmPolicy(new android.os.StrictMode.VmPolicy.Builder().build());
            }
            Intent i = new Intent(Intent.ACTION_VIEW).setDataAndType(u, parts[0].endsWith(".ts") ? "video/mp2t" : "video/mp4").addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            startActivity(Intent.createChooser(i, "Ouvrir avec"));
        } catch (Exception e) { toast("Aucun lecteur vidéo trouvé"); }
    }

    // ───────────────────────── retour ─────────────────────────

    @Override public boolean onKeyDown(int code, KeyEvent e) {
        if (code != KeyEvent.KEYCODE_BACK) return super.onKeyDown(code, e);
        if (customView != null) { exitFullscreen(); return true; }
        if (drawer.getVisibility() == View.VISIBLE) { openDrawer(false); return true; }
        if (dlPanel.getVisibility() == View.VISIBLE) { showDownloads(false); return true; }
        if (sheet.getVisibility() == View.VISIBLE) { sheet.setVisibility(View.GONE); return true; }
        if (cur != null && !cur.home && cur.web.canGoBack()) { cur.web.goBack(); return true; }
        if (tabs.size() > 1) { closeTab(cur); return true; }
        return super.onKeyDown(code, e);
    }

    @Override protected void onDestroy() {
        Downloader.get().onChange = null;
        Resolver.release(workers);
        super.onDestroy();
    }
}
