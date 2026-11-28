using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using ChapterSearchPdf.Models;
using ChapterSearchPdf.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ChapterSearchPdf.UI;

public sealed class MainForm : ThemedForm
{
    public const string AppVersion = "5.0";

    [DllImport("user32.dll")] private static extern bool MessageBeep(uint type);

    private readonly AppSettings _settings;
    private readonly WebView2 _browser = new() { Dock = DockStyle.Fill };
    private readonly TextBox _url = new() { BorderStyle = BorderStyle.None, BackColor = Theme.Surface2, ForeColor = Theme.Text, Font = new Font("Segoe UI", 10.5f), Dock = DockStyle.Fill };
    private readonly HeaderBar _header = new();
    private readonly QueueListView _queue = new() { Dock = DockStyle.Fill };
    private readonly Label _detail = Ui.Label("Sélectionne une tâche pour voir ses détails. Clic droit = toutes les actions.", Theme.Small, Theme.Muted, DockStyle.Bottom);
    private readonly Label _footerLeft = Ui.Label("", Theme.Small, Theme.Muted, DockStyle.Fill);
    private readonly Label _footerRight = Ui.Label("", Theme.Small, Theme.Muted, DockStyle.Right);
    private readonly StatChip _chipActive = new("Actifs", Theme.Accent), _chipQueued = new("En attente", Color.FromArgb(120, 134, 170)),
        _chipPaused = new("En pause", Theme.Orange), _chipSaved = new("Terminés", Theme.Green), _chipErrors = new("Erreurs", Theme.Red);
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 700 };
    private readonly CpuMonitor _cpu = new();
    private readonly NotifyIcon _tray = new();
    private readonly SplitContainer _split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterWidth = 5, FixedPanel = FixedPanel.Panel2 };
    private readonly List<Control> _needsEngine = new();
    private readonly ToolTip _tips = new() { InitialDelay = 400, ReshowDelay = 100 };

    private ModernButton _star = null!;
    private ModernButton _pauseToggle = null!;
    private RendererPool? _renderers;
    private DownloadManager? _downloads;
    private MultiSiteSearchService? _search;
    private readonly LibraryStore _library = new();
    private FollowService? _follow;
    private ModernButton _libBtn = null!;
    private bool _closing, _refreshPending, _busy;
    private long _lastBytes;
    private DateTime _lastSample = DateTime.Now;
    private double _globalSpeed;
    private DateTime _lastBalloon = DateTime.MinValue;

    public MainForm()
    {
        _settings = SettingsStore.Load();
        Text = "Chapter Search PDF V5";
        MinimumSize = new Size(1180, 680);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        Load += (_, _) =>
        {
            // taille en pixels réels, appliquée après la mise à l'échelle automatique
            var area = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(Math.Max(_settings.WindowWidth, MinimumSize.Width), area.Width), Math.Min(Math.Max(_settings.WindowHeight, MinimumSize.Height), area.Height));
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            if (_settings.WindowMaximized) WindowState = FormWindowState.Maximized;
        };

        BuildUi();
        BuildTray();
        SetEngineReady(false);

        Shown += async (_, _) =>
        {
            ApplySplitter();
            await InitializeAsync();
        };
        FormClosing += OnClosing;
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized && _settings.MinimizeToTray)
            {
                Hide();
                ShowBalloon("Toujours actif", "Les téléchargements continuent en arrière-plan.");
            }
        };
        _uiTimer.Tick += (_, _) => RefreshQueueAndMetrics();
    }

    // ═════════════════════════ Construction de l'interface ═════════════════════════

    private void BuildUi()
    {
        // ── Barre de navigation
        var nav = new TableLayoutPanel { Dock = DockStyle.Top, Height = 50, ColumnCount = 11, Padding = new Padding(10, 7, 10, 5), BackColor = Theme.Surface };
        for (int i = 0; i < 11; i++) nav.ColumnStyles.Add(i == 4 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
        var back = IconBtn(Glyph.Back, "Page précédente (Alt+←)", () => { if (_browser.CanGoBack) _browser.GoBack(); });
        var fwd = IconBtn(Glyph.Forward, "Page suivante (Alt+→)", () => { if (_browser.CanGoForward) _browser.GoForward(); });
        var reload = IconBtn(Glyph.Refresh, "Recharger (F5)", () => _browser.Reload());
        var home = IconBtn(Glyph.Home, "Accueil (réglable dans Paramètres ou le menu Favoris)", () => { if (string.IsNullOrWhiteSpace(_settings.HomeUrl)) ShowStartPage(); else Navigate(_settings.HomeUrl); });
        var urlBox = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 10, 4), Margin = new Padding(6, 3, 6, 3), Height = 34 };
        urlBox.Controls.Add(_url);
        var go = new ModernButton("Ouvrir", Glyph.Go, Theme.Accent);
        go.Click += (_, _) => Navigate(_url.Text);
        _star = IconBtn(Glyph.Star, "Ajouter / retirer des favoris", ToggleFavorite);
        var favs = IconBtn(Glyph.List, "Mes favoris", () => ShowFavoritesMenu(null));
        var hist = IconBtn(Glyph.History, "Historique", ShowHistoryMenu);
        var navSettings = IconBtn(Glyph.Settings, "Paramètres (Ctrl+,)", OpenSettings);
        var navAbout = IconBtn(Glyph.Info, "À propos et raccourcis (F1)", () => { using var f = new AboutForm(); f.ShowDialog(this); });
        nav.Controls.AddRange(new Control[] { back, fwd, reload, home, urlBox, go, _star, favs, hist, navSettings, navAbout });
        _url.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Navigate(_url.Text); } };
        _url.Enter += (_, _) => BeginInvoke(new Action(() => _url.SelectAll()));

        // ── Barre d'actions
        var actions = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = Theme.Surface, Padding = new Padding(10, 6, 10, 8) };
        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = false, BackColor = Theme.Surface };
        var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Surface };
        var bPdf = new ModernButton("PDF du chapitre", Glyph.Pdf, Theme.Accent, 38);
        var bSeries = new ModernButton("Analyser la série", Glyph.List, Theme.Violet, 38);
        var bNext = new ModernButton("Télécharger la suite", Glyph.FastForward, Theme.Green, 38);
        var bSearch = new ModernButton("Rechercher", Glyph.Search, Theme.Surface3, 38);
        var bAdd = new ModernButton("Ajouter URL", Glyph.Add, Theme.Surface3, 38);
        var bFolder = new ModernButton("", Glyph.Folder, Theme.Surface3, 38);
        var bFollow = new ModernButton("Suivre", Glyph.Star, Theme.Orange, 38);
        _libBtn = new ModernButton("Bibliothèque", "\uE8F1", Theme.Surface3, 38);
        bPdf.Click += async (_, _) => await AddCurrentChapterAsync();
        bSeries.Click += async (_, _) => await AnalyzeSeriesAsync(addDirectly: false);
        bNext.Click += async (_, _) => await AnalyzeSeriesAsync(addDirectly: true);
        bSearch.Click += (_, _) => OpenSearch();
        bAdd.Click += (_, _) => OpenAddUrls();
        bFolder.Click += (_, _) => OpenFolder(_settings.DownloadFolder);
        bFollow.Click += async (_, _) => await FollowCurrentAsync();
        _libBtn.Click += (_, _) => OpenLibrary(false);
        _tips.SetToolTip(bPdf, "Ajoute le chapitre affiché à la file (Ctrl+D)");
        _tips.SetToolTip(bSeries, "Détecte tous les chapitres de la série et te laisse choisir (Ctrl+E)");
        _tips.SetToolTip(bNext, "Ajoute ce chapitre et tous les suivants (Ctrl+Maj+D)");
        _tips.SetToolTip(bSearch, "Cherche une série sur plusieurs sites à la fois (Ctrl+F)");
        _tips.SetToolTip(bAdd, "Colle une liste d'URL de chapitres");
        _tips.SetToolTip(bFolder, "Ouvre le dossier des PDF (Ctrl+O)");
        _tips.SetToolTip(bFollow, "Suivre la série de cette page : les nouveaux chapitres seront détectés");
        _tips.SetToolTip(_libBtn, "Tes chapitres téléchargés et tes séries suivies (Ctrl+B)");
        _needsEngine.AddRange(new Control[] { bPdf, bSeries, bNext, bSearch, bAdd, bFollow });
        left.Controls.AddRange(new Control[] { bPdf, bSeries, bNext, bFollow, Spacer(8), bSearch, bAdd, _libBtn, bFolder });
        actions.Controls.Add(left);
        actions.Controls.Add(right);

        // ── Panneau de la file
        var queuePanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(10, 6, 10, 8) };
        var titleRow = new Panel { Dock = DockStyle.Top, Height = 34, BackColor = Theme.Surface };
        var title = Ui.Label("File de téléchargement", Theme.H2, Theme.Text, DockStyle.Fill);
        title.TextAlign = ContentAlignment.MiddleLeft;
        _pauseToggle = new ModernButton("Tout mettre en pause", Glyph.Pause, Theme.Orange, 30) { Dock = DockStyle.Right };
        _pauseToggle.Click += (_, _) => ToggleGlobalPause();
        titleRow.Controls.Add(title);
        titleRow.Controls.Add(_pauseToggle);

        var chips = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 54, WrapContents = false, BackColor = Theme.Surface, Padding = new Padding(0, 2, 0, 0) };
        chips.Controls.AddRange(new Control[] { _chipActive, _chipQueued, _chipPaused, _chipSaved, _chipErrors });
        chips.Resize += (_, _) =>
        {
            int w = Math.Max(70, (chips.ClientSize.Width - 32) / 5);
            foreach (Control c in chips.Controls) c.Width = w;
        };

        var global = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, BackColor = Theme.Surface, Padding = new Padding(0, 2, 0, 2) };
        global.Controls.AddRange(new Control[]
        {
            SmallBtn("Tout arrêter", Glyph.Stop, () => _downloads?.StopAll(), "Arrête tout (les pages déjà reçues sont gardées)"),
            SmallBtn("Réessayer erreurs", Glyph.Retry, () => _downloads?.RetryErrors(), "Relance les tâches en erreur"),
            SmallBtn("Effacer terminés", Glyph.Clear, () => _downloads?.ClearFinished(), "Retire de la liste les chapitres terminés (les PDF restent)")
        });

        var jobBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, BackColor = Theme.Surface, Padding = new Padding(0, 4, 0, 0) };
        jobBar.Controls.AddRange(new Control[]
        {
            SmallBtn("Pause", Glyph.Pause, () => ForSelected(id => _downloads?.Pause(id)), "Met en pause (Espace)", Theme.Orange),
            SmallBtn("Reprendre", Glyph.Play, () => ForSelected(id => _downloads?.Resume(id)), "Reprend là où ça s'était arrêté (Espace)", Theme.Green),
            SmallBtn("Arrêter", Glyph.Stop, () => ForSelected(id => _downloads?.Stop(id)), "Arrête et garde les pages reçues"),
            SmallBtn("Recommencer", Glyph.Retry, () => ForSelected(id => _downloads?.Retry(id)), "Repart de zéro"),
            SmallBtn("", Glyph.Top, () => { if (_downloads != null) _downloads.MoveToTop(_queue.SelectedIds()); }, "Télécharger en priorité (en tête de file)"),
            SmallBtn("", Glyph.Up, () => ForSelected(id => _downloads?.MoveBy(id, -1)), "Monter"),
            SmallBtn("", Glyph.Down, () => ForSelected(id => _downloads?.MoveBy(id, +1), reverse: true), "Descendre"),
            SmallBtn("Ouvrir le PDF", Glyph.Open, OpenSelectedPdf, "Ouvre le PDF terminé (double-clic)"),
            SmallBtn("Dossier", Glyph.Folder, OpenSelectedFolder, "Ouvre le dossier du chapitre"),
            SmallBtn("Supprimer", Glyph.Delete, () => RemoveSelected(false), "Retire de la file (Suppr)", Theme.Blend(Theme.Red, Theme.Surface, 0.45))
        });
        _detail.Height = 38;
        _detail.Padding = new Padding(2, 4, 2, 0);
        _detail.AutoEllipsis = true;

        _queue.SelectedIndexChanged += (_, _) => UpdateDetail();
        _queue.VirtualItemsSelectionRangeChanged += (_, _) => UpdateDetail();
        _queue.DoubleClick += (_, _) => OpenSelectedPdf();
        _queue.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowQueueMenu(e.Location); };
        _queue.KeyDown += OnQueueKeyDown;

        var listFrame = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(1, 6, 1, 6), FillColor = Theme.Surface, Radius = 10, Margin = new Padding(0, 4, 0, 4) };
        listFrame.Controls.Add(_queue);

        queuePanel.Controls.Add(listFrame);
        queuePanel.Controls.Add(jobBar);
        queuePanel.Controls.Add(_detail);
        queuePanel.Controls.Add(global);
        queuePanel.Controls.Add(chips);
        queuePanel.Controls.Add(titleRow);

        _split.BackColor = Theme.Border;
        _split.Panel1.BackColor = Theme.Bg;
        _split.Panel2.BackColor = Theme.Surface;
        _split.Panel1.Controls.Add(_browser);
        _split.Panel2.Controls.Add(queuePanel);

        // ── Pied de page
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 28, BackColor = Theme.Surface, Padding = new Padding(12, 0, 12, 0) };
        _footerLeft.TextAlign = ContentAlignment.MiddleLeft;
        _footerRight.TextAlign = ContentAlignment.MiddleRight;
        _footerRight.Width = 520;
        footer.Controls.Add(_footerLeft);
        footer.Controls.Add(_footerRight);
        footer.Paint += (_, e) => { using var p = new Pen(Theme.Border); e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };

        Controls.Add(_split);
        Controls.Add(footer);
        Controls.Add(actions);
        Controls.Add(nav);
        Controls.Add(_header);
    }

    private static Control Spacer(int w) => new Panel { Width = w, Height = 10, BackColor = Color.Transparent, Margin = Padding.Empty };

    private ModernButton IconBtn(string glyph, string tip, Action click)
    {
        var b = new ModernButton("", glyph, Theme.Surface3, 34) { Margin = new Padding(2, 3, 2, 3) };
        b.Click += (_, _) => click();
        _tips.SetToolTip(b, tip);
        return b;
    }

    private ModernButton SmallBtn(string text, string glyph, Action click, string tip, Color? accent = null)
    {
        var b = new ModernButton(text, glyph, accent ?? Theme.Surface3, 32) { Font = Theme.Body, Margin = new Padding(2) };
        b.Click += (_, _) => click();
        _tips.SetToolTip(b, tip);
        return b;
    }

    private void BuildTray()
    {
        _tray.Icon = Theme.AppIcon;
        _tray.Text = "Chapter Search PDF V5";
        _tray.Visible = true;
        var menu = DarkMenuRenderer.Create();
        menu.Items.Add("Afficher", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Tout mettre en pause", null, (_, _) => _downloads?.PauseAll());
        menu.Items.Add("Tout reprendre", null, (_, _) => _downloads?.ResumeAll());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quitter", null, (_, _) => { RestoreFromTray(); Close(); });
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => RestoreFromTray();
        _tray.BalloonTipClicked += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ApplySplitter()
    {
        try
        {
            _split.Panel1MinSize = 400;
            _split.Panel2MinSize = 430;
            int d = _settings.SplitterDistance > 0 ? _settings.SplitterDistance : _split.Width - Math.Max(560, (int)(_split.Width * 0.36));
            _split.SplitterDistance = Math.Clamp(d, _split.Panel1MinSize, Math.Max(_split.Panel1MinSize, _split.Width - _split.Panel2MinSize - _split.SplitterWidth));
        }
        catch { }
    }

    // ═════════════════════════ Démarrage ═════════════════════════

    private async Task InitializeAsync()
    {
        try
        {
            AppPaths.Ensure();
            _header.SetStatus("Démarrage du navigateur…", Theme.Orange);
            StartupLogger.Log("INIT", "MainForm V5 visible");
            try
            {
                StartupLogger.Log("WEBVIEW2", "Runtime=" + CoreWebView2Environment.GetAvailableBrowserVersionString());
            }
            catch (Exception ex)
            {
                StartupLogger.Log("WEBVIEW2-MISSING", ex);
                _header.SetStatus("WebView2 absent", Theme.Red);
                MessageBox.Show(this, "Microsoft Edge WebView2 Runtime est absent ou endommagé.\n\nInstalle-le depuis le site de Microsoft (« WebView2 Runtime Evergreen »), puis relance l'application.\n\nJournal : " + StartupLogger.LogFile,
                    "WebView2 requis", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewData, new CoreWebView2EnvironmentOptions("--autoplay-policy=user-gesture-required"));
            await _browser.EnsureCoreWebView2Async(env);
            var core = _browser.CoreWebView2;
            core.Settings.UserAgent = RendererPool.AndroidUserAgent;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SourceChanged += (_, _) => BeginInvoke(new Action(() => { string src = _browser.Source?.ToString() ?? ""; if (!_url.Focused) _url.Text = src.StartsWith("about:") || src.StartsWith("data:") ? "" : src; UpdateStar(); }));
            core.NavigationStarting += (_, _) => BeginInvoke(new Action(() => _header.SetStatus("Chargement…", Theme.Orange)));
            core.NavigationCompleted += (_, e) => BeginInvoke(new Action(() =>
            {
                if (e.IsSuccess)
                {
                    _header.SetStatus("Page chargée • prêt", Theme.Green);
                    AddHistory(_browser.Source?.ToString());
                }
                else _header.SetStatus($"Erreur page : {e.WebErrorStatus}", Theme.Red);
            }));
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true; // pas de fenêtres pop-up : on ouvre dans la même vue
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) return;
                string curHost = _browser.Source?.Host ?? "";
                bool sameSite = curHost.Length > 0 && (u.Host.EndsWith(curHost.Replace("www.", ""), StringComparison.OrdinalIgnoreCase));
                if (!_settings.BlockAds || sameSite) core.Navigate(u.AbsoluteUri);
                else BeginInvoke(new Action(() => _header.SetStatus("Pop-up bloquée : " + u.Host, Theme.Orange)));
            };
            if (_settings.BlockAds) InstallAdBlock(core, env);
            // Raccourcis clavier même quand la page web a le focus
            await core.AddScriptToExecuteOnDocumentCreatedAsync(@"window.addEventListener('keydown',function(e){var k=(e.key||'').toLowerCase();
if((e.ctrlKey&&['d','e','f','l','o','p','b',','].indexOf(k)>=0)||k==='f1'){e.preventDefault();e.stopPropagation();
try{window.chrome.webview.postMessage('csp-key:'+(e.ctrlKey?'c':'')+(e.shiftKey?'s':'')+':'+k);}catch(_){}}},true);");
            core.WebMessageReceived += (_, e) =>
            {
                string msg;
                try { msg = e.TryGetWebMessageAsString(); } catch { return; }
                if (msg.StartsWith("csp-key:")) BeginInvoke(new Action(() => RunShortcut(msg.Substring(8))));
            };

            if (string.IsNullOrWhiteSpace(_settings.HomeUrl)) ShowStartPage(); else Navigate(_settings.HomeUrl);

            _header.SetStatus("Préparation des moteurs d'analyse…", Theme.Orange);
            _renderers = new RendererPool(this, _settings.RendererCount, env);
            try { await _renderers.InitializeAsync(); }
            catch (Exception ex)
            {
                StartupLogger.Log("RENDERER-POOL", ex);
                _renderers = new RendererPool(this, 1, env);
                await _renderers.InitializeAsync();
            }

            _downloads = new DownloadManager(_renderers, _settings, _library);
            _downloads.Changed += () =>
            {
                if (_closing || !IsHandleCreated || _refreshPending) return;
                _refreshPending = true;
                BeginInvoke(new Action(() => { _refreshPending = false; RefreshQueueAndMetrics(); }));
            };
            _downloads.JobSaved += job => BeginInvoke(new Action(() => OnJobSaved(job)));
            _downloads.QueueDrained += (saved, errors) => BeginInvoke(new Action(() => OnQueueDrained(saved, errors)));
            _search = new MultiSiteSearchService();
            _follow = new FollowService(_renderers, _library, _downloads, _settings);
            _follow.NewChapters += (s, n, auto) => BeginInvoke(new Action(() =>
            {
                ShowBalloon($"{n} nouveau(x) chapitre(s)", auto ? $"{s.Name} : ajouté(s) à la file." : $"{s.Name} : ouvre la Bibliothèque pour les télécharger.", force: true);
                _header.SetStatus($"{s.Name} : {n} nouveau(x) chapitre(s)", Theme.Green);
                UpdateLibraryBadge();
            }));
            _library.Changed += () => { if (IsHandleCreated && !_closing) BeginInvoke(new Action(UpdateLibraryBadge)); };
            UpdateLibraryBadge();
            _lastBytes = _downloads.TotalBytes;
            _uiTimer.Start();
            SetEngineReady(true);
            _header.SetStatus($"Prêt • {_settings.MaxParallel} téléchargements • {_settings.RendererCount} moteurs", Theme.Green);
            RefreshQueueAndMetrics();
            StartupLogger.Log("INIT", "Prêt");
            // ouverture directe d'une fenêtre (tests automatiques / raccourci de démarrage)
            string? open = Environment.GetEnvironmentVariable("CSP_OPEN");
            if (!string.IsNullOrEmpty(open))
                BeginInvoke(new Action(() =>
                {
                    switch (open)
                    {
                        case "library": OpenLibrary(false, false); break;
                        case "follow": OpenLibrary(true); break;
                        case "settings": OpenSettings(); break;
                        case "sources": using (var sf = new SourcesForm(_settings)) sf.ShowDialog(this); break;
                        case "search": OpenSearch("solo leveling"); break;
                    }
                }));
        }
        catch (Exception ex)
        {
            StartupLogger.Log("INIT-FAILED", ex);
            _header.SetStatus("Initialisation impossible", Theme.Red);
            MessageBox.Show(this, ex.Message + "\n\nJournal : " + StartupLogger.LogFile, "Chapter Search PDF V5", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowStartPage()
    {
        if (_browser.CoreWebView2 == null) return;
        string favs = string.Join("", _settings.Favorites.Take(8).Select(f =>
            $"<a class='fav' href='{System.Net.WebUtility.HtmlEncode(f.Url)}'>★ {System.Net.WebUtility.HtmlEncode(Trim(f.Name, 48))}</a>"));
        string html = @"<!doctype html><html lang='fr'><meta charset='utf-8'><style>
body{margin:0;font-family:'Segoe UI',sans-serif;background:radial-gradient(circle at 30% 10%,#1b1f4a,#080c16 60%);color:#e8ecf7;display:flex;min-height:100vh;align-items:center;justify-content:center}
.c{max-width:620px;padding:32px;text-align:center}h1{font-weight:600;font-size:30px;margin:12px 0 4px}
.s{color:#8a96b5;margin-bottom:28px}.g{display:grid;grid-template-columns:1fr 1fr;gap:12px;text-align:left}
.t{background:#131b2e;border:1px solid #24304c;border-radius:12px;padding:14px}.t b{display:block;margin-bottom:4px}
.t span{color:#8a96b5;font-size:13px}.k{background:#24304c;border-radius:5px;padding:1px 6px;font-size:12px}
.fav{display:inline-block;margin:6px 4px;padding:8px 12px;border-radius:18px;background:#1b253d;color:#cfd6ff;text-decoration:none;font-size:13px}
.logo{width:84px;height:84px;border-radius:20px;background:linear-gradient(135deg,#4865ff,#8b3dff);display:inline-flex;align-items:center;justify-content:center;font-size:40px}
</style><div class='c'><div class='logo'>📖</div><h1>Chapter Search PDF</h1><div class='s'>V5 • By Iarrhi</div>
<div class='g'>
<div class='t'><b>🔎 Chercher une série</b><span>Tape son nom dans la barre d'adresse puis Entrée, ou <span class='k'>Ctrl+F</span></span></div>
<div class='t'><b>📄 Un chapitre</b><span>Ouvre-le puis <span class='k'>Ctrl+D</span> ou « PDF du chapitre »</span></div>
<div class='t'><b>📚 Toute la série</b><span>Page de la série puis « Analyser la série » <span class='k'>Ctrl+E</span></span></div>
<div class='t'><b>⏸ Pause / reprise</b><span>Sélectionne une tâche puis <span class='k'>Espace</span>, ou <span class='k'>Ctrl+P</span> pour tout</span></div>
</div><div style='margin-top:22px'>FAVS</div></div></html>";
        _browser.CoreWebView2.NavigateToString(html.Replace("FAVS", favs));
    }

    private static readonly string[] AdPatterns =
    {
        "*://*.doubleclick.net/*", "*://*.googlesyndication.com/*", "*://*.googleadservices.com/*", "*://adservice.google.com/*",
        "*://*.scorecardresearch.com/*", "*://*.googletagmanager.com/*", "*://*.hotjar.com/*", "*://*.popads.net/*",
        "*://*.popcash.net/*", "*://*.propellerads.com/*", "*://*.adsterra.com/*", "*://*.exoclick.com/*", "*://*.juicyads.com/*",
        "*://*.taboola.com/*", "*://*.outbrain.com/*", "*://*.adnxs.com/*", "*://*.criteo.com/*", "*://*.onclickads.net/*"
    };

    private static void InstallAdBlock(CoreWebView2 core, CoreWebView2Environment env)
    {
        foreach (var p in AdPatterns) core.AddWebResourceRequestedFilter(p, CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            try { e.Response = env.CreateWebResourceResponse(null, 204, "Blocked", "Content-Type: text/plain"); } catch { }
        };
    }

    private void SetEngineReady(bool ready)
    {
        foreach (var c in _needsEngine) c.Enabled = ready && !_busy;
    }

    // ═════════════════════════ Navigation, favoris, historique ═════════════════════════

    private void Navigate(string? raw)
    {
        if (_browser.CoreWebView2 == null) return;
        string text = (raw ?? "").Trim();
        if (text.Length == 0) return;
        if (text == "about:blank") { _browser.CoreWebView2.Navigate(text); return; }
        if (!text.Contains("://"))
        {
            // Pas d'URL : recherche multi-site directe
            if (!text.Contains('.') || text.Contains(' ')) { OpenSearch(text); return; }
            text = "https://" + text;
        }
        if (Uri.TryCreate(text, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
            _browser.CoreWebView2.Navigate(u.AbsoluteUri);
        else
            MessageBox.Show(this, "URL invalide.", "Chapter Search PDF", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void AddHistory(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith("about:")) return;
        _settings.History.RemoveAll(h => string.Equals(h, url, StringComparison.OrdinalIgnoreCase));
        _settings.History.Insert(0, url);
        if (_settings.History.Count > 40) _settings.History.RemoveRange(40, _settings.History.Count - 40);
    }

    private void UpdateStar()
    {
        string cur = _browser.Source?.ToString() ?? "";
        bool fav = _settings.Favorites.Any(f => string.Equals(f.Url, cur, StringComparison.OrdinalIgnoreCase));
        _star.GlyphText = fav ? Glyph.StarFill : Glyph.Star;
        _star.ForeColor = fav ? Theme.Orange : Color.White;
    }

    private void ToggleFavorite()
    {
        string cur = _browser.Source?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(cur) || cur.StartsWith("about:")) return;
        var existing = _settings.Favorites.FirstOrDefault(f => string.Equals(f.Url, cur, StringComparison.OrdinalIgnoreCase));
        if (existing != null) _settings.Favorites.Remove(existing);
        else
        {
            string name = _browser.CoreWebView2?.DocumentTitle;
            _settings.Favorites.Insert(0, new FavoriteItem { Name = string.IsNullOrWhiteSpace(name) ? cur : name, Url = cur });
        }
        SettingsStore.Save(_settings);
        UpdateStar();
        _header.SetStatus(existing != null ? "Retiré des favoris" : "Ajouté aux favoris ★", Theme.Orange);
    }

    private void ShowFavoritesMenu(object? _)
    {
        var menu = DarkMenuRenderer.Create();
        if (_settings.Favorites.Count == 0) menu.Items.Add(new ToolStripMenuItem("Aucun favori — clique sur l'étoile pour en ajouter") { Enabled = false });
        foreach (var f in _settings.Favorites.Take(40))
        {
            var item = new ToolStripMenuItem(Trim(f.Name, 70)) { ToolTipText = f.Url };
            string url = f.Url;
            item.Click += (_, _) => Navigate(url);
            menu.Items.Add(item);
        }
        if (_settings.Favorites.Count > 0)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Définir la page actuelle comme accueil", null, (_, _) => { _settings.HomeUrl = _browser.Source?.ToString() ?? _settings.HomeUrl; SettingsStore.Save(_settings); });
            menu.Items.Add("Effacer tous les favoris", null, (_, _) =>
            {
                if (MessageBox.Show(this, "Effacer tous les favoris ?", "Favoris", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                { _settings.Favorites.Clear(); SettingsStore.Save(_settings); UpdateStar(); }
            });
        }
        menu.Show(Cursor.Position);
    }

    private void ShowHistoryMenu()
    {
        var menu = DarkMenuRenderer.Create();
        if (_settings.History.Count == 0) menu.Items.Add(new ToolStripMenuItem("Historique vide") { Enabled = false });
        foreach (var h in _settings.History.Take(25))
        {
            string url = h;
            menu.Items.Add(new ToolStripMenuItem(Trim(url, 80), null, (_, _) => Navigate(url)) { ToolTipText = url });
        }
        if (_settings.History.Count > 0)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Effacer l'historique", null, (_, _) => { _settings.History.Clear(); SettingsStore.Save(_settings); });
        }
        menu.Show(Cursor.Position);
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    // ═════════════════════════ Ajout de chapitres ═════════════════════════

    private async Task RunBusy(string status, Func<Task> work)
    {
        if (_busy) return;
        _busy = true;
        SetEngineReady(true);
        UseWaitCursor = true;
        _header.SetStatus(status, Theme.Violet);
        try { await work(); }
        finally
        {
            _busy = false;
            UseWaitCursor = false;
            SetEngineReady(_downloads != null);
        }
    }

    private Task AddCurrentChapterAsync() => RunBusy("Préparation du chapitre…", async () =>
    {
        if (_renderers == null || _downloads == null || _browser.Source == null) return;
        try
        {
            string url = _browser.Source.ToString();
            var (series, seriesUrl) = await _renderers.FindSeriesPageAsync(url);
            double? num = UrlTools.ExtractNumber(url);
            int added = _downloads.Add(new[]
            {
                new ChapterCandidate { Number = num ?? 0, Title = num.HasValue ? $"Chapitre {num.Value:g}" : "Chapitre courant", Url = url, Series = series, Source = "current", SeriesUrl = seriesUrl }
            });
            _header.SetStatus(added > 0 ? "Chapitre ajouté à la file ✓" : "Déjà dans la file", added > 0 ? Theme.Green : Theme.Orange);
        }
        catch (Exception ex) { _header.SetStatus("Erreur : " + ex.Message, Theme.Red); }
    });

    private Task AnalyzeSeriesAsync(bool addDirectly) => RunBusy("Analyse de la série (S1→S5)…", async () =>
    {
        if (_renderers == null || _downloads == null || _browser.Source == null) return;
        try
        {
            string url = _browser.Source.ToString();
            string listUrl = url;
            var chapters = await _renderers.AnalyzeSeriesAsync(url);
            if (chapters.Count == 0)
            {
                var (_, seriesUrl) = await _renderers.FindSeriesPageAsync(url);
                if (!string.Equals(seriesUrl, url, StringComparison.OrdinalIgnoreCase))
                {
                    chapters = await _renderers.AnalyzeSeriesAsync(seriesUrl);
                    listUrl = seriesUrl;
                }
            }
            foreach (var c in chapters) if (string.IsNullOrWhiteSpace(c.SeriesUrl)) c.SeriesUrl = listUrl;
            if (chapters.Count == 0) { _header.SetStatus("Aucun chapitre détecté sur cette page", Theme.Red); return; }
            _header.SetStatus($"{chapters.Count} chapitre(s) détecté(s)", Theme.Green);
            double? current = UrlTools.ExtractNumber(url);
            if (addDirectly)
            {
                var list = current.HasValue ? chapters.Where(c => c.Number >= current.Value).ToList() : chapters;
                int added = _downloads.Add(list);
                _header.SetStatus($"{added} chapitre(s) ajouté(s) à la file", Theme.Green);
                return;
            }
            string seriesName = chapters[0].Series;
            using var dlg = new SeriesSelectionForm(chapters, $"{seriesName} — {chapters.Count} chapitres", current, _settings.StartPaused, _library.Find(seriesName)?.Followed == true);
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                int added = dlg.SelectedChapters.Count > 0 ? _downloads.Add(dlg.SelectedChapters, dlg.AddPaused) : 0;
                if (dlg.Follow)
                {
                    var info = _library.Follow(seriesName, listUrl, _settings.FollowAutoDownload);
                    double maxSel = dlg.SelectedChapters.Count > 0 ? dlg.SelectedChapters.Max(c => c.Number) : chapters.Max(c => c.Number);
                    if (maxSel > info.LastNumber) { info.LastNumber = maxSel; _library.Save(); }
                }
                else if (_library.Find(seriesName)?.Followed == true) _library.Unfollow(seriesName);
                _header.SetStatus($"{added} chapitre(s) ajouté(s){(dlg.AddPaused ? " en pause" : "")}{(dlg.Follow ? " • série suivie ★" : "")}", Theme.Green);
            }
        }
        catch (Exception ex) { _header.SetStatus("Analyse : " + ex.Message, Theme.Red); }
    });

    private void OpenSearch(string? initial = null)
    {
        if (_search == null) return;
        using var f = new SearchForm(_search, initial, _settings);
        if (f.ShowDialog(this) == DialogResult.OK && f.SelectedUrl != null)
        {
            _url.Text = f.SelectedUrl;
            Navigate(f.SelectedUrl);
        }
    }

    private void OpenAddUrls()
    {
        if (_downloads == null) return;
        using var f = new AddUrlsForm(_settings.StartPaused);
        if (f.ShowDialog(this) != DialogResult.OK || f.Urls.Count == 0) return;
        var list = f.Urls.Select(u =>
        {
            double? n = UrlTools.ExtractNumber(u);
            return new ChapterCandidate { Url = u, Number = n ?? 0, Title = n.HasValue ? $"Chapitre {n.Value:g}" : "Chapitre courant", Series = UrlTools.GuessSeries(u), Source = "batch" };
        }).ToList();
        int added = _downloads.Add(list, f.AddPaused, seriesGuessed: true);
        _header.SetStatus($"{added} URL ajoutée(s) à la file", Theme.Green);
    }

    private void OpenSettings()
    {
        int oldRenderers = _settings.RendererCount;
        using var f = new SettingsForm(_settings, () =>
        {
            using var sf = new SourcesForm(_settings);
            if (sf.ShowDialog(this) == DialogResult.OK) _search?.Reload();
        });
        if (f.ShowDialog(this) != DialogResult.OK) return;
        SettingsStore.Save(_settings);
        _downloads?.ApplySettings();
        _header.SetStatus("Paramètres enregistrés ✓", Theme.Green);
        if (_settings.RendererCount != oldRenderers)
            MessageBox.Show(this, "Le nombre de moteurs d'analyse sera appliqué au prochain démarrage.", "Paramètres", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ═════════════════════════ File : actions ═════════════════════════

    private void ForSelected(Action<int> action, bool reverse = false)
    {
        var ids = _queue.SelectedIds();
        if (reverse) ids.Reverse();
        foreach (int id in ids) action(id);
        RefreshQueueAndMetrics();
    }

    private void ToggleGlobalPause()
    {
        if (_downloads == null) return;
        var c = _downloads.Counts();
        if (c.Active + c.Queued > 0) _downloads.PauseAll(); else _downloads.ResumeAll();
        RefreshQueueAndMetrics();
    }

    private void RemoveSelected(bool deleteFile)
    {
        var ids = _queue.SelectedIds();
        if (ids.Count == 0 || _downloads == null) return;
        if (deleteFile && MessageBox.Show(this, $"Supprimer {ids.Count} tâche(s) ET leur fichier PDF du disque ?", "Supprimer", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        foreach (int id in ids) _downloads.Remove(id, deleteFile);
        RefreshQueueAndMetrics();
    }

    private void OnQueueKeyDown(object? sender, KeyEventArgs e)
    {
        if (_downloads == null) return;
        if (e.KeyCode == Keys.Space)
        {
            e.SuppressKeyPress = true;
            foreach (int id in _queue.SelectedIds())
            {
                var j = _downloads.Find(id);
                if (j == null) continue;
                if (j.State == JobState.Paused || j.State == JobState.Stopped || j.State == JobState.Error) _downloads.Resume(id); else _downloads.Pause(id);
            }
        }
        else if (e.KeyCode == Keys.Delete) { e.SuppressKeyPress = true; RemoveSelected(e.Shift); }
        else if (e.Control && e.KeyCode == Keys.A)
        {
            e.SuppressKeyPress = true;
            _queue.BeginUpdate();
            for (int i = 0; i < _queue.VirtualListSize; i++) _queue.SelectedIndices.Add(i);
            _queue.EndUpdate();
        }
        else if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OpenSelectedPdf(); }
    }

    private void ShowQueueMenu(Point at)
    {
        if (_downloads == null) return;
        var ids = _queue.SelectedIds();
        var menu = DarkMenuRenderer.Create();
        bool any = ids.Count > 0;
        void Add(string text, Action a, bool enabled = true) { var it = new ToolStripMenuItem(text) { Enabled = enabled && any }; it.Click += (_, _) => { a(); RefreshQueueAndMetrics(); }; menu.Items.Add(it); }
        Add("⏸  Pause", () => ForSelected(id => _downloads.Pause(id)));
        Add("▶  Reprendre", () => ForSelected(id => _downloads.Resume(id)));
        Add("■  Arrêter (garder les pages)", () => ForSelected(id => _downloads.Stop(id)));
        Add("↻  Recommencer depuis zéro", () => ForSelected(id => _downloads.Retry(id)));
        menu.Items.Add(new ToolStripSeparator());
        Add("⤒  Télécharger en priorité", () => _downloads.MoveToTop(ids));
        Add("↑  Monter", () => ForSelected(id => _downloads.MoveBy(id, -1)));
        Add("↓  Descendre", () => ForSelected(id => _downloads.MoveBy(id, 1), reverse: true));
        Add("⤓  Mettre en fin de file", () => _downloads.MoveToBottom(ids));
        menu.Items.Add(new ToolStripSeparator());
        Add("Ouvrir le PDF", OpenSelectedPdf, ids.Count == 1);
        Add("Ouvrir le dossier", OpenSelectedFolder, ids.Count == 1);
        Add("Ouvrir la page dans le navigateur", () => { var j = _queue.SelectedJob; if (j != null) Navigate(j.Url); }, ids.Count == 1);
        Add("Copier l'URL", () => { var urls = ids.Select(id => _downloads.Find(id)?.Url).Where(u => u != null); try { Clipboard.SetText(string.Join(Environment.NewLine, urls)); } catch { } });
        menu.Items.Add(new ToolStripSeparator());
        Add("Retirer de la file", () => RemoveSelected(false));
        Add("Supprimer avec le fichier PDF…", () => RemoveSelected(true));
        menu.Show(_queue, at);
    }

    private void OpenSelectedPdf()
    {
        var j = _queue.SelectedJob;
        if (j == null) return;
        if (j.State == JobState.Saved && File.Exists(j.Target))
        {
            try { Process.Start(new ProcessStartInfo(j.Target) { UseShellExecute = true }); } catch (Exception ex) { _header.SetStatus(ex.Message, Theme.Red); }
        }
        else _header.SetStatus("Le PDF n'est pas encore prêt", Theme.Orange);
    }

    private void OpenSelectedFolder()
    {
        var j = _queue.SelectedJob;
        if (j == null) return;
        string? dir = !string.IsNullOrWhiteSpace(j.Target) ? Path.GetDirectoryName(j.Target)
            : _settings.FolderPerSeries ? Path.Combine(_settings.DownloadFolder, DownloadManager.Sanitize(j.Series)) : _settings.DownloadFolder;
        if (dir != null) OpenFolder(dir, j.State == JobState.Saved ? j.Target : null);
    }

    private static void OpenFolder(string dir, string? select = null)
    {
        try
        {
            Directory.CreateDirectory(dir);
            if (select != null && File.Exists(select)) Process.Start("explorer.exe", $"/select,\"{select}\"");
            else Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch { }
    }

    // ═════════════════════════ Événements de la file ═════════════════════════

    private void OnJobSaved(DownloadJob job)
    {
        if (!_settings.NotifyEachChapter) return;
        if ((DateTime.Now - _lastBalloon).TotalSeconds < 4) return;
        ShowBalloon("Chapitre téléchargé ✓", job.DisplayName);
    }

    private void OnQueueDrained(int saved, int errors)
    {
        if (_settings.SoundWhenQueueDone) MessageBeep(0x40);
        int pausedLeft = _downloads?.Counts().Paused ?? 0;
        ShowBalloon("File terminée", $"{saved} chapitre(s) enregistré(s){(errors > 0 ? $", {errors} erreur(s)" : "")}{(pausedLeft > 0 ? $", {pausedLeft} en pause" : "")}.", force: true);
        _header.SetStatus($"File terminée • {saved} OK • {errors} erreur(s)", errors > 0 ? Theme.Orange : Theme.Green);
        switch (_settings.EndAction)
        {
            case EndOfQueueAction.OpenFolder:
                OpenFolder(_settings.DownloadFolder);
                break;
            case EndOfQueueAction.CloseApp:
                Close();
                break;
            case EndOfQueueAction.ShutdownPc:
                _settings.EndAction = EndOfQueueAction.Nothing;
                try
                {
                    Process.Start(new ProcessStartInfo("shutdown", "/s /t 60 /c \"Chapter Search PDF : file terminée, arrêt dans 60 s\"") { CreateNoWindow = true, UseShellExecute = false });
                    if (MessageBox.Show(this, "Le PC va s'éteindre dans 60 secondes.\n\nAnnuler l'arrêt ?", "Arrêt programmé", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                        Process.Start(new ProcessStartInfo("shutdown", "/a") { CreateNoWindow = true, UseShellExecute = false });
                }
                catch { }
                break;
        }
    }

    private void ShowBalloon(string title, string text, bool force = false)
    {
        if (!force && (DateTime.Now - _lastBalloon).TotalSeconds < 4) return;
        _lastBalloon = DateTime.Now;
        try { _tray.ShowBalloonTip(4000, title, text, ToolTipIcon.Info); } catch { }
    }

    // ═════════════════════════ Rafraîchissement ═════════════════════════

    private void RefreshQueueAndMetrics()
    {
        if (_downloads == null || _closing) return;
        var snap = _downloads.Snapshot();
        _queue.SetItems(snap);

        int active = snap.Count(j => j.State.IsRunning()), queued = snap.Count(j => j.State == JobState.Queued),
            paused = snap.Count(j => j.State == JobState.Paused), saved = snap.Count(j => j.State == JobState.Saved),
            errors = snap.Count(j => j.State == JobState.Error);
        _chipActive.SetValue(active); _chipQueued.SetValue(queued); _chipPaused.SetValue(paused); _chipSaved.SetValue(saved); _chipErrors.SetValue(errors);

        bool canPause = active + queued > 0;
        string label = canPause ? "Tout mettre en pause" : "Tout reprendre";
        if (_pauseToggle.Text != label)
        {
            _pauseToggle.Text = label;
            _pauseToggle.GlyphText = canPause ? Glyph.Pause : Glyph.Play;
            _pauseToggle.AccentColor = canPause ? Theme.Orange : Theme.Green;
        }

        // vitesse globale lissée
        var now = DateTime.Now;
        double secs = (now - _lastSample).TotalSeconds;
        if (secs >= 0.5)
        {
            long bytes = _downloads.TotalBytes;
            double inst = (bytes - _lastBytes) / secs;
            _globalSpeed = _globalSpeed * 0.5 + inst * 0.5;
            _lastBytes = bytes; _lastSample = now;
        }
        var cpu = _cpu.Sample();
        string limit = _settings.SpeedLimitKBps > 0 ? $"limite {Theme.FormatBytes(_settings.SpeedLimitKBps * 1024.0)}/s" : "sans limite";
        _footerLeft.Text = $"↓ {Theme.FormatBytes(_globalSpeed)}/s ({limit})   •   Reçu cette session : {Theme.FormatBytes(_downloads.TotalBytes)}   •   {active}/{_settings.MaxParallel} actifs";
        _footerRight.Text = $"CPU appli {cpu.AppCpu:0}%  •  CPU PC {cpu.SystemCpu:0}%  •  RAM {cpu.RamMb:0} Mo   •   V{AppVersion} By Iarrhi";

        int done = snap.Count(j => j.State == JobState.Saved);
        Text = active > 0 ? $"Chapter Search PDF V5 — {active} en cours • {done}/{snap.Count}" : "Chapter Search PDF V5";
        _tray.Text = Trim(active > 0 ? $"Chapter Search PDF — {active} en cours, {queued} en attente" : "Chapter Search PDF V5", 63);
        UpdateDetail();
    }

    private void UpdateDetail()
    {
        var j = _queue.SelectedJob;
        int n = _queue.SelectedIndices.Count;
        if (j == null) { _detail.Text = "Sélectionne une tâche pour voir ses détails. Clic droit = toutes les actions. Espace = pause/reprise."; return; }
        if (n > 1) { _detail.Text = $"{n} tâches sélectionnées — les boutons s'appliquent à toutes."; return; }
        string where = string.IsNullOrWhiteSpace(j.Target) ? "" : $"  •  {j.Target}";
        string err = string.IsNullOrWhiteSpace(j.Error) ? "" : $"  •  ⚠ {j.Error}";
        string size = j.BytesDownloaded > 0 ? $"  •  {Theme.FormatBytes(j.BytesDownloaded)}" : "";
        _detail.Text = $"#{j.Id}  {j.State.Label()}  •  {j.ValidPages}/{Math.Max(0, j.Pages)} pages{size}{err}\n{j.Url}{where}";
    }

    // ═════════════════════════ Raccourcis clavier ═════════════════════════

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.L: _url.Focus(); _url.SelectAll(); return true;
            case Keys.F5: _browser.Reload(); return true;
            case Keys.Alt | Keys.Left: if (_browser.CanGoBack) _browser.GoBack(); return true;
            case Keys.Alt | Keys.Right: if (_browser.CanGoForward) _browser.GoForward(); return true;
            case Keys.Control | Keys.D: _ = AddCurrentChapterAsync(); return true;
            case Keys.Control | Keys.Shift | Keys.D: _ = AnalyzeSeriesAsync(true); return true;
            case Keys.Control | Keys.E: _ = AnalyzeSeriesAsync(false); return true;
            case Keys.Control | Keys.F: OpenSearch(); return true;
            case Keys.Control | Keys.O: OpenFolder(_settings.DownloadFolder); return true;
            case Keys.Control | Keys.P: ToggleGlobalPause(); return true;
            case Keys.Control | Keys.Oemcomma: OpenSettings(); return true;
            case Keys.F1: using (var f = new AboutForm()) f.ShowDialog(this); return true;
            case Keys.Control | Keys.B: OpenLibrary(false); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Raccourcis reçus depuis la page web (format « cs:k »).</summary>
    private void RunShortcut(string code)
    {
        var parts = code.Split(':');
        if (parts.Length != 2) return;
        bool ctrl = parts[0].Contains('c'), shift = parts[0].Contains('s');
        Keys k = parts[1] switch { "d" => Keys.D, "e" => Keys.E, "f" => Keys.F, "l" => Keys.L, "o" => Keys.O, "p" => Keys.P, "b" => Keys.B, "," => Keys.Oemcomma, "f1" => Keys.F1, _ => Keys.None };
        if (k == Keys.None) return;
        var keys = k | (ctrl ? Keys.Control : 0) | (shift ? Keys.Shift : 0);
        var m = new Message();
        ProcessCmdKey(ref m, keys);
    }

    // ═════════════════════════ Bibliothèque et suivi ═════════════════════════

    private void UpdateLibraryBadge()
    {
        int n = _library.PendingCount();
        string text = n > 0 ? $"Bibliothèque ({n})" : "Bibliothèque";
        if (_libBtn.Text != text) { _libBtn.Text = text; _libBtn.AccentColor = n > 0 ? Theme.Green : Theme.Surface3; }
    }

    private void OpenLibrary(bool followed, bool autoSwitch = true)
    {
        using var f = new LibraryForm(_library, _follow, _settings, followed || (autoSwitch && _library.PendingCount() > 0));
        f.ShowDialog(this);
        UpdateLibraryBadge();
        if (!string.IsNullOrWhiteSpace(f.NavigateUrl)) Navigate(f.NavigateUrl);
    }

    private Task FollowCurrentAsync() => RunBusy("Recherche de la page de la série…", async () =>
    {
        if (_renderers == null || _browser.Source == null) return;
        try
        {
            string url = _browser.Source.ToString();
            var (series, seriesUrl) = await _renderers.FindSeriesPageAsync(url);
            if (string.IsNullOrWhiteSpace(seriesUrl)) seriesUrl = url;
            var existing = _library.Find(series);
            if (existing?.Followed == true)
            {
                if (MessageBox.Show(this, $"Tu suis déjà « {series} ».\n\nNe plus la suivre ?", "Suivi", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    _library.Unfollow(series);
                    _header.SetStatus($"« {series} » n'est plus suivie", Theme.Orange);
                }
                return;
            }
            var files = await Task.Run(() => LibraryStore.Scan(_settings.DownloadFolder));
            var info = _library.Follow(series, seriesUrl, _settings.FollowAutoDownload, files);
            double? cur = UrlTools.ExtractNumber(url);
            if (cur is double c && c > info.LastNumber) { info.LastNumber = c; _library.Save(); }
            _header.SetStatus($"★ « {series} » suivie • vérification…", Theme.Green);
            if (_follow != null)
            {
                int n = await _follow.CheckAsync(info);
                _header.SetStatus(n > 0 ? $"★ « {series} » : {n} nouveau(x) chapitre(s)" : $"★ « {series} » suivie • à jour (ch. {info.LastNumber:g})", Theme.Green);
            }
        }
        catch (Exception ex) { _header.SetStatus("Suivi : " + ex.Message, Theme.Red); }
    });

    // ═════════════════════════ Fermeture ═════════════════════════

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_closing) return;
        if (_downloads != null && e.CloseReason == CloseReason.UserClosing)
        {
            var c = _downloads.Counts();
            if (c.Active > 0 && MessageBox.Show(this,
                    $"{c.Active} téléchargement(s) en cours.\n\nQuitter quand même ? Les pages déjà reçues sont gardées : la reprise se fera au prochain lancement.",
                    "Quitter", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }
        _closing = true;
        _uiTimer.Stop();
        _settings.WindowMaximized = WindowState == FormWindowState.Maximized;
        if (WindowState == FormWindowState.Normal) { _settings.WindowWidth = Width; _settings.WindowHeight = Height; }
        try { _settings.SplitterDistance = _split.SplitterDistance; } catch { }
        SettingsStore.Save(_settings);
        _tray.Visible = false;
        _tray.Dispose();
        _downloads?.Dispose();
        _search?.Dispose();
        _follow?.Dispose();
        if (_renderers != null)
        {
            try { _renderers.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
        }
    }

    // ═════════════════════════ En-tête avec logo ═════════════════════════

    private sealed class HeaderBar : Control
    {
        private string _status = "Initialisation…";
        private Color _statusColor = Theme.Orange;

        public HeaderBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Top;
            Height = 58;
        }

        public void SetStatus(string text, Color color)
        {
            _status = text;
            _statusColor = color;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.HighQuality(g);
            using (var b = new LinearGradientBrush(ClientRectangle, Color.FromArgb(14, 20, 44), Color.FromArgb(22, 14, 48), 0f)) g.FillRectangle(b, ClientRectangle);
            using (var line = new LinearGradientBrush(new Rectangle(0, Height - 2, Math.Max(1, Width), 2), Theme.Accent, Theme.Violet, 0f)) g.FillRectangle(line, 0, Height - 2, Width, 2);

            g.DrawImage(Theme.Logo, new Rectangle(14, 9, 40, 40));
            TextRenderer.DrawText(g, "Chapter Search PDF", Theme.Title, new Point(62, 8), Theme.Text);
            int tw = TextRenderer.MeasureText("Chapter Search PDF", Theme.Title).Width;
            var badge = new RectangleF(62 + tw + 4, 13, 34, 18);
            using (var path = Theme.Rounded(badge, 9))
            using (var bb = new LinearGradientBrush(badge, Theme.Accent, Theme.Violet, 0f)) g.FillPath(bb, path);
            TextRenderer.DrawText(g, "V5", Theme.Small, Rectangle.Round(badge), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "Manga • Manhwa • Webtoon → PDF   |   By Iarrhi", Theme.Small, new Point(64, 34), Theme.Muted);

            // pastille d'état à droite
            var sz = TextRenderer.MeasureText(_status, Theme.Body);
            int w = Math.Min(sz.Width + 34, Math.Max(120, Width / 2));
            var pill = new RectangleF(Width - w - 16, 15, w, 28);
            using (var path = Theme.Rounded(pill, 14))
            using (var pb = new SolidBrush(Color.FromArgb(40, _statusColor)))
            using (var pp = new Pen(Color.FromArgb(110, _statusColor)))
            { g.FillPath(pb, path); g.DrawPath(pp, path); }
            using (var dot = new SolidBrush(_statusColor)) g.FillEllipse(dot, pill.X + 12, pill.Y + 10, 8, 8);
            TextRenderer.DrawText(g, _status, Theme.Body, new Rectangle((int)pill.X + 26, (int)pill.Y, (int)pill.Width - 32, (int)pill.Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
