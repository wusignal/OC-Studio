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
            check(failed,"FFmpeg preserves input failure: "+mode);
        }
        using var output=new MemoryStream();
        using var normal=new MemoryStream(png,false);
        decoder.ToPng(normal,output);
        check(output.ToArray().SequenceEqual(png),"conversion works again after a cancelled reader");
    }
}
