using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace OCStudio.Core;

internal readonly record struct Location(uint Volume, uint Hi, uint Lo)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoNative
    {
        public uint Attributes, CreatedLo, CreatedHi, AccessedLo, AccessedHi, ModifiedLo, ModifiedHi;
        public uint Volume, SizeHi, SizeLo, Links, Hi, Lo;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenDir(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoNative info);

    static FileInfoNative Inspect(string path,bool directory)
    {
        // BACKUP_SEMANTICS permits opening a directory. OPEN_REPARSE_POINT prevents following its final link.
        using var handle = OpenDir(path, 0x80, 7, 0, 3, 0x02200000, 0);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
            throw new IOException(directory?"无法读取资料夹，请检查资料库是否可用。":"无法核对导出文件。");
        if ((info.Attributes & 0x410) != (directory?0x10u:0u)) throw new IOException("路径类型不符，或指向了链接。");
        return info;
    }
    public static Location Read(string path)
    {
        var info=Inspect(path,true);
        return new(info.Volume, info.Hi, info.Lo);
    }
    internal readonly record struct FileStamp(Location Id,ulong Size,ulong Modified,ulong Created);
    internal static FileStamp ReadFile(string path)
    {
        var info=Inspect(path,false);
        static ulong Parts(uint hi,uint lo)=>((ulong)hi<<32)|lo;
        return new(new(info.Volume,info.Hi,info.Lo),Parts(info.SizeHi,info.SizeLo),
            Parts(info.ModifiedHi,info.ModifiedLo),Parts(info.CreatedHi,info.CreatedLo));
    }
    public void Check(string path)
    {
        if (Read(path) != this) throw new IOException("资料库或目录已经更换，请刷新后重试。");
    }
}

internal sealed class LibraryLock : IDisposable
{
    readonly Mutex handle;
    public LibraryLock(Location id,int waitMilliseconds=0)
    {
        handle = new Mutex(false, $@"Global\OCStudio-Record-{id.Volume:X8}-{id.Hi:X8}{id.Lo:X8}");
        try
        {
            if (!handle.WaitOne(waitMilliseconds)) throw new IOException("其他窗口正在保存，请稍后重试。");
        }
        catch (AbandonedMutexException) { }
        catch { handle.Dispose(); throw; }
    }
    public void Dispose() { handle.ReleaseMutex(); handle.Dispose(); }
}

