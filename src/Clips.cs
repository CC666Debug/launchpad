using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LaunchPad;

public enum ClipKind { Text, Rich, Image, Files }

/// <summary>One thing you copied.</summary>
public class ClipItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ClipKind Kind { get; set; }
    public string Text { get; set; } = "";           // plain text (for Rich too), or nothing for pictures
    public List<string> Files { get; set; } = new();  // copied files and folders (only their paths are kept)
    public bool HasRtf { get; set; }                  // formatted text kept in Clips\data\<id>.rtf
    public bool HasHtml { get; set; }                 // web formatting kept in Clips\data\<id>.html
    public int ImgW { get; set; }
    public int ImgH { get; set; }                     // pictures: Clips\data\<id>.png
    public string Hash { get; set; } = "";
    public DateTime At { get; set; } = DateTime.Now;  // last copied or pasted
    public DateTime First { get; set; } = DateTime.Now;
    public string App { get; set; } = "";             // program it came from (name)
    public string AppPath { get; set; } = "";         // program's exe, for its icon
    public bool Star { get; set; }                    // starred: kept forever, shown first
    public string From { get; set; } = "";            // "", "Clipboard+", "Ditto" for imported clips

    public string DataPath(string ext) => Path.Combine(ClipStore.DataDir, Id + ext);

    /// <summary>One line to show in lists.</summary>
    [JsonIgnore]
    public string Title => Kind switch
    {
        ClipKind.Image => $"Picture  {ImgW} × {ImgH}",
        ClipKind.Files => Files.Count == 1 ? Path.GetFileName(Files[0].TrimEnd('\\')) is { Length: > 0 } n ? n : Files[0]
                                           : $"{Files.Count} files: " + string.Join(", ", Files.Take(3).Select(f => Path.GetFileName(f.TrimEnd('\\')))),
        _ => OneLine(Text)
    };

    public static string OneLine(string s)
    {
        s = (s ?? "").Replace("\r", "").Replace('\t', ' ').Trim();
        var lines = s.Split('\n').Select(l => l.Trim()).Where(l => l != "");
        var one = string.Join("  ⏎ ", lines);
        return one.Length > 300 ? one[..300] + "…" : one;
    }

    /// <summary>What search looks through.</summary>
    [JsonIgnore] public string SearchText => Kind == ClipKind.Files ? string.Join(" ", Files) : Kind == ClipKind.Image ? "picture image " + App : Text;
}

/// <summary>Clipboard history settings (saved with the hotkeys).</summary>
public class ClipSettings
{
    public bool Enabled { get; set; } = true;
    public uint Mods { get; set; } = Native.MOD_WIN;   // Win + F2: what Clipboard+ used on this PC
    public uint Key { get; set; } = 0x71;              // F2
    public int MaxItems { get; set; } = 1000;          // starred clips don't count
    public int KeepDays { get; set; } = 0;             // 0 = keep until there are too many
    public bool SkipDuplicates { get; set; } = true;   // copying the same thing again moves it to the top
    public bool AppIcons { get; set; } = true;
    public string Style { get; set; } = "Cosmos";      // pop-up look: Cosmos, Moon, Plain
    public bool PasteNow { get; set; } = true;         // Enter pastes into the window you were in (off: only copies)
    public bool Imported { get; set; }                 // first start brought in Clipboard+ / Ditto history already
    public bool AtCaret { get; set; } = true;          // open under the typing cursor when you're in a text box
    public int PopX { get; set; } = int.MinValue;      // where you last dragged it (used when not typing in a box)
    public int PopY { get; set; } = int.MinValue;
    public int PopW { get; set; }                      // size you last stretched it to (0 = normal)
    public int PopH { get; set; }
    public List<string> IgnoreApps { get; set; } = new()
    {   // password managers: what they copy never gets saved
        "keepass.exe", "keepassxc.exe", "1password.exe", "bitwarden.exe", "lastpass.exe", "dashlane.exe", "enpass.exe", "nordpass.exe", "proton pass.exe", "protonpass.exe"
    };
}

