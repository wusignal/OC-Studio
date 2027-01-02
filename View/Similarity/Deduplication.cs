namespace OCStudio;

sealed partial class StudioWindow
{
    static bool ComparableArt(Media a,Media b)=>a!=b&&Comparable(a)&&Comparable(b)&&
        a.InDatabase&&b.InDatabase&&a.Owner!=null&&a.Owner==b.Owner;

    async Task<Dictionary<Media,Media?>?> PlanRemoval(SimilarPictures result,Media? focus)
    {
        var pairs=result.Pairs.Where(p=>ComparableArt(p.First,p.Second)&&(focus==null||p.Includes(focus))).ToArray();
        static bool Eligible(PicturePair p)=>p.SameContent||
            (p.First.Ext==".png"&&p.Second.Ext==".png"&&p.Score>=99.5&&
            !p.HasLocations&&!p.DifferentMatte&&p.ToneDirection==0);
        var near=new CheckBox{Content="包含画面几乎一致的 PNG",IsEnabled=pairs.Any(p=>!p.SameContent&&Eligible(p))};
        var action=new ContentDialog{XamlRoot=root.XamlRoot,Title="清理重复稿件",CloseButtonText="取消"};
        var description=Txt("",14,Text,false,true);
        var preview=Stack(6);
        var scroll=Scroll(preview);scroll.MaxHeight=Math.Clamp(root.ActualHeight-408,80,290);
        var content=Stack(12,description);
        if(near.IsEnabled)content.Children.Add(near);
        content.Children.Add(scroll);
        content.Children.Add(Txt("删除后无法恢复。保留所选原件的稿件信息。",13,Sub,false,true));
        action.Content=content;
        var remove=new Dictionary<Media,Media?>();
        void Update()
        {
            var links=new Dictionary<Media,HashSet<Media>>();
            foreach(var p in pairs.Where(p=>p.SameContent||near.IsChecked==true&&Eligible(p)))
            {
                if(!links.ContainsKey(p.First))links[p.First]=[];
                if(!links.ContainsKey(p.Second))links[p.Second]=[];
                links[p.First].Add(p.Second);links[p.Second].Add(p.First);
            }
            // Never delete by transitive similarity. Every removed file must match a survivor directly.
            remove.Clear();preview.Children.Clear();
            var kept=new HashSet<Media>();
            foreach(var file in links.Keys.OrderByDescending(m=>m.Owner!.Avatar==m)
                .ThenByDescending(m=>(long)result.Prints[m].Width*result.Prints[m].Height)
                .ThenByDescending(m=>m.IsView).ThenByDescending(m=>m.Info.Starred)
                .ThenByDescending(m=>m.Info.Name.Length+m.Info.Artist.Length+m.Info.Group.Length)
                .ThenBy(m=>m.NameOnDisk))
            {
                if(remove.ContainsKey(file))continue;
                kept.Add(file);
                foreach(var other in links[file])
                    if(!kept.Contains(other)&&other.Owner!.Avatar!=other)remove.TryAdd(other,file);
            }
            foreach(var group in remove.GroupBy(kv=>kv.Value!).Take(100))
            {
                var chosen=group.Key;
                var print=result.Prints[chosen];
                string label=chosen==chosen.Owner!.Avatar?"头像":chosen.Label;
                preview.Children.Add(Box(Stack(3,Txt($"{OwnerTitle(chosen)}  ·  保留 {label}",14,Text,true),
                    Txt($"{print.Width} × {print.Height}   ·   删除 {group.Count()} 张   ·   {Rules.Size(group.Sum(x=>x.Key.Size))}",12,Sub)),6,Mat,9));
            }
            if(remove.Values.Distinct().Count()>100)preview.Children.Add(Txt("仅预览前 100 组",12,Sub));
            action.PrimaryButtonText=remove.Count==0?"":$"删除 {remove.Count} 张";
            description.Text=remove.Count>0?$"同一角色内优先保留头像和高分辨率原件，可释放约 {Rules.Size(remove.Keys.Sum(m=>m.Size))}。":
                near.IsEnabled?"没有完全相同的原件，可选择包含近似图。":"没有可自动删除的副本。可在对照中点「保留此图」。";
        }
        near.Click+=(_,_)=>Update();
        Update();
        return await Question(action)==ContentDialogResult.Primary&&remove.Count>0?remove:null;
    }
}
