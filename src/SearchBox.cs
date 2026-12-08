namespace LaunchPad;

/// <summary>Search box with an ✕ that clears it (Esc clears it too).</summary>
class SearchBox : TextBox
{
    readonly Label _x = new() { Text = "✕", Dock = DockStyle.Right, TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand, Visible = false, Tag = "keepcolor" };

    public SearchBox()
    {
        PlaceholderText = "Search";
        Controls.Add(_x);
        new ToolTip().SetToolTip(_x, "Clear (Esc)");
        _x.Click += (s, e) => { Clear(); Focus(); };
        _x.MouseEnter += (s, e) => _x.ForeColor = Theme.Accent;
        _x.MouseLeave += (s, e) => _x.ForeColor = Theme.Dim;
        TextChanged += (s, e) => _x.Visible = Text.Length > 0;
        BackColorChanged += (s, e) => { _x.BackColor = BackColor; _x.ForeColor = Theme.Dim; };
        HandleCreated += (s, e) => FixMargin();
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FixMargin(); }

    // keep typed text from running under the ✕ (Windows resets this when the font changes)
    void FixMargin()
    {
        _x.Font = new Font("Segoe UI", Math.Max(9f, Font.Size * 0.75f));
        _x.Width = Font.Height + 4;
        if (IsHandleCreated) Native.SendMessage(Handle, 0xD3 /*EM_SETMARGINS*/, (IntPtr)2 /*right*/, (IntPtr)((_x.Width + 2) << 16));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape && Text.Length > 0) { Clear(); e.Handled = e.SuppressKeyPress = true; return; }
        base.OnKeyDown(e);
    }
}

/// <summary>Loose matching for the search boxes: every word you type has to be in there somewhere, any order,
/// ignoring case, spaces and punctuation ("alt m" finds Ctrl+Alt+M, "launch pad" finds LaunchPad).
/// One longer word with no hit still finds a name whose letters come in that order ("ntpd" → Notepad).</summary>
static class Match
{
    public static bool Hit(string q, string name, string rest = null, bool fuzzy = true)
    {
        var words = Words(q);
        if (words.Length == 0) return true;
        var hay = Norm(name + " " + rest);
        var squash = hay.Replace(" ", "");
        if (words.All(w => hay.Contains(w) || squash.Contains(w))) return true;
        var one = string.Concat(words);
        return fuzzy && one.Length >= 3 && InOrder(Norm(name).Replace(" ", ""), one);
    }

    public static string[] Words(string q) => Norm(q).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    static string Norm(string s) => new((s ?? "").ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray());

    public static bool InOrder(string t, string q) { int i = 0; foreach (var c in t) if (i < q.Length && c == q[i]) i++; return i == q.Length && q.Length >= 2; }
}

/// <summary>Draws text with the parts that match the search marked in the accent color.</summary>
static class Highlight
{
    public static void Draw(Graphics g, string text, Font font, Rectangle r, Color fg, string q, TextFormatFlags flags)
    {
        text ??= "";
        var spans = Spans(text, q);
        if (spans.Count > 0)
        {
            const TextFormatFlags m = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            int pad = (TextRenderer.MeasureText(g, "x", font, Size.Empty, TextFormatFlags.NoPrefix).Width - TextRenderer.MeasureText(g, "x", font, Size.Empty, m).Width) / 2;
            int y = (flags & TextFormatFlags.VerticalCenter) != 0 ? r.Y + (r.Height - font.Height) / 2 : r.Y;
            using var fill = new SolidBrush(Color.FromArgb(80, Theme.Accent));
            using var line = new SolidBrush(Theme.Accent);
            foreach (var (start, len) in spans)
            {
                int x0 = start == 0 ? 0 : TextRenderer.MeasureText(g, text[..start], font, Size.Empty, m).Width;
                int w = TextRenderer.MeasureText(g, text.Substring(start, len), font, Size.Empty, m).Width;
                var box = Rectangle.Intersect(new Rectangle(r.X + pad + x0, y, w, font.Height), r);
                if (box.Width <= 0) continue;
                g.FillRectangle(fill, box);
                g.FillRectangle(line, box.X, box.Bottom - 2, box.Width, 2);
            }
        }
        TextRenderer.DrawText(g, text, font, r, fg, flags);
    }

    /// <summary>Where each typed word shows up; for letters-in-order matches, each letter.</summary>
    static List<(int, int)> Spans(string text, string q)
    {
        var res = new List<(int, int)>();
        if (string.IsNullOrWhiteSpace(q) || text.Length == 0) return res;
        var words = Match.Words(q);
        foreach (var w in words)
        {
            int i = text.IndexOf(w, StringComparison.OrdinalIgnoreCase);
            if (i >= 0) res.Add((i, w.Length));
        }
        if (res.Count == 0 && words.Length > 0)
        {
            var one = string.Concat(words);
            if (one.Length < 3) return res;
            int j = 0; var tmp = new List<(int, int)>();
            for (int i = 0; i < text.Length && j < one.Length; i++)
                if (char.ToLowerInvariant(text[i]) == one[j]) { tmp.Add((i, 1)); j++; }
            if (j == one.Length) res = tmp;
        }
        return res;
    }
}
