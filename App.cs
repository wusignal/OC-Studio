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
    internal static bool Probe { get; private set; }
    internal static string View { get; private set; } = "";
    internal static string Root { get; private set; } = "";
    [STAThread]
    static int Main(string[] args)
    {
        // Always resolve data beside the executable, never in the extraction cache or working directory.
        Root=Path.GetDirectoryName(Environment.ProcessPath!)!;
        // A distributed build does not accept test paths, tracing or preview flags.
#if STUDIO_PROBE
        Probe=args.Contains("--preview-window");
        View=args.SkipWhile(s=>s!="--view").Skip(1).FirstOrDefault()??"";
        if(Probe&&Environment.GetEnvironmentVariable("OC_TEST_ROOT") is {Length:>0} testRoot)
            Root=Path.GetFullPath(testRoot);
        using var scratch=Probe&&View is "editing" or "editing-db"?new EditorFixture(View=="editing-db"):null;
        if(scratch!=null)Root=scratch.Folder;
        using var workflow=Probe&&View is "workflows" or "compact-workflows"?new WorkflowFixture():null;
        if(workflow!=null)Root=workflow.Folder;
#endif
        Trace("run");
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
            _app = new StudioApp();
        });
        return 0;
    }
    private static StudioApp? _app;
}

public sealed partial class StudioApp : Application
{
    private Window? window;
    public StudioApp()
    {
        if(Program.Probe) UnhandledException += (_,args)=>Console.Error.WriteLine(args.Exception.ToString());
        Program.Trace("theme");
        InitializeComponent();
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Program.Trace("launch");
        window = new StudioWindow();
        if (Program.Probe) window.AppWindow.Show(false); else window.Activate();
        NativeLoading.Initialize();
        Program.Trace("activated");
    }
}
