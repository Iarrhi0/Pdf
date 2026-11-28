using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ChapterSearchPdf.Models;
using ChapterSearchPdf.Services;

namespace ChapterSearchPdf.UI;

/// <summary>Bibliothèque (séries + chapitres téléchargés) et séries suivies.</summary>
public sealed class LibraryForm : ThemedForm
{
    private readonly LibraryStore _lib;
    private readonly FollowService? _follow;
    private readonly AppSettings _settings;

    private readonly Panel _libraryView = new() { Dock = DockStyle.Fill, BackColor = Theme.Bg };
    private readonly Panel _followView = new() { Dock = DockStyle.Fill, BackColor = Theme.Bg, Visible = false };
    private readonly ModernButton _tabLib, _tabFollow;
    private readonly TextBox _search = Ui.TextBox();
    private readonly ComboBox _filter = Ui.Combo("Toutes les séries", "Avec chapitres non lus", "Séries suivies");
    private readonly ListView _series = new() { Dock = DockStyle.Fill, View = View.LargeIcon, MultiSelect = false };
    private readonly ListView _chapters = new() { Dock = DockStyle.Fill };
    private readonly ImageList _covers = new() { ImageSize = new Size(100, 142), ColorDepth = ColorDepth.Depth32Bit };
    private readonly Label _seriesTitle = Ui.Label("", Theme.H2, Theme.Text, DockStyle.Top);
    private readonly Label _status = Ui.Label("", Theme.Small, Theme.Muted, DockStyle.Bottom);
    private readonly ModernButton _followBtn;

    private readonly ListView _followed = new() { Dock = DockStyle.Fill };
    private readonly Label _followStatus = Ui.Label("", Theme.Small, Theme.Muted, DockStyle.Bottom);
    private readonly NumericUpDown _hours;
    private readonly CheckBox _autoNew;

    private List<LibraryItem> _items = new();
    private readonly Dictionary<string, string> _coverKeys = new();

    /// <summary>Page à ouvrir dans le navigateur après fermeture.</summary>
    public string? NavigateUrl { get; private set; }

    public LibraryForm(LibraryStore lib, FollowService? follow, AppSettings settings, bool openFollowed = false)
    {
        _lib = lib; _follow = follow; _settings = settings;
        Text = "Bibliothèque — Chapter Search PDF";
        Size = new Size(1180, 760);
        MinimumSize = new Size(900, 560);
        StartPosition = FormStartPosition.CenterParent;

        // ── barre du haut
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 54, Padding = new Padding(12, 9, 12, 4), BackColor = Theme.Surface, WrapContents = false };
        _tabLib = new ModernButton("Bibliothèque", Glyph.List, Theme.Accent, 36);
        _tabFollow = new ModernButton("Séries suivies", Glyph.Star, Theme.Surface3, 36);
        _tabLib.Click += (_, _) => ShowTab(false);
        _tabFollow.Click += (_, _) => ShowTab(true);
        _search.Width = 240;
        _search.PlaceholderText = "Rechercher une série ou un chapitre…";
        _search.Margin = new Padding(16, 8, 4, 0);
        _search.TextChanged += (_, _) => FillSeries();
        _filter.SelectedIndex = 0;
        _filter.Margin = new Padding(4, 7, 4, 0);
        _filter.SelectedIndexChanged += (_, _) => FillSeries();
        var refresh = new ModernButton("Actualiser", Glyph.Refresh, Theme.Surface3, 36);
        refresh.Click += async (_, _) => await ReloadAsync();
        var folder = new ModernButton("Dossier", Glyph.Folder, Theme.Surface3, 36);
        folder.Click += (_, _) => Explorer(_settings.DownloadFolder);
        top.Controls.AddRange(new Control[] { _tabLib, _tabFollow, _search, _filter, refresh, folder });

        BuildLibraryView();
        _followBtn = (ModernButton)_libraryView.Tag!;

        // ── vue des séries suivies
        Ui.StyleList(_followed);
        _followed.MultiSelect = true;
        _followed.Columns.Add("Série", 260);
        _followed.Columns.Add("Dernier chapitre", 120);
        _followed.Columns.Add("Nouveaux", 90);
        _followed.Columns.Add("Auto", 60);
        _followed.Columns.Add("Dernière vérification", 150);
        _followed.Columns.Add("État", 300);
        _hours = Ui.Number(0, 168, _settings.FollowCheckHours, 70);
        _hours.ValueChanged += (_, _) => { _settings.FollowCheckHours = (int)_hours.Value; SettingsStore.Save(_settings); };
        _autoNew = Ui.Check("Télécharger auto les nouvelles séries suivies", _settings.FollowAutoDownload);
        _autoNew.CheckedChanged += (_, _) => { _settings.FollowAutoDownload = _autoNew.Checked; SettingsStore.Save(_settings); };

