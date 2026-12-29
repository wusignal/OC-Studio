namespace OCStudio.Core;

internal sealed partial class Archive
{
    sealed record FilePlace(string Folder,string Name);
    internal static void CheckTemplateName(string name)
    {
        SafeIO.ValidateName(name);
        if(!Path.GetExtension(name).Equals(".psd",StringComparison.OrdinalIgnoreCase)||Path.GetFileNameWithoutExtension(name).Length==0)
            throw new ArgumentException("模板必须使用 PSD 文件名。");
    }
    public bool HasTemplateFolder(string path)
    {
        if(Database==null)return path.Contains('/')?TemplateFolders.Contains(path):Providers.Contains(path);
        var source=new Origins(Path.Join(Root,Rules.Templates),Database);
        return path.Contains('/')?source.Folders.Contains(path):source.Names.Contains(path);
    }
    public IEnumerable<string> ChildrenOf(string path)=>TemplateFolders.Where(f=>Origins.ParentOf(f).Equals(path,StringComparison.OrdinalIgnoreCase))
        .Order(StringComparer.CurrentCultureIgnoreCase);

    // Catalog paths carry the real PSD filenames. Moving a directory updates
    // every nested path and its location record in a single database transaction.
    void ChangeLayout(Action<Origins,Dictionary<string,FilePlace>> edit,bool normalize=false)
    {
        var snapshot=Database??throw new IOException("请先打开资料库。");
        Volume.Check(Root);
        var sources=new Origins(Path.Join(Root,Rules.Templates),snapshot);
        sources.Doc.Check();
        var layout=sources.Files.ToDictionary(k=>k.Key,k=>new FilePlace(k.Value,Path.GetFileName(k.Key)),StringComparer.OrdinalIgnoreCase);
        foreach(var file in Templates)
            if(snapshot.Index.Files.ContainsKey(Rules.Templates+"/"+file.Relative))
                layout.TryAdd(file.Relative,new(file.TemplatePath,file.NameOnDisk));
        edit(sources,layout);
        string prefix=Rules.Templates+"/";
        snapshot.Write(w=>{
            var files=new Dictionary<string,Asset>(StringComparer.OrdinalIgnoreCase);
            foreach(var key in layout.Keys)
                if(w.Index.Files.Remove(prefix+key,out var original))files.Add(key,original);
            sources.Files.Clear();
            foreach(var path in sources.Folders)
            {
                if(!sources.Names.Contains(Origins.RootOf(path)))throw new IOException("文件夹缺少所属提供商。");
                if(Origins.ParentOf(path).Contains('/')&&!sources.Folders.Contains(Origins.ParentOf(path)))
                    throw new IOException("找不到上级文件夹。");
            }
            foreach(var (old,place) in layout)
            {
                var folder=place.Folder;
                if(folder.Length!=0&&!sources.Names.Contains(folder)&&!sources.Folders.Contains(folder))
                    throw new IOException("目标文件夹已变化，请刷新。");
                CheckTemplateName(place.Name);
                bool Taken(string name)
                {
                    string path=Origins.Join(folder,name);
                    return sources.Files.ContainsKey(path)||sources.Folders.Contains(path)||sources.Names.Contains(path)||w.Index.Files.ContainsKey(prefix+path);
                }
                if(!normalize&&Taken(place.Name))throw new IOException("目标位置已有同名文件或文件夹，请先改名。");
                string path=Origins.Join(folder,normalize?Available(place.Name,Taken):place.Name);
                LibraryCatalog.PathCheck(prefix+path);
                sources.Files.Add(path,folder);
                if(files.TryGetValue(old,out var original))w.Index.Files.Add(prefix+path,original);
            }
            w.Save(sources.Doc,sources.Build());
        });
    }
    public bool NeedsTemplateLayout=>Templates.Any(m=>!string.Equals(m.Relative,Origins.Join(m.TemplatePath,m.NameOnDisk),StringComparison.Ordinal));
    public void NormalizeTemplateLayout()
    {
        if(ProviderError!=null)throw new InvalidDataException(ProviderError);
        if(NeedsTemplateLayout)ChangeLayout((_,_)=>{},true);
    }
    public void CreateTemplateFolder(string parent,string name)
    {
        name=name.Trim();SafeIO.ValidateName(name);
        if(parent.Length==0||!HasTemplateFolder(parent))throw new IOException("请选择提供商下的文件夹。");
        string path=Origins.Join(parent,name);
        ChangeLayout((info,layout)=>{
            if(info.Folders.Contains(path)||layout.Values.Any(p=>Origins.Join(p.Folder,p.Name).Equals(path,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("这里已有同名文件或文件夹。");
            info.NoteFolder(path);
        });
    }
    public void MoveTemplateFolder(string folder,string parent,string name)
    {
        name=name.Trim();SafeIO.ValidateName(name);
        bool root=!folder.Contains('/');
        if(folder.Length==0||!HasTemplateFolder(folder)||root!=(parent.Length==0)||!root&&!HasTemplateFolder(parent))
            throw new IOException("请选择有效的目标文件夹。");
        if(Origins.Within(parent,folder))throw new IOException("不能把文件夹移到自身或其子文件夹中。");
        string target=Origins.Join(parent,name);
        if(target==folder)return;
        ChangeLayout((info,layout)=>{
            if(info.Names.Concat(info.Folders).Any(x=>!x.Equals(folder,StringComparison.OrdinalIgnoreCase)&&
                x.Equals(target,StringComparison.OrdinalIgnoreCase)))throw new IOException("目标位置已有同名文件夹。");
            if(root)
            {
                if(!info.Names.Remove(folder))throw new IOException("提供商已变更。");
                info.Names.Add(target);
            }
            var folders=info.Folders.Where(p=>Origins.Within(p,folder)).ToArray();
            foreach(var path in folders)info.Folders.Remove(path);
            foreach(var path in folders)info.NoteFolder(target+path[folder.Length..]);
            foreach(var (key,place) in layout.ToArray())
                if(Origins.Within(place.Folder,folder))layout[key]=place with{Folder=target+place.Folder[folder.Length..]};
        });
    }
    public void RemoveTemplateFolder(string folder)
    {
        if(!folder.Contains('/'))throw new IOException("请先选择子文件夹。");
        ChangeLayout((info,layout)=>{
            if(layout.Values.Any(f=>Origins.Within(f.Folder,folder))||info.Folders.Any(f=>f!=folder&&Origins.Within(f,folder)))
                throw new IOException("仅可移除空文件夹。");
            if(!info.Folders.Remove(folder))throw new IOException("文件夹已变化。");
        });
    }
    void CheckTemplate(Media item)
    {
        if(item.Area!=Area.Templates||!Templates.Contains(item)||Database?.Index.Files.ContainsKey(Rules.Templates+"/"+item.Relative)!=true)throw new IOException("模板已变化，请刷新。");
    }
    public void MoveTemplates(IReadOnlyList<Media> items,string destination)
    {
        if(items.Count==0||destination.Length>0&&!HasTemplateFolder(destination))throw new IOException("请选择模板及目标位置。");
        ChangeLayout((_,layout)=>{
            foreach(var item in items)
            {
                CheckTemplate(item);
                layout[item.Relative]=new(destination,item.NameOnDisk);
            }
        });
    }
    public void RenameTemplate(Media item,string name)
    {
        CheckTemplate(item);name=name.Trim();
        if(!name.EndsWith(".psd",StringComparison.OrdinalIgnoreCase))name+=Path.GetExtension(item.NameOnDisk);
        CheckTemplateName(name);
        if(name==item.NameOnDisk)return;
        ChangeLayout((_,layout)=>layout[item.Relative]=new(item.TemplatePath,name));
    }
}
