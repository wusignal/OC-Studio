using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace OCStudio.Core;

internal sealed record Asset(long Id,long Length,long Modified,string Sha256,Guid Salt,int Segment)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Zone {get;init;}
}

internal sealed partial class AssetStream:Stream
{
    // Streaming, with at most one decoded chunk per active image. WinRT's image
    // codecs and the layered PSD reader both require random access.
    const int Chunk=256*1024;
    readonly SqliteConnection connection;
    readonly SqliteBlob blob;
    readonly Asset asset;
    readonly RecordCipher cipher;
    readonly byte[] plain=[],encoded=[],nonce=new byte[12],aad=new byte[16];
    int loaded=-1;
    long position;
    bool disposed;
    readonly bool leaveOpen;
    public override long Length=>asset.Length;
    public override bool CanSeek=>!disposed;
    public override bool CanRead=>!disposed;
    public override bool CanWrite=>false;
    public override long Position {get{lock(blob)return position;}set=>Seek(value,SeekOrigin.Begin);}
    internal const long MaxStoredSize=990_000_000;
    internal static long StoredSize(long length,bool extra)=>checked(length+(length+Chunk-1)/Chunk*(extra?32:16));
    static void Associated(Span<byte> target,long id,long length)
    {
        BinaryPrimitives.WriteInt64LittleEndian(target,id);
        BinaryPrimitives.WriteInt64LittleEndian(target[8..],length);
    }
    public AssetStream(SqliteConnection connection,Asset asset,LibraryProtection protection,bool leaveOpen=false)
    {
        this.connection=connection;this.asset=asset;this.leaveOpen=leaveOpen;
        blob=new SqliteBlob(connection,"assets","payload",asset.Id,true);
        try
        {
            if(blob.Length!=StoredSize(asset.Length,protection.Protected))throw new InvalidDataException("原件长度不符，请检查资料库。");
            cipher=new(protection,asset.Salt.ToByteArray(),false,asset.Segment);
            int capacity=(int)Math.Min(asset.Length,Chunk);
            plain=System.Buffers.ArrayPool<byte>.Shared.Rent(capacity);
            try{encoded=System.Buffers.ArrayPool<byte>.Shared.Rent(capacity+cipher.Overhead);}
            catch
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(plain,true);
                cipher.Dispose();throw;
            }
            Associated(aad,asset.Id,asset.Length);
        }
        catch{blob.Dispose();throw;}
    }
    public override long Seek(long offset,SeekOrigin origin)
    {
        lock(blob)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            long start=origin switch{SeekOrigin.Begin=>0,SeekOrigin.Current=>position,SeekOrigin.End=>Length,_=>throw new ArgumentOutOfRangeException(nameof(origin))};
            long next=checked(start+offset);
            if(next<0)throw new IOException("图片读取位置无效。");
            return position=next;
        }
    }
    public override int Read(byte[] buffer,int offset,int count)=>Read(buffer.AsSpan(offset,count));
    public override int ReadByte()
    {
        Span<byte> one=stackalloc byte[1];
        return Read(one)==0?-1:one[0];
    }
    public override int Read(Span<byte> target)
    {
        // A cancelled WinRT decoder can close a stream while a read is still in flight.
        lock(blob)return ReadChunk(target);
    }
    int ReadChunk(Span<byte> target)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(position>=Length||target.IsEmpty)return 0;
        int wanted=(int)Math.Min(target.Length,Length-position);

        int filled=0;
        while(filled<wanted)
        {
            int index=checked((int)(position/Chunk));
            int length=(int)Math.Min(Chunk,Length-(long)index*Chunk);
            if(index!=loaded)
            {
                loaded=-1;
                blob.Position=(long)index*(Chunk+cipher.Overhead);
                blob.ReadExactly(encoded.AsSpan(0,length+cipher.Overhead));
                BinaryPrimitives.WriteInt32LittleEndian(nonce,index);
                cipher.Decode(nonce,encoded.AsSpan(0,length+cipher.Overhead),plain.AsSpan(0,length),aad);
                loaded=index;
            }
            int offset=(int)(position%Chunk),n=Math.Min(length-offset,wanted-filled);
            plain.AsSpan(offset,n).CopyTo(target[filled..]);
            filled+=n;position+=n;
        }
        return filled;
    }
    public override void Flush(){}
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if(disposing)lock(blob)
        {
            if(disposed)return;
            disposed=true;cipher?.Dispose();
            System.Buffers.ArrayPool<byte>.Shared.Return(plain,true);
            System.Buffers.ArrayPool<byte>.Shared.Return(encoded,true);
            try{blob.Dispose();}finally{if(!leaveOpen)connection.Dispose();}
        }
        base.Dispose(disposing);
    }

    public static Asset Add(SqliteConnection db,SqliteTransaction transaction,LibraryProtection protection,
        Stream input,long modified,CancellationToken stop,Action? pause=null,int? zone=null)
    {
        int origin=zone??DownloadZone.Read(input);
        long size=input.Length;
        if(size<0||StoredSize(size,protection.Protected)>MaxStoredSize)throw new IOException("单个原件超出资料库单条记录的容量。");
        input.Position=0;
        using var cmd=db.CreateCommand();
        cmd.Transaction=transaction;
        cmd.CommandText="INSERT INTO assets(payload) VALUES(zeroblob($length)); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$length",StoredSize(size,protection.Protected));
        long id=(long)cmd.ExecuteScalar()!;
        using var blob=new SqliteBlob(db,"assets","payload",id,false);
        Guid salt=Guid.NewGuid();
        using var cipher=new RecordCipher(protection,salt.ToByteArray(),false,protection.Segment);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bytes=System.Buffers.ArrayPool<byte>.Shared.Rent(Chunk);
        var packed=System.Buffers.ArrayPool<byte>.Shared.Rent(Chunk+cipher.Overhead);
        Span<byte> iv=stackalloc byte[12];iv.Clear();
        Span<byte> context=stackalloc byte[16];Associated(context,id,size);
        try
        {
            for(int index=0;index*(long)Chunk<size;index++)
            {
                stop.ThrowIfCancellationRequested();
                pause?.Invoke();
                int length=(int)Math.Min(Chunk,size-index*(long)Chunk);
                var segment=bytes.AsSpan(0,length);
                input.ReadExactly(segment);
                hash.AppendData(segment);
                BinaryPrimitives.WriteInt32LittleEndian(iv,index);
                cipher.Encode(iv,segment,packed.AsSpan(0,length+cipher.Overhead),context);
                blob.Write(packed.AsSpan(0,length+cipher.Overhead));
            }
            if(input.Length!=size||blob.Position!=blob.Length)throw new IOException("原件写入不完整。");
            return new(id,size,modified,Convert.ToHexString(hash.GetHashAndReset()),salt,protection.Segment){Zone=origin};
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(bytes,true);
            System.Buffers.ArrayPool<byte>.Shared.Return(packed,true);
        }
    }
}