/// <summary>The saved history: Clips\clips.dat plus pictures/formatting in Clips\data — all locked with your Windows login (Dpapi).</summary>
static class ClipStore
{
    public static string Dir = Path.Combine(Paths.Root, "Clips");   // (a test can point it somewhere else)
    public static string DataDir => Path.Combine(Dir, "data");
    static string File1 => Path.Combine(Dir, "clips.dat");       // locked
    static string OldPlain => Path.Combine(Dir, "clips.json");   // before 2.7.3: not locked (locked + removed on first start)
    static readonly JsonSerializerOptions Opts = new() { Converters = { new JsonStringEnumConverter() } };

    public static List<ClipItem> Items = new();
    public static ClipSettings Settings = new();
    public static event Action Changed;
    static System.Windows.Forms.Timer _saveTimer;

    public static void Load()
    {
        bool fromPlain = false;
        try
        {
            if (File.Exists(File1)) Items = JsonSerializer.Deserialize<List<ClipItem>>(Dpapi.Unlock(File.ReadAllBytes(File1)), Opts) ?? new();
            else if (File.Exists(OldPlain)) { Items = JsonSerializer.Deserialize<List<ClipItem>>(File.ReadAllText(OldPlain), Opts) ?? new(); fromPlain = true; }
            else Items = new();
        }
        catch { Items = new(); _loadFailed = File.Exists(File1); }
        Sort();
        LockOldFiles(fromPlain);
    }

