using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AniMeido.Shared;

internal static class WindowsUserProtection
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll",SetLastError=true)]
    private static extern bool CryptProtectData(ref Blob input, IntPtr desc,IntPtr entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("crypt32.dll",SetLastError=true)]
    private static extern bool CryptUnprotectData(ref Blob input,IntPtr desc,IntPtr entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr ptr);

    internal static byte[] Transform(byte[] data,bool protect)
    {
        var handle=GCHandle.Alloc(data,GCHandleType.Pinned);
        try
        {
            var src=new Blob {Size=data.Length,Data=handle.AddrOfPinnedObject()};
            // CRYPTPROTECT_UI_FORBIDDEN；不选 LOCAL_MACHINE，按当前 Windows 用户隔离。
            bool ok=protect ? CryptProtectData(ref src,0,0,0,0,1,out var dst)
                : CryptUnprotectData(ref src,0,0,0,0,1,out dst);
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var output=new byte[dst.Size];
                Marshal.Copy(dst.Data,output,0,dst.Size);
                if (!protect) Marshal.Copy(new byte[dst.Size],0,dst.Data,dst.Size);
                return output;
            }
            finally { LocalFree(dst.Data); }
        }
        finally { handle.Free(); }
    }
}
