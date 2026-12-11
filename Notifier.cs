using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LanppartVocal;

/// <summary>
/// Bulles de notification en bas à droite, au-dessus de toutes les fenêtres, qui ne prennent JAMAIS le focus
/// (le joueur reste dans son jeu). Ne s'affichent pas par-dessus un jeu en plein écran exclusif : c'est Windows
/// qui l'interdit ; en plein écran fenêtré / sans bordure, elles apparaissent.
/// </summary>
internal sealed class Notifier
{
    private const int MaxVisible = 3;
    private readonly List<Bubble> _open = new();

    public void Show(string title, string text, string color)
    {
        while (_open.Count >= MaxVisible) _open[0].Close();
        var b = new Bubble(title, text, ParseColor(color));
        b.FormClosed += (_, _) => { _open.Remove(b); Layout(); };
        _open.Add(b);
        Layout();
        b.ShowNoActivate();
    }

    private void Layout()
    {
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
        int y = wa.Bottom - 16;
        for (int i = _open.Count - 1; i >= 0; i--)
        {
            y -= Bubble.H;
            _open[i].Location = new Point(wa.Right - Bubble.W - 16, y);
            y -= 8;
        }
    }

    private static Color ParseColor(string? hex)
    {
        try { return ColorTranslator.FromHtml(hex ?? "#6d5dfc"); } catch { return Color.FromArgb(0x6d, 0x5d, 0xfc); }
    }

    private sealed class Bubble : Form
    {
        public const int W = 340, H = 72;
        private readonly string _title, _text;
        private readonly Color _accent;
        private readonly System.Windows.Forms.Timer _life = new() { Interval = 5000 };

        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        private static readonly IntPtr HwndTopmost = new(-1);
        private const uint SwpNoSize = 0x1, SwpNoMove = 0x2, SwpNoActivate = 0x10;
        private const int SwShowNoActivate = 4;

        public Bubble(string title, string text, Color accent)
        {
            _title = title; _text = text; _accent = accent;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(W, H);
            BackColor = Color.FromArgb(0x11, 0x12, 0x14);
            DoubleBuffered = true;
            using (var path = Rounded(new Rectangle(0, 0, W, H), 10)) Region = new Region(path);
            Cursor = Cursors.Hand;
            Click += (_, _) => Close(); // un clic ferme la bulle, sans ouvrir l'appli
            // Pas de transparence ni d'animation : fenêtre GDI opaque dessinée une fois, rien pour le GPU.
            _life.Tick += (_, _) => Close();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 /* NOACTIVATE */ | 0x80 /* TOOLWINDOW */ | 0x8 /* TOPMOST */;
                return cp;
            }
        }

        public void ShowNoActivate()
        {
            ShowWindow(Handle, SwShowNoActivate);
            SetWindowPos(Handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            _life.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var bar = new SolidBrush(_accent)) g.FillRectangle(bar, 0, 0, 4, H);

            // Pastille avec l'initiale, à la couleur de la personne (lettre sombre sur couleur claire).
            var av = new Rectangle(16, (H - 40) / 2, 40, 40);
            using (var b = new SolidBrush(_accent)) g.FillEllipse(b, av);
            double lum = (0.299 * _accent.R + 0.587 * _accent.G + 0.114 * _accent.B) / 255;
            if (lum < 0.12) using (var p = new Pen(Color.FromArgb(90, 255, 255, 255))) g.DrawEllipse(p, av);
            var fg = lum > 0.62 ? Color.FromArgb(0x1e, 0x1f, 0x22) : Color.White;
            string initial = _title.Length > 0 ? _title[..1].ToUpperInvariant() : "?";
            using (var f = new Font("Segoe UI Semibold", 13f))
                TextRenderer.DrawText(g, initial, f, av, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            using (var f = new Font("Segoe UI Semibold", 10.5f))
                TextRenderer.DrawText(g, _title, f, new Rectangle(68, 14, W - 80, 22), Color.FromArgb(0xf2, 0xf3, 0xf5), flags);
            using (var f = new Font("Segoe UI", 9.75f))
                TextRenderer.DrawText(g, _text, f, new Rectangle(68, 38, W - 80, 22), Color.FromArgb(0xb5, 0xba, 0xc1), flags);
        }

        private static GraphicsPath Rounded(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _life.Dispose();
            base.Dispose(disposing);
        }
    }
}
