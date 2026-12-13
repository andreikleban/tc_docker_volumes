using System;
using System.Runtime.InteropServices;

namespace TotalCommander.DockerPlugin.Remote;

// Callbacks into the Total Commander host window: progress reporting during slow SSH operations
// and requesting a panel refresh after saving a new connection.
public interface IPluginHost
{
    void ReportProgress(string source, string target, int percent);

    void RefreshPanel();
}

public sealed class NullPluginHost : IPluginHost
{
    public static readonly NullPluginHost Instance = new();

    public void ReportProgress(string source, string target, int percent)
    {
    }

    public void RefreshPanel()
    {
    }
}

// NativeAOT-safe bridge to Total Commander's ProgressProcW and cm_RereadSource.
// Only IntPtr and primitive types cross the native boundary (no runtime string marshalling).
public sealed class TcPluginHost : IPluginHost
{
    private const uint WmUser = 0x0400;
    private const uint TcCommandMessage = WmUser + 51;
    private const int CmRereadSource = 540;

    private int _pluginNumber;
    private ProgressProcWDelegate? _progressProcW;
    private IntPtr _mainWindow;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ProgressProcWDelegate(int pluginNumber, IntPtr sourceName, IntPtr targetName, int percentDone);

    public void SetInit(int pluginNumber, IntPtr progressProcW)
    {
        _pluginNumber = pluginNumber;
        _progressProcW = progressProcW != IntPtr.Zero
            ? Marshal.GetDelegateForFunctionPointer<ProgressProcWDelegate>(progressProcW)
            : null;
    }

    public void SetMainWindow(IntPtr mainWindow)
    {
        if (mainWindow != IntPtr.Zero)
            _mainWindow = mainWindow;
    }

    public void ReportProgress(string source, string target, int percent)
    {
        var proc = _progressProcW;
        if (proc is null)
            return;

        var srcPtr = Marshal.StringToHGlobalUni(source);
        var dstPtr = Marshal.StringToHGlobalUni(target);
        try
        {
            proc(_pluginNumber, srcPtr, dstPtr, Math.Clamp(percent, 0, 100));
        }
        finally
        {
            Marshal.FreeHGlobal(srcPtr);
            Marshal.FreeHGlobal(dstPtr);
        }
    }

    public void RefreshPanel()
    {
        var window = _mainWindow != IntPtr.Zero ? _mainWindow : GetForegroundWindow();
        if (window != IntPtr.Zero)
            PostMessageW(window, TcCommandMessage, new IntPtr(CmRereadSource), IntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
