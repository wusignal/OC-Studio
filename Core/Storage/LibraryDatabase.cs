using Microsoft.Data.Sqlite;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace OCStudio.Core;

internal sealed class CatalogChangedException(bool reopen):IOException(reopen
    ?"资料库或保护方式已更换，请重新打开资料库。"
    :"其他窗口已更新资料。请按 F5 刷新后再编辑。")
{
    public bool Reopen=>reopen;
}

internal sealed partial class LibraryDatabase:IDisposable
{
    public const string FileName="OC Studio.db";
    const int AppId=0x4F435333;
    public string Root {get;}
    public string FilePath {get;}
    public Location Volume {get;}
    public LibraryProtection Access {get;}
    readonly byte[] header;
    bool disposed;
    public static string PathAt(string folder)=>Path.Combine(folder,FileName);
    public static bool Exists(string folder)=>Path.Exists(PathAt(folder));
    internal LibraryDatabase(string path,LibraryProtection access)
    {
        FilePath=Path.GetFullPath(path);
        Root=Path.GetDirectoryName(FilePath)!;
        Volume=Location.Read(Root);
        Access=access;
        header=access.Header.Encode();
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;Access.Dispose();
    }
    static SqliteCommand Command(SqliteConnection db,string sql,SqliteTransaction? transaction=null,params (string Name,object Value)[] args)
    {
        var command=db.CreateCommand();
        command.CommandText=sql;command.Transaction=transaction;
        foreach(var (key,value) in args)command.Parameters.AddWithValue(key,value);
        return command;
    }
    static void Exec(SqliteConnection db,string sql,SqliteTransaction? transaction=null,params (string Name,object Value)[] args)
    {
        using var cmd=Command(db,sql,transaction,args);
        cmd.ExecuteNonQuery();
    }
    static SqliteConnection OpenFile(string path,bool edit,bool create=false)
    {
        SafeIO.CheckAncestors(Path.GetDirectoryName(path)!);
        foreach(string suffix in new[]{"","-journal","-wal","-shm"})
        {
            var file=path+suffix;
            if(Path.Exists(file)&&(File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                throw new IOException("不允许数据库或日志指向链接。");
        }
        if(create)using(File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=path,Mode=edit?SqliteOpenMode.ReadWrite:SqliteOpenMode.ReadOnly,
            Pooling=false,DefaultTimeout=6,Cache=SqliteCacheMode.Private
        }.ToString());
        try
        {
            db.Open();
            Exec(db,"PRAGMA trusted_schema=OFF; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-4096;");
            if(edit)Exec(db,"PRAGMA synchronous=FULL; PRAGMA secure_delete=ON;");
            if(create)
            {
                Exec(db,$"""
                    PRAGMA page_size=16384;
                    PRAGMA journal_mode=DELETE;
                    PRAGMA application_id={AppId};
                    PRAGMA user_version=1;
                    CREATE TABLE library (id INTEGER PRIMARY KEY CHECK(id=1), header BLOB NOT NULL, revision INTEGER NOT NULL, catalog BLOB NOT NULL, job BLOB);
                    CREATE TABLE assets (id INTEGER PRIMARY KEY, payload BLOB NOT NULL);
                    """);
            }
            else
            {
                using var a=Command(db,"PRAGMA application_id;");
                using var v=Command(db,"PRAGMA user_version;");
                if(a.ExecuteScalar() is not long code||code!=AppId||v.ExecuteScalar() is not 1L)
                    throw new InvalidDataException("无法识别 OC Studio.db，原文件已保留。");
            }
            return db;
        }
        catch{db.Dispose();throw;}
    }
    internal SqliteConnection Connect(bool edit=false,bool create=false)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        Volume.Check(Root);
        return OpenFile(FilePath,edit,create);
    }
    // Two copies can advance independently to the same revision. The existing
    // per-write catalog salt distinguishes them without changing the DB format.
    const int CatalogIdLength=32;
    static (byte[] Header,long Revision,byte[]? Job,byte[]? CatalogId) Identity(SqliteConnection db,SqliteTransaction? tx=null,bool compare=false)
    {
        string stamp=compare?$"substr(catalog,1,{CatalogIdLength})":"NULL";
        using var cmd=Command(db,$"SELECT header,revision,job,{stamp} FROM library WHERE id=1 AND length(header)<=2097152 AND (job IS NULL OR length(job)<=2097152)",tx);
        using var row=cmd.ExecuteReader();
        if(!row.Read())throw new InvalidDataException("资料库头信息异常。");
        return ((byte[])row[0],row.GetInt64(1),row.IsDBNull(2)?null:(byte[])row[2],row[3] as byte[]);
    }
    public static (LockHeader Header,LockHeader? Job) Inspect(string root)
    {
        var path=PathAt(root);
        static (LockHeader Header,LockHeader? Job) ReadState(string file,bool writable)
        {
            using var db=OpenFile(file,writable);
            var info=Identity(db,compare:true);
            var marker=info.Job??ReadMarker(file,info.Header,info.Revision,info.CatalogId);
            return (LockHeader.Parse(info.Header),marker==null?null:LockHeader.Parse(marker));
        }
        try{return ReadState(path,false);}
        catch(SqliteException ex) when(ex.SqliteExtendedErrorCode==776) // SQLITE_READONLY_ROLLBACK
        {
            // Let SQLite recover its own hot rollback journal without creating any database.
            using var guard=new LibraryLock(Location.Read(root),1500);
            return ReadState(path,true);
        }
    }
    long Check(SqliteConnection db,SqliteTransaction? tx=null,DbSnapshot? expected=null,bool allowJob=false)
    {
        var info=Identity(db,tx,expected!=null);
        if(!info.Header.AsSpan().SequenceEqual(header))throw new CatalogChangedException(true);
        if(expected!=null&&(expected.Storage!=this||expected.Revision!=info.Revision||
            !expected.CatalogId.Span.SequenceEqual(info.CatalogId)))throw new CatalogChangedException(false);
        if(!allowJob&&(info.Job!=null||Path.Exists(MarkerPath(FilePath,header))))throw new IOException("资料库正在切换保护方式，请先完成当前任务。");
        return info.Revision;
    }
    public DbSnapshot Load(bool allowJob=false)
    {
        using var db=Connect();
        using var tx=db.BeginTransaction(deferred:true);
        long rev=Check(db,tx,allowJob:allowJob);
        using var cmd=Command(db,"SELECT catalog FROM library WHERE id=1 AND length(catalog)<=$limit",tx,("$limit",LibraryCatalog.MaxLength));
        if(cmd.ExecuteScalar() is not byte[] encoded)throw new InvalidDataException("资料库索引过大或缺失。");
        var catalog=LibraryCatalog.Decode(Access,header,rev,encoded);
        if(catalog.Files.Values.Any(f=>f.Segment< -1||f.Segment>Access.Segment||Access.Protected!=(f.Segment>=0)))
            throw new InvalidDataException("资料库原件的保护状态不完整。");
        return new(this,rev,catalog,encoded[..CatalogIdLength]);
    }
    internal void Current(DbSnapshot snapshot)
    {
        using var db=Connect();
        Check(db,expected:snapshot);
    }
    public Stream Read(Asset asset,bool allowJob=false)
    {
        var db=Connect();
        try
        {
            Check(db,allowJob:allowJob);
            // AssetStream already caches a whole decoded block and clears it
            // on disposal. Avoid an additional plaintext BufferedStream cache.
            return new AssetStream(db,asset,Access);
        }
        catch{db.Dispose();throw;}
    }
    byte[] SaveCatalog(SqliteConnection db,SqliteTransaction tx,LibraryCatalog catalog,long rev)
    {
        var encoded=catalog.Encode(Access,header,rev);
        Exec(db,"INSERT INTO library(id,header,revision,catalog) VALUES(1,$h,$v,$c) ON CONFLICT(id) DO UPDATE SET header=$h,revision=$v,catalog=$c,job=NULL",
            tx,("$h",header),("$v",rev),("$c",encoded));
        return encoded[..CatalogIdLength];
    }
    internal void Write(DbSnapshot snapshot,Action<DbWrite> change)
    {
        using var hold=new LibraryLock(Volume);
        using var db=Connect(true);
        using var tx=db.BeginTransaction();
        long next=checked(Check(db,tx,snapshot)+1);
        var update=new DbWrite(snapshot,db,tx);
        change(update);
        var nextId=SaveCatalog(db,tx,update.Index,next);
        Volume.Check(Root);tx.Commit();
        snapshot.Accept(next,update.Index,nextId);
        update.Apply();
    }
    public void Verify(CancellationToken token=default,Action<int>? progress=null,bool allowJob=false)
    {
        token.ThrowIfCancellationRequested();
        VerifySnapshot(Load(allowJob),token,progress,allowJob);
    }

