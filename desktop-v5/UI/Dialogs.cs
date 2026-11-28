using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ChapterSearchPdf.Models;
using ChapterSearchPdf.Services;

namespace ChapterSearchPdf.UI;

// ═════════════════════════ Recherche multi-site ═════════════════════════

public sealed class SearchForm : ThemedForm
{
    private readonly MultiSiteSearchService _service;
    private readonly AppSettings? _settings;
    private readonly TextBox _query = new() { BorderStyle = BorderStyle.None, BackColor = Theme.Surface2, ForeColor = Theme.Text, Font = new Font("Segoe UI", 11f), Dock = DockStyle.Fill };
    private readonly ListView _results = new() { Dock = DockStyle.Fill };
    private readonly CheckedListBox _sources = new() { Dock = DockStyle.Fill, CheckOnClick = true, BackColor = Theme.Surface, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, IntegralHeight = false };
    private readonly ComboBox _lang = Ui.Combo("Toutes les langues", "FR", "EN", "MULTI");
    private readonly Label _status = Ui.Label("Tape le nom d'une série puis Entrée.", Theme.Small, Theme.Muted, DockStyle.Bottom);
    private readonly ModernButton _go;
    private List<SearchResult> _items = new();
    private CancellationTokenSource? _cts;

    public string? SelectedUrl { get; private set; }

    public SearchForm(MultiSiteSearchService service, string? initial = null, AppSettings? settings = null)
    {
        _service = service;
        _settings = settings;
        Text = "Recherche multi-site";
        Size = new Size(1080, 680);
        MinimumSize = new Size(820, 480);
        StartPosition = FormStartPosition.CenterParent;

        Ui.StyleList(_results);
        _results.Columns.Add("Source", 130);
        _results.Columns.Add("Titre", 330);
        _results.Columns.Add("Pertinence", 90);
        _results.Columns.Add("URL", 420);
        _results.DoubleClick += (_, _) => Accept();
        _results.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Accept(); } };

        FillSources();
        _lang.SelectedIndex = 0;
        _lang.Width = 190;
        _lang.SelectedIndexChanged += (_, _) =>
        {
            string l = _lang.SelectedIndex == 0 ? "" : (string)_lang.SelectedItem!;
            for (int i = 0; i < _sources.Items.Count; i++)
                _sources.SetItemChecked(i, l == "" ? ((SourceItem)_sources.Items[i]).Source.Enabled : ((SourceItem)_sources.Items[i]).Source.Lang.Equals(l, StringComparison.OrdinalIgnoreCase));
        };

        // barre de recherche
        var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 62, ColumnCount = 2, Padding = new Padding(14, 12, 14, 8), BackColor = Theme.Surface };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var box = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 9, 12, 4), Margin = new Padding(0, 0, 8, 0) };
        box.Controls.Add(_query);
        _go = new ModernButton("Rechercher", Glyph.Search, Theme.Accent, 38);
        _go.Click += async (_, _) => await DoSearchAsync();
        top.Controls.Add(box, 0, 0);
        top.Controls.Add(_go, 1, 0);
        _query.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await DoSearchAsync(); } };

        // colonne des sources
        var left = new Panel { Dock = DockStyle.Left, Width = 230, Padding = new Padding(12, 6, 6, 8), BackColor = Theme.Surface };
        var leftTop = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 74, BackColor = Theme.Surface };
        var all = new ModernButton("Tout", "", Theme.Surface3, 28) { Font = Theme.Body };
        var none = new ModernButton("Aucun", "", Theme.Surface3, 28) { Font = Theme.Body };
        all.Click += (_, _) => { for (int i = 0; i < _sources.Items.Count; i++) _sources.SetItemChecked(i, true); };
        none.Click += (_, _) => { for (int i = 0; i < _sources.Items.Count; i++) _sources.SetItemChecked(i, false); };
        var manage = new ModernButton("Gérer", Glyph.Settings, Theme.Surface3, 28) { Font = Theme.Body };
        manage.Click += (_, _) =>
        {
            if (_settings == null) return;
            using var f = new SourcesForm(_settings);
            if (f.ShowDialog(this) == DialogResult.OK) { _service.Reload(); FillSources(); _status.Text = "Sources mises à jour."; }
        };
        leftTop.Height = 108;
        leftTop.Controls.AddRange(new Control[] { Ui.Label("Sources", Theme.BodyBold), _lang, all, none, manage });
        left.Controls.Add(_sources);
        left.Controls.Add(leftTop);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 8, 12, 8), BackColor = Theme.Surface };
        var open = new ModernButton("Ouvrir dans le navigateur", Glyph.Globe, Theme.Green, 36);
        var copy = new ModernButton("Copier l'URL", Glyph.Copy, Theme.Surface3, 36);
        var close = new ModernButton("Fermer", "", Theme.Surface3, 36) { DialogResult = DialogResult.Cancel };
        open.Click += (_, _) => Accept();
        copy.Click += (_, _) => { if (_results.SelectedIndices.Count > 0) try { Clipboard.SetText(_items[_results.SelectedIndices[0]].Url); _status.Text = "URL copiée."; } catch { } };
        bottom.Controls.AddRange(new Control[] { open, copy, close });
        CancelButton = close;

        var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 6, 12, 4), BackColor = Theme.Bg };
        _status.Height = 24;
        center.Controls.Add(_results);
        center.Controls.Add(_status);

        Controls.Add(center);
        Controls.Add(left);
        Controls.Add(bottom);
        Controls.Add(top);

        Shown += async (_, _) =>
        {
            _query.Focus();
            if (!string.IsNullOrWhiteSpace(initial)) { _query.Text = initial; await DoSearchAsync(); }
        };
        FormClosed += (_, _) => { try { _cts?.Cancel(); } catch { } };
    }

    private void FillSources()
    {
        _sources.Items.Clear();
        foreach (var s in _service.Sources) _sources.Items.Add(new SourceItem(s), s.Enabled);
    }

    private async Task DoSearchAsync()
    {
        string q = _query.Text.Trim();
        if (q.Length < 2) { _status.Text = "Au moins 2 caractères."; return; }
        var selected = _sources.CheckedItems.Cast<SourceItem>().Select(s => s.Source).ToList();
        if (selected.Count == 0) { _status.Text = "Coche au moins une source."; return; }
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        _go.Enabled = false;
        _status.Text = $"Recherche sur {selected.Count} source(s) en parallèle…";
        _results.Items.Clear();
        var sw = Stopwatch.StartNew();
        try
        {
            _items = await _service.SearchAsync(q, selected, _cts.Token);
            _results.BeginUpdate();
            foreach (var r in _items)
                _results.Items.Add(new ListViewItem(new[] { r.Source, r.Title, r.Score.ToString("0.00", CultureInfo.InvariantCulture), r.Url }) { ForeColor = r.Score >= 0.8 ? Theme.Text : Theme.Muted });
            _results.EndUpdate();
            if (_results.Items.Count > 0) _results.Items[0].Selected = true;
            _status.Text = $"{_items.Count} résultat(s) en {sw.Elapsed.TotalSeconds:0.0} s • double-clic pour ouvrir";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _status.Text = "Erreur : " + ex.Message; }
        finally { _go.Enabled = true; }
    }

    private void Accept()
    {
        if (_results.SelectedIndices.Count == 0) return;
        SelectedUrl = _items[_results.SelectedIndices[0]].Url;
        DialogResult = DialogResult.OK;
        Close();
    }

    private sealed record SourceItem(SearchSource Source)
    {
        public override string ToString() => $"{Source.Name}  ·  {Source.Lang}";
    }
}

