namespace LaunchPad;

/// <summary>Registers every hotkey with Windows and runs it when pressed.</summary>
sealed class HotkeyManager : NativeWindow, IDisposable
{
    readonly Dictionary<int, Hotkey> _byId = new();
    public readonly Dictionary<string, string> Status = new();   // hotkey Id -> problem text, empty = working
    int _next = 1;
    const int SearchId = 0xBFFF, ClipId = 0xBFFE;
    public string ClipStatus = "";   // empty = clipboard pop-up keys are working
    bool _clipOn;
    public string SearchStatus = "";   // empty = Quick Search keys are working
    bool _searchOn;

    public HotkeyManager() { CreateHandle(new CreateParams()); }

    public void Apply(HotkeyStore store)
    {
        foreach (var id in _byId.Keys) Native.UnregisterHotKey(Handle, id);
        _byId.Clear(); Status.Clear(); _next = 1;
        var seen = new Dictionary<(uint, uint), string>();
        foreach (var h in store.Hotkeys)
        {
            if (h.Key == 0) { Status[h.Id] = "No key"; continue; }
            if (!h.Enabled) { Status[h.Id] = "Off"; continue; }
            if (store.Paused) { Status[h.Id] = "Paused"; continue; }
            if (!store.InProfile(h)) { Status[h.Id] = "Not in this profile"; continue; }
            if (seen.TryGetValue((h.Mods, h.Key), out var other)) { Status[h.Id] = "Same keys as " + other; continue; }
            int id = _next++;
            if (Native.RegisterHotKey(Handle, id, h.Mods | Native.MOD_NOREPEAT, h.Key))
            {
                _byId[id] = h; seen[(h.Mods, h.Key)] = h.DisplayName;
                var warn = KeyNames.Warn(h.Mods, h.Key);
                Status[h.Id] = h.Actions.Any(a => a.NeedsSetup) ? "Needs setup" : h.Actions.Any(Missing) ? "Can't find the file"
                    : warn.level == 2 ? "Heads-up: takes over Windows' shortcut" : "";
            }
            else Status[h.Id] = "In use by another app";
        }
        // Quick Search's own keys
        if (_searchOn) { Native.UnregisterHotKey(Handle, SearchId); _searchOn = false; }
        var q = store.Search;
        SearchStatus = "";
        if (q.Enabled && q.Key != 0)
        {
            if (seen.TryGetValue((q.Mods, q.Key), out var o)) SearchStatus = "same keys as " + o;
            else if (Native.RegisterHotKey(Handle, SearchId, q.Mods | Native.MOD_NOREPEAT, q.Key)) _searchOn = true;
            else SearchStatus = "in use by another app";
        }
        // clipboard pop-up keys
        if (_clipOn) { Native.UnregisterHotKey(Handle, ClipId); _clipOn = false; }
        var c = store.Clips;
        ClipStatus = "";
        if (c.Enabled && c.Key != 0)
        {
            if (seen.TryGetValue((c.Mods, c.Key), out var o2)) ClipStatus = "same keys as " + o2;
            else if (q.Enabled && q.Mods == c.Mods && q.Key == c.Key) ClipStatus = "same keys as Quick Search";
            else if (Native.RegisterHotKey(Handle, ClipId, c.Mods | Native.MOD_NOREPEAT, c.Key)) _clipOn = true;
            else ClipStatus = "in use by another app";
        }
    }

    static bool Missing(HotAction a)
    {
        if (a.Kind is not (ActionKind.Open or ActionKind.PasteImage)) return false;
        var t = Environment.ExpandEnvironmentVariables(a.Target ?? "").Trim().Trim('"');
        return Path.IsPathRooted(t) && !File.Exists(t) && !Directory.Exists(t);
    }

    /// <summary>Let go of every key for a moment (while editing a hotkey).</summary>
    public void Suspend()
    {
        foreach (var id in _byId.Keys) Native.UnregisterHotKey(Handle, id);
        _byId.Clear();
        if (_searchOn) { Native.UnregisterHotKey(Handle, SearchId); _searchOn = false; }
        if (_clipOn) { Native.UnregisterHotKey(Handle, ClipId); _clipOn = false; }
    }

    public bool AnyBlocked => Status.Values.Any(v => v == "In use by another app") || SearchStatus == "in use by another app" || ClipStatus == "in use by another app";

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY && (int)m.WParam == SearchId) { QuickSearch.Show(); return; }
        if (m.Msg == Native.WM_HOTKEY && (int)m.WParam == ClipId) { ClipPopup.Show2(); return; }
        if (m.Msg == Native.WM_HOTKEY && _byId.TryGetValue((int)m.WParam, out var hk))
        {
            _ = Runner.Run(hk);
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_searchOn) Native.UnregisterHotKey(Handle, SearchId);
        if (_clipOn) Native.UnregisterHotKey(Handle, ClipId);
        foreach (var id in _byId.Keys) Native.UnregisterHotKey(Handle, id);
        _byId.Clear();
        DestroyHandle();
    }
}
