using System.Runtime.InteropServices;
using Alyman.Core.Drivers;

namespace Alyman.Windows;

/// <summary>Which signed catalogs installed in this Windows vouch for a driver file: the same look-up Windows makes when it loads one.</summary>
internal sealed class InstalledCatalogs : IDisposable
{
    private readonly Dictionary<string, CodeSignature?> _read = new(StringComparer.OrdinalIgnoreCase);
    private readonly IntPtr _sha1, _sha256;

    public InstalledCatalogs() { _sha1 = Open("SHA1"); _sha256 = Open("SHA256"); }

    private static IntPtr Open(string algorithm)
    {
        var drivers = new Guid("F750E6C3-38EE-11D1-85E5-00C04FC295EE");                            // DRIVER_ACTION_VERIFY
        return Native.CryptCATAdminAcquireContext2(out var h, ref drivers, algorithm, IntPtr.Zero, 0) ? h : IntPtr.Zero;
    }

    public IReadOnlyList<CodeSignature> Of(SignedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var found = new List<CodeSignature>();
        foreach (var (admin, hash) in new[] { (_sha256, image.Sha256), (_sha1, image.Sha1) })
        {
            if (admin == IntPtr.Zero) continue;
            byte[] bytes = Convert.FromHexString(hash);
            IntPtr catalog = IntPtr.Zero;
            // each call lets go of the one before; the last one, zero, leaves nothing open
            for (int i = 0; i < 16 && (catalog = Native.CryptCATAdminEnumCatalogFromHash(admin, bytes, bytes.Length, 0, ref catalog)) != IntPtr.Zero; i++)
            {
                var info = new Native.CatalogInfo { Size = Marshal.SizeOf<Native.CatalogInfo>() };
                if (Native.CryptCATCatalogInfoFromContext(catalog, ref info, 0) && Read(info.File) is { } s) found.Add(s);
            }
            if (catalog != IntPtr.Zero) _ = Native.CryptCATAdminReleaseCatalogContext(admin, catalog, 0);
        }
        return found;
    }

    private CodeSignature? Read(string file)
    {
        if (_read.TryGetValue(file, out var known)) return known;
        CodeSignature? s = null;
        if (CatalogSignature.SignerSubject(file) is { } signer)
            try { s = SignedImage.ReadCatalog(File.ReadAllBytes(file)) ?? new CodeSignature(signer, []); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { s = new CodeSignature(signer, []); }
        return _read[file] = s;
    }

    public void Dispose()
    {
        if (_sha1 != IntPtr.Zero) _ = Native.CryptCATAdminReleaseContext(_sha1, 0);
        if (_sha256 != IntPtr.Zero) _ = Native.CryptCATAdminReleaseContext(_sha256, 0);
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct CatalogInfo
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CryptCATAdminAcquireContext2(out IntPtr admin, ref Guid subsystem, string algorithm, IntPtr policy, int flags);

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin, byte[] hash, int size, int flags, ref IntPtr previous);

        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CryptCATCatalogInfoFromContext(IntPtr catalog, ref CatalogInfo info, int flags);

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin, IntPtr catalog, int flags);

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CryptCATAdminReleaseContext(IntPtr admin, int flags);
    }
}
