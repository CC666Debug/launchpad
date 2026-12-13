namespace LaunchPad;

/// <summary>Clipboard tab: your history in a list, plus the pop-up's settings.</summary>
class ClipsPage : UserControl
{
    readonly HotkeyStore _store;
    readonly Action _changed;
    readonly ListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, VirtualMode = true };
    readonly SearchBox _search = new() { Width = 210, Margin = new Padding(3, 8, 3, 3) };
    readonly Label _status = new() { AutoSize = true, Tag = "keepcolor", Margin = new Padding(12, 12, 3, 3) };
    List<ClipItem> _shown = new();
    public Func<string> StatusText;

    public ClipsPage(HotkeyStore store, Action changed)
    {
        _store = store; _changed = changed; Dock = DockStyle.Fill;
        _list.Columns.Add("★", 34); _list.Columns.Add("Clip", 520); _list.Columns.Add("From", 140); _list.Columns.Add("When", 150);
        Theme.HookListView(_list, () => _search.Text);
        _list.RetrieveVirtualItem += (s, e) =>
        {
            var c = _shown[e.ItemIndex];
            var it = new ListViewItem(c.Star ? "★" : "") { Tag = c.Id };
            it.SubItems.Add((c.Kind == ClipKind.Image ? "🖼  " : c.Kind == ClipKind.Files ? "📁  " : "") + c.Title);
            it.SubItems.Add(c.App != "" ? c.App : c.From);
            it.SubItems.Add(c.At.ToString("g"));
            e.Item = it;
        };
        _list.ClientSizeChanged += (s, e) => _list.Columns[1].Width = Math.Max(200, _list.ClientSize.Width - 34 - 140 - 150 - 4);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4), WrapContents = true };
        var open = Theme.MakeButton("Open pop-up", 110); var star = Theme.MakeButton("Star", 60); var edit = Theme.MakeButton("Edit", 60);
        var del = Theme.MakeButton("Delete", 70); var clear = Theme.MakeButton("Clear history...", 130); var settings = Theme.MakeButton("Settings...", 100);
        var import = Theme.MakeButton("Import...", 90); var export = Theme.MakeButton("Export...", 90); var toSnip = Theme.MakeButton("Make snippet...", 120);
        bar.Controls.AddRange(new Control[] { _search, open, star, edit, toSnip, del, clear, import, export, settings, _status });
        var hint = new Label { Dock = DockStyle.Bottom, Height = 26, Padding = new Padding(8, 4, 8, 0), Tag = "dim",
            Text = "Everything you copy is kept here. Press the pop-up keys anywhere, type to find it, Enter pastes it. Starred clips are kept forever." };
        Controls.Add(_list); Controls.Add(bar); Controls.Add(hint);

        open.Click += (s, e) => ClipPopup.Show2();
        star.Click += (s, e) => { foreach (var c in Sel()) c.Star = !c.Star; ClipStore.Sort(); ClipStore.SaveSoon(); Fill(); };
        edit.Click += (s, e) => EditSel();
        _list.DoubleClick += (s, e) => EditSel();
        del.Click += (s, e) => DeleteSel();
        _list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) DeleteSel(); if (e.Control && e.KeyCode == Keys.C && Sel().FirstOrDefault() is { } c) ClipWatcher.Put(c, false); };
        clear.Click += (s, e) =>
        {
            int n = ClipStore.Items.Count(c => !c.Star);
            if (n == 0) return;
            if (MessageBox.Show(this, $"Delete all {n} clips that aren't starred?\n\nStarred clips stay.", "LaunchPad", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            ClipStore.ClearAll(true); Fill();
        };
        settings.Click += (s, e) => { using var d = new ClipSettingsDialog(_store); if (d.ShowDialog(this) == DialogResult.OK) { _changed(); ClipStore.Trim(); ClipStore.SaveSoon(); ShowStatus(); Fill(); } };
        import.Click += (s, e) => Import();
        export.Click += (s, e) => Export();
        toSnip.Click += (s, e) => MakeSnippet();
        _search.TextChanged += (s, e) => Fill();
        ClipStore.Changed += () => { if (IsHandleCreated && Visible) BeginInvoke(Fill); };
        Fill();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F)) { _search.Focus(); _search.SelectAll(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    IEnumerable<ClipItem> Sel() => _list.SelectedIndices.Cast<int>().Where(i => i < _shown.Count).Select(i => _shown[i]).ToList();

    public void Fill()
    {
        var q = _search.Text.Trim();
        _shown = ClipStore.Items.Where(c => q == "" || Match.Hit(q, c.SearchText, c.App, false)).ToList();
        _list.VirtualListSize = _shown.Count;
        _list.Invalidate();
        ShowStatus();
    }

    public void ShowStatus()
    {
        var s = _store.Clips;
        var st = StatusText?.Invoke() ?? "";
        if (!s.Enabled) { _status.ForeColor = Theme.Dim; _status.Text = "Off (not saving copies)."; }
        else if (st == "") { _status.ForeColor = Theme.Good; _status.Text = $"{ClipStore.Items.Count} clips · pop-up: {KeyNames.Combo(s.Mods, s.Key)}"; }
        else { _status.ForeColor = Theme.Bad; _status.Text = $"{KeyNames.Combo(s.Mods, s.Key)}: {st}. Pick other keys in Settings."; }
    }

    void EditSel()
    {
        var c = Sel().FirstOrDefault();
        if (c == null) return;
        if (c.Kind is not (ClipKind.Text or ClipKind.Rich)) { ClipPopup.Show2(); return; }
        using var d = new ClipEditDialog(c);
        if (d.ShowDialog(this) == DialogResult.OK) { ClipStore.SaveSoon(); Fill(); }
    }

    void MakeSnippet()
    {
        var c = Sel().FirstOrDefault(x => x.Kind is ClipKind.Text or ClipKind.Rich);
        if (c == null) { MessageBox.Show(this, "Pick a text clip first.", "LaunchPad"); return; }
        var words = string.Join(" ", ClipItem.OneLine(c.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(5));
        var sn = new Snippet { Text = c.Text.Replace("\r\n", "\n"), Name = words.Length > 40 ? words[..40] : words };
        using var d = new SnippetDialog(sn, _store);
        if (d.ShowDialog(this) == DialogResult.OK) { _store.Snippets.Add(sn); ClipPopup.SaveStore?.Invoke(); }
    }

    void DeleteSel()
    {
        var list = Sel().ToList();
        if (list.Count == 0) return;
        if (MessageBox.Show(this, list.Count == 1 ? "Delete this clip?" : $"Delete these {list.Count} clips?" + (list.Any(c => c.Star) ? "\n\nSome of them are starred." : ""), "LaunchPad",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        ClipStore.Delete(list); Fill();
    }

    void Import()
    {
        var m = new ContextMenuStrip();
        var cp = ClipImport.ClipboardPlusFolder(); var dt = ClipImport.DittoDb();
        m.Items.Add("From Clipboard+ (ShellToys)" + (cp == null ? "  (not found)" : ""), null, async (o, a) => await Run(() => ClipImport.FromClipboardPlus(cp), "Clipboard+")).Enabled = cp != null;
        m.Items.Add("From Ditto" + (dt == null ? "  (not found)" : ""), null, async (o, a) => await Run(() => ClipImport.FromDitto(dt), "Ditto")).Enabled = dt != null;
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("From a LaunchPad export file (another PC)...", null, async (o, a) => await ImportFile());
        Theme.Menu(m);
        m.Show(Cursor.Position);
    }

    /// <summary>Save everything into one password-locked file, to take to another PC.</summary>
    async void Export()
    {
        if (ClipStore.Items.Count == 0) { MessageBox.Show(this, "There are no clips to export.", "LaunchPad"); return; }
        string pw;
        using (var d = new ClipPasswordDialog(true)) { if (d.ShowDialog(this) != DialogResult.OK) return; pw = d.Password; }
        using var f = new SaveFileDialog { Filter = "LaunchPad clipboard export (*.lpclips)|*.lpclips", FileName = "LaunchPad clipboard " + DateTime.Now.ToString("yyyy-MM-dd") + ClipTransfer.Ext };
        if (f.ShowDialog(this) != DialogResult.OK) return;
        Cursor = Cursors.WaitCursor; _status.Text = "Exporting…";
        try
        {
            int n = await Task.Run(() => ClipTransfer.Export(f.FileName, pw));
            MessageBox.Show(this, $"Saved {n} clips to:\n{f.FileName}\n\nOn the other PC: Clipboard tab → Import... → From a LaunchPad export file, then type the password.", "LaunchPad");
        }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't export: " + ex.Message, "LaunchPad"); }
        finally { Cursor = Cursors.Default; ShowStatus(); }
    }

    async Task ImportFile()
    {
        using var f = new OpenFileDialog { Filter = "LaunchPad clipboard export (*.lpclips)|*.lpclips" };
        if (f.ShowDialog(this) != DialogResult.OK) return;
        while (true)
        {
            string pw;
            using (var d = new ClipPasswordDialog(false)) { if (d.ShowDialog(this) != DialogResult.OK) return; pw = d.Password; }
            Cursor = Cursors.WaitCursor; _status.Text = "Opening…";
            (int added, int same) r;
            try { r = await Task.Run(() => ClipTransfer.Import(f.FileName, pw)); }
            catch (Exception ex) { Cursor = Cursors.Default; ShowStatus(); MessageBox.Show(this, "Couldn't import: " + ex.Message, "LaunchPad"); return; }
            Cursor = Cursors.Default;
            if (r.added < 0) { ShowStatus(); if (MessageBox.Show(this, "That password doesn't open this file. Try again?", "LaunchPad", MessageBoxButtons.YesNo) == DialogResult.Yes) continue; return; }
            ClipStore.Sort(); ClipStore.Trim(); ClipStore.SaveNow(); Fill();
            MessageBox.Show(this, $"Brought in {r.added} clips." + (r.same > 0 ? $"\n{r.same} you already had were skipped." : ""), "LaunchPad");
            return;
        }
    }

    async Task Run(Func<(int added, int same)> job, string from)
    {
        Cursor = Cursors.WaitCursor; _status.Text = "Importing from " + from + "…";
        try
        {
            var (added, same) = await Task.Run(job);
            ClipStore.Sort(); ClipStore.Trim(); ClipStore.SaveNow(); Fill();
            MessageBox.Show(this, $"Brought in {added} clips from {from}." + (same > 0 ? $"\n{same} you already had were skipped." : ""), "LaunchPad");
        }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't import: " + ex.Message, "LaunchPad"); }
        finally { Cursor = Cursors.Default; ShowStatus(); }
    }
}

class ClipSettingsDialog : ThemedDialog
{
    readonly ClipSettings _s;
    readonly HotkeyStore _store;
    readonly CheckBox _on = new() { Text = "Save what I copy", AutoSize = true };
    readonly CheckBox _win = new() { Text = "Win", AutoSize = true }, _ctrl = new() { Text = "Ctrl", AutoSize = true }, _alt = new() { Text = "Alt", AutoSize = true }, _shift = new() { Text = "Shift", AutoSize = true };
    readonly KeyBox _key = new() { Width = 110 };
    readonly NumericUpDown _max = new() { Minimum = 10, Maximum = 100000, Increment = 100, Width = 90 };
    readonly NumericUpDown _days = new() { Minimum = 0, Maximum = 3650, Width = 90 };
    readonly CheckBox _dupe = new() { Text = "Copying the same thing again moves it to the top (no doubles)", AutoSize = true };
    readonly CheckBox _icons = new() { Text = "Show the icon of the program each clip came from", AutoSize = true };
    readonly CheckBox _paste = new() { Text = "Enter pastes into the window I was in (off: only copies it)", AutoSize = true };
    readonly CheckBox _caret = new() { Text = "Open under the typing cursor when I'm in a text box (else where I last dragged it)", AutoSize = true };
    readonly ComboBox _style = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    readonly ListBox _apps = new() { Height = 120, Width = 300 };

    public ClipSettingsDialog(HotkeyStore store) : base("Clipboard settings", 640, 640)
    {
        _store = store; _s = store.Clips;
        var body = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14), AutoScroll = true };
        Controls.Add(body); body.BringToFront();
        body.Controls.Add(_on);
        var keys = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        keys.Controls.Add(new Label { Text = "Pop-up keys:", AutoSize = true, Margin = new Padding(3, 7, 10, 3) });
        foreach (var c in new Control[] { _win, _ctrl, _alt, _shift }) { c.Margin = new Padding(3, 7, 6, 3); keys.Controls.Add(c); }
        keys.Controls.Add(new Label { Text = "+", AutoSize = true, Margin = new Padding(3, 7, 6, 3) }); keys.Controls.Add(_key);
        body.Controls.Add(keys);
        Row(body, "Keep up to", _max, "clips (starred ones don't count)");
        Row(body, "Forget clips after", _days, "days (0 = never, only the limit above)");
        body.Controls.Add(_dupe); body.Controls.Add(_icons); body.Controls.Add(_paste); body.Controls.Add(_caret);
        var st = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        st.Controls.Add(new Label { Text = "Pop-up look:", AutoSize = true, Margin = new Padding(3, 7, 10, 3) }); st.Controls.Add(_style);
        body.Controls.Add(st);
        _style.Items.AddRange(new object[] { "Cosmos (stars and nebula)", "Moon (moon temple)", "Plain (LaunchPad colors)" });
        body.Controls.Add(new Label { Text = "Never save what these programs copy (password managers are on the list already):", AutoSize = true, Margin = new Padding(3, 14, 3, 4) });
        var appRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var add = Theme.MakeButton("Add program...", 130); var rem = Theme.MakeButton("Remove", 80);
        var btns = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown };
        btns.Controls.Add(add); btns.Controls.Add(rem);
        appRow.Controls.Add(_apps); appRow.Controls.Add(btns);
        body.Controls.Add(appRow);

        _on.Checked = _s.Enabled;
        _win.Checked = (_s.Mods & Native.MOD_WIN) != 0; _ctrl.Checked = (_s.Mods & Native.MOD_CONTROL) != 0; _alt.Checked = (_s.Mods & Native.MOD_ALT) != 0; _shift.Checked = (_s.Mods & Native.MOD_SHIFT) != 0;
        _key.Vk = _s.Key;
        _key.Captured += mods => { if (mods != 0) { _win.Checked = (mods & 8) != 0; _ctrl.Checked = (mods & 2) != 0; _alt.Checked = (mods & 1) != 0; _shift.Checked = (mods & 4) != 0; } };
        _max.Value = Math.Clamp(_s.MaxItems, 10, 100000); _days.Value = Math.Clamp(_s.KeepDays, 0, 3650);
        _dupe.Checked = _s.SkipDuplicates; _icons.Checked = _s.AppIcons; _paste.Checked = _s.PasteNow; _caret.Checked = _s.AtCaret;
        _style.SelectedIndex = _s.Style switch { "Moon" => 1, "Plain" => 2, _ => 0 };
        foreach (var a in _s.IgnoreApps) _apps.Items.Add(a);
        add.Click += (o, e) =>
        {
            using var f = new OpenFileDialog { Filter = "Programs (*.exe;*.lnk)|*.exe;*.lnk", DereferenceLinks = true };
            if (f.ShowDialog(this) != DialogResult.OK) return;
            var n = Path.GetFileName(f.FileName);
            if (!_apps.Items.Cast<string>().Contains(n, StringComparer.OrdinalIgnoreCase)) _apps.Items.Add(n);
        };
        rem.Click += (o, e) => { if (_apps.SelectedItem != null) _apps.Items.Remove(_apps.SelectedItem); };
    }

    static void Row(FlowLayoutPanel body, string a, Control c, string b)
    {
        var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        r.Controls.Add(new Label { Text = a, AutoSize = true, Margin = new Padding(3, 7, 8, 3) }); r.Controls.Add(c);
        r.Controls.Add(new Label { Text = b, AutoSize = true, Tag = "dim", Margin = new Padding(8, 7, 3, 3) });
        body.Controls.Add(r);
    }

    protected override bool Check()
    {
        uint m = (_win.Checked ? Native.MOD_WIN : 0) | (_ctrl.Checked ? Native.MOD_CONTROL : 0) | (_alt.Checked ? Native.MOD_ALT : 0) | (_shift.Checked ? Native.MOD_SHIFT : 0);
        if (_key.Vk == 0 || m == 0) { MessageBox.Show(this, "Pick a key and at least one of Win, Ctrl, Alt.", "LaunchPad"); return false; }
        var clash = _store.Hotkeys.FirstOrDefault(h => h.Key == _key.Vk && h.Mods == m);
        if (clash != null) { MessageBox.Show(this, $"\"{clash.DisplayName}\" already uses those keys.", "LaunchPad"); return false; }
        if (m == _store.Search.Mods && _key.Vk == _store.Search.Key) { MessageBox.Show(this, "Quick Search already uses those keys.", "LaunchPad"); return false; }
        bool mine = m == _s.Mods && _key.Vk == _s.Key;
        var (level, why) = KeyNames.Warn(m, _key.Vk);
        if (!mine && level == 2 && MessageBox.Show(this, why + "\n\nUse it anyway?", "LaunchPad", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
        if (!mine && KeyNames.HeldByOtherApp(Handle, m, _key.Vk)) { MessageBox.Show(this, $"Another program on this PC already uses {KeyNames.Combo(m, _key.Vk)}.", "LaunchPad"); return false; }
        _s.Enabled = _on.Checked; _s.Mods = m; _s.Key = _key.Vk;
        _s.MaxItems = (int)_max.Value; _s.KeepDays = (int)_days.Value;
        _s.SkipDuplicates = _dupe.Checked; _s.AppIcons = _icons.Checked; _s.PasteNow = _paste.Checked; _s.AtCaret = _caret.Checked;
        _s.Style = _style.SelectedIndex switch { 1 => "Moon", 2 => "Plain", _ => "Cosmos" };
        _s.IgnoreApps = _apps.Items.Cast<string>().ToList();
        return true;
    }
}
