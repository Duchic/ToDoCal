using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

using static ToDoCal.Localization;

namespace ToDoCal;

internal static class AccountStore
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes, TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ReadCredential(string target, uint type, uint flags, out IntPtr credential);
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WriteCredential(ref Credential credential, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DeleteCredential(string target, uint type, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    private static extern void FreeCredential(IntPtr pointer);

    public static T? Read<T>(string provider) where T : class
    {
        if (!ReadCredential("ToDoCal/" + provider, 1, 0, out var pointer))
        {
            if (Marshal.GetLastWin32Error() == 1168) return null;
            throw Failure();
        }
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            return JsonSerializer.Deserialize<T>(Marshal.PtrToStringUni(credential.Blob, (int)credential.BlobSize / 2)!);
        }
        finally { FreeCredential(pointer); }
    }

    public static void Save<T>(string provider, T? value) where T : class
    {
        var target = "ToDoCal/" + provider;
        if (value is null)
        {
            if (!DeleteCredential(target, 1, 0) && Marshal.GetLastWin32Error() != 1168) throw Failure();
            return;
        }
        var data = JsonSerializer.Serialize(value);
        var blob = Marshal.StringToHGlobalUni(data);
        try
        {
            var credential = new Credential
            {
                Type = 1, Persist = 2, TargetName = target, UserName = "ToDoCal", Blob = blob,
                BlobSize = (uint)Encoding.Unicode.GetByteCount(data)
            };
            if (!WriteCredential(ref credential, 0)) throw Failure();
        }
        finally { Marshal.ZeroFreeGlobalAllocUnicode(blob); }
    }

    private static InvalidOperationException Failure() => new(
        Translate("CredentialManagerAccessFailed"), new Win32Exception());
}
