using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;

namespace OCStudio;

sealed partial class StudioWindow
{
    // Never mutate the decoded thumbnail shared by the artwork and the viewer.
    WriteableBitmap CropBitmap(WriteableBitmap source,PortraitCrop crop)
    {
        var (x,y,side)=crop.Square(source.PixelWidth,source.PixelHeight);
        if(side==source.PixelWidth&&side==source.PixelHeight)return source;
        var result=new WriteableBitmap(side,side);
        thumbs.Track(result);
        using var src=source.PixelBuffer.AsStream();
        using var dst=result.PixelBuffer.AsStream();
        var row=new byte[side*4];
        try
        {
            for(int n=0;n<side;n++)
            {
                src.Position=((long)(n+y)*source.PixelWidth+x)*4;
                src.ReadExactly(row);dst.Write(row);
            }
        }
        finally{CryptographicOperations.ZeroMemory(row);}
        result.Invalidate();
        return result;
    }

    async Task CropPortrait(Person owner,Media item)
    {
        if(closed||busy||dialogOpen||HasDraft||item.Owner!=owner||item.Area!=Area.Art||!item.IsImage)return;
        var crop=owner.Avatar==item?owner.Profile.Crop??new():new PortraitCrop();
        bool accepted=false;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,imageSession.Token);
        dialogOpen=true;
        try
        {
            var dialog=new ContentDialog{XamlRoot=root.XamlRoot,Title="裁切头像",PrimaryButtonText="设为头像",
                CloseButtonText="取消",IsPrimaryButtonEnabled=false,
                PrimaryButtonStyle=(Style)Application.Current.Resources["AccentButtonStyle"]};
            var transform=new CompositeTransform();
            var image=new Image{Stretch=Stretch.Fill,RenderTransform=transform,IsHitTestVisible=false};
            var canvas=new Microsoft.UI.Xaml.Controls.Canvas{Background=Fill(Mat)};
            canvas.Children.Add(image);
            var viewport=new Border{Child=canvas,HorizontalAlignment=H.Center,Background=Fill(Mat)};
            var note=Txt("正在载入…",13,Sub,false,true);note.HorizontalAlignment=H.Center;
            var host=new Grid();Put(host,viewport);Put(host,note);
            var slider=new Slider{Minimum=1,Maximum=PortraitCrop.MaxZoom,StepFrequency=.01,
                Value=crop.Zoom,SmallChange=.1,LargeChange=.5,IsEnabled=false,VerticalAlignment=V.Center};
            Tip(slider,"缩放头像");
            var reset=new Button{Content=Icon(Glyph.Refresh),IsEnabled=false,VerticalAlignment=V.Center};
            Tip(reset,"重置裁切");
            var tools=Columns(0,-1,0);tools.ColumnSpacing=10;
            Put(tools,Icon(Glyph.Zoom));Put(tools,slider,1);Put(tools,reset,2);
            var layout=Stack(12,host,tools);dialog.Content=layout;
            int w=0,h=0;
            double diameter=0;
            Point? last=null;
            void Draw()
            {
                if(w==0||h==0)return;
                crop=crop.Fit(w,h);
                var (x,y,side)=crop.Square(w,h);
                double scale=diameter/side;
                transform.ScaleX=transform.ScaleY=scale;
                transform.TranslateX=-x*scale;transform.TranslateY=-y*scale;
            }
            void Fit(object? sender,SizeChangedEventArgs? args)
            {
                layout.Width=AdaptiveLayout.DialogWidth(root.ActualWidth,396);
                diameter=Math.Floor(Math.Min(layout.Width,Math.Clamp(root.ActualHeight-280,112,358)));
                viewport.Width=viewport.Height=diameter;
                viewport.CornerRadius=new(diameter/2);
                canvas.Clip=new RectangleGeometry{Rect=new(0,0,diameter,diameter)};
                Draw();
            }
            void Move(double dx,double dy)
            {
                if(w==0||h==0)return;
                double unit=Math.Min(w,h)/crop.Zoom/diameter;
                crop=crop with{X=crop.X-dx*unit/w,Y=crop.Y-dy*unit/h};Draw();
            }
            canvas.PointerPressed+=(_,e)=>{
                var point=e.GetCurrentPoint(canvas);
                if(w>0&&point.Properties.IsLeftButtonPressed&&canvas.CapturePointer(e.Pointer))
                {last=point.Position;e.Handled=true;}
            };
            canvas.PointerMoved+=(_,e)=>{
                if(last is not Point start)return;
                var point=e.GetCurrentPoint(canvas);
                if(!point.Properties.IsLeftButtonPressed){last=null;return;}
                last=point.Position;Move(point.Position.X-start.X,point.Position.Y-start.Y);e.Handled=true;
            };
            canvas.PointerReleased+=(_,e)=>{last=null;canvas.ReleasePointerCapture(e.Pointer);};
            canvas.PointerCaptureLost+=(_,_)=>last=null;
            canvas.PointerCanceled+=(_,_)=>last=null;
            canvas.PointerWheelChanged+=(_,e)=>{
                if(!slider.IsEnabled)return;
                var delta=e.GetCurrentPoint(canvas).Properties.MouseWheelDelta;
                slider.Value=Math.Clamp(slider.Value*Math.Pow(1.12,delta/120d),1,PortraitCrop.MaxZoom);
                e.Handled=true;
            };
            slider.ValueChanged+=(_,e)=>{crop=crop with{Zoom=e.NewValue};Draw();};
            reset.Click+=(_,_)=>{crop=new();slider.Value=1;Draw();};
            dialog.KeyDown+=(_,e)=>{
                switch(e.Key)
                {
                    case VirtualKey.A:Move(-8,0);break;
                    case VirtualKey.D:Move(8,0);break;
                    case VirtualKey.W:Move(0,-8);break;
                    case VirtualKey.S:Move(0,8);break;
                    default:return;
                }
                e.Handled=true;
            };
            async Task Load()
            {
                try
                {
                    var bitmap=await Thumb(item,1536,stop.Token);
                    if(stop.IsCancellationRequested)return;
                    w=bitmap.PixelWidth;h=bitmap.PixelHeight;
                    image.Width=w;image.Height=h;image.Source=bitmap;Draw();
                    note.Visibility=Visibility.Collapsed;
                    slider.IsEnabled=reset.IsEnabled=dialog.IsPrimaryButtonEnabled=true;
                }
                catch(OperationCanceledException){}
                catch(Exception ex){if(!stop.IsCancellationRequested){Program.Trace(ex.ToString());note.Text="图片无法载入";}}
            }
            Fit(null,null);root.SizeChanged+=Fit;
            try
            {
                var loading=Load();
                accepted=await ShowDialog(dialog)==ContentDialogResult.Primary&&dialog.IsPrimaryButtonEnabled;
                stop.Cancel();
                await loading;
            }
            finally{root.SizeChanged-=Fit;image.Source=null;}
        }
        catch(Exception ex){Fail(ex);}
        finally{stop.Cancel();dialogOpen=false;}
        if(accepted&&!closed&&!(owner.Avatar==item&&owner.Profile.Crop==crop))
            await SavePortrait(owner,item,crop);
    }
}