    // All callers own a private connection for the duration of this check.
    // The pause callback only waits on a gate. Never call SQLite on it, or
    // propagate a managed exception back through the native progress handler.
    internal static void CheckIntegrity(SqliteConnection db,CancellationToken token,Action? pause=null)
    {
        token.ThrowIfCancellationRequested();
        pause?.Invoke();
        token.ThrowIfCancellationRequested();
        var handle=db.Handle!;
        ExceptionDispatchInfo? failure=null;
        int Poll(object? _)
        {
            if(failure!=null||token.IsCancellationRequested)return 1;
            try{pause?.Invoke();return token.IsCancellationRequested?1:0;}
            catch(Exception ex){failure=ExceptionDispatchInfo.Capture(ex);return 1;}
        }
        using var check=Command(db,"PRAGMA integrity_check;");
        using var cancel=token.UnsafeRegister(static h=>SQLitePCL.raw.sqlite3_interrupt((SQLitePCL.sqlite3)h!),handle);
        if(pause!=null)SQLitePCL.raw.sqlite3_progress_handler(handle,256,Poll,null!);
        try
        {
            if(check.ExecuteScalar() as string!="ok")throw new InvalidDataException("资料库完整性检查未通过。");
        }
        catch(SqliteException e) when(e.SqliteErrorCode==SQLitePCL.raw.SQLITE_INTERRUPT)
        {
            failure?.Throw();
            token.ThrowIfCancellationRequested();
            throw;
        }
        finally
        {
            if(pause!=null)SQLitePCL.raw.sqlite3_progress_handler(handle,0,null!,null!);
        }
        failure?.Throw();
        token.ThrowIfCancellationRequested();
        pause?.Invoke();
        token.ThrowIfCancellationRequested();
    }

