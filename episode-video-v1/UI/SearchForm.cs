using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EpisodeSearchVideo.Models;
using EpisodeSearchVideo.Services;

namespace EpisodeSearchVideo.UI;

/// <summary>Moteur de recherche : cherche un anime / une série sur tous les sites du catalogue en même temps.</summary>
public sealed class SearchForm : ThemedForm
{
    private readonly EpisodeResolver _resolver;
    private readonly TextBox _query = new() { BorderStyle = BorderStyle.None, BackColor = Theme.Surface2, ForeColor = Theme.Text, Font = new Font("Segoe UI", 12f), Dock = DockStyle.Fill };
    private readonly ListView _view = new() { Dock = DockStyle.Fill };
    private readonly CheckedListBox _sites = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Theme.Surface, ForeColor = Theme.Text, CheckOnClick = true, Font = Theme.Body };
    private readonly Label _status;
    private readonly List<CatalogSite> _catalog;
    private CancellationTokenSource? _cts;
    public string? OpenUrl { get; private set; }

    public SearchForm(EpisodeResolver resolver, string query)
    {
        _resolver = resolver;
        _catalog = Catalog.Load();
        Text = "Rechercher un anime / une série sur tes sites";
        Size = new Size(1000, 620);
        StartPosition = FormStartPosition.CenterParent;

        var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 54, ColumnCount = 2, Padding = new Padding(12, 10, 12, 6), BackColor = Theme.Surface };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        var box = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface2, Padding = new Padding(10, 7, 10, 4), Margin = new Padding(0, 0, 8, 0) };
        box.Controls.Add(_query);
        var go = new ModernButton("Rechercher", Glyph.Search, Theme.Accent, 36) { Dock = DockStyle.Fill };
        go.Click += (_, _) => _ = RunAsync();
        _query.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _ = RunAsync(); } };
        top.Controls.Add(box, 0, 0); top.Controls.Add(go, 1, 0);

        var left = new Panel { Dock = DockStyle.Left, Width = 220, Padding = new Padding(12, 8, 6, 8), BackColor = Theme.Surface };
        var lt = Ui.Label("Sites où chercher", Theme.Body, Theme.Muted, DockStyle.Top); lt.Height = 24;
        foreach (var s in _catalog) _sites.Items.Add(s.Engine ? "🔎 " + s.Name : s.Name, s.Search);
        _sites.ItemCheck += (_, e) => BeginInvoke(new Action(() => { for (int i = 0; i < _catalog.Count; i++) _catalog[i].Search = _sites.GetItemChecked(i); Catalog.Save(_catalog); }));
        var hint = Ui.Label("Ajoute tes sites dans « Catalogue » : ils apparaissent ici.", Theme.Small, Theme.Muted, DockStyle.Bottom); hint.Height = 40;
        left.Controls.Add(_sites); left.Controls.Add(lt); left.Controls.Add(hint);

        Ui.StyleList(_view);
        _view.Columns.Add("Titre", 420); _view.Columns.Add("Site", 140); _view.Columns.Add("Adresse", 300);
        _view.DoubleClick += (_, _) => Open();
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(12, 6, 12, 10), BackColor = Theme.Surface, FlowDirection = FlowDirection.RightToLeft };
        var open = new ModernButton("Ouvrir et détecter la série", Glyph.Go, Theme.Green, 34) { Font = Theme.Body };
        open.Click += (_, _) => Open();
        _status = Ui.Label("Tape un titre puis Entrée.", Theme.Body, Theme.Muted);
        _status.AutoSize = true; _status.Margin = new Padding(0, 9, 20, 0);
        bottom.Controls.Add(open); bottom.Controls.Add(_status);
        var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 8, 12, 4), BackColor = Theme.Bg };
        center.Controls.Add(_view);
        Controls.Add(center); Controls.Add(left); Controls.Add(bottom); Controls.Add(top);
        _query.Text = query;
        Shown += (_, _) => { _query.Focus(); if (query.Trim().Length > 0) _ = RunAsync(); };
        FormClosing += (_, _) => _cts?.Cancel();
    }

    private void Open()
    {
        if (_view.SelectedItems.Count == 0) return;
        OpenUrl = ((SearchHit)_view.SelectedItems[0].Tag!).Url;
        DialogResult = DialogResult.OK; Close();
    }

    private async Task RunAsync()
    {
        string q = _query.Text.Trim();
        if (q.Length < 2) return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var sites = _catalog.Where((s, i) => _sites.GetItemChecked(i) && s.Url.StartsWith("http")).ToList();
        if (sites.Count == 0) { _status.Text = "Coche au moins un site à gauche."; return; }
        _view.Items.Clear();
        int done = 0, total = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _status.Text = $"Recherche sur {sites.Count} site(s)…";
        var tasks = sites.Select(async s =>
        {
            List<SearchHit> hits;
            try { hits = await _resolver.SearchAsync(s.Url, s.Name, q, cts.Token, s.SearchUrl, s.Engine); } catch { hits = new(); }
            if (cts.IsCancellationRequested || IsDisposed) return;
            BeginInvoke(new Action(() =>
            {
                if (cts.IsCancellationRequested || IsDisposed) return;
                _view.BeginUpdate();
                foreach (var h in hits.Where(h => seen.Add(h.Url) && seen.Add(h.Site + "|" + h.Title.ToLowerInvariant())))
                    _view.Items.Add(new ListViewItem(new[] { h.Title, h.Site, h.Url }) { Tag = h });
                _view.EndUpdate();
                done++; total += hits.Count;
                _status.Text = done < sites.Count ? $"{done}/{sites.Count} sites • {total} résultat(s)…" : $"{total} résultat(s) sur {sites.Count} site(s)" + (total == 0 ? " • essaie un titre plus court" : " • double-clic pour ouvrir");
            }));
        }).ToList();
        await Task.WhenAll(tasks);
    }
}