// ═════════════════════════ Sélection des chapitres d'une série ═════════════════════════

public sealed class SeriesSelectionForm : ThemedForm
{
    private readonly List<ChapterCandidate> _chapters;
    private readonly ListView _list = new() { Dock = DockStyle.Fill, CheckBoxes = true };
    private readonly TextBox _filter = Ui.TextBox();
    private readonly NumericUpDown _from, _to;
    private readonly CheckBox _paused;
    private readonly CheckBox _followChk;
    private readonly Label _count = Ui.Label("", Theme.BodyBold, Theme.Text);
    private bool _bulk;

    public List<ChapterCandidate> SelectedChapters { get; private set; } = new();
    public bool AddPaused => _paused.Checked;
    public bool Follow => _followChk.Checked;

    public SeriesSelectionForm(List<ChapterCandidate> chapters, string title, double? current = null, bool startPaused = false, bool followed = false)
    {
        _followChk = Ui.Check("★ Suivre cette série (nouveaux chapitres)", followed);
        _chapters = chapters;
        Text = title;
        Size = new Size(860, 700);
        MinimumSize = new Size(700, 500);
        StartPosition = FormStartPosition.CenterParent;

        Ui.StyleList(_list);
        _list.Columns.Add("N°", 80);
        _list.Columns.Add("Titre", 300);
        _list.Columns.Add("URL", 420);
        foreach (var c in chapters)
            _list.Items.Add(new ListViewItem(new[] { c.Number > 0 ? c.Number.ToString("g", CultureInfo.InvariantCulture) : "—", c.Title, c.Url }) { Checked = true, Tag = c });
        _list.ItemChecked += (_, _) => { if (!_bulk) UpdateCount(); };

        decimal max = (decimal)Math.Max(1, chapters.Count == 0 ? 1 : chapters.Max(c => c.Number));
        decimal min = (decimal)Math.Max(0, chapters.Count == 0 ? 0 : chapters.Min(c => c.Number));
        _from = new NumericUpDown { Minimum = 0, Maximum = 100000, DecimalPlaces = 1, Value = current.HasValue ? (decimal)current.Value : min, Width = 90, BackColor = Theme.Surface2, ForeColor = Theme.Text };
        _to = new NumericUpDown { Minimum = 0, Maximum = 100000, DecimalPlaces = 1, Value = max, Width = 90, BackColor = Theme.Surface2, ForeColor = Theme.Text };
        _paused = Ui.Check("Ajouter en pause", startPaused);
        _filter.Width = 200;
        _filter.PlaceholderText = "Filtrer (titre ou n°)…";
        _filter.TextChanged += (_, _) => ApplyFilter();

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 50, Padding = new Padding(12, 10, 12, 4), BackColor = Theme.Surface, WrapContents = false };
        var range = new ModernButton("Cocher la plage", Glyph.Check, Theme.Violet, 30) { Font = Theme.Body };
        range.Click += (_, _) => SetChecked(c => c.Number >= (double)_from.Value && c.Number <= (double)_to.Value);
        top.Controls.AddRange(new Control[] { Ui.Label("Du n°"), _from, Ui.Label("au n°"), _to, range, _filter });
        foreach (Control c in top.Controls) c.Margin = new Padding(3, c is Label ? 7 : 2, 3, 2);

        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(12, 2, 12, 2), BackColor = Theme.Surface, WrapContents = false };
        var all = new ModernButton("Tout", "", Theme.Surface3, 30) { Font = Theme.Body };
        var none = new ModernButton("Aucun", "", Theme.Surface3, 30) { Font = Theme.Body };
        var invert = new ModernButton("Inverser", "", Theme.Surface3, 30) { Font = Theme.Body };
        var fromCurrent = new ModernButton("À partir du chapitre actuel", Glyph.FastForward, Theme.Surface3, 30) { Font = Theme.Body, Enabled = current.HasValue };
        all.Click += (_, _) => SetChecked(_ => true);
        none.Click += (_, _) => SetChecked(_ => false);
        invert.Click += (_, _) => { _bulk = true; foreach (ListViewItem i in _list.Items) i.Checked = !i.Checked; _bulk = false; UpdateCount(); };
        fromCurrent.Click += (_, _) => { if (current.HasValue) SetChecked(c => c.Number >= current.Value); };
        tools.Controls.AddRange(new Control[] { all, none, invert, fromCurrent, _paused, _followChk });

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 10, 12, 8), BackColor = Theme.Surface };
        var ok = new ModernButton("Ajouter à la file", Glyph.Download, Theme.Green, 36);
        var cancel = new ModernButton("Annuler", "", Theme.Surface3, 36) { DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) =>
        {
            SelectedChapters = _list.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (ChapterCandidate)i.Tag!).ToList();
            DialogResult = DialogResult.OK;
            Close();
        };
        _count.Margin = new Padding(10, 9, 10, 0);
        bottom.Controls.AddRange(new Control[] { ok, cancel, _count });
        AcceptButton = ok;
        CancelButton = cancel;

        var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 4, 12, 4), BackColor = Theme.Bg };
        center.Controls.Add(_list);
        Controls.Add(center);
        Controls.Add(bottom);
        Controls.Add(tools);
        Controls.Add(top);
        UpdateCount();
    }

    private void SetChecked(Func<ChapterCandidate, bool> pick)
    {
        _bulk = true;
        _list.BeginUpdate();
        foreach (ListViewItem i in _list.Items) i.Checked = pick((ChapterCandidate)i.Tag!);
        _list.EndUpdate();
        _bulk = false;
        UpdateCount();
    }

    private void ApplyFilter()
    {
        string f = _filter.Text.Trim();
        _list.BeginUpdate();
        foreach (ListViewItem i in _list.Items)
        {
            bool match = f.Length == 0 || i.SubItems[1].Text.Contains(f, StringComparison.OrdinalIgnoreCase) || i.SubItems[0].Text.StartsWith(f, StringComparison.OrdinalIgnoreCase);
            i.ForeColor = match ? Theme.Text : Color.FromArgb(70, 80, 105);
            if (match && f.Length > 0) i.EnsureVisible();
        }
        _list.EndUpdate();
    }

    private void UpdateCount()
    {
        int n = _list.Items.Cast<ListViewItem>().Count(i => i.Checked);
        _count.Text = $"{n} / {_chapters.Count} chapitre(s) sélectionné(s)";
    }
}

