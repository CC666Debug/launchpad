namespace LaunchPad;

/// <summary>Make profiles: each one is a set of categories that are on together. Switch from the Hotkeys tab, the tray or a hotkey.</summary>
class ProfilesDialog : ThemedDialog
{
    readonly HotkeyStore _store;
    readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    readonly CheckedListBox _cats = new() { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
    bool _filling;

    public ProfilesDialog(HotkeyStore store) : base("Profiles", 620, 420)
    {
        _store = store;
        Cancel.Visible = false; Ok.Text = "Done";
        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        var add = Theme.MakeButton("Add...", 80); var ren = Theme.MakeButton("Rename...", 95); var del = Theme.MakeButton("Delete", 75);
        btns.Controls.AddRange(new Control[] { add, ren, del });
        var left = new Panel { Dock = DockStyle.Left, Width = 280, Padding = new Padding(10, 10, 6, 0) };
        left.Controls.Add(_list); left.Controls.Add(btns);
        left.Controls.Add(new Label { Text = "Profiles", Dock = DockStyle.Top, Height = 24, Tag = "dim" });
        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 10, 10, 0) };
        right.Controls.Add(_cats);
        right.Controls.Add(new Label { Text = "Categories that are on in this profile", Dock = DockStyle.Top, Height = 24, Tag = "dim" });
        right.Controls.Add(new Label { Text = "Hotkeys in other categories wait until you switch back. \"All hotkeys\" turns everything on.", Dock = DockStyle.Bottom, Height = 40, Tag = "dim" });
        Controls.Add(right); Controls.Add(left); right.BringToFront();

        foreach (var c in store.AllCategories()) _cats.Items.Add(c);
        _list.SelectedIndexChanged += (s, e) => ShowCats();
        _cats.ItemCheck += (s, e) => BeginInvoke(SaveCats);   // CheckedItems updates after this event
        add.Click += (s, e) =>
        {
            var n = Ask("New profile", "");
            if (n == null) return;
            var p = new Profile { Name = n, Categories = store.AllCategories() };   // starts with everything on
            store.Profiles.Add(p); Fill(p.Id);
        };
        ren.Click += (s, e) => { var p = Cur; if (p == null) return; var n = Ask("Rename profile", p.Name); if (n != null) { p.Name = n; Fill(p.Id); } };
        _list.DoubleClick += (s, e) => ren.PerformClick();
        del.Click += (s, e) =>
        {
            var p = Cur; if (p == null) return;
            if (MessageBox.Show(this, $"Delete the profile \"{p.Name}\"? Your hotkeys stay.", "LaunchPad", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            store.Profiles.Remove(p);
            if (store.ActiveProfile == p.Id) store.ActiveProfile = "";
            Fill();
        };
        Fill(store.ActiveProfile);
    }

    Profile Cur => _list.SelectedIndex >= 0 && _list.SelectedIndex < _store.Profiles.Count ? _store.Profiles[_list.SelectedIndex] : null;

    void Fill(string select = null)
    {
        _list.Items.Clear();
        foreach (var p in _store.Profiles) _list.Items.Add(p.Name + (p.Id == _store.ActiveProfile ? "   (on now)" : ""));
        int i = _store.Profiles.FindIndex(p => p.Id == select);
        if (i >= 0) _list.SelectedIndex = i; else if (_list.Items.Count > 0) _list.SelectedIndex = 0; else ShowCats();
    }

    void ShowCats()
    {
        _filling = true;
        var p = Cur;
        _cats.Enabled = p != null;
        for (int i = 0; i < _cats.Items.Count; i++)
            _cats.SetItemChecked(i, p != null && p.Categories.Contains((string)_cats.Items[i], StringComparer.OrdinalIgnoreCase));
        _filling = false;
    }

    void SaveCats()
    {
        if (_filling || Cur is not { } p) return;
        p.Categories = _cats.CheckedItems.Cast<string>().ToList();
    }

    string Ask(string title, string start)
    {
        using var d = new ThemedDialog(title, 380, 130);
        var tb = new TextBox { Text = start, Dock = DockStyle.Top, Margin = new Padding(10) };
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 14, 12, 0) };
        p.Controls.Add(tb); d.Controls.Add(p); p.BringToFront();
        d.AcceptButton = d.Controls.OfType<FlowLayoutPanel>().First().Controls[1] as Button;
        d.Shown += (s, e) => { tb.Focus(); tb.SelectAll(); };
        if (d.ShowDialog(this) != DialogResult.OK) return null;
        var n = tb.Text.Trim();
        return n == "" ? null : n;
    }
}
