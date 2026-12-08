using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using EpisodeSearchVideo.Models;
using EpisodeSearchVideo.Services;

namespace EpisodeSearchVideo.UI;

internal static class Q
{
    public static readonly int[] Values = { 0, 1080, 720, 480, 360, 240 };
    public static ComboBox Combo(int value)
    {
        var c = Ui.Combo("Meilleure", "1080p", "720p", "480p", "360p", "240p");
        c.Width = 120;
        c.SelectedIndex = Math.Max(0, Array.IndexOf(Values, value));
        return c;
    }
    public static int Of(ComboBox c) => Values[Math.Max(0, c.SelectedIndex)];
}

// ═════════════════════════ Choix des épisodes d'une série ═════════════════════════

public sealed class EpisodesForm : ThemedForm
{
    private readonly ListView _list = new() { Dock = DockStyle.Fill, CheckBoxes = true };
    private readonly NumericUpDown _from, _to;
    private readonly ComboBox _quality;
    private readonly CheckBox _paused;
    private readonly TextBox _series = Ui.TextBox();
    private readonly Label _count = Ui.Label("", Theme.BodyBold);
    private bool _bulk;

    public List<EpisodeItem> Selected { get; private set; } = new();
    public int Quality => Q.Of(_quality);
    public bool AddPaused => _paused.Checked;
    public string SeriesName => UrlTools.Sanitize(_series.Text);

    public EpisodesForm(string series, List<EpisodeItem> eps, int quality, double? current, bool startPaused)
    {
        Text = $"{series} — {eps.Count} épisodes détectés";
        Size = new Size(900, 680);
        MinimumSize = new Size(720, 500);
        StartPosition = FormStartPosition.CenterParent;
        Ui.StyleList(_list);
        _list.Columns.Add("N°", 80);
        _list.Columns.Add("Titre", 300);
        _list.Columns.Add("Liste", 110);
        _list.Columns.Add("Adresse", 340);
        string first = eps.Count > 0 ? eps[0].Group : "";
        foreach (var e in eps)
            _list.Items.Add(new ListViewItem(new[] { e.Number.ToString("g", CultureInfo.InvariantCulture), e.Title, e.Group, e.ClickRef.Length > 0 ? "bouton sur la page" : e.Url })
            { Checked = e.Group == first && (!current.HasValue || e.Number >= current.Value), Tag = e });
        _list.ItemChecked += (_, _) => { if (!_bulk) Count(); };

        decimal min = (decimal)eps.Min(e => e.Number), max = (decimal)eps.Max(e => e.Number);
        _from = new NumericUpDown { Minimum = 0, Maximum = 100000, DecimalPlaces = 1, Value = current.HasValue ? (decimal)current.Value : min, Width = 80, BackColor = Theme.Surface2, ForeColor = Theme.Text };
        _to = new NumericUpDown { Minimum = 0, Maximum = 100000, DecimalPlaces = 1, Value = max, Width = 80, BackColor = Theme.Surface2, ForeColor = Theme.Text };
        _quality = Q.Combo(quality);
        _paused = Ui.Check("Ajouter en pause", startPaused);
        _series.Text = series; _series.Width = 260;

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 10, 12, 4), BackColor = Theme.Surface, WrapContents = true };
        var range = new ModernButton("Cocher la plage", Glyph.Check, Theme.Violet, 30) { Font = Theme.Body };
        range.Click += (_, _) => Set(e => e.Number >= (double)_from.Value && e.Number <= (double)_to.Value);
        var all = new ModernButton("Tout", "", Theme.Surface3, 30) { Font = Theme.Body };
        var none = new ModernButton("Aucun", "", Theme.Surface3, 30) { Font = Theme.Body };
        all.Click += (_, _) => Set(_ => true);
        none.Click += (_, _) => Set(_ => false);
        top.Controls.AddRange(new Control[] { L("Série"), _series, L("Qualité"), _quality, L("Du n°"), _from, L("au n°"), _to, range, all, none, _paused });

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 10, 12, 8), BackColor = Theme.Surface };
        var ok = new ModernButton("Ajouter à la file", Glyph.Download, Theme.Green, 36);
        var cancel = new ModernButton("Annuler", "", Theme.Surface3, 36) { DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => { Selected = _list.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (EpisodeItem)i.Tag!).ToList(); DialogResult = DialogResult.OK; Close(); };
        _count.Margin = new Padding(10, 9, 10, 0);
        bottom.Controls.AddRange(new Control[] { ok, cancel, _count });
        AcceptButton = ok; CancelButton = cancel;
        var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 6, 12, 4), BackColor = Theme.Bg };
        center.Controls.Add(_list);
        Controls.Add(center); Controls.Add(bottom); Controls.Add(top);
        Count();
    }

    private static Label L(string t) { var l = Ui.Label(t, Theme.Body, Theme.Muted); l.Margin = new Padding(6, 7, 2, 0); return l; }

    private void Set(Func<EpisodeItem, bool> f)
    {
        _bulk = true; _list.BeginUpdate();
        foreach (ListViewItem i in _list.Items) i.Checked = f((EpisodeItem)i.Tag!);
        _list.EndUpdate(); _bulk = false; Count();
    }

    private void Count() => _count.Text = $"{_list.Items.Cast<ListViewItem>().Count(i => i.Checked)} / {_list.Items.Count} épisode(s)";
}

