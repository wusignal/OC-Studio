using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OCStudio.Core;

internal enum Area { Art, Views, Rights, Templates, Other }
internal static class Rules
{
    public const string Collection = "image_collection", Characters = "设定", Rights = "版权信息", Templates = "购买的模板", Config = "config.json", Info = "info.txt";
    public static readonly string[] Pictures = [".png",".jpg",".jpeg",".bmp",".gif",".webp",".ico",".tif",".tiff",".psd"];
    public static readonly string[] Imports = [..Pictures,".avif",".heic",".qoi",".dds",".exr",".pbm",".pgm",".ppm",".pam",".jxl",".jp2",".hdr"];
    public static readonly string[] Documents = [".pdf",".doc",".docx",".txt",".rtf",".odt",".xls",".xlsx",".md",".pptx"];
    public static readonly string[] RightsFiles = [..Documents,..Pictures.Where(x=>x!=".psd")];
    public static string Title(this Area area) => area switch { Area.Art=>"稿件", Area.Views=>"设定例图", Area.Rights=>"版权文件", Area.Templates=>"购买的模板", _=>"其他文件" };
    public static string Text(JsonObject json, string key, string fallback="")
    {
        var value=json[key];
        if(value==null) return fallback;
        if(value is not JsonValue) throw new FormatException($"请检查「{key}」的格式。");
        return value.ToString();
    }
    public static bool Starred(JsonObject data)=>data["已收藏"] is JsonValue flag&&flag.TryGetValue<bool>(out var on)&&on;
    public static void SaveStar(JsonObject data,bool on)
    {
        if(on)data["已收藏"]=true;
        else if(Starred(data))data.Remove("已收藏");
    }
    public static string Date(string date,string label)
    {
        if(date.Length!=0 && !DateOnly.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))
            throw new ArgumentException($"{label}请用 YYYY-MM-DD 格式，也可以留空。");
        return date;
    }
    public static string Money(string s)
    {
        if (s.Length>0 && !Regex.IsMatch(s,@"\A[0-9]{1,12}(\.[0-9]{1,2})?\z",RegexOptions.CultureInvariant))
            throw new ArgumentException("价格请填写非负金额，最多两位小数，也可留空。");
        return s;
    }
    public static string Size(long bytes) => bytes switch {
        <1024=>$"{bytes} B", <1048576=>$"{bytes/1024d:F1} KB", <1073741824=>$"{bytes/1048576d:F1} MB",_=>$"{bytes/1073741824d:F2} GB"};
    public static bool Has(this string? text,string query) => string.IsNullOrEmpty(query) || text?.Contains(query,StringComparison.OrdinalIgnoreCase)==true;
    public static string[] Tags(string text)=>text.Split([',','，','、',';','；','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public static string ProviderTitle(string value)=>value.Length==0?"待分配":value;
}

internal record Profile(string Name, string Alias="", string Birthday="", string Species="", string Gender="", string Bio="", string Tags="", string? Avatar=null, string[]? Views=null, PortraitCrop? Crop=null, bool Starred=false)
{
    public static Profile From(JsonObject doc, string name)
    {
        string T(string key)=>Rules.Text(doc,key);
        string tags=doc["标签"]==null?"":string.Join("，",doc["标签"]!.AsArray().Select(t=>t!.GetValue<string>()));
        string? FileName(string? s)
        {
            if(string.IsNullOrWhiteSpace(s))return null;
            if(s!=Path.GetFileName(s)||s.IndexOfAny(Path.GetInvalidFileNameChars())>=0||!Rules.Pictures.Contains(Path.GetExtension(s).ToLowerInvariant()))
                throw new FormatException("头像与设定例图应填写带扩展名的文件名。");
            return s;
        }
        var avatar=FileName(doc["头像"]?.GetValue<string>());
        var examples=doc.ContainsKey("设定例图")?doc["设定例图"]:doc["双视图"];
        var views=(examples is JsonArray arr?arr.Select(v=>FileName(v?.GetValue<string>())):
            new[]{FileName(examples?.GetValue<string>())}).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(string.IsNullOrWhiteSpace(T("姓名"))?name:T("姓名"),T("昵称"),T("出生日期"),T("种族"),T("性别"),T("简介"),tags,avatar,views,avatar==null?null:PortraitCrop.From(doc["头像裁切"]),Rules.Starred(doc));
    }
    public bool Matches(string q) => Name.Has(q)||Alias.Has(q)||Bio.Has(q)||Species.Has(q)||Birthday.Has(q)||Gender.Has(q)||Tags.Has(q);
    public JsonObject Merge(JsonObject prior)
    {
        if(Name.Trim().Length is 0 or >100) throw new ArgumentException("请填写姓名，最多 100 字。");
        var tags=Rules.Tags(Tags);
        if(tags.Length>64||tags.Any(t=>t.Length>64)) throw new ArgumentException("标签不超过 64 个，每个最多 64 字。");
        var o=prior.DeepClone().AsObject();
        o["姓名"]=Name.Trim();o["昵称"]=Alias;o["出生日期"]=Rules.Date(Birthday,"出生日期");
        o["种族"]=Species;o["性别"]=Gender;o["简介"]=Bio;
        o["标签"]=new JsonArray(tags.Select(s=>(JsonNode?)JsonValue.Create(s)).ToArray());
        o["头像"]=Avatar;
        if(Crop!=null&&Avatar==null)throw new ArgumentException("请选择头像稿件。");
        if(Crop!=null)o["头像裁切"]=Crop.ToJson();else o.Remove("头像裁切");
        Rules.SaveStar(o,Starred);
        o.Remove("双视图");
        o["设定例图"]=Views is { Length:>1 }?new JsonArray(Views.Select(f=>(JsonNode?)JsonValue.Create(f)).ToArray()):JsonValue.Create(Views?.FirstOrDefault());
        return o;
    }
}

internal record PictureInfo(string Name="",string Artist="",string Price="",string Date="",string Group="",bool Starred=false)
{
    public static PictureInfo From(JsonObject o)
    {
        string T(string key)=>Rules.Text(o,key);
        return new(T("名称").Trim(),T("画师"),T("价格"),T("约稿日期"),T("所属分组").Trim(),Rules.Starred(o));
    }
    public void Validate()
    {
        if(Name.Length>255) throw new ArgumentException("备注名称最多 255 字。");
        if(Artist.Length>120 || Group.Length>120) throw new ArgumentException("画师与分组名称最多 120 字。");
        Rules.Money(Price);Rules.Date(Date,"约稿日期");
    }
    public JsonObject Merge(string file,JsonObject? previous=null)
    {
        Validate();
        var o=previous?.DeepClone().AsObject()??new();
        Rules.SaveStar(o,Starred);
        o["文件"]=file;o["名称"]=string.IsNullOrWhiteSpace(Name)?null:Name.Trim();o["画师"]=Artist;o["价格"]=Price;o["约稿日期"]=Date;o["所属分组"]=Group.Trim();
        return o;
    }
}

internal sealed class Media(FileInfo file, string relative, Area area, Person? owner=null,DbSnapshot? snapshot=null,Asset? asset=null)
{
    public string FilePath {get;}=file.FullName;
    public string NameOnDisk {get;}=file.Name;
    public long WriteTime {get;}=asset?.Modified??file.LastWriteTimeUtc.Ticks;
    public bool InDatabase=>snapshot!=null;
    internal bool RefersTo(Asset current)=>asset==current;
    public string? Digest {get;}=asset?.Sha256;
    public int? Zone {get;}=asset?.Zone;
    public string Relative {get;}=relative;
    public Area Area {get;}=area;
    public Person? Owner {get;}=owner;
    public Stream OpenCurrent()
    {
        if(snapshot!=null)return snapshot.Storage.Read(asset??throw new InvalidDataException("找不到数据库内的原件。"));
        var stream=SafeIO.Read(FilePath);
        try
        {
            if(stream.Length!=Size||File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks!=WriteTime)
                throw new IOException($"「{NameOnDisk}」在外部发生变化，请按 F5 刷新后再试。");
            return stream;
        }
        catch{stream.Dispose();throw;}
    }
    public string Source {get;set;}="";
    public string TemplatePath {get;set;}="";
    public PictureInfo Info {get;set;}=new(area==Area.Art?"":Path.GetFileNameWithoutExtension(file.Name));
    public long Size {get;}=asset?.Length??file.Length;
    public string Ext {get;}=file.Extension.ToLowerInvariant();
    public bool IsView=>Area==Area.Art&&Owner!=null&&(Owner.Profile.Views??[]).Contains(NameOnDisk,StringComparer.OrdinalIgnoreCase);
    public bool InArea(Area requested)=>requested==Area.Views?IsView:Area==requested;
    public bool IsImage=>Rules.Pictures.Contains(Ext);
    public bool IsVideo=>VideoFormats.IsVideo(NameOnDisk);
    public string Label=>Area switch {Area.Templates=>Info.Name,
        Area.Rights or Area.Other=>NameOnDisk,_=>string.IsNullOrWhiteSpace(Info.Name)?"未命名":Info.Name};
    public bool Matches(string q)=>Relative.Has(q)||Source.Has(q)||TemplatePath.Has(q)||Label.Has(q)||Info.Name.Has(q)||Info.Group.Has(q)||Info.Price.Has(q)||Info.Date.Has(q)||Info.Artist.Has(q);
}

internal sealed class Person
{
    public string Folder {get;}
    public string FolderName=>Path.GetFileName(Folder);
    public Location Id {get;}
    public Document Info {get;}
    public Document Config {get;}
    public Profile Profile {get;private set;}
    public List<Media> Files {get;}=[];
    public int RightsCount {get;private set;}
    public int MissingPictures {get;}
    public int ArtCount=>pictures.Count;
    string[]? groupNames;
    public string[] ArtGroups=>groupNames??=pictures.Values.Select(f=>f.Info.Group)
        .Where(group=>group.Length!=0).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCulture).ToArray();
    public bool NeedsSync {get;private set;}
    public string? Error=>Info.Error??Config.Error;
    readonly Dictionary<string,Media> pictures=new(StringComparer.OrdinalIgnoreCase);
    public Media? Avatar=>Profile.Avatar==null?null:pictures.GetValueOrDefault(Profile.Avatar);
    public bool HasUnresolvedImages=>(Profile.Avatar!=null&&Avatar==null)||(Profile.Views??[]).Any(view=>!pictures.ContainsKey(view));

    readonly Dictionary<string,JsonObject> index = new(StringComparer.OrdinalIgnoreCase);

    internal DbSnapshot? Database {get;}
    internal void CheckFolder()=>Id.Check(Database?.Storage.Root??Folder);
    public Person(string root, string dir,DbSnapshot? database=null)
    {
        Database=database;
        Folder=dir;Id=database?.Storage.Volume??Location.Read(dir);
        Info=new Document(dir,Rules.Info,database);
        Config=new Document(dir,Rules.Config,database);
        var fallback=FolderName.Trim('\'').Trim();
        if(fallback.Length==0) fallback=FolderName;
        try{Profile=Profile.From(Info.Data,fallback);}
        catch(Exception e){Info.Protect(e.Message);Profile=new(fallback);}
        try
        {
            if(Rules.Text(Config.Data,"版本","1")!="1") throw new FormatException("不支持该版本的图片索引。");
            if(Config.Data["图片"] is JsonNode list)
            foreach(var value in list.AsArray())
            {
                var o=value!.AsObject();
                string file=Rules.Text(o,"文件").Replace('\\','/');
                if(string.IsNullOrWhiteSpace(file)||!index.TryAdd(file,o)) throw new FormatException("图片索引为空或重复。");
                _=PictureInfo.From(o);
            }
        }
        catch(Exception e){Config.Protect(e.Message);index.Clear();}
        NeedsSync=Config.Blank;
        foreach(var (file,asset) in Archive.Entries(Folder,database))
        {
            var rel=Path.GetRelativePath(Folder,file.FullName).Replace('\\','/');
            if(rel.Equals(Rules.Config,StringComparison.OrdinalIgnoreCase)||rel.Equals(Rules.Info,StringComparison.OrdinalIgnoreCase))continue;
            var area=rel.StartsWith(Rules.Collection+"/",StringComparison.OrdinalIgnoreCase)
                &&!rel[(Rules.Collection.Length+1)..].Contains('/')&&
                (Rules.Pictures.Contains(file.Extension.ToLowerInvariant())||VideoFormats.IsVideo(file.Name))?Area.Art:Area.Other;
            Media m=new(file,rel,area,this,database,asset);
            if(area==Area.Art)
            {
                pictures.Add(file.Name,m);
                if(index.TryGetValue(rel,out var record))m.Info=PictureInfo.From(record);
                else{index[rel]=m.Info.Merge(rel);NeedsSync=true;}
            }
            Files.Add(m);
        }
        string rights=Path.Combine(root,Rules.Rights,FolderName);
        if(database!=null||Directory.Exists(rights))
        {
            if(database==null)SafeIO.CheckAncestors(rights);
            foreach(var (path,asset) in Archive.Entries(rights,database))
                Files.Add(new(path,Path.GetRelativePath(rights,path.FullName).Replace('\\','/'),Area.Rights,this,database,asset));
        }
        MissingPictures=Math.Max(0,index.Count-pictures.Count);
        RightsCount=Files.Count(m=>m.Area==Area.Rights);
        Files.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Relative,b.Relative));
        CheckFolder();
    }

    public void Save(Profile profile)
    {
        if(profile.Avatar!=Profile.Avatar||profile.Crop!=Profile.Crop)
            throw new ArgumentException("请通过裁切更换头像。");
        SaveProfile(profile);
    }
    void SaveProfile(Profile profile)
    {
        using var hold=new LibraryLock(Id);
        CheckFolder();
        var data=profile.Merge(Info.Data);
        var validated=Profile.From(data,profile.Name);
        var parent=Path.GetDirectoryName(Folder)!;
        bool renamed=!validated.Name.Equals(Profile.Name,StringComparison.OrdinalIgnoreCase);
        using var names=renamed&&Database==null?new LibraryLock(Location.Read(parent)):null;
        if(renamed)Archive.CheckName(parent,validated.Name,Folder,Database);
        Info.Save(data);
        Profile=validated;
    }
    public void SetAvatar(Media item,PortraitCrop crop)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(crop);
        crop.Validate();
        using var current=RequirePicture(item);
        SaveProfile(Profile with{Avatar=item.NameOnDisk,Crop=crop});
    }
    Stream? RequirePicture(Media item)
    {
        if(item.Owner!=this||item.Area!=Area.Art||!Files.Contains(item)||!item.IsImage)throw new ArgumentException("请选择该角色的图片稿件。");
        if(Database!=null){using var original=item.OpenCurrent();return null;}
        return item.OpenCurrent();
    }
    public void SetView(Media item,bool on)
    {
        using var current=RequirePicture(item);
        var names=(Profile.Views??[]).Where(s=>!s.Equals(item.NameOnDisk,StringComparison.OrdinalIgnoreCase)).ToList();
        if(on)names.Add(item.NameOnDisk);
        Save(Profile with{Views=names.ToArray()});
    }
    public void Edit(IReadOnlyDictionary<Media,PictureInfo> edits)
    {
        using var hold=new LibraryLock(Id);
        CheckFolder();
        Config.Check();
        var draft=Draft();
        foreach(var (item,data) in edits)
        {
            if(item.Owner!=this||item.Area!=Area.Art||!draft.TryGetValue(item.Relative,out var existing))
                throw new IOException("未找到对应的图片。");
            using var file=item.OpenCurrent();
            draft[item.Relative]=data.Merge(item.Relative,existing);
        }
        Config.Save(BuildIndex(draft));
        // Include the new records in the next edit even if the archive has not been scanned again.
        foreach(var (item,data) in edits)
        {
            index[item.Relative]=draft[item.Relative];
            item.Info=data with{Name=data.Name.Trim(),Group=data.Group.Trim()};
        }
        groupNames=null;
        NeedsSync=false;
    }

    public Dictionary<string,JsonObject> Draft()=>new(index,StringComparer.OrdinalIgnoreCase);

    public JsonObject BuildIndex(Dictionary<string,JsonObject> values)
    {
        CheckFolder();
        var data=new JsonObject();
        foreach(var (key,node) in Config.Data)
            if(key!="图片")data[key]=node?.DeepClone();
        data["版本"]=1;
        data["图片"]=new JsonArray(values.OrderBy(p=>p.Key,StringComparer.OrdinalIgnoreCase)
            .Select(p=>p.Value.DeepClone()).ToArray());
        return data;
    }

    public void Indexed(string key,JsonObject entry,Profile? profile)
    {
        index[key]=entry;
        if(profile!=null)Profile=profile;
        NeedsSync=false;
    }
}