    /// <summary>Save a moment later (many copies in a row = one write).</summary>
    public static void SaveSoon()
    {
        if (_saveTimer == null)
        {
            _saveTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); SaveNow(); };
        }
        _saveTimer.Stop(); _saveTimer.Start();
        Changed?.Invoke();
    }

    static bool _loadFailed;   // a locked file we couldn't open (another Windows account?): never overwrite it

    public static void SaveNow()
    {
        if (_loadFailed) return;
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = File1 + ".tmp";
            File.WriteAllBytes(tmp, Dpapi.Lock(JsonSerializer.SerializeToUtf8Bytes(Items, Opts)));
            File.Move(tmp, File1, true);
        }
        catch { }
    }

    /// <summary>Lock anything still plain from before: the old clips.json and every picture/formatting file.</summary>
    static void LockOldFiles(bool fromPlain)
    {
        try
        {
            if (Directory.Exists(DataDir))
                foreach (var f in Directory.GetFiles(DataDir))
                {
                    var b = File.ReadAllBytes(f);
                    if (!Dpapi.IsLocked(b)) { File.WriteAllBytes(f + ".tmp", Dpapi.Lock(b)); File.Move(f + ".tmp", f, true); }
                }
            if (fromPlain)
            {
                SaveNow();
                if (File.Exists(File1)) { File.Delete(OldPlain); foreach (var old in Directory.GetFiles(Dir, "clips.*.json")) File.Delete(old); }
            }
        }
        catch { }
    }

    // pictures and formatting: always written locked, read back unlocked
    public static void WriteBytes(ClipItem c, string ext, byte[] b) { Directory.CreateDirectory(DataDir); File.WriteAllBytes(c.DataPath(ext), Dpapi.Lock(b)); }
    public static void WriteText(ClipItem c, string ext, string s) => WriteBytes(c, ext, Encoding.UTF8.GetBytes(s ?? ""));
    public static byte[] ReadBytes(ClipItem c, string ext)
    {
        try
        {
            var p = c.DataPath(ext);
            if (!File.Exists(p)) return null;
            var b = File.ReadAllBytes(p);
            return Dpapi.IsLocked(b) ? Dpapi.Unlock(b) : b;
        }
        catch { return null; }
    }

    /// <summary>Starred first, then newest.</summary>
    public static void Sort() => Items = Items.OrderByDescending(c => c.Star).ThenByDescending(c => c.At).ToList();

    public static string HashOf(ClipKind k, string text, IEnumerable<string> files, byte[] bytes)
    {
        using var sha = SHA256.Create();
        var head = Encoding.UTF8.GetBytes(k + "|" + (k == ClipKind.Files ? string.Join("\n", files) : text ?? ""));
        sha.TransformBlock(head, 0, head.Length, null, 0);
        if (bytes != null) sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash);
    }

    /// <summary>Add a new clip (or move the same one to the top).</summary>
    public static ClipItem Add(ClipItem c)
    {
        if (Settings.SkipDuplicates)
        {
            var same = Items.FirstOrDefault(x => x.Hash == c.Hash);
            if (same != null)
            {
                same.At = c.At; if (c.App != "") { same.App = c.App; same.AppPath = c.AppPath; }
                DeleteData(c);   // the new copy's files aren't needed
                Sort(); SaveSoon();
                return same;
            }
        }
        Items.Insert(0, c);
        Trim(); Sort(); SaveSoon();
        return c;
    }

    /// <summary>Keep within the limits you set. Starred clips always stay.</summary>
    public static void Trim()
    {
        var s = Settings;
        var drop = new List<ClipItem>();
        if (s.KeepDays > 0) drop.AddRange(Items.Where(c => !c.Star && c.At < DateTime.Now.AddDays(-s.KeepDays)));
        var normal = Items.Where(c => !c.Star && !drop.Contains(c)).OrderByDescending(c => c.At).ToList();
        if (s.MaxItems > 0 && normal.Count > s.MaxItems) drop.AddRange(normal.Skip(s.MaxItems));
        foreach (var d in drop) { Items.Remove(d); DeleteData(d); }
    }

    public static void Delete(IEnumerable<ClipItem> list)
    {
        foreach (var c in list.ToList()) { Items.Remove(c); DeleteData(c); }
        SaveSoon();
    }

    static void DeleteData(ClipItem c)
    {
        foreach (var ext in new[] { ".png", ".rtf", ".html" })
            try { var p = c.DataPath(ext); if (File.Exists(p)) File.Delete(p); } catch { }
    }

    public static void ClearAll(bool keepStarred)
    {
        Delete(Items.Where(c => !keepStarred || !c.Star));
    }

    public static string ReadData(ClipItem c, string ext) => ReadBytes(c, ext) is { } b ? Encoding.UTF8.GetString(b) : null;

    static readonly Dictionary<string, Image> _thumbs = new();
    /// <summary>Picture of an image clip (cached, small).</summary>
    public static Image Picture(ClipItem c, bool full = false)
    {
        if (c.Kind != ClipKind.Image) return null;
        var key = c.Id + (full ? "F" : "T");
        if (_thumbs.TryGetValue(key, out var img)) return img;
        try
        {
            using var ms = new MemoryStream(ReadBytes(c, ".png"));
            using var src = Image.FromStream(ms);
            int max = full ? 900 : 120;
            double k = Math.Min(1.0, Math.Min((double)max / src.Width, (double)max / src.Height));
            img = new Bitmap(src, Math.Max(1, (int)(src.Width * k)), Math.Max(1, (int)(src.Height * k)));
        }
        catch { img = null; }
        if (_thumbs.Count > 200) _thumbs.Clear();
        _thumbs[key] = img;
        return img;
    }
}

/// <summary>Listens for copies (Windows tells us each time the clipboard changes) and saves them.</summary>
sealed class ClipWatcher : NativeWindow, IDisposable
{
    const int WM_CLIPBOARDUPDATE = 0x031D;
    public static int IgnoreNext;   // our own pastes: don't save them again
    readonly System.Windows.Forms.Timer _settle = new() { Interval = 120 };
    bool _on;

    public ClipWatcher()
    {
        CreateHandle(new CreateParams());
        _settle.Tick += (s, e) => { _settle.Stop(); Capture(); };
        Refresh();
    }

