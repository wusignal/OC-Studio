using System.Globalization;
using System.Text.Json.Nodes;

namespace OCStudio.Core;

internal sealed class ArtworkNumbers
{
    readonly HashSet<int> used=[];
    int next=1;
    public ArtworkNumbers(IEnumerable<string> paths)
    {
        foreach(string path in paths)
            if(int.TryParse(Path.GetFileNameWithoutExtension(path),NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&n>0)
                used.Add(n);
    }
    public string Take(bool psd,bool gif=false,string? videoExtension=null)
    {
        while(!used.Add(next))next=checked(next+1);
        return (next++).ToString("D5",CultureInfo.InvariantCulture)+(videoExtension?.ToUpperInvariant()??(psd?".PSD":gif?".GIF":".PNG"));
    }
    public static string Name(string source)=>Path.GetFileNameWithoutExtension(source).Trim();
    public static string OutputName(string name,string extension)
    {
        var safe=SafeIO.ExportName(string.IsNullOrWhiteSpace(name)?"未命名":name,"未命名");
        return safe+extension.ToLowerInvariant();
    }
}

internal sealed partial class Archive
{
    // Keep the live catalog untouched. The exported index and every avatar or
    // example reference must agree with the exact names written to disk.
    internal static LibraryCatalog MapArtworkNames(LibraryCatalog original,string? onlyPerson=null)
    {
        var copy=original.Clone();
        foreach(var id in original.People)
        {
            if(onlyPerson!=null&&id!=onlyPerson)continue;
            string prefix=Rules.Characters+"/"+id+"/",collection=Rules.Collection+"/";
            string config=prefix+Rules.Config,profile=prefix+Rules.Info;
            var document=original.Documents.TryGetValue(config,out var old)?old.DeepClone().AsObject():new JsonObject{["版本"]=1};
            var items=document["图片"] as JsonArray;
            if(items==null){items=new JsonArray();document["图片"]=items;}
            var records=items.Select(n=>n!.AsObject()).ToDictionary(r=>Rules.Text(r,"文件").Replace('\\','/'),StringComparer.OrdinalIgnoreCase);
            // A legacy attachment may live under image_collection/name.psd/.
            // Reserve that directory before assigning any display-name paths.
            var reserved=records.Keys.Where(k=>!original.Files.ContainsKey(prefix+k)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string start=prefix+collection;
            var files=new List<KeyValuePair<string,Asset>>();
            foreach(var pair in original.Files)
            {
                if(!pair.Key.StartsWith(start,StringComparison.OrdinalIgnoreCase))continue;
                int slash=pair.Key.IndexOf('/',start.Length);
                if(slash>=0)reserved.Add(pair.Key[prefix.Length..slash]);
                else if(Rules.Pictures.Contains(Path.GetExtension(pair.Key).ToLowerInvariant())||VideoFormats.IsVideo(pair.Key))files.Add(pair);
            }
            files.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Key,b.Key));
            if(files.Count==0)continue;
            foreach(var pair in files)copy.Files.Remove(pair.Key);
            // A missing portrait or view can exist without an entry in config.json.
            // Reserve its name so an unrelated image cannot take over the reference.
            original.Documents.TryGetValue(profile,out var info);
            void ReserveReference(JsonNode? value)
            {
                if(value is JsonValue text&&text.TryGetValue<string>(out var name)&&
                    !string.IsNullOrWhiteSpace(name)&&!original.Files.ContainsKey(prefix+collection+name))
                    reserved.Add(collection+name);
            }
            ReserveReference(info?["头像"]);
            var examples=info?.ContainsKey("设定例图")==true?info["设定例图"]:info?["双视图"];
            if(examples is JsonArray views)foreach(var value in views)ReserveReference(value);
            else ReserveReference(examples);
            var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var (key,asset) in files)
            {
                var rel=key[prefix.Length..];
                if(!records.TryGetValue(rel,out var metadata)){metadata=new PictureInfo().Merge(rel);items.Add(metadata);}
                string name=ArtworkNumbers.OutputName(PictureInfo.From(metadata).Name,Path.GetExtension(key));
                string chosen=Available(name,n=>reserved.Contains(collection+n)||copy.Files.ContainsKey(prefix+collection+n));
                names.Add(Path.GetFileName(key),chosen);
                metadata["存储文件名"]=Path.GetFileName(key);metadata["文件"]=collection+chosen;
                copy.Files.Add(prefix+collection+chosen,asset);
            }
            copy.Documents[config]=document;
            if(info==null)continue;
            var output=info.DeepClone().AsObject();
            string Map(string file)=>names.GetValueOrDefault(file,file);
            if(output["头像"] is JsonValue avatar)output["头像"]=Map(avatar.GetValue<string>());
            if(output.Remove("双视图",out var legacy)&&!output.ContainsKey("设定例图"))output["设定例图"]=legacy;
            if(output["设定例图"] is JsonValue view)output["设定例图"]=Map(view.GetValue<string>());
            if(output["设定例图"] is JsonArray many)
                for(int i=0;i<many.Count;i++)if(many[i] is JsonValue entry)many[i]=Map(entry.GetValue<string>());
            copy.Documents[profile]=output;
        }
        return copy;
    }
}
