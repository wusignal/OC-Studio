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
        if(item==p.Avatar)throw new InvalidOperationException("请先更换头像。");
        p.Info.Check();p.Config.Check();
        var draft=p.Draft();
        if(!draft.Remove(item.Relative))throw new IOException("找不到对应的稿件记录。");
        const string collection=Rules.Collection+"/";
        string prefix=Rules.Characters+"/"+p.FolderName+"/";
        static int Number(Media m)=>int.TryParse(Path.GetFileNameWithoutExtension(m.NameOnDisk),
            NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&n>0?n:0;
        var files=p.Files.Where(m=>m!=item&&m.Area==Area.Art&&Number(m)>0).OrderBy(Number).ToArray();
        var moving=files.Select(m=>m.Relative).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used=new HashSet<int>();
        foreach(var path in draft.Keys)
            if(!moving.Contains(path)&&path.StartsWith(collection,StringComparison.OrdinalIgnoreCase)&&
                int.TryParse(Path.GetFileNameWithoutExtension(path),NumberStyles.None,CultureInfo.InvariantCulture,out int value))
                used.Add(value);
        var views=(p.Profile.Views??[]).Where(x=>!x.Equals(item.NameOnDisk,StringComparison.OrdinalIgnoreCase)).ToArray();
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
        snapshot.Write(w=>{
            w.Remove(key,item);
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
        });
    }
}
