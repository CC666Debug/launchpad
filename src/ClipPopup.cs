using System.Drawing.Drawing2D;

namespace LaunchPad;

/// <summary>
/// The clipboard pop-up. Drawn by hand: a night sky (Cosmos), a moon temple (Moon), or LaunchPad's own colors (Plain).
/// Type to search, Enter pastes, Shift+Enter pastes plain text, Ctrl+1..9 pastes that row.
/// </summary>
class ClipPopup : Form
{
    static ClipPopup _form;
    public static void Show2()
    {
        if (_form == null || _form.IsDisposed) _form = new ClipPopup();
        _form.Popup();
    }
    public static void Refresh() { if (_form is { IsDisposed: false, Visible: true }) _form.Refill(); }

    readonly TextBox _box = new() { BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 14) };
    readonly System.Windows.Forms.Timer _twinkle = new() { Interval = 90 };
    List<ClipItem> _shown = new();
    int _sel, _top;
    IntPtr _target;
    bool _wasActive, _pinned;
    string _filter = "All";
    static readonly string[] Filters = { "All", "Starred", "Text", "Pictures", "Files" };
    readonly (float x, float y, float r, float phase)[] _stars;
    float _t;

    const int W = 860, H = 600, HeadH = 112, RowH = 62, FootH = 34, ListW = 520;

    public ClipPopup()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; KeyPreview = true;
        StartPosition = FormStartPosition.Manual; Size = new Size(W, H); Text = "LaunchPad Clipboard";
        Font = new Font("Segoe UI", 10); DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        _box.Location = new Point(56, 62); _box.Size = new Size(W - 260, 30);
        _box.PlaceholderText = "Search your clipboard…";
        Controls.Add(_box);
        var rnd = new Random(1313);   // same sky every time
        _stars = Enumerable.Range(0, 140).Select(_ => ((float)rnd.NextDouble() * W, (float)rnd.NextDouble() * H, (float)(rnd.NextDouble() * 1.6 + 0.4), (float)(rnd.NextDouble() * 6.28))).ToArray();
        _box.TextChanged += (s, e) => { _sel = 0; _top = 0; Refill(); };
        KeyDown += OnKeys;
        MouseWheel += (s, e) => { _top = Math.Clamp(_top - Math.Sign(e.Delta) * 2, 0, Math.Max(0, _shown.Count - Rows)); Invalidate(); };
        MouseClick += OnClick;
        MouseDoubleClick += (s, e) => { if (RowAt(e.Location) is int i && i >= 0) { _sel = i; _ = Go(false); } };
        Activated += (s, e) => _wasActive = true;
        Deactivate += (s, e) => { if (_wasActive && !_pinned && !_menuOpen) Hide(); };
        VisibleChanged += (s, e) => { if (Visible && ClipStore.Settings.Style != "Plain") _twinkle.Start(); else _twinkle.Stop(); };   // only animates while you can see it
        _twinkle.Tick += (s, e) => { _t += 0.09f; Invalidate(new Rectangle(0, 0, W, HeadH)); };
        HandleCreated += (s, e) => { int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4); };
        Theme.Changed += () => { if (!IsDisposed) Invalidate(); };
    }

    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; } }   // no Alt+Tab entry

    int Rows => (H - HeadH - FootH - 8) / RowH;

    public void Popup()
    {
        _wasActive = false;
        _target = Native.GetForegroundWindow();
        var scr = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(scr.Left + (scr.Width - W) / 2, scr.Top + Math.Max(0, (scr.Height - H) / 3));
        _box.Text = ""; _sel = 0; _top = 0; _filter = "All";
        Refill();
        Show(); Activate(); Native.SetForegroundWindow(Handle);
        _box.Focus();
    }

    // ---------- look ----------
    record Look(Color Top, Color Bottom, Color Card, Color CardSel, Color Text, Color Dim, Color Glow, Color Line, Color Star, Color BoxBg);

    Look Colors()
    {
        var a = Theme.Accent;
        return ClipStore.Settings.Style switch
        {
            "Moon" => Theme.Dark || true
                ? new Look(Color.FromArgb(18, 16, 30), Color.FromArgb(34, 26, 48), Color.FromArgb(150, 40, 34, 58), Color.FromArgb(200, 96, 76, 140),
                           Color.FromArgb(236, 232, 245), Color.FromArgb(160, 152, 182), Color.FromArgb(210, 200, 255), Color.FromArgb(120, 190, 180, 230), Color.FromArgb(225, 225, 240), Color.FromArgb(30, 26, 44))
                : null,
            "Plain" => new Look(Theme.Box, Theme.Back, Theme.Back, Theme.Mix(a, Theme.Box, 0.40), Theme.Fore, Theme.Dim, a, Theme.Border, Theme.Dim, Theme.Back),
            _ => new Look(Color.FromArgb(6, 8, 20), Theme.Mix(a, Color.FromArgb(10, 10, 26), 0.18), Color.FromArgb(150, 22, 26, 46), Color.FromArgb(210, a.R / 2 + 20, a.G / 2 + 20, a.B / 2 + 40),
                          Color.FromArgb(232, 236, 248), Color.FromArgb(150, 160, 190), Theme.Mix(a, Color.White, 0.75), Color.FromArgb(110, a), Color.White, Color.FromArgb(16, 18, 36)),
        };
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var L = Colors();
        bool plain = ClipStore.Settings.Style == "Plain";
        using (var bg = new LinearGradientBrush(ClientRectangle, L.Top, L.Bottom, 90f)) g.FillRectangle(bg, ClientRectangle);
        if (!plain) Sky(g, L);

        // header: crescent - full - crescent, title, moon tonight, search box
        Header(g, L, plain);

        // filter chips
        int cx = 56;
        foreach (var f in Filters)
        {
            var sz = TextRenderer.MeasureText(f, Font);
            var r = new Rectangle(cx, 96, sz.Width + 16, 22);
            bool on = f == _filter;
            using (var path = Round(r, 11))
            {
                using (var b = new SolidBrush(on ? Color.FromArgb(plain ? 255 : 170, L.Glow) : Color.FromArgb(plain ? 255 : 60, plain ? Theme.Btn : L.Card)))
                    g.FillPath(b, path);
            }
            TextRenderer.DrawText(g, f, Font, r, on ? (plain ? Theme.Box : Color.FromArgb(20, 16, 34)) : L.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            cx += r.Width + 6;
        }

        // the list
        int y0 = HeadH + 14;
        if (_shown.Count == 0)
            TextRenderer.DrawText(g, ClipStore.Items.Count == 0 ? "Nothing copied yet. Copy something and it shows up here." : "No clips match.",
                Font, new Rectangle(24, y0 + 30, ListW - 30, 30), L.Dim, TextFormatFlags.HorizontalCenter);
        for (int i = _top; i < Math.Min(_shown.Count, _top + Rows); i++)
            Row(g, L, _shown[i], i, new Rectangle(18, y0 + (i - _top) * RowH, ListW - 24, RowH - 6), plain);
        if (_shown.Count > Rows)   // a thin scroll mark
        {
            int track = Rows * RowH, th = Math.Max(24, track * Rows / _shown.Count), ty = y0 + (track - th) * _top / Math.Max(1, _shown.Count - Rows);
            using var sb = new SolidBrush(Color.FromArgb(120, L.Glow)); g.FillRectangle(sb, ListW - 4, ty, 3, th);
        }

        // preview
        Preview(g, L, new Rectangle(ListW + 8, y0, W - ListW - 26, H - y0 - FootH - 10), plain);

        // footer
        var hint = "Enter paste  ·  Shift+Enter plain text  ·  Ctrl+1–9  ·  Ctrl+S star  ·  Ctrl+E edit  ·  Del delete  ·  Tab filter  ·  Ctrl+P " + (_pinned ? "unpin" : "pin");
        TextRenderer.DrawText(g, hint, new Font("Segoe UI", 8.5f), new Rectangle(0, H - FootH, W, FootH), L.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        using (var p = new Pen(Color.FromArgb(plain ? 255 : 140, L.Glow), 1.2f)) g.DrawRectangle(p, 0, 0, W - 1, H - 1);
    }

    void Sky(Graphics g, Look L)
    {
        bool moon = ClipStore.Settings.Style == "Moon";
        // nebula glow in the accent color
        foreach (var (x, y, rx, ry, alpha) in moon ? new[] { (W * 0.78f, 40f, 260f, 160f, 60), (120f, H * 0.9f, 300f, 200f, 35) } : new[] { (W * 0.82f, 60f, 300f, 200f, 70), (90f, H * 0.75f, 280f, 220f, 45), (W * 0.5f, H * 1.05f, 420f, 160f, 40) })
        {
            using var path = new GraphicsPath(); path.AddEllipse(x - rx, y - ry, rx * 2, ry * 2);
            using var pb = new PathGradientBrush(path) { CenterColor = Color.FromArgb(alpha, L.Glow), SurroundColors = new[] { Color.FromArgb(0, L.Glow) } };
            g.FillPath(pb, path);
        }
        // stars, gently twinkling
        foreach (var (x, y, r, ph) in _stars)
        {
            int a = (int)(110 + 110 * Math.Sin(_t * (0.6 + r * 0.4) + ph));
            using var b = new SolidBrush(Color.FromArgb(Math.Clamp(a, 20, 230), L.Star));
            g.FillEllipse(b, x, y, r, r);
            if (r > 1.7f)
            {
                using var p = new Pen(Color.FromArgb(Math.Clamp(a / 3, 10, 90), L.Star), 0.6f);
                g.DrawLine(p, x - 3, y + r / 2, x + r + 3, y + r / 2); g.DrawLine(p, x + r / 2, y - 3, x + r / 2, y + r + 3);
            }
        }
        // a faint constellation behind the header
        var pts = new[] { new PointF(W - 300, 28), new PointF(W - 250, 44), new PointF(W - 205, 30), new PointF(W - 170, 52), new PointF(W - 120, 38) };
        using (var cp = new Pen(Color.FromArgb(55, L.Star), 0.8f)) g.DrawLines(cp, pts);
        using (var cb = new SolidBrush(Color.FromArgb(170, L.Star))) foreach (var p in pts) g.FillEllipse(cb, p.X - 1.5f, p.Y - 1.5f, 3, 3);
    }

    void Header(Graphics g, Look L, bool plain)
    {
        // triple moon ☽○☾
        float mx = 24, my = 26;
        using (var glow = new SolidBrush(Color.FromArgb(plain ? 255 : 230, L.Glow)))
        using (var back = new SolidBrush(plain ? L.Top : Color.FromArgb(255, L.Top)))
        {
            g.FillEllipse(glow, mx, my, 16, 16); g.FillEllipse(back, mx - 5, my, 16, 16);           // waxing
            g.FillEllipse(glow, mx + 20, my - 2, 20, 20);                                          // full
            g.FillEllipse(glow, mx + 44, my, 16, 16); g.FillEllipse(back, mx + 49, my, 16, 16);    // waning
        }
        var titleFont = new Font("Segoe UI Light", 17);
        TextRenderer.DrawText(g, "Clipboard", titleFont, new Point(96, 12), L.Text);
        int tw = TextRenderer.MeasureText("Clipboard", titleFont).Width;
        var count = $"{ClipStore.Items.Count} kept · {ClipStore.Items.Count(c => c.Star)} starred";
        TextRenderer.DrawText(g, count, Font, new Point(96 + tw + 6, 22), L.Dim);
        if (ClipStore.Settings.Style == "Moon")
        {   // the eight phases, tonight's one bright
            double now = MoonPhase(DateTime.Now);
            int cur = (int)Math.Round(now * 8) % 8;
            for (int k = 0; k < 8; k++)
            {
                var rr = new RectangleF(W - 520 + k * 26, 24, 16, 16);
                MoonDisc(g, rr, k / 8.0 + 0.0001, L, k == cur ? 255 : 150);
            }
        }

        // tonight's moon, right side
        double ph = MoonPhase(DateTime.Now);
        MoonDisc(g, new RectangleF(W - 66, 16, 40, 40), ph, L);
        TextRenderer.DrawText(g, MoonName(ph), new Font("Segoe UI", 8.5f), new Rectangle(W - 200, 58, 180, 18), L.Dim, TextFormatFlags.Right);
        if (_pinned) TextRenderer.DrawText(g, "📌 pinned", Font, new Rectangle(W - 200, 76, 180, 18), L.Glow, TextFormatFlags.Right);

        // search field
        var sr = new Rectangle(40, 56, W - 250, 34);
        using (var path = Round(sr, 10))
        {
            using var b = new SolidBrush(Color.FromArgb(plain ? 255 : 200, L.BoxBg)); g.FillPath(b, path);
            using var p = new Pen(Color.FromArgb(_box.Focused ? 200 : 90, L.Glow)); g.DrawPath(p, path);
        }
        _box.BackColor = plain ? L.BoxBg : Color.FromArgb(L.BoxBg.R, L.BoxBg.G, L.BoxBg.B); _box.ForeColor = L.Text;
        _box.Location = new Point(sr.X + 14, sr.Y + 4); _box.Width = sr.Width - 24;
    }

    void Row(Graphics g, Look L, ClipItem c, int i, Rectangle r, bool plain)
    {
        bool sel = i == _sel;
        using (var path = Round(r, 12))
        {
            using var b = new SolidBrush(sel ? L.CardSel : L.Card); g.FillPath(b, path);
            if (sel) { using var p = new Pen(Color.FromArgb(220, L.Glow), 1.4f); g.DrawPath(p, path); }
        }
        // number badge 1..9
        int n = i - _top + 1;
        var badge = new Rectangle(r.X + 10, r.Y + (r.Height - 24) / 2, 24, 24);
        if (n <= 9)
        {
            using var bb = new SolidBrush(Color.FromArgb(sel ? 255 : 150, L.Glow)); g.FillEllipse(bb, badge);
            TextRenderer.DrawText(g, n.ToString(), new Font("Segoe UI Semibold", 9), badge, plain ? Theme.Box : Color.FromArgb(18, 14, 30), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        // icon: the app it came from, or what it is
        var ic = IconFor(c);
        int x = r.X + 44;
        if (ic != null) g.DrawImage(ic, x, r.Y + (r.Height - 24) / 2, 24, 24);
        x += 32;
        int right = r.Right - 10;
        if (c.Kind == ClipKind.Image && ClipStore.Picture(c) is { } th)
        {
            int tw = Math.Min(80, th.Width * (r.Height - 10) / Math.Max(1, th.Height));
            g.DrawImage(th, right - tw, r.Y + 5, tw, r.Height - 10);
            right -= tw + 8;
        }
        if (c.Star) { TextRenderer.DrawText(g, "★", new Font("Segoe UI Symbol", 11), new Point(right - 18, r.Y + 6), L.Glow); right -= 22; }
        var title = c.Title;
        Highlight.Draw(g, title, new Font("Segoe UI", 10.5f), new Rectangle(x, r.Y + 7, right - x, 22), L.Text, _box.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        var meta = (c.Kind switch { ClipKind.Rich => "Formatted text", ClipKind.Image => "Picture", ClipKind.Files => "Files", _ => "Text" })
                   + (c.App != "" ? " · " + c.App : "") + " · " + Ago(c.At);
        if (c.Kind == ClipKind.Files && c.Files.Any(f => !File.Exists(f) && !Directory.Exists(f))) meta += " · moved or deleted";
        TextRenderer.DrawText(g, meta, new Font("Segoe UI", 8.5f), new Rectangle(x, r.Y + 31, right - x, 18), L.Dim, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    void Preview(Graphics g, Look L, Rectangle r, bool plain)
    {
        using (var path = Round(r, 14)) { using var b = new SolidBrush(Color.FromArgb(plain ? 255 : 120, plain ? Theme.Box : L.BoxBg)); g.FillPath(b, path); }
        if (ClipStore.Settings.Style == "Moon")
        {   // a big faint crescent watching over the preview
            var mr = new RectangleF(r.Right - 210, r.Bottom - 230, 190, 190);
            using var cres = new GraphicsPath(); cres.AddEllipse(mr);
            using var bite = new GraphicsPath(); bite.AddEllipse(mr.X + 48, mr.Y - 14, mr.Width, mr.Height);
            using var reg = new Region(cres); reg.Exclude(bite);
            using var mb = new SolidBrush(Color.FromArgb(26, L.Glow)); g.FillRegion(mb, reg);
            using var ring = new Pen(Color.FromArgb(22, L.Glow), 1f); g.DrawEllipse(ring, mr.X - 10, mr.Y - 10, mr.Width + 20, mr.Height + 20);
        }
        if (_sel < 0 || _sel >= _shown.Count) return;
        var c = _shown[_sel];
        var inner = Rectangle.Inflate(r, -14, -12);
        if (c.Kind == ClipKind.Image && ClipStore.Picture(c, true) is { } img)
        {
            double k = Math.Min(1.0, Math.Min((double)inner.Width / img.Width, (double)(inner.Height - 24) / img.Height));
            int w = (int)(img.Width * k), h = (int)(img.Height * k);
            g.DrawImage(img, inner.X + (inner.Width - w) / 2, inner.Y, w, h);
            TextRenderer.DrawText(g, $"{c.ImgW} × {c.ImgH}", Font, new Rectangle(inner.X, inner.Bottom - 20, inner.Width, 20), L.Dim, TextFormatFlags.HorizontalCenter);
            return;
        }
        var text = c.Kind == ClipKind.Files ? string.Join("\n", c.Files) : c.Text ?? "";
        if (text.Length > 4000) text = text[..4000] + "…";
        TextRenderer.DrawText(g, text, new Font("Cascadia Mono", 9.5f), inner, L.Text, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.TextBoxControl);
        var info = $"{(c.Kind == ClipKind.Files ? c.Files.Count + " item(s)" : text.Length + " characters")} · copied {c.First:g}" + (c.From != "" ? " · from " + c.From : "");
        TextRenderer.DrawText(g, info, new Font("Segoe UI", 8), new Rectangle(r.X, r.Bottom - 22, r.Width, 18), L.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
    }

    // ---------- moon ----------
    /// <summary>0 = new moon, 0.5 = full.</summary>
    public static double MoonPhase(DateTime when)
    {
        var known = new DateTime(2000, 1, 6, 18, 14, 0, DateTimeKind.Utc);   // a new moon
        double days = (when.ToUniversalTime() - known).TotalDays;
        double p = days / 29.530588853 % 1.0;
        return p < 0 ? p + 1 : p;
    }

    public static string MoonName(double p) => p switch
    {
        < 0.03 or > 0.97 => "New moon",
        < 0.22 => "Waxing crescent",
        < 0.28 => "First quarter",
        < 0.47 => "Waxing gibbous",
        < 0.53 => "Full moon",
        < 0.72 => "Waning gibbous",
        < 0.78 => "Last quarter",
        _ => "Waning crescent"
    };

    static void MoonDisc(Graphics g, RectangleF r, double p, Look L, int alpha = 235)
    {
        using (var dark = new SolidBrush(Color.FromArgb(Math.Min(70, alpha / 3), L.Star))) g.FillEllipse(dark, r);
        using var lit = new SolidBrush(Color.FromArgb(alpha, Theme.Mix(L.Glow, Color.White, 0.5)));
        // lit part = the sunlit half (right while waxing, left while waning),
        // minus the shadow ellipse while it's a crescent, plus that ellipse once it's past half (gibbous)
        bool waxing = p < 0.5;
        double f = Math.Cos(p * 2 * Math.PI);   // 1 = new, 0 = half, -1 = full
        float ew = (float)(Math.Abs(f) * r.Width);
        using var half = new GraphicsPath();
        half.AddPie(r.X, r.Y, r.Width, r.Height, waxing ? -90 : 90, 180);
        using var ellPath = new GraphicsPath();
        ellPath.AddEllipse(r.X + (r.Width - ew) / 2, r.Y, Math.Max(0.1f, ew), r.Height);
        using var litRegion = new Region(half);
        if (f > 0) litRegion.Exclude(ellPath); else litRegion.Union(ellPath);
        g.FillRegion(lit, litRegion);
        using var halo = new Pen(Color.FromArgb(90, L.Glow), 2f); g.DrawEllipse(halo, r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4);
    }

    // ---------- helpers ----------
    static GraphicsPath Round(Rectangle r, int rad)
    {
        var p = new GraphicsPath(); int d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalSeconds < 60) return "just now";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalHours < 24) return $"{(int)d.TotalHours} h ago";
        if (d.TotalDays < 2) return "yesterday";
        if (d.TotalDays < 7) return $"{(int)d.TotalDays} days ago";
        return t.ToString("MMM d, yyyy");
    }

    readonly Dictionary<string, Bitmap> _icons = new();
    Bitmap IconFor(ClipItem c)
    {
        string key = ClipStore.Settings.AppIcons && c.AppPath != "" && File.Exists(c.AppPath) ? c.AppPath
                   : c.Kind == ClipKind.Files && c.Files.Count > 0 ? c.Files[0] : "@" + c.Kind;
        if (_icons.TryGetValue(key, out var b)) return b;
        b = key switch
        {
            "@Text" => Icons.FromLocation(@"%SystemRoot%\System32\imageres.dll,-102", 32),
            "@Rich" => Icons.FromLocation(@"%SystemRoot%\System32\imageres.dll,-102", 32),
            "@Image" => Icons.FromLocation(@"%SystemRoot%\System32\imageres.dll,-70", 32),
            "@Files" => Icons.FromLocation(@"%SystemRoot%\System32\imageres.dll,-3", 32),
            _ => Icons.Shell32(key)
        };
        _icons[key] = b;
        return b;
    }

    public void Refill()
    {
        var q = _box.Text.Trim();
        IEnumerable<ClipItem> src = ClipStore.Items;
        src = _filter switch
        {
            "Starred" => src.Where(c => c.Star),
            "Text" => src.Where(c => c.Kind is ClipKind.Text or ClipKind.Rich),
            "Pictures" => src.Where(c => c.Kind == ClipKind.Image),
            "Files" => src.Where(c => c.Kind == ClipKind.Files),
            _ => src
        };
        if (q != "") src = src.Where(c => Match.Hit(q, c.SearchText, c.App, false));
        _shown = src.Take(2000).ToList();
        _sel = Math.Clamp(_sel, 0, Math.Max(0, _shown.Count - 1));
        Invalidate();
    }

    int? RowAt(Point p)
    {
        int y0 = HeadH + 14;
        if (p.X < 18 || p.X > ListW - 6 || p.Y < y0) return null;
        int i = _top + (p.Y - y0) / RowH;
        return i < _shown.Count ? i : null;
    }

    void Ensure() { if (_sel < _top) _top = _sel; if (_sel >= _top + Rows) _top = _sel - Rows + 1; Invalidate(); }

    bool _menuOpen;
    void OnClick(object s, MouseEventArgs e)
    {
        // filter chips
        if (e.Y is >= 96 and <= 118)
        {
            int cx = 56;
            foreach (var f in Filters)
            {
                int w = TextRenderer.MeasureText(f, Font).Width + 16;
                if (e.X >= cx && e.X <= cx + w) { _filter = f; _sel = 0; _top = 0; Refill(); return; }
                cx += w + 6;
            }
        }
        if (RowAt(e.Location) is not int i) return;
        _sel = i; Invalidate();
        if (e.Button != MouseButtons.Right) return;
        var c = _shown[i];
        var m = new ContextMenuStrip();
        m.Items.Add("Paste", null, async (o, a) => await Go(false));
        if (c.Kind != ClipKind.Image) m.Items.Add("Paste as plain text", null, async (o, a) => await Go(true));
        m.Items.Add("Copy only (don't paste)", null, (o, a) => { ClipWatcher.Put(c, false); Hide(); });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(c.Star ? "Unstar" : "Star (keep forever)", null, (o, a) => ToggleStar(c));
        if (c.Kind is ClipKind.Text or ClipKind.Rich) m.Items.Add("Edit text…", null, (o, a) => Edit(c));
        if (c.Kind == ClipKind.Files && c.Files.FirstOrDefault(f => File.Exists(f) || Directory.Exists(f)) is { } first)
            m.Items.Add("Show in folder", null, (o, a) => { Hide(); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{first}\"") { UseShellExecute = true }); });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Delete", null, (o, a) => DeleteSel());
        Theme.Menu(m);
        _menuOpen = true;
        m.Closed += (o, a) => { _menuOpen = false; Activate(); };
        m.Show(this, e.Location);
    }

    void OnKeys(object s, KeyEventArgs e)
    {
        void Done() => e.Handled = e.SuppressKeyPress = true;
        if (e.KeyCode == Keys.Escape) { Hide(); Done(); }
        else if (e.KeyCode == Keys.Enter) { _ = Go(e.Shift); Done(); }
        else if (e.KeyCode is Keys.Down or Keys.Up && _shown.Count > 0) { _sel = (_sel + (e.KeyCode == Keys.Down ? 1 : -1) + _shown.Count) % _shown.Count; Ensure(); Done(); }
        else if (e.KeyCode is Keys.PageDown or Keys.PageUp && _shown.Count > 0) { _sel = Math.Clamp(_sel + (e.KeyCode == Keys.PageDown ? Rows : -Rows), 0, _shown.Count - 1); Ensure(); Done(); }
        else if (e.Control && e.KeyCode is >= Keys.D1 and <= Keys.D9) { int i = _top + (e.KeyCode - Keys.D1); if (i < _shown.Count) { _sel = i; _ = Go(e.Shift); } Done(); }
        else if (e.Control && e.KeyCode == Keys.S && _sel < _shown.Count) { ToggleStar(_shown[_sel]); Done(); }
        else if (e.Control && e.KeyCode == Keys.E && _sel < _shown.Count) { Edit(_shown[_sel]); Done(); }
        else if (e.Control && e.KeyCode == Keys.P) { _pinned = !_pinned; Invalidate(); Done(); }
        else if (e.Control && e.KeyCode == Keys.C && _box.SelectionLength == 0 && _sel < _shown.Count) { ClipWatcher.Put(_shown[_sel], false); if (!_pinned) Hide(); Done(); }
        else if (e.KeyCode == Keys.Delete && _box.SelectionLength == 0 && _box.Text.Length == _box.SelectionStart) { DeleteSel(); Done(); }
        else if (e.KeyCode == Keys.Tab) { int k = Array.IndexOf(Filters, _filter); _filter = Filters[(k + (e.Shift ? Filters.Length - 1 : 1)) % Filters.Length]; _sel = 0; _top = 0; Refill(); Done(); }
    }

    async Task Go(bool plain)
    {
        if (_sel < 0 || _sel >= _shown.Count) return;
        var c = _shown[_sel];
        if (!_pinned) Hide();
        try { await ClipWatcher.Paste(c, _target, plain); } catch (Exception ex) { Tray.Tip("LaunchPad", "Couldn't paste: " + ex.Message, true); }
        Refill();
    }

    void ToggleStar(ClipItem c) { c.Star = !c.Star; ClipStore.Sort(); ClipStore.SaveSoon(); Refill(); }

    void DeleteSel()
    {
        if (_sel < 0 || _sel >= _shown.Count) return;
        var c = _shown[_sel];
        if (c.Star && MessageBox.Show(this, "This clip is starred. Delete it anyway?", "LaunchPad", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        ClipStore.Delete(new[] { c }); Refill();
    }

    void Edit(ClipItem c)
    {
        if (c.Kind is not (ClipKind.Text or ClipKind.Rich)) return;
        _menuOpen = true;
        using var d = new ClipEditDialog(c);
        if (d.ShowDialog(this) == DialogResult.OK) { ClipStore.SaveSoon(); Refill(); }
        _menuOpen = false; Activate();
    }
}

/// <summary>Change a saved clip's text (formatting is dropped when you edit).</summary>
class ClipEditDialog : ThemedDialog
{
    readonly ClipItem _c;
    readonly TextBox _text = new() { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, AcceptsTab = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Cascadia Mono", 10) };
    public ClipEditDialog(ClipItem c) : base("Edit clip", 700, 460)
    {
        _c = c; TopMost = true;
        var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        pad.Controls.Add(_text); Controls.Add(pad); pad.BringToFront();
        _text.Text = (c.Text ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
    }
    protected override bool Check()
    {
        var t = _text.Text;
        if (t == _c.Text) return true;
        _c.Text = t;
        if (_c.HasRtf || _c.HasHtml)
        {
            foreach (var ext in new[] { ".rtf", ".html" }) try { File.Delete(_c.DataPath(ext)); } catch { }
            _c.HasRtf = _c.HasHtml = false; _c.Kind = ClipKind.Text;
        }
        _c.Hash = ClipStore.HashOf(ClipKind.Text, t, null, null);
        return true;
    }
}