    void VerifySnapshot(DbSnapshot snapshot,CancellationToken token,Action<int>? progress,bool allowJob,Action? pause=null)
    {
        token.ThrowIfCancellationRequested();
        using var db=Connect();
        Check(db,expected:snapshot,allowJob:allowJob);
        CheckIntegrity(db,token,pause);
        using var count=Command(db,"SELECT count(*) FROM assets");
        if((long)count.ExecuteScalar()! !=snapshot.Index.Files.Count)throw new InvalidDataException("原件数量与索引不符。");
        int n=0;
        foreach(var (path,asset) in snapshot.Index.Files)
        {
            token.ThrowIfCancellationRequested();
            try{AssetStream.VerifyPayload(db,Access,asset,token,pause);}
            catch(InvalidDataException e){throw new InvalidDataException("原件未通过校验 · "+path,e);}
            progress?.Invoke(++n);
        }
        token.ThrowIfCancellationRequested();
        Check(db,expected:snapshot,allowJob:allowJob);
    }
}

internal sealed class DbSnapshot(LibraryDatabase storage,long rev,LibraryCatalog index,byte[] catalogId)
{
    public LibraryDatabase Storage {get;}=storage;
    public long Revision {get;private set;}=rev;
    internal ReadOnlyMemory<byte> CatalogId {get;private set;}=catalogId;
    public LibraryCatalog Index {get;private set;}=index;
    public string Key(string full)=>Path.GetRelativePath(Storage.Root,full).Replace('\\','/');
    public string PathFor(string key)=>Path.Combine(Storage.Root,key.Replace('/',Path.DirectorySeparatorChar));
    public IEnumerable<(FileInfo File,Asset Asset)> Under(string dir)
    {
        var prefix=Key(dir)+"/";
        foreach(var (key,asset) in Index.Files)
            if(key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))yield return (new FileInfo(PathFor(key)),asset);
    }
    public void Check()=>Storage.Current(this);
    public void Write(Action<DbWrite> action)=>Storage.Write(this,action);
    internal void Accept(long revision,LibraryCatalog catalog,byte[] id){Revision=revision;Index=catalog;CatalogId=id;}
}

internal sealed class DbWrite(DbSnapshot owner,SqliteConnection db,SqliteTransaction tx)
{
    public LibraryCatalog Index {get;}=owner.Index.Clone(isolateDocuments:true);
    readonly List<Action> accepted=[];
    public void Add(string key,Stream stream,long? modified=null,int? zone=null)
    {
        LibraryCatalog.PathCheck(key);
        if(Index.Files.ContainsKey(key)||Index.Documents.ContainsKey(key))throw new IOException("已存在同名文件。");
        var asset=AssetStream.Add(db,tx,owner.Storage.Access,stream,modified??DateTime.UtcNow.Ticks,default,zone:zone);
        Index.Files.Add(key,asset);
    }
    public void Remove(string key,Media item)
    {
        if(!Index.Files.Remove(key,out var asset)||!item.RefersTo(asset))
            throw new IOException("原件已变化，请刷新后再删除。");
        using var command=db.CreateCommand();
        command.Transaction=tx;
        command.CommandText="DELETE FROM assets WHERE id=$id";
        command.Parameters.AddWithValue("$id",asset.Id);
        if(command.ExecuteNonQuery()!=1)throw new IOException("找不到要删除的原件。");
    }
    public void Save(Document doc,JsonObject data)
    {
        var path=owner.Key(doc.FilePath);
        doc.CheckDatabase(owner);
        // The caller, live editor and committed catalog must never share a
        // mutable JsonNode. Allocate both copies before the commit boundary.
        var record=data.DeepClone().AsObject();
        var editor=record.DeepClone().AsObject();
        var stamp=Document.Fingerprint(record);
        Index.Documents[path]=record;
        accepted.Add(()=>doc.Accept(editor,stamp));
    }
    public void Apply(){foreach(var action in accepted)action();}
}
