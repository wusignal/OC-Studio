using System.Security.Cryptography;
using System.Text;

namespace OCStudio.Core;

// A separate lifetime from WindowLease: remain the owner while locked,
// replacing the database, recovering a job, or presenting credentials.
internal sealed class StudioInstance:IDisposable
{
    readonly Mutex owner;
    readonly EventWaitHandle wake;
    RegisteredWaitHandle? listener;
    bool disposed;
    public bool Primary {get;}

    static string LibraryKey(string folder)
    {
        try
        {
            var id=Location.Read(folder);
            if((id.Hi|id.Lo)!=0)return $"{id.Volume:X8}-{id.Hi:X8}{id.Lo:X8}";
        }
        catch(IOException){} // The main window will report a missing or inaccessible location.
        var path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(path)));
    }

    public StudioInstance(string folder)
    {
        string key=@"Global\OCStudio-Instance-"+LibraryKey(folder);
        // A second launch during WinUI startup must leave a pending signal.
        wake=new(false,EventResetMode.AutoReset,key+"-Wake");
        try
        {
            owner=new(false,key);
            try{Primary=owner.WaitOne(0);}
            catch(AbandonedMutexException){Primary=true;}
            if(!Primary)wake.Set();
        }
        catch{wake.Dispose();owner?.Dispose();throw;}
    }

    public void Listen(Action activate)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(!Primary||listener!=null)throw new InvalidOperationException();
        listener=ThreadPool.RegisterWaitForSingleObject(wake,(_,_)=>activate(),null,Timeout.Infinite,false);
    }

    // Called on the same STA that acquired the mutex.
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        listener?.Unregister(null);
        if(Primary)owner.ReleaseMutex();
        owner.Dispose();wake.Dispose();
    }
}
