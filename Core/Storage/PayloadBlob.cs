using Microsoft.Data.Sqlite;

namespace OCStudio.Core;

// SQLite limits an individual BLOB to about 1 GB. Allocate contiguous row IDs
// in the writer's transaction. No new table or change to old rows is needed.
// Splits are below the cipher layer: records can straddle rows without changing
// their nonce, authentication context or the digest of the complete original.
internal sealed class PayloadBlob:Stream
{
    // Largest original accepted by the old writer (3777 authentication tags).
    internal const long PlainPart=989_939_568;
    internal static long Count(long length)=>length==0?1:1+(length-1)/PlainPart;
    internal static long PlainSize(long length,long part)=>Math.Min(PlainPart,length-part*PlainPart);
    internal static string PartPath(string path,long part)=>part==0?path:$"/part/{part.ToString(System.Globalization.CultureInfo.InvariantCulture)}/{path}";
    readonly SqliteConnection db;
    readonly long id;
    readonly bool readOnly,plain;
    SqliteBlob? current;
    long part=-1,position;
    bool disposed;

    public PayloadBlob(SqliteConnection db,long id,long length,bool readOnly,bool plain=false)
    {
        this.db=db;this.id=id;this.readOnly=readOnly;
        this.plain=plain;
        Length=plain?length:AssetStream.StoredSize(length);
        SelectPart();
    }
    internal static long Allocate(SqliteConnection db,SqliteTransaction tx,long length,CancellationToken stop)
    {
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="INSERT INTO assets(payload) VALUES(zeroblob($length)); SELECT last_insert_rowid();";
        var size=cmd.Parameters.Add("$length",SqliteType.Integer);
        long id=0;
        for(long i=0;i<Count(length);i++)
        {
            stop.ThrowIfCancellationRequested();
            size.Value=AssetStream.StoredSize(Math.Min(length,(i+1)*PlainPart))-AssetStream.StoredSize(i*PlainPart);
            var row=(long)cmd.ExecuteScalar()!;
            if(i==0)id=row;
            if(row!=checked(id+i))throw new IOException("无法分配连续的原件记录。");
        }
        return id;
    }
    long Start(long index)=>plain?index*PlainPart:AssetStream.StoredSize(index*PlainPart);
    SqliteBlob SelectPart()
    {
        // At the 1 TiB cap all tag bytes together are still less than one
        // part, so the estimate can overshoot by at most one row.
        long index=position/PlainPart;
        if(position<Start(index))index--;
        if(index!=part||current==null)
        {
            current?.Dispose();current=null;
            var next=new SqliteBlob(db,"assets","payload",checked(id+index),readOnly);
            if(next.Length!=Math.Min(Start(index+1),Length)-Start(index))
            {
                next.Dispose();throw new InvalidDataException("原件分段长度不符。");
            }
            current=next;part=index;
        }
        current.Position=position-Start(index);
        return current;
    }
    public override long Length {get;}
    public override long Position
    {
        get=>position;
        set
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(value<0||value>Length)throw new IOException("原件位置无效。");
            position=value;
        }
    }
    public override bool CanSeek=>!disposed;
    public override bool CanRead=>!disposed;
    public override bool CanWrite=>!readOnly&&!disposed;
    public override long Seek(long offset,SeekOrigin origin)=>Position=checked(offset+(origin switch{
        SeekOrigin.Begin=>0,SeekOrigin.Current=>position,SeekOrigin.End=>Length,_=>throw new ArgumentOutOfRangeException(nameof(origin))}));
    public override int Read(byte[] buffer,int offset,int count)=>Read(buffer.AsSpan(offset,count));
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(position==Length||buffer.IsEmpty)return 0;
        int n=SelectPart().Read(buffer);
        if(n==0)throw new EndOfStreamException();
        position+=n;
        return n;
    }
    public override void Write(byte[] buffer,int offset,int count)=>Write(buffer.AsSpan(offset,count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(readOnly||buffer.Length>Length-position)throw new IOException("原件写入范围无效。");
        while(!buffer.IsEmpty)
        {
            var blob=SelectPart();
            int n=(int)Math.Min(buffer.Length,blob.Length-blob.Position);
            blob.Write(buffer[..n]);position+=n;buffer=buffer[n..];
        }
    }
    public override void Flush(){}
    public override void SetLength(long value)=>throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if(disposing){disposed=true;current?.Dispose();}
        base.Dispose(disposing);
    }
}