// ═════════════════════════ Ajout de liens ═════════════════════════

public sealed class AddUrlsForm : ThemedForm
{
    private readonly TextBox _text = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, Font = Theme.Mono };
    private readonly ComboBox _quality;
    private readonly CheckBox _paused;
    public List<string> Urls { get; private set; } = new();
    public int Quality => Q.Of(_quality);
    public bool AddPaused => _paused.Checked;

    public AddUrlsForm(int quality, bool paused)
    {
        Text = "Ajouter des liens (pages d'épisodes, MP4, m3u8)";
        Size = new Size(780, 520);
        StartPosition = FormStartPosition.CenterParent;
        _quality = Q.Combo(quality);
        _paused = Ui.Check("En pause", paused);
        try { if (Clipboard.ContainsText() && Parse(Clipboard.GetText()).Count > 0) _text.Text = Clipboard.GetText(); } catch { }
        var frame = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        frame.Controls.Add(_text);
        var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 10, 14, 8), BackColor = Theme.Bg };
        center.Controls.Add(frame);
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 10, 12, 8), BackColor = Theme.Surface };
        var ok = new ModernButton("Ajouter", Glyph.Add, Theme.Green, 36);
        var cancel = new ModernButton("Annuler", "", Theme.Surface3, 36) { DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => { Urls = Parse(_text.Text); DialogResult = DialogResult.OK; Close(); };
        _paused.Margin = new Padding(10, 9, 6, 0); _quality.Margin = new Padding(6, 6, 6, 0);
        bottom.Controls.AddRange(new Control[] { ok, cancel, _paused, _quality });
        CancelButton = cancel;
        Controls.Add(center); Controls.Add(bottom);
    }

    public static List<string> Parse(string t) => Regex.Matches(t ?? "", @"https?://[^\s""'<>]+").Select(m => m.Value.TrimEnd('.', ',', ';', ')')).Distinct().ToList();
}

// ═════════════════════════ Catalogue ═════════════════════════

public sealed class CatalogForm : ThemedForm
{
    private readonly List<CatalogSite> _list;
    private readonly ListView _view = new() { Dock = DockStyle.Fill };
    public string? OpenUrl { get; private set; }

