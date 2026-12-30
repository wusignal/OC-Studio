using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace OCStudio.Core;

internal sealed partial class AssetStream
{
    // SQLite handles and ordered digests never leave the calling thread. Each
    // worker has independent cipher instances and one bounded pair of buffers.
    // This uses the existing record layout, including its per-record AAD.
    sealed class Worker:IDisposable
    {
        readonly RecordCipher read;
        readonly RecordCipher? write;
        readonly byte[] packed,clear;
        public int Size;
        public int Index;
        public Span<byte> Input=>packed.AsSpan(0,Size+read.Overhead);
        public Span<byte> Output=>packed.AsSpan(0,Size+write!.Overhead);
        public Span<byte> Plain=>clear.AsSpan(0,Size);
        public Worker(LibraryProtection from,Asset original,LibraryProtection? to,Asset? next)
        {
            read=new(from,original.Salt.ToByteArray(),false,original.Segment);
            try
            {
                if(next!=null)write=new(to!,next.Salt.ToByteArray(),false,next.Segment);
                int size=(int)Math.Min(original.Length,Chunk);
                clear=ArrayPool<byte>.Shared.Rent(size);
                try{packed=ArrayPool<byte>.Shared.Rent(size+32);}
                catch{ArrayPool<byte>.Shared.Return(clear,true);throw;}
            }
            catch{read.Dispose();write?.Dispose();throw;}
        }
        public void Process(byte[] context,byte[] outputContext)
        {
            Span<byte> iv=stackalloc byte[12];iv.Clear();
            BinaryPrimitives.WriteInt32LittleEndian(iv,Index);
            read.Decode(iv,Input,Plain,context);
            if(write!=null)write.Encode(iv,Plain,Output,outputContext);
        }
        public void Dispose()
        {
            read.Dispose();write?.Dispose();
            ArrayPool<byte>.Shared.Return(clear,true);
            ArrayPool<byte>.Shared.Return(packed,true);
        }
    }

    static byte[] Pump(SqliteConnection db,LibraryProtection from,Asset original,CancellationToken stop,Action? pause,
        SqliteBlob? destination=null,LibraryProtection? to=null,Asset? next=null)
    {
        using var input=new SqliteBlob(db,"assets","payload",original.Id,true);
        if(input.Length!=StoredSize(original.Length,from.Protected))throw new InvalidDataException("原件长度不符，请检查资料库。");
        using var plainHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var storedHash=destination==null?null:IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var readContext=new byte[16];var writeContext=new byte[16];
        Associated(readContext,original.Id,original.Length);
        if(next!=null)Associated(writeContext,next.Id,next.Length);
        int blocks=checked((int)((original.Length+Chunk-1)/Chunk));
        int lanes=Math.Min(blocks,Math.Clamp(Environment.ProcessorCount-1,1,6));
        var workers=new Worker[lanes];
        try
        {
            for(int i=0;i<lanes;i++)workers[i]=new(from,original,to,next);
            var options=new ParallelOptions{MaxDegreeOfParallelism=Math.Max(1,lanes),CancellationToken=stop};
            void Transform(int i)=>workers[i].Process(readContext,writeContext);
            for(int start=0;start<blocks;start+=lanes)
            {
                pause?.Invoke();
                stop.ThrowIfCancellationRequested();
                int count=Math.Min(lanes,blocks-start);
                for(int i=0;i<count;i++)
                {
                    var w=workers[i];w.Index=start+i;
                    w.Size=(int)Math.Min(Chunk,original.Length-(long)w.Index*Chunk);
                    input.ReadExactly(w.Input);
                }
                if(count==1)Transform(0);
                else
                {
                    try{Parallel.For(0,count,options,Transform);}
                    catch(AggregateException ex) when(ex.Flatten().InnerExceptions.All(e=>e is CryptographicException))
                    {throw new CryptographicException("原件未通过校验。",ex);}
                }
                for(int i=0;i<count;i++)
                {
                    stop.ThrowIfCancellationRequested();
                    var w=workers[i];
                    plainHash.AppendData(w.Plain);
                    // No plaintext needs to survive a blocked write or pause.
                    CryptographicOperations.ZeroMemory(w.Plain);
                }
                if(destination!=null)
                    for(int i=0;i<count;i++)
                    {
                        stop.ThrowIfCancellationRequested();
                        var w=workers[i];
                        storedHash!.AppendData(w.Output);
                        destination.Write(w.Output);
                    }
            }
            if(input.Position!=input.Length||destination!=null&&destination.Position!=destination.Length||
                !string.Equals(Convert.ToHexString(plainHash.GetHashAndReset()),original.Sha256,StringComparison.Ordinal))
                throw new InvalidDataException("原件未通过完整性校验。");
            return storedHash?.GetHashAndReset()??[];
        }
        finally{foreach(var w in workers)w?.Dispose();}
    }

    internal static void VerifyPayload(SqliteConnection db,LibraryProtection source,Asset file,CancellationToken stop,Action? pause=null)
        =>Pump(db,source,file,stop,pause);

    internal static (Asset File,byte[] Digest) Transfer(SqliteConnection fromDb,LibraryProtection from,Asset original,
        SqliteConnection db,SqliteTransaction tx,LibraryProtection target,CancellationToken stop,Action? pause)
    {
        pause?.Invoke();
        stop.ThrowIfCancellationRequested();
        long size=StoredSize(original.Length,target.Protected);
        if(size>MaxStoredSize)throw new IOException("单个原件超出资料库单条记录的容量。");
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="INSERT INTO assets(payload) VALUES(zeroblob($length)); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$length",size);
        var written=original with{Id=(long)cmd.ExecuteScalar()!,Salt=Guid.NewGuid(),Segment=target.Segment};
        using var blob=new SqliteBlob(db,"assets","payload",written.Id,false);
        return (written,Pump(fromDb,from,original,stop,pause,blob,target,written));
    }
}
