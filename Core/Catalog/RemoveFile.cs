using System.Globalization;

namespace OCStudio.Core;

internal sealed partial class Archive
{
    // A deletion invalidates the old media objects. Reload after committing.
    // Re-key catalog entries only: surviving encrypted payloads retain their IDs.
    public void RemoveFile(Media item)
    {
        var snapshot=Database??throw new IOException("请先打开资料库。");
        Volume.Check(Root);
        var key=snapshot.Key(item.FilePath);
        if(item.Area==Area.Templates&&Templates.Contains(item))
        {
            var origins=new Origins(Path.Join(Root,Rules.Templates),snapshot);
            origins.Doc.Check();
            origins.Files.Remove(item.Relative);
            snapshot.Write(w=>{
                w.Remove(key,item);
                w.Save(origins.Doc,origins.Build());
            });
            return;
        }
        if(item.Owner is not Person p||!People.Contains(p)||!p.Files.Contains(item))
            throw new ArgumentException("文件不属于当前资料库。");
        if(item.Area==Area.Rights){snapshot.Write(w=>w.Remove(key,item));return;}
        if(item.Area!=Area.Art)throw new ArgumentException("此文件不能删除。");
        RemoveArt(new Dictionary<Media,Media?>{{item,null}});
    }

    // Null means an ordinary deletion. For deduplication the value is the surviving original.
    public void RemoveArt(IReadOnlyDictionary<Media,Media?> removal)
    {
        var snapshot=Database??throw new IOException("请先打开资料库。");
        Volume.Check(Root);
        if(removal.Count==0)return;
        foreach(var (file,keep) in removal)
        {
            if(file.Area!=Area.Art||file.Owner is not Person p||!People.Contains(p)||!p.Files.Contains(file))
                throw new IOException("稿件已变化，请刷新后重试。");
            if(file==p.Avatar)throw new InvalidOperationException("请先更换头像。");
            if(keep!=null&&(!file.IsImage||!keep.IsImage||keep.Area!=Area.Art||keep.Owner!=p||!p.Files.Contains(keep)||removal.ContainsKey(keep)))
                throw new IOException("需要为每组保留至少一张稿件。");
        }
        var groups=removal.GroupBy(pair=>pair.Key.Owner!).ToArray();
        foreach(var group in groups){group.Key.Info.Check();group.Key.Config.Check();}
        snapshot.Write(w=>{
            foreach(var group in groups)
                Compact(w,group.Key,group.ToDictionary(x=>x.Key,x=>x.Value));
        });
    }
    static void Compact(DbWrite w,Person p,Dictionary<Media,Media?> removal)
    {
        var draft=p.Draft();
        foreach(var (item,keep) in removal)
        {
            if(!draft.Remove(item.Relative))throw new IOException("找不到对应的稿件记录。");
            if(keep!=null&&item.Info.Starred)Rules.SaveStar(draft[keep.Relative],true);
        }
        const string collection=Rules.Collection+"/";
        string prefix=Rules.Characters+"/"+p.FolderName+"/";
        static int Number(Media m)=>int.TryParse(Path.GetFileNameWithoutExtension(m.NameOnDisk),
            NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&n>0?n:0;
        var files=p.Files.Where(m=>!removal.ContainsKey(m)&&m.Area==Area.Art&&Number(m)>0).OrderBy(Number).ToArray();
        var moving=files.Select(m=>m.Relative).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used=new HashSet<int>();
        foreach(var path in draft.Keys)
            if(!moving.Contains(path)&&path.StartsWith(collection,StringComparison.OrdinalIgnoreCase)&&
                int.TryParse(Path.GetFileNameWithoutExtension(path),NumberStyles.None,CultureInfo.InvariantCulture,out int value))
                used.Add(value);
        var redirects=removal.ToDictionary(x=>x.Key.NameOnDisk,x=>x.Value?.NameOnDisk,StringComparer.OrdinalIgnoreCase);
        var views=(p.Profile.Views??[]).Select(x=>redirects.GetValueOrDefault(x,x)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach(var name in views.Append(p.Profile.Avatar??""))
            if(!moving.Contains(collection+name)&&int.TryParse(Path.GetFileNameWithoutExtension(name),out int reserved))used.Add(reserved);
        var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        int next=1;
        foreach(var file in files)
        {
            while(!used.Add(next))next++;
            names.Add(file.NameOnDisk,(next++).ToString("D5",CultureInfo.InvariantCulture)+Path.GetExtension(file.NameOnDisk));
        }
        string Map(string name)=>names.GetValueOrDefault(name,name);
        var profile=p.Profile with{Avatar=p.Profile.Avatar is {} a?Map(a):null,Views=views.Select(Map).ToArray()};
        foreach(var item in removal.Keys)w.Remove(prefix+item.Relative,item);
        var moved=new List<(string Path,Asset File,System.Text.Json.Nodes.JsonObject Data)>();
        foreach(var file in files)
        {
            if(!w.Index.Files.Remove(prefix+file.Relative,out var asset)||!file.RefersTo(asset)||!draft.Remove(file.Relative,out var meta))
                throw new IOException("稿件已变化，请刷新后重试。");
            string path=collection+Map(file.NameOnDisk);
            var record=meta.DeepClone().AsObject();
            record["文件"]=path;
            if(record.ContainsKey("存储文件名"))record["存储文件名"]=Map(file.NameOnDisk);
            moved.Add((path,asset,record));
        }
        foreach(var row in moved)
        {
            w.Index.Files.Add(prefix+row.Path,row.File);
            draft.Add(row.Path,row.Data);
        }
        w.Save(p.Config,p.BuildIndex(draft));
        w.Save(p.Info,profile.Merge(p.Info.Data));
    }
}