        var fBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 8, 12, 6), BackColor = Theme.Surface, WrapContents = true };
        fBar.Controls.AddRange(new Control[]
        {
            Btn("Tout vérifier", Glyph.Refresh, Theme.Violet, async () => { if (_follow != null) await _follow.CheckAllAsync(); FillFollowed(); }),
            Btn("Vérifier la sélection", Glyph.Search, Theme.Surface3, async () => { foreach (var s in SelectedFollowed()) if (_follow != null) await _follow.CheckAsync(s); FillFollowed(); }),
            Btn("Télécharger les nouveaux", Glyph.Download, Theme.Green, () => { int n = 0; foreach (var s in SelectedFollowedOrAll()) n += _follow?.DownloadPending(s) ?? 0; _followStatus.Text = $"{n} chapitre(s) ajouté(s) à la file."; FillFollowed(); return Task.CompletedTask; }),
            Btn("Auto oui/non", Glyph.FastForward, Theme.Surface3, () => { foreach (var s in SelectedFollowed()) s.AutoDownload = !s.AutoDownload; _lib.Save(); FillFollowed(); return Task.CompletedTask; }),
            Btn("Ouvrir la page", Glyph.Globe, Theme.Surface3, () => { var s = SelectedFollowed().FirstOrDefault(); if (s != null && s.SeriesUrl.Length > 0) { NavigateUrl = s.SeriesUrl; Close(); } return Task.CompletedTask; }),
            Btn("Ne plus suivre", Glyph.Delete, Theme.Blend(Theme.Red, Theme.Surface, 0.45), () => { foreach (var s in SelectedFollowed()) _lib.Unfollow(s.Name); FillFollowed(); return Task.CompletedTask; })
        });
        var fOpts = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 2, 12, 6), BackColor = Theme.Surface, WrapContents = false };
        var l1 = Ui.Label("Vérifier toutes les"); l1.Margin = new Padding(3, 7, 3, 0);
        var l2 = Ui.Label("heure(s)  (0 = seulement à la main)", Theme.Small, Theme.Muted); l2.Margin = new Padding(3, 8, 20, 0);
        fOpts.Controls.AddRange(new Control[] { l1, _hours, l2, _autoNew });
        _followed.DoubleClick += (_, _) => { var s = SelectedFollowed().FirstOrDefault(); if (s != null && s.Pending.Count > 0) { _follow?.DownloadPending(s); FillFollowed(); } };
        var fCenter = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 6, 12, 4), BackColor = Theme.Bg };
        fCenter.Controls.Add(_followed);
        _followStatus.Height = 26; _followStatus.Padding = new Padding(12, 4, 0, 0);
        var hint = Ui.Label("Pour suivre une série : ouvre sa page dans le navigateur puis bouton « Suivre », ou coche « Suivre » dans l'analyse de série. Double-clic = télécharger les nouveaux.", Theme.Small, Theme.Muted, DockStyle.Bottom);
        hint.Height = 24; hint.Padding = new Padding(12, 2, 0, 0);
        _followView.Controls.Add(fCenter);
        _followView.Controls.Add(hint);
        _followView.Controls.Add(_followStatus);
        _followView.Controls.Add(fOpts);
        _followView.Controls.Add(fBar);

        Controls.Add(_libraryView);
        Controls.Add(_followView);
        Controls.Add(top);

        if (_follow != null) _follow.Changed += OnFollowChanged;
        FormClosed += (_, _) => { if (_follow != null) _follow.Changed -= OnFollowChanged; };
        Shown += async (_, _) => { ShowTab(openFollowed); await ReloadAsync(); };
    }

    private void OnFollowChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(new Action(() => { _followStatus.Text = _follow?.Status ?? ""; if (_followView.Visible) FillFollowed(); })); } catch { }
    }

    private void BuildLibraryView()
    {
        Ui.StyleList(_series);
        _series.View = View.LargeIcon;
        _series.LargeImageList = _covers;
        _series.BackColor = Theme.Bg;
        _series.SelectedIndexChanged += (_, _) => FillChapters();

        Ui.StyleList(_chapters);
        _chapters.MultiSelect = true;
        _chapters.Columns.Add("Chapitre", 330);
        _chapters.Columns.Add("Format", 70);
        _chapters.Columns.Add("Taille", 80);
        _chapters.Columns.Add("Date", 130);
        _chapters.Columns.Add("Lu", 50);
        _chapters.DoubleClick += (_, _) => OpenSelected();
        _chapters.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OpenSelected(); } };

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterWidth = 5, BackColor = Theme.Border };
        split.Panel1.BackColor = Theme.Bg;
        split.Panel2.BackColor = Theme.Surface;
        var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 8, 6, 6), BackColor = Theme.Bg };
        left.Controls.Add(_series);
        split.Panel1.Controls.Add(left);

        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 6), BackColor = Theme.Surface };
        _seriesTitle.Height = 32;
        _seriesTitle.Text = "Choisis une série";
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, BackColor = Theme.Surface, Padding = new Padding(0, 0, 0, 6) };
        var follow = Btn("Suivre", Glyph.Star, Theme.Orange, () => { ToggleFollow(); return Task.CompletedTask; });
        bar.Controls.AddRange(new Control[]
        {
            Btn("Ouvrir", Glyph.Open, Theme.Accent, () => { OpenSelected(); return Task.CompletedTask; }),
            Btn("Lu / non lu", Glyph.Check, Theme.Surface3, () => { ToggleRead(); return Task.CompletedTask; }),
            Btn("Prochain non lu", Glyph.FastForward, Theme.Surface3, () => { OpenNextUnread(); return Task.CompletedTask; }),
            Btn("Dossier", Glyph.Folder, Theme.Surface3, () => { var it = SelectedItems().FirstOrDefault(); if (it != null) Explorer(Path.GetDirectoryName(it.Path)!, it.Path); return Task.CompletedTask; }),
            follow,
            Btn("Supprimer", Glyph.Delete, Theme.Blend(Theme.Red, Theme.Surface, 0.45), () => { DeleteSelected(); return Task.CompletedTask; })
        });
        _status.Height = 24;
        right.Controls.Add(_chapters);
        right.Controls.Add(_status);
        right.Controls.Add(bar);
        right.Controls.Add(_seriesTitle);
        split.Panel2.Controls.Add(right);
        _libraryView.Controls.Add(split);
        _libraryView.Tag = follow;
        Shown += (_, _) => { try { split.SplitterDistance = (int)(split.Width * 0.46); } catch { } };
    }

    private ModernButton Btn(string text, string glyph, Color color, Func<Task> click)
    {
        var b = new ModernButton(text, glyph, color, 32) { Font = Theme.Body };
        b.Click += async (_, _) => { b.Enabled = false; try { await click(); } catch (Exception ex) { _status.Text = ex.Message; } finally { b.Enabled = true; } };
        return b;
    }

    private void ShowTab(bool followed)
    {
        _followView.Visible = followed;
        _libraryView.Visible = !followed;
        _tabLib.AccentColor = followed ? Theme.Surface3 : Theme.Accent;
        _tabFollow.AccentColor = followed ? Theme.Accent : Theme.Surface3;
        _search.Visible = _filter.Visible = !followed;
        if (followed) FillFollowed();
    }

    // ───────────────────────── Bibliothèque ─────────────────────────

    private async Task ReloadAsync()
    {
        _status.Text = "Lecture du dossier…";
        string root = _settings.DownloadFolder;
        _items = await Task.Run(() => LibraryStore.Scan(root));
        int pending = _lib.PendingCount();
        _tabFollow.Text = pending > 0 ? $"Séries suivies ({pending} nouveaux)" : $"Séries suivies ({_lib.Followed().Count})";
        FillSeries();
        _status.Text = $"{_items.Count} fichier(s) • {_items.Select(i => LibraryStore.Key(i.Series)).Distinct().Count()} série(s) • {Theme.FormatBytes(_items.Sum(i => i.Size))} • {root}";
    }

    private void FillSeries()
    {
        string q = _search.Text.Trim();
        string? keep = _series.SelectedItems.Count > 0 ? (string)_series.SelectedItems[0].Tag! : null;
        var groups = _items.GroupBy(i => LibraryStore.Key(i.Series)).Select(g => new { Key = g.Key, Name = g.First().Series, Items = g.ToList() }).ToList();
        // séries suivies sans fichier encore
        foreach (var f in _lib.Followed())
            if (!groups.Any(g => g.Key == LibraryStore.Key(f.Name))) groups.Add(new { Key = LibraryStore.Key(f.Name), Name = f.Name, Items = new List<LibraryItem>() });

        var view = groups.Where(g =>
        {
            if (q.Length > 0 && !g.Name.Contains(q, StringComparison.OrdinalIgnoreCase) && !g.Items.Any(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase))) return false;
            return _filter.SelectedIndex switch
            {
                1 => g.Items.Any(i => !_lib.IsRead(i.Path)),
                2 => _lib.Find(g.Name)?.Followed == true,
                _ => true
            };
        }).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        _series.BeginUpdate();
        _series.Items.Clear();
        foreach (var g in view)
        {
            int unread = g.Items.Count(i => !_lib.IsRead(i.Path));
            var info = _lib.Find(g.Name);
            string label = g.Name + "\n" + (g.Items.Count == 0 ? "suivie" : unread > 0 ? $"{g.Items.Count} ch. • {unread} non lu(s)" : $"{g.Items.Count} ch. • lu");
            if (info?.Followed == true) label = "★ " + label;
            var it = new ListViewItem(label, CoverKey(g.Name)) { Tag = g.Key, ForeColor = unread > 0 ? Theme.Text : Theme.Muted };
            _series.Items.Add(it);
            if (g.Key == keep) it.Selected = true;
        }
        _series.EndUpdate();
        if (_series.SelectedItems.Count == 0 && _series.Items.Count > 0) _series.Items[0].Selected = true;
        FillChapters();
    }

    private string CoverKey(string series)
    {
        string key = LibraryStore.Key(series);
        if (_coverKeys.TryGetValue(key, out var k)) return k;
        Image tile;
        string path = LibraryStore.CoverPath(series);
        try
        {
            if (File.Exists(path))
            {
                using var src = Image.FromStream(new MemoryStream(File.ReadAllBytes(path)));
                tile = Fit(src);
            }
            else tile = Placeholder(series);
        }
        catch { tile = Placeholder(series); }
        _covers.Images.Add(key, tile);
        _coverKeys[key] = key;
        return key;
    }

    private Image Fit(Image src)
    {
        var size = _covers.ImageSize;
        var bmp = new Bitmap(size.Width, size.Height);
        using var g = Graphics.FromImage(bmp);
        Theme.HighQuality(g);
        g.Clear(Theme.Surface2);
        double r = Math.Max((double)size.Width / src.Width, (double)size.Height / src.Height); // remplissage (recadrage)
        int w = (int)(src.Width * r), h = (int)(src.Height * r);
        g.DrawImage(src, (size.Width - w) / 2, 0, w, h);
        using var p = new Pen(Theme.Border); g.DrawRectangle(p, 0, 0, size.Width - 1, size.Height - 1);
        return bmp;
    }

    private Image Placeholder(string series)
    {
        var size = _covers.ImageSize;
        var bmp = new Bitmap(size.Width, size.Height);
        using var g = Graphics.FromImage(bmp);
        Theme.HighQuality(g);
        int h = Math.Abs(series.GetHashCode());
        Color a = Color.FromArgb(60 + h % 80, 70 + (h / 7) % 90, 160 + (h / 13) % 90), b = Theme.Violet;
        using (var br = new LinearGradientBrush(new Rectangle(0, 0, size.Width, size.Height), a, b, 60f)) g.FillRectangle(br, 0, 0, size.Width, size.Height);
        string initials = string.Concat(series.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));
        using var f = new Font("Segoe UI Semibold", 26f);
        TextRenderer.DrawText(g, initials, f, new Rectangle(0, 0, size.Width, size.Height), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        return bmp;
    }

    private string? SelectedSeriesKey => _series.SelectedItems.Count > 0 ? (string)_series.SelectedItems[0].Tag! : null;

    private void FillChapters()
    {
        string? key = SelectedSeriesKey;
        _chapters.BeginUpdate();
        _chapters.Items.Clear();
        if (key == null) { _seriesTitle.Text = "Aucune série"; _chapters.EndUpdate(); return; }
        var list = _items.Where(i => LibraryStore.Key(i.Series) == key).OrderBy(i => i.Number ?? double.MaxValue).ThenBy(i => i.Name).ToList();
        string name = list.FirstOrDefault()?.Series ?? _lib.Followed().FirstOrDefault(f => LibraryStore.Key(f.Name) == key)?.Name ?? key;
        var info = _lib.Find(name);
        _seriesTitle.Text = $"{name}  —  {list.Count} chapitre(s){(info?.Followed == true ? "  ★ suivie" : "")}";
        _followBtn.Text = info?.Followed == true ? "Ne plus suivre" : "Suivre";
        foreach (var i in list)
        {
            bool read = _lib.IsRead(i.Path);
            _chapters.Items.Add(new ListViewItem(new[] { i.Name, i.Format, Theme.FormatBytes(i.Size), i.Date.ToString("dd/MM/yyyy HH:mm"), read ? "✓" : "" })
            { Tag = i, ForeColor = read ? Theme.Muted : Theme.Text });
        }
        _chapters.EndUpdate();
    }

    private List<LibraryItem> SelectedItems() => _chapters.SelectedItems.Cast<ListViewItem>().Select(i => (LibraryItem)i.Tag!).ToList();

    private void OpenSelected()
    {
        var it = SelectedItems().FirstOrDefault();
        if (it == null) return;
        OpenFile(it);
    }

    private void OpenFile(LibraryItem it)
    {
        try
        {
            Process.Start(new ProcessStartInfo(it.Path) { UseShellExecute = true });
            _lib.SetRead(it.Path, true);
            FillChapters();
        }
        catch (Exception ex) { _status.Text = "Impossible d'ouvrir : " + ex.Message; }
    }

    private void OpenNextUnread()
    {
        string? key = SelectedSeriesKey;
        if (key == null) return;
        var next = _items.Where(i => LibraryStore.Key(i.Series) == key && !_lib.IsRead(i.Path)).OrderBy(i => i.Number ?? double.MaxValue).ThenBy(i => i.Name).FirstOrDefault();
        if (next == null) { _status.Text = "Tout est lu dans cette série ✓"; return; }
        OpenFile(next);
    }

    private void ToggleRead()
    {
        var sel = SelectedItems();
        if (sel.Count == 0) return;
        bool target = !sel.All(i => _lib.IsRead(i.Path));
        foreach (var i in sel) _lib.SetRead(i.Path, target);
        FillChapters();
    }

    private void DeleteSelected()
    {
        var sel = SelectedItems();
        if (sel.Count == 0) return;
        if (MessageBox.Show(this, $"Supprimer définitivement {sel.Count} fichier(s) ?", "Supprimer", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        foreach (var i in sel)
        {
            try { File.Delete(i.Path); _items.Remove(i); } catch (Exception ex) { _status.Text = ex.Message; }
        }
        FillSeries();
    }

    private void ToggleFollow()
    {
        string? key = SelectedSeriesKey;
        if (key == null) return;
        string name = _items.FirstOrDefault(i => LibraryStore.Key(i.Series) == key)?.Series ?? _lib.Followed().FirstOrDefault(f => LibraryStore.Key(f.Name) == key)?.Name ?? key;
        var info = _lib.Find(name);
        if (info?.Followed == true) { _lib.Unfollow(name); FillSeries(); return; }
        if (info == null || string.IsNullOrWhiteSpace(info.SeriesUrl))
        {
            MessageBox.Show(this, "L'adresse de cette série n'est pas encore connue.\n\nOuvre la page de la série dans le navigateur puis clique sur « Suivre » dans la barre d'actions.",
                "Suivre la série", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _lib.Follow(name, info.SeriesUrl, _settings.FollowAutoDownload, _items);
        FillSeries();
    }

    // ───────────────────────── Séries suivies ─────────────────────────

    private void FillFollowed()
    {
        var keep = SelectedFollowed().Select(s => s.Name).ToHashSet();
        _followed.BeginUpdate();
        _followed.Items.Clear();
        foreach (var s in _lib.Followed())
        {
            string state = s.LastError.Length > 0 ? "⚠ " + s.LastError : s.Pending.Count > 0 ? $"{s.Pending.Count} nouveau(x) à télécharger" : s.LastCheck.HasValue ? "À jour" : "Pas encore vérifiée";
            var it = new ListViewItem(new[]
            {
                s.Name,
                s.LastNumber > 0 ? s.LastNumber.ToString("g") : "—",
                s.Pending.Count > 0 ? s.Pending.Count.ToString() : "",
                s.AutoDownload ? "oui" : "non",
                s.LastCheck?.ToString("dd/MM HH:mm") ?? "—",
                state
            }) { Tag = s, ForeColor = s.LastError.Length > 0 ? Theme.Red : s.Pending.Count > 0 ? Theme.Green : Theme.Text };
            _followed.Items.Add(it);
            if (keep.Contains(s.Name)) it.Selected = true;
        }
        _followed.EndUpdate();
        int pending = _lib.PendingCount();
        _tabFollow.Text = pending > 0 ? $"Séries suivies ({pending} nouveaux)" : $"Séries suivies ({_lib.Followed().Count})";
        if (_follow != null && !string.IsNullOrEmpty(_follow.Status)) _followStatus.Text = _follow.Status;
    }

    private List<SeriesInfo> SelectedFollowed() => _followed.SelectedItems.Cast<ListViewItem>().Select(i => (SeriesInfo)i.Tag!).ToList();
    private List<SeriesInfo> SelectedFollowedOrAll() { var s = SelectedFollowed(); return s.Count > 0 ? s : _lib.Followed(); }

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
}
