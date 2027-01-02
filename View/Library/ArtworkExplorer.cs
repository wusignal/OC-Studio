namespace OCStudio;

sealed partial class StudioWindow
{
    // Presentation and collection grouping are orthogonal. Changing one does
    // not touch the other or rewrite the artwork's group field.
    bool folderMode;
    bool InExplorer=>folderMode&&person!=null&&area==Area.Art;
    string folderQuery="";
    double folderScroll;

    DropDownButton BrowseButton()
    {
        var menu=new MenuFlyout();
        foreach(var folders in new[]{true,false})
        {
            var option=new ToggleMenuFlyoutItem{Text=folders?"资源管理器":"快速预览",
                IsChecked=folders==folderMode,Icon=Icon(folders?Glyph.Folder:Glyph.Album)};
            option.Click+=(_,_)=>{
                if(folders==folderMode){option.IsChecked=true;return;}
                if(!busy&&!dialogOpen&&person!=null&&area==Area.Art)SwitchBrowse(folders);
            };
            menu.Items.Add(option);
        }
        var label=folderMode?"资源管理器":"快速预览";
        var button=new DropDownButton{Content=Row(7,Icon(folderMode?Glyph.Folder:Glyph.Album,15),Txt(label,13)),
            Flyout=menu,MinWidth=0,VerticalAlignment=V.Center};
        Tip(button,label+" · 切换浏览方式");
        return button;
    }

    void SwitchBrowse(bool folders)
    {
        if(folderMode==folders)return;
        folderMode=folders;SavePreferences();
        groupFilter=null;folderScroll=0;folderQuery="";
        ShowResults(direction:folders?1:-1);
    }

    void OpenArtworkGroup(string? group)
    {
        if(!InExplorer||busy||dialogOpen||closed||group==groupFilter)return;
        if(group!=null)
        {
            folderQuery=query;folderScroll=scroller?.VerticalOffset??0;
        }
        filterTimer.Stop();
        groupFilter=group;query=group==null?folderQuery:"";
        BuildFilters();ShowResults(group==null?folderScroll:0,direction:group==null?-1:1);
    }

    FrameworkElement ArtworkFolder(string name,int count,bool rows)
    {
        var details=Stack(4,Txt(name,14,Text,true),Txt($"{count} 份稿件",12,Sub));
        details.VerticalAlignment=V.Center;Tip(details,name);
        var folder=Icon(Glyph.Folder,rows?30:50,Accent);
        Grid layout;
        if(rows)
        {
            layout=Columns(76,-1,24);layout.ColumnSpacing=14;layout.Height=78;layout.Padding=new(14,7,9,7);
            Put(layout,folder);Put(layout,details,1);Put(layout,Icon(Glyph.Right,13,Hint),2);
        }
        else
        {
            layout=Rows(-1,Math.Ceiling(64*TextScale));
            Put(layout,new Border{Child=folder,Background=Fill(Tint),CornerRadius=new(7,7,0,0)});
            var footer=Columns(-1,24);footer.Padding=new(13,0,9,0);
            Put(footer,details);Put(footer,Icon(Glyph.Right,13,Hint),1);Put(layout,footer,0,1);
        }
        var card=Tile(layout,"打开分组 "+name,()=>OpenArtworkGroup(name));
        card.VerticalAlignment=V.Stretch;
        return card;
    }
}