// ═════════════════════════ Ajout d'URL par lot ═════════════════════════

public sealed class AddUrlsForm : ThemedForm
{
    private readonly TextBox _text = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, Font = Theme.Mono, AcceptsReturn = true };
    private readonly CheckBox _paused;
    private readonly Label _info = Ui.Label("Colle une URL de chapitre par ligne (ou un texte qui en contient).", Theme.Small, Theme.Muted, DockStyle.Top);

    public List<string> Urls { get; private set; } = new();
    public bool AddPaused => _paused.Checked;

    public AddUrlsForm(bool startPaused)
    {
        Text = "Ajouter des URL de chapitres";
        Size = new Size(760, 520);
        StartPosition = FormStartPosition.CenterParent;
        _paused = Ui.Check("Ajouter en pause", startPaused);
        _info.Height = 26;
        _info.Padding = new Padding(2, 4, 0, 0);
        _text.TextChanged += (_, _) => _info.Text = $"{Parse(_text.Text).Count} URL détectée(s). Le nom de la série sera corrigé automatiquement au téléchargement.";
        try { if (Clipboard.ContainsText() && Parse(Clipboard.GetText()).Count > 0) _text.Text = Clipboard.GetText(); } catch { }

        var frame = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(10), Margin = new Padding(0) };
        frame.Controls.Add(_text);
        var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 8, 14, 8), BackColor = Theme.Bg };
        center.Controls.Add(frame);
        center.Controls.Add(_info);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 10, 12, 8), BackColor = Theme.Surface };
        var ok = new ModernButton("Ajouter", Glyph.Add, Theme.Green, 36);
        var cancel = new ModernButton("Annuler", "", Theme.Surface3, 36) { DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => { Urls = Parse(_text.Text); DialogResult = DialogResult.OK; Close(); };
        _paused.Margin = new Padding(10, 9, 10, 0);
        bottom.Controls.AddRange(new Control[] { ok, cancel, _paused });
        CancelButton = cancel;
        Controls.Add(center);
        Controls.Add(bottom);
    }

    private static List<string> Parse(string text)
        => Regex.Matches(text ?? "", @"https?://[^\s""'<>]+", RegexOptions.IgnoreCase).Select(m => m.Value.TrimEnd('.', ',', ';', ')'))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

