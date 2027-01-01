using Windows.Storage.Streams;

namespace OCStudio;

sealed partial class StudioWindow
{
    readonly SemaphoreSlim gifSlots=new(2);
    BitmapImage? playingGif;

    void StopGif()
    {
        playingGif?.Stop();playingGif=null;
    }

    async Task<BitmapImage> ReadGif(Media file,int edge,CancellationToken token)
    {
        await gifSlots.WaitAsync(token);
        try
        {
            // Detach from SQLite before playback. An open BLOB would hold
            // a reader lock for the lifetime of the animation.
            using var buffer=new InMemoryRandomAccessStream();
            using var output=buffer.AsStreamForWrite();
            int displayWidth=0;
            await Task.Run(async ()=>{
                using var source=file.OpenCurrent();
                if(!GifData.Check(source,".gif"))throw new InvalidDataException("GIF 格式无效。");
                if(edge>0)
                {
                    byte[] header=new byte[10];
                    source.ReadExactly(header);source.Position=0;
                    int width=header[6]+256*header[7],height=header[8]+256*header[9];
                    displayWidth=Math.Max(1,(int)Math.Round(width*Math.Min(1d,(double)edge/Math.Max(width,height))));
                }
                var bytes=System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
                try
                {
                    int n;
                    while((n=source.Read(bytes,0,bytes.Length))>0)
                    {
                        token.ThrowIfCancellationRequested();
                        await output.WriteAsync(bytes.AsMemory(0,n),token).ConfigureAwait(false);
                    }
                    await output.FlushAsync(token).ConfigureAwait(false);
                }
                finally{System.Buffers.ArrayPool<byte>.Shared.Return(bytes,true);}
            },token);
            token.ThrowIfCancellationRequested();
            buffer.Seek(0);
            var bitmap=new BitmapImage{AutoPlay=false};
            if(displayWidth>0)bitmap.DecodePixelWidth=displayWidth;
            await bitmap.SetSourceAsync(buffer).AsTask(token);
            token.ThrowIfCancellationRequested();
            return bitmap;
        }
        finally{gifSlots.Release();}
    }

    void AttachGif(Image image,Media file,int edge,CancellationToken scope,Action ready)
    {
        var session=imageSession.Token;
        CancellationTokenSource? running=null;
        void Release()
        {
            running?.Cancel();running=null;
            if(image.Source is BitmapImage old)old.Stop();
            image.Source=null;
        }
        async Task Load()
        {
            if(running!=null||closed||session.IsCancellationRequested||scope.IsCancellationRequested)return;
            using var request=CancellationTokenSource.CreateLinkedTokenSource(scope,session);
            running=request;
            try
            {
                var bitmap=await ReadGif(file,edge,request.Token);
                if(request.IsCancellationRequested||running!=request)return;
                image.Source=bitmap;
                ready();
                if(bitmap.IsAnimatedBitmap)bitmap.Play();
            }
            catch(OperationCanceledException){}
            catch(Exception ex)
            {
                if(!request.IsCancellationRequested){Tip(image,"无法预览 GIF");Program.Trace(ex.Message);}
            }
            finally{if(running==request)running=null;}
        }
        image.Loaded+=(_,_)=>_=Load();
        image.Unloaded+=(_,_)=>Release();
    }

    FrameworkElement AnimatedPortrait(PersonPicture still,Media media,PortraitCrop crop,double diameter,CancellationToken scope)
    {
        var host=new Grid{Width=diameter,Height=diameter,CornerRadius=new(diameter/2)};
        var surface=new Microsoft.UI.Xaml.Controls.Canvas{IsHitTestVisible=false};
        var image=new Image{Stretch=Stretch.Fill};
        surface.Children.Add(image);Put(host,still);Put(host,surface);
        void Draw()
        {
            double size=host.Width;
            still.Width=still.Height=size;
            host.CornerRadius=new(size/2);
            surface.Clip=new RectangleGeometry{Rect=new(0,0,size,size)};
            if(image.Source is not BitmapImage bitmap||bitmap.PixelWidth<1||bitmap.PixelHeight<1)return;
            var (x,y,side)=crop.Square(bitmap.PixelWidth,bitmap.PixelHeight);
            image.Width=size*bitmap.PixelWidth/side;image.Height=size*bitmap.PixelHeight/side;
            Microsoft.UI.Xaml.Controls.Canvas.SetLeft(image,-size*x/side);
            Microsoft.UI.Xaml.Controls.Canvas.SetTop(image,-size*y/side);
            still.Opacity=0;
        }
        host.SizeChanged+=(_,_)=>Draw();
        AttachGif(image,media,640,scope,Draw);
        return host;
    }
}
