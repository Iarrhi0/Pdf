using System;
using System.Drawing;
using System.Windows.Forms;
using ChapterSearchPdf.Models;

namespace ChapterSearchPdf.UI;

public sealed class SettingsForm : ThemedForm
{
    private readonly AppSettings _s;
    private readonly TextBox _folder = Ui.TextBox();
    private readonly CheckBox _perSeries, _skipExisting, _startPaused, _gray, _notify, _sound, _tray, _ads;
    private readonly TextBox _template = Ui.TextBox();
    private readonly NumericUpDown _parallel, _renderers, _limit, _retry, _minPages;
    private readonly TrackBar _quality = new() { Minimum = 40, Maximum = 100, TickFrequency = 10, Width = 220, BackColor = Theme.Surface };
    private readonly Label _qualityLabel = Ui.Label("");
    private readonly ComboBox _width = Ui.Combo("Taille d'origine", "2000 px", "1600 px (recommandé, plus léger)", "1200 px (très léger)", "1000 px (téléphone)");
    private readonly ComboBox _limitPreset = Ui.Combo("Sans limite", "128 Ko/s", "256 Ko/s", "512 Ko/s", "1 Mo/s", "2 Mo/s", "Personnalisée");
    private readonly ComboBox _end = Ui.Combo("Ne rien faire", "Ouvrir le dossier PDF", "Fermer l'application", "Éteindre le PC (cette fois seulement)");
    private readonly TextBox _home = Ui.TextBox();
    private readonly ComboBox _format = Ui.Combo("PDF (recommandé)", "CBZ — liseuses de BD (option)", "EPUB — liseuses (option)");
    private readonly NumericUpDown _followHours;
    private readonly CheckBox _followAuto;

    private static readonly int[] Widths = { 0, 2000, 1600, 1200, 1000 };
    private static readonly int[] Limits = { 0, 128, 256, 512, 1024, 2048 };

