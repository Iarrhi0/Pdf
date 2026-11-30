using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using EpisodeSearchVideo.Models;

namespace EpisodeSearchVideo.UI;

/// <summary>Liste de la file : virtuelle (aucun scintillement), barres de progression et badges d'état dessinés.</summary>
public sealed class QueueListView : ListView
{
    private IReadOnlyList<DownloadJob> _items = Array.Empty<DownloadJob>();

    public QueueListView()
    {
        Ui.StyleList(this, darkHeader: false);
        OwnerDraw = true;
        VirtualMode = true;
        MultiSelect = true;
        HeaderStyle = ColumnHeaderStyle.Nonclickable;
        Columns.Add("#", 34);
        Columns.Add("Chapitre", 200);
        Columns.Add("État", 104);
        Columns.Add("Progression", 118);
        Columns.Add("Débit / reste", 92);
        SmallImageList = new ImageList { ImageSize = new Size(1, (int)(36 * Theme.DpiScale)) }; // hauteur de ligne
        RetrieveVirtualItem += (_, e) =>
        {
            var j = e.ItemIndex < _items.Count ? _items[e.ItemIndex] : null;
            e.Item = new ListViewItem(new[] { j?.Id.ToString() ?? "", j?.DisplayName ?? "", "", "", "" }) { Tag = j?.Id };
        };
        DrawColumnHeader += OnDrawHeader;
        DrawSubItem += OnDrawSubItem;
        DrawItem += (_, e) => { };
        Resize += (_, _) => FitColumns();
        ClientSizeChanged += (_, _) => FitColumns();
    }

    public IReadOnlyList<DownloadJob> Items2 => _items;

    public void SetItems(IReadOnlyList<DownloadJob> items)
    {
        // même liste dans le même ordre : simple redessin (garde sélection, ancre Maj+clic, défilement)
        if (items.Count == _items.Count && items.Select(j => j.Id).SequenceEqual(_items.Select(j => j.Id)))
        {
            _items = items;
            Invalidate();
            return;
        }
        var selected = SelectedIds().ToHashSet();
        int top = 0;
        try { top = TopItem?.Index ?? 0; } catch { }
        BeginUpdate();
        SelectedIndices.Clear();
        _items = items;
        VirtualListSize = items.Count;
        for (int i = 0; i < items.Count; i++)
            if (selected.Contains(items[i].Id)) SelectedIndices.Add(i);
        EndUpdate();
        if (items.Count > 0 && top > 0 && top < items.Count)
        {
            try { TopItem = Items[top]; } catch { }
        }
        else if (items.Count > 0)
        {
            // liste raccourcie (historique effacé) : on remonte en haut, sinon la vue reste défilée dans le vide
            try { EnsureVisible(0); TopItem = Items[0]; } catch { }
        }
        Invalidate();
    }

    public List<int> SelectedIds()
    {
        var ids = new List<int>();
        foreach (int i in SelectedIndices)
            if (i >= 0 && i < _items.Count) ids.Add(_items[i].Id);
        return ids;
    }

    public DownloadJob? SelectedJob => SelectedIndices.Count > 0 && SelectedIndices[0] < _items.Count ? _items[SelectedIndices[0]] : null;

    private void FitColumns()
    {
        if (Columns.Count < 5) return;
        int fixedW = Columns[0].Width + Columns[2].Width + Columns[3].Width + Columns[4].Width;
        int w = ClientSize.Width - fixedW - 1;
        Columns[1].Width = Math.Max(120, w);
    }