// ═════════════════════════ À propos ═════════════════════════

public sealed class AboutForm : ThemedForm
{
    public AboutForm()
    {
        Text = "À propos";
        Size = new Size(560, 560);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;

        var logo = new PictureBox { Image = Theme.Logo, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(96, 96), Location = new Point(24, 24), BackColor = Color.Transparent };
        var name = Ui.Label("Chapter Search PDF", Theme.Title); name.Location = new Point(136, 34);
        var ver = Ui.Label($"Version {MainForm.AppVersion} • By Iarrhi", Theme.Body, Theme.Muted); ver.Location = new Point(138, 66);
        var desc = Ui.Label("Lis, analyse et télécharge des chapitres en PDF.", Theme.Small, Theme.Muted); desc.Location = new Point(138, 90);

        var keys = new Label
        {
            Location = new Point(24, 140), Size = new Size(500, 300), ForeColor = Theme.Text, Font = Theme.Body, BackColor = Color.Transparent,
            Text = "Raccourcis clavier\n\n" +
                   "Ctrl+D\tPDF du chapitre affiché\n" +
                   "Ctrl+E\tAnalyser la série\n" +
                   "Ctrl+Maj+D\tTélécharger la suite\n" +
                   "Ctrl+F\tRecherche multi-site\n" +
                   "Ctrl+P\tTout mettre en pause / reprendre\n" +
                   "Ctrl+L\tAller à la barre d'adresse\n" +
                   "Ctrl+O\tOuvrir le dossier PDF\n" +
                   "Ctrl+B\tBibliothèque et séries suivies\n" +
                   "Ctrl+,\tParamètres\n" +
                   "Espace\tPause / reprise des tâches sélectionnées\n" +
                   "Suppr\tRetirer (Maj+Suppr = avec le fichier)\n" +
                   "Entrée\tOuvrir le PDF terminé"
        };
        var logs = new ModernButton("Journaux", Glyph.Folder, Theme.Surface3, 34) { Location = new Point(24, 456) };
        logs.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("explorer.exe", StartupLogger.LogDirectory) { UseShellExecute = true }); } catch { } };
        var close = new ModernButton("Fermer", "", Theme.Accent, 34) { DialogResult = DialogResult.OK };
        close.Location = new Point(ClientSize.Width - close.Width - 24, 456);
        close.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
        AcceptButton = close;
        Controls.AddRange(new Control[] { logo, name, ver, desc, keys, logs, close });
    }
}
