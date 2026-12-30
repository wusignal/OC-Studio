
using System.Runtime.InteropServices;
using static OCStudio.ClipboardApi;

namespace OCStudio;

// Publish the text immediately. Delayed rendering can change the sequence
// during a later paste. Both ownership checks run under the clipboard lock.
internal sealed class RecoveryClipboard(nint owner)
{
    [DllImport("kernel32.dll")]static extern nint GlobalAlloc(uint flags,nuint size);
    [DllImport("kernel32.dll")]static extern nint GlobalLock(nint data);
    [DllImport("kernel32.dll")]static extern bool GlobalUnlock(nint data);
    [DllImport("kernel32.dll")]static extern nint GlobalFree(nint data);
    uint sequence;

    static void Publish(uint format,string? text=null)
    {
        const uint movableZeroed=0x42;
        // Each policy flag is a zero DWORD. CF_UNICODETEXT includes its terminator.
        int size=text==null?4:checked(2*(text.Length+1));
        nint handle=GlobalAlloc(movableZeroed,(nuint)size);
        if(handle==0)throw new OutOfMemoryException();
        try
        {
            if(text!=null)
            {
                nint dest=GlobalLock(handle);
                if(dest==0)throw new IOException("无法复制恢复密钥。");
                try{for(int i=0;i<text.Length;i++)Marshal.WriteInt16(dest,2*i,(short)text[i]);}
                finally{GlobalUnlock(handle);}
            }
            if(SetClipboardData(format,handle)==0)throw new IOException("无法写入剪贴板。");
            handle=0; // Windows now owns the allocation.
        }
        finally
        {
            if(handle!=0)
            {
                nint p=text==null?0:GlobalLock(handle);
                if(p!=0)
                {
                    try{for(int i=0;i<size;i+=2)Marshal.WriteInt16(p,i,0);}
                    finally{GlobalUnlock(handle);}
                }
                GlobalFree(handle);
            }
        }
    }

    public void Copy(string value)
    {
        if(string.IsNullOrEmpty(value))return;
#if STUDIO_PROBE
        if(Program.Probe){sequence=1;Program.Trace("recovery copy simulated");return;}
#endif
        uint exclude=RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        uint history=RegisterClipboardFormat("CanIncludeInClipboardHistory");
        uint cloud=RegisterClipboardFormat("CanUploadToCloudClipboard");
        if(exclude==0||history==0||cloud==0||owner==0||!OpenClipboard(owner))
            throw new IOException("剪贴板正忙，请重试。");
        try
        {
            if(!EmptyClipboard())throw new IOException("剪贴板正忙，请重试。");
            sequence=0;
            try
            {
                Publish(exclude);Publish(history);Publish(cloud);
                Publish(13,value);
                sequence=GetClipboardSequenceNumber();
                if(sequence==0)throw new IOException("无法跟踪剪贴板。");
            }
            catch{EmptyClipboard();throw;}
        }
        finally{CloseClipboard();}
    }
    public bool ClearOwnCopy()
    {
        if(sequence==0)return true;
#if STUDIO_PROBE
        if(Program.Probe){sequence=0;Program.Trace("recovery clear simulated");return true;}
#endif
        if(!OpenClipboard(owner))return false;
        try
        {
            if(GetClipboardOwner()==owner&&GetClipboardSequenceNumber()==sequence&&!EmptyClipboard())return false;
            sequence=0;
            return true;
        }
        finally{CloseClipboard();}
    }
}