    public void Refresh()
    {
        bool want = ClipStore.Settings.Enabled;
        if (want && !_on) _on = AddClipboardFormatListener(Handle);
        else if (!want && _on) { RemoveClipboardFormatListener(Handle); _on = false; }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE)
        {
            if (IgnoreNext > 0) { IgnoreNext--; return; }
            _settle.Stop(); _settle.Start();   // programs often change the clipboard several times in a row: wait till it settles
            return;
        }
        base.WndProc(ref m);
    }

    static string OwnerExe()
    {
        try
        {
            var h = GetClipboardOwner();
            if (h == IntPtr.Zero) h = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(h, out int pid);
            if (pid == Environment.ProcessId) return "";
            var ph = Native.OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (ph == IntPtr.Zero) return "";
            try { var sb = new StringBuilder(1024); int n = sb.Capacity; return Native.QueryFullProcessImageName(ph, 0, sb, ref n) ? sb.ToString() : ""; }
            finally { Native.CloseHandle(ph); }
        }
        catch { return ""; }
    }

    /// <summary>Programs can ask clipboard tools to skip what they copy (password managers do).</summary>
    static bool Private()
    {
        foreach (var name in new[] { "ExcludeClipboardContentFromMonitorProcessing", "Clipboard Viewer Ignore" })
            if (IsClipboardFormatAvailable(RegisterClipboardFormat(name))) return true;
        uint can = RegisterClipboardFormat("CanIncludeInClipboardHistory");
        if (IsClipboardFormatAvailable(can))
            try
            {
                if (Clipboard.GetData("CanIncludeInClipboardHistory") is MemoryStream ms && ms.Length >= 4 && BitConverter.ToInt32(ms.ToArray(), 0) == 0) return true;
            }
            catch { }
        return false;
    }

    void Capture()
    {
        if (!ClipStore.Settings.Enabled) return;
        try
        {
            if (Private()) return;
            var exe = OwnerExe();
            var app = exe == "" ? "" : Path.GetFileName(exe);
            if (app != "" && ClipStore.Settings.IgnoreApps.Any(a => string.Equals(a, app, StringComparison.OrdinalIgnoreCase))) return;

            IDataObject d = null;
            for (int i = 0; i < 5 && d == null; i++) { try { d = Clipboard.GetDataObject(); } catch { Thread.Sleep(40); } }
            if (d == null) return;
            var c = Read(d);
            if (c == null) return;
            c.AppPath = exe; c.App = exe == "" ? "" : Pretty(exe);
            var kept = ClipStore.Add(c);
            ClipPopup.Refresh();
        }
        catch { }
    }

    /// <summary>Program's friendly name ("Firefox", "Notepad") from its file details.</summary>
    public static string Pretty(string exe)
    {
        try
        {
            var d = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileDescription;
            if (!string.IsNullOrWhiteSpace(d) && d.Length < 40) return d.Trim();
        }
        catch { }
        return Path.GetFileNameWithoutExtension(exe);
    }

    /// <summary>Turn what's on the clipboard into a clip (text, formatted text, picture or files).</summary>
    public static ClipItem Read(IDataObject d)
    {
        var c = new ClipItem();
        if (d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            c.Kind = ClipKind.Files; c.Files = files.ToList();
            c.Hash = ClipStore.HashOf(c.Kind, null, c.Files, null);
            return c;
        }
        string text = null;
        try { if (d.GetDataPresent(DataFormats.UnicodeText)) text = d.GetData(DataFormats.UnicodeText) as string; } catch { }
        if (string.IsNullOrEmpty(text)) try { if (d.GetDataPresent(DataFormats.Text)) text = d.GetData(DataFormats.Text) as string; } catch { }
        if (!string.IsNullOrEmpty(text))
        {
            if (text.Length > 4_000_000) return null;   // huge: not worth keeping
            c.Text = text; c.Kind = ClipKind.Text;
            string rtf = null, html = null;
            try { if (d.GetDataPresent(DataFormats.Rtf)) rtf = d.GetData(DataFormats.Rtf) as string; } catch { }
            try { if (d.GetDataPresent(DataFormats.Html)) html = d.GetData(DataFormats.Html) as string; } catch { }
            c.Hash = ClipStore.HashOf(ClipKind.Text, text, null, null);   // same words = same clip, whatever the formatting
            Directory.CreateDirectory(ClipStore.DataDir);
            if (!string.IsNullOrEmpty(rtf) && rtf.Length < 8_000_000) { ClipStore.WriteText(c, ".rtf", rtf); c.HasRtf = true; c.Kind = ClipKind.Rich; }
            if (!string.IsNullOrEmpty(html) && html.Length < 8_000_000) { ClipStore.WriteText(c, ".html", html); c.HasHtml = true; c.Kind = ClipKind.Rich; }
            return c;
        }
        Image img = null;
        try { if (d.GetDataPresent("PNG") && d.GetData("PNG") is MemoryStream ps) img = Image.FromStream(ps); } catch { }
        if (img == null) try { if (d.GetDataPresent(DataFormats.Bitmap)) img = d.GetData(DataFormats.Bitmap) as Image; } catch { }
        if (img != null)
        {
            using var ms = new MemoryStream();
            img.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            var bytes = ms.ToArray();
            if (bytes.Length > 60_000_000) return null;
            c.Kind = ClipKind.Image; c.ImgW = img.Width; c.ImgH = img.Height;
            c.Hash = ClipStore.HashOf(c.Kind, null, null, bytes);
            Directory.CreateDirectory(ClipStore.DataDir);
            ClipStore.WriteBytes(c, ".png", bytes);
            img.Dispose();
            return c;
        }
        return null;
    }

    /// <summary>Put a clip back on the clipboard (plain = text only, no formatting).</summary>
    public static bool Put(ClipItem c, bool plain)
    {
        var d = new DataObject();
        switch (c.Kind)
        {
            case ClipKind.Files:
                var there = c.Files.Where(f => File.Exists(f) || Directory.Exists(f)).ToArray();
                if (there.Length == 0) { Tray.Tip("LaunchPad", "Those files aren't there anymore (moved or deleted).", true); return false; }
                if (plain) d.SetText(string.Join(Environment.NewLine, there));
                else { var sc = new StringCollection(); sc.AddRange(there); d.SetFileDropList(sc); d.SetText(string.Join(Environment.NewLine, there)); }
                break;
            case ClipKind.Image:
                var img = new Bitmap(new MemoryStream(ClipStore.ReadBytes(c, ".png")));
                d.SetImage(img);
                break;
            default:
                d.SetText(c.Text, TextDataFormat.UnicodeText);
                if (!plain)
                {
                    if (c.HasRtf && ClipStore.ReadData(c, ".rtf") is { } rtf) d.SetData(DataFormats.Rtf, rtf);
                    if (c.HasHtml && ClipStore.ReadData(c, ".html") is { } html) d.SetData(DataFormats.Html, html);
                }
                break;
        }
        for (int i = 0; i < 5; i++)
        {
            try { IgnoreNext = 1; Clipboard.SetDataObject(d, true); return true; }
            catch { IgnoreNext = 0; Thread.Sleep(50); }
        }
        return false;
    }

    /// <summary>Put it on the clipboard, go back to the window you were in, press Ctrl+V there.</summary>
    public static async Task Paste(ClipItem c, IntPtr target, bool plain)
    {
        if (!Put(c, plain)) return;
        c.At = DateTime.Now; ClipStore.Sort(); ClipStore.SaveSoon();
        if (!ClipStore.Settings.PasteNow || target == IntPtr.Zero) return;
        Native.SetForegroundWindow(target);
        await Task.Delay(90);
        // let go of any keys still held from the pop-up (Ctrl from Ctrl+1, Shift from Shift+Enter)
        Native.SendKeys(new[] { Native.Key(0x10, true), Native.Key(0x12, true), Native.Key(0x11, false), Native.Key(0x56, false), Native.Key(0x56, true), Native.Key(0x11, true) });
    }

    public void Dispose()
    {
        if (_on) RemoveClipboardFormatListener(Handle);
        _on = false;
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)] static extern bool AddClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll", SetLastError = true)] static extern bool RemoveClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
}
