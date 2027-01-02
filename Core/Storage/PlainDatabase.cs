using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace OCStudio.Core;

internal sealed partial class LibraryDatabase
{
    const int PlainId=0x4F435034; // OCP4. A portable database contains ordinary JSON and raw file bytes.

    public string ExportPlain(DbSnapshot snapshot,string folder,CancellationToken stop)
    {
        SafeIO.CheckAncestors(folder);
        string dest=SafeIO.Unique(folder,$"OC_Studio_{DateTime.Now:yyyyMMdd_HHmmss}.db");
        string stage=Path.Join(folder,$".oc-export-{Guid.NewGuid():N}.tmp");
        using var source=Connect();
        using var read=source.BeginTransaction(deferred:true);
        Check(source,read,snapshot);
        using(File.Open(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
        try
        {
            using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=stage,Mode=SqliteOpenMode.ReadWrite,Pooling=false,Cache=SqliteCacheMode.Private
            }.ToString()))
            {
                db.Open();
                Exec(db,$"""
                    PRAGMA page_size=16384;
                    PRAGMA journal_mode=DELETE;
                    PRAGMA synchronous=FULL;
                    PRAGMA application_id={PlainId};
                    PRAGMA user_version=1;
                    CREATE TABLE library(id INTEGER PRIMARY KEY, catalog TEXT NOT NULL);
                    CREATE TABLE assets(id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE, payload BLOB NOT NULL);
                    """);
                using var tx=db.BeginTransaction();
                Exec(db,"INSERT INTO library VALUES(1,$json)",tx,("$json",JsonSerializer.Serialize(snapshot.Index,LibraryCatalog.Json)));
                foreach(var (path,asset) in snapshot.Index.Files)
                {
                    stop.ThrowIfCancellationRequested();
                    for(long part=0;part<PayloadBlob.Count(asset.Length);part++)
                    {
                        stop.ThrowIfCancellationRequested();
                        Exec(db,"INSERT INTO assets VALUES($id,$path,zeroblob($size))",tx,
                            ("$id",asset.Id+part),("$path",PayloadBlob.PartPath(path,part)),("$size",PayloadBlob.PlainSize(asset.Length,part)));
                    }
                    using var input=new AssetStream(source,asset,Access,true);
                    using var output=new PayloadBlob(db,asset.Id,asset.Length,false,true);
                    var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(256*1024);
                    try
                    {
                        while(input.Position<input.Length)
                        {
                            stop.ThrowIfCancellationRequested();
                            int n=input.Read(buffer);
                            if(n==0)throw new EndOfStreamException();
                            output.Write(buffer,0,n);
                        }
                    }
                    finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer,true);}
                }
                tx.Commit();
            }
            stop.ThrowIfCancellationRequested();
            CheckSideFiles(dest);
            File.Move(stage,dest);
            return dest;
        }
        finally{if(File.Exists(stage))File.Delete(stage);}
    }

    public void ImportDatabase(DbSnapshot current,string path,CancellationToken stop)
    {
        if(Path.GetFullPath(path).Equals(FilePath,StringComparison.OrdinalIgnoreCase))
            throw new IOException("请另选一个存档。");
        CheckSideFiles(path);
        using var input=SafeIO.Read(path);
        int zone=DownloadZone.Read(input);
        using var source=OpenFile(path,false,interchange:true);
        using var read=source.BeginTransaction(deferred:true);
        using var kind=Command(source,"PRAGMA application_id",read);
        bool raw=kind.ExecuteScalar() is long id&&id==PlainId;
        using var index=Command(source,"SELECT CAST(catalog AS BLOB) FROM library WHERE id=1 AND length(CAST(catalog AS BLOB))<=$limit",read,("$limit",LibraryCatalog.MaxLength));
        if(index.ExecuteScalar() is not byte[] data)throw new InvalidDataException("未找到存档目录。");
        var state=raw?default:Identity(source,read);
        if(state.Job!=null)throw new InvalidDataException("请先在旧版中完成待处理任务。");
        using var legacy=raw?null:new LibraryProtection(LockHeader.Parse(state.Header));
        if(raw)
        {
            // Missing JSON properties must not silently become the initial empty catalog.
            using var doc=JsonDocument.Parse(data);
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("People",out _)||
                !root.TryGetProperty("Files",out _)||!root.TryGetProperty("Documents",out _))
                throw new InvalidDataException("存档缺少必要的目录字段。");
        }
        var catalog=raw?JsonSerializer.Deserialize<LibraryCatalog>(data,LibraryCatalog.Json)
            :LibraryCatalog.Decode(legacy!,state.Header,state.Revision,data);
        if(catalog==null)throw new InvalidDataException("存档目录为空。");
        catalog.Validate();
        catalog=catalog.Clone();
        stop.ThrowIfCancellationRequested();
        var owners=catalog.People.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var pathInCatalog in catalog.Files.Keys.Concat(catalog.Documents.Keys))
        {
            var parts=pathInCatalog.Split('/');
            if(parts[0]!=Rules.Templates&&(parts.Length<3||!owners.Contains(parts[1])))
                throw new InvalidDataException("存档中存在无所属角色的文件。");
        }
        Archive.CheckCandidate(new(this,current.Revision,catalog,current.CatalogId.ToArray()));
        using var count=Command(source,"SELECT count(*) FROM assets",read);
        if(count.ExecuteScalar() is not long total||total!=catalog.Files.Values.Sum(a=>PayloadBlob.Count(a.Length)))
            throw new InvalidDataException("存档原件数量不符。");

        if(raw)
        {
            // Match both representations so a broken path mapping cannot silently
            // attach an intact file to another character.
            using var mapping=Command(source,"SELECT id,path,length(payload),typeof(payload) FROM assets ORDER BY id",read);
            using var rows=mapping.ExecuteReader();
            foreach(var (key,asset) in catalog.Files.OrderBy(p=>p.Value.Id))
            for(long part=0;part<PayloadBlob.Count(asset.Length);part++)
            {
                stop.ThrowIfCancellationRequested();
                if(!rows.Read()||rows.GetString(1)!=PayloadBlob.PartPath(key,part)||asset.Id+part!=rows.GetInt64(0)||
                    PayloadBlob.PlainSize(asset.Length,part)!=rows.GetInt64(2)||rows.GetString(3)!="blob")
                    throw new InvalidDataException("存档中的文件路径或原件记录不一致。");
            }
        }
        // Keep the current library intact until the entire replacement is ready to commit.
        using var hold=new LibraryLock(Volume);
        using var db=Connect(true);
        using var tx=db.BeginTransaction();
        long next=checked(Check(db,tx,current)+1);
        Exec(db,"DELETE FROM assets",tx);
        foreach(var (key,old) in catalog.Files.ToArray())
        {
            stop.ThrowIfCancellationRequested();
            using Stream content=raw?new PayloadBlob(source,old.Id,old.Length,true,true):
                new AssetStream(source,old,legacy!,true);
            if(content.Length!=old.Length)throw new InvalidDataException("存档原件长度异常。");
            var stored=AssetStream.Add(db,tx,Access,content,old.Modified,stop,zone:Math.Max(zone,old.Zone));
            if(!stored.Sha256.Equals(old.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("存档内容损坏，未覆盖当前资料库。");
            catalog.Files[key]=stored;
        }
        stop.ThrowIfCancellationRequested();
        var stamp=SaveCatalog(db,tx,catalog,next);
        Volume.Check(Root);
        tx.Commit();
        current.Accept(next,catalog,stamp);
    }
}
