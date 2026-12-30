namespace OCStudio.Core;

// Windows sharing a catalog can browse concurrently. Only a single live window
// can start, resume or undo a protection change. The OS releases these handles
// on process exit, including a forced exit. No lock file is left on the card.
internal sealed class WindowLease:IDisposable
{
    readonly Location folder;
    EventWaitHandle? readers;
    bool changing;

    EventWaitHandle Join(out bool first)=>new(false,EventResetMode.ManualReset,
        $@"Global\OCStudio-Windows-{folder.Volume:X8}-{folder.Hi:X8}{folder.Lo:X8}",out first);
    public WindowLease(Location location)
    {
        folder=location;
        // Two cold starts can register readers at exactly the same time.
        // Only the opening path waits. Mutations still fail immediately.
        using var gate=new LibraryLock(folder,1500);
        readers=Join(out _);
        if(!readers.WaitOne(0))return;
        Dispose();
        throw new IOException("另一窗口正在准备或切换保护方式。请等它完成后重试。");
    }

    public IDisposable ReserveChange()
    {
        ObjectDisposedException.ThrowIf(readers==null,this);
        if(changing)throw new IOException("保护设置已打开。");
        // Joining and dropping our reference are serialized with other windows.
        // If the old event still exists after we leave, at least one other
        // window holds a reference. Rejoin even when the request is denied.
        using var gate=new LibraryLock(folder);
        readers.Dispose();
        readers=Join(out bool alone);
        if(!alone)throw new IOException("切换保护前，请先关闭同一资料库的其他窗口，再重试。");
        if(!readers.Set())throw new IOException("暂时无法独占资料库，请重试。");
        changing=true;
        return new Reservation(this);
    }

    sealed class Reservation(WindowLease owner):IDisposable
    {
        bool released;
        public void Dispose()
        {
            if(released)return;
            released=true;
            owner.readers?.Reset();
            owner.changing=false;
        }
    }
    public void Dispose()
    {
        readers?.Dispose();
        readers=null;
    }
}
