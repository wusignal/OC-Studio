using System.Runtime.InteropServices;
using System.Text;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace OCStudio;

internal static class NativeLoading
{
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool SetDefaultDllDirectories(uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern nint AddDllDirectory(string path);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool SetDllDirectory(string path);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern nint GetModuleHandle(string name);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern int GetModuleFileName(nint module,StringBuilder path,int capacity);

    // WinUI is already activated here. The single-file .NET host may statically
    // link CoreCLR, so use the native XAML module to locate the extracted runtime.
    // Do not add the working directory, the SD card or PATH to DLL search.
    internal static void Initialize()
    {
        const uint system32=0x800,userDirectories=0x400;
        if(!SetDefaultDllDirectories(system32|userDirectories))throw new InvalidOperationException("无法设置依赖库搜索路径。");
        var runtime=GetModuleHandle("Microsoft.UI.Xaml.dll");
        var path=new StringBuilder(32768);
        if(runtime==0||GetModuleFileName(runtime,path,path.Capacity) is 0 or >=32768)
            throw new InvalidOperationException("无法定位运行时。");
        var dir=Path.GetDirectoryName(path.ToString())!;
#if !STUDIO_PROBE
        // A published release must never register the folder containing user data.
        if(Path.TrimEndingDirectorySeparator(dir).Equals(Path.TrimEndingDirectorySeparator(Program.Root),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请运行单文件发布版本。");
#endif

        if(!SetDllDirectory(dir)||AddDllDirectory(dir)==0)throw new InvalidOperationException("无法载入内嵌组件。");
    }
}
