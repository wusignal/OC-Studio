using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;

namespace OCStudio;

sealed partial class StudioWindow
{
    CancellationTokenSource previewToken=new();
    readonly SemaphoreSlim photoSlots=new(Math.Clamp(Environment.ProcessorCount/3,2,4));
    readonly SemaphoreSlim largeSlot=new(1),dialogSlot=new(1);
    readonly SemaphoreSlim coverSlot=new(1);
    readonly ThumbnailCache thumbs=new();

    static async Task<Stream> VideoCover(Media item,CancellationToken stop)
    {
        // Most formats only need a few packets. Late MP4 indices and some
        // other containers require seeking; stage those alone on disk.
        byte[] png;
        try
        {
            using var input=new VideoStream(item,stop);
            png=VideoCodec.Cover(input,stop);
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException)
        {
            stop.ThrowIfCancellationRequested();
            using var temp=await VideoTemp.CreateAsync(item,stop);
            png=VideoCodec.Cover(temp.SourcePath,stop);
        }
        return new MemoryStream(png,false);
    }

    static async Task<Pixels> Decode(Media item,int edge,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        using var source=item.IsVideo?await VideoCover(item,stop):item.OpenCurrent();
        stop.ThrowIfCancellationRequested();
        if(item.Ext==".psd")return Psd.Preview(source,edge,stop);
        // The decoder sniffs the stream. An existing JPEG with a .PNG name is left alone.
        using var stream=source.AsRandomAccessStream();
        var decoder=await BitmapDecoder.CreateAsync(stream);
        uint w=decoder.PixelWidth,h=decoder.PixelHeight;
        if(w==0||h==0||w>32000||h>32000||(long)w*h>82_000_000)throw new InvalidDataException("图片过大，无法预览。");
        stop.ThrowIfCancellationRequested();
        double k=Math.Min(1,edge/(double)Math.Max(w,h));
        uint width=Math.Max(1u,(uint)Math.Round(w*k)),height=Math.Max(1u,(uint)Math.Round(h*k));
        BitmapTransform options=new(){ScaledWidth=width,ScaledHeight=height,InterpolationMode=BitmapInterpolationMode.Fant};
        var raw=await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,options,
            ExifOrientationMode.RespectExifOrientation,ColorManagementMode.ColorManageToSRgb);
        if(decoder.OrientedPixelWidth!=decoder.PixelWidth)(width,height)=(height,width);
        return new((int)width,(int)height,raw.DetachPixelData(),(int)decoder.OrientedPixelWidth,(int)decoder.OrientedPixelHeight);
    }
    CancellationTokenSource imageSession=new();

    void EndImageSession()
    {
        imageSession.Cancel();imageSession.Dispose();
        if(!closed)imageSession=new();
        thumbs.EndSession();
    }

    WriteableBitmap UploadPixels(Pixels pixels,CancellationToken stop)
    {
        try
        {
            stop.ThrowIfCancellationRequested();
            var bitmap=new WriteableBitmap(pixels.Width,pixels.Height);
            using var data=bitmap.PixelBuffer.AsStream();
            data.Write(pixels.Bgra);
            bitmap.Invalidate();thumbs.Track(bitmap);
            return bitmap;
        }
        finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(pixels.Bgra);}
    }
    async Task<WriteableBitmap> ReadImage(Media m,bool large,CancellationToken stop,int edge=540)
    {
        var slots=m.IsVideo?coverSlot:large?largeSlot:edge==202?dialogSlot:photoSlots;
        await slots.WaitAsync(stop);
        try
        {
            if(!large&&thumbs.TryGet(m,edge,out var earlier))return earlier;
#if STUDIO_PROBE
            if(Program.View=="performance"&&!large)decodeStarts++;
#endif
            var pixels=await Task.Run(()=>Decode(m,large?3072:edge,stop),stop);
            return UploadPixels(pixels,stop);
        }
        finally{slots.Release();}
    }

    async Task<WriteableBitmap> Thumb(Media file,int edge,CancellationToken token)
    {
        if(thumbs.TryGet(file,edge,out var hit))return hit;
        if(firstRow.TryGetValue(file,out var pending)&&pending.Edge>=edge)
            return await pending.Work.WaitAsync(token);
        var bitmap=await ReadImage(file,false,token,edge);
        token.ThrowIfCancellationRequested();
        thumbs.Put(file,edge,bitmap);
        return bitmap;
    }

    void CancelPreviews()
    {
        firstRow.Clear();previewToken.Cancel();previewToken.Dispose();
        previewToken=new();
    }

    // ItemsWrapGrid realizes several extra screens. Only build a card at the visible edge,
    // and use a small hysteresis on exit so a slow back-and-forth scroll is stable.
    void WatchViewport(FrameworkElement target,Action show,Action hide)
    {
        bool rendered=false;
        void Set(bool on)
        {
            if(closed||rendered==on)return;
            rendered=on;
            if(on)show();else hide();
        }
        void Update(double top,double bottom)
        {
            double padding=rendered?64:8;
            Set(top<target.ActualHeight+padding&&bottom> -padding);
        }
        target.EffectiveViewportChanged+=(_,args)=>{
            if(!target.IsLoaded||closed)return;
            var viewport=args.EffectiveViewport;
            if(viewport.IsEmpty)Set(false);
            else Update(viewport.Top,viewport.Bottom);
        };
        target.Loaded+=(_,_)=>{
            if(closed)return;
            DependencyObject? ancestor=target;
            while(ancestor!=null&&ancestor is not ScrollViewer)ancestor=VisualTreeHelper.GetParent(ancestor);
            if(ancestor is ScrollViewer scroll)
            {
                var y=target.TransformToVisual(scroll).TransformPoint(new Point()).Y;
                Update(-y,scroll.ActualHeight-y);
            }
            else Set(true);
        };
        target.Unloaded+=(_,_)=>Set(false);
    }

    // Each realized control cancels its own decode when GridView recycles it. Queued work for
    // off-screen files must not delay a jump to the end of a large collection.
    void LoadWhileVisible(FrameworkElement target,Media file,CancellationToken scope,int edge,
        Action<WriteableBitmap> draw,Action<Exception> failed)
    {
        var session=imageSession.Token;
        CancellationTokenSource? active=null;
        async Task Load()
        {
            if(closed||session.IsCancellationRequested||scope.IsCancellationRequested||active!=null)return;
            using var work=CancellationTokenSource.CreateLinkedTokenSource(scope,session);
            active=work;
            try
            {
                var bitmap=await Thumb(file,edge,work.Token);
                if(!closed&&!work.IsCancellationRequested&&active==work)draw(bitmap);
            }
            catch(OperationCanceledException){}
            catch(Exception ex){if(!closed&&!work.IsCancellationRequested)failed(ex);}
            finally{if(active==work)active=null;}
        }
        // WinUI reparents a modal preview to a popup. Its own token controls lifetime,
        // so a transient Unloaded during this handoff must not drop the decode.
        if(edge==900||edge==202&&scope==lifetime.Token){_=Load();return;}
        target.Unloaded+=(_,_)=>{active?.Cancel();active=null;};
        target.Loaded+=(_,_)=>_=Load();
    }

    Button Portrait(Person owner,double diameter,bool inProfile=false)
    {
        // A real, blank image suppresses the automatic initials and stock head silhouette.
        var blank=new WriteableBitmap(1,1);
        var tone=ResourceColor("ControlStrongFillColorDefault");
        using(var buffer=blank.PixelBuffer.AsStream())
            buffer.Write([(byte)(tone.B*tone.A/255),(byte)(tone.G*tone.A/255),(byte)(tone.R*tone.A/255),tone.A]);
        blank.Invalidate();
        var avatar=new PersonPicture{Width=diameter,Height=diameter,ProfilePicture=blank,VerticalAlignment=V.Center,HorizontalAlignment=H.Left};
        var file=owner.Avatar;
        var button=new Button{Content=avatar,Style=(Style)Application.Current.Resources["SubtleButtonStyle"],
            HorizontalAlignment=H.Center,VerticalAlignment=V.Center,CornerRadius=new(diameter/2+4),
            Padding=new(3),MinHeight=0,MinWidth=0};
        if(file?.Ext==".gif")
            button.Content=AnimatedPortrait(avatar,file,owner.Profile.Crop??new(),diameter,inProfile?lifetime.Token:previewToken.Token);
        if(inProfile)
            Wire(button,(file==null?"选择":"更换")+owner.Profile.Name+"的头像",()=>_=ChoosePortrait(owner));
        else
            Wire(button,"进入"+owner.Profile.Name+"的档案",()=>EnterPerson(owner));
        if(file!=null)
        {
            var crop=owner.Profile.Crop;
            LoadWhileVisible(avatar,file,inProfile?lifetime.Token:previewToken.Token,crop==null?512:1536,
                bitmap=>avatar.ProfilePicture=crop==null?bitmap:CropBitmap(bitmap,crop),_=>Tip(avatar,"头像暂时无法显示，请检查图片格式。"));
        }
        return button;
    }

    FrameworkElement Preview(Media? media,double height,double radius=7,int pad=10,CancellationToken? persistent=null,bool stretch=false)
    {
        var grid=new Grid{Background=Fill(Mat),Height=stretch?double.NaN:height,CornerRadius=new(Math.Min(radius,7)),Padding=new(pad)};
        var fallback=Icon(media==null?Glyph.Photo:media.IsVideo?Glyph.Video:Glyph.Album,Math.Clamp(height*.17,16,34),Hint);
        Put(grid,fallback);
        if(media==null)return grid;
        var image=new Image{Stretch=Stretch.Uniform,HorizontalAlignment=H.Stretch,VerticalAlignment=V.Stretch};
        Put(grid,image);
        int edge=persistent.HasValue?202:height<=72?160:height>255?640:448;
        if(media.IsVideo)
        {
            // Share a single cover across grid, list and metadata editor.
            edge=448;
            Put(grid,new Border{Child=Icon(Glyph.Play,height<=72?10:15,Text),Background=Fill(Canvas),
                CornerRadius=new(16),Padding=new(height<=72?4:8),HorizontalAlignment=H.Left,
                VerticalAlignment=V.Bottom,IsHitTestVisible=false});
        }
        if(media.Ext==".gif")
        {
            AttachGif(image,media,edge,persistent??previewToken.Token,()=>fallback.Visibility=Visibility.Collapsed);
            return grid;
        }
        if(thumbs.TryGet(media,edge,out var ready))
        {
            image.Source=ready;fallback.Visibility=Visibility.Collapsed;
        }
        else LoadWhileVisible(image,media,persistent??previewToken.Token,edge,
            bitmap=>{image.Source=bitmap;fallback.Visibility=Visibility.Collapsed;},
            ex=>{
                if(media.IsVideo)Tip(grid,"无法提取封面，仍可尝试播放或导出原件。");
                else{fallback.Glyph=Glyph.ImageError;Tip(grid,"无法预览 · "+ex.Message);}
                Program.Trace("preview "+ex);
            });
        return grid;
    }
}