    public CatalogForm()
    {
        _list = Catalog.Load();
        Text = "Catalogue de sites";
        Size = new Size(860, 560);
        StartPosition = FormStartPosition.CenterParent;
        Ui.StyleList(_view);
        _view.Columns.Add("Nom", 180); _view.Columns.Add("Type", 120); _view.Columns.Add("Adresse", 300); _view.Columns.Add("Note", 220);
        _view.DoubleClick += (_, _) => Open();
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 10, 12, 6), BackColor = Theme.Surface };
        bar.Controls.AddRange(new Control[]
        {
            B("Ouvrir", Glyph.Globe, Theme.Accent, Open),
            B("Ajouter un site", Glyph.Add, Theme.Green, () => Edit(null)),
            B("Modifier", Glyph.Settings, Theme.Surface3, () => { if (Sel != null) Edit(Sel); }),
            B("Supprimer", Glyph.Delete, Theme.Blend(Theme.Red, Theme.Surface, 0.45), () => { if (Sel != null) { _list.Remove(Sel); Save(); } }),
            B("Liste d'origine", Glyph.Refresh, Theme.Surface3, () => { _list.Clear(); _list.AddRange(Catalog.Defaults()); Save(); })
        });
        var hint = Ui.Label("Ajoute tes propres sites : ils apparaissent sur la page d'accueil. Le moteur fonctionne sur tout site qui ne protège pas ses vidéos.", Theme.Small, Theme.Muted, DockStyle.Bottom);
        hint.Height = 26; hint.Padding = new Padding(12, 4, 0, 0);
        var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 6, 12, 4), BackColor = Theme.Bg };
        center.Controls.Add(_view);
        Controls.Add(center); Controls.Add(hint); Controls.Add(bar);
        Fill();
    }

    private CatalogSite? Sel => _view.SelectedItems.Count > 0 ? (CatalogSite)_view.SelectedItems[0].Tag! : null;
    private ModernButton B(string t, string g, Color c, Action a) { var b = new ModernButton(t, g, c, 32) { Font = Theme.Body }; b.Click += (_, _) => a(); return b; }
    private void Save() { Catalog.Save(_list); Fill(); }
    private void Open() { if (Sel != null) { OpenUrl = Sel.Url; DialogResult = DialogResult.OK; Close(); } }

    private void Fill()
    {
        _view.BeginUpdate(); _view.Items.Clear();
        foreach (var s in _list) _view.Items.Add(new ListViewItem(new[] { s.Name, s.Type, s.Url, s.Note }) { Tag = s });
        _view.EndUpdate();
    }

    private void Edit(CatalogSite? site)
    {
        var s = site ?? new CatalogSite();
        using var f = new ThemedForm { Text = site == null ? "Ajouter un site" : "Modifier", Size = new Size(520, 300), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(16, 14, 16, 6) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var name = Ui.TextBox(s.Name); var url = Ui.TextBox(s.Url); var type = Ui.TextBox(s.Type); var note = Ui.TextBox(s.Note);
        foreach (var (l, c) in new (string, Control)[] { ("Nom", name), ("Adresse", url), ("Type", type), ("Note", note) })
        { var lb = Ui.Label(l, Theme.Body, Theme.Muted); lb.Margin = new Padding(0, 8, 0, 0); c.Width = 360; c.Margin = new Padding(0, 4, 0, 4); t.Controls.Add(lb); t.Controls.Add(c); }
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 9, 12, 8), BackColor = Theme.Surface };
        var ok = new ModernButton("OK", Glyph.Check, Theme.Accent, 34);
        ok.Click += (_, _) =>
        {
            string u = url.Text.Trim(); if (!u.Contains("://")) u = "https://" + u;
            if (!Uri.TryCreate(u, UriKind.Absolute, out _)) return;
            s.Name = name.Text.Trim().Length > 0 ? name.Text.Trim() : new Uri(u).Host; s.Url = u; s.Type = type.Text.Trim(); s.Note = note.Text.Trim();
            f.DialogResult = DialogResult.OK; f.Close();
        };
        bottom.Controls.Add(ok);
        f.AcceptButton = ok;
        f.Controls.Add(t); f.Controls.Add(bottom);
        if (f.ShowDialog(this) == DialogResult.OK) { if (site == null) _list.Add(s); Save(); }
    }
}