    public SettingsForm(AppSettings settings, Action? openSources = null)
    {
        _s = settings;
        Text = "Paramètres — Chapter Search PDF";
        Size = new Size(720, 760);
        MinimumSize = new Size(640, 560);
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;

        _perSeries = Ui.Check("Un sous-dossier par série", _s.FolderPerSeries);
        _skipExisting = Ui.Check("Ignorer les chapitres déjà téléchargés (PDF existant)", _s.SkipExisting);
        _startPaused = Ui.Check("Ajouter les nouveaux chapitres en pause (je lance moi-même)", _s.StartPaused);
        _gray = Ui.Check("Pages en niveaux de gris (PDF plus léger pour les mangas N&B)", _s.Grayscale);
        _notify = Ui.Check("Notification à chaque chapitre terminé", _s.NotifyEachChapter);
        _sound = Ui.Check("Son quand toute la file est terminée", _s.SoundWhenQueueDone);
        _tray = Ui.Check("Réduire dans la zone de notification (près de l'horloge)", _s.MinimizeToTray);
        _ads = Ui.Check("Bloquer les pubs et pop-ups dans le navigateur (au redémarrage)", _s.BlockAds);
        _parallel = Ui.Number(1, 10, _s.MaxParallel);
        _followHours = Ui.Number(0, 168, _s.FollowCheckHours);
        _followAuto = Ui.Check("Télécharger automatiquement les nouveaux chapitres des séries que je suis", _s.FollowAutoDownload);
        _format.SelectedIndex = (int)_s.Format;
        _format.Width = 280;
        _renderers = Ui.Number(1, 3, _s.RendererCount);
        _limit = Ui.Number(0, 100000, _s.SpeedLimitKBps, 110);
        _retry = Ui.Number(0, 5, _s.AutoRetry);
        _minPages = Ui.Number(1, 20, _s.MinValidPages);
        _folder.Text = _s.DownloadFolder;
        _folder.Width = 380;
        _template.Text = _s.FileNameTemplate;
        _template.Width = 280;
        _home.Text = _s.HomeUrl;
        _home.Width = 380;
        _quality.Value = Math.Clamp(_s.JpegQuality, 40, 100);
        _quality.ValueChanged += (_, _) => _qualityLabel.Text = $"{_quality.Value} %";
        _qualityLabel.Text = $"{_quality.Value} %";
        _width.SelectedIndex = Math.Max(0, Array.IndexOf(Widths, _s.MaxPageWidth));
        if (_width.SelectedIndex < 0) _width.SelectedIndex = 0;
        int li = Array.IndexOf(Limits, _s.SpeedLimitKBps);
        _limitPreset.SelectedIndex = li >= 0 ? li : 6;
        _limitPreset.SelectedIndexChanged += (_, _) => { if (_limitPreset.SelectedIndex < Limits.Length) _limit.Value = Limits[_limitPreset.SelectedIndex]; };
        _limit.ValueChanged += (_, _) => { int i = Array.IndexOf(Limits, (int)_limit.Value); int want = i >= 0 ? i : 6; if (_limitPreset.SelectedIndex != want) _limitPreset.SelectedIndex = want; };
        _end.SelectedIndex = (int)_s.EndAction;

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true, Padding = new Padding(18, 10, 18, 10), BackColor = Theme.Bg };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var browse = new ModernButton("Parcourir…", Glyph.Folder, Theme.Surface3, 30);
        browse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { SelectedPath = _folder.Text, Description = "Dossier où enregistrer les PDF", UseDescriptionForTitle = true };
            if (d.ShowDialog(this) == DialogResult.OK) _folder.Text = d.SelectedPath;
        };

        Section(body, "Enregistrement");
        Row(body, "Dossier des PDF", Flow(_folder, browse));
        Row(body, "", _perSeries);
        Row(body, "Nom des fichiers", Flow(_template, Ui.Label("{serie} {chapitre} {numero} {date}", Theme.Small, Theme.Muted)));
        Row(body, "", _skipExisting);

        Section(body, "Téléchargement");
        Row(body, "Téléchargements simultanés", Flow(_parallel, Ui.Label("1 à 10 — baisse si ta connexion est lente", Theme.Small, Theme.Muted)));
        Row(body, "Limite de vitesse", Flow(_limitPreset, _limit, Ui.Label("Ko/s (0 = sans limite)", Theme.Small, Theme.Muted)));
        Row(body, "Réessais automatiques", Flow(_retry, Ui.Label("par chapitre en erreur", Theme.Small, Theme.Muted)));
        Row(body, "Pages minimum valides", Flow(_minPages, Ui.Label("sinon le chapitre est rejeté", Theme.Small, Theme.Muted)));
        Row(body, "Moteurs d'analyse", Flow(_renderers, Ui.Label("1 à 3 — moins = moins de RAM (redémarrage)", Theme.Small, Theme.Muted)));
        Row(body, "", _startPaused);

        Section(body, "Qualité du PDF");
        Row(body, "Qualité JPEG", Flow(_quality, _qualityLabel));
        Row(body, "Largeur max des pages", _width);
        Row(body, "", _gray);
        Row(body, "Format du fichier", Flow(_format, Ui.Label("PDF par défaut", Theme.Small, Theme.Muted)));

        Section(body, "Suivi des séries");
        Row(body, "Vérifier toutes les", Flow(_followHours, Ui.Label("heure(s) — 0 = seulement à la main", Theme.Small, Theme.Muted)));
        Row(body, "", _followAuto);

        Section(body, "Fin de file et notifications");
        Row(body, "Quand la file est finie", _end);
        Row(body, "", _notify);
        Row(body, "", _sound);
        Row(body, "", _tray);

        Section(body, "Navigateur");
        Row(body, "Page d'accueil", _home);
        Row(body, "", _ads);
        if (openSources != null)
        {
            var src = new ModernButton("Gérer les sources de recherche…", Glyph.Globe, Theme.Surface3, 30);
            src.Click += (_, _) => openSources();
            Row(body, "Sources", src);
        }

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(14, 10, 14, 10), BackColor = Theme.Surface };
        var ok = new ModernButton("Enregistrer", Glyph.Check, Theme.Accent, 36);
        var cancel = new ModernButton("Annuler", "", Theme.Surface3, 36) { DialogResult = DialogResult.Cancel };
        var reset = new ModernButton("Valeurs par défaut", Glyph.Refresh, Theme.Surface3, 36);
        ok.Click += (_, _) => { Save(); DialogResult = DialogResult.OK; Close(); };
        reset.Click += (_, _) => ResetDefaults();
        bottom.Controls.AddRange(new Control[] { ok, cancel, reset });
        AcceptButton = ok;
        CancelButton = cancel;

        Controls.Add(body);
        Controls.Add(bottom);
    }

    private static void Section(TableLayoutPanel t, string title)
    {
        var l = Ui.Label(title.ToUpperInvariant(), Theme.BodyBold, Theme.Accent);
        l.Margin = new Padding(0, 16, 0, 4);
        t.Controls.Add(l);
        t.SetColumnSpan(l, 2);
    }

    private static void Row(TableLayoutPanel t, string label, Control c)
    {
        var l = Ui.Label(label, Theme.Body, Theme.Muted);
        l.Margin = new Padding(0, 8, 6, 4);
        t.Controls.Add(l);
        c.Margin = new Padding(0, 3, 0, 3);
        t.Controls.Add(c);
    }

    private static FlowLayoutPanel Flow(params Control[] items)
    {
        var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.Transparent, Margin = Padding.Empty };
        foreach (var i in items) { i.Margin = new Padding(0, 2, 8, 2); f.Controls.Add(i); }
        return f;
    }

    private void ResetDefaults()
    {
        var d = new AppSettings();
        _parallel.Value = d.MaxParallel; _renderers.Value = d.RendererCount; _limit.Value = 0; _retry.Value = d.AutoRetry; _minPages.Value = d.MinValidPages;
        _quality.Value = d.JpegQuality; _width.SelectedIndex = 0; _gray.Checked = false; _perSeries.Checked = true; _skipExisting.Checked = true;
        _template.Text = d.FileNameTemplate; _format.SelectedIndex = 0; _followHours.Value = d.FollowCheckHours; _startPaused.Checked = false; _notify.Checked = true; _sound.Checked = true; _tray.Checked = false; _end.SelectedIndex = 0;
    }

    private void Save()
    {
        _s.DownloadFolder = _folder.Text.Trim();
        _s.FolderPerSeries = _perSeries.Checked;
        _s.FileNameTemplate = _template.Text.Trim();
        _s.SkipExisting = _skipExisting.Checked;
        _s.MaxParallel = (int)_parallel.Value;
        _s.RendererCount = (int)_renderers.Value;
        _s.SpeedLimitKBps = (int)_limit.Value;
        _s.AutoRetry = (int)_retry.Value;
        _s.MinValidPages = (int)_minPages.Value;
        _s.StartPaused = _startPaused.Checked;
        _s.JpegQuality = _quality.Value;
        _s.MaxPageWidth = Widths[Math.Max(0, _width.SelectedIndex)];
        _s.Grayscale = _gray.Checked;
        _s.NotifyEachChapter = _notify.Checked;
        _s.SoundWhenQueueDone = _sound.Checked;
        _s.MinimizeToTray = _tray.Checked;
        _s.BlockAds = _ads.Checked;
        _s.HomeUrl = _home.Text.Trim();
        _s.Format = (OutputFormat)Math.Max(0, _format.SelectedIndex);
        _s.FollowCheckHours = (int)_followHours.Value;
        _s.FollowAutoDownload = _followAuto.Checked;
        _s.Normalize();
        _s.EndAction = (EndOfQueueAction)Math.Max(0, _end.SelectedIndex); // après Normalize : « Éteindre » reste actif pour cette session
    }
}