internal static class SafeIO
{
    public const FileAttributes Skip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden;
    public static bool Ignore(FileSystemInfo f) => (f.Attributes & Skip) != 0 || f.Name.StartsWith('.')
        || f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || f.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase);

    public static string Child(string dir, string name, bool create = false)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name != Path.GetFileName(name)
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new IOException("文件名不合法。");
        var path = Path.Combine(dir, name);
        if (create && !Directory.Exists(path)) Directory.CreateDirectory(path);
        Location.Read(path);
        return path;
    }

    public static void CheckAncestors(string path)
    {
        for(var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("不能使用链接或重定向文件夹。");
    }

    public static FileStream Read(string path,int bufferSize=64*1024)
    {
        var f = new FileInfo(path);
        if (!f.Exists || (f.Attributes & Skip) != 0 || f.Name.Contains(':')) throw new IOException($"无法读取普通文件 {f.Name}。");
        CheckAncestors(f.DirectoryName!);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan);
    }

    public static void Write(string target, bool replace, Action<FileStream> write, Action check,
        params Document.Change[] changes)
    {
        var dir = Path.GetDirectoryName(target)!;
        CheckAncestors(dir);
        var id = Location.Read(dir);
        var tmp = Path.Combine(dir, $".oc-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using(var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536))
            {
                created = true;
                write(f);
                f.Flush(true);
            }
            check();
            id.Check(dir);
            if(!replace&&Path.Exists(target))throw new IOException("目标文件已存在，请刷新后重试。");
            // Keep new media under the private name until all related documents have committed.
            // The caller holds the role/provider lock. A late collision must never replace another file.
            int committed=0;
            try
            {
                foreach(var change in changes)change.Prepare();
                foreach(var change in changes){change.Apply();committed++;}
                id.Check(dir);
                File.Move(tmp,target,replace);
                created=false;
            }
            catch(Exception cause)
            {
                List<Exception>? failures=null;
                while(committed>0)
                {
                    try{changes[--committed].Revert();}
                    catch(Exception ex){(failures??=[]).Add(ex);}
                }
                if(failures!=null)
                    throw new IOException("保存未完成，配置恢复受阻。请重新连接资料库后刷新并检查配置。",new AggregateException([cause,..failures]));
                throw;
            }
            finally{foreach(var change in changes)change.Dispose();}
        }
        finally
        {
            if (created) try { id.Check(dir); File.Delete(tmp); } catch { }
        }
    }
    public static void Copy(Stream input,FileStream output,int? zone=null,string? digest=null)
    {
        input.Position = 0;
        var n = input.Length;
        var block=System.Buffers.ArrayPool<byte>.Shared.Rent(128*1024);
        try
        {
            int read;
            while((read=input.Read(block))!=0)output.Write(block,0,read);
        }
        finally{System.Buffers.ArrayPool<byte>.Shared.Return(block,true);}
        if (n != output.Length) throw new IOException("复制不完整。");
        if(digest!=null)
        {
            output.Position=0;
            if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(output))!=digest)
                throw new IOException("导出文件校验失败。");
        }
        DownloadZone.Write(output,zone??DownloadZone.Read(input));
    }
    public static string Unique(string dir, string name, bool folder=false,Func<string,bool>? reserved=null)
    {
        ValidateName(name);
        var stem = folder ? name : Path.GetFileNameWithoutExtension(name);
        var ext = folder ? "" : Path.GetExtension(name);
        var path = Path.Combine(dir,name);
        for(int i=2; Path.Exists(path)||reserved?.Invoke(Path.GetFileName(path))==true; i++)
        {
            string suffix=$" ({i})";
            int count=Math.Min(stem.Length,245-suffix.Length-ext.Length);
            if(count<1)throw new IOException("重名的文件名过长。");
            if(char.IsHighSurrogate(stem[count-1]))count--;
            path=Path.Combine(dir,stem[..count]+suffix+ext);
        }
        return path;
    }
    public static void ValidateName(string name)
    {
        if (name.Length is 0 or > 245 || name.Trim(' ','.').Length==0 || name.TrimEnd(' ','.')!=name
            || name!=Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0
            || name.StartsWith('.') || Reserved(name)) throw new IOException("请使用有效的 Windows 文件名。");
    }
    public static bool Reserved(string name)
        => System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])(\.|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static string ExportName(string raw,string fallback="模板")
    {
        var name = new string(raw.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).Take(100).ToArray())
            .Trim(' ','.');
        if (name.Length==0) return fallback;
        if(char.IsHighSurrogate(name[^1])) name=name[..^1];
        return Reserved(name) ? "_"+name : name;
    }
}

// Each record is an optimistic snapshot. A concurrent edit is a conflict, never permission to replace.
internal sealed class Document
{
    const int Limit = 4 * 1024 * 1024;
    static readonly UTF8Encoding Utf8 = new(false,true);
    static readonly JsonSerializerOptions JsonOptions = new() {WriteIndented = true, Encoder=JavaScriptEncoder.Create(UnicodeRanges.All)};
    public string FilePath { get; }
    readonly string dir;
    readonly Location location;
    byte[]? baseline;
    public JsonObject Data { get; private set; } = new();
    public string? Error { get; private set; }
    public bool Blank => baseline is null || baseline.Length==0;

