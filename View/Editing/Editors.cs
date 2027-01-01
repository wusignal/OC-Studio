using System.Text.Json.Nodes;
using Windows.System;

namespace OCStudio;

sealed partial class StudioWindow
{
    Action? dialogEdited;
    TextBox Field(string label, string value="", string placeholder="", int limit=100, bool multiline=false)
    {
        var input=new TextBox
        {
            Header=Txt(label,13,Sub,true),PlaceholderText=placeholder,MaxLength=Math.Max(limit,value.Length),Text=value,
            FontSize=14,HorizontalAlignment=H.Stretch,IsSpellCheckEnabled=false,
            TextWrapping=multiline?TextWrapping.Wrap:TextWrapping.NoWrap,AcceptsReturn=multiline,
            VerticalContentAlignment=multiline?V.Top:V.Center,MinHeight=multiline?110:34
        };
        if(multiline)input.MaxHeight=150;
        AutomationProperties.SetName(input,label);
        input.TextChanging+=(_,_)=>dialogEdited?.Invoke();
        return input;
    }
    static Grid Pair(UIElement first,UIElement second)
    {
        var g=Columns(-1,-1);g.ColumnSpacing=14;
        Put(g,first);Put(g,second,1);return g;
    }
    TextBlock HintLine(string message)=>Txt(message,13,Sub,false,true);
    FrameworkElement MessageCard(string glyph,string title)
    {
        var g=Columns(38,-1);g.ColumnSpacing=10;
        Put(g,Icon(glyph,21,Accent));
        var caption=Txt(title,14,Text,true);
        Tip(caption,title);
        caption.VerticalAlignment=V.Center;
        Put(g,caption,1);
        return Box(g,9,Canvas,10);
    }
    async Task<bool> Ask(string title,string save,StackPanel contents,Action? validate=null,
        Func<bool>? changed=null,Control? initial=null,Func<Task<bool>>? saveDraft=null)
    {
        if(busy||closed||dialogOpen)return false;
        dialogOpen=true;
        try
        {
            contents.Padding=new(0,2,9,3);
            var scroll=Scroll(contents);
            var problem=Txt("",13,Alert,false,true);
            problem.Visibility=Visibility.Collapsed;problem.Margin=new(0,8,0,0);
            problem.MaxLines=4;problem.TextTrimming=TextTrimming.CharacterEllipsis;
            var layout=Rows(-1,0);
            var multiline=contents.Children.OfType<TextBox>().FirstOrDefault(t=>t.AcceptsReturn);
            Put(layout,scroll);Put(layout,problem,0,1);
            void Fit()
            {
                // The message stays above both buttons, even when the window shrinks while editing.
                layout.Width=AdaptiveLayout.DialogWidth(root.ActualWidth,450);
                layout.MaxHeight=Math.Clamp(root.ActualHeight-216,100,555);
                if(multiline==null)return;
                // Keep the biography inside the viewport. Only its text needs to scroll at normal font sizes.
                contents.Spacing=layout.MaxHeight<420?8:13;
                double available=layout.MaxHeight-contents.Padding.Top-contents.Padding.Bottom-3;
                var width=layout.Width-contents.Padding.Right;
                foreach(var row in contents.Children.Where(c=>c!=multiline))
                {
                    row.Measure(new Windows.Foundation.Size(width,double.PositiveInfinity));
                    available-=row.DesiredSize.Height+contents.Spacing;
                }
                if(problem.Visibility==Visibility.Visible)
                {
                    problem.Measure(new Windows.Foundation.Size(layout.Width,double.PositiveInfinity));
                    available-=problem.DesiredSize.Height;
                }
                multiline.MinHeight=Math.Clamp(available,76,110);
                multiline.MaxHeight=Math.Clamp(available,76,150);
            }
            void Resized(object sender,SizeChangedEventArgs e)=>Fit();
            Fit();
            layout.Loaded+=(_,_)=>Fit();
            var dialog=new ContentDialog{
                XamlRoot=root.XamlRoot,RequestedTheme=root.RequestedTheme,
                Title=Txt(title,21,Text,true),Content=layout,PrimaryButtonText=save,CloseButtonText="取消",
                DefaultButton=ContentDialogButton.None,
                PrimaryButtonStyle=(Style)Application.Current.Resources["AccentButtonStyle"]
            };
            dialog.Resources["ContentDialogMaxWidth"]=548d;
            bool discard=false,accepted=false,submitting=false,confirmSignature=false;
            AutomationProperties.SetLiveSetting(problem,Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
            void ClearMessage()
            {
                discard=false;
                if(problem.Visibility==Visibility.Visible){problem.Visibility=Visibility.Collapsed;Fit();}
            }
            void Problem(string message)
            {
                problem.Text=message;
                ToolTipService.SetToolTip(problem,message);
                problem.Visibility=Visibility.Visible;
                Fit();
            }
            dialogEdited=()=>{
                if(!submitting&&problem.Visibility==Visibility.Visible)ClearMessage();
            };
            async Task<bool> Submit(bool confirmed=false)
            {
                if(submitting||accepted||closed||busy)return false;
                ClearMessage();
                try
                {
                    if(!confirmed)validate?.Invoke();
                    if(saveDraft!=null)
                    {
                        // One native modal at a time. Close the editor before
                        // opening a warning, retaining the live form for Cancel.
                        if(Signed&&!confirmed){confirmSignature=true;return true;}
                        submitting=true;
                        dialog.IsPrimaryButtonEnabled=false;
                        scroll.IsEnabled=false;
                        // Short saves leave the button still. Long imports show the live count in the dialog.
                        var progress=DispatcherQueue.CreateTimer();
                        progress.Interval=TimeSpan.FromMilliseconds(220);
                        progress.Tick+=(_,_)=>{if(submitting&&operation!=null)dialog.PrimaryButtonText=operation;};
                        progress.Start();
                        try
                        {
                            if(!await saveDraft())
                            {
                                var detail=alert??"暂时无法保存，请稍后重试。";
                                if(alert!=null)Notice(null);
                                Problem(detail);
                                return false;
                            }
                        }
                        finally
                        {
                            progress.Stop();
                            scroll.IsEnabled=true;
                            dialog.IsPrimaryButtonEnabled=true;
                            dialog.PrimaryButtonText=save;
                            submitting=false;
                        }
                    }
                    accepted=true;
                    return true;
                }
                catch(Exception e)
                {
                    Problem(SafeMessage(e));
                    return false;
                }
            }
            dialog.PrimaryButtonClick+=async (_,e)=>{
                var pending=e.GetDeferral();
                e.Cancel=true;
                try{e.Cancel=!await Submit();}
                finally{pending.Complete();}
            };
            dialog.Closing+=(_,e)=>{
                if(submitting){e.Cancel=true;return;}
                discard=!accepted&&!confirmSignature&&changed?.Invoke()==true;
            };
            if(validate!=null)
            {
                var accel=new KeyboardAccelerator{Key=VirtualKey.S,Modifiers=VirtualKeyModifiers.Control};
                accel.Invoked+=async (_,e)=>{e.Handled=true;if(await Submit())dialog.Hide();};
                dialog.KeyboardAccelerators.Add(accel);
            }
            dialog.Opened+=(_,_)=>initial?.Focus(FocusState.Programmatic);
            root.SizeChanged+=Resized;
            try
            {
                while(!closed)
                {
                    discard=confirmSignature=false;
                    await ShowDialog(dialog,_=>confirmSignature||discard);
                    if(closed||accepted)break;
                    if(confirmSignature)
                    {
                        confirmSignature=false;
                        if(await AllowSignedChange(returnToEditor:true)&&await Submit(true))break;
                    }
                    else if(!discard||await Decision("放弃未保存的修改？","放弃修改",cancel:"继续编辑",returnToEditor:true))break;
                    // A cancelled warning or failed write always returns the
                    // original controls, including group selection and draft.
                    Fit();
                }
            }
            finally{root.SizeChanged-=Resized;}
            return accepted&&!closed;
        }
        catch(Exception e){Fail(e);return false;}
        finally {dialogEdited=null;dialogOpen=false;}
    }
    async Task EditPerson(Person? p)
    {
        if(library==null)return;
        try
        {
            var prior=p?.Profile??new Profile("");
            var name=Field("姓名",prior.Name,"角色名称");
            var alias=Field("昵称",prior.Alias,"可选",256);
            var birthday=Field("出生日期",prior.Birthday,"YYYY-MM-DD",10);
            var species=Field("种族",prior.Species,"可选",128);
            var gender=Field("性别",prior.Gender,"可选",128);
            var tags=Field("角色标签",prior.Tags,"多个标签用逗号分隔",4200);
            var bio=Field("简介",prior.Bio,"写下角色的故事与设定…",64000,true);
            var fields=Stack(13,Pair(name,alias),Pair(birthday,gender),Pair(species,tags),bio);
            Profile Read()=>prior with{Name=name.Text.Trim(),Alias=alias.Text.Trim(),Birthday=birthday.Text.Trim(),
                Species=species.Text.Trim(),Gender=gender.Text.Trim(),Tags=tags.Text.Trim(),Bio=bio.Text};
            var initial=Read();
            Profile edited=prior;
            void Check()
            {
                edited=Read();
                edited.Merge(new JsonObject());
                if(p==null)SafeIO.ValidateName(edited.Name);
                if(library.People.Any(x=>x!=p&&x.Profile.Name.Equals(edited.Name,StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("已经有同名角色，请换一个姓名。");
            }
            Task<bool> Save()
            {
                if(p!=null)return RunJob("正在保存资料…",()=>p.Save(edited),"角色资料已更新");
                string folder="";
                return RunJob("正在新建角色…",()=>folder=library.CreatePerson(edited),"角色已创建",()=>{
                    Navigate(PageKind.People);
                    if(library.People.FirstOrDefault(x=>x.Folder==folder) is Person added)EnterPerson(added);
                });
            }
            await Ask(p==null?"新建角色":"编辑角色资料",p==null?"创建":"保存",fields,Check,()=>Read()!=initial,name,Save);
        }
        catch(Exception e){Fail(e);}
    }

    sealed record PictureFields(StackPanel Content,Func<PictureInfo> Validated,Func<bool> Changed,Control Initial);
    PictureFields PictureEditor(Person owner,Area target,PictureInfo prior,Media? item,int count,
        bool newGroup=false,Action? stateChanged=null)
    {
        bool inline=stateChanged!=null,multiple=count>1;
        var name=Field("文件名",prior.Name,"未命名",255);
        var artist=Field("画师",prior.Artist,"画师姓名或账号",120);
        var price=Field(multiple?"每张价格（元）":"价格（元）",prior.Price,"可留空",15);
        var date=Field("约稿日期",prior.Date,"YYYY-MM-DD",10);
        var existing=owner.ArtGroups;
        var group=new ComboBox{HorizontalAlignment=H.Stretch,HorizontalContentAlignment=H.Stretch};
        AutomationProperties.SetName(group,"所属分组");
        group.Items.Add("未分组");
        foreach(var value in existing)group.Items.Add(value);
        group.SelectedIndex=Array.IndexOf(existing,prior.Group)+1;
        var newName=Field("新分组名称","","输入分组名称",120);
        newName.Header=null;
        var picker=Columns(-1,0);picker.ColumnSpacing=10;
        // These controls belong to the dialog itself. The application's navigation
        // buttons intentionally ignore clicks during a modal dialog.
        Button GroupSwitch(bool create)
        {
            string label=create?"新建分组":"选择已有";
            var button=new Button{Content=Row(8,new FontIcon{Glyph=create?Glyph.Add:Glyph.List,FontSize=15},new TextBlock{Text=label}),
                VerticalAlignment=V.Center};
            Tip(button,label);
            button.Click+=(_,_)=>{if(!closed&&!busy)Try(()=>DrawGroup(create));};
            return button;
        }
        bool creating=false;
        newName.Loaded+=(_,_)=>{
            if(creating&&newName.IsLoaded&&!closed)newName.Focus(FocusState.Keyboard);
        };
        void DrawGroup(bool create)
        {
            creating=create;
            picker.Children.Clear();
            if(create)
            {
                Put(picker,newName);
                Put(picker,GroupSwitch(false),1);
            }
            else
            {
                Put(picker,group);
                Put(picker,GroupSwitch(true),1);
            }
            if(picker.IsLoaded){Appear(picker,create?8:-8,0,165);(stateChanged??dialogEdited)?.Invoke();}
        }
        DrawGroup(newGroup);
        var fields=Stack(inline?10:13);
        if(item!=null&&!inline)
        {
            var top=Columns(90,-1);top.ColumnSpacing=14;
            Put(top,Preview(item,65,6,3,lifetime.Token));
            var file=Txt(item.Label,16,Text,true);file.IsTextSelectionEnabled=true;Tip(file,item.Label);
            var info=Stack(4,file,Txt(item.Ext.TrimStart('.').ToUpperInvariant()+"  ·  "+Rules.Size(item.Size),13,Sub));
            info.VerticalAlignment=V.Center;Put(top,info,1);fields.Children.Add(top);
        }
        else if(item==null&&multiple)fields.Children.Add(Txt($"将以下信息应用到 {count} 张{target.Title()}",14,Sub));
        if(inline)
        {
            fields.Children.Add(name);
            fields.Children.Add(artist);
        }
        else if(multiple)fields.Children.Add(artist);
        else fields.Children.Add(Pair(name,artist));
        fields.Children.Add(Pair(price,date));
        fields.Children.Add(Stack(5,Txt("所属分组",13,Sub,true),picker));
        string SelectedGroup()=>group.SelectedIndex>0?existing[group.SelectedIndex-1]:"";
        // Switching the picker alone is not an edit. The explicit “未分组”
        // entry is the only way to remove the current group.
        string ReadGroup()=>creating&&!string.IsNullOrWhiteSpace(newName.Text)?newName.Text.Trim():SelectedGroup();
        PictureInfo Read()=>new(multiple?"":name.Text.Trim(),
            artist.Text.Trim(),price.Text.Trim(),date.Text.Trim(),ReadGroup(),prior.Starred);
        var initial=Read();
        PictureInfo Validated()
        {
            var result=Read();
            if(creating)
            {
                if(string.IsNullOrWhiteSpace(newName.Text))throw new ArgumentException("请填写新分组名称。");
                if(result.Group is "未分组" or "全部分组")throw new ArgumentException("请换个分组名称，以免和筛选选项混淆。");
                if(existing.Contains(result.Group))throw new ArgumentException("此分组已存在，请点「选择已有」选择它。");
            }
            result.Validate();
            return result;
        }
        if(inline)
        {
            foreach(var field in new[]{name,artist,price,date,newName})field.TextChanged+=(_,_)=>stateChanged!();
        }
        group.SelectionChanged+=(_,_)=>(stateChanged??dialogEdited)?.Invoke();
        bool Dirty()=>Read()!=initial||creating&&!string.IsNullOrWhiteSpace(newName.Text);
        return new(fields,Validated,Dirty,newGroup?newName:multiple?artist:name);
    }

    async Task PictureForm(Person owner,Area target,PictureInfo prior,Media? item,int count,
        Func<PictureInfo,Task<bool>> saveDraft,bool newGroup=false)
    {
        var fields=PictureEditor(owner,target,prior,item,count,newGroup);
        PictureInfo result=prior;
        await Ask(item==null?"导入"+target.Title():"编辑图片信息",item==null?"确认导入":"保存",
            fields.Content,()=>result=fields.Validated(),fields.Changed,fields.Initial,()=>saveDraft(result));
    }
    async Task EditInfo(Media m,bool newGroup=false)
    {
        try
        {
            if(m.Owner==null)return;
            await PictureForm(m.Owner,m.Area,m.Info,m,1,info=>SavePicture(m,info),newGroup);
        }
        catch(Exception e){Fail(e);}
    }
    Task<bool> SavePicture(Media m,PictureInfo info)
    {
        if(m.Owner==null||info==m.Info)return Task.FromResult(true);
        bool sync=m.Owner.NeedsSync;
        return RunJob("正在更新图片信息…",()=>m.Owner.Edit(new Dictionary<Media,PictureInfo>{{m,info}}),"图片信息已保存",
            ()=>PictureChanged(m,sync),reload:false);
    }
    void PictureChanged(Media m,bool synced)
    {
        if(IsStarredArt)
        {
            SyncPreviewOrder();
            if(viewer!=null&&!HasDraft)DrawInspector();
            ShowResults(scroller?.VerticalOffset??0);
            return;
        }
        if(person==null||m.Owner!=person)return;
        // A group with no members disappears from the filter. Normalize first so both
        // the enlarged picture and the underlying list see the same new result set.
        if(groupFilter is {Length:>0} group&&!person.ArtGroups.Contains(group))groupFilter=null;
        SyncPreviewOrder();
        if(viewer!=null&&!HasDraft)DrawInspector();
        if(synced)Replace(header,PersonHeader(person));
        if(InExplorer){ShowResults(scroller?.VerticalOffset??0);return;}
        var files=VisibleFiles();
        if(body.Children.FirstOrDefault() is ListViewBase view&&view.Items.Count==files.Count)
        {
            int index=files.IndexOf(m);
            if(index>=0&&view.Items[index] is FrameworkElement slot&&cardActions.TryGetValue(slot,out var entry)&&entry.File==m)
            {
                // Only the text on this one card and the available group choices changed.
                entry.Redraw?.Invoke();
                ChangeContent(filters,(FrameworkElement)Tools(files.Count));
                return;
            }
        }
        ShowResults(scroller?.VerticalOffset??0);
    }
}
