using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using Alyman.Core.Drivers;

namespace Alyman.Windows;

/// <summary>
/// Checks a driver package's .cat: Windows must trust its signature (WinVerifyTrust, as Get-AuthenticodeSignature does)
/// and the signer must be Microsoft's hardware publisher (WHQL). Test signing on the bench does not lower this bar.
/// </summary>
public static class CatalogSignature
{
    /// <summary>Windows trusts the signature, whoever signed it (a vendor certificate, not only Microsoft).</summary>
    public static bool IsTrusted(string catPath) => SignerSubject(catPath) is not null && OperatingSystem.IsWindows() && Trusted(catPath);

    public static bool IsMicrosoftSigned(string catPath) =>
        DriverCatalog.IsMicrosoftSigner(SignerSubject(catPath)) && OperatingSystem.IsWindows() && Trusted(catPath);

    /// <summary>The signer of a .cat whose signature matches its content; null when it is missing, broken or tampered with.</summary>
    internal static string? SignerSubject(string catPath)
    {
        if (!File.Exists(catPath)) return null;
        try
        {
            var cms = new SignedCms();
            cms.Decode(File.ReadAllBytes(catPath));
            cms.CheckSignature(verifySignatureOnly: true);
            return cms.SignerInfos.Count == 1 ? cms.SignerInfos[0].Certificate?.Subject : null;
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// <summary>Windows trusts this file's Authenticode signature (for an installer the program downloaded).</summary>
    public static bool TrustedFile(string path) => OperatingSystem.IsWindows() && File.Exists(path) && Trusted(path);

    /// <summary>
    /// Who signed a program (.exe, .msi, .msix), when Windows trusts the signature; null when it is not signed or not
    /// trusted. For a file that was just downloaded: a freshly installed Windows has only some of the world's root
    /// certificates and fetches another the first time it meets it, so when the quick look says no it may go online.
    /// </summary>
    internal static string? Signer(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
#pragma warning disable SYSLIB0057 // reading the Authenticode signer of a file; no certificate is loaded from bytes
            using var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return Trusted(path) || Trusted(path, online: true) ? cert.Subject : null;
        }
        catch (CryptographicException) { return null; }
    }

    /// <summary>Windows trusts the file's signature (a .cat, or an .exe with its Authenticode signature).</summary>
    /// <param name="online">Windows may fetch a certificate it does not have yet.</param>
    internal static bool Trusted(string path, bool online = false)
    {
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");   // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var file = new Native.FileInfo { cbStruct = Marshal.SizeOf<Native.FileInfo>(), pcwszFilePath = path };
        IntPtr pFile = Marshal.AllocHGlobal(file.cbStruct);
        try
        {
            Marshal.StructureToPtr(file, pFile, false);
            var data = new Native.TrustData
            {
                cbStruct = Marshal.SizeOf<Native.TrustData>(),
                dwUIChoice = 2,              // WTD_UI_NONE
                fdwRevocationChecks = 0,     // WTD_REVOKE_NONE: a bench may be offline
                dwUnionChoice = 1,           // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,
                dwProvFlags = online ? 0 : 0x1000,        // WTD_CACHE_ONLY_URL_RETRIEVAL: never go online
            };
            return Native.WinVerifyTrust(new IntPtr(-1), ref action, ref data) == 0;
        }
        finally
        {
            Marshal.DestroyStructure<Native.FileInfo>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
    }

    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct FileInfo
        {
            public int cbStruct;
            [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct TrustData
        {
            public int cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public int dwUIChoice;
            public int fdwRevocationChecks;
            public int dwUnionChoice;
            public IntPtr pFile;
            public int dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public int dwProvFlags;
            public int dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref TrustData data);
    }
}
