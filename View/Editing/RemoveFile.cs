namespace OCStudio;

sealed partial class StudioWindow
{
    static bool CanRemove(Media item)=>item.InDatabase&&item.Area is Area.Art or Area.Rights or Area.Templates;
    async Task RemoveFile(Media item)
    {
        if(library==null||busy||dialogOpen||closed||HasDraft||!CanRemove(item))return;
        try
        {
            if(item.Owner?.Avatar==item)
            {
                await Inform("请先更换头像","这张稿件正用作「"+item.Owner.Profile.Name+"」的头像。");
                return;
            }
            var label=item.Area switch{Area.Art=>"稿件",Area.Templates=>"模板",_=>"版权文件"};
            var source=item.Owner?.Profile.Name??Rules.ProviderTitle(item.TemplatePath);
            var note=source+"  ·  "+item.Label+"  ·  "+Rules.Size(item.Size);
            if(item.IsView)note+="\n这张稿件也会从设定例图中移除。";
            if(!await Decision("永久删除"+label+"？","删除",note+"\n删除后无法恢复。"))return;
            await RunJob("正在删除…",()=>library.RemoveFile(item),"已删除"+label);
        }
        catch(Exception ex){Fail(ex);}
    }
}
