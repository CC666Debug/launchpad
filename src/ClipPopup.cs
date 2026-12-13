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
    public static void Restyle() { if (_form is { IsDisposed: false }) { if (ClipStore.Settings.Style == "Plain" || !_form.Visible) _form._twinkle.Stop(); else _form._twinkle.Start(); _form.Invalidate(); } }
    public static HotkeyStore Store;      // for snippets
    public static Action SaveStore;       // save settings / snippets

    readonly TextBox _box = new() { BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 14) };
    readonly System.Windows.Forms.Timer _twinkle = new() { Interval = 90 };
    List<ClipItem> _shown = new();
    int _sel, _top, _anchor;
    readonly List<string> _picked = new();   // Ids of clips picked with Ctrl/Shift+click or Ctrl+A, in the order picked
    IntPtr _target;
    bool _wasActive, _pinned;
    string _filter = "All";
    static readonly string[] Filters = { "All", "Starred", "Text", "Pictures", "Files", "Snippets" };
    Rectangle ThemeBtn => new(W - 236, 57, 32, 32);   // sun / moon: tap = light/dark, hold = Theme window
    Rectangle LookBtn => new(W - 198, 57, 32, 32);    // ✦: Cosmos → Moon → Plain
    Rectangle PinBtn => new(W - 160, 57, 32, 32);     // pin: stays open and on top
    Rectangle MoonBtn => new(W - 66, 16, 40, 40);     // tonight's moon (just a picture)
    bool _dragging;
    readonly System.Windows.Forms.Timer _hold = new() { Interval = 500 };
    bool _held;
    ThemeDialog _themeDlg;
    readonly (float x, float y, float r, float phase)[] _stars;
    float _t;

    // size follows the window (drag any edge or corner); the list gets ~60%, the preview the rest
    int W => ClientSize.Width;
    int H => ClientSize.Height;
    int ListW => Math.Clamp((int)(W * 0.6), 360, Math.Max(360, W - 240));
    const int HeadH = 112, RowH = 62, FootH = 34, BaseW = 860, BaseH = 600, Grip = 8;

    public ClipPopup()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; KeyPreview = true;
        StartPosition = FormStartPosition.Manual; Text = "LaunchPad Clipboard";
        MinimumSize = new Size(640, 420);
        var ss = ClipStore.Settings; Size = new Size(ss.PopW >= 640 ? ss.PopW : BaseW, ss.PopH >= 420 ? ss.PopH : BaseH);
        Font = new Font("Segoe UI", 10); DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        _box.Location = new Point(56, 62); _box.Size = new Size(BaseW - 300, 30);
        _box.PlaceholderText = "Search your clipboard…";
        Controls.Add(_box);
        var rnd = new Random(1313);   // same sky every time
        _stars = Enumerable.Range(0, 140).Select(_ => ((float)rnd.NextDouble() * BaseW, (float)rnd.NextDouble() * BaseH, (float)(rnd.NextDouble() * 1.6 + 0.4), (float)(rnd.NextDouble() * 6.28))).ToArray();
        _box.TextChanged += (s, e) => { _sel = 0; _top = 0; Refill(); };
        KeyDown += OnKeys;
        MouseWheel += (s, e) => { _top = Math.Clamp(_top - Math.Sign(e.Delta) * 2, 0, Math.Max(0, _shown.Count - Rows)); Invalidate(); };
        MouseClick += OnClick;
        MouseDoubleClick += (s, e) => { if ((ModifierKeys & (Keys.Control | Keys.Shift)) == 0 && e.Button == MouseButtons.Left && RowAt(e.Location) is int i && i >= 0) { _picked.Clear(); _sel = i; _ = Go(false); } };
        Activated += (s, e) => _wasActive = true;
        Deactivate += (s, e) => { if (_wasActive && !_pinned && !_menuOpen) Hide(); };
        VisibleChanged += (s, e) => { if (Visible && ClipStore.Settings.Style != "Plain") _twinkle.Start(); else _twinkle.Stop(); };   // only animates while you can see it
        _twinkle.Tick += (s, e) => { _t += 0.09f; Invalidate(new Rectangle(0, 0, W, HeadH)); };
        HandleCreated += (s, e) => { int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4); };
        Theme.Changed += () => { if (!IsDisposed) { _icons.Clear(); Invalidate(); } };

        // drag the top bar to move it; tap/hold the sun/moon like LaunchPad's own; ✦ switches the look
        MouseDown += (s, e) =>
        {
            if (e.Button == MouseButtons.Right && ThemeBtn.Contains(e.Location)) { OpenThemes(); return; }
            if (e.Button != MouseButtons.Left) return;
            if (ThemeBtn.Contains(e.Location)) { _held = false; _hold.Start(); return; }
            if (LookBtn.Contains(e.Location)) { NextLook(); return; }
            if (PinBtn.Contains(e.Location)) { _pinned = !_pinned; Invalidate(); return; }
            if (e.Y < 54 || (e.Y < 92 && e.X > PinBtn.Right))
            {
                _dragging = true;
                ReleaseCapture(); Native.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);   // WM_NCLBUTTONDOWN on the caption: Windows moves it
                _dragging = false;
                ClipStore.Settings.PopX = Left; ClipStore.Settings.PopY = Top;   // next time it opens here (when you're not typing in a box)
                SaveStore?.Invoke();
            }
        };
        MouseUp += (s, e) =>
        {
            if (!_hold.Enabled) return;
            _hold.Stop();
            if (!_held && ThemeBtn.Contains(e.Location)) Theme.Toggle();
        };
        _hold.Tick += (s, e) => { _hold.Stop(); _held = true; OpenThemes(); };
        MouseMove += (s, e) => Cursor = ThemeBtn.Contains(e.Location) || LookBtn.Contains(e.Location) || PinBtn.Contains(e.Location) ? Cursors.Hand : e.Y < 54 ? Cursors.SizeAll : Cursors.Default;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();

    void NextLook()
    {
        var s = ClipStore.Settings;
        s.Style = s.Style switch { "Cosmos" => "Moon", "Moon" => "Plain", _ => "Cosmos" };
        SaveStore?.Invoke();
        if (s.Style == "Plain") _twinkle.Stop(); else _twinkle.Start();
        Invalidate();
    }

    internal bool ThemesOpen => _themeDlg is { IsDisposed: false, Visible: true };   // --clipshot test
    internal Point ThemeBtnCenter => new(ThemeBtn.X + ThemeBtn.Width / 2, ThemeBtn.Y + ThemeBtn.Height / 2);

    void OpenThemes()
    {
        if (_themeDlg is { IsDisposed: false }) { _themeDlg.Activate(); return; }
        _menuOpen = true;
        _themeDlg = new ThemeDialog { StartPosition = FormStartPosition.Manual, TopMost = true };
        var area = Screen.FromControl(this).WorkingArea;
        _themeDlg.Location = new Point(Math.Clamp(Right - _themeDlg.Width, area.Left, area.Right - _themeDlg.Width), Math.Clamp(Top + 96, area.Top, area.Bottom - _themeDlg.Height));
        _themeDlg.FormClosed += (s, e) => { _menuOpen = false; if (Visible) { Activate(); _box.Focus(); } };
        _themeDlg.Show(this);
    }

    // drag any edge or corner to resize (it has no normal frame)
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x84 || (int)m.Result != 1) return;   // WM_NCHITTEST, only where it said "inside"
        var p = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
        bool l = p.X < Grip, r = p.X >= Width - Grip, t = p.Y < Grip, b = p.Y >= Height - Grip;
        m.Result = (IntPtr)(t && l ? 13 : t && r ? 14 : b && l ? 16 : b && r ? 17 : l ? 10 : r ? 11 : t ? 12 : b ? 15 : 1);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); if (IsHandleCreated) { _top = Math.Clamp(_top, 0, Math.Max(0, _shown.Count - Rows)); Invalidate(); } }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        var s = ClipStore.Settings;
        if (s.PopW == Width && s.PopH == Height) return;
        s.PopW = Width; s.PopH = Height; SaveStore?.Invoke();   // opens this size next time
    }

    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; } }   // no Alt+Tab entry

    int Rows => (H - HeadH - FootH - 8) / RowH;

    public void Popup()
    {
        _wasActive = false;
        _target = Native.GetForegroundWindow();
        Location = Where();
        _box.Text = ""; _sel = 0; _top = 0; _anchor = 0; _filter = "All"; _picked.Clear();
        Refill();
        Show(); Activate(); Native.SetForegroundWindow(Handle);
        _box.Focus();
    }

    /// <summary>Under the typing cursor if you're in a text box; else where you last dragged it; else the middle of the screen.</summary>
    Point Where()
    {
        var s = ClipStore.Settings;
        if (s.AtCaret && Caret() is Rectangle c)
        {
            var area = Screen.FromPoint(c.Location).WorkingArea;
            int x = Math.Clamp(c.Left - 60, area.Left, area.Right - Width);
            int y = c.Bottom + 8;
            if (y + Height > area.Bottom) y = c.Top - Height - 8;   // no room below: above it
            return new Point(x, Math.Clamp(y, area.Top, area.Bottom - Height));
        }
        if (s.PopX != int.MinValue)
        {
            var p = new Point(s.PopX, s.PopY);
            if (Screen.AllScreens.Any(sc => sc.WorkingArea.Contains(new Point(p.X + 60, p.Y + 20)))) return p;
        }
        var scr = Screen.FromPoint(Cursor.Position).WorkingArea;
        return new Point(scr.Left + (scr.Width - Width) / 2, scr.Top + Math.Max(0, (scr.Height - Height) / 3));
    }

    /// <summary>Where the blinking text cursor is, in screen spots (programs that draw their own, like browsers, don't say).</summary>
    internal static Rectangle? Caret()
    {
        try
        {
            var fg = Native.GetForegroundWindow();
            uint tid = Native.GetWindowThreadProcessId(fg, out _);
            var gi = new GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<GUITHREADINFO>() };
            if (!GetGUIThreadInfo(tid, ref gi)) return null;
            if (gi.hwndCaret != IntPtr.Zero && gi.rcCaret.Bottom > gi.rcCaret.Top)
            {
                var tl = new Point(gi.rcCaret.Left, gi.rcCaret.Top); var br = new Point(gi.rcCaret.Right, gi.rcCaret.Bottom);
                ClientToScreen(gi.hwndCaret, ref tl); ClientToScreen(gi.hwndCaret, ref br);
                return Rectangle.FromLTRB(tl.X, tl.Y, Math.Max(br.X, tl.X + 1), br.Y);
            }
            // no caret reported, but a plain text box has the focus: go under the box
            if (gi.hwndFocus != IntPtr.Zero)
            {
                var cls = new System.Text.StringBuilder(64); GetClassName(gi.hwndFocus, cls, 64);
                var name = cls.ToString();
                if (name.Contains("Edit", StringComparison.OrdinalIgnoreCase) || name.Contains("TextBox", StringComparison.OrdinalIgnoreCase))
                {
                    Native.GetWindowRect(gi.hwndFocus, out var r);
                    return Rectangle.FromLTRB(r.Left + 60, r.Top, r.Left + 61, Math.Min(r.Bottom, r.Top + 40));
                }
            }
        }
        catch { }
        return null;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct GUITHREADINFO { public int cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public Native.RECT rcCaret; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint tid, ref GUITHREADINFO gi);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref Point p);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);

    // ---------- look ----------
    record Look(Color Top, Color Bottom, Color Card, Color CardSel, Color Text, Color Dim, Color Glow, Color Line, Color Star, Color BoxBg);

    /// <summary>Colors come from LaunchPad's theme (color, light/dark, accent), so the Theme window changes the pop-up too.</summary>
    Look Colors()
    {
        var a = Theme.Accent; var box = Theme.Box; var back = Theme.Back;
        bool dark = Theme.Dark;
        var night = Color.FromArgb(8, 8, 18);
        var silver = Color.FromArgb(214, 210, 238);
        switch (ClipStore.Settings.Style)
        {
            case "Plain":
                return new Look(box, back, back, Theme.Mix(a, box, 0.40), Theme.Fore, Theme.Dim, a, Theme.Border, Theme.Dim, back);
            case "Moon":
                return dark
                    ? new Look(Theme.Mix(box, night, 0.25), Theme.Mix(Theme.Mix(a, silver, 0.35), Theme.Mix(box, night, 0.45), 0.22), Color.FromArgb(150, Theme.Mix(back, night, 0.35)), Color.FromArgb(215, Theme.Mix(Theme.Mix(a, silver, 0.45), back, 0.55)),
                               Theme.Fore, Theme.Dim, Theme.Mix(a, silver, 0.45), Color.FromArgb(110, silver), silver, Theme.Mix(box, night, 0.45))
                    : new Look(Theme.Mix(silver, box, 0.25), Theme.Mix(Theme.Mix(a, silver, 0.30), box, 0.30), Color.FromArgb(200, box), Color.FromArgb(230, Theme.Mix(a, box, 0.30)),
                               Theme.Fore, Theme.Dim, Theme.Mix(a, Color.FromArgb(60, 50, 110), 0.55), Color.FromArgb(110, a), Theme.Mix(a, Color.FromArgb(60, 50, 110), 0.40), box);
            default:   // Cosmos
                return dark
                    ? new Look(Theme.Mix(box, night, 0.35), Theme.Mix(a, Theme.Mix(box, night, 0.55), 0.20), Color.FromArgb(150, Theme.Mix(back, night, 0.40)), Color.FromArgb(215, Theme.Mix(a, back, 0.55)),
                               Theme.Fore, Theme.Dim, Theme.Mix(a, Color.White, 0.70), Color.FromArgb(110, a), Color.White, Theme.Mix(box, night, 0.50))
                    : new Look(box, Theme.Mix(a, box, 0.22), Color.FromArgb(200, box), Color.FromArgb(230, Theme.Mix(a, box, 0.35)),
                               Theme.Fore, Theme.Dim, a, Color.FromArgb(110, a), Theme.Mix(a, Theme.Fore, 0.45), box);
        }
    }

    /// <summary>Readable text on top of the glow color (chips, number badges).</summary>
    static Color OnGlow(Look L) => L.Glow.GetBrightness() > 0.55 ? Color.FromArgb(20, 16, 34) : Color.White;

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
                using (var b = new SolidBrush(on ? Color.FromArgb(plain ? 255 : 200, L.Glow) : Color.FromArgb(plain ? 255 : 90, plain ? Theme.Btn : L.Card)))
                    g.FillPath(b, path);
            }
            TextRenderer.DrawText(g, f, Font, r, on ? OnGlow(L) : L.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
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
        var hint = _picked.Count > 1 ? $"{_picked.Count} picked  ·  Enter paste them all  ·  Shift+Enter plain text  ·  Del delete them  ·  Esc unpick"
                 : W >= 900 ? "Enter paste  ·  Shift+Enter plain text  ·  Ctrl+1–9  ·  Ctrl/Shift+click pick many  ·  Ctrl+S star  ·  Ctrl+N snippet  ·  Del  ·  Tab filter  ·  Ctrl+P pin"
                 : "Enter paste  ·  Shift+Enter plain  ·  Ctrl+1–9  ·  Ctrl+click pick many  ·  Tab filter";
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
        float kx = (float)W / BaseW, ky = (float)H / BaseH;
        foreach (var (x0, y0s, r, ph) in _stars)
        {
            float x = x0 * kx, y = y0s * ky;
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
        if (ClipStore.Settings.Style == "Moon" && W >= 800)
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
        MoonDisc(g, MoonBtn, ph, L);
        TextRenderer.DrawText(g, $"{MoonLit(ph)}%", new Font("Segoe UI Light", 13), new Rectangle(MoonBtn.X - 70, MoonBtn.Y, 64, MoonBtn.Height), L.Glow, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);   // how much is lit
        TextRenderer.DrawText(g, MoonName(ph), new Font("Segoe UI", 8.5f), new Rectangle(W - 200, 58, 180, 18), L.Dim, TextFormatFlags.Right);

        // search field
        var sr = new Rectangle(40, 56, Math.Max(200, ThemeBtn.Left - 50), 34);
        using (var path = Round(sr, 10))
        {
            using var b = new SolidBrush(Color.FromArgb(plain ? 255 : 200, L.BoxBg)); g.FillPath(b, path);
            using var p = new Pen(Color.FromArgb(_box.Focused ? 200 : 90, L.Glow)); g.DrawPath(p, path);
        }
        _box.BackColor = plain ? L.BoxBg : Color.FromArgb(L.BoxBg.R, L.BoxBg.G, L.BoxBg.B); _box.ForeColor = L.Text;
        _box.Location = new Point(sr.X + 14, sr.Y + 4); _box.Width = sr.Width - 24;

        // sun/moon (theme) and ✦ (look) buttons
        foreach (var (rect, glyph, on) in new[] { (ThemeBtn, "", false), (LookBtn, "✦", false), (PinBtn, "📌", _pinned) })
        {
            using (var b = new SolidBrush(on ? Color.FromArgb(230, L.Glow) : Color.FromArgb(plain ? 255 : 150, plain ? Theme.Btn : L.BoxBg))) g.FillEllipse(b, rect);
            using (var p = new Pen(Color.FromArgb(on ? 255 : 150, L.Glow), on ? 2f : 1f)) g.DrawEllipse(p, rect);
            if (glyph == "") { Theme.DrawSunMoon(g, rect, on ? OnGlow(L) : L.Glow); continue; }   // one button: sun in dark, moon in light
            TextRenderer.DrawText(g, glyph, new Font(glyph == "📌" ? "Segoe UI Emoji" : "Segoe UI Symbol", glyph == "📌" ? 11 : 12), rect, on ? OnGlow(L) : L.Glow, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    void Row(Graphics g, Look L, ClipItem c, int i, Rectangle r, bool plain)
    {
        bool picked = _picked.Contains(c.Id);
        bool sel = i == _sel || picked;
        using (var path = Round(r, 12))
        {
            using var b = new SolidBrush(sel ? L.CardSel : L.Card); g.FillPath(b, path);
            if (sel) { using var p = new Pen(Color.FromArgb(220, L.Glow), i == _sel ? 1.4f : 1f); g.DrawPath(p, path); }
        }
        if (picked)   // a glowing bar on the left edge + its place in the paste order
        {
            using (var bar = new SolidBrush(L.Glow)) g.FillRectangle(bar, r.X + 2, r.Y + 10, 4, r.Height - 20);
            if (_picked.Count > 1)
                TextRenderer.DrawText(g, (_picked.IndexOf(c.Id) + 1).ToString(), new Font("Segoe UI Semibold", 7.5f), new Rectangle(r.X + 8, r.Bottom - 16, 30, 14), L.Glow, TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        }
        // number badge 1..9
        int n = i - _top + 1;
        var badge = new Rectangle(r.X + 10, r.Y + (r.Height - 24) / 2, 24, 24);
        if (n <= 9)
        {
            using var bb = new SolidBrush(Color.FromArgb(sel ? 255 : 150, L.Glow)); g.FillEllipse(bb, badge);
            TextRenderer.DrawText(g, n.ToString(), new Font("Segoe UI Semibold", 9), badge, OnGlow(L), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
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
        var title = IsSnip(c) ? (c.Hash != "" ? c.Hash : c.App) : c.Title;
        Highlight.Draw(g, title, new Font("Segoe UI", 10.5f), new Rectangle(x, r.Y + 7, right - x, 22), L.Text, _box.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        var meta = (c.Kind switch { ClipKind.Rich => "Formatted text", ClipKind.Image => "Picture", ClipKind.Files => "Files", _ => "Text" })
                   + (c.App != "" ? " · " + c.App : "") + " · " + Ago(c.At);
        if (c.Kind == ClipKind.Files && c.Files.Any(f => !File.Exists(f) && !Directory.Exists(f))) meta += " · moved or deleted";
        if (IsSnip(c)) meta = "Snippet · " + c.App + " · " + ClipItem.OneLine(c.Text);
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
        var info = IsSnip(c) ? $"Snippet · type {c.App} anywhere · Ctrl+E edits it" : $"{(c.Kind == ClipKind.Files ? c.Files.Count + " item(s)" : text.Length + " characters")} · copied {c.First:g}" + (c.From != "" ? " · from " + c.From : "");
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

    /// <summary>How much of the moon is lit, 0-100.</summary>
    public static int MoonLit(double p) => (int)Math.Round((1 - Math.Cos(2 * Math.PI * p)) / 2 * 100);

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
        using (var dark = new SolidBrush(Theme.Dark || ClipStore.Settings.Style == "Plain" ? Color.FromArgb(Math.Min(70, alpha / 3), L.Star) : Color.FromArgb(Math.Min(150, alpha * 2 / 3), Theme.Mix(L.Glow, Theme.Fore, 0.55)))) g.FillEllipse(dark, r);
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
        if (_filter == "Snippets")   // your snippets, shown like clips (Enter types/pastes them)
            src = (Store?.Snippets ?? new()).Where(sn => sn.Text != "").Select(sn => new ClipItem
            {
                Id = "snip:" + sn.Id, Kind = ClipKind.Text, Text = sn.Text, App = sn.Abbrev, From = "Snippet",
                AppPath = "", At = DateTime.MinValue, First = DateTime.MinValue, Hash = sn.Name   // Name kept here for the title
            });
        else src = _filter switch
        {
            "Starred" => src.Where(c => c.Star),
            "Text" => src.Where(c => c.Kind is ClipKind.Text or ClipKind.Rich),
            "Pictures" => src.Where(c => c.Kind == ClipKind.Image),
            "Files" => src.Where(c => c.Kind == ClipKind.Files),
            _ => src
        };
        if (q != "") src = src.Where(c => Match.Hit(q, c.SearchText, c.App + " " + (c.From == "Snippet" ? c.Hash : ""), false));
        _shown = src.Take(2000).ToList();
        _picked.RemoveAll(id => !_shown.Any(c => c.Id == id));   // picks hidden by a search or filter are let go
        _sel = Math.Clamp(_sel, 0, Math.Max(0, _shown.Count - 1));
        _anchor = Math.Clamp(_anchor, 0, Math.Max(0, _shown.Count - 1));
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
        var c = _shown[i];
        if (e.Button == MouseButtons.Left)
        {
            var mods = ModifierKeys;
            if ((mods & Keys.Shift) != 0)
            {   // Shift+click: everything from the last clicked row to this one
                if ((mods & Keys.Control) == 0) _picked.Clear();
                int step = i >= _anchor ? 1 : -1;
                for (int k = _anchor; k != i + step; k += step) if (!_picked.Contains(_shown[k].Id)) _picked.Add(_shown[k].Id);
                _sel = i;
            }
            else if ((mods & Keys.Control) != 0)
            {   // Ctrl+click: add or take away one (the row you were on counts as picked)
                if (_picked.Count == 0 && _sel != i && _sel < _shown.Count) _picked.Add(_shown[_sel].Id);
                if (!_picked.Remove(c.Id)) _picked.Add(c.Id);
                _sel = _anchor = i;
            }
            else { _picked.Clear(); _sel = _anchor = i; }
            Invalidate();
            return;
        }
        if (e.Button != MouseButtons.Right) return;
        if (_picked.Count > 1 && _picked.Contains(c.Id)) { ManyMenu(e.Location); return; }
        _picked.Clear(); _sel = _anchor = i; Invalidate();
        var m = new ContextMenuStrip();
        m.Items.Add("Paste", null, async (o, a) => await Go(false));
        if (c.Kind != ClipKind.Image) m.Items.Add("Paste as plain text", null, async (o, a) => await Go(true));
        m.Items.Add("Copy only (don't paste)", null, (o, a) => { ClipWatcher.Put(c, false); Hide(); });
        m.Items.Add(new ToolStripSeparator());
        if (IsSnip(c)) m.Items.Add("Edit snippet…", null, (o, a) => Edit(c));
        else
        {
            m.Items.Add(c.Star ? "Unstar" : "Star (keep forever)", null, (o, a) => ToggleStar(c));
            if (c.Kind is ClipKind.Text or ClipKind.Rich) m.Items.Add("Edit text…", null, (o, a) => Edit(c));
            if (c.Kind is ClipKind.Text or ClipKind.Rich) m.Items.Add("Make a snippet from it…  (Ctrl+N)", null, (o, a) => MakeSnippet(c));
        }
        if (c.Kind == ClipKind.Files && c.Files.FirstOrDefault(f => File.Exists(f) || Directory.Exists(f)) is { } first)
            m.Items.Add("Show in folder", null, (o, a) => { Hide(); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{first}\"") { UseShellExecute = true }); });
        if (!IsSnip(c)) { m.Items.Add(new ToolStripSeparator()); m.Items.Add("Delete", null, (o, a) => DeleteSel()); }
        Theme.Menu(m);
        _menuOpen = true;
        m.Closed += (o, a) => { _menuOpen = false; Activate(); };
        m.Show(this, e.Location);
    }

    void OnKeys(object s, KeyEventArgs e)
    {
        void Done() => e.Handled = e.SuppressKeyPress = true;
        if (e.KeyCode == Keys.Escape) { if (_picked.Count > 0) { _picked.Clear(); Invalidate(); } else Hide(); Done(); }
        else if (e.KeyCode == Keys.Enter) { _ = _picked.Count > 1 ? GoMany(e.Shift) : Go(e.Shift); Done(); }
        else if (e.Control && e.KeyCode == Keys.A && _shown.Count > 0) { _picked.Clear(); _picked.AddRange(_shown.Select(c => c.Id)); Invalidate(); Done(); }
        else if (e.KeyCode is Keys.Down or Keys.Up && _shown.Count > 0) { _sel = (_sel + (e.KeyCode == Keys.Down ? 1 : -1) + _shown.Count) % _shown.Count; Ensure(); Done(); }
        else if (e.KeyCode is Keys.PageDown or Keys.PageUp && _shown.Count > 0) { _sel = Math.Clamp(_sel + (e.KeyCode == Keys.PageDown ? Rows : -Rows), 0, _shown.Count - 1); Ensure(); Done(); }
        else if (e.Control && e.KeyCode is >= Keys.D1 and <= Keys.D9) { int i = _top + (e.KeyCode - Keys.D1); if (i < _shown.Count) { _picked.Clear(); _sel = i; _ = Go(e.Shift); } Done(); }
        else if (e.Control && e.KeyCode == Keys.S && _sel < _shown.Count) { ToggleStar(_shown[_sel]); Done(); }
        else if (e.Control && e.KeyCode == Keys.E && _sel < _shown.Count) { Edit(_shown[_sel]); Done(); }
        else if (e.Control && e.KeyCode == Keys.P) { _pinned = !_pinned; Invalidate(); Done(); }
        else if (e.Control && e.KeyCode == Keys.N && _sel < _shown.Count) { MakeSnippet(_shown[_sel]); Done(); }
        else if (e.Control && e.KeyCode == Keys.C && _box.SelectionLength == 0 && _sel < _shown.Count)
        {
            if (_picked.Count > 1 && Joined(Picked(), false) is { } j) ClipWatcher.Put(j, false); else ClipWatcher.Put(_shown[_sel], false);
            if (!_pinned) Hide(); Done();
        }
        else if (e.KeyCode == Keys.Delete && _box.SelectionLength == 0 && _box.Text.Length == _box.SelectionStart) { if (_picked.Count > 1) DeleteMany(); else DeleteSel(); Done(); }
        else if (e.KeyCode == Keys.Tab) { int k = Array.IndexOf(Filters, _filter); _filter = Filters[(k + (e.Shift ? Filters.Length - 1 : 1)) % Filters.Length]; _sel = 0; _top = 0; Refill(); Done(); }
    }

    async Task Go(bool plain)
    {
        if (_sel < 0 || _sel >= _shown.Count) return;
        var c = _shown[_sel];
        if (!_pinned) Hide();
        if (IsSnip(c)) c = new ClipItem { Kind = ClipKind.Text, Text = SnippetEngine.Fill(c.Text) };   // {date}, {clip2}… filled in
        try { await ClipWatcher.Paste(c, _target, plain); } catch (Exception ex) { Tray.Tip("LaunchPad", "Couldn't paste: " + ex.Message, true); }
        Refill();
    }

    static bool IsSnip(ClipItem c) => c.From == "Snippet" && c.Id.StartsWith("snip:");

    // ---------- many picked ----------
    internal void TestPick(params int[] rows) { _picked.Clear(); foreach (var r in rows) if (r < _shown.Count) _picked.Add(_shown[r].Id); _sel = rows[^1]; Invalidate(); }   // --clipshot only
    /// <summary>The picked clips, in the order they were picked.</summary>
    List<ClipItem> Picked() => _picked.Select(id => _shown.FirstOrDefault(c => c.Id == id)).Where(c => c != null).ToList();

    /// <summary>All text → one text clip (one per line); all files → one file list; pictures or a mix → null (pasted one by one).</summary>
    static ClipItem Joined(List<ClipItem> list, bool plain)
    {
        if (list.Count == 0) return null;
        if (list.All(c => c.Kind is ClipKind.Text or ClipKind.Rich))
            return new ClipItem { Kind = ClipKind.Text, Text = string.Join(Environment.NewLine, list.Select(c => IsSnip(c) ? SnippetEngine.Fill(c.Text) : c.Text)) };
        if (list.All(c => c.Kind == ClipKind.Files))
            return new ClipItem { Kind = ClipKind.Files, Files = list.SelectMany(c => c.Files).Distinct(StringComparer.OrdinalIgnoreCase).ToList() };
        return null;
    }

    async Task GoMany(bool plain)
    {
        var list = Picked();
        if (list.Count == 0) return;
        if (!_pinned) Hide();
        try
        {
            if (Joined(list, plain) is { } one) await ClipWatcher.Paste(one, _target, plain);
            else foreach (var c in list)
                {   // a picture can't share a paste with text: each goes in on its own
                    var item = IsSnip(c) ? new ClipItem { Kind = ClipKind.Text, Text = SnippetEngine.Fill(c.Text) } : c;
                    await ClipWatcher.Paste(item, _target, plain);
                    await Task.Delay(300);   // let the app take it before the clipboard changes again
                }
            var now = DateTime.Now;   // like a single paste: they move up the list (first picked on top)
            for (int k = 0; k < list.Count; k++) if (!IsSnip(list[k])) list[k].At = now.AddMilliseconds(-k);
            ClipStore.Sort(); ClipStore.SaveSoon();
        }
        catch (Exception ex) { Tray.Tip("LaunchPad", "Couldn't paste: " + ex.Message, true); }
        _picked.Clear();
        Refill();
    }

    void ManyMenu(Point at)
    {
        var list = Picked();
        var m = new ContextMenuStrip();
        m.Items.Add($"Paste all {list.Count}", null, async (o, a) => await GoMany(false));
        if (list.Any(c => c.Kind != ClipKind.Image)) m.Items.Add($"Paste all {list.Count} as plain text", null, async (o, a) => await GoMany(true));
        if (Joined(list, false) is { } one) m.Items.Add("Copy them only (don't paste)", null, (o, a) => { ClipWatcher.Put(one, false); _picked.Clear(); if (!_pinned) Hide(); });
        var real = list.Where(c => !IsSnip(c)).ToList();
        if (real.Count > 0)
        {
            m.Items.Add(new ToolStripSeparator());
            bool allStar = real.All(c => c.Star);
            m.Items.Add(allStar ? $"Unstar all {real.Count}" : $"Star all {real.Count}", null, (o, a) => { foreach (var c in real) c.Star = !allStar; ClipStore.Sort(); ClipStore.SaveSoon(); Refill(); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add($"Delete {real.Count}", null, (o, a) => DeleteMany());
        }
        m.Items.Add("Unpick all  (Esc)", null, (o, a) => { _picked.Clear(); Invalidate(); });
        Theme.Menu(m);
        _menuOpen = true;
        m.Closed += (o, a) => { _menuOpen = false; Activate(); };
        m.Show(this, at);
    }

    void DeleteMany()
    {
        var real = Picked().Where(c => !IsSnip(c)).ToList();   // snippets are deleted on the Snippets tab
        if (real.Count == 0) return;
        int stars = real.Count(c => c.Star);
        if (stars > 0)
        {
            _menuOpen = true;
            var ok = MessageBox.Show(this, $"{stars} of these {real.Count} clips {(stars == 1 ? "is" : "are")} starred. Delete them all anyway?", "LaunchPad", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            _menuOpen = false;
            if (!ok) return;
        }
        ClipStore.Delete(real); _picked.Clear(); Refill();
    }

    void ToggleStar(ClipItem c) { if (IsSnip(c)) return; c.Star = !c.Star; ClipStore.Sort(); ClipStore.SaveSoon(); Refill(); }

    /// <summary>Turn a clip into a snippet (opens the snippet window with the text filled in).</summary>
    void MakeSnippet(ClipItem c)
    {
        if (Store == null || IsSnip(c) || c.Kind is not (ClipKind.Text or ClipKind.Rich)) return;
        var words = string.Join(" ", ClipItem.OneLine(c.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(5));
        var sn = new Snippet { Text = c.Text.Replace("\r\n", "\n"), Name = words.Length > 40 ? words[..40] : words };
        _menuOpen = true;
        using (var d = new SnippetDialog(sn, Store) { TopMost = true })
            if (d.ShowDialog(this) == DialogResult.OK) { Store.Snippets.Add(sn); SaveStore?.Invoke(); Tray.Tip("LaunchPad", $"Snippet {sn.Abbrev} made. Type it anywhere.", false); }
        _menuOpen = false; Activate(); _box.Focus();
    }

    void DeleteSel()
    {
        if (_sel < 0 || _sel >= _shown.Count) return;
        var c = _shown[_sel];
        if (IsSnip(c)) return;   // snippets are deleted on the Snippets tab
        if (c.Star && MessageBox.Show(this, "This clip is starred. Delete it anyway?", "LaunchPad", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        ClipStore.Delete(new[] { c }); Refill();
    }

    void Edit(ClipItem c)
    {
        if (IsSnip(c))
        {
            var sn = Store?.Snippets.FirstOrDefault(x => "snip:" + x.Id == c.Id);
            if (sn == null) return;
            var copy = System.Text.Json.JsonSerializer.Deserialize<Snippet>(System.Text.Json.JsonSerializer.Serialize(sn));
            _menuOpen = true;
            using (var sd = new SnippetDialog(copy, Store) { TopMost = true })
                if (sd.ShowDialog(this) == DialogResult.OK) { Store.Snippets[Store.Snippets.IndexOf(sn)] = copy; SaveStore?.Invoke(); Refill(); }
            _menuOpen = false; Activate();
            return;
        }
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
