using System.Text.Json.Nodes;

namespace OCStudio.Core;

internal sealed partial class Archive
{
    // Older catalogs can contain a provider named config.json, or a directory
    // named like a loose PSD. Change only the conflicting physical export path.
    sealed class ExportRoots
    {
        readonly Dictionary<string,string> aliases=new(StringComparer.OrdinalIgnoreCase);
        public ExportRoots(IEnumerable<string> folders,IEnumerable<string> looseFiles)
        {
            var files=looseFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
            files.Add(Rules.Config);
            var roots=folders.Where(p=>p.Length>0).Select(Origins.RootOf)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var occupied=roots.Concat(files).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach(var root in roots.Where(files.Contains))
            {
                string name=Available(root,occupied.Contains);
                occupied.Add(name);
                aliases[root]=name;
            }
        }
        public bool Changed=>aliases.Count!=0;
        public string Folder(string path)
        {
            string name=Origins.RootOf(path);
            return aliases.TryGetValue(name,out var alias)?alias+path[name.Length..]:path;
        }
        public string FilePath(string path)=>path.Contains('/')?Folder(path):path;
    }

    internal static IEnumerable<string> MapTemplateExport(LibraryCatalog index,Origins layout)
    {
        const string prefix=Rules.Templates+"/",config=prefix+Rules.Config;
        var entries=index.Files.Where(p=>p.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToArray();
        var paths=entries.Select(e=>e.Key[prefix.Length..]).ToArray();
        var dirs=layout.Names.Concat(layout.Folders).ToArray();
        var names=new ExportRoots(dirs.Concat(paths.Where(p=>p.Contains('/'))),paths.Where(p=>!p.Contains('/')));
        if(!names.Changed)return dirs;
        foreach(var (key,file) in entries)
        {
            var mapped=prefix+names.FilePath(key[prefix.Length..]);
            if(key==mapped)continue;
            index.Files.Remove(key);
            index.Files.Add(mapped,file);
        }
        var doc=index.Documents[config].DeepClone().AsObject();
        if(doc["templates"] is JsonObject source)
        {
            var map=new JsonObject();
            foreach(var (key,owner) in source)
                map.Add(names.FilePath(key.Replace('\\','/')),owner?.DeepClone());
            doc["templates"]=map;
        }
        index.Documents[config]=doc;
        return dirs.Select(names.Folder);
    }
}
