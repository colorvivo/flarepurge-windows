using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace FlarePurge.Core.Auth;

/// <summary>
/// DPAPI (<c>CryptProtectData</c>) in CurrentUser scope with caller-supplied
/// entropy (audit W-02 / D2-DPAPI-local). Only the same Windows user on the same
/// machine, holding the same entropy bytes, can decrypt a blob.
///
/// Called through P/Invoke on crypt32.dll so Core takes no new package
/// (<c>System.Security.Cryptography.ProtectedData</c> is a separate NuGet package on
/// .NET). Windows-only by nature; exercised by the WindowsOnly tests in the VM.
/// </summary>
public sealed class DpapiTokenProtector : ITokenProtector
{
    private const int CryptProtectUiForbidden = 0x1;

    public byte[] Protect(byte[] plaintext, byte[] entropy) => Transform(plaintext, entropy, protect: true);

    public byte[] Unprotect(byte[] ciphertext, byte[] entropy) => Transform(ciphertext, entropy, protect: false);

    private static byte[] Transform(byte[] data, byte[] entropy, bool protect)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(entropy);
        if (data.Length == 0) throw new ArgumentException("Nothing to transform.", nameof(data));
        if (entropy.Length == 0) throw new ArgumentException("Entropy is required.", nameof(entropy));

        var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        try
        {
            var input = new DataBlob { cbData = data.Length, pbData = dataHandle.AddrOfPinnedObject() };
            var optionalEntropy = new DataBlob { cbData = entropy.Length, pbData = entropyHandle.AddrOfPinnedObject() };

            var ok = protect
                ? CryptProtectData(ref input, IntPtr.Zero, ref optionalEntropy, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out var output)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref optionalEntropy, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output);
            if (!ok) throw new CryptographicException(Marshal.GetLastPInvokeError());

            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally
            {
                if (output.pbData != IntPtr.Zero)
                {
                    // Scrub the native plaintext copy before handing it back to the OS.
                    if (!protect) Marshal.Copy(new byte[output.cbData], 0, output.pbData, output.cbData);
                    LocalFree(output.pbData);
                }
            }
        }
        finally
        {
            dataHandle.Free();
            entropyHandle.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn, IntPtr szDataDescr, ref DataBlob pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn, IntPtr ppszDataDescr, ref DataBlob pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
