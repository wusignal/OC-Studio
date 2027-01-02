using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace OCStudio.Core;

internal sealed partial class Archive
{
    static string CreateInDatabase(Profile profile,DbSnapshot db)
    {
        var info=profile.Merge(new());
        string name=profile.Name.Trim(),folder=$"'{name}'";
        SafeIO.ValidateName(name);SafeIO.ValidateName(folder);
        _=Profile.From(info,name);
        var parent=Path.Join(db.Storage.Root,Rules.Characters);
        CheckName(parent,name,database:db);
        if(name.Trim('\'',' ','.').Length==0||db.Index.People.Any(p=>p.Equals(folder,StringComparison.OrdinalIgnoreCase)||
            p.Equals(name,StringComparison.OrdinalIgnoreCase)))throw new ArgumentException("已有同名角色，或名称无效。");
        db.Write(w=>{
            w.Index.People.Add(folder);
            string path=Rules.Characters+"/"+folder+"/";
            w.Index.Documents.Add(path+Rules.Info,info);
            w.Index.Documents.Add(path+Rules.Config,new(){["版本"]=1,["图片"]=new JsonArray()});
        });
        return Path.Join(parent,folder);
    }

    static string Available(string original,Func<string,bool> taken)
    {
        SafeIO.ValidateName(original);
        string stem=Path.GetFileNameWithoutExtension(original),ext=Path.GetExtension(original);
        string result=original;
        for(int n=2;taken(result);n++)
        {
            string suffix=$" ({n})";
            int count=Math.Min(stem.Length,245-suffix.Length-ext.Length);
            if(count<1)throw new IOException("重名文件名过长。");
            if(char.IsHighSurrogate(stem[count-1]))count--;
            result=stem[..count]+suffix+ext;
        }
        return result;
    }

    static void ImportTemplateData(DbSnapshot db,List<FileStream> originals,string provider,Action<int>? progress)
    {
        var sources=new Origins(Path.Join(db.Storage.Root,Rules.Templates),db);
        if(!sources.Names.Contains(Origins.RootOf(provider))||provider.Contains('/')&&!sources.Folders.Contains(provider))throw new IOException("请先选择已创建的提供商或文件夹。");
        string prefix=Rules.Templates+"/";
        db.Write(w=>{
            int saved=0;
            foreach(var file in originals)
            {
                string path=Origins.Join(provider,Available(Path.GetFileName(file.Name),name=>{
                    var candidate=Origins.Join(provider,name);
                    return w.Index.Files.ContainsKey(prefix+candidate)||sources.Files.ContainsKey(candidate)||sources.Folders.Contains(candidate);
                }));
                w.Add(prefix+path,file);sources.Files.Add(path,provider);
                progress?.Invoke(++saved);
            }
            w.Save(sources.Doc,sources.Build());
        });
    }

    // The encoder writes to a bounded in-memory stream. Importing into an encrypted
    // library must not create a plaintext PNG in the temporary directory.
    sealed class PngBuffer:MemoryStream
    {
        public override Task WriteAsync(byte[] bytes,int offset,int count,CancellationToken token)
        {
            Check(count);return base.WriteAsync(bytes,offset,count,token);
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> data,CancellationToken token=default)
        {
            Check(data.Length);return base.WriteAsync(data,token);
        }
        public override void Write(byte[] bytes,int offset,int count){Check(count);base.Write(bytes,offset,count);}
        public override void Write(ReadOnlySpan<byte> data){Check(data.Length);base.Write(data);}
        void Check(int count)
        {
            const int limit=402_653_184;
            long size=Position+count;
            if(size>limit)throw new IOException("PNG 超出容量限制。");
            if(size<=Capacity)return;
            // MemoryStream growth otherwise leaves the previous plaintext
            // buffer reachable by the GC until its next collection.
            var previous=GetBuffer();
            Capacity=Math.Min(limit,Math.Max((int)size,Math.Max(65536,Capacity*2)));
            CryptographicOperations.ZeroMemory(previous);
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing&&TryGetBuffer(out var b))CryptographicOperations.ZeroMemory(b.AsSpan());
            base.Dispose(disposing);
        }
    }
    static void ImportData(DbSnapshot db,Person p,Area target,IReadOnlyList<string> paths,PictureInfo info,Action<int>? progress,bool useFileName)
    {
        bool rights=target==Area.Rights;
        if(!rights){info.Validate();p.Config.Check();}
        if(target==Area.Views)p.Info.Check();
        var draft=p.Draft();
        string folder=(rights?Rules.Rights:Rules.Characters)+"/"+p.FolderName+"/";
        string collection=Rules.Collection+"/";
        var views=(p.Profile.Views??[]).ToList();
        var numbers=new ArtworkNumbers(draft.Keys.Where(k=>k.StartsWith(collection,StringComparison.OrdinalIgnoreCase))
            .Concat(views).Append(p.Profile.Avatar??""));
        Converter? converter=null;
        var added=new List<string>();
        Profile? profile=null;
        try{db.Write(w=>{
            int count=0;
            foreach(var path in paths)
            {
                string ext=Path.GetExtension(path).ToLowerInvariant();
                using var input=SafeIO.Read(path);
                if(rights)
                {
                    if(!Rules.RightsFiles.Contains(ext))throw new InvalidDataException("仅接受受支持的图片或文档。");
                    string name=Available(Path.GetFileName(path),file=>w.Index.Files.ContainsKey(folder+file));
                    w.Add(folder+name,input);
                }
                else
                {
                    bool video=target==Area.Art&&VideoFormats.IsVideo(path);
                    if(!video&&!Rules.Imports.Contains(ext))throw new IOException("不支持此格式，视频只能导入稿件。");
                    bool gif=!video&&ext!=".psd"&&GifData.Check(input,ext);
                    string name=numbers.Take(ext==".psd",gif,video?ext:null);
                    string key=collection+name;
                    if(video){VideoFormats.Check(input);w.Add(folder+key,input);}
                    else if(ext==".psd"){Psd.Check(input,true);w.Add(folder+key,input);}
                    else if(gif)w.Add(folder+key,input);
                    else
                    {
                        using var png=new PngBuffer();
                        try{(converter??=new Converter()).ToPng(input,png);}
                        catch(InvalidDataException e)
                        {
                            throw new InvalidDataException($"「{Path.GetFileName(path)}」解码失败，本批文件未导入。{e.Message}",e);
                        }
                        w.Add(folder+key,png,zone:DownloadZone.Read(input));
                    }
                    var mark=info with{Name=paths.Count>1||useFileName&&info.Name.Length==0?ArtworkNumbers.Name(path):info.Name.Trim()};
                    draft.Add(key,mark.Merge(key));added.Add(key);
                    if(target==Area.Views)views.Add(name);
                }
                progress?.Invoke(++count);
            }
            if(!rights)w.Save(p.Config,p.BuildIndex(draft));
            if(target==Area.Views)
            {
                profile=p.Profile with{Views=views.ToArray()};
                w.Save(p.Info,profile.Merge(p.Info.Data));
            }
        });}finally{converter?.Dispose();}
        foreach(var key in added)p.Indexed(key,draft[key],profile);
    }

    public static void ExportOriginal(Media item,string destination)
    {
        SafeIO.ValidateName(Path.GetFileName(destination));
        if(Path.Exists(destination))throw new IOException("同名文件已存在。");
        using var original=item.OpenCurrent();
        SafeIO.Write(destination,false,output=>SafeIO.Copy(original,output,item.Zone,item.Digest),()=>{});
    }
}
