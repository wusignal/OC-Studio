using System.Runtime.InteropServices;

namespace OCStudio;

// Kept out of the test executable. Its clipboard lives only in test memory.
internal static class ClipboardApi
{
    [DllImport("user32.dll")]internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")]internal static extern nint GetClipboardOwner();
    [DllImport("user32.dll")]internal static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")]internal static extern bool EmptyClipboard();
    [DllImport("user32.dll")]internal static extern bool CloseClipboard();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]internal static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")]internal static extern nint SetClipboardData(uint format,nint data);
}
