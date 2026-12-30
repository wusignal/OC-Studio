using System.Runtime.InteropServices;

namespace OCStudio;

// The test build deliberately does not link user32 clipboard functions.
// It exercises the same ownership checks and movable memory as the app.
internal static class ClipboardApi
{
    [DllImport("kernel32.dll")]static extern nint GlobalLock(nint data);
    [DllImport("kernel32.dll")]static extern bool GlobalUnlock(nint data);
    [DllImport("kernel32.dll")]static extern nint GlobalFree(nint data);
    static readonly Dictionary<string,uint> formats=new();
    static readonly Dictionary<uint,nint> entries=new();
    static uint sequence=1;
    static nint opened,owner;
    static bool denyNext;
    internal static uint GetClipboardSequenceNumber()=>sequence;
    internal static nint GetClipboardOwner()=>owner;
    internal static uint RegisterClipboardFormat(string name)
    {
        if(!formats.TryGetValue(name,out uint id))formats.Add(name,id=0xc000+(uint)formats.Count);
        return id;
    }
    internal static bool OpenClipboard(nint window)
    {
        if(opened!=0||window==0)return false;
        opened=window;
        return true;
    }
    internal static bool CloseClipboard(){opened=0;return true;}
    internal static bool EmptyClipboard()
    {
        if(opened==0)return false;
        foreach(nint handle in entries.Values)GlobalFree(handle);
        entries.Clear();owner=opened;sequence++;
        return true;
    }
    internal static nint SetClipboardData(uint format,nint handle)
    {
        if(opened==0||opened!=owner||handle==0)return 0;
        if(denyNext&&format==13){denyNext=false;return 0;}
        entries.Add(format,handle);sequence++;
        return handle;
    }
    static bool HasText(string sample)
    {
        foreach(var flag in new[]{"ExcludeClipboardContentFromMonitorProcessing","CanUploadToCloudClipboard","CanIncludeInClipboardHistory"})
        {
            var data=entries[formats[flag]];
            nint address=GlobalLock(data);
            if(address==0)return false;
            try{if(Marshal.ReadInt32(address)!=0)return false;}
            finally{GlobalUnlock(data);}
        }
        var text=entries[13];
        var ptr=GlobalLock(text);
        if(ptr==0)return false;
        try{return Marshal.PtrToStringUni(ptr)==sample;}
        finally{GlobalUnlock(text);}
    }

    internal static void Run(Action<bool,string> test)
    {
        if(!OperatingSystem.IsWindows())return;
        var first=new RecoveryClipboard(1);
        var other=new RecoveryClipboard(1);
        try
        {
            first.Copy("sample-test");
            test(HasText("sample-test"),"movable text and Windows history and cloud exclusions");
            test(first.ClearOwnCopy()&&entries.Count==0,"confirmation clears own copied text after paste");
            first.Copy("old sample");
            other.Copy("new sample");
            test(first.ClearOwnCopy()&&HasText("new sample"),"later copy even from same window survives stale confirmation");
            OpenClipboard(2);
            test(!other.ClearOwnCopy()&&HasText("new sample"),"clipboard busy does not discard tracked ownership");
            CloseClipboard();
            test(other.ClearOwnCopy()&&entries.Count==0,"last copy cleared on retry");
            first.Copy("sample");
            first.Copy("a");
            test(HasText("a")&&first.ClearOwnCopy()&&entries.Count==0,"repeat and partial selection copy");
            denyNext=true;
            bool failed=false;
            try{first.Copy("test");}catch(IOException){failed=true;}
            test(failed&&entries.Count==0&&opened==0,"failed text write releases memory and clipboard");
        }
        finally{CloseClipboard();OpenClipboard(1);EmptyClipboard();CloseClipboard();}
    }
}
