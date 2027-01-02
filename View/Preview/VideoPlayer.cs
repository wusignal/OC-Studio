using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace OCStudio;

sealed partial class StudioWindow
{
    // Holding a SQLite blob for the lifetime of a movie would block writes
    // (including starring that very movie). Cache one window, not the file.
    internal sealed class VideoStream(Media item,CancellationToken stop):Stream
    {
        readonly byte[] window=new byte[1024*1024];
        long start,position;
        int count;
        bool disposed;
        public override long Length=>item.Size;
        public override bool CanSeek=>!disposed;
        public override bool CanRead=>!disposed;
        public override bool CanWrite=>false;
        public override long Position {get{lock(window)return position;}set=>Seek(value,SeekOrigin.Begin);}
        public override long Seek(long offset,SeekOrigin origin)
        {
            lock(window)
            {
                ObjectDisposedException.ThrowIf(disposed,this);
                long basis=origin switch{SeekOrigin.Begin=>0,SeekOrigin.Current=>position,SeekOrigin.End=>Length,
                    _=>throw new ArgumentOutOfRangeException(nameof(origin))};
                long next=checked(basis+offset);
                if(next<0)throw new IOException("视频读取位置无效。");
                return position=next;
            }
        }
        public override int Read(byte[] buffer,int offset,int size)=>Read(buffer.AsSpan(offset,size));
        public override int Read(Span<byte> buffer)
        {
            lock(window)
            {
                ObjectDisposedException.ThrowIf(disposed,this);
                int read=0;
                while(position<Length&&!buffer.IsEmpty)
                {
                    stop.ThrowIfCancellationRequested();
                    if(position<start||position>=start+count)
                    {
                        using var input=item.OpenCurrent();
                        start=position-position%window.Length;
                        count=0;
                        input.Position=start;
                        int size=(int)Math.Min(window.Length,Length-start);
                        input.ReadExactly(window.AsSpan(0,size));
                        count=size;
                    }
                    int from=(int)(position-start),n=Math.Min(count-from,buffer.Length);
                    window.AsSpan(from,n).CopyTo(buffer);
                    position+=n;read+=n;buffer=buffer[n..];
                }
                return read;
            }
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)lock(window){disposed=true;Array.Clear(window);}
            base.Dispose(disposing);
        }
        public override void Flush(){}
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int size)=>throw new NotSupportedException();
    }

    async Task PlayVideo(Media item,Grid host,TextBlock status,CancellationToken stop,bool rapid)
    {
        try
        {
            if(rapid)await Task.Delay(100,stop);
            var mime=item.Ext switch
            {
                ".mp4" or ".m4v" or ".f4v"=>"video/mp4", ".mov" or ".qt"=>"video/quicktime",
                ".avi"=>"video/x-msvideo", ".wmv"=>"video/x-ms-wmv", ".asf"=>"video/x-ms-asf",
                ".webm"=>"video/webm", ".mkv"=>"video/x-matroska", ".3gp" or ".3gpp"=>"video/3gpp",
                ".ts" or ".mts" or ".m2ts"=>"video/mp2t", ".mpg" or ".mpeg"=>"video/mpeg",
                _=>"application/octet-stream"
            };
            try
            {
                using var original=new VideoStream(item,stop);
                await PlayStream(original,mime,host,status,stop);
                return;
            }
            catch(Exception e) when(!stop.IsCancellationRequested)
            {
                Program.Trace("native video: "+e.GetType().Name);
            }
            stop.ThrowIfCancellationRequested();
            status.Visibility=Visibility.Visible;status.Text="正在转换临时预览，返回可取消…";
            using var temp=await VideoTemp.CreateAsync(item,stop);
            stop.ThrowIfCancellationRequested();
            await VideoCodec.TranscodeAsync(temp.SourcePath,temp.PreviewPath,stop);
            stop.ThrowIfCancellationRequested();
            status.Text="正在打开临时预览…";
            using var preview=File.OpenRead(temp.PreviewPath);
            await PlayStream(preview,"video/mp4",host,status,stop);
        }
        catch(Exception e)
        {
            if(stop.IsCancellationRequested||closed)return;
            status.Visibility=Visibility.Visible;status.Text="无法播放此视频，可导出原件查看。";
            Program.Report(e,"video-preview");
        }
    }

    // Stay alive after MediaOpened: some decoders fail only at a later frame.
    // MediaEnded is intentionally not an error; leave the replay controls active.
    async Task PlayStream(Stream stream,string mime,Grid host,TextBlock status,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        using var random=stream.AsRandomAccessStream();
        using var source=MediaSource.CreateFromStream(random,mime);
        using var player=new MediaPlayer{AutoPlay=true};
        var element=new MediaPlayerElement{AreTransportControlsEnabled=true,Stretch=Stretch.Uniform,AutoPlay=true,
            Opacity=0,IsHitTestVisible=false};
        var queue=DispatcherQueue;
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var opening=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var timeout=opening.Token.Register(()=>finished.TrySetException(new TimeoutException("打开视频超时。")));
        void Opened(MediaPlayer sender,object args)=>queue.TryEnqueue(()=>{
            if(stop.IsCancellationRequested||finished.Task.IsCompleted)return;
            try
            {
                opening.CancelAfter(Timeout.Infinite);
                if(player.PlaybackSession.NaturalVideoWidth==0)
                    throw new InvalidDataException("未找到可播放的视频轨道。");
                element.Opacity=1;element.IsHitTestVisible=true;
                status.Visibility=Visibility.Collapsed;
            }
            catch(Exception e){finished.TrySetException(e);}
        });
        void Failed(MediaPlayer sender,MediaPlayerFailedEventArgs args)=>
            finished.TrySetException(new InvalidDataException("视频解码失败。"));
        player.MediaOpened+=Opened;
        player.MediaFailed+=Failed;
        try
        {
            element.SetMediaPlayer(player);
            Put(host,element);
            // All viewer cancellations originate on the UI thread, including
            // window close when the dispatcher may stop before another await.
            using var registration=stop.Register(()=>{
                finished.TrySetCanceled(stop);
                try{player.Pause();}catch(Exception e){Program.Report(e,"video-stop");}
            });
            player.Source=source;
            await finished.Task;
        }
        finally
        {
            finished.TrySetCanceled(); // Invalidate queued MediaOpened after a synchronous setup failure.
            player.MediaOpened-=Opened;player.MediaFailed-=Failed;
            try{element.IsFullWindow=false;element.SetMediaPlayer(null);}
            finally{host.Children.Remove(element);}
        }
    }
}
