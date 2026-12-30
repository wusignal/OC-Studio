namespace OCStudio.Core;

// All folder exports use one staging policy. Rollback may remove only files
// whose ownership, size and timestamps still match our successful writes.
internal sealed class ExportWorkspace
{
    readonly string parent;
    readonly Location destination;
    readonly Location stage;
    readonly Dictionary<string,Location> folders=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,Location.FileStamp> written=new(StringComparer.OrdinalIgnoreCase);
    public string Root {get;}

    ExportWorkspace(string parent)
    {
        this.parent=parent;
        destination=Location.Read(parent);
        Root=Path.Join(parent,$".oc-export-{Guid.NewGuid():N}");
        if(Path.Exists(Root))throw new IOException("临时文件夹已存在。");
        Directory.CreateDirectory(Root);
        stage=Location.Read(Root);
    }
    public void Check()
    {
        SafeIO.CheckAncestors(parent);
        destination.Check(parent);
        stage.Check(Root);
    }
    void CheckDirectory(string directory)
    {
        if(directory==Root){Check();return;}
        if(!folders.TryGetValue(directory,out var owner))throw new IOException("导出路径已经改变。");
        SafeIO.CheckAncestors(directory);
        owner.Check(directory);
    }
    public string Child(string directory,string part)
    {
        CheckDirectory(directory);
        var next=Path.Join(directory,part);
        if(folders.TryGetValue(next,out var known)){known.Check(next);return next;}
        if(Path.Exists(next))throw new IOException("导出目录出现同名文件或文件夹。");
        var created=SafeIO.Child(directory,part,true);
        folders.Add(created,Location.Read(created));
        return created;
    }
    public void Record(string file)
    {
        CheckDirectory(Path.GetDirectoryName(file)!);
        written.Add(file,Location.ReadFile(file));
    }
    void Validate()
    {
        Check();
        foreach(string folder in folders.Keys.Prepend(Root))
        {
            CheckDirectory(folder);
            foreach(string item in Directory.EnumerateFileSystemEntries(folder))
                if(!folders.ContainsKey(item)&&!written.ContainsKey(item))
                    throw new IOException("导出期间文件夹内容发生了变化。");
        }
        foreach(var (file,stamp) in written)
            if(Location.ReadFile(file)!=stamp)throw new IOException("导出文件已被修改。");
    }
    bool Discard()
    {
        // A locked, replaced or missing file must not prevent cleanup of
        // independent, intact files. Never remove a directory recursively.
        foreach(var (file,stamp) in written)
        {
            try
            {
                CheckDirectory(Path.GetDirectoryName(file)!);
                if(Location.ReadFile(file)==stamp)File.Delete(file);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        }
        foreach(string folder in folders.Keys.OrderByDescending(path=>path.Length))
        {
            try{CheckDirectory(folder);Directory.Delete(folder,false);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        }
        try{Check();Directory.Delete(Root,false);return true;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }
    public static string Export(string destination,string title,Action<ExportWorkspace> produce)
    {
        string parent=Path.GetFullPath(destination);
        SafeIO.CheckAncestors(parent);
        var target=SafeIO.Unique(parent,title,true);
        var job=new ExportWorkspace(parent);
        try
        {
            produce(job);
            job.Validate();
            Directory.Move(job.Root,target);
            return target;
        }
        catch(Exception error)
        {
            if(!job.Discard())throw new IOException($"导出未完成，以下目录可能仍有未加密的文件，请检查：{job.Root}",error);
            throw;
        }
    }
}
