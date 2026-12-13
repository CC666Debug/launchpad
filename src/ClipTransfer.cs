using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LaunchPad;

/// <summary>
/// Moving your clipboard history to another PC: one file, locked with a password you pick
/// (AES-256-GCM, key from the password with PBKDF2-SHA256, 600,000 rounds). Without the password it can't be opened.
/// </summary>
static class ClipTransfer
{
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("LPCLIPS1");
    const int Rounds = 600_000;
    public const string Ext = ".lpclips";
    static readonly JsonSerializerOptions Opts = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Everything (clips + their pictures/formatting) into one password-locked file.</summary>
    public static int Export(string file, string password)
    {
        using var zipMem = new MemoryStream();
        using (var zip = new ZipArchive(zipMem, ZipArchiveMode.Create, true))
        {
            using (var w = zip.CreateEntry("clips.json", CompressionLevel.Optimal).Open())
                w.Write(JsonSerializer.SerializeToUtf8Bytes(ClipStore.Items, Opts));
            foreach (var c in ClipStore.Items)
                foreach (var ext in new[] { ".png", ".rtf", ".html" })
                    if (ClipStore.ReadBytes(c, ext) is { } b)
                        using (var w = zip.CreateEntry("data/" + c.Id + ext, CompressionLevel.Optimal).Open()) w.Write(b);
        }
        var plain = zipMem.ToArray();
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Rounds, HashAlgorithmName.SHA256, 32);
        var cipher = new byte[plain.Length]; var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag, Magic);
        CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain);
        using var fs = File.Create(file);
        fs.Write(Magic); fs.Write(salt); fs.Write(BitConverter.GetBytes(Rounds)); fs.Write(nonce); fs.Write(tag); fs.Write(cipher);
        return ClipStore.Items.Count;
    }

    /// <summary>Open an export file with its password and add what isn't here yet. Wrong password = (-1, 0).</summary>
    public static (int added, int same) Import(string file, string password)
    {
        var all = File.ReadAllBytes(file);
        if (all.Length < 8 + 16 + 4 + 12 + 16 || !all.AsSpan(0, 8).SequenceEqual(Magic)) throw new InvalidDataException("That isn't a LaunchPad clipboard export.");
        int p = 8;
        var salt = all[p..(p += 16)];
        int rounds = BitConverter.ToInt32(all, p); p += 4;
        var nonce = all[p..(p += 12)];
        var tag = all[p..(p += 16)];
        var cipher = all[p..];
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, rounds, HashAlgorithmName.SHA256, 32);
        var plain = new byte[cipher.Length];
        try { using var aes = new AesGcm(key, 16); aes.Decrypt(nonce, cipher, tag, plain, Magic); }
        catch (AuthenticationTagMismatchException) { return (-1, 0); }   // wrong password (or the file was changed)
        finally { CryptographicOperations.ZeroMemory(key); }

        using var zip = new ZipArchive(new MemoryStream(plain), ZipArchiveMode.Read);
        List<ClipItem> items;
        using (var r = zip.GetEntry("clips.json")!.Open()) items = JsonSerializer.Deserialize<List<ClipItem>>(r, Opts) ?? new();
        var have = new HashSet<string>(ClipStore.Items.Select(c => c.Hash));
        int added = 0, same = 0;
        foreach (var c in items)
        {
            if (have.Contains(c.Hash)) { same++; continue; }
            var oldId = c.Id;
            if (ClipStore.Items.Any(x => x.Id == c.Id)) c.Id = Guid.NewGuid().ToString("N");
            foreach (var ext in new[] { ".png", ".rtf", ".html" })
                if (zip.GetEntry("data/" + oldId + ext) is { } e)
                {
                    using var ms = new MemoryStream(); using (var r = e.Open()) r.CopyTo(ms);
                    ClipStore.WriteBytes(c, ext, ms.ToArray());   // locked with this PC's Windows login
                }
            ClipStore.Items.Add(c); have.Add(c.Hash); added++;
        }
        CryptographicOperations.ZeroMemory(plain);
        return (added, same);
    }
}

/// <summary>Asks for the export password (twice when making one).</summary>
class ClipPasswordDialog : ThemedDialog
{
    readonly TextBox _a = new() { Width = 300, UseSystemPasswordChar = true }, _b = new() { Width = 300, UseSystemPasswordChar = true };
    readonly CheckBox _show = new() { Text = "Show", AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
    readonly bool _make;
    public string Password => _a.Text;

    public ClipPasswordDialog(bool make) : base(make ? "Password for the export" : "Password for this export", 480, make ? 270 : 200)
    {
        _make = make;
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var note = new Label
        {
            AutoSize = true, MaximumSize = new Size(440, 0), Tag = "dim", Margin = new Padding(3, 3, 3, 10),
            Text = make ? "Pick a password for this file. You'll type it on the other PC. Without it the file can't be opened — nobody can get it back for you."
                        : "Type the password you picked when you made this export."
        };
        t.Controls.Add(note, 0, 0); t.SetColumnSpan(note, 2);
        t.Controls.Add(L("Password"), 0, 1); t.Controls.Add(_a, 1, 1);
        if (make) { t.Controls.Add(L("Again"), 0, 2); t.Controls.Add(_b, 1, 2); }
        t.Controls.Add(_show, 1, 3);
        Controls.Add(t); t.BringToFront();
        _show.CheckedChanged += (s, e) => { _a.UseSystemPasswordChar = _b.UseSystemPasswordChar = !_show.Checked; };
        AcceptButton = Ok;
        Shown += (s, e) => _a.Focus();
    }

    protected override bool Check()
    {
        if (_a.Text.Length == 0) { MessageBox.Show(this, "Type a password.", "LaunchPad"); return false; }
        if (!_make) return true;
        if (_a.Text.Length < 8) { MessageBox.Show(this, "Use at least 8 characters.", "LaunchPad"); return false; }
        if (_a.Text != _b.Text) { MessageBox.Show(this, "The two passwords don't match.", "LaunchPad"); return false; }
        return true;
    }
}
