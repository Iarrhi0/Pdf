using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ChapterSearchPdf.Models;
using ChapterSearchPdf.Services;

namespace ChapterSearchPdf.UI;

/// <summary>Gestion des sources de recherche : activer, ajouter, modifier, supprimer, mettre à jour.</summary>
public sealed class SourcesForm : ThemedForm
{
    private readonly AppSettings _settings;
    private readonly List<SearchSource> _list;
    private readonly ListView _view = new() { Dock = DockStyle.Fill, CheckBoxes = true };
    private readonly Label _status = Ui.Label("Coche les sources à interroger. Les changements sont gardés même après une mise à jour.", Theme.Small, Theme.Muted, DockStyle.Bottom);
    private bool _filling;

    public SourcesForm(AppSettings settings)
    {
        _settings = settings;
        _list = SourcesStore.Load().Select(s => new SearchSource { Name = s.Name, Domain = s.Domain, Lang = s.Lang, Type = s.Type, Enabled = s.Enabled }).ToList();
        Text = "Sources de recherche";
        Size = new Size(820, 620);
        MinimumSize = new Size(680, 460);
        StartPosition = FormStartPosition.CenterParent;

        Ui.StyleList(_view);
        _view.Columns.Add("Nom", 200);
        _view.Columns.Add("Domaine", 230);
        _view.Columns.Add("Langue", 80);
        _view.Columns.Add("Type", 100);
        _view.ItemChecked += (_, e) => { if (!_filling && e.Item.Tag is SearchSource s) s.Enabled = e.Item.Checked; };
        _view.DoubleClick += (_, _) => EditSelected();

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 10, 12, 6), BackColor = Theme.Surface, WrapContents = true };
        bar.Controls.AddRange(new Control[]
        {
            B("Ajouter", Glyph.Add, Theme.Green, AddSource),
            B("Modifier", Glyph.Settings, Theme.Surface3, EditSelected),
            B("Supprimer", Glyph.Delete, Theme.Blend(Theme.Red, Theme.Surface, 0.45), DeleteSelected),
            B("Tout cocher", Glyph.Check, Theme.Surface3, () => SetAll(true)),
            B("Tout décocher", "", Theme.Surface3, () => SetAll(false)),
            B("Mettre à jour depuis Internet", Glyph.Download, Theme.Violet, UpdateOnline),
            B("Liste d'origine", Glyph.Refresh, Theme.Surface3, ResetBuiltin)
        });

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 10, 12, 8), BackColor = Theme.Surface };
        var ok = new ModernButton("Enregistrer", Glyph.Check, Theme.Accent, 36);
        var cancel = new ModernButton("Annuler", "", Theme.Surface3, 36) { DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => { SourcesStore.Save(_list); DialogResult = DialogResult.OK; Close(); };
        bottom.Controls.AddRange(new Control[] { ok, cancel });
        CancelButton = cancel;

        var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 6, 12, 4), BackColor = Theme.Bg };
        _status.Height = 26;
        center.Controls.Add(_view);
        center.Controls.Add(_status);
        Controls.Add(center);
        Controls.Add(bottom);
        Controls.Add(bar);
        Fill();
    }

    private ModernButton B(string text, string glyph, Color c, Action a)
    {
        var b = new ModernButton(text, glyph, c, 32) { Font = Theme.Body };
        b.Click += (_, _) => a();
        return b;
    }

    private void Fill()
    {
        _filling = true;
        _view.BeginUpdate();
        _view.Items.Clear();
        foreach (var s in _list.OrderBy(s => s.Lang).ThenBy(s => s.Name))
            _view.Items.Add(new ListViewItem(new[] { s.Name, s.Domain, s.Lang, s.Type }) { Checked = s.Enabled, Tag = s });
        _view.EndUpdate();
        _filling = false;
        Text = $"Sources de recherche — {_list.Count(s => s.Enabled)}/{_list.Count} actives";
    }

    private void SetAll(bool on) { foreach (var s in _list) s.Enabled = on; Fill(); }

    private SearchSource? Selected => _view.SelectedItems.Count > 0 ? (SearchSource)_view.SelectedItems[0].Tag! : null;

    private void AddSource()
    {
        var s = new SearchSource { Lang = "FR", Type = "manga", Enabled = true };
        if (!SourceEditor.Edit(this, s)) return;
        if (_list.Any(x => SourcesStore.CleanDomain(x.Domain) == s.Domain)) { _status.Text = "Ce domaine existe déjà."; return; }
        _list.Add(s);
        Fill();
        _status.Text = $"« {s.Name} » ajoutée.";
    }

    private void EditSelected()
    {
        var s = Selected;
        if (s != null && SourceEditor.Edit(this, s)) Fill();
    }

    private void DeleteSelected()
    {
        var sel = _view.SelectedItems.Cast<ListViewItem>().Select(i => (SearchSource)i.Tag!).ToList();
        if (sel.Count == 0) return;
        foreach (var s in sel) _list.Remove(s);
        Fill();
        _status.Text = $"{sel.Count} source(s) supprimée(s) (appliqué à l'enregistrement).";
    }

    private async void UpdateOnline()
    {
        string url = _settings.SourcesUpdateUrl;
        using (var f = new InputBox("Mettre à jour les sources", "Adresse de la liste de sources (fichier JSON) :", url))
        {
            if (f.ShowDialog(this) != DialogResult.OK) return;
            url = f.Value.Trim();
        }
        if (url.Length == 0) return;
        _settings.SourcesUpdateUrl = url;
        SettingsStore.Save(_settings);
        _status.Text = "Téléchargement de la liste…";
        try
        {
            var (added, total) = await SourcesStore.UpdateFromUrlAsync(url, _list);
            Fill();
            _status.Text = $"{total} source(s) dans la liste en ligne • {added} nouvelle(s) ajoutée(s). Clique « Enregistrer ».";
        }
        catch (Exception ex) { _status.Text = "Échec de la mise à jour : " + ex.Message; }
    }

    private void ResetBuiltin()
    {
        if (MessageBox.Show(this, "Revenir à la liste de sources d'origine ? Tes ajouts seront perdus.", "Sources", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _list.Clear();
        _list.AddRange(SourcesStore.LoadBuiltin());
        Fill();
    }

    /// <summary>Petite fenêtre d'édition d'une source.</summary>
    private sealed class SourceEditor : ThemedForm
    {
        public static bool Edit(IWin32Window owner, SearchSource s)
        {
            using var f = new SourceEditor(s);
            return f.ShowDialog(owner) == DialogResult.OK;
        }

        private SourceEditor(SearchSource s)
        {
            Text = string.IsNullOrEmpty(s.Domain) ? "Nouvelle source" : "Modifier la source";
            Size = new Size(440, 330);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            var name = Ui.TextBox(s.Name); var domain = Ui.TextBox(s.Domain);
            var lang = Ui.Combo("FR", "EN", "MULTI"); lang.DropDownStyle = ComboBoxStyle.DropDown; lang.Text = string.IsNullOrEmpty(s.Lang) ? "FR" : s.Lang;
            var type = Ui.Combo("manga", "manhwa", "webtoon", "multi", "comics"); type.DropDownStyle = ComboBoxStyle.DropDown; type.Text = string.IsNullOrEmpty(s.Type) ? "manga" : s.Type;
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(16, 14, 16, 6) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var (label, c) in new (string, Control)[] { ("Nom", name), ("Domaine", domain), ("Langue", lang), ("Type", type) })
            {
                var l = Ui.Label(label, Theme.Body, Theme.Muted); l.Margin = new Padding(0, 9, 0, 0);
                c.Width = 260; c.Margin = new Padding(0, 5, 0, 5);
                t.Controls.Add(l); t.Controls.Add(c);
            }
            var hint = Ui.Label("Ex. domaine : sushiscan.fr (sans https://)", Theme.Small, Theme.Muted);
            t.Controls.Add(new Label()); t.Controls.Add(hint);
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 9, 12, 8), BackColor = Theme.Surface };
            var ok = new ModernButton("OK", Glyph.Check, Theme.Accent, 34);
            var cancel = new ModernButton("Annuler", "", Theme.Surface3, 34) { DialogResult = DialogResult.Cancel };
            ok.Click += (_, _) =>
            {
                string d = SourcesStore.CleanDomain(domain.Text);
                if (d.Length < 4 || !d.Contains('.')) { MessageBox.Show(this, "Domaine invalide.", "Source"); return; }
                s.Domain = d;
                s.Name = string.IsNullOrWhiteSpace(name.Text) ? d : name.Text.Trim();
                s.Lang = lang.Text.Trim().ToUpperInvariant();
                s.Type = type.Text.Trim().ToLowerInvariant();
                DialogResult = DialogResult.OK; Close();
            };
            bottom.Controls.AddRange(new Control[] { ok, cancel });
            AcceptButton = ok; CancelButton = cancel;
            Controls.Add(t); Controls.Add(bottom);
        }
    }
}

/// <summary>Boîte de saisie simple.</summary>
public sealed class InputBox : ThemedForm
{
    private readonly TextBox _box;
    public string Value => _box.Text;

    public InputBox(string title, string prompt, string value)
    {
        Text = title;
        Size = new Size(620, 200);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        var l = Ui.Label(prompt); l.Location = new Point(16, 16);
        _box = Ui.TextBox(value); _box.Location = new Point(16, 44); _box.Width = 570;
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 9, 12, 8), BackColor = Theme.Surface };
        var ok = new ModernButton("OK", Glyph.Check, Theme.Accent, 34) { DialogResult = DialogResult.OK };
        var cancel = new ModernButton("Annuler", "", Theme.Surface3, 34) { DialogResult = DialogResult.Cancel };
        bottom.Controls.AddRange(new Control[] { ok, cancel });
        AcceptButton = ok; CancelButton = cancel;
        Controls.Add(l); Controls.Add(_box); Controls.Add(bottom);
    }
}
