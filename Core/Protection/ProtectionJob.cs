using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace OCStudio.Core;

internal readonly record struct ProtectionStep(int Done,int Total,string Text,bool Finalizing=false);

internal sealed partial class LibraryDatabase
{
    // The active database is kept intact until the full replacement is durable.
    // Checkpoints are committed with the new BLOB in the very same transaction.
    const FileAttributes PrivateFile=FileAttributes.Hidden|FileAttributes.System;
    string JobDirectory(LockHeader target)=>Path.Join(Root,$".oc-lock-{target.Id:N}");
    string PartPath(LockHeader target)
    {
        string name=$".oc-lock-{target.Id:N}.part";
        var legacy=Path.Join(Root,name);
        if(Path.Exists(legacy))return legacy; // v3.0 checkpoints
        var folder=JobDirectory(target);
        if(Path.Exists(folder))Location.Read(folder);
        return Path.Join(folder,name);
    }
    void PrepareFolder(LockHeader target)
    {
        Volume.Check(Root);
        var dir=JobDirectory(target);
        Directory.CreateDirectory(dir);
        Location.Read(dir);
        File.SetAttributes(dir,File.GetAttributes(dir)|PrivateFile);
    }
    void FinishFolder(LockHeader target)
    {
        try
        {
            Volume.Check(Root);
            var folder=JobDirectory(target);
            if(!Directory.Exists(folder))return;
            Location.Read(folder);
            if(!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }
    void VerifySource(SqliteConnection db,LockHeader requested,DbSnapshot? expected=null)
    {
        Check(db,expected:expected,allowJob:true);
        var current=Identity(db,compare:true);
        var marker=current.Job??ReadMarker(FilePath,header,current.Revision,current.CatalogId,Access)??throw new IOException("保护任务已结束。");
        if(!marker.AsSpan().SequenceEqual(requested.Encode()))throw new IOException("保护任务已更改，请重新打开资料库。");
    }
    static bool Extends(LockHeader first,LockHeader next)
    {
        if(first.Id!=next.Id||first.Mode!=next.Mode||next.Segments.Length<first.Segments.Length)return false;
        if(first.Mode!=LockMode.YubiKey&&first.Segments.Length!=next.Segments.Length)return false;
        var prefix=next with{Segments=next.Segments.Take(first.Segments.Length).ToArray()};
        return first.Encode().AsSpan().SequenceEqual(prefix.Encode());
    }

    // The only supported transitions add or remove the user-controlled second
    // layer. A change of factors goes through an explicit removal first.
    public void BeginChange(DbSnapshot snapshot,LibraryProtection target)
    {
        if(snapshot.Storage!=this||Access.Protected==target.Protected||!Access.CanReadAll||!target.CanReadAll)
            throw new InvalidOperationException("请先完成当前保护方式的验证。");
        var part=PartPath(target.Header);
        if(Path.Exists(part))throw new IOException("工作文件已存在。");
        var drive=Path.GetPathRoot(FilePath);
        if(drive!=null&&drive.Length<=3&&new DriveInfo(drive).AvailableFreeSpace<new FileInfo(FilePath).Length+32L*1024*1024)
            throw new IOException("剩余空间不足。切换保护方式时需要约一份资料库的临时空间。");
        using var hold=new LibraryLock(Volume);
        using var db=Connect(true);
        using var tx=db.BeginTransaction();
        Check(db,tx,snapshot);
        foreach(var (path,item) in snapshot.Index.Files)
            if(AssetStream.StoredSize(item.Length,target.Protected)>AssetStream.MaxStoredSize)
                throw new IOException("切换保护后单个文件超出容量限制 · "+Path.GetFileName(path));
        if(snapshot.Index.SigningPublicKey!=null)
        {
            WriteMarker(snapshot,target.Header);
            return;
        }
        Exec(db,"UPDATE library SET job=$h WHERE id=1",tx,("$h",target.Header.Encode()));
        tx.Commit();
    }

    // Read the complete key envelope after a crash. Old segment secrets are
    // deliberately unnecessary when resuming a public-key encryption job.
    public LockHeader LatestTarget(LockHeader initial)
    {
        using(var current=Connect())VerifySource(current,initial);
        var path=PartPath(initial);
        if(!Path.Exists(path))return initial;
        using var db=OpenFile(path,true);
        var result=LockHeader.Parse(Identity(db).Header);
        if(!Extends(initial,result))throw new IOException("待恢复的分段信息不匹配。");
        return result;
    }

    public bool CancelChange(LockHeader initial,LibraryProtection verified,bool preserveInvalid=false)
    {
        using var hold=new LibraryLock(Volume);
        using var db=Connect(true);
        VerifySource(db,initial);
        var required=Access.Protected?Access.Header:initial;
        if(!verified.Protected||!verified.CanReadAll||!required.Encode().AsSpan().SequenceEqual(verified.Header.Encode()))
            throw new UnauthorizedAccessException("请用本次任务的原密码或原 YubiKey 重新验证。");
        // Do not discard a healthy checkpoint if the original medium developed
        // a read error during transfer. Recheck under the same writer lock.
        var original=Load(allowJob:true);
        VerifySnapshot(original,default,null,true);
        VerifySource(db,initial,original);
        string part=PartPath(initial);
        bool retained=false;
        if(Path.Exists(part))
        {
            try
            {
                using var probe=OpenFile(part,true);
                if(!Extends(initial,LockHeader.Parse(Identity(probe).Header)))throw new IOException("工作文件不属于本次任务。");
            }
            catch(Exception ex) when(preserveInvalid&&ex is IOException or InvalidDataException or SqliteException or System.Text.Json.JsonException)
            {
                // On a confirmed rollback a damaged or foreign file is left untouched.
                retained=true;
            }
            if(!retained){Volume.Check(Root);CheckSideFiles(part);File.Delete(part);}
        }
        using var tx=db.BeginTransaction();
        Check(db,tx,original,allowJob:true);
        var info=Identity(db,tx);
        if(info.Job==null)RemoveMarker(original,initial);
        else Exec(db,"UPDATE library SET job=NULL WHERE id=1 AND job=$job",tx,("$job",initial.Encode()));
        tx.Commit();
        if(!retained)FinishFolder(initial);
        return retained;
    }

    static byte[] Fingerprint(SqliteConnection db,Guid source,long version,Asset original,Asset written,LockHeader h,CancellationToken stop,Action? pause)
    {
        using var bytes=new SqliteBlob(db,"assets","payload",written.Id,true);
        if(bytes.Length!=AssetStream.StoredSize(original.Length,h.Mode!=LockMode.None))
            throw new InvalidDataException("已处理原件的长度与索引不相符。");
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var block=System.Buffers.ArrayPool<byte>.Shared.Rent(256*1024);
        try
        {
            while(bytes.Position<bytes.Length)
            {
                stop.ThrowIfCancellationRequested();pause?.Invoke();
                int n=checked((int)Math.Min(block.Length,bytes.Length-bytes.Position));
                bytes.ReadExactly(block.AsSpan(0,n));
                digest.AppendData(block,0,n);
            }
            return Stamp(source,version,original,written,h,digest.GetHashAndReset());
        }
        finally{System.Buffers.ArrayPool<byte>.Shared.Return(block,true);}
    }
    static byte[] Stamp(Guid source,long version,Asset original,Asset written,LockHeader h,byte[] storedHash)
    {
        // Bind every checkpoint to the source revision, both asset identities,
        // the enrolled key prefix and ciphertext. Later segments cannot change it.
        var prefix=h with{Segments=h.Segments.Take(written.Segment+1).ToArray()};
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{source,version,original,written}));
        digest.AppendData(prefix.Encode());
        digest.AppendData(storedHash);
        return digest.GetHashAndReset();
    }
    void PrepareJobPart(string path,LockHeader header)
    {
        if(Path.Exists(path))return;
        string stage=path+".start";
        if(Path.Exists(stage))
        {
            // A killed process may have left an unfinished schema. This file has
            // never held any media. Never follow an unexpected link or directory.
            var f=new FileInfo(stage);
            if((f.Attributes&FileAttributes.ReparsePoint)!=0||f.Length>1024*1024)
                throw new IOException("临时初始化文件异常。");
            Volume.Check(Root);
            File.Delete(stage);
        }
        using(var db=OpenFile(stage,true,true))
        {
            File.SetAttributes(stage,File.GetAttributes(stage)|PrivateFile);
            using var tx=db.BeginTransaction();
            Exec(db,"CREATE TABLE steps (source INTEGER PRIMARY KEY, output INTEGER UNIQUE NOT NULL,salt BLOB NOT NULL, segment INTEGER NOT NULL, digest BLOB NOT NULL);",tx);
            Exec(db,"INSERT INTO library(id,header,revision,catalog) VALUES(1,$h,0,x'00')",tx,("$h",header.Encode()));
            tx.Commit();
        }
        Volume.Check(Root);
        File.Move(stage,path);
    }

