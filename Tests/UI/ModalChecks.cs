#if STUDIO_PROBE
namespace OCStudio;

sealed partial class StudioWindow
{
    // An automation peer can invoke a covered button. First ask XAML which
    // element the pointer would actually reach. Never send desktop input.
    static bool HitsElement(UIElement dialog,FrameworkElement button)
    {
        var p=button.TransformToVisual(null).TransformPoint(new Point(button.ActualWidth*.5,button.ActualHeight*.5));
        bool Owns(DependencyObject? e)
        {
            while(e!=null)
            {
                if(e==button)return true;
                e=VisualTreeHelper.GetParent(e);
            }
            return false;
        }
        var hits=VisualTreeHelper.FindElementsInHostCoordinates(p,dialog,false);
        bool result=hits.Any(Owns);
        return result&&(button is not Control c||c.IsEnabled)&&button.IsHitTestVisible&&button.ActualWidth>0&&button.ActualHeight>0;
    }

    async Task CheckDialogInput()
    {
        if(WorkflowFixture.Current is not {} fixture||fixture.Folder!=Program.Root||library?.Root!=fixture.Folder)return;
        try
        {
            await Task.Delay(440);
            await StorageOptions();
            await Task.Delay(355);
            async Task<(ContentDialog,Button)> Find(string name)
            {
                for(int n=0;n<35;n++)
                {
                    await Task.Delay(80);
                    foreach(var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot))
                        if(popup.Child is ContentDialog d&&FindControls<Button>(d).FirstOrDefault(b=>b.Content as string==name) is {} b)
                        {
                            await Task.Delay(390);
                            return (d,b);
                        }
                }
                throw new InvalidOperationException("Missing dialog button "+name);
            }
            async Task Test(Task task,string label)
            {
                var (d,b)=await Find(label);
                bool hit=HitsElement(d,b);
                Invoke(b);
                await task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Delay(150);
                Check(hit&&!dialogOpen&&!busy&&VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                    .All(p=>p.Child is not ContentDialog),"hit and dismiss "+label);
            }
            // Reproduce the no-device result without opening any hardware or reading any PIN.
            Busy("正在读取 YubiKey…");await Task.Delay(310);Busy(null);
            await Test(Inform("签名未完成","未找到 YubiKey。请检查连接和 Windows 智能卡服务。"),"确定");
            var scale=root.XamlRoot.RasterizationScale;
            AppWindow.Resize(new((int)(415*scale),(int)(485*scale)));
            await Task.Delay(245);
            await Test(Inform("完整性检查通过"),"确定");
            await Test(ShowSignatureComplete(),"完成");
            await Test(Decision("继续修改？","继续",SignedWarning),"取消");
            await Test(EditPerson(null),"取消");
            await Test(Inform("签名未完成","未找到 YubiKey。请检查连接和 Windows 智能卡服务。"),"确定");
            Check(library.People.Count==0,"modal tests leave the empty catalog unchanged");
            Program.Trace("PASS all modal input checks");
        }
        catch(Exception ex){Program.Trace("FAIL "+ex);}
        finally
        {
            await Task.Delay(100);
            if(!closed)
            {
                if(dialogOpen||busy)Application.Current.Exit();
                else Close();
            }
        }
    }
}
#endif
