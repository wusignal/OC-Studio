using OCStudio.Core;

internal static class ConversionChecks
{
    enum Failure { ReadError,ShortRead,Stall }
    sealed class Interrupted(byte[] data,Failure how):MemoryStream(data,false)
    {
        // The first frame itself is complete. Only the following device read fails.
        public override long Length=>base.Length+1;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)
        {
            if(Position<base.Length)return await base.ReadAsync(buffer,token);
            if(how==Failure.ReadError)throw new IOException("fixture source read");
            if(how==Failure.Stall)await Task.Delay(5000,token);
            return 0;
        }
    }

    public static void Run(byte[] png,Action<bool,string> check)
    {
        using var decoder=new Converter();
        foreach(var mode in Enum.GetValues<Failure>())
        {
            using var input=new Interrupted(png,mode);
            using var result=new MemoryStream();
            bool failed=false;
            try{decoder.ToPng(input,result,mode==Failure.Stall?TimeSpan.FromMilliseconds(500):null);}
            catch(IOException ex)
            {
                failed=mode switch{
                    Failure.ReadError=>ex.Message=="fixture source read",
                    Failure.ShortRead=>ex is EndOfStreamException,
                    _=>ex.Message.Contains("超时")
                };
            }
            check(failed,"native converter preserves input failure: "+mode);
        }
        using var output=new MemoryStream();
        using var normal=new MemoryStream(png,false);
        decoder.ToPng(normal,output);
        check(output.ToArray().SequenceEqual(png),"conversion works again after a cancelled reader");
        using var fallback=new MemoryStream();
        normal.Position=0;
        ExternalDecoder.BuiltIn.ToPng(normal,fallback);
        check(fallback.Length>44,"bundled FFmpeg worker decodes a still image");

        // A self-contained, uncompressed YUV420 frame: no sample download or external encoder.
        using var yuv=new MemoryStream();
        yuv.Write("YUV4MPEG2 W64 H64 F25:1 Ip A1:1 C420jpeg\nFRAME\n"u8);
        yuv.Write(Enumerable.Repeat((byte)128,64*64*3/2).ToArray());
        yuv.Position=0;
        var cover=VideoCodec.Cover(yuv,CancellationToken.None);
        check(cover.Length>44,"video worker produces a PNG from a bounded stream");
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        bool stopped=false;
        try{VideoCodec.Cover(yuv,cancelled.Token);}catch(OperationCanceledException){stopped=true;}
        check(stopped,"cancelled cover does not start a worker");
    }
}
