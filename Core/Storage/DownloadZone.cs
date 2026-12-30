using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;

namespace OCStudio.Core;

// Keep the Windows Internet / Restricted sites mark on exports. The optional
// referrer and download URLs can contain private tokens and are never copied.
internal static class DownloadZone
{
    const string Suffix=":Zone.Identifier";
    const uint NamedStreams=0x40000;
    [DllImport("kernel32.dll",EntryPoint="GetVolumeInformationByHandleW",SetLastError=true)]
    static extern bool GetVolumeInformationByHandle(SafeFileHandle file,nint label,uint labelSize,
        nint serial,nint nameLength,out uint flags,nint format,uint formatSize);

    internal static bool Supported(FileStream file)
    {
        if(!OperatingSystem.IsWindows())return false;
        if(!GetVolumeInformationByHandle(file.SafeFileHandle,0,0,0,0,out var flags,0,0))
            throw new IOException("无法确认文件所在卷是否支持 Windows 来源标记。");
        return (flags&NamedStreams)!=0;
    }

    public static int Read(Stream file)
    {
        if(file is not FileStream source||!Supported(source))return 0;
        try
        {
            using var stream=new FileStream(source.Name+Suffix,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length>65536)return 3;
            using var content=new StreamReader(stream,Encoding.UTF8,true);
            int result=-1;
            while(content.ReadLine() is { } line)
            {
                int equals=line.IndexOf('=');
                if(equals<0||!line.AsSpan(0,equals).Trim().Equals("ZoneId",StringComparison.OrdinalIgnoreCase))continue;
                if(int.TryParse(line.AsSpan(equals+1),out var id)&&id is >=0 and <=4)
                    result=Math.Max(id,result);
                else result=Math.Max(3,result);
            }
            return result switch{4=>4,3 or -1=>3,_=>0};
        }
        catch(FileNotFoundException){return 0;}
    }

    // Called only on a private, newly created output before the final move.
    public static void Write(FileStream output,int zone)
    {
        if(zone==0)return;
        if(zone is not (3 or 4))throw new InvalidDataException("Windows 来源标记无效。");
        if(!Supported(output))return;
        using var stream=new FileStream(output.Name+Suffix,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.Write(Encoding.ASCII.GetBytes($"[ZoneTransfer]\r\nZoneId={zone}\r\n"));
        stream.Flush(true);
    }
}