// ═════════════════════════ Paramètres ═════════════════════════

public sealed class SettingsForm : ThemedForm
{
    private readonly AppSettings _s;
    private readonly Tools _tools;
    private readonly AdBlocker _ads;
    private readonly TextBox _folder = Ui.TextBox(), _template = Ui.TextBox(), _home = Ui.TextBox();
    private readonly CheckBox _reduce;
    private readonly CheckBox _perSeries, _skip, _paused, _remux, _block, _redir, _clip, _series, _notify, _sound, _tray;
    private readonly NumericUpDown _parallel, _conn, _limit, _retry;
    private readonly ComboBox _quality;
    private readonly ComboBox _end = Ui.Combo("Ne rien faire", "Ouvrir le dossier", "Fermer l'application", "Éteindre le PC (cette fois)");
    private readonly Label _toolStatus = Ui.Label("", Theme.Small, Theme.Muted);
    private readonly Label _adStatus = Ui.Label("", Theme.Small, Theme.Muted);

    public SettingsForm(AppSettings s, Tools tools, AdBlocker ads)
    {
        _s = s; _tools = tools; _ads = ads;
        Text = "Paramètres — Episode Search Video";
        Size = new Size(840, 800);
        StartPosition = FormStartPosition.CenterParent;
        _folder.Text = s.DownloadFolder; _folder.Width = 380;
        _template.Text = s.FileNameTemplate; _template.Width = 260;
        _home.Text = s.HomeUrl; _home.Width = 380;
        _perSeries = Ui.Check("Un sous-dossier par série", s.FolderPerSeries);
        _skip = Ui.Check("Ignorer les vidéos déjà téléchargées", s.SkipExisting);
        _paused = Ui.Check("Ajouter les vidéos en pause (je lance moi-même)", s.StartPaused);
        _remux = Ui.Check("Convertir les flux .ts en .mp4 (nécessite ffmpeg)", s.RemuxToMp4);
        _block = Ui.Check("Bloquer les pubs, pop-ups et redirections (au redémarrage)", s.BlockAds);
        _redir = Ui.Check("Pare-pubs : les pubs et redirections s'ouvrent et se ferment en arrière-plan (la vidéo reste)", s.BlockRedirects);
        _clip = Ui.Check("Surveiller le presse-papiers (lien vidéo copié → proposer le téléchargement)", s.WatchClipboard);
        _series = Ui.Check("Détecter automatiquement les séries sur les pages", s.DetectSeries);
        _notify = Ui.Check("Notification à chaque vidéo terminée", s.NotifyEach);
        _sound = Ui.Check("Son quand la file est finie", s.SoundWhenQueueDone);
        _tray = Ui.Check("Réduire près de l'horloge", s.MinimizeToTray);
        _parallel = Ui.Number(1, 8, Math.Clamp(s.MaxParallel, 1, 8));
        _conn = Ui.Number(1, 32, Math.Clamp(s.Connections, 1, 32));
        _limit = Ui.Number(0, 1000000, s.SpeedLimitKBps, 110);
        _retry = Ui.Number(0, 6, s.AutoRetry);
        _quality = Q.Combo(s.DefaultQuality);
        _end.SelectedIndex = (int)s.EndAction;

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true, Padding = new Padding(18, 10, 18, 10) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220)); body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var browse = new ModernButton("Parcourir…", Glyph.Folder, Theme.Surface3, 30);
        browse.Click += (_, _) => { using var d = new FolderBrowserDialog { SelectedPath = _folder.Text }; if (d.ShowDialog(this) == DialogResult.OK) _folder.Text = d.SelectedPath; };

        Sec(body, "Enregistrement");
        Row(body, "Dossier des vidéos", F(_folder, browse));
        Row(body, "", _perSeries);
        Row(body, "Nom des fichiers", F(_template, Ui.Label("{serie} {titre} {numero} {qualite}", Theme.Small, Theme.Muted)));
        Row(body, "", _skip);
        Sec(body, "Moteur de téléchargement");
        Row(body, "Qualité par défaut", _quality);
        Row(body, "Connexions par vidéo", F(_conn, Ui.Label("1 à 16 — plus = plus rapide (8 conseillé)", Theme.Small, Theme.Muted)));
        Row(body, "Vidéos en même temps", F(_parallel, Ui.Label("1 à 6", Theme.Small, Theme.Muted)));
        Row(body, "Limite de vitesse", F(_limit, Ui.Label("Ko/s (0 = sans limite)", Theme.Small, Theme.Muted)));
        Row(body, "Réessais automatiques", _retry);
        Row(body, "", _paused);
        Row(body, "", _remux);
        Sec(body, "Bloqueur de pubs");
        Row(body, "", _block);
        Row(body, "", _redir);
        _reduce = Ui.Check("Taille légère : si le site n'a pas la qualité choisie (ex. 360p), la vidéo est réduite (≈ 60 à 100 Mo pour 20 min en 360p)", s.ReduceSize);
        Row(body, "", _reduce);
        var upd = new ModernButton("Mettre à jour la liste (≈ 100 000 domaines)", Glyph.Download, Theme.Surface3, 30);
        upd.Click += async (_, _) =>
        {
            upd.Enabled = false; _adStatus.Text = "Téléchargement de la liste…";
            try { int n = await _ads.UpdateAsync(CancellationToken.None); _adStatus.Text = $"{n:N0} domaines bloqués ✓"; }
            catch (Exception ex) { _adStatus.Text = "Échec : " + ex.Message; }
            upd.Enabled = true;
        };
        _adStatus.Text = $"{_ads.DomainCount:N0} domaines • {_ads.Blocked:N0} pubs bloquées cette session";
        Row(body, "Liste de blocage", F(upd, _adStatus));
        Sec(body, "Outils (optionnels, téléchargés une seule fois)");
        var yt = new ModernButton(_tools.YtDlp != null ? "Mettre à jour yt-dlp" : "Installer yt-dlp (≈ 18 Mo)", Glyph.Download, Theme.Violet, 30);
        var ff = new ModernButton(_tools.Ffmpeg != null ? "Réinstaller ffmpeg" : "Installer ffmpeg (≈ 100 Mo)", Glyph.Download, Theme.Surface3, 30);
        yt.Click += async (_, _) => await Install(false, yt);
        ff.Click += async (_, _) => await Install(true, ff);
        RefreshTools();
        Row(body, "yt-dlp", F(yt, Ui.Label("sites difficiles et flux DASH", Theme.Small, Theme.Muted)));
        Row(body, "ffmpeg", F(ff, Ui.Label("son séparé + conversion en MP4", Theme.Small, Theme.Muted)));
        Row(body, "", _toolStatus);
        Sec(body, "Navigateur et confort");
        Row(body, "", _series);
        Row(body, "", _clip);
        Row(body, "Quand la file est finie", _end);
        Row(body, "", _notify);
        Row(body, "", _sound);
        Row(body, "", _tray);
        Row(body, "Page d'accueil", _home);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(14, 10, 14, 10), BackColor = Theme.Surface };
        var ok = new ModernButton("Enregistrer", Glyph.Check, Theme.Accent, 36);
        var cancel = new ModernButton("Annuler", "", Theme.Surface3, 36) { DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => { Save(); DialogResult = DialogResult.OK; Close(); };
        bottom.Controls.AddRange(new Control[] { ok, cancel });
        AcceptButton = ok; CancelButton = cancel;
        Controls.Add(body); Controls.Add(bottom);
    }

    private void RefreshTools() => _toolStatus.Text = $"yt-dlp : {(_tools.YtDlp != null ? "installé ✓" : "absent")}   •   ffmpeg : {(_tools.Ffmpeg != null ? "installé ✓" : "absent")}";

    private async System.Threading.Tasks.Task Install(bool ffmpeg, ModernButton b)
    {
        b.Enabled = false;
        try { await _tools.InstallAsync(ffmpeg, new Progress<string>(t => _toolStatus.Text = t), CancellationToken.None); RefreshTools(); }
        catch (Exception ex) { _toolStatus.Text = "Échec : " + ex.Message; }
        b.Enabled = true;
    }

    private static void Sec(TableLayoutPanel t, string title)
    {
        var l = Ui.Label(title.ToUpperInvariant(), Theme.BodyBold, Theme.Accent); l.Margin = new Padding(0, 16, 0, 4);
        t.Controls.Add(l); t.SetColumnSpan(l, 2);
    }

    private static void Row(TableLayoutPanel t, string label, Control c)
    {
        var l = Ui.Label(label, Theme.Body, Theme.Muted); l.Margin = new Padding(0, 8, 6, 4);
        t.Controls.Add(l); c.Margin = new Padding(0, 3, 0, 3); t.Controls.Add(c);
    }

    private static FlowLayoutPanel F(params Control[] items)
    {
        var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.Transparent, Margin = Padding.Empty };
        foreach (var i in items) { i.Margin = new Padding(0, 2, 8, 2); f.Controls.Add(i); }
        return f;
    }

    private void Save()
    {
        _s.DownloadFolder = _folder.Text.Trim(); _s.FolderPerSeries = _perSeries.Checked; _s.FileNameTemplate = _template.Text.Trim(); _s.SkipExisting = _skip.Checked;
        _s.DefaultQuality = Q.Of(_quality); _s.Connections = (int)_conn.Value; _s.MaxParallel = (int)_parallel.Value; _s.SpeedLimitKBps = (int)_limit.Value; _s.AutoRetry = (int)_retry.Value;
        _s.StartPaused = _paused.Checked; _s.RemuxToMp4 = _remux.Checked; _s.BlockAds = _block.Checked; _s.BlockRedirects = _redir.Checked; _s.ReduceSize = _reduce.Checked; _s.WatchClipboard = _clip.Checked; _s.DetectSeries = _series.Checked;
        _s.NotifyEach = _notify.Checked; _s.SoundWhenQueueDone = _sound.Checked; _s.MinimizeToTray = _tray.Checked; _s.HomeUrl = _home.Text.Trim();
        _s.Normalize();
        _s.EndAction = (EndOfQueueAction)Math.Max(0, _end.SelectedIndex);
    }
}

