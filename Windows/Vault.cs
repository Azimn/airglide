using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Airglide;

static class Vault
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Credential
    {
        public int Flags, Type;
        public string Target;
        public nint Comment;
        public long Modified;
        public int Size;
        public nint Blob;
        public int Persist, Count;
        public nint Attributes, Alias;
        public string User;
    }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CredWrite(ref Credential credential,int flags);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CredRead(string name,int type,int flags,out nint pointer);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CredDelete(string name,int type,int flags);
    [DllImport("advapi32.dll")] static extern void CredFree(nint pointer);
    public static string Read(string name)
    {
        if (!CredRead("Airglide/"+name,1,0,out var ptr))
        {
            if (Marshal.GetLastWin32Error() == 1168) return "";
            throw new Win32Exception();
        }
        try
        {
            var c = Marshal.PtrToStructure<Credential>(ptr);
            return Marshal.PtrToStringUni(c.Blob,c.Size/2);
        }
        finally { CredFree(ptr); }
    }
    public static void Save(string name,string key)
    {
        if (key == "")
        {
            if (!CredDelete("Airglide/"+name,1,0) && Marshal.GetLastWin32Error() != 1168) throw new Win32Exception();
            return;
        }
        var c = new Credential { Target="Airglide/"+name, Type=1, Persist=2, User="Airglide",
            Blob=Marshal.StringToCoTaskMemUni(key), Size=key.Length*2 };
        try { if (!CredWrite(ref c,0)) throw new Win32Exception(); }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(c.Blob); }
    }
}
