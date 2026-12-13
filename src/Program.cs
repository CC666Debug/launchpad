using System.Diagnostics;

namespace LaunchPad;

static class Program
{
    public static bool RestartRequested;

    [STAThread]
    static void Main(string[] args)
    {
        // picture test of the clipboard pop-up: runs even while LaunchPad is open (it touches nothing)
        if (args.Contains("--clipshot")) { ApplicationConfiguration.Initialize(); Theme.Load(); ClipShot(); return; }
        if (args.Contains("--clipcheck")) { ApplicationConfiguration.Initialize(); ClipStore.Load(); var cd = Path.Combine(ClipStore.Dir, "clips.dat"); File.WriteAllText(Path.Combine(Paths.Root, "build", "clipcheck.txt"), $"clips {ClipStore.Items.Count} | dat locked {File.Exists(cd) && Dpapi.IsLocked(File.ReadAllBytes(cd))} | old json there {File.Exists(Path.Combine(ClipStore.Dir, "clips.json"))} | data files {Directory.GetFiles(ClipStore.DataDir).Length}, all locked {Directory.GetFiles(ClipStore.DataDir).All(f => Dpapi.IsLocked(File.ReadAllBytes(f)))}"); return; }
        if (args.Contains("--cliptest")) { ApplicationConfiguration.Initialize(); Theme.Load(); ClipTest(); return; }
        // one LaunchPad at a time: a second start just brings the first one up
        var mutex = new Mutex(true, "LaunchPad.SingleInstance." + Environment.UserName, out bool first);
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "LaunchPad.Show." + Environment.UserName);
        int wi = Array.IndexOf(args, "--workspace");
        string wsName = wi >= 0 && wi + 1 < args.Length ? args[wi + 1] : null;
        string cmdFile = Path.Combine(Paths.Root, "open-workspace.txt");
        if (!first)
        {
            // a restart may still be letting go: give it a moment before handing over
            if (!args.Contains("--restarted") || !mutex.WaitOne(3000))
            {
                // already running: pass the workspace to it instead of opening the window
                if (wsName != null) { Directory.CreateDirectory(Paths.Root); File.WriteAllText(cmdFile, wsName); }
                showEvent.Set(); return;
            }
        }

        ApplicationConfiguration.Initialize();
        Theme.Load();
        if (args.Contains("--repair-launchers")) { File.WriteAllText(Path.Combine(Paths.Root, "repair.txt"), LauncherBuilder.RepairAll()); return; }
        if (args.Contains("--selftest")) { SelfTest(args.Contains("--merge"), args); return; }
        bool hidden = args.Contains("--tray");
        var form = new MainForm(hidden);
        Runner.ShowSelf = () => form.BeginInvoke(form.ShowMe);   // a hotkey that opens LaunchPad itself: no second copy needed
        if (args.Contains("--themes")) form.Shown += (s, e) => form.OpenThemes();   // for testing
        if (args.Contains("--search")) form.Shown += (s, e) => QuickSearch.Show();  // for testing
        // LaunchPad.exe --workspace "Name" opens that workspace (handy in shortcuts)
        async void OpenWs(string name)
        {
            var ws = form.Store.Workspaces.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
            if (ws != null) await Workspaces.Open(ws); else Tray.Tip("LaunchPad", $"No workspace called \"{name}\".", true);
        }
        if (wsName != null) form.Load += (s, e) => OpenWs(wsName);

        var t = new Thread(() =>
        {
            while (showEvent.WaitOne())
                try
                {
                    string pending = null;
                    try { if (File.Exists(cmdFile)) { pending = File.ReadAllText(cmdFile).Trim(); File.Delete(cmdFile); } } catch { }
                    if (pending != null) form.BeginInvoke(() => OpenWs(pending)); else form.BeginInvoke(form.ShowMe);
                }
                catch { return; }
        }) { IsBackground = true };
        t.Start();

        // first run: bring in Keyboard Launchpad's hotkeys automatically
        if (!form.Store.ImportedKlp && form.Store.Hotkeys.Count == 0 && KlpImport.FindFile() != null)
            form.Shown += (s, e) => form.Hotkeys.Import(true);

