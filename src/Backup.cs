using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace LaunchPad;

/// <summary>Where and how often backups are made. Kept in its own file (backup.json), never inside a backup,
/// so restoring an old backup doesn't change where new ones go.</summary>
public class BackupSettings
{
    public bool Auto { get; set; } = true;     // once a day while LaunchPad runs (only if something changed)
    public int Keep { get; set; } = 14;        // automatic backups to keep; older ones are removed
    public string Folder { get; set; } = "";   // "" = LaunchPad's own backups folder
    public DateTime Last { get; set; }
}

/// <summary>One .lpbackup file (a zip) with hotkeys, settings, pictures and every launcher.</summary>
static class Backup
{
    public const string Filter = "LaunchPad backup (*.lpbackup)|*.lpbackup";
    const string AutoPrefix = "LaunchPad auto backup ";

    static readonly string[] Files = { "hotkeys.json", "theme.txt", "tabs.txt", "settings.json" };

    public static BackupSettings Settings = LoadSettings();

    static BackupSettings LoadSettings()
    {
        try { return JsonSerializer.Deserialize<BackupSettings>(File.ReadAllText(Paths.BackupFile)) ?? new(); }
        catch { return new(); }
    }

    public static void SaveSettings()
    {
        try { Directory.CreateDirectory(Paths.Root); File.WriteAllText(Paths.BackupFile, JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    /// <summary>The folder you picked, or LaunchPad's own one if yours can't be reached right now (drive unplugged...).</summary>
    public static string Folder
    {
        get
        {
            var f = Settings.Folder;
            if (!string.IsNullOrWhiteSpace(f))
                try { if (Directory.Exists(Path.GetPathRoot(f))) { Directory.CreateDirectory(f); return f; } } catch { }
            Directory.CreateDirectory(Paths.Backups);
            return Paths.Backups;
        }
    }

    public static bool UsingOwnFolder => !string.IsNullOrWhiteSpace(Settings.Folder) && string.Equals(Folder, Settings.Folder, StringComparison.OrdinalIgnoreCase);

    public static void Export(string path)
    {
        var tmp = path + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            foreach (var f in Files)
            {
                var full = Path.Combine(Paths.Root, f);
                if (File.Exists(full)) zip.CreateEntryFromFile(full, f);
            }
            if (Directory.Exists(Paths.Shortcuts))
                foreach (var f in Directory.GetFiles(Paths.Shortcuts))
                    zip.CreateEntryFromFile(f, "Shortcuts/" + Path.GetFileName(f));
            if (Directory.Exists(Paths.Pictures))
                foreach (var f in Directory.GetFiles(Paths.Pictures))
                    zip.CreateEntryFromFile(f, "Pictures/" + Path.GetFileName(f));
            if (Directory.Exists(Paths.Launchers))
                foreach (var exe in Directory.GetFiles(Paths.Launchers, "*.exe"))
                    zip.CreateEntryFromFile(exe, "Launchers/" + Path.GetFileName(exe));
            // Desktop shortcuts that point at launchers, so a restore can put them back
            foreach (var lnk in Directory.GetFiles(Paths.Desktop, "*.lnk"))
                if (Shortcut.Read(lnk).Target.StartsWith(Paths.Launchers, StringComparison.OrdinalIgnoreCase))
                    zip.CreateEntryFromFile(lnk, "Desktop/" + Path.GetFileName(lnk));
        }
        File.Move(tmp, path, true);
    }

    /// <summary>Puts a backup back. Saves what's here now first, just in case.</summary>
    public static string Restore(string path)
    {
        var safety = Path.Combine(Paths.Backups, $"before restore {DateTime.Now:yyyy-MM-dd HHmmss}.lpbackup");
        Directory.CreateDirectory(Path.GetDirectoryName(safety));
        Export(safety);
        using var zip = ZipFile.OpenRead(path);
        foreach (var e in zip.Entries)
        {
            if (e.FullName.EndsWith("/")) continue;
            string dest;
            if (e.FullName.StartsWith("Launchers/")) dest = Path.Combine(Paths.Launchers, Path.GetFileName(e.FullName));
            else if (e.FullName.StartsWith("Shortcuts/")) dest = Path.Combine(Paths.Shortcuts, Path.GetFileName(e.FullName));
            else if (e.FullName.StartsWith("Pictures/")) dest = Path.Combine(Paths.Pictures, Path.GetFileName(e.FullName));
            else if (e.FullName.StartsWith("Desktop/")) dest = Path.Combine(Paths.Desktop, Path.GetFileName(e.FullName));
            else if (Files.Contains(e.FullName)) dest = Path.Combine(Paths.Root, e.FullName);
            else continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            e.ExtractToFile(dest, true);
        }
        return safety;
    }

    /// <summary>Make a backup in the backups folder now. Automatic ones are trimmed to the last N.</summary>
    public static string Now(bool auto)
    {
        var dir = Folder;
        var path = Path.Combine(dir, (auto ? AutoPrefix : "LaunchPad backup ") + DateTime.Now.ToString("yyyy-MM-dd HHmm") + ".lpbackup");
        Export(path);
        Settings.Last = DateTime.Now; SaveSettings();
        var old = Directory.GetFiles(dir, AutoPrefix + "*.lpbackup").OrderByDescending(File.GetLastWriteTime).Skip(Math.Max(1, Settings.Keep));
        foreach (var f in old) try { File.Delete(f); } catch { }
        return path;
    }

    /// <summary>Once a day, and only when something changed since the last backup.</summary>
    public static async Task AutoIfDue()
    {
        if (!Settings.Auto || DateTime.Now - Settings.Last < TimeSpan.FromHours(24)) return;
        if (Settings.Last != default && LastChange() < Settings.Last) return;   // nothing new: don't push older backups out with copies
        try { await Task.Run(() => Now(true)); } catch { }
    }

    static DateTime LastChange()
    {
        var t = DateTime.MinValue;
        foreach (var f in Files.Select(f => Path.Combine(Paths.Root, f)).Where(File.Exists)) t = Max(t, File.GetLastWriteTime(f));
        foreach (var d in new[] { Paths.Launchers, Paths.Shortcuts, Paths.Pictures }.Where(Directory.Exists))
        {
            t = Max(t, Directory.GetLastWriteTime(d));
            foreach (var f in Directory.GetFiles(d)) t = Max(t, File.GetLastWriteTime(f));
        }
        return t;
    }
    static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    /// <summary>Copy a picture for "Paste a picture" into LaunchPad's Pictures folder, so it's in backups and
    /// still there if the original moves. Returns a path that works on any PC (%LOCALAPPDATA%\...).</summary>
    public static string KeepPicture(string file)
    {
        var f = Environment.ExpandEnvironmentVariables((file ?? "").Trim().Trim('"'));
        if (!File.Exists(f)) return file;
        Directory.CreateDirectory(Paths.Pictures);
        string dest;
        if (Path.GetFullPath(f).StartsWith(Paths.Pictures + "\\", StringComparison.OrdinalIgnoreCase)) dest = f;
        else
        {
            var name = Path.GetFileNameWithoutExtension(f); var ext = Path.GetExtension(f);
            dest = Path.Combine(Paths.Pictures, name + ext);
            for (int n = 2; File.Exists(dest) && !Same(dest, f); n++) dest = Path.Combine(Paths.Pictures, $"{name} ({n}){ext}");
            if (!File.Exists(dest)) File.Copy(f, dest);
        }
        return @"%LOCALAPPDATA%\LaunchPad\Pictures\" + Path.GetFileName(dest);
    }

    static bool Same(string a, string b)
    {
        var fa = new FileInfo(a); var fb = new FileInfo(b);
        return fa.Length == fb.Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
    }
}

/// <summary>Backups window: automatic daily backups, back up now, restore, pick the folder.</summary>
class BackupDialog : ThemedDialog
{
    public bool Restored;   // the caller restarts LaunchPad once this window is closed
    readonly Label _info = new() { Dock = DockStyle.Top, Height = 46, Padding = new Padding(2, 4, 2, 0), Tag = "keepcolor" };
    readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    readonly List<string> _files = new();

    public BackupDialog() : base("Backups", 640, 500)
    {
        Cancel.Visible = false; Ok.Text = "Done";
        var st = Backup.Settings;
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 4) };

        var opts = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        var auto = new CheckBox { Text = "Back up automatically once a day (when something changed)", AutoSize = true, Checked = st.Auto, Margin = new Padding(3, 6, 3, 3) };
        opts.Controls.Add(auto);
        var keepRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        var keep = new NumericUpDown { Minimum = 1, Maximum = 365, Value = Math.Clamp(st.Keep, 1, 365), Width = 70 };
        keepRow.Controls.Add(new Label { Text = "Keep the last", AutoSize = true, Margin = new Padding(22, 6, 3, 3) });
        keepRow.Controls.Add(keep);
        keepRow.Controls.Add(new Label { Text = "automatic backups (older ones are removed)", AutoSize = true, Margin = new Padding(3, 6, 3, 3) });

        var folderBtns = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        var change = Theme.MakeButton("Change folder...", 130); var def = Theme.MakeButton("Use LaunchPad's folder", 175); var open = Theme.MakeButton("Open folder", 105);
        folderBtns.Controls.AddRange(new Control[] { change, def, open });

        var listHead = new Label { Text = "Backups in this folder (newest first)", Dock = DockStyle.Top, Height = 28, Padding = new Padding(2, 10, 2, 0), Tag = "dim" };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        var now = Theme.MakeButton("Back up now", 115); var restore = Theme.MakeButton("Restore selected...", 150);
        var fromFile = Theme.MakeButton("Restore from file...", 155); var saveAs = Theme.MakeButton("Save a copy as...", 140);
        actions.Controls.AddRange(new Control[] { now, restore, fromFile, saveAs });

        body.Controls.Add(_list); body.Controls.Add(listHead); body.Controls.Add(folderBtns); body.Controls.Add(_info);
        body.Controls.Add(keepRow); body.Controls.Add(opts); body.Controls.Add(actions);
        Controls.Add(body); body.BringToFront();

        auto.CheckedChanged += (s, e) => { st.Auto = auto.Checked; Backup.SaveSettings(); };
        keep.ValueChanged += (s, e) => { st.Keep = (int)keep.Value; Backup.SaveSettings(); };
        change.Click += (s, e) =>
        {
            using var d = new FolderBrowserDialog { Description = "Where should LaunchPad keep its backups?", UseDescriptionForTitle = true, SelectedPath = Backup.Folder };
            if (d.ShowDialog(this) != DialogResult.OK) return;
            st.Folder = d.SelectedPath; Backup.SaveSettings(); Fill();
        };
        def.Click += (s, e) => { st.Folder = ""; Backup.SaveSettings(); Fill(); };
        open.Click += (s, e) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Backup.Folder}\"") { UseShellExecute = true });
        now.Click += (s, e) =>
        {
            try { Backup.Now(false); Fill(); }
            catch (Exception ex) { MessageBox.Show(this, "Couldn't back up: " + ex.Message, "LaunchPad"); }
        };
        restore.Click += (s, e) => { if (_list.SelectedIndex >= 0 && _list.SelectedIndex < _files.Count) Restore(_files[_list.SelectedIndex]); };
        _list.DoubleClick += (s, e) => restore.PerformClick();
        fromFile.Click += (s, e) =>
        {
            using var d = new OpenFileDialog { Filter = Backup.Filter, InitialDirectory = Backup.Folder };
            if (d.ShowDialog(this) == DialogResult.OK) Restore(d.FileName);
        };
        saveAs.Click += (s, e) =>
        {
            using var d = new SaveFileDialog { Filter = Backup.Filter, InitialDirectory = Paths.Desktop, FileName = $"LaunchPad backup {DateTime.Now:yyyy-MM-dd}.lpbackup" };
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try { Backup.Export(d.FileName); MessageBox.Show(this, "Saved:\n" + d.FileName, "LaunchPad"); }
            catch (Exception ex) { MessageBox.Show(this, "Couldn't save: " + ex.Message, "LaunchPad"); }
        };
        HandleCreated += (s, e) => Fill();   // after the theme, so the warning color sticks
    }

    void Fill()
    {
        var st = Backup.Settings;
        var dir = Backup.Folder;
        var missing = !string.IsNullOrWhiteSpace(st.Folder) && !Backup.UsingOwnFolder;
        _info.Text = "Last backup: " + (st.Last == default ? "none yet" : st.Last.ToString("ddd d MMM yyyy, h:mm tt")) + "\n"
                   + "Folder: " + dir + (missing ? $"   (can't reach {st.Folder} right now)" : "");
        _info.BackColor = Theme.Back;
        _info.ForeColor = missing ? Theme.Warn : Theme.Fore;
        _list.BeginUpdate(); _list.Items.Clear(); _files.Clear();
        foreach (var f in Directory.GetFiles(dir, "*.lpbackup").OrderByDescending(File.GetLastWriteTime))
        {
            _files.Add(f);
            _list.Items.Add($"{File.GetLastWriteTime(f):ddd d MMM yyyy  h:mm tt}    {Path.GetFileNameWithoutExtension(f)}    ({new FileInfo(f).Length / 1024.0 / 1024.0:0.0} MB)");
        }
        _list.EndUpdate();
    }

    void Restore(string file)
    {
        if (MessageBox.Show(this, $"Put this backup back?\n\n{Path.GetFileName(file)}\n\nYour hotkeys, launchers and settings get replaced by the ones in the backup. (What's here now is saved first, as \"before restore\" in LaunchPad's backups folder.)",
                "LaunchPad", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        try { Backup.Restore(file); }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't restore: " + ex.Message, "LaunchPad"); return; }
        MessageBox.Show(this, "Restored. LaunchPad restarts now.", "LaunchPad");
        Restored = true;
        Close();
    }
}
