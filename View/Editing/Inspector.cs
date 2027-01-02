namespace OCStudio;

sealed partial class StudioWindow
{
    Grid? inspector;
    Button? infoButton,photoOptions;
    PictureFields? inlineFields;
    TextBlock? inlineError;
    bool infoOpen;
    bool HasDraft=>inlineFields?.Changed()==true;

    void ToggleInspector(bool focus=false)
    {
        if(inspector==null||viewer==null||previewFiles[slide].Area!=Area.Art)return;
        if(infoOpen&&!focus)
        {
            AfterEditing(()=>{
                infoOpen=false;DrawInspector(true);
                infoButton?.Focus(FocusState.Programmatic);
            });
            return;
        }
        if(!infoOpen)
        {
            if(layersOpen)ToggleLayers();
            infoOpen=true;DrawInspector(true);
        }
        if(focus&&inlineFields?.Initial is TextBox input)
        {
            input.Focus(FocusState.Keyboard);input.SelectAll();
        }
    }

    void DrawInspector()=>DrawInspector(false);
    void DrawInspector(bool animate)
    {
        inlineFields=null;inlineError=null;
        if(inspector==null||viewer==null)return;
        var m=previewFiles[slide];
        RefreshViewerStar(m);
        if(photoOptions!=null)
        {
            photoOptions.IsEnabled=true;
            photoOptions.Flyout=FileMenu(m,true);
        }
        if(infoButton!=null)infoButton.Background=infoOpen?Fill(Tint):Fill(MColors.Transparent);
        if(layersOpen)return;
        if(!infoOpen||m.Area!=Area.Art||m.Owner==null)
        {
            Reveal(inspector,false,true,animate);
            return;
        }
        var panel=Rows(0,-1,0);panel.HorizontalAlignment=H.Left;
        panel.Padding=new(18,8,13,10);panel.RowSpacing=8;
        panel.Background=Fill(Panel);panel.BorderThickness=new(1,0,0,0);panel.BorderBrush=Fill(Line);
        panel.Width=AdaptiveLayout.PanelWidth(root.ActualWidth,false);
        var heading=Columns(0,-1,0);heading.ColumnSpacing=8;
        var filename=Txt(m.Label,16,Text,true);
        filename.IsTextSelectionEnabled=true;Tip(filename,m.Label);
        Put(heading,Icon(m.IsVideo?Glyph.Video:Glyph.Photo,16));Put(heading,filename,1);
        Put(heading,Tool(Glyph.Close,"关闭信息栏",()=>ToggleInspector()),2);
        Put(panel,heading);
        var error=Txt("",13,Alert,false,true);
        error.Visibility=Visibility.Collapsed;inlineError=error;
        AutomationProperties.SetLiveSetting(error,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        var save=Btn(Glyph.Save,"保存",()=>_=CommitInline(),true,m.IsVideo?"保存视频信息  Ctrl+S":"保存图片信息  Ctrl+S");
        var revert=Btn(Glyph.Back,"还原",DrawInspector);
        foreach(var button in new[]{save,revert})button.HorizontalAlignment=H.Stretch;
        void Changed()
        {
            if(previewFiles.Count<=slide||previewFiles[slide]!=m)return;
            bool dirty=HasDraft;
            save.IsEnabled=revert.IsEnabled=dirty;
            if(photoOptions!=null)photoOptions.IsEnabled=!dirty;
            if(viewerStar!=null)viewerStar.IsEnabled=!dirty;
            if(error.Visibility==Visibility.Visible)Depart(error);
            error.Visibility=Visibility.Collapsed;
        }
        var fields=PictureEditor(m.Owner,m.Area,m.Info,m,1,stateChanged:Changed);
        inlineFields=fields;
        fields.Content.Padding=new(0,1,6,6);
        Put(panel,Scroll(fields.Content),0,1);
        var buttons=Stack(7,error,Pair(save,revert));buttons.Margin=new(0,0,5,0);
        Put(panel,buttons,0,2);
        Replace(inspector,panel);
        Reveal(inspector,true,true,animate);
        Changed();
    }

    async Task<bool> CommitInline()
    {
        if(busy||dialogOpen||closed||viewer==null||inlineFields==null)return false;
        if(!HasDraft)return true;
        try
        {
            var m=previewFiles[slide];
            var change=inlineFields.Validated();
            if(!await SavePicture(m,change))
            {
                if(!closed&&alertIsError&&alert!=null)InlineProblem(alert);
                return false;
            }
            if(closed||m.Info!=change)
            {
                InlineProblem(alert??"保存未完成，请检查资料库。");
                return false;
            }
            DrawInspector();
            return true;
        }
        catch(Exception e){InlineProblem(e.Message);return false;}
    }

    void InlineProblem(string note)
    {
        if(inlineError==null){Notice(note,true);return;}
        inlineError.Text=note;inlineError.Visibility=Visibility.Visible;Appear(inlineError,0,4,145);
    }

    void AfterEditing(Action proceed)
    {
        if(closed||busy||dialogOpen)return;
        if(!HasDraft){Try(proceed);return;}
        _=ResolveDraft(proceed);
    }

    async Task ResolveDraft(Action proceed)
    {
        dialogOpen=true;
        try
        {
            var confirm=new ContentDialog{
                XamlRoot=root.XamlRoot,RequestedTheme=root.RequestedTheme,Title=previewFiles[slide].IsVideo?"保存视频信息？":"保存图片信息？",
                Content="对「"+previewFiles[slide].Label+"」的修改还没有保存。",
                PrimaryButtonText="保存",SecondaryButtonText="放弃修改",CloseButtonText="取消",
                DefaultButton=ContentDialogButton.Primary
            };
            var answer=await ShowDialog(confirm);
            dialogOpen=false;
            if(answer==ContentDialogResult.None||closed)return;
            if(answer==ContentDialogResult.Primary&&!await CommitInline())return;
            if(answer==ContentDialogResult.Secondary)inlineFields=null;
            Try(proceed);
        }
        catch(Exception e){Fail(e);}
        finally{dialogOpen=false;}
    }
}