        Application.Run(form);
        mutex.ReleaseMutex(); mutex.Dispose();
        if (RestartRequested) Process.Start(Environment.ProcessPath, "--restarted");
    }

    /// <summary>Working test on a scratch store (build\cliptest): catch copies, skip doubles, paste into a test box, import. Puts your clipboard back after.</summary>
    static void ClipTest()
    {
        var log = new System.Text.StringBuilder();
        // keep a real copy of what is on your clipboard now (text, formatting, picture, files), to put back after
        DataObject saved = null;
        try
        {
            saved = new DataObject(); bool any = false;
            if (Clipboard.ContainsText(TextDataFormat.UnicodeText)) { saved.SetText(Clipboard.GetText(TextDataFormat.UnicodeText), TextDataFormat.UnicodeText); any = true; }
            if (Clipboard.ContainsText(TextDataFormat.Rtf)) { saved.SetText(Clipboard.GetText(TextDataFormat.Rtf), TextDataFormat.Rtf); any = true; }
            if (Clipboard.ContainsText(TextDataFormat.Html)) { saved.SetText(Clipboard.GetText(TextDataFormat.Html), TextDataFormat.Html); any = true; }
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } im) { saved.SetImage(new Bitmap(im)); any = true; }
            if (Clipboard.ContainsFileDropList()) { saved.SetFileDropList(Clipboard.GetFileDropList()); any = true; }
            if (!any) saved = null;
        }
        catch { saved = null; }
        var scratch = Path.Combine(Paths.Root, "build", "cliptest");
        try { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); } catch { }
        ClipStore.Dir = scratch; ClipStore.Settings = new ClipSettings(); ClipStore.Items = new();
        void Pump(int ms) { var end = Environment.TickCount64 + ms; while (Environment.TickCount64 < end) { Application.DoEvents(); Thread.Sleep(10); } }
        try
        {
            using var watch = new ClipWatcher();
            Clipboard.SetText("LaunchPad clip test one"); Pump(600);
            Clipboard.SetText("LaunchPad clip test two"); Pump(600);
            Clipboard.SetText("LaunchPad clip test one"); Pump(600);   // same again: should move to the top, not double
            using (var bmp = new Bitmap(40, 30)) { using (var g = Graphics.FromImage(bmp)) g.Clear(Color.MediumPurple); Clipboard.SetImage(bmp); }
            Pump(700);
            var sc = new System.Collections.Specialized.StringCollection { Environment.ProcessPath };
            Clipboard.SetFileDropList(sc); Pump(700);
            log.AppendLine($"caught {ClipStore.Items.Count} (want 4): " + string.Join(" | ", ClipStore.Items.Select(c => c.Kind + ":" + c.Title)));
            log.AppendLine("doubles skipped: " + (ClipStore.Items.Count(c => c.Text == "LaunchPad clip test one") == 1 ? "yes" : "NO"));

            // paste into a test box: the pop-up's Paste (puts it on the clipboard, Ctrl+V into the window)
            var form = new Form { Text = "clip paste test", Size = new Size(400, 200), StartPosition = FormStartPosition.CenterScreen, TopMost = true };
            var box = new TextBox { Dock = DockStyle.Fill, Multiline = true };
            form.Controls.Add(box); form.Show(); Pump(300);
            Native.keybd_event(0x12, 0, 0, UIntPtr.Zero); Native.keybd_event(0x12, 0, 2, UIntPtr.Zero);   // tap Alt so Windows lets us take focus
            Native.SetForegroundWindow(form.Handle); box.Focus(); Pump(300);
            var two = ClipStore.Items.First(c => c.Text == "LaunchPad clip test two");
            int before = ClipStore.Items.Count;
            ClipWatcher.Paste(two, form.Handle, false).Wait(0); Pump(900);
            log.AppendLine("pasted into box: \"" + box.Text + "\" (want \"LaunchPad clip test two\")");
            log.AppendLine("own paste not saved again: " + (ClipStore.Items.Count == before ? "yes" : "NO"));
            // the pop-up opens under the typing cursor: ask where the caret is while the test box has focus
            var caret = ClipPopup.Caret();
            var boxAt = box.RectangleToScreen(box.ClientRectangle);
            log.AppendLine("caret found: " + (caret is Rectangle cr ? $"{cr.Location} (box is {boxAt.Location}, inside: {boxAt.Contains(cr.Location)})" : "NO"));
            // snippets: {clip1} = newest text clip
            log.AppendLine("{clip1} -> \"" + SnippetEngine.Fill("{clip1}") + "\"");
            form.Close();

            // imports (into the scratch store only)
            var cp = ClipImport.ClipboardPlusFolder();
            if (cp != null) { var r = ClipImport.FromClipboardPlus(cp); log.AppendLine($"Clipboard+ import: {r.added} added, {r.same} already there"); }
            var dt = ClipImport.DittoDb();
            if (dt != null) { var r = ClipImport.FromDitto(dt); log.AppendLine($"Ditto import: {r.added} added, {r.same} already there"); }
            var kinds = ClipStore.Items.GroupBy(c => (c.From == "" ? "test" : c.From) + " " + c.Kind).Select(g => $"{g.Key} {g.Count()}");
            log.AppendLine("by kind: " + string.Join(", ", kinds));
            log.AppendLine("starred from Ditto: " + ClipStore.Items.Count(c => c.Star));
            log.AppendLine("pictures readable: " + ClipStore.Items.Where(c => c.Kind == ClipKind.Image).Count(c => ClipStore.Picture(c) != null) + " of " + ClipStore.Items.Count(c => c.Kind == ClipKind.Image));
            ClipStore.Sort(); ClipStore.SaveNow();
            var dat = File.ReadAllBytes(Path.Combine(scratch, "clips.dat"));
            log.AppendLine($"history file locked: {Dpapi.IsLocked(dat)} ({dat.Length / 1024} KB)");
            log.AppendLine("test words readable in the file: " + (System.Text.Encoding.UTF8.GetString(dat).Contains("clip test") || System.Text.Encoding.Unicode.GetString(dat).Contains("clip test") ? "YES (bad)" : "no"));
            log.AppendLine("picture files locked: " + Directory.GetFiles(Path.Combine(scratch, "data")).All(f => Dpapi.IsLocked(File.ReadAllBytes(f))));
            ClipStore.Items = new(); ClipStore.Load();
            log.AppendLine($"opens again after locking: {ClipStore.Items.Count} clips, picture shows: {ClipStore.Items.Where(c => c.Kind == ClipKind.Image).Take(3).All(c => ClipStore.Picture(c, true) != null)}");
            // moving to another PC: export with a password, import into an empty history
            var exp = Path.Combine(Paths.Root, "build", "cliptest-export" + ClipTransfer.Ext);
            int exported = ClipTransfer.Export(exp, "test-password-1");
            var expBytes = File.ReadAllBytes(exp);
            log.AppendLine($"export: {exported} clips, {expBytes.Length / 1024} KB, test words readable: " + (System.Text.Encoding.UTF8.GetString(expBytes).Contains("clip test") ? "YES (bad)" : "no"));
            var keepItems = ClipStore.Items; var keepDir = ClipStore.Dir;
            ClipStore.Dir = scratch + "-other"; ClipStore.Items = new();
            log.AppendLine("wrong password opens it: " + (ClipTransfer.Import(exp, "nope-nope-1").added >= 0 ? "YES (bad)" : "no"));
            var imp = ClipTransfer.Import(exp, "test-password-1");
            log.AppendLine($"import on the other side: {imp.added} added (want {exported}), pictures show: {ClipStore.Items.Where(c => c.Kind == ClipKind.Image).Take(3).All(c => ClipStore.Picture(c, true) != null)}, text right: {ClipStore.Items.Any(c => c.Text == "LaunchPad clip test two")}");
            log.AppendLine("import again skips doubles: " + (ClipTransfer.Import(exp, "test-password-1").added == 0 ? "yes" : "NO"));
            try { Directory.Delete(ClipStore.Dir, true); } catch { }
            File.Delete(exp);
            ClipStore.Dir = keepDir; ClipStore.Items = keepItems;
        }
        catch (Exception ex) { log.AppendLine("ERROR " + ex); }
        try { if (saved != null) Clipboard.SetDataObject(saved, true); log.AppendLine(saved != null ? "your clipboard put back (checked: " + (Clipboard.ContainsText() || Clipboard.ContainsImage() || Clipboard.ContainsFileDropList()) + ")" : "clipboard was empty before, left as is"); } catch (Exception ex) { log.AppendLine("couldn't put clipboard back: " + ex.Message); }
        File.WriteAllText(Path.Combine(Paths.Root, "build", "cliptest.txt"), log.ToString());
    }

    /// <summary>Draws the clipboard pop-up in each look with made-up clips (never your real ones, nothing saved) into build\clips-*.png.</summary>
    static void ClipShot()
    {
        var log = new System.Text.StringBuilder();
        try
        {
            ClipStore.Settings = new ClipSettings();
            var np = @"C:\Windows\System32\notepad.exe";
            ClipStore.Items = new List<ClipItem>
            {
                new() { Kind = ClipKind.Text, Text = "The moon is a sickle tonight, hang the herbs to dry by the north window.", App = "Notepad", AppPath = np, At = DateTime.Now.AddMinutes(-2), Star = true },
                new() { Kind = ClipKind.Rich, Text = "Samhain altar list:\n• black candle\n• apples\n• mugwort\n• photos of the beloved dead", App = "Notepad", AppPath = np, At = DateTime.Now.AddMinutes(-9) },
                new() { Kind = ClipKind.Files, Files = new() { @"C:\Windows\explorer.exe", @"C:\Windows\notepad.exe" }, At = DateTime.Now.AddHours(-1) },
                new() { Kind = ClipKind.Text, Text = "https://example.org/a-very-long-link/to/some/page?with=parameters", At = DateTime.Now.AddHours(-3) },
                new() { Kind = ClipKind.Text, Text = "Thou art God. Thou art Goddess.", At = DateTime.Now.AddDays(-1) },
                new() { Kind = ClipKind.Text, Text = "rune list: fehu uruz thurisaz ansuz raidho kenaz", At = DateTime.Now.AddDays(-2) },
                new() { Kind = ClipKind.Text, Text = "Meeting notes – full moon circle at 9pm", At = DateTime.Now.AddDays(-4) },
            };
            Directory.CreateDirectory(Path.Combine(Paths.Root, "build"));
            bool keepDark = Theme.Dark;
            foreach (var dark in new[] { true, false })
                foreach (var style in new[] { "Cosmos", "Moon", "Plain" })
                {
                    Theme.Dark = dark;   // only for the picture, nothing saved
                    ClipStore.Settings.Style = style;
                    var f = new ClipPopup();
                    f.Show(); f.Refill();
                    if (style == "Cosmos") f.TestPick(3, 0, 4);   // multi-select look: three picked, in that order
                    Application.DoEvents();
                    using var bmp = new Bitmap(f.Width, f.Height);
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(Path.Combine(Paths.Root, "build", $"clips-{style}-{(dark ? "dark" : "light")}.png"));
                    f.Close(); log.AppendLine($"ok {style} {(dark ? "dark" : "light")}");
                }
            Theme.Dark = keepDark;
            ClipStore.Settings.Style = "Cosmos";
            foreach (var sz in new[] { new Size(1200, 760), new Size(640, 420) })
            {
                var f = new ClipPopup(); f.Size = sz; f.Show(); f.Refill(); Application.DoEvents();
                using var bmp = new Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(Path.Combine(Paths.Root, "build", $"clips-size-{sz.Width}.png"));
                f.Close(); log.AppendLine($"ok size {sz.Width}x{sz.Height}");
            }
            {   // right-click the sun/moon button must open the Theme window
                Theme.Dark = keepDark;
                var f = new ClipPopup(); f.Show(); Application.DoEvents();
                var pt = f.ThemeBtnCenter; IntPtr lp = (IntPtr)((pt.Y << 16) | (pt.X & 0xFFFF));
                Native.SendMessage(f.Handle, 0x204, (IntPtr)2, lp); Native.SendMessage(f.Handle, 0x205, IntPtr.Zero, lp);   // WM_RBUTTONDOWN/UP
                Application.DoEvents();
                log.AppendLine("right-click sun/moon opens Theme: " + (f.ThemesOpen ? "yes" : "NO"));
                foreach (var fm in Application.OpenForms.OfType<ThemeDialog>().ToList()) fm.Close();
                f.Close();
            }
            // reading what's on the clipboard right now (just the type, not the content)
            var d = Clipboard.GetDataObject();
            var c = d != null ? ClipWatcher.Read(d) : null;
            log.AppendLine("clipboard now: " + (c == null ? "nothing readable" : c.Kind.ToString()));
            if (c != null) foreach (var ext in new[] { ".png", ".rtf", ".html" }) try { File.Delete(c.DataPath(ext)); } catch { }
            log.AppendLine("moon tonight: " + ClipPopup.MoonName(ClipPopup.MoonPhase(DateTime.Now)) + $" ({ClipPopup.MoonPhase(DateTime.Now):0.00})");
            log.AppendLine("ditto db: " + (ClipImport.DittoDb() ?? "none") + " | clipboard+: " + (ClipImport.ClipboardPlusFolder() ?? "none"));
        }
        catch (Exception ex) { log.AppendLine("ERROR " + ex); }
        File.WriteAllText(Path.Combine(Paths.Root, "build", "clipshot.txt"), log.ToString());
    }

    /// <summary>Registers everything and writes a report (no window). --merge also merges Keyboard Launchpad's newest hotkeys.</summary>
    static void SelfTest(bool merge, string[] args2)
    {
        var store = HotkeyStore.Load();
        var sb = new System.Text.StringBuilder();
        using var mgr = new HotkeyManager();
        if (merge || !store.ImportedKlp)
        {
            var page = new HotkeysPage(store, mgr, () => store.Save());
            int n = page.Import(false);
            sb.AppendLine($"merged {n} from {KlpImport.FindFile()}");
        }
        mgr.Apply(store);
        sb.AppendLine("quick search: " + (mgr.SearchStatus == "" ? "ready on " + KeyNames.Combo(store.Search.Mods, store.Search.Key) : mgr.SearchStatus));
        try
        {
            QuickSearch.Store = store; Runner.Store = store;
            var all = QuickSearch.Everything();
            sb.AppendLine($"quick search finds {all.Count} things: " + string.Join(", ", all.GroupBy(f => f.Sub?.Split(' ')[0]).Select(g => $"{g.Key} {g.Count()}")));
            var ef = EverythingSearch.Instance.Find("LaunchPad.ico", 3);
            while (!ef.IsCompleted) { Application.DoEvents(); Thread.Sleep(10); }
            sb.AppendLine("everything: " + (EverythingSearch.Running ? "running" : "not running") + " -> " + string.Join(" | ", ef.Result.Select(r => r.path)));
            foreach (var q in new[] { "gma", "obs", "calc", "github.com" })
                sb.AppendLine($"  '{q}' -> " + string.Join(" | ", QuickSearch.Find(all, q).Take(4).Select(f => $"{f.Title} [{f.Sub}]")));
            var form = new SearchForm(); form.Popup();
            sb.AppendLine($"popup visible: {form.Visible}, at {form.Location}");
            if (args2.Contains("--shot"))
            {
                form.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<TextBox>()).First().Text = "gma";
                Application.DoEvents();
                using var bmp = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                bmp.Save(Path.Combine(Paths.Root, "build", "qs.png"));
                // a right-click menu like the Hotkeys one, to check its colors
                var m = new ContextMenuStrip();
                foreach (var t in new[] { "Edit", "Run it now", "Turn on / off", "Copy", "Delete" }) m.Items.Add(t);
                m.Items.Add(new ToolStripSeparator()); m.Items.Add(new ToolStripMenuItem("Snippets on") { Checked = true });
                Theme.Menu(m);
                m.Show(new Point(200, 200)); m.Items[1].Select(); Application.DoEvents(); Thread.Sleep(300); Application.DoEvents();
                using var mb = new Bitmap(m.Width, m.Height);
                using (var g = Graphics.FromImage(mb)) g.CopyFromScreen(m.Bounds.Location, Point.Empty, m.Size);
                mb.Save(Path.Combine(Paths.Root, "build", "menu.png"));
                m.Close();
            }
            form.Close();
        }
        catch (Exception ex) { sb.AppendLine("quick search ERROR: " + ex); }
        foreach (var w in Workspaces.OpenWindows()) sb.AppendLine($"window | {Path.GetFileName(w.Exe),-28} | {w.State,-9} | {w.Rect.Left},{w.Rect.Top} {w.Rect.Right - w.Rect.Left}x{w.Rect.Bottom - w.Rect.Top}{(w.AppId != "" ? " | app id " + w.AppId : "")}");
        foreach (var h in store.Hotkeys)
        {
            var wn = KeyNames.Warn(h.Mods, h.Key);
            if (wn.level > 0) sb.AppendLine($"warn{wn.level} | {h.DisplayName} | {wn.text}");
        }
        foreach (var h in store.Hotkeys)
        {
            mgr.Status.TryGetValue(h.Id, out var st);
            var acts = string.Join(" ; ", h.Actions.Select(a => a.Kind == ActionKind.PasteText ? "Paste text (hidden)" : a.Summary()));
            sb.AppendLine($"{h.Category,-8} | {h.DisplayName,-22} | {h.Combo,-22} | {(string.IsNullOrEmpty(st) ? "On" : st),-22} | {acts}");
        }
        File.WriteAllText(Path.Combine(Paths.Root, "selftest.txt"), sb.ToString());
    }
}
