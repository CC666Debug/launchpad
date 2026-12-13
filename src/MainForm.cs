namespace LaunchPad;

class MainForm : Form
{
    readonly HotkeyStore _store = HotkeyStore.Load();
    readonly HotkeyManager _mgr = new();
    readonly Panel _content = new() { Dock = DockStyle.Fill };
    readonly Button _theme = new() { Width = 44, Height = 36, Font = new Font("Segoe UI Symbol", 14), Margin = new Padding(3, 6, 8, 3) };
    readonly LaunchersPage _launchers;
    readonly HotkeysPage _hotkeys;
    readonly WorkspacesPage _workspaces;
    readonly SnippetsPage _snippets;
    readonly SearchPage _search;
    readonly ClipsPage _clips;
    ClipWatcher _clipWatch;
    readonly List<(Button tab, Control page)> _tabs = new();
    SnippetEngine _snip;
    readonly NotifyIcon _tray = new();
    readonly ToolStripMenuItem _miPause = new("Pause all hotkeys"), _miSnip = new("Snippets on"), _miStartup = new("Start with Windows");
    readonly System.Windows.Forms.Timer _retry = new() { Interval = 10000 };
    readonly System.Windows.Forms.Timer _backupTimer = new() { Interval = 3600000 };
    bool _quitting, _toldTray;

    // default tab order (you can drag them around; the order is remembered)
    static readonly string[] DefaultOrder = { "Hotkeys", "Launchers", "Workspaces", "Snippets", "Search", "Clipboard" };

    public MainForm(bool startHidden)
    {
        Text = "LaunchPad"; Icon = Icons.AppIcon(); Font = new Font("Segoe UI", 10);
        ClientSize = new Size(1040, 620); MinimumSize = new Size(800, 440); StartPosition = FormStartPosition.CenterScreen;
        RestoreWindow();
        ResizeEnd += (s, e) => SaveWindow();          // after you finish moving or resizing it
        Resize += (s, e) => { if (WindowState != FormWindowState.Minimized && IsHandleCreated && Visible) SaveWindow(); }; // maximize / restore
        Runner.Owner = this; Runner.Store = _store;
        Runner.SwitchProfile = SwitchProfile;
        QuickSearch.Store = _store; QuickSearch.Save = () => { try { _store.Save(); } catch { } };
        ClipStore.Settings = _store.Clips; ClipStore.Load();
        ClipPopup.Store = _store; ClipPopup.SaveStore = () => { Changed(); _snippets?.Fill(); };

        _mgr.Apply(_store);
        _launchers = new LaunchersPage();
        _hotkeys = new HotkeysPage(_store, _mgr, Changed);
        _hotkeys.Restart = () => { Program.RestartRequested = true; _quitting = true; Close(); };
        _workspaces = new WorkspacesPage(_store, Changed);
        _workspaces.MakeHotkey = ws => { if (ws != null) { _hotkeys.AddWith(new HotAction { Kind = ActionKind.Workspace, WorkspaceId = ws.Id }, ws.Name); ShowPage(_hotkeys); } };
        _launchers.MakeHotkey = (exe, name) => { _hotkeys.AddWith(new HotAction { Kind = ActionKind.Open, Target = exe, StartIn = Paths.Launchers, BringToFront = false }, name); ShowPage(_hotkeys); };
        _snippets = new SnippetsPage(_store, Changed);
        _search = new SearchPage(_store, Changed) { StatusText = () => _mgr.SearchStatus };
        _clips = new ClipsPage(_store, Changed) { StatusText = () => _mgr.ClipStatus };

        // header: tabs on the left, sun/moon on the right
        var header = new Panel { Dock = DockStyle.Top, Height = 48 };
        var tabs = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, Padding = new Padding(6, 4, 0, 0), WrapContents = false };
        var pages = new Dictionary<string, Control> { ["Hotkeys"] = _hotkeys, ["Launchers"] = _launchers, ["Workspaces"] = _workspaces, ["Snippets"] = _snippets, ["Search"] = _search, ["Clipboard"] = _clips };
        var order = new List<string>();
        try { order.AddRange(File.ReadAllText(Paths.TabsFile).Trim().Split(',').Where(pages.ContainsKey)); } catch { }
        foreach (var n in DefaultOrder) if (!order.Contains(n)) order.Add(n);   // new tabs show up at the end
        var tip = new ToolTip();
        foreach (var name in order)
        {
            var b = new Button { Text = name, Tag = "tab", Width = 118, Height = 40, FlatStyle = FlatStyle.Flat, Margin = new Padding(2, 0, 2, 0), Font = new Font("Segoe UI Semibold", 11) };
            b.FlatAppearance.BorderSize = 0;
            b.Paint += PaintTab; tabs.Controls.Add(b);
            var page = pages[name];
            _tabs.Add((b, page));
            b.Click += (s, e) => { if (!_dragged) ShowPage(page); };
            DragTab(b, tabs);
            tip.SetToolTip(b, "Drag a tab left or right to reorder");
        }
        var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        right.Controls.Add(_theme);
        header.Controls.Add(tabs); header.Controls.Add(right);
        Controls.Add(_content); Controls.Add(header);

