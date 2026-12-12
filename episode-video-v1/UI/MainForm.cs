using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EpisodeSearchVideo.Models;
using EpisodeSearchVideo.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace EpisodeSearchVideo.UI;

public sealed class MainForm : ThemedForm
{
    [DllImport("user32.dll")] private static extern bool MessageBeep(uint type);

    private readonly AppSettings _settings;
    private readonly WebView2 _browser = new() { Dock = DockStyle.Fill };
    private readonly TextBox _url = new() { BorderStyle = BorderStyle.None, BackColor = Theme.Surface2, ForeColor = Theme.Text, Font = new Font("Segoe UI", 10.5f), Dock = DockStyle.Fill };
    private readonly HeaderBar _header = new();
    private readonly QueueListView _queue = new() { Dock = DockStyle.Fill };
    private readonly Label _detail = Ui.Label("", Theme.Small, Theme.Muted, DockStyle.Bottom);
    private readonly Label _footerLeft = Ui.Label("", Theme.Small, Theme.Muted, DockStyle.Fill);
    private readonly Label _footerRight = Ui.Label("", Theme.Small, Theme.Muted, DockStyle.Right);
    private readonly StatChip _cActive = new("Actifs", Theme.Accent), _cQueued = new("En attente", Color.FromArgb(120, 134, 170)), _cPaused = new("En pause", Theme.Orange), _cSaved = new("Terminés", Theme.Green), _cErr = new("Erreurs", Theme.Red);
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 700 };
    private readonly System.Windows.Forms.Timer _clipTimer = new() { Interval = 1500 };
    private readonly NotifyIcon _tray = new();
    private readonly SplitContainer _split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterWidth = 5, FixedPanel = FixedPanel.Panel2 };
    private readonly ToolTip _tips = new();
    private readonly MediaSniffer _sniffer = new();
    private readonly AdBlocker _ads = new();
    private readonly Tools _tools = new();
    private readonly CpuMonitor _cpu = new();
    private readonly Panel _info = new() { Dock = DockStyle.Top, Height = 46, BackColor = Color.FromArgb(18, 40, 38), Visible = false, Padding = new Padding(12, 7, 8, 7) };
    private readonly Label _infoText = Ui.Label("", Theme.Body, Theme.Text, DockStyle.Fill);
    private readonly FlowLayoutPanel _infoButtons = new() { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.RightToLeft, BackColor = Color.Transparent };
    private ModernButton _capture = null!, _dlBtn = null!, _pauseToggle = null!;
    private ComboBox _quality = null!;
    private ComboBox _server = null!;
    private CheckBox _reduceChk = null!;
    private bool _serverFill;
    private EpisodeResolver? _resolver;
    private ModernButton _compactBtn = null!;
    private Control? _navBar, _actionsBar;
    private bool _dirty = true;
    private DateTime _lastRefresh;
    private DownloadManager? _downloads;
    private CoreWebView2Environment? _env;
    private AdCatchWindow? _adWin;
    private readonly Tools _checkTools = new();
    private bool _trustedNav;
    private bool _closing, _refreshPending, _busy;
    private long _lastBytes; private DateTime _lastSample = DateTime.Now; private double _speed;
    private DateTime _lastBalloon = DateTime.MinValue;
    private string _lastClip = "";
    private (string Series, List<EpisodeItem> Items) _detected = ("", new());
    private string _detectedUrl = "";
    private bool _autoSeries, _autoCapture;

    public MainForm()
    {
        _settings = SettingsStore.Load();
        Text = "Episode Search Video";
        MinimumSize = new Size(1180, 680);
        KeyPreview = true;
        Load += (_, _) =>
        {
            var a = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(Math.Max(_settings.WindowWidth, MinimumSize.Width), a.Width), Math.Min(Math.Max(_settings.WindowHeight, MinimumSize.Height), a.Height));
            Location = new Point(a.Left + (a.Width - Width) / 2, a.Top + (a.Height - Height) / 2);
            if (_settings.WindowMaximized) WindowState = FormWindowState.Maximized;
        };
        BuildUi();
        BuildTray();
        Shown += async (_, _) => { ApplySplitter(); ShowCrashReport(); await InitAsync(); };
        FormClosing += OnClosing;
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized && _settings.MinimizeToTray) Hide(); };
        _timer.Tick += (_, _) => { if (_dirty || (DateTime.Now - _lastRefresh).TotalSeconds >= 2) Refresh2(); };
        _clipTimer.Tick += (_, _) => CheckClipboard();
    }

    // ═════════════════════════ Interface ═════════════════════════

    private void BuildUi()
    {
        var nav = new TableLayoutPanel { Dock = DockStyle.Top, Height = 50, ColumnCount = 11, Padding = new Padding(10, 7, 10, 5), BackColor = Theme.Surface };
        for (int i = 0; i < 11; i++) nav.ColumnStyles.Add(i == 4 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
        var box = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 10, 4), Margin = new Padding(6, 3, 6, 3), Height = 34 };
        box.Controls.Add(_url);
        var go = new ModernButton("Ouvrir", Glyph.Go, Theme.Accent);
        go.Click += (_, _) => Navigate(_url.Text);
        nav.Controls.AddRange(new Control[]
        {
            IconBtn(Glyph.Back, "Précédent", () => { if (_browser.CanGoBack) { _trustedNav = true; _browser.GoBack(); } }),
            IconBtn(Glyph.Forward, "Suivant", () => { if (_browser.CanGoForward) { _trustedNav = true; _browser.GoForward(); } }),
            IconBtn(Glyph.Refresh, "Recharger (F5)", () => { _trustedNav = true; _browser.Reload(); }),
            IconBtn(Glyph.Home, "Accueil / catalogue", Home),
            box, go,
            IconBtn(Glyph.Star, "Ajouter la page au catalogue", AddToCatalog),
            IconBtn(Glyph.List, "Catalogue de sites", OpenCatalog),
            IconBtn(Glyph.History, "Historique", ShowHistory),
            IconBtn(Glyph.Settings, "Paramètres (Ctrl+,)", OpenSettings),
            IconBtn(Glyph.Info, "À propos (F1)", () => { using var f = new AboutForm(); f.ShowDialog(this); })
        });
        _url.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Navigate(_url.Text); } };

        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 54, Padding = new Padding(10, 6, 10, 6), BackColor = Theme.Surface, WrapContents = false };
        _dlBtn = new ModernButton("Télécharger la vidéo", Glyph.Download, Theme.Accent, 38);
        _dlBtn.Click += (_, _) => DownloadCurrent(null);
        var more = new ModernButton("", Glyph.Down, Theme.Blend(Theme.Accent, Theme.Surface, 0.35), 38);
        more.Click += (_, _) => ShowCapturedMenu(more);
        _tips.SetToolTip(more, "Choisir parmi les vidéos détectées");
        _quality = Q.Combo(_settings.DefaultQuality);
        _quality.Margin = new Padding(6, 9, 6, 0);
        _tips.SetToolTip(_quality, "Qualité voulue");
        _quality.SelectedIndexChanged += (_, _) => UpdateCapture();
        // réduction oui / non, juste à côté de la qualité
        _reduceChk = new CheckBox { Text = "Réduire", Checked = _settings.ReduceSize, AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Surface, Margin = new Padding(2, 13, 8, 0) };
        _tips.SetToolTip(_reduceChk, "Coché : si le site n'a pas la qualité choisie (ex. 240p), la vidéo est réduite après le téléchargement (≈ 50 Mo pour 20 min en 240p).\nDécoché : téléchargement normal, plus rapide, fichier plus gros.");
        _reduceChk.CheckedChanged += (_, _) => { _settings.ReduceSize = _reduceChk.Checked; SettingsStore.Save(_settings); UpdateCapture(); };
        // lecteur à utiliser pour toute la série (UQLOAD, VIDMOLY, SIBNET…)
        _server = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Margin = new Padding(0, 9, 6, 0), FlatStyle = FlatStyle.Flat, BackColor = Theme.Surface2, ForeColor = Theme.Text };
        _server.Items.Add("Lecteur : auto");
        _server.SelectedIndex = 0;
        _tips.SetToolTip(_server, "Lecteur utilisé pour télécharger toute la série (les autres sont essayés seulement s'il ne marche pas)");
        _server.SelectedIndexChanged += (_, _) =>
        {
            if (_serverFill || _server.SelectedIndex <= 0) return;
            string page = _browser.Source?.ToString() ?? "";
            int idx = _server.SelectedIndex - 1;
            DownloadManager.RememberServer(page, idx);
            if (Uri.TryCreate(page, UriKind.Absolute, out var u)) EpisodeResolver.LiveGood[EpisodeResolver.SiteRoot(u.Host)] = idx;
            _header.SetStatus($"Lecteur « {_server.SelectedItem} » choisi pour tous les épisodes", Theme.Green);
        };
        var series = new ModernButton("Analyser la série", Glyph.List, Theme.Violet, 38);
        series.Click += async (_, _) => await AnalyzeAsync(false);
        var all = new ModernButton("Toute la série", Glyph.FastForward, Theme.Green, 38);
        all.Click += async (_, _) => await AnalyzeAsync(true);
        var add = new ModernButton("Ajouter liens", Glyph.Add, Theme.Surface3, 38);
        add.Click += (_, _) => AddLinks();
        var find = new ModernButton("Rechercher", Glyph.Search, Theme.Surface3, 38);
        find.Click += (_, _) => OpenSearch("");
        _tips.SetToolTip(find, "Chercher un anime / une série sur tous tes sites (Ctrl+F) — ou tape un titre dans la barre d'adresse");
        var cat = new ModernButton("Catalogue", Glyph.Globe, Theme.Surface3, 38);
        cat.Click += (_, _) => OpenCatalog();
        var folder = new ModernButton("", Glyph.Folder, Theme.Surface3, 38);
        folder.Click += (_, _) => Explorer(_settings.DownloadFolder);
        _tips.SetToolTip(folder, "Dossier des vidéos (Ctrl+O)");
        actions.Controls.AddRange(new Control[] { _dlBtn, more, _quality, _reduceChk, _server, series, all, find, add, cat, folder });

        // bandeau d'information (série détectée, lien copié…)
        _infoText.TextAlign = ContentAlignment.MiddleLeft;
        _info.Controls.Add(_infoText);
        _info.Controls.Add(_infoButtons);

        // bouton flottant sur la vidéo
        _capture = new ModernButton("Télécharger cette vidéo", Glyph.Download, Theme.Green, 36) { Visible = false, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        _capture.Click += (_, _) => DownloadCurrent(null);
        var browserHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        browserHost.Controls.Add(_browser);
        browserHost.Controls.Add(_capture);
        browserHost.Resize += (_, _) => _capture.Location = new Point(browserHost.Width - _capture.Width - 18, 14);
        _capture.BringToFront();

        // file
        var qp = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(10, 6, 10, 8) };
        var title = new Panel { Dock = DockStyle.Top, Height = 34 };
        var tl = Ui.Label("File de téléchargement", Theme.H2, Theme.Text, DockStyle.Fill); tl.TextAlign = ContentAlignment.MiddleLeft;
        _pauseToggle = new ModernButton("Tout mettre en pause", Glyph.Pause, Theme.Orange, 30) { Dock = DockStyle.Right };
        _pauseToggle.Click += (_, _) => TogglePause();
        _compactBtn = new ModernButton("", Glyph.Down, Theme.Surface3, 30) { Dock = DockStyle.Right, Width = 38 };
        _compactBtn.Click += (_, _) => SetCompact(!_settings.Compact);
        _tips.SetToolTip(_compactBtn, "Fenêtre réduite : file seule, navigateur en veille (plus léger)");
        title.Controls.Add(tl); title.Controls.Add(_pauseToggle); title.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 6 }); title.Controls.Add(_compactBtn);
        var chips = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 54, WrapContents = false };
        chips.Controls.AddRange(new Control[] { _cActive, _cQueued, _cPaused, _cSaved, _cErr });
        chips.Resize += (_, _) => { int w = Math.Max(70, (chips.ClientSize.Width - 32) / 5); foreach (Control c in chips.Controls) c.Width = w; };
        var global = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        global.Controls.AddRange(new Control[]
        {
            Small("Tout arrêter", Glyph.Stop, () => _downloads?.StopAll()),
            Small("Réessayer erreurs", Glyph.Retry, () => _downloads?.RetryErrors()),
            Small("Effacer l'historique", Glyph.Clear, ClearHistory)
        });
        var jobBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 4, 0, 0) };
        jobBar.Controls.AddRange(new Control[]
        {
            Small("Pause", Glyph.Pause, () => Each(id => _downloads?.Pause(id)), Theme.Orange),
            Small("Reprendre", Glyph.Play, () => Each(id => _downloads?.Resume(id)), Theme.Green),
            Small("Arrêter", Glyph.Stop, () => Each(id => _downloads?.Stop(id))),
            Small("Recommencer", Glyph.Retry, () => Each(id => _downloads?.Retry(id))),
            Small("", Glyph.Top, () => _downloads?.MoveToTop(_queue.SelectedIds())),
            Small("", Glyph.Up, () => Each(id => _downloads?.MoveBy(id, -1))),
            Small("", Glyph.Down, () => Each(id => _downloads?.MoveBy(id, 1), true)),
            Small("Ouvrir", Glyph.Play, OpenSelected),
            Small("Dossier", Glyph.Folder, () => { var j = _queue.SelectedJob; if (j != null && j.Target.Length > 0) Explorer(Path.GetDirectoryName(j.Target)!, j.Target); }),
            Small("Supprimer", Glyph.Delete, () => Remove(false), Theme.Blend(Theme.Red, Theme.Surface, 0.45))
        });
        _detail.Height = 38; _detail.AutoEllipsis = true;
        _queue.SelectedIndexChanged += (_, _) => Detail();
        _queue.DoubleClick += (_, _) => OpenSelected();
        _queue.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) QueueMenu(e.Location); };
        _queue.KeyDown += (_, e) =>
        {
            if (_downloads == null) return;
            if (e.KeyCode == Keys.Space) { e.SuppressKeyPress = true; foreach (int id in _queue.SelectedIds()) { var j = _downloads.Find(id); if (j == null) continue; if (j.State is JobState.Paused or JobState.Stopped or JobState.Error) _downloads.Resume(id); else _downloads.Pause(id); } }
            else if (e.KeyCode == Keys.Delete) { e.SuppressKeyPress = true; Remove(e.Shift); }
            else if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OpenSelected(); }
        };
        var frame = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(1, 6, 1, 6), FillColor = Theme.Surface };
        frame.Controls.Add(_queue);
        qp.Controls.Add(frame); qp.Controls.Add(jobBar); qp.Controls.Add(_detail); qp.Controls.Add(global); qp.Controls.Add(chips); qp.Controls.Add(title);

        _split.BackColor = Theme.Border;
        _split.Panel1.Controls.Add(browserHost);
        _split.Panel1.Controls.Add(_info);
        _split.Panel2.Controls.Add(qp);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 28, BackColor = Theme.Surface, Padding = new Padding(12, 0, 12, 0) };
        _footerLeft.TextAlign = ContentAlignment.MiddleLeft; _footerRight.TextAlign = ContentAlignment.MiddleRight; _footerRight.Width = 470;
        footer.Controls.Add(_footerLeft); footer.Controls.Add(_footerRight);

        Controls.Add(_split); Controls.Add(footer); Controls.Add(actions); Controls.Add(nav); Controls.Add(_header);
        _navBar = nav; _actionsBar = actions;
    }

    private ModernButton IconBtn(string g, string tip, Action a) { var b = new ModernButton("", g, Theme.Surface3, 34) { Margin = new Padding(2, 3, 2, 3) }; b.Click += (_, _) => a(); _tips.SetToolTip(b, tip); return b; }
    private ModernButton Small(string t, string g, Action a, Color? c = null) { var b = new ModernButton(t, g, c ?? Theme.Surface3, 32) { Font = Theme.Body, Margin = new Padding(2) }; b.Click += (_, _) => { a(); Refresh2(); }; return b; }

    private void BuildTray()
    {
        _tray.Icon = Theme.AppIcon; _tray.Text = "Episode Search Video"; _tray.Visible = true;
        var m = DarkMenuRenderer.Create();
        m.Items.Add("Afficher", null, (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); });
        m.Items.Add("Tout mettre en pause", null, (_, _) => _downloads?.PauseAll());
        m.Items.Add("Tout reprendre", null, (_, _) => _downloads?.ResumeAll());
        m.Items.Add("Quitter", null, (_, _) => Close());
        _tray.ContextMenuStrip = m;
        _tray.DoubleClick += (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); };
    }

    private void ApplySplitter()
    {
        try
        {
            _split.Panel1MinSize = 420; _split.Panel2MinSize = 440;
            int d = _settings.SplitterDistance > 0 ? _settings.SplitterDistance : _split.Width - 580;
            _split.SplitterDistance = Math.Clamp(d, 420, Math.Max(420, _split.Width - 445));
        }
        catch { }
    }

    // ═════════════════════════ Démarrage ═════════════════════════

    private async Task InitAsync()
    {
        try
        {
            AppPaths.Ensure();
            _header.SetStatus("Démarrage du navigateur…", Theme.Orange);
            try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
            catch { MessageBox.Show(this, "Microsoft Edge WebView2 Runtime est absent. Installe-le puis relance.", "WebView2", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            _env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewData,
                new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-background-timer-throttling --disable-features=CalculateNativeWinOcclusion"));
            await _browser.EnsureCoreWebView2Async(_env);
            var core = _browser.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            _sniffer.Attach(core);
            _sniffer.Found += _ => BeginInvoke(new Action(UpdateCapture));
            if (_settings.BlockAds) _ads.Attach(core, _env);
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true; // pop-ups : ouvertes dans la même vue seulement si même site et non publicitaires
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) return;
                string cur = (_browser.Source?.Host ?? "").Replace("www.", "");
                if (!_ads.IsBlocked(u.Host) && cur.Length > 0 && u.Host.EndsWith(cur, StringComparison.OrdinalIgnoreCase)) { _trustedNav = true; core.Navigate(u.AbsoluteUri); }
                else if (_settings.BlockRedirects && _env != null)
                {
                    // la pub s'ouvre pour de vrai (le site est content et laisse la vidéo jouer), puis se ferme toute seule
                    e.Handled = false;
                    if (_adWin == null) NewAdWin();
                    _ = _adWin!.AcceptPopupAsync(this, e);
                }
            };
            core.SourceChanged += (_, e) => BeginInvoke(new Action(async () =>
            {
                string s = _browser.Source?.ToString() ?? "";
                if (!_url.Focused) _url.Text = s.StartsWith("http") ? s : "";
                // site « une page » (l'adresse change sans recharger) : on repart à zéro pour la nouvelle vidéo / série
                if (!e.IsNewDocument && s.StartsWith("http") && s != _detectedUrl)
                {
                    _sniffer.Reset(s);
                    HideInfo(); UpdateCapture();
                    _detected = ("", new()); _detectedUrl = "";
                    AddHistory(s);
                    await DetectSeriesAsync();
                }
            }));
            core.NavigationStarting += (_, e) =>
            {
                // pare-pubs : un clic sur le lecteur qui emmène vers un AUTRE site part dans la 2ᵉ fenêtre, la page de la vidéo reste
                bool trusted = _trustedNav; if (!e.IsRedirected) _trustedNav = false;
                string cur = _browser.Source?.ToString() ?? "";
                if (!trusted && _settings.BlockRedirects && cur.StartsWith("http") && Uri.TryCreate(e.Uri, UriKind.Absolute, out var to) && to.Scheme.StartsWith("http")
                    && !SameSite(cur, e.Uri))
                {
                    e.Cancel = true;
                    string target = e.Uri;
                    BeginInvoke(new Action(async () =>
                    {
                        if (_env == null) return;
                        if (_adWin == null) NewAdWin();
                        await _adWin!.CatchAsync(this, target);
                    }));
                    return;
                }
                if (!e.IsRedirected) BeginInvoke(new Action(() => { HideInfo(); UpdateCapture(); _header.SetStatus("Chargement…", Theme.Orange); }));
            };
            core.NavigationCompleted += (_, e) => BeginInvoke(new Action(async () =>
            {
                _header.SetStatus(e.IsSuccess ? "Prêt • lance la vidéo : elle sera détectée" : "Erreur de page", e.IsSuccess ? Theme.Green : Theme.Red);
                if (e.IsSuccess)
                {
                    AddHistory(_browser.Source?.ToString());
                    _ = FillServersAsync();
                    if (_autoCapture) { _autoCapture = false; await Task.Delay(10000); DownloadCurrent(null); }
                    await DetectSeriesAsync();
                }
            }));
            await core.AddScriptToExecuteOnDocumentCreatedAsync(@"window.addEventListener('keydown',function(e){var k=(e.key||'').toLowerCase();if((e.ctrlKey&&['d','e','p','l','o',','].indexOf(k)>=0)||k==='f1'){e.preventDefault();try{window.chrome.webview.postMessage('esv-key:'+(e.ctrlKey?'c':'')+(e.shiftKey?'s':'')+':'+k);}catch(_){}}},true);");
            core.WebMessageReceived += (_, e) => { string m; try { m = e.TryGetWebMessageAsString(); } catch { return; } if (m.StartsWith("esv-key:")) BeginInvoke(new Action(() => WebKey(m[8..]))); };

            _header.SetStatus("Préparation du moteur…", Theme.Orange);
            _resolver = new EpisodeResolver(this, _env, Math.Clamp(_settings.MaxParallel, 3, 5));
            await _resolver.InitializeAsync(_settings.BlockAds ? _ads : null);
            string ua = core.Settings.UserAgent;
            _downloads = new DownloadManager(_settings, _resolver, _tools, CookiesFor, ua);
            _downloads.Changed += () => _dirty = true; // l'affichage se met à jour au rythme du minuteur (fluide même avec 8 téléchargements)
            _downloads.JobSaved += j => BeginInvoke(new Action(() => { if (_settings.NotifyEach) Balloon("Vidéo téléchargée ✓", j.DisplayName); }));
            _downloads.QueueDrained += (s, e) => BeginInvoke(new Action(() => Drained(s, e)));
            _lastBytes = _downloads.TotalBytes;
            _timer.Start();
            if (_settings.WatchClipboard) { try { _lastClip = Clipboard.GetText(); } catch { } _clipTimer.Start(); }
            string? testUrl = Environment.GetEnvironmentVariable("ESV_URL"); // tests automatiques
            _autoSeries = Environment.GetEnvironmentVariable("ESV_AUTOSERIES") == "1";
            _autoCapture = Environment.GetEnvironmentVariable("ESV_AUTOCAPTURE") == "1";
            if (!string.IsNullOrEmpty(testUrl)) Navigate(testUrl);
            else if (string.IsNullOrWhiteSpace(_settings.HomeUrl)) Home(); else Navigate(_settings.HomeUrl);
            _header.SetStatus($"Prêt • {_settings.Connections} connexions par vidéo • {AppSettings.QualityText(_settings.DefaultQuality)}", Theme.Green);
            StartupLogger.Log("INIT", "Prêt");
            if (_settings.Compact) SetCompact(true);
            if (Environment.GetEnvironmentVariable("ESV_REDIRTEST") == "1")
            {   // test : une pub qui tente d'emmener la page vers un autre site
                var rt = new System.Windows.Forms.Timer { Interval = 20000 };
                rt.Tick += async (_, _) =>
                {
                    rt.Stop();
                    string before = _browser.Source?.ToString() ?? "";
                    try { await _browser.CoreWebView2.ExecuteScriptAsync("location.href='http://localhost:8766/pub.html'"); } catch { }
                    await Task.Delay(4000);
                    StartupLogger.Log("REDIR", $"avant={before} après={_browser.Source} fenêtre pubs={(_adWin?.Visible == true ? "ouverte" : "non")}");
                };
                rt.Start();
            }
            if (Environment.GetEnvironmentVariable("ESV_COMPACT") == "1") { var ct = new System.Windows.Forms.Timer { Interval = 60000 }; ct.Tick += (_, _) => { ct.Stop(); SetCompact(true); }; ct.Start(); }
            string? testSearch = Environment.GetEnvironmentVariable("ESV_SEARCH");
            if (!string.IsNullOrEmpty(testSearch) && !string.IsNullOrEmpty(testUrl))
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var hits = await _resolver!.SearchAsync(testUrl, "Test", testSearch, CancellationToken.None);
                        StartupLogger.Log("SEARCH", $"{hits.Count} résultat(s) : " + string.Join(" | ", hits.Select(h => h.Title + " -> " + h.Url)));
                        string? yt = Environment.GetEnvironmentVariable("ESV_SEARCH_YT");
                        if (!string.IsNullOrEmpty(yt))
                        {
                            var y = await _resolver!.SearchAsync("https://www.youtube.com", "YouTube", yt, CancellationToken.None, "https://www.youtube.com/results?search_query={q}");
                            StartupLogger.Log("SEARCH-YT", $"{y.Count} résultat(s) : " + string.Join(" | ", y.Take(5).Select(h => h.Title + " -> " + h.Url)));
                            foreach (var eng in Catalog.Defaults().Where(c => c.Engine))
                            {
                                var g = await _resolver!.SearchAsync(eng.Url, eng.Name, yt, CancellationToken.None, eng.SearchUrl, true);
                                StartupLogger.Log("SEARCH-" + eng.Name, $"{g.Count} résultat(s) : " + string.Join(" | ", g.Take(4).Select(h => h.Title + " -> " + h.Url)));
                            }
                        }
                    }
                    catch (Exception ex) { StartupLogger.Log("SEARCH", "échec : " + ex.Message); }
                });
            string? open = Environment.GetEnvironmentVariable("ESV_OPEN");
            if (open == "settings") BeginInvoke(new Action(OpenSettings));
            else if (open == "catalog") BeginInvoke(new Action(OpenCatalog));
            string? add = Environment.GetEnvironmentVariable("ESV_ADD"); // test automatique : ajoute un lien au démarrage
            if (!string.IsNullOrEmpty(add)) _downloads.Add(add.Split('|').Select((u, i) => (u, "Test", $"Vidéo de test {i + 1}", (double?)(i + 1), (MediaInfo?)null)), 360);
        }
        catch (Exception ex)
        {
            StartupLogger.Log("INIT-FAILED", ex);
            _header.SetStatus("Initialisation impossible", Theme.Red);
            MessageBox.Show(this, ex.Message + "\n\nJournal : " + StartupLogger.LogFile, "Episode Search Video", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task<string> CookiesFor(string url)
    {
        var tcs = new TaskCompletionSource<string>();
        BeginInvoke(new Action(async () =>
        {
            try
            {
                var list = await _browser.CoreWebView2.CookieManager.GetCookiesAsync(url);
                tcs.SetResult(string.Join("; ", list.Select(c => c.Name + "=" + c.Value)));
            }
            catch { tcs.TrySetResult(""); }
        }));
        return await tcs.Task;
    }

    // ═════════════════════════ Navigation, accueil, catalogue ═════════════════════════

    private void Navigate(string? raw)
    {
        if (_browser.CoreWebView2 == null) return;
        string t = (raw ?? "").Trim();
        if (t.Length == 0) return;
        if (!t.Contains("://"))
        {
            if (!t.Contains('.') || t.Contains(' ')) { OpenSearch(t); return; } // un titre : moteur de recherche multi-sites
            t = "https://" + t;
        }
        if (Uri.TryCreate(t, UriKind.Absolute, out var u)) { _trustedNav = true; _browser.CoreWebView2.Navigate(u.AbsoluteUri); }
    }

    private void Home()
    {
        if (_browser.CoreWebView2 == null) return;
        string cards = string.Join("", Catalog.Load().Select(s =>
            $"<a class='c' href='{WebUtility.HtmlEncode(s.Url)}'><b>{WebUtility.HtmlEncode(s.Name)}</b><span>{WebUtility.HtmlEncode(s.Type)}</span><i>{WebUtility.HtmlEncode(s.Note)}</i></a>"));
        string html = @"<!doctype html><html lang='fr'><meta charset='utf-8'><style>
body{margin:0;font-family:'Segoe UI',sans-serif;background:radial-gradient(circle at 30% 0,#1b1f4a,#080c16 60%);color:#e8ecf7}
.w{max-width:980px;margin:0 auto;padding:36px 28px}h1{font-weight:600;margin:0 0 4px;font-size:30px}.s{color:#8a96b5;margin-bottom:22px}
.tips{display:grid;grid-template-columns:repeat(3,1fr);gap:12px;margin-bottom:28px}.t{background:#131b2e;border:1px solid #24304c;border-radius:12px;padding:14px;font-size:13px;color:#aab4cf}.t b{display:block;color:#e8ecf7;margin-bottom:4px;font-size:14px}
h2{font-size:16px;font-weight:600;margin:0 0 12px}.g{display:grid;grid-template-columns:repeat(4,1fr);gap:12px}
.c{display:flex;flex-direction:column;gap:3px;background:#131b2e;border:1px solid #24304c;border-radius:12px;padding:14px;text-decoration:none;color:#e8ecf7}
.c:hover{border-color:#4865ff;background:#18213a}.c span{font-size:12px;color:#8fa2ff}.c i{font-size:12px;color:#8a96b5;font-style:normal}
</style><div class='w'><h1>Episode Search Video</h1><div class='s'>Moteur multi-connexion • détection automatique des vidéos et des séries • By Iarrhi</div>
<div class='tips'><div class='t'><b>1. Ouvre un épisode</b>Lance la lecture : le bouton « Télécharger cette vidéo » apparaît.</div>
<div class='t'><b>2. Toute une série</b>Sur la page d'une série, le bandeau propose de tout télécharger.</div>
<div class='t'><b>3. Qualité</b>Choisis 360p, 480p, 720p ou 1080p avant d'ajouter.</div></div>
<h2>Catalogue</h2><div class='g'>CARDS</div></div></html>";
        _browser.CoreWebView2.NavigateToString(html.Replace("CARDS", cards));
    }

    private void ClearHistory()
    {
        _downloads?.ClearHistory();
        _settings.History.Clear();
        SettingsStore.Save(_settings);
        ShowInfo("Historique effacé • tes vidéos téléchargées sont toujours dans le dossier.", ("Ouvrir le dossier", Theme.Surface3, () => { Explorer(_settings.DownloadFolder); HideInfo(); }));
    }

    /// <summary>Fenêtre réduite : seulement la file ; le navigateur est mis en veille (moins de CPU / RAM).</summary>
    private async void SetCompact(bool on)
    {
        _settings.Compact = on;
        SuspendLayout();
        if (_navBar != null) _navBar.Visible = !on;
        if (_actionsBar != null) _actionsBar.Visible = !on;
        _split.Panel1Collapsed = on;
        _compactBtn.GlyphText = on ? Glyph.Up : Glyph.Down;
        _tips.SetToolTip(_compactBtn, on ? "Agrandir : revenir au navigateur" : "Fenêtre réduite : file seule, navigateur en veille (plus léger)");
        if (on)
        {
            MinimumSize = new Size(560, 460);
            if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
            Size = new Size(620, 720);
        }
        else
        {
            MinimumSize = new Size(1180, 680);
            Size = new Size(Math.Max(_settings.WindowWidth, 1180), Math.Max(_settings.WindowHeight, 680));
            ApplySplitter();
        }
        ResumeLayout(true);
        SettingsStore.Save(_settings);
        try
        {
            if (_browser.CoreWebView2 == null) return;
            if (on) { _browser.Visible = false; await Task.Delay(300); await _browser.CoreWebView2.TrySuspendAsync(); }
            else { _browser.Visible = true; _browser.CoreWebView2.Resume(); }
        }
        catch { }
    }

    /// <summary>Même site ? (aki-h.com et v.aki-h.com oui ; aki-h.com et pub.xyz non)</summary>
    private void NewAdWin()
    {
        _adWin = new AdCatchWindow(_env!);
        _adWin.OnPopup = pc =>
        {
            _sniffer.Attach(pc, false);
            if (_settings.BlockAds) _ads.Attach(pc, _env!);
            pc.NavigationCompleted += async (_, _) => { try { await pc.ExecuteScriptAsync(EpisodeResolver.AutoPlayJs); } catch { } };
        };
        _adWin.Caught += n => BeginInvoke(new Action(() => _header.SetStatus($"Pub ouverte et fermée en arrière-plan ({n}) • la vidéo reste ici", Theme.Green)));
    }

    private static bool SameSite(string a, string b)
    {
        static string Root(string u) { try { var p = new Uri(u).Host.ToLowerInvariant().Split('.'); return p.Length >= 2 ? p[^2] + "." + p[^1] : string.Join(".", p); } catch { return u; } }
        return Root(a) == Root(b);
    }

    private void OpenSearch(string query)
    {
        if (_resolver == null) return;
        using var f = new SearchForm(_resolver, query);
        if (f.ShowDialog(this) == DialogResult.OK && f.OpenUrl != null) Navigate(f.OpenUrl);
    }

    private void OpenCatalog()
    {
        using var f = new CatalogForm();
        if (f.ShowDialog(this) == DialogResult.OK && f.OpenUrl != null) Navigate(f.OpenUrl);
    }

    private void AddToCatalog()
    {
        string u = _browser.Source?.ToString() ?? "";
        if (!u.StartsWith("http")) return;
        var list = Catalog.Load();
        if (list.Any(s => s.Url == u)) { _header.SetStatus("Déjà dans le catalogue", Theme.Orange); return; }
        string host = new Uri(u).Host.Replace("www.", "");
        list.Add(new CatalogSite { Name = host, Url = new Uri(u).GetLeftPart(UriPartial.Authority), Type = "Mon site", Note = _browser.CoreWebView2?.DocumentTitle ?? "" });
        Catalog.Save(list);
        _header.SetStatus($"« {host} » ajouté au catalogue ★", Theme.Green);
    }

    private void AddHistory(string? u)
    {
        if (string.IsNullOrEmpty(u) || !u.StartsWith("http")) return;
        _settings.History.Remove(u); _settings.History.Insert(0, u);
        if (_settings.History.Count > 40) _settings.History.RemoveRange(40, _settings.History.Count - 40);
    }

    private void ShowHistory()
    {
        var m = DarkMenuRenderer.Create();
        if (_settings.History.Count == 0) m.Items.Add(new ToolStripMenuItem("Historique vide") { Enabled = false });
        foreach (var h in _settings.History.Take(25)) { string u = h; m.Items.Add(new ToolStripMenuItem(u.Length > 80 ? u[..79] + "…" : u, null, (_, _) => Navigate(u))); }
        m.Show(Cursor.Position);
    }

    // ═════════════════════════ Capture et séries ═════════════════════════

    private int Quality => Q.Of(_quality);

    /// <summary>L'appli s'est fermée la dernière fois : rapport montré, copiable pour me l'envoyer.</summary>
    private void ShowCrashReport()
    {
        try
        {
            string f = System.IO.Path.Combine(StartupLogger.LogDirectory, "plantage.txt");
            if (!System.IO.File.Exists(f)) return;
            string txt = System.IO.File.ReadAllText(f);
            System.IO.File.Move(f, System.IO.Path.Combine(StartupLogger.LogDirectory, $"plantage-{DateTime.Now:yyyyMMdd-HHmmss}.txt"), true);
            if (MessageBox.Show(this, "L'appli s'est fermée toute seule la dernière fois.\n\nCopier le rapport pour l'envoyer ?", "Episode Search Video",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                Clipboard.SetText(txt);
        }
        catch { }
    }

    /// <summary>Liste des lecteurs de la page (UQLOAD, VIDMOLY…) dans le menu « Lecteur », avec celui déjà retenu.</summary>
    private async Task FillServersAsync()
    {
        foreach (int wait in new[] { 1500, 4000 })
        {
            await Task.Delay(wait);
            try
            {
                if (_browser.CoreWebView2 == null) return;
                string page = _browser.Source?.ToString() ?? "";
                string r = await _browser.CoreWebView2.ExecuteScriptAsync(EpisodeResolver.ServerTabsJs + "(-1)");
                string raw = System.Text.Json.JsonSerializer.Deserialize<string>(r) ?? "";
                if (raw.Length < 2) continue;
                using var d = System.Text.Json.JsonDocument.Parse(raw);
                if (!d.RootElement.TryGetProperty("count", out var c) || c.GetInt32() < 2) continue;
                var names = new List<string>();
                if (d.RootElement.TryGetProperty("names", out var ns)) foreach (var n in ns.EnumerateArray()) names.Add(n.GetString() ?? "");
                while (names.Count < c.GetInt32()) names.Add($"Lecteur {names.Count + 1}");
                int known = DownloadManager.KnownServer(page);
                _serverFill = true;
                _server.Items.Clear();
                _server.Items.Add("Lecteur : auto");
                foreach (var n in names) _server.Items.Add(n.Length > 0 ? n : $"Lecteur {_server.Items.Count}");
                _server.SelectedIndex = known >= 0 && known < names.Count ? known + 1 : 0;
                _serverFill = false;
                return;
            }
            catch { _serverFill = false; }
        }
    }

    private string _learnedServerFor = "";

    /// <summary>La vidéo joue dans le navigateur : on retient le lecteur choisi (ex. « Lecteur 2 ») pour tous les épisodes.</summary>
    private async Task LearnServerAsync()
    {
        try
        {
            string page = _browser.Source?.ToString() ?? "";
            if (page.Length == 0 || page == _learnedServerFor || _browser.CoreWebView2 == null) return;
            _learnedServerFor = page;
            string r = await _browser.CoreWebView2.ExecuteScriptAsync(EpisodeResolver.ServerTabsJs + "(-1)");
            using var d = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Deserialize<string>(r) ?? "{}");
            if (d.RootElement.TryGetProperty("count", out var c) && c.GetInt32() > 1 && d.RootElement.TryGetProperty("cur", out var cur) && cur.GetInt32() >= 0)
            {
                DownloadManager.RememberServer(page, cur.GetInt32());
                if (Uri.TryCreate(page, UriKind.Absolute, out var u)) EpisodeResolver.LiveGood[EpisodeResolver.SiteRoot(u.Host)] = cur.GetInt32();
            }
        }
        catch { }
    }

    private void UpdateCapture()
    {
        var list = _sniffer.Snapshot();
        // chaque vidéo vue est vérifiée (durée, taille) ; les pubs courtes sont écartées du choix
        string ua = _browser.CoreWebView2?.Settings.UserAgent ?? "";
        foreach (var m in list.Where(x => !x.Checked).Take(6))
            _ = Task.Run(async () => { if (await MediaCheck.RunAsync(m, ua, _checkTools)) BeginInvoke(new Action(UpdateCapture)); });
        var real = list.Where(x => !x.Checked || x.LooksReal).ToList();
        _capture.Visible = list.Count > 0;
        if (list.Count > 0)
        {
            var best = list.Where(x => x.LooksReal).OrderByDescending(x => x.Seconds).ThenByDescending(x => x.Size).FirstOrDefault() ?? MediaSniffer.Pick(real.Count > 0 ? real : list, Quality);
            if (best != null && best.LooksReal) { Recipes.Learn(_browser.Source?.ToString() ?? "", best); _ = LearnServerAsync(); } // on retient d'où vient la vraie vidéo et sur quel lecteur
            _capture.Text = $"Télécharger cette vidéo • {best?.LabelFor(Q.Values[Math.Max(0, _quality.SelectedIndex)], _settings.ReduceSize)}";
            _capture.Location = new Point(_capture.Parent!.Width - _capture.Width - 18, 14);
            _capture.BringToFront();
        }
        _dlBtn.Text = list.Count > 0 ? $"Télécharger la vidéo ({list.Count})" : "Télécharger la vidéo";
    }

    private (string Series, string Title, double? Number) PageInfo()
    {
        string page = _browser.Source?.ToString() ?? "";
        string docTitle = _browser.CoreWebView2?.DocumentTitle ?? "";
        double? n = UrlTools.Episode(page) ?? UrlTools.Episode(docTitle);
        string series = _detected.Items.Count > 0 ? _detected.Series : EpisodeResolver.CleanTitle(docTitle, page);
        string title = n.HasValue ? $"Épisode {n.Value:g}" : UrlTools.Sanitize(docTitle.Length > 0 ? docTitle : "Vidéo");
        return (series, title, n);
    }

    private void DownloadCurrent(MediaInfo? chosen)
    {
        if (_downloads == null) return;
        string page = _browser.Source?.ToString() ?? "";
        if (!page.StartsWith("http")) { _header.SetStatus("Ouvre d'abord la page d'une vidéo", Theme.Orange); return; }
        var seen = _sniffer.Snapshot();
        var media = chosen ?? seen.Where(x => x.LooksReal).OrderByDescending(x => x.Seconds).ThenByDescending(x => x.Size).FirstOrDefault()
                    ?? MediaSniffer.Pick(seen.Any(x => !x.Checked || x.LooksReal) ? seen.Where(x => !x.Checked || x.LooksReal).ToList() : seen, Quality);
        var (series, title, n) = PageInfo();
        var alternates = chosen != null ? new List<string>() : seen.Where(m => m.Url != media?.Url).Select(m => m.Url).ToList();
        int added = _downloads.Add(new[] { (page, series, title, n, media, alternates, "") }, Quality);
        _header.SetStatus(added > 0 ? (media != null ? $"Ajouté • {media.Label}" : "Ajouté • la vidéo sera cherchée sur la page") : "Déjà dans la file", added > 0 ? Theme.Green : Theme.Orange);
    }

    private void ShowCapturedMenu(Control anchor)
    {
        var m = DarkMenuRenderer.Create();
        var list = _sniffer.Snapshot();
        if (list.Count == 0) m.Items.Add(new ToolStripMenuItem("Aucune vidéo détectée : lance la lecture") { Enabled = false });
        foreach (var x in list.OrderByDescending(v => v.LooksReal).ThenByDescending(v => v.Seconds).ThenByDescending(v => v.Size)) { var it = x; string host = Uri.TryCreate(it.Url, UriKind.Absolute, out var hu) ? hu.Host : ""; m.Items.Add(new ToolStripMenuItem(it.Label + "  —  " + host, null, (_, _) => DownloadCurrent(it))); }
        m.Show(anchor, new Point(0, anchor.Height));
    }

    private async Task DetectSeriesAsync()
    {
        if (!_settings.DetectSeries || _browser.CoreWebView2 == null) return;
        string page = _browser.Source?.ToString() ?? "";
        if (!page.StartsWith("http")) return;
        _detected = ("", new()); _detectedUrl = page;
        foreach (int wait in new[] { 1200, 3500, 5000 })
        {
            await Task.Delay(wait);
            if ((_browser.Source?.ToString() ?? "") != page) return;
            try
            {
                var r = EpisodeResolver.ParseSeries(await _browser.CoreWebView2.ExecuteScriptAsync(EpisodeResolver.SeriesJs), page);
                if (r.Items.Count >= 2) { _detected = r; break; }
            }
            catch { }
        }
        if (_detected.Items.Count < 2) return;
        if (_autoSeries) { _autoSeries = false; _ = AnalyzeAsync(true); }
        var gnames = _detected.Items.Select(i => i.Group).Where(g => g.Length > 0).Distinct().ToList();
        ShowInfo($"Série détectée : {_detected.Series} — {_detected.Items.Count(i => i.Group == _detected.Items[0].Group)} épisodes{(gnames.Count > 1 ? " (" + string.Join(" / ", gnames) + ")" : "")}", ("Choisir les épisodes", Theme.Violet, () => _ = AnalyzeAsync(false)),
                 ($"Tout télécharger ({AppSettings.QualityText(Quality)})", Theme.Green, () => _ = AnalyzeAsync(true)));
    }

    private Task AnalyzeAsync(bool all) => Busy("Analyse de la série…", async () =>
    {
        if (_downloads == null || _browser.CoreWebView2 == null) return;
        string page = _browser.Source?.ToString() ?? "";
        // toujours relue sur la page actuelle (le site a pu changer de vidéo sans recharger)
        var r = EpisodeResolver.ParseSeries(await _browser.CoreWebView2.ExecuteScriptAsync(EpisodeResolver.SeriesJs), page);
        if (r.Items.Count < 2 && _detectedUrl == page) r = _detected;
        if (r.Items.Count < 2)
        {
            // page d'un seul épisode : on va chercher la page de la série qu'elle indique, puis on relit
            string parent = "";
            try { parent = System.Text.Json.JsonSerializer.Deserialize<string>(await _browser.CoreWebView2.ExecuteScriptAsync(EpisodeResolver.SeriesPageJs)) ?? ""; } catch { }
            if (parent.StartsWith("http"))
            {
                _header.SetStatus("Ouverture de la page de la série…", Theme.Orange);
                var done = new TaskCompletionSource<bool>();
                void OnDone(object? _, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult(e.IsSuccess);
                _browser.CoreWebView2.NavigationCompleted += OnDone;
                try { _browser.CoreWebView2.Navigate(parent); await Task.WhenAny(done.Task, Task.Delay(20000)); }
                finally { _browser.CoreWebView2.NavigationCompleted -= OnDone; }
                foreach (int wait in new[] { 2000, 3000, 4000 })
                {
                    await Task.Delay(wait);
                    string pp = _browser.Source?.ToString() ?? parent;
                    var r2 = EpisodeResolver.ParseSeries(await _browser.CoreWebView2.ExecuteScriptAsync(EpisodeResolver.SeriesJs), pp);
                    if (r2.Items.Count >= Math.Max(1, r.Items.Count)) { r = r2; page = pp; }
                    if (r.Items.Count >= 2) break;
                }
            }
        }
        {
            if (r.Items.Count < 1) { _header.SetStatus("Aucune liste d'épisodes sur cette page (ouvre la page de la série)", Theme.Red); return; }
            _detected = r; _detectedUrl = page;
        }
        double? cur = UrlTools.Episode(page);
        if (cur == null)
        {
            // « …/episodes/1 » : numéro de l'épisode ouvert
            var em = System.Text.RegularExpressions.Regex.Match(_browser.Source?.ToString() ?? page, @"/(?:episodes?|ep)/0*(\d{1,4})/?(?:[?#].*)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (em.Success) cur = double.Parse(em.Groups[1].Value);
        }
        // l'épisode ouvert dans le navigateur garde la vidéo déjà trouvée : il part tout de suite
        var curMedia = _sniffer.Snapshot().Where(x => x.LooksReal).OrderByDescending(x => x.Seconds).ThenByDescending(x => x.Size).FirstOrDefault();
        string openPage = _browser.Source?.ToString() ?? "";
        List<EpisodeItem> pick; int q = Quality; bool paused = _settings.StartPaused; string series = r.Series;
        string firstGroup = r.Items[0].Group;
        if (all) pick = r.Items.Where(e => e.Group == firstGroup).ToList(); // 1re liste (ex. VF)
        else
        {
            using var f = new EpisodesForm(r.Series, r.Items, Quality, cur, _settings.StartPaused);
            if (f.ShowDialog(this) != DialogResult.OK || f.Selected.Count == 0) return;
            pick = f.Selected; q = f.Quality; paused = f.AddPaused; series = f.SeriesName;
        }
        bool firstOfGroup(EpisodeItem e) => e.Group == r.Items.First(x => x.Number == e.Number).Group;
        int added = _downloads.Add(pick.Select(e => (e.Url, series, $"Épisode {e.Number:g}{(e.Group.Length > 0 && r.Items.Select(x => x.Group).Distinct().Count() > 1 ? " " + e.Group : "")}", (double?)e.Number,
            curMedia != null && (e.ClickRef.Length == 0 && EpisodeResolver.SameUrl(e.Url, openPage) || cur.HasValue && e.Number == cur.Value && firstOfGroup(e)) ? curMedia : (MediaInfo?)null,
            new List<string>(), e.ClickRef)), q, paused);
        HideInfo();
        _header.SetStatus($"{added} épisode(s) ajouté(s) • {AppSettings.QualityText(q)}", Theme.Green);
    });

    private void AddLinks()
    {
        if (_downloads == null) return;
        using var f = new AddUrlsForm(Quality, _settings.StartPaused);
        if (f.ShowDialog(this) != DialogResult.OK || f.Urls.Count == 0) return;
        int added = _downloads.Add(f.Urls.Select(u => (u, UrlTools.GuessSeries(u), UrlTools.Episode(u) is double n ? $"Épisode {n:g}" : UrlTools.Sanitize(Path.GetFileNameWithoutExtension(new Uri(u).AbsolutePath)), UrlTools.Episode(u), (MediaInfo?)null)), f.Quality, f.AddPaused);
        _header.SetStatus($"{added} lien(s) ajouté(s)", Theme.Green);
    }

    private void CheckClipboard()
    {
        try
        {
            if (!Clipboard.ContainsText()) return;
            string t = Clipboard.GetText().Trim();
            if (t == _lastClip) return;
            _lastClip = t;
            if (t.Length > 2000 || !UrlTools.LooksLikeVideoLink(t) || t == (_browser.Source?.ToString() ?? "")) return;
            ShowInfo("Lien vidéo copié : " + (t.Length > 70 ? t[..69] + "…" : t), ("Ajouter à la file", Theme.Green, () =>
            {
                _downloads?.Add(new[] { (t, UrlTools.GuessSeries(t), UrlTools.Episode(t) is double n ? $"Épisode {n:g}" : "Vidéo", UrlTools.Episode(t), (MediaInfo?)null) }, Quality);
                HideInfo();
            }), ("Ouvrir", Theme.Surface3, () => { Navigate(t); HideInfo(); }));
        }
        catch { }
    }

    private void ShowInfo(string text, params (string Text, Color Color, Action Click)[] buttons)
    {
        _infoText.Text = text;
        _infoButtons.Controls.Clear();
        var close = new ModernButton("", Glyph.Clear, Theme.Surface3, 32);
        close.Click += (_, _) => HideInfo();
        _infoButtons.Controls.Add(close);
        foreach (var b in buttons.Reverse()) { var btn = new ModernButton(b.Text, "", b.Color, 32) { Font = Theme.Body }; var a = b.Click; btn.Click += (_, _) => a(); _infoButtons.Controls.Add(btn); }
        _info.Visible = true;
    }

    private void HideInfo() => _info.Visible = false;

    private async Task Busy(string status, Func<Task> work)
    {
        if (_busy) return;
        _busy = true; UseWaitCursor = true; _header.SetStatus(status, Theme.Violet);
        try { await work(); }
        catch (Exception ex) { _header.SetStatus(ex.Message, Theme.Red); }
        finally { _busy = false; UseWaitCursor = false; }
    }

    // ═════════════════════════ File ═════════════════════════

    private void Each(Action<int> a, bool reverse = false)
    {
        var ids = _queue.SelectedIds();
        if (reverse) ids.Reverse();
        foreach (int id in ids) a(id);
    }

    private void TogglePause()
    {
        if (_downloads == null) return;
        var c = _downloads.Counts();
        if (c.Active + c.Queued > 0) _downloads.PauseAll(); else _downloads.ResumeAll();
    }

    private void Remove(bool file)
    {
        var ids = _queue.SelectedIds();
        if (ids.Count == 0 || _downloads == null) return;
        if (file && MessageBox.Show(this, $"Supprimer {ids.Count} vidéo(s) du disque aussi ?", "Supprimer", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        foreach (int id in ids) _downloads.Remove(id, file);
    }

    private void OpenSelected()
    {
        var j = _queue.SelectedJob;
        if (j?.State == JobState.Saved && File.Exists(j.Target)) { try { Process.Start(new ProcessStartInfo(j.Target) { UseShellExecute = true }); } catch { } }
        else _header.SetStatus("La vidéo n'est pas encore prête", Theme.Orange);
    }

    private void QueueMenu(Point at)
    {
        if (_downloads == null) return;
        var ids = _queue.SelectedIds();
        var m = DarkMenuRenderer.Create();
        void A(string t, Action a) { var i = new ToolStripMenuItem(t) { Enabled = ids.Count > 0 }; i.Click += (_, _) => { a(); Refresh2(); }; m.Items.Add(i); }
        A("Pause", () => Each(id => _downloads.Pause(id)));
        A("Reprendre", () => Each(id => _downloads.Resume(id)));
        A("Arrêter (reprise possible)", () => Each(id => _downloads.Stop(id)));
        A("Recommencer depuis zéro", () => Each(id => _downloads.Retry(id)));
        A("Télécharger en priorité", () => _downloads.MoveToTop(ids));
        m.Items.Add(new ToolStripSeparator());
        A("Ouvrir la vidéo", OpenSelected);
        A("Ouvrir la page dans le navigateur", () => { var j = _queue.SelectedJob; if (j != null) Navigate(j.Url); });
        A("Copier le lien", () => { try { Clipboard.SetText(string.Join(Environment.NewLine, ids.Select(id => _downloads.Find(id)?.Url))); _lastClip = Clipboard.GetText(); } catch { } });
        m.Items.Add(new ToolStripSeparator());
        A("Retirer de la file", () => Remove(false));
        A("Supprimer avec le fichier…", () => Remove(true));
        m.Show(_queue, at);
    }

    private void Refresh2()
    {
        if (_downloads == null || _closing) return;
        _dirty = false; _lastRefresh = DateTime.Now;
        if (WindowState == FormWindowState.Minimized) return;
        var s = _downloads.Snapshot();
        _queue.SetItems(s);
        int act = s.Count(j => j.State.IsRunning()), q = s.Count(j => j.State == JobState.Queued);
        _cActive.SetValue(act); _cQueued.SetValue(q); _cPaused.SetValue(s.Count(j => j.State == JobState.Paused)); _cSaved.SetValue(s.Count(j => j.State == JobState.Saved)); _cErr.SetValue(s.Count(j => j.State == JobState.Error));
        bool can = act + q > 0;
        string label = can ? "Tout mettre en pause" : "Tout reprendre";
        if (_pauseToggle.Text != label) { _pauseToggle.Text = label; _pauseToggle.GlyphText = can ? Glyph.Pause : Glyph.Play; _pauseToggle.AccentColor = can ? Theme.Orange : Theme.Green; }
        double secs = (DateTime.Now - _lastSample).TotalSeconds;
        if (secs >= 0.5) { long b = _downloads.TotalBytes; _speed = _speed * 0.5 + (b - _lastBytes) / secs * 0.5; _lastBytes = b; _lastSample = DateTime.Now; }
        var cpu = _cpu.Sample();
        _footerLeft.Text = $"↓ {Theme.FormatBytes(_speed)}/s{(_settings.SpeedLimitKBps > 0 ? $" (limite {_settings.SpeedLimitKBps} Ko/s)" : "")}   •   Reçu : {Theme.FormatBytes(_downloads.TotalBytes)}   •   {act}/{_settings.MaxParallel} actifs   •   Pubs bloquées : {_ads.Blocked:N0}";
        _footerRight.Text = $"CPU {cpu.AppCpu:0}% • RAM {cpu.RamMb:0} Mo • yt-dlp {(_tools.YtDlp != null ? "✓" : "—")} • ffmpeg {(_tools.Ffmpeg != null ? "✓" : "—")} • V3.8 (12/12) By Iarrhi";
        Text = act > 0 ? $"Episode Search Video — {act} en cours" : "Episode Search Video";
        Detail();
    }

    private void Detail()
    {
        var j = _queue.SelectedJob;
        if (j == null) { _detail.Text = "Clic droit = toutes les actions • Espace = pause/reprise • les vidéos reprennent où elles s'étaient arrêtées."; return; }
        string size = j.TotalBytes > 0 ? $"{Theme.FormatBytes(j.ReceivedBytes)} / {Theme.FormatBytes(j.TotalBytes)}" : j.Segments > 0 ? $"{j.SegmentsDone}/{j.Segments} morceaux" : "";
        _detail.Text = $"#{j.Id} {j.State.Label()} • {j.Kind} • {j.QualityLabel} • {size}{(j.Connections > 1 ? $" • {j.Connections} connexions" : "")}{(j.Error.Length > 0 ? " • ⚠ " + j.Error : "")}\n{(j.Target.Length > 0 ? j.Target : j.Url)}";
    }

    private void Drained(int saved, int errors)
    {
        if (_settings.SoundWhenQueueDone) MessageBeep(0x40);
        Balloon("File terminée", $"{saved} vidéo(s) enregistrée(s){(errors > 0 ? $", {errors} erreur(s)" : "")}.", true);
        switch (_settings.EndAction)
        {
            case EndOfQueueAction.OpenFolder: Explorer(_settings.DownloadFolder); break;
            case EndOfQueueAction.CloseApp: Close(); break;
            case EndOfQueueAction.ShutdownPc:
                _settings.EndAction = EndOfQueueAction.Nothing;
                try
                {
                    Process.Start(new ProcessStartInfo("shutdown", "/s /t 60") { CreateNoWindow = true, UseShellExecute = false });
                    if (MessageBox.Show(this, "Le PC s'éteint dans 60 secondes. Annuler ?", "Arrêt", MessageBoxButtons.YesNo) == DialogResult.Yes)
                        Process.Start(new ProcessStartInfo("shutdown", "/a") { CreateNoWindow = true, UseShellExecute = false });
                }
                catch { }
                break;
        }
    }

    private void Balloon(string t, string m, bool force = false)
    {
        if (!force && (DateTime.Now - _lastBalloon).TotalSeconds < 4) return;
        _lastBalloon = DateTime.Now;
        try { _tray.ShowBalloonTip(4000, t, m, ToolTipIcon.Info); } catch { }
    }

    private void OpenSettings()
    {
        using var f = new SettingsForm(_settings, _tools, _ads);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        SettingsStore.Save(_settings);
        _downloads?.ApplySettings();
        _quality.SelectedIndex = Math.Max(0, Array.IndexOf(Q.Values, _settings.DefaultQuality));
        if (_settings.WatchClipboard) _clipTimer.Start(); else _clipTimer.Stop();
        _header.SetStatus("Paramètres enregistrés ✓", Theme.Green);
    }

    private static void Explorer(string dir, string? select = null)
    {
        try
        {
            Directory.CreateDirectory(dir);
            if (select != null && File.Exists(select)) Process.Start("explorer.exe", $"/select,\"{select}\"");
            else Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void WebKey(string code)
    {
        var p = code.Split(':');
        if (p.Length != 2) return;
        Keys k = p[1] switch { "d" => Keys.D, "e" => Keys.E, "p" => Keys.P, "l" => Keys.L, "o" => Keys.O, "," => Keys.Oemcomma, "f1" => Keys.F1, _ => Keys.None };
        if (k == Keys.None) return;
        var m = new Message();
        ProcessCmdKey(ref m, k | (p[0].Contains('c') ? Keys.Control : 0) | (p[0].Contains('s') ? Keys.Shift : 0));
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.L: _url.Focus(); _url.SelectAll(); return true;
            case Keys.Control | Keys.F: OpenSearch(""); return true;
            case Keys.F5: _trustedNav = true; _browser.Reload(); return true;
            case Keys.Control | Keys.D: DownloadCurrent(null); return true;
            case Keys.Control | Keys.E: _ = AnalyzeAsync(false); return true;
            case Keys.Control | Keys.Shift | Keys.D: _ = AnalyzeAsync(true); return true;
            case Keys.Control | Keys.P: TogglePause(); return true;
            case Keys.Control | Keys.O: Explorer(_settings.DownloadFolder); return true;
            case Keys.Control | Keys.Oemcomma: OpenSettings(); return true;
            case Keys.F1: using (var f = new AboutForm()) f.ShowDialog(this); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_closing) return;
        if (_downloads != null && e.CloseReason == CloseReason.UserClosing && _downloads.Counts().Active > 0 &&
            MessageBox.Show(this, "Des vidéos sont en cours. Quitter ? (elles reprendront au prochain lancement)", "Quitter", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        { e.Cancel = true; return; }
        _closing = true;
        _timer.Stop(); _clipTimer.Stop();
        _settings.WindowMaximized = WindowState == FormWindowState.Maximized;
        if (WindowState == FormWindowState.Normal && !_settings.Compact) { _settings.WindowWidth = Width; _settings.WindowHeight = Height; }
        if (!_settings.Compact) try { _settings.SplitterDistance = _split.SplitterDistance; } catch { }
        SettingsStore.Save(_settings);
        _tray.Visible = false; _tray.Dispose();
        _downloads?.Dispose();
        _resolver?.Dispose();
    }

    // ═════════════════════════ En-tête ═════════════════════════

    private sealed class HeaderBar : Control
    {
        private string _status = "Initialisation…";
        private Color _color = Theme.Orange;
        public HeaderBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Top; Height = 58;
        }
        public void SetStatus(string t, Color c) { _status = t; _color = c; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.HighQuality(g);
            using (var b = new LinearGradientBrush(ClientRectangle, Color.FromArgb(14, 20, 44), Color.FromArgb(22, 14, 48), 0f)) g.FillRectangle(b, ClientRectangle);
            using (var l = new LinearGradientBrush(new Rectangle(0, Height - 2, Math.Max(1, Width), 2), Theme.Accent, Theme.Violet, 0f)) g.FillRectangle(l, 0, Height - 2, Width, 2);
            g.DrawImage(Theme.Logo, new Rectangle(14, 9, 40, 40));
            TextRenderer.DrawText(g, "Episode Search Video", Theme.Title, new Point(62, 8), Theme.Text);
            int tw = TextRenderer.MeasureText("Episode Search Video", Theme.Title).Width;
            var badge = new RectangleF(62 + tw + 4, 13, 34, 18);
            using (var p = Theme.Rounded(badge, 9)) using (var bb = new LinearGradientBrush(badge, Theme.Accent, Theme.Violet, 0f)) g.FillPath(bb, p);
            TextRenderer.DrawText(g, "V1", Theme.Small, Rectangle.Round(badge), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "Anime • Séries • Films → MP4   |   By Iarrhi", Theme.Small, new Point(64, 34), Theme.Muted);
            var sz = TextRenderer.MeasureText(_status, Theme.Body);
            int w = Math.Min(sz.Width + 34, Math.Max(120, Width / 2));
            var pill = new RectangleF(Width - w - 16, 15, w, 28);
            using (var p = Theme.Rounded(pill, 14)) using (var pb = new SolidBrush(Color.FromArgb(40, _color))) using (var pp = new Pen(Color.FromArgb(110, _color))) { g.FillPath(pb, p); g.DrawPath(pp, p); }
            using (var d = new SolidBrush(_color)) g.FillEllipse(d, pill.X + 12, pill.Y + 10, 8, 8);
            TextRenderer.DrawText(g, _status, Theme.Body, new Rectangle((int)pill.X + 26, (int)pill.Y, (int)pill.Width - 32, (int)pill.Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
