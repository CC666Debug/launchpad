using System.Runtime.InteropServices;

namespace LaunchPad;

/// <summary>
/// Windows' own lock (DPAPI): data locked with your Windows login. Only you, logged in on this PC, can open it again.
/// No password to keep; anyone else (other users, another PC, a copy of the file) just sees scrambled bytes.
/// </summary>
static class Dpapi
{
    // every locked blob starts with these bytes (DPAPI's version + provider id)
    static readonly byte[] Head = { 0x01, 0x00, 0x00, 0x00, 0xD0, 0x8C, 0x9D, 0xDF, 0x01, 0x15, 0xD1, 0x11, 0x8C, 0x7A, 0x00, 0xC0, 0x4F, 0xC2, 0x97, 0xEB };
    static readonly byte[] Extra = System.Text.Encoding.UTF8.GetBytes("LaunchPad clipboard");   // only LaunchPad's own blobs open with this

    public static bool IsLocked(byte[] b) => b != null && b.Length > Head.Length && b.AsSpan(0, Head.Length).SequenceEqual(Head);

    public static byte[] Lock(byte[] plain) => Run(plain, true);
    public static byte[] Unlock(byte[] locked) => Run(locked, false);

    static byte[] Run(byte[] data, bool protect)
    {
        var input = Blob.From(data); var extra = Blob.From(Extra);
        try
        {
            bool ok = protect
                ? CryptProtectData(ref input, null, ref extra, IntPtr.Zero, IntPtr.Zero, 0x1 /* UI_FORBIDDEN */, out var output)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref extra, IntPtr.Zero, IntPtr.Zero, 0x1, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try { var res = new byte[output.Size]; Marshal.Copy(output.Data, res, 0, output.Size); return res; }
            finally { LocalFree(output.Data); }
        }
        finally { input.Free(); extra.Free(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Blob
    {
        public int Size; public IntPtr Data;
        public static Blob From(byte[] b)
        {
            var x = new Blob { Size = b.Length, Data = Marshal.AllocHGlobal(Math.Max(1, b.Length)) };
            Marshal.Copy(b, 0, x.Data, b.Length);
            return x;
        }
        public void Free() { if (Data != IntPtr.Zero) Marshal.FreeHGlobal(Data); Data = IntPtr.Zero; }
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref Blob dataIn, string desc, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref Blob dataIn, IntPtr desc, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);
}
