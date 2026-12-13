using System.Runtime.InteropServices;
using System.Text;

namespace LaunchPad;

/// <summary>Brings in clips saved by Clipboard+ (CFi ShellToys) and Ditto. Their own files are only read, never changed.</summary>
static class ClipImport
{
    public static string ClipboardPlusFolder()
    {
        var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CFi ShellToys", "Clipboard");
        return Directory.Exists(d) ? d : null;
    }

    public static string DittoDb()
    {
        var spots = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ditto", "Ditto.db"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ditto", "Ditto.db"),
        };
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            try
            {
                var dir = Path.Combine(root, "Ditto");
                if (Directory.Exists(dir)) spots.AddRange(Directory.EnumerateFiles(dir, "Ditto.db", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }));
            }
            catch { }
        return spots.Where(File.Exists).OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
    }

    static (int, int) AddAll(List<ClipItem> found)
    {
        int added = 0, same = 0;
        var have = new HashSet<string>(ClipStore.Items.Select(c => c.Hash));
        foreach (var c in found.OrderBy(c => c.At))
        {
            if (have.Contains(c.Hash)) { same++; DropData(c); continue; }
            have.Add(c.Hash); ClipStore.Items.Add(c); added++;
        }
        return (added, same);
    }

    static void DropData(ClipItem c) { foreach (var e in new[] { ".png", ".rtf", ".html" }) try { File.Delete(c.DataPath(e)); } catch { } }

    // ---------- Clipboard+ ----------
    // Each clip is ~yyyyMMddHHmmssfff.* : .dat = window title (app.exe) / program path / MD5,
    // plus the content in .txt (text), .rtf, .bmp (picture) or .hdr (copied files, one per line).
    public static (int added, int same) FromClipboardPlus(string dir)
    {
        var found = new List<ClipItem>();
        Directory.CreateDirectory(ClipStore.DataDir);
        foreach (var g in Directory.GetFiles(dir).GroupBy(Path.GetFileNameWithoutExtension))
        {
            var files = g.ToDictionary(f => Path.GetExtension(f).ToLowerInvariant());
            if (!files.Keys.Any(k => k is ".txt" or ".rtf" or ".bmp" or ".hdr")) continue;   // header only: the clip itself is gone
            var c = new ClipItem { From = "Clipboard+" };
            var stamp = g.Key.TrimStart('~');
            if (DateTime.TryParseExact(stamp, "yyyyMMddHHmmssfff", null, System.Globalization.DateTimeStyles.None, out var t)) c.At = c.First = t;
            if (files.TryGetValue(".dat", out var dat))
                try
                {
                    var lines = File.ReadAllLines(dat, Encoding.Default);
                    if (lines.Length > 1 && lines[1].EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { c.AppPath = lines[1]; c.App = ClipWatcher.Pretty(lines[1]); }
                }
                catch { }
            try
            {
                if (files.TryGetValue(".hdr", out var hdr))
                {
                    c.Kind = ClipKind.Files;
                    c.Files = File.ReadAllText(hdr).Split(new[] { "\r\n", "\n", "\0" }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 2).ToList();
                    if (c.Files.Count == 0) continue;
                    c.Hash = ClipStore.HashOf(c.Kind, null, c.Files, null);
                }
                else if (files.TryGetValue(".bmp", out var bmp))
                {
                    using var img = Image.FromFile(bmp);
                    using var ms = new MemoryStream();
                    img.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    var bytes = ms.ToArray();
                    c.Kind = ClipKind.Image; c.ImgW = img.Width; c.ImgH = img.Height;
                    c.Hash = ClipStore.HashOf(c.Kind, null, null, bytes);
                    File.WriteAllBytes(c.DataPath(".png"), bytes);
                }
                else
                {
                    string text = files.TryGetValue(".txt", out var txt) ? ReadText(txt) : null;
                    if (files.TryGetValue(".rtf", out var rtf))
                    {
                        var r = File.ReadAllText(rtf, Encoding.Default);
                        if (string.IsNullOrEmpty(text)) text = RtfToText(r);
                        File.WriteAllText(c.DataPath(".rtf"), r); c.HasRtf = true;
                    }
                    if (string.IsNullOrEmpty(text)) { DropData(c); continue; }
                    c.Text = text; c.Kind = c.HasRtf ? ClipKind.Rich : ClipKind.Text;
                    c.Hash = ClipStore.HashOf(ClipKind.Text, text, null, null);
                }
                found.Add(c);
            }
            catch { DropData(c); }
        }
        return AddAll(found);
    }

    static string ReadText(string path)
    {
        var b = File.ReadAllBytes(path);
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
        if (b.Length > 3 && b[1] == 0 && b[3] == 0) return Encoding.Unicode.GetString(b);
        return Encoding.Default.GetString(b);
    }

    static string RtfToText(string rtf)
    {
        try { using var box = new RichTextBox { Rtf = rtf }; return box.Text; } catch { return null; }
    }

    // ---------- Ditto ----------
    // Ditto.db is SQLite: Main (lID, lDate unix time, mText, stickyClipOrder...) and Data (lParentID, strClipBoardFormat, ooData blob).
    // Read with winsqlite3.dll, which comes with Windows (nothing extra to install).
    public static (int added, int same) FromDitto(string db)
    {
        var found = new List<ClipItem>();
        Directory.CreateDirectory(ClipStore.DataDir);
        // copy first: Ditto may have it open, and this way it's never touched
        var copy = Path.Combine(Path.GetTempPath(), "LaunchPad-ditto-" + Guid.NewGuid().ToString("N") + ".db");
        File.Copy(db, copy, true);
        try
        {
            using var sql = new Sqlite(copy);
            var mains = new Dictionary<long, (long date, string text, bool sticky)>();
            bool hasSticky = sql.Columns("Main").Contains("stickyClipOrder");
            foreach (var r in sql.Rows("SELECT lID, lDate, mText" + (hasSticky ? ", stickyClipOrder" : ", 0") + " FROM Main WHERE bIsGroup = 0 OR bIsGroup IS NULL"))
                mains[(long)r[0]] = ((long)(r[1] ?? 0L), r[2] as string ?? "", r[3] is double d ? d != 0 && d > -2147483647 : r[3] is long l && l != 0 && l > -2147483647);
            var data = new Dictionary<long, Dictionary<string, byte[]>>();
            foreach (var r in sql.Rows("SELECT lParentID, strClipBoardFormat, ooData FROM Data"))
            {
                if (r[0] is not long pid || r[1] is not string fmt || r[2] is not byte[] blob) continue;
                if (!data.TryGetValue(pid, out var m)) data[pid] = m = new();
                m[fmt] = blob;
            }
            foreach (var (id, main) in mains)
            {
                var c = new ClipItem { From = "Ditto", Star = main.sticky };
                c.At = c.First = DateTimeOffset.FromUnixTimeSeconds(main.date).LocalDateTime;
                data.TryGetValue(id, out var f); f ??= new();
                try
                {
                    if (f.TryGetValue("CF_HDROP", out var drop) && Hdrop(drop) is { Count: > 0 } paths)
                    {
                        c.Kind = ClipKind.Files; c.Files = paths;
                        c.Hash = ClipStore.HashOf(c.Kind, null, paths, null);
                    }
                    else if (!f.ContainsKey("CF_UNICODETEXT") && (f.ContainsKey("PNG") || f.ContainsKey("CF_DIB")))
                    {   // a picture (Ditto's text column only holds a label for these)
                        using var img = f.TryGetValue("PNG", out var png) ? Image.FromStream(new MemoryStream(png)) : Dib(f["CF_DIB"]);
                        if (img == null) continue;
                        using var ms = new MemoryStream(); img.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                        var bytes = ms.ToArray();
                        c.Kind = ClipKind.Image; c.ImgW = img.Width; c.ImgH = img.Height;
                        c.Hash = ClipStore.HashOf(c.Kind, null, null, bytes);
                        File.WriteAllBytes(c.DataPath(".png"), bytes);
                    }
                    else if (f.TryGetValue("CF_UNICODETEXT", out var ut) || !string.IsNullOrEmpty(main.text))
                    {
                        var text = ut != null ? Encoding.Unicode.GetString(ut).TrimEnd('\0') : main.text;
                        if (string.IsNullOrEmpty(text)) continue;
                        c.Text = text; c.Kind = ClipKind.Text;
                        if (f.TryGetValue("Rich Text Format", out var rtf)) { File.WriteAllText(c.DataPath(".rtf"), Encoding.Default.GetString(rtf).TrimEnd('\0')); c.HasRtf = true; c.Kind = ClipKind.Rich; }
                        if (f.TryGetValue("HTML Format", out var html)) { File.WriteAllText(c.DataPath(".html"), Encoding.UTF8.GetString(html).TrimEnd('\0')); c.HasHtml = true; c.Kind = ClipKind.Rich; }
                        c.Hash = ClipStore.HashOf(ClipKind.Text, text, null, null);
                    }
                    else if (f.TryGetValue("PNG", out var png) || f.TryGetValue("CF_DIB", out _))
                    {
                        using var img = png != null ? Image.FromStream(new MemoryStream(png)) : Dib(f["CF_DIB"]);
                        if (img == null) continue;
                        using var ms = new MemoryStream(); img.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                        var bytes = ms.ToArray();
                        c.Kind = ClipKind.Image; c.ImgW = img.Width; c.ImgH = img.Height;
                        c.Hash = ClipStore.HashOf(c.Kind, null, null, bytes);
                        File.WriteAllBytes(c.DataPath(".png"), bytes);
                    }
                    else continue;
                    found.Add(c);
                }
                catch { DropData(c); }
            }
        }
        finally { try { File.Delete(copy); } catch { } }
        return AddAll(found);
    }

    /// <summary>CF_HDROP: DROPFILES header, then a list of paths.</summary>
    static List<string> Hdrop(byte[] b)
    {
        if (b.Length < 20) return new();
        int off = BitConverter.ToInt32(b, 0); bool wide = BitConverter.ToInt32(b, 16) != 0;
        var s = wide ? Encoding.Unicode.GetString(b, off, b.Length - off) : Encoding.Default.GetString(b, off, b.Length - off);
        return s.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    /// <summary>CF_DIB (a bitmap without its file header) → picture.</summary>
    static Image Dib(byte[] dib)
    {
        int headerSize = BitConverter.ToInt32(dib, 0), bits = BitConverter.ToInt16(dib, 14), colors = BitConverter.ToInt32(dib, 32);
        if (colors == 0 && bits <= 8) colors = 1 << bits;
        int comp = BitConverter.ToInt32(dib, 16);
        int pixelsAt = 14 + headerSize + colors * 4 + (comp == 3 && headerSize == 40 ? 12 : 0);
        var file = new byte[14 + dib.Length];
        file[0] = (byte)'B'; file[1] = (byte)'M';
        BitConverter.GetBytes(file.Length).CopyTo(file, 2);
        BitConverter.GetBytes(pixelsAt).CopyTo(file, 10);
        dib.CopyTo(file, 14);
        return Image.FromStream(new MemoryStream(file));
    }

    /// <summary>Tiny read-only SQLite reader on Windows' own winsqlite3.dll.</summary>
    sealed class Sqlite : IDisposable
    {
        IntPtr _db;
        public Sqlite(string path)
        {
            if (sqlite3_open_v2(Encoding.UTF8.GetBytes(path + "\0"), out _db, 1 /* READONLY */, IntPtr.Zero) != 0) throw new IOException("Couldn't open the Ditto database.");
        }

        public HashSet<string> Columns(string table) => Rows($"PRAGMA table_info({table})").Select(r => r[1] as string).Where(s => s != null).ToHashSet(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<object[]> Rows(string q)
        {
            if (sqlite3_prepare_v2(_db, Encoding.UTF8.GetBytes(q + "\0"), -1, out var st, IntPtr.Zero) != 0) throw new IOException("Database query failed: " + q);
            try
            {
                while (sqlite3_step(st) == 100)   // SQLITE_ROW
                {
                    int n = sqlite3_column_count(st);
                    var row = new object[n];
                    for (int i = 0; i < n; i++)
                        row[i] = sqlite3_column_type(st, i) switch
                        {
                            1 => sqlite3_column_int64(st, i),
                            2 => sqlite3_column_double(st, i),
                            3 => Marshal.PtrToStringUTF8(sqlite3_column_text(st, i)),
                            4 => Blob(st, i),
                            _ => null
                        };
                    yield return row;
                }
            }
            finally { sqlite3_finalize(st); }
        }

        static byte[] Blob(IntPtr st, int i)
        {
            int n = sqlite3_column_bytes(st, i);
            var b = new byte[n];
            if (n > 0) Marshal.Copy(sqlite3_column_blob(st, i), b, 0, n);
            return b;
        }

        public void Dispose() { if (_db != IntPtr.Zero) sqlite3_close(_db); _db = IntPtr.Zero; }

        const string Dll = "winsqlite3.dll";
        [DllImport(Dll)] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Dll)] static extern int sqlite3_close(IntPtr db);
        [DllImport(Dll)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr st, IntPtr tail);
        [DllImport(Dll)] static extern int sqlite3_step(IntPtr st);
        [DllImport(Dll)] static extern int sqlite3_finalize(IntPtr st);
        [DllImport(Dll)] static extern int sqlite3_column_count(IntPtr st);
        [DllImport(Dll)] static extern int sqlite3_column_type(IntPtr st, int i);
        [DllImport(Dll)] static extern long sqlite3_column_int64(IntPtr st, int i);
        [DllImport(Dll)] static extern double sqlite3_column_double(IntPtr st, int i);
        [DllImport(Dll)] static extern IntPtr sqlite3_column_text(IntPtr st, int i);
        [DllImport(Dll)] static extern IntPtr sqlite3_column_blob(IntPtr st, int i);
        [DllImport(Dll)] static extern int sqlite3_column_bytes(IntPtr st, int i);
    }
}