        // tap: light/dark. Hold it (or right-click) for colors and accent, like Markpad
        var hold = new System.Windows.Forms.Timer { Interval = 500 };
        bool held = false;
        hold.Tick += (s, e) => { hold.Stop(); held = true; OpenThemes(); };
        _theme.MouseDown += (s, e) =>
        {
            if (e.Button == MouseButtons.Right) { held = true; OpenThemes(); return; }
            held = false; hold.Start();
        };
        _theme.MouseUp += (s, e) => hold.Stop();
        _theme.MouseLeave += (s, e) => hold.Stop();
        _theme.Click += (s, e) => { if (held) { held = false; return; } Theme.Toggle(); };
        tip.SetToolTip(_theme, "Light/dark (right-click or hold for theme colors)");
        _theme.Paint += (s, e) =>
        {
            var r = new RectangleF((_theme.Width - 28) / 2f, (_theme.Height - 28) / 2f, 28, 28);
            Theme.DrawSunMoon(e.Graphics, r, Theme.Fore);
        };
        Theme.Changed += ApplyTheme;
        ShowPage(pages[order[0]]);

        // tray
        _tray.Icon = Icon; _tray.Text = "LaunchPad"; _tray.Visible = true;
        Tray.Icon = _tray;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open LaunchPad", null, (s, e) => ShowMe());
        menu.Items.Add("Quick Search", null, (s, e) => QuickSearch.Show());
        menu.Items.Add("Clipboard history", null, (s, e) => ClipPopup.Show2());
        var wsMenu = new ToolStripMenuItem("Open workspace");
        menu.Items.Add(wsMenu);
        var profMenu = new ToolStripMenuItem("Hotkey profile");
        menu.Items.Add(profMenu);
        menu.Items.Add("Hotkey cheat sheet", null, (s, e) => CheatSheet.Open(_store));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_miPause); menu.Items.Add(_miSnip); menu.Items.Add(_miStartup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (s, e) => { _quitting = true; Close(); });
        _tray.ContextMenuStrip = menu;
        Theme.Menu(menu);
        _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowMe(); };
        _miPause.Click += (s, e) => { _store.Paused = !_store.Paused; Changed(); _hotkeys.Refill(); };
        _miSnip.Click += (s, e) => { _store.SnippetsOn = !_store.SnippetsOn; Changed(); };
        _miStartup.Click += (s, e) => { Startup.Enabled = !Startup.Enabled; _miStartup.Checked = Startup.Enabled; };
        menu.Opening += (s, e) =>
        {
            _miPause.Checked = _store.Paused; _miSnip.Checked = _store.SnippetsOn; _miStartup.Checked = Startup.Enabled;
            wsMenu.DropDownItems.Clear();
            foreach (var w in _store.Workspaces) { var ws = w; wsMenu.DropDownItems.Add(w.Name, null, async (o, a) => await Workspaces.Open(ws)); }
            wsMenu.Enabled = _store.Workspaces.Count > 0;
            profMenu.DropDownItems.Clear();
            profMenu.Visible = _store.Profiles.Count > 0;
            foreach (var (id, name) in new[] { ("", "All hotkeys") }.Concat(_store.Profiles.Select(p => (p.Id, p.Name))))
            {
                var pid = id;
                var mi = new ToolStripMenuItem(name) { Checked = (_store.Active?.Id ?? "") == pid };
                mi.Click += (o, a) => SwitchProfile(pid);
                profMenu.DropDownItems.Add(mi);
            }
        };

        // keys another app was holding (e.g. Keyboard Launchpad): try again now and then
        _retry.Tick += (s, e) => { if (_mgr.AnyBlocked) { _mgr.Apply(_store); _hotkeys.Refill(); _search.ShowStatus(); } };
        _retry.Start();

        // automatic backup: a couple of minutes after start, then checked every hour (once a day, only if something changed)
        var firstBackup = new System.Windows.Forms.Timer { Interval = 120000 };
        firstBackup.Tick += async (s, e) => { firstBackup.Stop(); await Backup.AutoIfDue(); _backupTimer.Start(); };
        _backupTimer.Tick += async (s, e) => await Backup.AutoIfDue();
        firstBackup.Start();

        if (startHidden) { WindowState = FormWindowState.Minimized; ShowInTaskbar = false; _toldTray = true; }
        Load += (s, e) => { if (startHidden) Hide(); };
        HandleCreated += (s, e) => { ApplyTheme(); _snip ??= new SnippetEngine(_store, this); _clipWatch ??= new ClipWatcher(); };
        Load += (s, e) => BeginInvoke(async () => await FirstClipImport());   // Load also runs when it starts hidden in the tray
    }

    bool _dragged;
    ThemeDialog _themeDlg;
    bool _maxOnShow;

    /// <summary>Remember where the window is and how big (x, y, width, height, maximized).</summary>
    void SaveWindow()
    {
        if (WindowState == FormWindowState.Minimized) return;
        var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        try { Directory.CreateDirectory(Paths.Root); File.WriteAllText(Paths.WindowFile, $"{r.X},{r.Y},{r.Width},{r.Height},{(WindowState == FormWindowState.Maximized ? 1 : 0)}"); } catch { }
    }

    /// <summary>Open where it was last time, as long as that spot is still on a screen.</summary>
    void RestoreWindow()
    {
        try
        {
            var p = File.ReadAllText(Paths.WindowFile).Trim().Split(',').Select(int.Parse).ToArray();
            var r = new Rectangle(p[0], p[1], Math.Max(p[2], MinimumSize.Width), Math.Max(p[3], MinimumSize.Height));
            // at least a good chunk of the title bar must be on some screen, or it'd open lost off-screen
            var grab = new Rectangle(r.X + 40, r.Y, Math.Max(40, r.Width - 80), 30);
            if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(grab))) return;
            StartPosition = FormStartPosition.Manual;
            Bounds = r;
            _maxOnShow = p.Length > 4 && p[4] == 1;
            if (_maxOnShow) Shown += (s, e) => WindowState = FormWindowState.Maximized;
        }
        catch { }
    }

    public void OpenThemes()
    {
        if (_themeDlg is { IsDisposed: false }) { _themeDlg.Activate(); return; }
        _themeDlg = new ThemeDialog { StartPosition = FormStartPosition.Manual };
        // pin it just under the sun/moon button, kept on the same screen
        var btn = _theme.PointToScreen(new Point(_theme.Width, _theme.Height + 4));
        var area = Screen.FromControl(this).WorkingArea;
        int x = Math.Clamp(btn.X - _themeDlg.Width, area.Left, area.Right - _themeDlg.Width);
        int y = Math.Clamp(btn.Y, area.Top, area.Bottom - _themeDlg.Height);
        _themeDlg.Location = new Point(x, y);
        _themeDlg.Show(this);
    }

    /// <summary>Hold a tab and slide it past another to swap them.</summary>
    void DragTab(Button b, FlowLayoutPanel tabs)
    {
        Point start = Point.Empty; bool down = false;
        b.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { down = true; _dragged = false; start = e.Location; } };
        b.MouseMove += (s, e) =>
        {
            if (!down || Math.Abs(e.X - start.X) < 8) return;
            _dragged = true;
            var p = tabs.PointToClient(b.PointToScreen(e.Location));
            foreach (Control other in tabs.Controls)
                if (other != b && other.Bounds.Contains(new Point(p.X, other.Top + 5)))
                {
                    tabs.Controls.SetChildIndex(b, tabs.Controls.GetChildIndex(other));
                    break;
                }
        };
        b.MouseUp += (s, e) =>
        {
            down = false;
            if (!_dragged) return;
            var names = tabs.Controls.Cast<Control>().Select(c => c.Text);
            try { Directory.CreateDirectory(Paths.Root); File.WriteAllText(Paths.TabsFile, string.Join(",", names)); } catch { }
        };
    }

    /// <summary>First time only: bring in what Clipboard+ and Ditto had saved, so the history doesn't start empty.</summary>
    async Task FirstClipImport()
    {
        if (_store.Clips.Imported) return;
        _store.Clips.Imported = true; Changed();
        var cp = ClipImport.ClipboardPlusFolder(); var dt = ClipImport.DittoDb();
        if (cp == null && dt == null) return;
        int added = 0;
        try
        {
            await Task.Run(() =>
            {
                if (cp != null) added += ClipImport.FromClipboardPlus(cp).added;
                if (dt != null) added += ClipImport.FromDitto(dt).added;
            });
            ClipStore.Sort(); ClipStore.Trim(); ClipStore.SaveNow(); _clips.Fill();
            if (added > 0) Tray.Tip("LaunchPad clipboard", $"Brought in {added} clips from " + string.Join(" and ", new[] { cp != null ? "Clipboard+" : null, dt != null ? "Ditto" : null }.Where(x => x != null)) + $". Press {KeyNames.Combo(_store.Clips.Mods, _store.Clips.Key)} to open them.", false);
        }
        catch { }
    }

    void SwitchProfile(string id)
    {
        _hotkeys.SetProfile(id);
        Tray.Tip("LaunchPad", "Hotkeys: " + (_store.Active?.Name ?? "all on"), false);
    }

    void Changed()
    {
        try { _store.Save(); } catch (Exception e) { MessageBox.Show("Couldn't save: " + e.Message, "LaunchPad"); }
        _mgr.Apply(_store);
        _snip?.Refresh();
        _clipWatch?.Refresh();
        _search?.ShowStatus();
        _clips?.ShowStatus();
    }

    void ShowPage(Control page)
    {
        _content.Controls.Clear();
        _content.Controls.Add(page);
        foreach (var t in _tabs) t.tab.Invalidate();
        if (page == _workspaces) _workspaces.Fill();
        if (page == _snippets) _snippets.Fill();
        if (page == _search) _search.ShowStatus();
        if (page == _clips) _clips.Fill();
        Theme.Apply(page);
    }

    void PaintTab(object sender, PaintEventArgs e)
    {
        var b = (Button)sender;
        var page = _tabs.FirstOrDefault(t => t.tab == b).page;
        bool on = _content.Controls.Count > 0 && _content.Controls[0] == page;
        e.Graphics.Clear(Theme.Back);
        TextRenderer.DrawText(e.Graphics, b.Text, b.Font, b.ClientRectangle, on ? Theme.Fore : Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (on) using (var br = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(br, 14, b.Height - 4, b.Width - 28, 3);
    }

    void ApplyTheme()
    {
        _theme.Invalidate();   // drawn sun (dark) / moon (light), see the Paint hook
        Theme.Apply(this);
        foreach (var t in _tabs) { Theme.Apply(t.page); t.tab.Invalidate(); }
        _hotkeys.Refill(); _snippets.Fill(); _search.ShowStatus();
    }

    public void ShowMe()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = _maxOnShow ? FormWindowState.Maximized : FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // closing the window keeps hotkeys running in the tray
        if (!_quitting && e.CloseReason is CloseReason.UserClosing or CloseReason.None)
        {
            SaveWindow();
            e.Cancel = true; Hide();
            if (!_toldTray) { Tray.Tip("LaunchPad is still running", "Your hotkeys keep working. Right-click the tray icon to exit.", false); _toldTray = true; }
            return;
        }
        if (Visible) SaveWindow();
        _tray.Visible = false; _tray.Dispose();
        _snip?.Dispose();
        _clipWatch?.Dispose();
        ClipStore.SaveNow();
        _mgr.Dispose();
        base.OnFormClosing(e);
    }

    public HotkeysPage Hotkeys => _hotkeys;
    public HotkeyStore Store => _store;
}
