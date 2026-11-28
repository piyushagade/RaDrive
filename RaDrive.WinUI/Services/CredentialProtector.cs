using System.Runtime.InteropServices;
using System.Text;

namespace RaDrive.Services;

/// <summary>
/// Encrypts and decrypts sensitive drive credentials using per-user Windows DPAPI (crypt32.dll).
/// Transparently handles legacy plaintext strings so existing drives.json files migrate seamlessly.
/// </summary>
public static class CredentialProtector
{
    private const string Prefix = "dpapi:";
    private const uint CryptProtectUiForbidden = 0x01;

    public static string? Protect(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return plaintext;
        if (plaintext.StartsWith(Prefix, StringComparison.Ordinal)) return plaintext;

        try
        {
            var data = Encoding.UTF8.GetBytes(plaintext);
            var inBlob = CreateBlob(data);
            try
            {
                if (CryptProtectData(ref inBlob, "RaDriveCredential", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out var outBlob))
                {
                    try
                    {
                        var encrypted = new byte[outBlob.cbData];
                        Marshal.Copy(outBlob.pbData, encrypted, 0, encrypted.Length);
                        return Prefix + Convert.ToBase64String(encrypted);
                    }
                    finally
                    {
                        LocalFree(outBlob.pbData);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBlob.pbData);
            }
        }
        catch { }

        return plaintext;
    }

    public static string? Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) return value;

        try
        {
            var encrypted = Convert.FromBase64String(value[Prefix.Length..]);
            var inBlob = CreateBlob(encrypted);
            try
            {
                if (CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out var outBlob))
                {
                    try
                    {
                        var decrypted = new byte[outBlob.cbData];
                        Marshal.Copy(outBlob.pbData, decrypted, 0, decrypted.Length);
                        return Encoding.UTF8.GetString(decrypted);
                    }
                    finally
                    {
                        LocalFree(outBlob.pbData);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBlob.pbData);
            }
        }
        catch { }

        return string.Empty;
    }

    private static DATA_BLOB CreateBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DATA_BLOB { cbData = bytes.Length, pbData = ptr };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