internal sealed partial class Archive
{
    public readonly string Root;
    public readonly Location Volume;
    public List<Person> People {get;}=[];
    public List<Media> Templates {get;}=[];
    public List<string> Providers {get;}=[];
    public HashSet<string> TemplateFolders {get;}=new(StringComparer.OrdinalIgnoreCase);
    public List<string> Warnings {get;}=[];
    public IEnumerable<Media> All=>People.SelectMany(p=>p.Files).Concat(Templates);

    public DbSnapshot? Database {get;}
    public Archive(string folder,LibraryDatabase? storage=null):this(folder,storage?.Load()){}

    // Parse a candidate before replacing any current data. All metadata reads
    // go through the supplied snapshot, never through the active library.
    internal static void CheckCandidate(DbSnapshot candidate)
    {
        var proposed=new Archive(candidate.Storage.Root,candidate);
        if(proposed.ProviderError!=null||proposed.People.Count!=candidate.Index.People.Count||
            proposed.People.Any(p=>p.Error!=null))
            throw new InvalidDataException("存档中的角色或模板配置异常，未覆盖当前资料库。");
    }

    Archive(string folder,DbSnapshot? database)
    {
        var storage=database?.Storage;
        Root=folder;
        Volume=Location.Read(Root);
        if(storage!=null&&!Path.GetFullPath(Root).Equals(storage.Root,StringComparison.OrdinalIgnoreCase))
            throw new IOException("资料库路径不匹配。");
        Database=database;
        var settings=Path.Combine(Root,Rules.Characters);
        foreach(var d in CharacterFolders(settings,Database))
        {
            try
            {
                var p=new Person(Root,d.FullName,Database);
                People.Add(p);
                if(p.Error!=null)Warnings.Add($"{p.Profile.Name} · {p.Error}");
                else if(p.MissingPictures>0)Warnings.Add($"{p.Profile.Name} · {p.MissingPictures} 张稿件的原文件未找到，已保留索引。");
            }
            catch(Exception e){Warnings.Add($"{d.Name} · {e.Message}");}
        }
        People.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Profile.Name,b.Profile.Name));
        LoadProviders();
        Volume.Check(Root);
    }

    static IEnumerable<DirectoryInfo> CharacterFolders(string parent,DbSnapshot? database)
    {
        if(database!=null)
        {
            foreach(var name in database.Index.People)yield return new DirectoryInfo(Path.Join(parent,name));
            yield break;
        }
        if(!Directory.Exists(parent))yield break;
        SafeIO.CheckAncestors(parent);
        foreach(var dir in new DirectoryInfo(parent).EnumerateDirectories())
            if(!SafeIO.Ignore(dir))yield return dir;
    }
    internal static IEnumerable<(FileInfo File,Asset? Asset)> Entries(string dir,DbSnapshot? database)
    {
        if(database!=null){foreach(var entry in database.Under(dir))yield return (entry.File,entry.Asset);}
        else foreach(var file in Walk(dir))yield return (file,null);
    }
    public static IEnumerable<FileInfo> Walk(string dir)
    {
        var pending=new Stack<string>();
        pending.Push(dir);
        while(pending.TryPop(out string? next))
        {
            Location.Read(next);
            foreach(var entry in new DirectoryInfo(next).EnumerateFileSystemInfos())
            {
                if(SafeIO.Ignore(entry))continue;
                if(entry is DirectoryInfo) pending.Push(entry.FullName);
                else if(entry is FileInfo file)yield return file;
            }
        }
    }

    // Check names from disk while holding the parent lock, even when another window
    // renamed an existing role without changing the folder name.
    internal static void CheckName(string parent,string name,string? except=null,DbSnapshot? database=null)
    {
        foreach(var dir in CharacterFolders(parent,database))
        {
            if(dir.FullName.Equals(except,StringComparison.OrdinalIgnoreCase))continue;
            var info=new Document(dir.FullName,Rules.Info,database);
            var other=info.Data["姓名"]?.ToString().Trim();
            if(string.IsNullOrEmpty(other))other=dir.Name.Trim('\'',' ');
            if(other.Equals(name,StringComparison.OrdinalIgnoreCase))throw new IOException("已有同名角色。");
        }
    }

    public string CreatePerson(Profile profile)
    {
        Volume.Check(Root);
        if(Database!=null)return CreateInDatabase(profile,Database);
        string dir=SafeIO.Child(Root,Rules.Characters,true);
        var parent=Location.Read(dir);
        using var hold=new LibraryLock(parent);
        var data=profile.Merge(new());
        var name=profile.Name.Trim();
        SafeIO.ValidateName(name);
        _=Profile.From(data,name);
        CheckName(dir,name);
        if(name.Trim('\'',' ','.').Length==0)
            throw new ArgumentException("已有同名角色，或名称无效。");
        string target=Path.Combine(dir,$"'{name}'");
        if(Path.Exists(target)||Path.Exists(Path.Combine(dir,name)))throw new IOException("已存在同名文件夹。");
        string stage=Path.Combine(dir,$".oc-create-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        var id=Location.Read(stage);
        try
        {
            SafeIO.Child(stage,Rules.Collection,true);
            new Document(stage,Rules.Info).Save(data);
            new Document(stage,Rules.Config).Save(new(){["版本"]=1,["图片"]=new JsonArray()});
            Volume.Check(Root);
            parent.Check(dir);
            id.Check(stage);
            Directory.Move(stage,target);
            return target;
        }
        catch
        {
            try{
                id.Check(stage);
                foreach(var file in new[]{Rules.Info,Rules.Config})File.Delete(Path.Combine(stage,file));
                if(Directory.Exists(Path.Combine(stage,Rules.Collection)))Directory.Delete(Path.Combine(stage,Rules.Collection));
                Directory.Delete(stage);
            }catch{}
            throw;
        }
    }
}
