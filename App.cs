using Microsoft.UI.Dispatching;

namespace OCStudio;

internal static class Program
{
    [System.Diagnostics.Conditional("STUDIO_PROBE")]
    internal static void Trace(string s){
        if (Probe) {
            var file = Environment.GetEnvironmentVariable("OC_TRACE");
            if (!string.IsNullOrEmpty(file)) File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} {s}\n");
        }
    }
    // Only fixed event codes and failure classes are recorded. Never persist exception
    // messages, stack traces, filenames, paths or user-entered data in release logs.
    static readonly object logLock=new();
    internal static void Report(Exception error,string stage)
    {
        if(Probe||Root.Length==0)return;
        try
        {
            lock(logLock)
            {
                string path=Path.Join(Root,"diagnostics.log");
                var f=new FileInfo(path);
                if(f.Exists&&f.Attributes.HasFlag(FileAttributes.ReparsePoint))return;
                if(f.Exists&&f.Length>=65536)File.Move(path,path+".1",true);
                var version=typeof(Program).Assembly.GetName().Version;
                File.AppendAllText(path,$"{DateTime.UtcNow:O} {version} {stage} {error.GetType().Name} 0x{error.HResult:X8}\n");
            }
        }
        catch(Exception){ /* A logging failure must not mask the original operation. */ }
    }

    internal static bool Probe { get; private set; }
    internal static string View { get; private set; } = "";
    internal static string Root { get; private set; } = "";
    [STAThread]
    static int Main(string[] args)
    {
        if(VideoCodec.TryRunWorker(args,out int status))return status;
        Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OC_Studio");
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{
            if(e.ExceptionObject is Exception error)Report(error,"fatal");
        };
        // A distributed build does not accept test paths, tracing or preview flags.
#if STUDIO_PROBE
        Probe=args.Contains("--preview-window");
        View=args.SkipWhile(s=>s!="--view").Skip(1).FirstOrDefault()??"";
        if(Probe&&Environment.GetEnvironmentVariable("OC_TEST_ROOT") is {Length:>0} testRoot)
            Root=Path.GetFullPath(testRoot);
        using var scratch=Probe&&View is "editing" or "editing-db" or "image-hit"?new EditorFixture(View!="editing"):null;
        if(scratch!=null)Root=scratch.Folder;
        using var workflow=Probe&&View is "workflows" or "compact-workflows" or "modal-hit" or "gallery"?new WorkflowFixture():null;
        if(workflow!=null)Root=workflow.Folder;
#endif
        try{Directory.CreateDirectory(Root);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){Trace(e.Message);}
        Trace("run");
        // Only the primary process starts XAML or opens the database.
        using var instance=new StudioInstance(Root);
        if(!instance.Primary)return 0;
        if(!Probe)_=Task.Run(VideoTemp.CleanupAbandoned);
        #if STUDIO_PROBE
        if(Probe)
        {
            AppDomain.CurrentDomain.UnhandledException += (_,e)=>Trace(e.ExceptionObject.ToString() ?? "");
            AppDomain.CurrentDomain.FirstChanceException += (_,e)=>{if(e.Exception is not OperationCanceledException)Trace(e.Exception.ToString());};
        }
        #endif
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Trace("comready");
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            Trace("app");
            _app = new StudioApp { Instance=instance };
        });
        return 0;
    }
    private static StudioApp? _app;
}

public sealed partial class StudioApp : Application
{
    internal StudioInstance? Instance {get;init;}
    private StudioWindow? window;
    public StudioApp()
    {
        if(Program.Probe) UnhandledException += (_,args)=>Console.Error.WriteLine(args.Exception.ToString());
        else UnhandledException+=(_,args)=>Program.Report(args.Exception,"ui");
        Program.Trace("theme");
        InitializeComponent();
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Program.Trace("launch");
        window = new StudioWindow();
        var queue=window.DispatcherQueue;
        Instance?.Listen(()=>queue.TryEnqueue(()=>window?.RestoreInstance()));
        if (Program.Probe) window.AppWindow.Show(false); else window.Activate();
        NativeLoading.Initialize();
        Program.Trace("activated");
    }
}