    private void OnDrawHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        using (var b = new SolidBrush(Theme.Surface2)) e.Graphics.FillRectangle(b, e.Bounds);
        using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        var r = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text, Theme.Small, r, Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }

    private void OnDrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (e.ItemIndex < 0 || e.ItemIndex >= _items.Count || e.SubItem == null) return;
        var j = _items[e.ItemIndex];
        var g = e.Graphics;
        Theme.HighQuality(g);
        bool selected = e.Item != null && e.Item.Selected;
        Color row = selected ? Theme.Blend(Theme.Surface, Theme.Accent, 0.28) : (e.ItemIndex % 2 == 0 ? Theme.Surface : Color.FromArgb(16, 23, 40));
        using (var b = new SolidBrush(row)) g.FillRectangle(b, e.Bounds);
        if (e.ColumnIndex == 0 && selected)
            using (var a = new SolidBrush(Theme.Accent)) g.FillRectangle(a, e.Bounds.X, e.Bounds.Y + 4, 3, e.Bounds.Height - 8);

        var r = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 12, e.Bounds.Height);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        switch (e.ColumnIndex)
        {
            case 0:
                TextRenderer.DrawText(g, j.Id.ToString(), Theme.Small, r, Theme.Muted, flags);
                break;
            case 1:
                var top = new Rectangle(r.X, r.Y + 2, r.Width, r.Height / 2);
                var bottom = new Rectangle(r.X, r.Y + r.Height / 2 - 1, r.Width, r.Height / 2);
                TextRenderer.DrawText(g, j.Title, Theme.BodyBold, top, Theme.Text, TextFormatFlags.Bottom | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                string sub = j.State == JobState.Error && !string.IsNullOrWhiteSpace(j.Error) ? j.Error : j.Series + "  •  " + j.QualityLabel + "  •  " + j.Phase;
                TextRenderer.DrawText(g, sub, Theme.Small, bottom, j.State == JobState.Error ? Theme.Red : Theme.Muted, TextFormatFlags.Top | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                break;
            case 2:
                {
                    Color c = Theme.StateColor(j.State);
                    string label = j.State.Label();
                    int tw = TextRenderer.MeasureText(label, Theme.Small).Width + 16;
                    var pill = new RectangleF(r.X, r.Y + (r.Height - 20) / 2f, Math.Min(tw, r.Width), 20);
                    using var path = Theme.Rounded(pill, 10);
                    using var b = new SolidBrush(Color.FromArgb(48, c));
                    g.FillPath(b, path);
                    TextRenderer.DrawText(g, label, Theme.Small, Rectangle.Round(pill), c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    break;
                }
            case 3:
                {
                    var bar = new RectangleF(r.X, r.Y + r.Height / 2f - 3, r.Width - 44, 7);
                    using (var path = Theme.Rounded(bar, 3.5f)) using (var b = new SolidBrush(Theme.Surface3)) g.FillPath(b, path);
                    double p = j.State == JobState.Saved ? 1 : j.Progress;
                    if (p > 0)
                    {
                        var fill = new RectangleF(bar.X, bar.Y, Math.Max(7, (float)(bar.Width * p)), bar.Height);
                        Color c = Theme.StateColor(j.State);
                        using var path = Theme.Rounded(fill, 3.5f);
                        using var b = new System.Drawing.Drawing2D.LinearGradientBrush(fill, c, Theme.Blend(c, Color.White, 0.25), 0f);
                        g.FillPath(b, path);
                    }
                    string pct = j.State == JobState.Saved ? "100%" : p > 0 ? $"{(int)(p * 100)}%" : "—";
                    TextRenderer.DrawText(g, pct, Theme.Small, new Rectangle((int)bar.Right + 4, r.Y, 42, r.Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
                    break;
                }
            case 4:
                {
                    string speed = j.SpeedBps > 1024 ? Theme.FormatBytes(j.SpeedBps) + "/s" : "—";
                    var t2 = new Rectangle(r.X, r.Y + 2, r.Width, r.Height / 2);
                    var b2 = new Rectangle(r.X, r.Y + r.Height / 2 - 1, r.Width, r.Height / 2);
                    TextRenderer.DrawText(g, speed, Theme.Small, t2, Theme.Text, TextFormatFlags.Bottom | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                    TextRenderer.DrawText(g, j.Eta.HasValue ? "reste " + Theme.FormatEta(j.Eta) : (j.Connections > 1 ? $"{j.Connections} connexions" : ""), Theme.Small, b2, Theme.Muted, TextFormatFlags.Top | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                    break;
                }
        }
    }
}
