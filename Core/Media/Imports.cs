namespace OCStudio.Core;

internal sealed class ImportException(int count,string message, Exception inner) :
    IOException($"已写入 {count} 项 · {message}",inner)
{
    public int Saved=>count;
}

internal sealed partial class Archive
{
    public void Import(Person person,Area area,IReadOnlyList<string> files,PictureInfo details,Action<int>? progress=null,bool useFileName=true)
    {
        if(!People.Contains(person)||area is not (Area.Art or Area.Views or Area.Rights)||files.Count is 0 or >500)
            throw new ArgumentException("请选择同一个角色的 1 至 500 个文件。");
        Volume.Check(Root);
        if(Database!=null){ImportData(Database,person,area,files,details,progress,useFileName);return;}
        person.Id.Check(person.Folder);
        using var hold=new LibraryLock(person.Id);
        bool rights=area==Area.Rights;
        if(!rights)
        {
            details.Validate();
            person.Config.Check();
        }
        string section=Rules.Collection;
        var views=(person.Profile.Views??[]).ToList();
        if(area==Area.Views)person.Info.Check();
        var dest=rights?SafeIO.Child(SafeIO.Child(Root,Rules.Rights,true),person.FolderName,true)
            :SafeIO.Child(person.Folder,section,true);
        var id=Location.Read(dest);
        var index=person.Draft();
        var existing=index.Keys.Where(s=>s.StartsWith(section+"/",StringComparison.OrdinalIgnoreCase)).ToArray();
        long next=Directory.EnumerateFiles(dest).Concat(existing)
            .Select(s=>long.TryParse(Path.GetFileNameWithoutExtension(s),out var n)?Math.Max(0,n):0).DefaultIfEmpty(0).Max();
        Converter? converter=null;
        int done=0;
        try
        {
            foreach(var file in files)
            {
                Volume.Check(Root);person.Id.Check(person.Folder);id.Check(dest);
                string ext=Path.GetExtension(file).ToLowerInvariant();
                using var input=SafeIO.Read(file);
                string target;
                string? key=null;
                bool gif=false;
                bool video=area==Area.Art&&VideoFormats.IsVideo(file);
                Profile? newProfile=null;
                List<Document.Change> changes=[];
                if(rights)
                {
                    if(!Rules.RightsFiles.Contains(ext))throw new InvalidDataException("仅接受受支持的图片或文档。");
                    target=SafeIO.Unique(dest,Path.GetFileName(file));
                }
                else
                {
                    person.Config.Check();
                    if(area==Area.Views)person.Info.Check();
                    if(video)VideoFormats.Check(input);
                    else if(ext==".psd")Psd.Check(input,true);
                    else if(!Rules.Imports.Contains(ext))throw new IOException("不支持此图片格式。");
                    else if(!(gif=GifData.Check(input,ext)))converter??=new Converter();
                    string name=checked(++next).ToString("D5")+(video?ext.ToUpperInvariant():ext==".psd"?".PSD":gif?".GIF":".PNG");
                    target=Path.Combine(dest,name);
                    key=section+"/"+name;
                    var info=details with{Name=files.Count==1?details.Name.Trim():""};
                    if(!index.TryAdd(key,info.Merge(key)))throw new IOException("编号已被占用，请刷新。");
                    changes.Add(new(person.Config,person.BuildIndex(index)));
                    if(area==Area.Views)
                    {
                        views.Add(name);
                        newProfile=person.Profile with{Views=views.ToArray()};
                        changes.Add(new(person.Info,newProfile.Merge(person.Info.Data)));
                    }
                }
                SafeIO.Write(target,false,output=>{
                    if(rights||ext==".psd"||gif||video)SafeIO.Copy(input,output);
                    else{converter!.ToPng(input,output);DownloadZone.Write(output,DownloadZone.Read(input));}
                },()=>{
                    Volume.Check(Root);person.Id.Check(person.Folder);id.Check(dest);
                },changes.ToArray());
                done++;
                if(key!=null)person.Indexed(key,index[key],newProfile);
                progress?.Invoke(done);
            }
        }
        catch(Exception e){throw new ImportException(done,e.Message,e);}
        finally {converter?.Dispose();}
    }
}