    readonly DbSnapshot? database;
    public Document(string directory,string name,DbSnapshot? snapshot=null)
    {
        database=snapshot;dir=directory;
        location = snapshot?.Storage.Volume??Location.Read(dir);
        FilePath = Path.Combine(dir,name);
        try
        {
            if(snapshot!=null)
            {
                if(snapshot.Index.Documents.TryGetValue(snapshot.Key(FilePath),out var mapped))
                {
                    baseline=Fingerprint(mapped);Data=mapped.DeepClone().AsObject();
                }
                return;
            }
            baseline = Bytes();
            if (baseline is {Length:>0})
            {
                string text=Utf8.GetString(baseline).TrimStart('\uFEFF').Trim();
                if(text.Length>0) Data=JsonNode.Parse(text,new JsonNodeOptions(),new JsonDocumentOptions{AllowDuplicateProperties=false})?.AsObject()
                    ?? throw new FormatException("需要 JSON 对象。");
            }
        }
        catch(Exception ex) { Protect(ex.Message); }
    }
    public void Protect(string reason) => Error=$"{Path.GetFileName(FilePath)} 已保护 · {reason}";
    byte[]? Bytes()
    {
        if (!File.Exists(FilePath)) return null;
        using var f=SafeIO.Read(FilePath,1);
        if(f.Length>Limit) throw new IOException("配置超过 4 MiB。");
        var b=new byte[checked((int)f.Length)];
        f.ReadExactly(b);
        return b;
    }
    public void Check()
    {
        if(Error!=null) throw new IOException(Error);
        if(database!=null){database.Check();CheckDatabase(database);return;}
        location.Check(dir);
        var now=Bytes();
        if((baseline==null)!=(now==null)|| !baseline.AsSpan().SequenceEqual(now))
            throw new IOException("文件在其他地方被改过，请先刷新。");
    }
    internal static byte[] Encode(JsonObject value)
    {
        using var stream=new MemoryStream();
        try
        {
            JsonSerializer.Serialize(stream,value,JsonOptions);stream.WriteByte(10);
            if(stream.Length>Limit)
            {
                stream.SetLength(0);stream.Position=0;
                JsonSerializer.Serialize(stream,value,LibraryCatalog.Json);stream.WriteByte(10);
                if(stream.Length>Limit)throw new IOException("配置过长，最多支持 4 MiB。");
            }
            return stream.ToArray();
        }
        finally{CryptographicOperations.ZeroMemory(stream.GetBuffer());}
    }
    // The legacy folder format needs the old bytes for rollback. A database
    // document only needs a comparison stamp, not a second plaintext copy.
    internal static byte[] Fingerprint(JsonObject value)
    {
        var encoded=Encode(value);
        try{return SHA256.HashData(encoded);}
        finally{CryptographicOperations.ZeroMemory(encoded);}
    }
    internal void CheckDatabase(DbSnapshot snapshot)
    {
        if(Error!=null)throw new IOException(Error);
        if(snapshot!=database)throw new IOException("资料库来源不匹配。");
        var has=snapshot.Index.Documents.TryGetValue(snapshot.Key(FilePath),out var current);
        if(has!=(baseline!=null)||has&&!baseline.AsSpan().SequenceEqual(Fingerprint(current!)))
            throw new IOException("资料已经更新，请刷新后再试。");
    }
    internal void Accept(JsonObject data,byte[] stamp){baseline=stamp;Data=data;}
    public void Save(JsonObject value)
    {
        if(database!=null){database.Write(w=>w.Save(this,value));return;}
        Check();
        var bytes=Encode(value);
        SafeIO.Write(FilePath,baseline!=null,f=>f.Write(bytes),Check);
        baseline=bytes;
        Data=value;
    }

    // A per-import change owns its temporary file and the exact pre-save bytes. Both the
    // commit and any rollback check the on-disk revision, including edits by other programs.
    public sealed class Change(Document owner,JsonObject value) : IDisposable
    {
        readonly JsonObject original=owner.Data;
        readonly byte[]? prior=owner.baseline;
        byte[]? next;
        string? stage;
        public void Prepare()
        {
            if(owner.database!=null)throw new IOException("数据库资料须在事务中更新。");
            owner.Check();
            if(!ReferenceEquals(prior,owner.baseline))throw new IOException("配置已更新，请先刷新。");
            next=Encode(value);
            var path=Path.Join(owner.dir,$".oc-data-{Guid.NewGuid():N}.tmp");
            SafeIO.CheckAncestors(owner.dir);
            using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            stage=path;
            file.Write(next);
            file.Flush(true);
        }
        public void Apply()
        {
            if(stage==null||next==null||!ReferenceEquals(prior,owner.baseline))
                throw new IOException("配置已更新，本次写入已中止。");
            owner.Check();
            File.Move(stage!,owner.FilePath,prior!=null);
            stage=null;owner.baseline=next;owner.Data=value;
        }
        public void Revert()
        {
            if(next==null||!ReferenceEquals(next,owner.baseline))
                throw new IOException("配置已被再次更新，已保留最新内容。");
            owner.Check();
            if(prior==null)File.Delete(owner.FilePath);
            else SafeIO.Write(owner.FilePath,true,f=>f.Write(prior),owner.Check);
            owner.baseline=prior;owner.Data=original;
        }
        public void Dispose()
        {
            if(stage==null)return;
            try{owner.location.Check(owner.dir);File.Delete(stage);}
            catch(IOException){}catch(UnauthorizedAccessException){}
            stage=null;
        }
    }
}
