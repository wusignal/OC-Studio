using System.Runtime.InteropServices.WindowsRuntime;
using System.Diagnostics.CodeAnalysis;

namespace OCStudio;

// Accessed by the UI thread. Tie each preview to the file revision and size it was decoded for.
internal sealed class ThumbnailCache(long budget=112L*1024*1024,int capacity=384)
{
    sealed record Entry(string Path,long Length,long Modified,int Edge,WriteableBitmap Bitmap)
    {
        public long Bytes {get;}=(long)Bitmap.PixelWidth*Bitmap.PixelHeight*4;
    }
    readonly Dictionary<string,LinkedListNode<Entry>> index=new(StringComparer.OrdinalIgnoreCase);
    readonly LinkedList<Entry> recent=new();
    long used;
    // A recycled card, a transition or an editor can still own the bitmap after
    // eviction. Weak handles let us clear surviving CPU buffers on lock without
    // extending the lifetime of large images.
    readonly List<WeakReference<WriteableBitmap>> displayed=new();
    int sincePrune;
    public void Track(WriteableBitmap bitmap)
    {
        if(++sincePrune>=64)
        {
            displayed.RemoveAll(static handle=>!handle.TryGetTarget(out _));
            sincePrune=0;
        }
        displayed.Add(new(bitmap));
    }
    public void EndSession()
    {
        Clear();
        var zeros=new byte[64*1024];
        foreach(var handle in displayed)
        {
            if(!handle.TryGetTarget(out var bitmap))continue;
            try
            {
                using var stream=bitmap.PixelBuffer.AsStream();
                long length=stream.Length;
                for(long i=0;i<length;i+=zeros.Length)
                    stream.Write(zeros,0,(int)Math.Min(length-i,zeros.Length));
            }
            catch(Exception ex) when(ex is ObjectDisposedException or IOException or
                System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                // WinUI may already have released the native resource on exit.
            }
        }
        displayed.Clear();sincePrune=0;
    }

    static string Key(Media file)=>file.Digest is {} digest?file.Ext+":"+digest:file.FilePath;

    public bool TryGet(Media file,int edge,[NotNullWhen(true)] out WriteableBitmap? bitmap)
    {
        bitmap=null;
        if(!index.TryGetValue(Key(file),out var node))return false;
        var item=node.Value;
        if(item.Length!=file.Size||file.Digest==null&&item.Modified!=file.WriteTime)
        {
            Remove(node);return false;
        }
        if(item.Edge<edge)return false;
        recent.Remove(node);recent.AddFirst(node);
        bitmap=item.Bitmap;
        return true;
    }

    public void Put(Media file,int edge,WriteableBitmap bitmap)
    {
        if(TryGet(file,edge,out _))return;
        var key=Key(file);
        if(index.TryGetValue(key,out var old))Remove(old);
        var entry=new Entry(key,file.Size,file.WriteTime,edge,bitmap);
        if(entry.Bytes>budget)return;
        while(recent.Last is {} tail&&(used+entry.Bytes>budget||index.Count>=capacity))Remove(tail);
        index[key]=recent.AddFirst(entry);used+=entry.Bytes;
    }
    void Remove(LinkedListNode<Entry> node)
    {
        recent.Remove(node);index.Remove(node.Value.Path);used-=node.Value.Bytes;
    }

    public void Clear(){recent.Clear();index.Clear();used=0;}
}
