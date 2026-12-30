using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace OCStudio.Core;

internal sealed partial class LibraryDatabase
{
    // A dedicated, freshly created one-row B-tree holds a fixed-size inline
    // signature. Only that field is omitted from the digest. The encrypted
    // catalog (including the public key), schema, free pages, and every other
    // byte of the physical database participate in the signature.
    const int SealSize=1024;
    readonly record struct SealSlot(long Page,int PageSize,byte[] Value);
    static void PutSeal(SqliteConnection db,SqliteTransaction tx,byte[] value)
    {
        Exec(db,"DROP TABLE IF EXISTS oc_signature",tx);
        Exec(db,"CREATE TABLE oc_signature (id INTEGER PRIMARY KEY CHECK(id=1),seal BLOB NOT NULL CHECK(length(seal)=1024))",tx);
        Exec(db,"INSERT INTO oc_signature(id,seal) VALUES(1,$s)",tx,("$s",value));
    }
    static SealSlot GetSeal(SqliteConnection db)
    {
        using var q=Command(db,"SELECT rootpage FROM sqlite_schema WHERE type='table' AND name='oc_signature'");
        if(q.ExecuteScalar() is not long page||page<2)throw new InvalidDataException("缺少签名。");
        using var size=Command(db,"PRAGMA page_size");
        int block=checked((int)(long)size.ExecuteScalar()!);
        using var field=Command(db,"SELECT seal FROM oc_signature WHERE id=1 AND length(seal)=1024");
        if(block is <4096 or >65536||field.ExecuteScalar() is not byte[] {Length:SealSize} seal)
            throw new InvalidDataException("签名记录不完整。");
        return new(page,block,seal);
    }
    static void PreserveSeal(SqliteConnection source,SqliteConnection target,SqliteTransaction tx)
    {
        byte[] value;
        try{value=GetSeal(source).Value;}
        catch(InvalidDataException){value=new byte[SealSize];} // an already missing signature remains invalid
        PutSeal(target,tx,value);
    }
    static long LocateSeal(FileStream file,SealSlot slot)
    {
        long offset=checked((slot.Page-1)*slot.PageSize);
        if(offset<slot.PageSize||offset>file.Length-slot.PageSize)throw new InvalidDataException("签名位置异常。");
        var page=new byte[slot.PageSize];
        file.Position=offset;file.ReadExactly(page);
        int index=page.AsSpan().IndexOf(slot.Value);
        if(page[0]!=13||BinaryPrimitives.ReadUInt16BigEndian(page.AsSpan(3))!=1||
            index<10||page.AsSpan(index+1).IndexOf(slot.Value)>=0)
            throw new InvalidDataException("签名页不完整。");
        return offset+index;
    }
    static byte[] DigestFile(FileStream file,long slot,SigningKey key,CancellationToken token)
    {
        using var digest=IncrementalHash.CreateHash(key.Hash);
        digest.AppendData("OC Studio PIV 9C / signed database v1"u8);
        Span<byte> scope=stackalloc byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(scope,slot);
        BinaryPrimitives.WriteInt64LittleEndian(scope[8..],file.Length);
        digest.AppendData(scope);
        var bytes=ArrayPool<byte>.Shared.Rent(1024*1024);
        try
        {
            file.Position=0;
            while(file.Position<file.Length)
            {
                token.ThrowIfCancellationRequested();
                long start=file.Position;
                int n=(int)Math.Min(file.Length-start,bytes.Length);
                file.ReadExactly(bytes.AsSpan(0,n));
                long first=Math.Max(slot,start),last=Math.Min(start+n,slot+SealSize);
                if(last>first)bytes.AsSpan((int)(first-start),(int)(last-first)).Clear();
                digest.AppendData(bytes,0,n);
            }
            return digest.GetHashAndReset();
        }
        finally{ArrayPool<byte>.Shared.Return(bytes,true);}
    }

