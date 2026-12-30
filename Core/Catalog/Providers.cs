using System.Text.Json.Nodes;

namespace OCStudio.Core;

internal sealed class Origins
{
    public Document Doc {get;}
    public Dictionary<string,string> Files {get;}=new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Names {get;}=new(StringComparer.Ordinal);
    public HashSet<string> Folders {get;}=new(StringComparer.OrdinalIgnoreCase);
    public static string RootOf(string path)=>path.Split('/',2)[0];
    public static string ParentOf(string path)=>path.LastIndexOf('/') is int i&&i>0?path[..i]:"";
    public static string Join(string folder,string name)=>folder.Length>0?folder+"/"+name:name;
    public static bool Within(string path,string folder)=>path.Equals(folder,StringComparison.OrdinalIgnoreCase)||
        path.StartsWith(folder+"/",StringComparison.OrdinalIgnoreCase);
    public void NoteFolder(string path)
    {
        if(path.Length==0)return;
        if(path.Length>30000||path.Contains('\\'))throw new InvalidDataException("模板位置无效。");
        var parts=path.Split('/');
        if(parts.Length>128)throw new InvalidDataException("模板位置层级过深。");
        foreach(string part in parts)SafeIO.ValidateName(part);
        Names.Add(parts[0]);
        for(string current=path;current.Contains('/');current=ParentOf(current))
            if(!Folders.Add(current))break;
    }
    public Origins(string folder,DbSnapshot? database=null)
    {
        Doc=new Document(folder,Rules.Config,database);
        if(Doc.Error!=null) throw new IOException(Doc.Error);
        if(Doc.Data["providers"] is JsonNode names)
            foreach(var name in names.AsArray())Names.Add(name!.GetValue<string>());
        if(Doc.Data["folders"] is JsonNode folders)
            foreach(var entry in folders.AsArray())NoteFolder(entry!.GetValue<string>());
        if(Doc.Data["templates"] is JsonNode entries)
        {
            foreach(var (key,n) in entries.AsObject())
            {
                var name=n!.GetValue<string>();
                if(string.IsNullOrWhiteSpace(name))name="";
                if(!Files.TryAdd(key.Replace('\\','/'),name))throw new FormatException("模板来源表包含重复的文件路径，请核对大小写。");
                if(!string.IsNullOrWhiteSpace(name))NoteFolder(name);
            }
        }
        else if(!Doc.Blank && Doc.Data.Count>0 && !Doc.Data.ContainsKey("providers"))
            throw new FormatException("模板来源表缺少 templates 映射，已保护原内容。");
        Names.RemoveWhere(string.IsNullOrWhiteSpace);
    }
    public JsonObject Build()
    {
        var obj=new JsonObject();
        foreach(var (key,value) in Doc.Data)if(key is not "templates" and not "providers" and not "folders")obj[key]=value?.DeepClone();
        var mapping=new JsonObject();
        foreach(var (key,value) in Files) mapping[key]=value;
        obj["templates"]=mapping;
        obj["folders"]=new JsonArray(Folders.Order(StringComparer.OrdinalIgnoreCase).Select(s=>(JsonNode?)JsonValue.Create(s)).ToArray());
        obj["providers"]=new JsonArray(Names.Order(StringComparer.OrdinalIgnoreCase).Select(s=>(JsonNode?)JsonValue.Create(s)).ToArray());
        return obj;
    }
    public void Save()=>Doc.Save(Build());
}

