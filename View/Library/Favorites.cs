namespace OCStudio;

sealed partial class StudioWindow
{
    Button RoleStar(Person p)=>Tool(p.Profile.Starred?Glyph.Star:Glyph.StarOutline,
        p.Profile.Starred?"取消收藏设定":"收藏设定",()=>_=ToggleRoleStar(p),p.Profile.Starred);

    Button ArtStar(Media m)=>Tool(m.Info.Starred?Glyph.Star:Glyph.StarOutline,
        m.Info.Starred?"取消收藏稿件":"收藏稿件",()=>_=ToggleArtStar(m),m.Info.Starred);

    Task ToggleRoleStar(Person p)
    {
        if(library?.People.Contains(p)!=true)return Task.CompletedTask;
        var edited=p.Profile with{Starred=!p.Profile.Starred};
        return RunJob("正在更新收藏…",()=>p.Save(edited),"",()=>{
            if(person==p)Replace(header,PersonHeader(p));
            else ShowResults(scroller?.VerticalOffset??0);
        },reload:false);
    }

    Task ToggleArtStar(Media m)
    {
        if(m.Area!=Area.Art||m.Owner is not {} owner||library?.People.Contains(owner)!=true||HasDraft)
            return Task.CompletedTask;
        var edited=m.Info with{Starred=!m.Info.Starred};
        bool synced=owner.NeedsSync;
        return RunJob("正在更新收藏…",()=>owner.Edit(new Dictionary<Media,PictureInfo>{{m,edited}}),"",
            ()=>PictureChanged(m,synced),reload:false);
    }
}