    public void ProcessChange(LockHeader initial,LibraryProtection target,Action<ProtectionStep> atBoundary,CancellationToken stop,Action? pause=null)
    {
        using var hold=new LibraryLock(Volume);
        using(var current=Connect())VerifySource(current,initial);
        if(!Extends(initial,target.Header))throw new IOException("处理密钥与当前任务不一致。");
        var source=Load(allowJob:true);
        var index=source.Index.Clone();
        var entries=source.Index.Files.OrderBy(p=>p.Value.Id).ToArray();
        var path=PartPath(initial);
        if(Path.GetDirectoryName(path)==JobDirectory(initial))PrepareFolder(initial);
        PrepareJobPart(path,initial);
        var stage=new LibraryDatabase(path,target); // the caller owns the active protection session
        using(var sourceDb=Connect())
        using(var db=stage.Connect(true))
        {
            VerifySource(sourceDb,initial,source);
            File.SetAttributes(path,File.GetAttributes(path)|PrivateFile);
            var prior=LockHeader.Parse(Identity(db).Header);
            if(!Extends(initial,prior)||!Extends(prior,target.Header))
                throw new IOException("部分内容已在其他窗口继续处理，请重新打开。");
            var completed=new Dictionary<long,(long Id,Guid Salt,int Segment,byte[] Stamp)>();
            using(var query=Command(db,"SELECT source,output,salt,segment,digest FROM steps"))
            using(var cursor=query.ExecuteReader())
                while(cursor.Read())completed.Add(cursor.GetInt64(0),(cursor.GetInt64(1),new Guid((byte[])cursor[2]),cursor.GetInt32(3),(byte[])cursor[4]));
            using(var count=Command(db,"SELECT count(*) FROM assets"))
                if((long)count.ExecuteScalar()! !=completed.Count||completed.Count>entries.Length)
                    throw new IOException("临时资料库的进度不完整。");
            // Commit a new public-only key segment with the first durable object it
            // protects. A cancelled verification must not grow the key list.
            bool newSegment=!prior.Encode().AsSpan().SequenceEqual(target.Header.Encode());
            int n=0;
            while(n<completed.Count)
            {
                stop.ThrowIfCancellationRequested();
                var (key,original)=entries[n];
                if(!completed.TryGetValue(original.Id,out var done))throw new InvalidDataException("任务进度顺序异常。");
                atBoundary(new(completed.Count,entries.Length,$"正在核对已完成的原件  {n+1} / {completed.Count}"));
                var previous=original with{Id=done.Id,Salt=done.Salt,Segment=done.Segment};
                if(done.Segment>target.Segment||done.Segment< -1||target.Protected!=(done.Segment>=0)||
                    !CryptographicOperations.FixedTimeEquals(done.Stamp,Fingerprint(db,Access.Header.Id,source.Revision,original,previous,target.Header,stop,pause)))
                    throw new InvalidDataException("已完成部分未通过校验，原资料库仍然保留。");
                index.Files[key]=previous;
                n++;
            }

            // Commit small files together on removable media. Each durable step
            // contains at most 8 originals or 8 MiB, except a single large asset.
            while(n<entries.Length)
            {
                atBoundary(new(n,entries.Length,target.Protected?"正在加密原件":"正在移除保护"));
                stop.ThrowIfCancellationRequested();
                using var tx=db.BeginTransaction();
                if(newSegment)Exec(db,"UPDATE library SET header=$h WHERE id=1",tx,("$h",target.Header.Encode()));
                long bytes=0;
                int end=Math.Min(entries.Length,n+(entries.Length<=16?1:8));
                do
                {
                    var (key,original)=entries[n];
                    var (written,digest)=AssetStream.Transfer(sourceDb,Access,original,db,tx,target,stop,pause);
                    // A public-only resume cannot read earlier segments. Checkpoints
                    // cover those. Read back each newly written segment before commit.
                    if(!target.CanReadAll)AssetStream.VerifyPayload(db,target,written,stop,pause);
                    var stamp=Stamp(Access.Header.Id,source.Revision,original,written,target.Header,digest);
                    Exec(db,"INSERT INTO steps(source,output,salt,segment,digest) VALUES($s,$d,$k,$n,$h)",tx,
                        ("$s",original.Id),("$d",written.Id),("$k",written.Salt.ToByteArray()),("$n",written.Segment),("$h",stamp));
                    stop.ThrowIfCancellationRequested();
                    index.Files[key]=written;
                    bytes+=original.Length;
                    n++;
                }
                while(n<end&&bytes+entries[n].Value.Length<=8*1024*1024);
                tx.Commit();
                newSegment=false;
            }
            atBoundary(new(n,n,"正在核对资料和文件索引"));
            stop.ThrowIfCancellationRequested();
            using(var tx=db.BeginTransaction())
            {
                if(index.SigningPublicKey!=null)PreserveSeal(sourceDb,db,tx);
                stage.SaveCatalog(db,tx,index,checked(source.Revision+1));
                tx.Commit();
            }
            if(!target.CanReadAll)CheckIntegrity(db,stop,pause);
        }
        var loaded=stage.Load();
        if(loaded.Index.Files.Count!=source.Index.Files.Count||loaded.Index.Documents.Count!=source.Index.Documents.Count||
            loaded.Index.Files.Any(kv=>source.Index.Files[kv.Key].Sha256!=kv.Value.Sha256||source.Index.Files[kv.Key].Zone!=kv.Value.Zone)||
            loaded.Index.Documents.Any(kv=>!System.Text.Json.Nodes.JsonNode.DeepEquals(kv.Value,source.Index.Documents[kv.Key])))
            throw new InvalidDataException("新库与原资料的索引不一致。");
        if(target.CanReadAll)stage.VerifySnapshot(loaded,stop,i=>atBoundary(new(entries.Length,entries.Length,$"正在校验  {i} / {entries.Length}")),false,pause);
        else
        {
            // After a public-key-only restart the earlier private segments are
            // unavailable. Reopen the durable store and verify every checkpoint
            // against the bytes on disk before replacing the source.
            using var check=stage.Connect();
            using var count=Command(check,"SELECT (SELECT count(*) FROM steps),(SELECT count(*) FROM assets)");
            using(var counts=count.ExecuteReader())
                if(!counts.Read()||counts.GetInt64(0)!=entries.Length||counts.GetInt64(1)!=entries.Length)
                    throw new InvalidDataException("暂存原件数量异常，原资料库未替换。");
            for(int i=0;i<entries.Length;i++)
            {
                stop.ThrowIfCancellationRequested();pause?.Invoke();
                var (key,original)=entries[i];var saved=loaded.Index.Files[key];
                atBoundary(new(entries.Length,entries.Length,$"正在校验  {i+1} / {entries.Length}"));
                using var step=Command(check,"SELECT digest FROM steps WHERE source=$s AND output=$o AND salt=$a AND segment=$g AND length(digest)=32",
                    null,("$s",original.Id),("$o",saved.Id),("$a",saved.Salt.ToByteArray()),("$g",saved.Segment));
                if(step.ExecuteScalar() is not byte[] digest||!CryptographicOperations.FixedTimeEquals(digest,
                    Fingerprint(check,Access.Header.Id,source.Revision,original,saved,target.Header,stop,pause)))
                    throw new InvalidDataException("暂存原件未通过校验，原资料库未替换。");
            }
        }
        atBoundary(new(entries.Length,entries.Length,"正在完成切换…",true));
        stop.ThrowIfCancellationRequested();
        CheckExchange(stage);
        using(var active=Connect())VerifySource(active,initial,source);
        stage.Current(loaded);
        stop.ThrowIfCancellationRequested();
        CheckExchange(stage);
        File.SetAttributes(path,File.GetAttributes(path)&~PrivateFile);
        try{File.Move(path,FilePath,true);}
        catch
        {
            if(File.Exists(path))File.SetAttributes(path,File.GetAttributes(path)|PrivateFile);
            throw;
        }
        if(source.Index.SigningPublicKey!=null)
        {
            try{RemoveMarker(source,initial);}
            catch(Exception e)when(e is IOException or InvalidDataException or CryptographicException or UnauthorizedAccessException){}
        }
        FinishFolder(initial);
        // 'steps' contains only ciphertext checksums. It is safe to leave it on
        // disk if power is lost just after the atomic switch.
        try{using var cleanup=OpenFile(FilePath,true);Exec(cleanup,"DROP TABLE IF EXISTS steps");}
        catch(Exception e) when(e is IOException or SqliteException or UnauthorizedAccessException){}
    }
}
