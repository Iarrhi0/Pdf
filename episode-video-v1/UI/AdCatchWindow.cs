using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using EpisodeSearchVideo.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace EpisodeSearchVideo.UI;

/// <summary>
/// 2ᵉ fenêtre « pare-pubs » : les redirections et fenêtres de pub y atterrissent au lieu de faire quitter la page de la vidéo.
/// On peut la fermer à tout moment ; la page principale ne bouge pas.
/// </summary>
public sealed class AdCatchWindow : Form
{
    private readonly WebView2 _view = new() { Dock = DockStyle.Fill };
    private readonly Label _info;
    private readonly CoreWebView2Environment _env;
    private bool _ready;
    private string _last = "";
    private int _count;
    public event Action<string>? OpenInMain;

    public AdCatchWindow(CoreWebView2Environment env)
    {
        _env = env;
        Text = "Pubs interceptées — tu peux fermer cette fenêtre";
        Size = new Size(520, 380);
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Bg; ForeColor = Theme.Text;
        ShowInTaskbar = false;
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 6), BackColor = Theme.Surface, WrapContents = false };
        _info = Ui.Label("", Theme.Small, Theme.Muted); _info.AutoSize = true; _info.Margin = new Padding(0, 8, 10, 0);
        var open = new ModernButton("Ce n'était pas une pub : ouvrir ici", Glyph.Go, Theme.Surface3, 30) { Font = Theme.Small };
        open.Click += (_, _) => { if (_last.Length > 0) OpenInMain?.Invoke(_last); Hide(); };
        var close = new ModernButton("Fermer", Glyph.Clear, Theme.Red, 30) { Font = Theme.Small };
        close.Click += (_, _) => Hide();
        bar.Controls.Add(close); bar.Controls.Add(open); bar.Controls.Add(_info);
        Controls.Add(_view); Controls.Add(bar);
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
    }

    protected override bool ShowWithoutActivation => true; // ne vole pas le clavier / la souris à la fenêtre principale

    public async Task CatchAsync(Form owner, string url)
    {
        _count++; _last = url;
        string host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
        _info.Text = $"{_count} pub(s) • {host}";
        if (!Visible)
        {
            var b = owner.Bounds;
            Location = new Point(Math.Max(0, b.Right - Width - 20), Math.Max(0, b.Bottom - Height - 40));
            Show(owner);
        }
        try
        {
            if (!_ready)
            {
                await _view.EnsureCoreWebView2Async(_env);
                var core = _view.CoreWebView2;
                core.IsMuted = true;
                core.Settings.AreDefaultScriptDialogsEnabled = false;
                core.NewWindowRequested += (_, e) => { e.Handled = true; core.Navigate(e.Uri); }; // les pubs en chaîne restent ici
                _ready = true;
            }
            _view.CoreWebView2.Navigate(url);
        }
        catch { }
    }
}