// ═════════════════════════ À propos ═════════════════════════

public sealed class AboutForm : ThemedForm
{
    public AboutForm()
    {
        Text = "À propos";
        Size = new Size(560, 520);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        var logo = new PictureBox { Image = Theme.Logo, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(96, 96), Location = new Point(24, 24) };
        var name = Ui.Label("Episode Search Video", Theme.Title); name.Location = new Point(136, 34);
        var ver = Ui.Label("Version 1.0 • By Iarrhi", Theme.Body, Theme.Muted); ver.Location = new Point(138, 66);
        var keys = new Label
        {
            Location = new Point(24, 140), Size = new Size(500, 280), ForeColor = Theme.Text, BackColor = Color.Transparent,
            Text = "Raccourcis\n\nCtrl+D\tTélécharger la vidéo de la page\nCtrl+E\tAnalyser la série\nCtrl+Maj+D\tTélécharger toute la série\nCtrl+P\tTout mettre en pause / reprendre\nCtrl+L\tBarre d'adresse\nCtrl+O\tDossier des vidéos\nCtrl+,\tParamètres\nEspace\tPause / reprise de la sélection\nSuppr\tRetirer de la file\nEntrée\tOuvrir la vidéo terminée"
        };
        var close = new ModernButton("Fermer", "", Theme.Accent, 34) { DialogResult = DialogResult.OK, Location = new Point(440, 430) };
        AcceptButton = close;
        Controls.AddRange(new Control[] { logo, name, ver, keys, close });
    }
}