    public bool VerifySignature(DbSnapshot snapshot,CancellationToken token=default)
    {
        if(snapshot.Storage!=this||snapshot.Index.SigningPublicKey==null)throw new IOException("资料库尚未签名。");
        using var guard=new LibraryLock(Volume);
        Volume.Check(Root);
        SealSlot slot;
        using(var db=Connect())
        {
            Check(db,expected:snapshot);
            try{slot=GetSeal(db);}
            catch(Exception e) when(e is InvalidDataException or OverflowException or SqliteException {SqliteErrorCode:1 or 11 or 26}){return false;}
        }
        try
        {
            using var file=new FileStream(FilePath,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
            return Matches(file,slot,snapshot.Index.SigningPublicKey,token);
        }
        catch(Exception e) when(e is InvalidDataException or CryptographicException or NotSupportedException or OverflowException or EndOfStreamException)
        {return false;}
    }
    static bool Matches(FileStream file,SealSlot slot,byte[] publicKey,CancellationToken token)
    {
        int length=BinaryPrimitives.ReadUInt16LittleEndian(slot.Value);
        if(length is <8 or >512||slot.Value.AsSpan(length+2).ContainsAnyExcept((byte)0))return false;
        using var key=new SigningKey(publicKey);
        var digest=DigestFile(file,LocateSeal(file,slot),key,token);
        return key.Verify(digest,slot.Value.AsSpan(2,length));
    }

    public void RemoveSignature(DbSnapshot snapshot)
    {
        if(snapshot.Storage!=this||snapshot.Index.SigningPublicKey==null)throw new IOException("没有可移除的签名。");
        using var guard=new LibraryLock(Volume);
        using var db=Connect(true);
        using var tx=db.BeginTransaction();
        long next=checked(Check(db,tx,snapshot)+1);
        var index=snapshot.Index.Clone();index.SigningPublicKey=null;
        Exec(db,"DROP TABLE IF EXISTS oc_signature",tx);
        var nextId=SaveCatalog(db,tx,index,next);
        Volume.Check(Root);tx.Commit();snapshot.Accept(next,index,nextId);
    }
    FileStream ExclusiveSource(CancellationToken token)
    {
        for(int attempt=0;;attempt++)
        {
            token.ThrowIfCancellationRequested();
            try{return new FileStream(FilePath,FileMode.Open,FileAccess.Read,FileShare.None,65536,FileOptions.SequentialScan);}
            catch(IOException e) when((e.HResult&65535) is 32 or 33&&attempt<30){Thread.Sleep(80);}
        }
    }

    public void SignDatabase(DbSnapshot snapshot,byte[] publicKey,Func<byte[],byte[]> sign,CancellationToken token=default,Action<string>? report=null)
    {
        if(snapshot.Storage!=this)throw new IOException("请先刷新资料库。");
        using var key=new SigningKey(publicKey);
        using var guard=new LibraryLock(Volume);
        Current(snapshot);
        var folder=Path.Join(Root,".oc-sign-"+Guid.NewGuid().ToString("N"));
        if(Path.Exists(folder))throw new IOException("无法准备签名目录。");
        Directory.CreateDirectory(folder);
        var created=Location.Read(folder);
        var path=Path.Join(folder,"signing.tmp");
        bool made=false,marked=false;
        try
        {
            File.SetAttributes(folder,File.GetAttributes(folder)|PrivateFile);
            MarkSigningWorkspace(new(folder,created));marked=true;
            using(var original=ExclusiveSource(token))
            {
                Volume.Check(Root);
                if(new[]{"-wal","-shm","-journal"}.Any(s=>Path.Exists(FilePath+s)))throw new IOException("数据库仍在使用，请关闭其他窗口后重试。");
                report?.Invoke("正在核对资料库…");
                token.ThrowIfCancellationRequested();
                using(var copy=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    made=true;
                    var block=ArrayPool<byte>.Shared.Rent(1024*1024);
                    try
                    {
                        while(original.Position<original.Length)
                        {
                            token.ThrowIfCancellationRequested();
                            int n=(int)Math.Min(block.Length,original.Length-original.Position);
                            original.ReadExactly(block.AsSpan(0,n));
                            copy.Write(block,0,n);
                        }
                    }
                    finally{ArrayPool<byte>.Shared.Return(block,true);}
                    token.ThrowIfCancellationRequested();
                    copy.Flush(true);
                }
                var stage=new LibraryDatabase(path,Access);
                var current=stage.Load();
                if(current.Revision!=snapshot.Revision||!current.CatalogId.Span.SequenceEqual(snapshot.CatalogId.Span))
                    throw new CatalogChangedException(false);
                stage.VerifySnapshot(current,token,null,false);
                var placeholder=RandomNumberGenerator.GetBytes(SealSize);
                SealSlot slot;
                using(var db=stage.Connect(true))
                {
                    using(var tx=db.BeginTransaction())
                    {
                        long next=checked(stage.Check(db,tx,current)+1);
                        var index=current.Index.Clone();
                        index.SigningPublicKey=publicKey.ToArray();
                        PutSeal(db,tx,placeholder);
                        stage.SaveCatalog(db,tx,index,next);
                        tx.Commit();
                    }
                    slot=GetSeal(db);
                    if(!slot.Value.AsSpan().SequenceEqual(placeholder))throw new InvalidDataException("签名位置校验失败。");
                }
                using(var edit=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.SequentialScan))
                {
                    var at=LocateSeal(edit,slot);
                    var digest=DigestFile(edit,at,key,token);
                    report?.Invoke("正在使用 9C 签名，请按需触摸 YubiKey。");
                    token.ThrowIfCancellationRequested();
                    var signed=sign(digest.ToArray());
                    if(signed.Length is <8 or >512||!key.Verify(digest,signed))throw new CryptographicException("签名校验失败。");
                    var payload=new byte[SealSize];
                    BinaryPrimitives.WriteUInt16LittleEndian(payload,(ushort)signed.Length);
                    signed.CopyTo(payload,2);
                    edit.Position=at;edit.Write(payload);edit.Flush(true);
                }
                report?.Invoke("正在验签…");
                token.ThrowIfCancellationRequested();
                var final=stage.Load();
                using(var check=stage.Connect())
                {
                    CheckIntegrity(check,token);
                    slot=GetSeal(check);
                }
                using var read=File.OpenRead(path);
                if(final.Index.SigningPublicKey==null||!publicKey.AsSpan().SequenceEqual(final.Index.SigningPublicKey)||
                    !Matches(read,slot,publicKey,token))throw new InvalidDataException("签名不匹配，原资料库未替换。");
                token.ThrowIfCancellationRequested();
                created.Check(folder);
                CheckExchange(stage);
            }
            File.Move(path,FilePath,true);
            made=false;
        }
        finally
        {
            try
            {
                Volume.Check(Root);created.Check(folder);
                if(made&&File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0)File.Delete(path);
                if(marked&&!File.Exists(path)&&!File.Exists(path+"-journal"))
                    File.Delete(Path.Join(folder,Receipt));
                if(!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
    }
}