internal sealed partial class Archive
{
    public string? ProviderError {get;private set;}
    public Dictionary<string,int> MissingTemplates {get;}=new(StringComparer.Ordinal);
    void LoadProviders()
    {
        var baseDir=Path.Combine(Root,Rules.Templates);
        if(Database==null&&!Directory.Exists(baseDir))return;
        try
        {
            if(Database==null)Location.Read(baseDir);
            Origins? src=null;
            try { src=new(baseDir,Database); Providers.AddRange(src.Names.Order(StringComparer.OrdinalIgnoreCase));TemplateFolders.UnionWith(src.Folders); }
            catch(Exception e){ProviderError="来源表读取失败 · "+e.Message;Warnings.Add(ProviderError);}
            int skipped=0;
            var missing=new HashSet<string>(src?.Files.Keys.AsEnumerable()??[],StringComparer.OrdinalIgnoreCase);
            foreach(var (file,asset) in Entries(baseDir,Database).Where(f=>f.File.Extension.Equals(".psd",StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var path=file.FullName;
                    if(Database==null){using var f=SafeIO.Read(path,16384);Psd.Check(f,false);}
                    var relative=Path.GetRelativePath(baseDir,path).Replace('\\','/');
                    missing.Remove(relative);
                    string owner=src?.Files.GetValueOrDefault(relative)??"";
                    Templates.Add(new(file,relative,Area.Templates,null,Database,asset){Source=Origins.RootOf(owner),TemplatePath=owner});
                }
                catch { skipped++; }
            }
            if(src!=null&&missing.Count>0)
            {
                foreach(var key in missing)
                {
                    var name=Origins.RootOf(src.Files[key]);
                    MissingTemplates[name]=MissingTemplates.GetValueOrDefault(name)+1;
                }
                Warnings.Add($"{missing.Count} 份模板缺失或不可读，已保留来源记录。");
            }
            Templates.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Relative,b.Relative));
            if(Templates.Any(a=>a.Source==""))Providers.Add("");
            if(skipped>0)Warnings.Add($"已跳过 {skipped} 份无法校验的 PSD。");
        }
        catch(Exception e){ProviderError=e.Message;Warnings.Add(ProviderError);}
    }

    void ChangeProviders(Action<Origins,string> update)
    {
        Volume.Check(Root);
        if(Database!=null)
        {
            string dir=Path.Join(Root,Rules.Templates);
            var info=new Origins(dir,Database);update(info,dir);info.Save();return;
        }
        var folder=SafeIO.Child(Root,Rules.Templates,true);
        var id=Location.Read(folder);
        using var locked=new LibraryLock(id);
        var data=new Origins(folder);
        update(data,folder);
        Volume.Check(Root);id.Check(folder);
        data.Save();
    }

    public void SaveProvider(string? previous,string name)
    {
        name=name.Trim();
        if(name.Length is 0 or >100 || name=="待分配" || name.Any(char.IsControl))
            throw new ArgumentException("请填写有效的提供商名称，最多 100 字。");
        SafeIO.ValidateName(name);
        CheckTemplateDirectoryName("",name);
        if(Database!=null&&previous!=null)
        {
            MoveTemplateFolder(previous,"",name);
            return;
        }
        ChangeProviders((data,dir)=>{
            if(data.Files.ContainsKey(name)||Database?.Index.Files.ContainsKey(Rules.Templates+"/"+name)==true||
                Database==null&&File.Exists(Path.Join(dir,name)))
                throw new IOException("已有同名文件。");
            if(data.Names.Any(n=>n!=previous&&n.Equals(name,StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("已有同名提供商。");
            if(previous!=null)
            {
                if(!data.Names.Remove(previous)) throw new IOException("提供商已变更，请先刷新。");
                foreach(var key in data.Files.Where(k=>k.Value==previous).Select(k=>k.Key).ToArray())data.Files[key]=name;
            }
            data.Names.Add(name);
        });
    }
    public void RemoveEmpty(string name)
    {
        ChangeProviders((data,dir)=>{
            if(name.Length==0||HasTemplateContent(name)||data.Files.ContainsValue(name)||data.Folders.Any(f=>Origins.Within(f,name))||!data.Names.Remove(name))
                throw new IOException("该提供商仍关联模板，或已在别处变更。");
        });
    }
    public void Assign(IEnumerable<Media> items,string name)
    {
        if(Database!=null){MoveTemplates(items.ToArray(),name);return;}
        ChangeProviders((data,dir)=>{
            if(name.Length>0&&!data.Names.Contains(name))throw new ArgumentException("请先新建提供商。");
            foreach(var item in items)
            {
                if(item.Area!=Area.Templates||!Templates.Contains(item)
                    ||Path.GetRelativePath(dir,item.FilePath).Replace('\\','/')!=item.Relative
                    || (data.Files.GetValueOrDefault(item.Relative)??"")!=item.Source)
                    throw new IOException("模板来源已更改，请刷新。");
                using var file=item.OpenCurrent();
                data.Files[item.Relative]=name;
            }
        });
    }

    public void ImportTemplates(IReadOnlyList<string> paths,string provider,Action<int>? progress=null)
    {
        if(paths.Count is 0 or >128)throw new ArgumentException("请选择 1 至 128 份 PSD。");
        var checkedFiles=new List<FileStream>();
        try
        {
            foreach(var path in paths)
            {
                if(!Path.GetExtension(path).Equals(".psd",StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("模板只接受 PSD 原件。");
                var file=SafeIO.Read(path);
                checkedFiles.Add(file);
                try { Psd.Check(file,true); }
                catch(Exception ex){throw new InvalidDataException($"{Path.GetFileName(path)} 未通过 PSD 校验 · {ex.Message}");}
            }
            Volume.Check(Root);
            if(Database!=null){ImportTemplateData(Database,checkedFiles,provider,progress);return;}
            var folder=SafeIO.Child(Root,Rules.Templates,true);
            var id=Location.Read(folder);
            using var locked=new LibraryLock(id);
            var data=new Origins(folder);
            if(!data.Names.Contains(provider))throw new IOException("请先选择已创建的提供商。");
            int saved=0;
            try
            {
                foreach(var file in checkedFiles)
                {
                    id.Check(folder);Volume.Check(Root);data.Doc.Check();
                    var path=SafeIO.Unique(folder,Path.GetFileName(file.Name),reserved:data.Files.ContainsKey);
                    var name=Path.GetFileName(path);
                    if(!data.Files.TryAdd(name,provider))throw new IOException("来源表已有同名记录，请更换文件名。");
                    SafeIO.Write(path,false,outFile=>SafeIO.Copy(file,outFile),()=>{Volume.Check(Root);id.Check(folder);},
                        new Document.Change(data.Doc,data.Build()));
                    saved++;progress?.Invoke(saved);
                }
            }
            catch(Exception e){throw new ImportException(saved,"模板导入已中止。"+e.Message,e);}
        }
        finally {foreach(var f in checkedFiles) f.Dispose();}
    }

    public static void ExportPsd(Media item,string target)
    {
        if(item.Area!=Area.Templates||!Path.GetExtension(target).Equals(".psd",StringComparison.OrdinalIgnoreCase))
            throw new IOException("只允许导出 PSD。");
        SafeIO.ValidateName(Path.GetFileName(target));
        if(Path.Exists(target))throw new IOException("同名文件已存在，请换一个文件名。");
        using var source=item.OpenCurrent();
        Psd.Check(source,true);
        SafeIO.Write(target,false,outFile=>SafeIO.Copy(source,outFile,item.Zone,item.Digest),()=>{});
    }
    public bool IsTemplateDirectory(string path)
    {
        if(Database!=null)return false;
        var relative=Path.GetRelativePath(Path.Join(Root,Rules.Templates),path);
        return !Path.IsPathRooted(relative)&&relative!=".."&&!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
    }

    public string ExportBundle(IReadOnlyList<Media> items,string parent,string label)
    {
        if(items.Count==0)throw new IOException("没有可导出的模板。");
        Volume.Check(Root);
        SafeIO.CheckAncestors(parent);
        var cardFolder=Database==null?SafeIO.Child(Root,Rules.Templates):Path.Join(Root,Rules.Templates);
        var sources=new Origins(cardFolder,Database);
        bool singleRoot=items.All(m=>m.Source==items[0].Source);
        string RelativeFolder(string path)=>!singleRoot?path:path.IndexOf('/') is int n&&n>=0?path[(n+1)..]:"";
        var layout=new ExportRoots(sources.Names.Concat(sources.Folders).Select(RelativeFolder),
            items.Where(m=>RelativeFolder(m.TemplatePath).Length==0).Select(m=>m.NameOnDisk));
        var pid=Location.Read(parent);
        var target=SafeIO.Unique(parent,SafeIO.ExportName(label),true);
        var stage=Path.Combine(parent,$".oc-export-{Guid.NewGuid():N}");
        if(Path.Exists(stage))throw new IOException("临时文件夹已存在。");
        Directory.CreateDirectory(stage);
        var id=Location.Read(stage);
        List<string>written=[],folders=[];
        string Place(string folder)
        {
            var path=stage;
            var parts=layout.Folder(RelativeFolder(folder)).Split('/',StringSplitOptions.RemoveEmptyEntries);
            foreach(string component in parts)
            {
                id.Check(stage);
                SafeIO.ValidateName(component);
                var next=Path.Join(path,component);
                if(!Directory.Exists(next))folders.Add(next);
                path=SafeIO.Child(path,component,true);
            }
            return path;
        }
        try
        {
            var output=new Origins(stage);
            if(singleRoot&&items[0].Source.Length>0&&items.Count==Templates.Count(t=>t.Source==items[0].Source))
            {
                foreach(var folder in sources.Folders.Where(f=>Origins.Within(f,items[0].Source)))
                {
                    output.NoteFolder(folder);
                    Place(folder);
                }
            }
            foreach(var m in items)
            {
                Volume.Check(Root);id.Check(stage);
                if(Database!=null)CheckTemplate(m);
                if(!Templates.Contains(m)||(sources.Files.GetValueOrDefault(m.Relative)??"")!=m.TemplatePath)
                    throw new IOException("来源表发生变化，请先刷新。");
                output.NoteFolder(m.TemplatePath);
                var path=SafeIO.Unique(Place(m.TemplatePath),m.NameOnDisk);
                ExportPsd(m,path);
                written.Add(path);
                output.Files.Add(Path.GetRelativePath(stage,path).Replace('\\','/'),m.TemplatePath);
            }
            output.Save();written.Add(output.Doc.FilePath);
            sources.Doc.Check();pid.Check(parent);id.Check(stage);
            Directory.Move(stage,target);
            return target;
        }
        catch
        {
            try
            {
                pid.Check(parent);id.Check(stage);
                foreach(var path in written){SafeIO.CheckAncestors(Path.GetDirectoryName(path)!);File.Delete(path);}
                foreach(string dir in folders.AsEnumerable().Reverse()){SafeIO.CheckAncestors(dir);Directory.Delete(dir);}
                Directory.Delete(stage);
            }
            catch(IOException){}
            throw;
        }
    }
}
