using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace TotalCommander.DockerPlugin.Remote;

// Modal Win32 dialog built from an in-memory template. Only IntPtr signatures are used for user32,
// so no runtime string marshalling is needed (NativeAOT-safe).
public static class ConnectionDialog
{
    private const int IdName = 101;
    private const int IdHost = 102;
    private const int IdUser = 103;
    private const int IdPort = 104;
    private const int IdIdentity = 105;
    private const int IdTest = 106;
    private const int IdStatus = 107;
    private const int IdOk = 1;
    private const int IdCancel = 2;

    private const uint WmInitDialog = 0x0110;
    private const uint WmCommand = 0x0111;
    private const uint WmClose = 0x0010;
    private const uint WmTestDone = 0x0401;
    private const uint MbIconError = 0x10;

    private const uint WsPopup = 0x80000000;
    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsTabStop = 0x00010000;
    private const uint WsBorder = 0x00800000;
    private const uint WsCaption = 0x00C00000;
    private const uint WsSysMenu = 0x00080000;
    private const uint DsSetFont = 0x40;
    private const uint DsModalFrame = 0x80;
    private const uint DsCenter = 0x0800;
    private const uint EsAutoHScroll = 0x0080;
    private const uint BsDefPushButton = 0x0001;

    private const ushort ClassButton = 0x80;
    private const ushort ClassEdit = 0x81;
    private const ushort ClassStatic = 0x82;

    private static readonly DialogProcDelegate s_proc = DialogProc;

    private static State? s_state;

    private delegate IntPtr DialogProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    // Returns the saved connection, or null when the user cancelled.
    // `test` runs a connection check and returns a status text. It blocks the dialog until it finishes.
    public static RemoteConnection? Show(
        IntPtr owner,
        IReadOnlyList<RemoteConnection> existing,
        RemoteConnection? initial,
        Func<RemoteConnection, string> test)
    {
        var state = new State(existing, initial, test);
        var template = BuildTemplate();

        s_state = state;
        try
        {
            var handle = GCHandle.Alloc(template, GCHandleType.Pinned);
            try
            {
                var procPointer = Marshal.GetFunctionPointerForDelegate(s_proc);
                var result = DialogBoxIndirectParamW(GetModuleHandleW(IntPtr.Zero), handle.AddrOfPinnedObject(), owner, procPointer, IntPtr.Zero);

                return result.ToInt64() == IdOk ? state.Result : null;
            }
            finally
            {
                handle.Free();
            }
        }
        finally
        {
            s_state = null;
        }
    }

    private static IntPtr DialogProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WmInitDialog:
                Populate(hwnd, s_state!.Initial);
                return new IntPtr(1);

            case WmCommand:
                return OnCommand(hwnd, (int)(wParam.ToInt64() & 0xFFFF)) ? new IntPtr(1) : IntPtr.Zero;

            case WmTestDone:
                OnTestDone(hwnd);
                return new IntPtr(1);

            case WmClose:
                s_state!.Closed = true;
                EndDialog(hwnd, IntPtr.Zero);
                return new IntPtr(1);

            default:
                return IntPtr.Zero;
        }
    }

    private static bool OnCommand(IntPtr hwnd, int id)
    {
        var state = s_state!;
        var form = ReadForm(hwnd);

        switch (id)
        {
            case IdTest:
                {
                    // Name is not needed to test the connection.
                    var probe = form with { Name = string.IsNullOrWhiteSpace(form.Name) ? "test" : form.Name };
                    var errors = ConnectionFormValidator.Validate(probe, []);
                    if (errors.Count > 0)
                    {
                        SetText(hwnd, IdStatus, errors[0]);
                        return true;
                    }

                    StartTest(hwnd, state, ConnectionFormValidator.ToConnection(probe));
                    return true;
                }

            case IdOk:
                {
                    var errors = ConnectionFormValidator.Validate(form, state.Existing);
                    if (errors.Count > 0)
                    {
                        ShowError(hwnd, string.Join(Environment.NewLine, errors));
                        return true;
                    }

                    state.Closed = true;
                    state.Result = ConnectionFormValidator.ToConnection(form);
                    EndDialog(hwnd, new IntPtr(IdOk));
                    return true;
                }

            case IdCancel:
                state.Closed = true;
                EndDialog(hwnd, new IntPtr(IdCancel));
                return true;

            default:
                return false;
        }
    }

    private static void Populate(IntPtr hwnd, RemoteConnection? initial)
    {
        SetText(hwnd, IdName, initial?.Name ?? string.Empty);
        SetText(hwnd, IdHost, initial?.Host ?? string.Empty);
        SetText(hwnd, IdUser, initial?.User ?? string.Empty);
        SetText(hwnd, IdPort, (initial?.Port ?? 22).ToString());
        SetText(hwnd, IdIdentity, initial?.IdentityFile ?? string.Empty);
    }

    private static ConnectionForm ReadForm(IntPtr hwnd) => new(
        Name: GetText(hwnd, IdName),
        Host: GetText(hwnd, IdHost),
        User: GetText(hwnd, IdUser),
        Port: GetText(hwnd, IdPort),
        IdentityFile: GetText(hwnd, IdIdentity));

    private static string GetText(IntPtr hwnd, int id)
    {
        const int capacity = 512;
        var buffer = Marshal.AllocHGlobal(capacity * 2);
        try
        {
            GetDlgItemTextW(hwnd, id, buffer, capacity);
            return Marshal.PtrToStringUni(buffer) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void SetText(IntPtr hwnd, int id, string text)
    {
        var buffer = Marshal.StringToHGlobalUni(text);
        try
        {
            SetDlgItemTextW(hwnd, id, buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void ShowError(IntPtr hwnd, string message)
    {
        var text = Marshal.StringToHGlobalUni(message);
        var caption = Marshal.StringToHGlobalUni("tc_docker");
        try
        {
            MessageBoxW(hwnd, text, caption, MbIconError);
        }
        finally
        {
            Marshal.FreeHGlobal(text);
            Marshal.FreeHGlobal(caption);
        }
    }

    private static byte[] BuildTemplate()
    {
        var items = new (ushort Id, short X, short Y, short Width, short Height, uint Style, ushort Class, string Title)[]
        {
            (0xFFFF, 6, 10, 52, 10, WsChild | WsVisible, ClassStatic, "Name:"),
            (IdName, 60, 8, 190, 14, EditStyle, ClassEdit, string.Empty),
            (0xFFFF, 6, 27, 52, 10, WsChild | WsVisible, ClassStatic, "Host:"),
            (IdHost, 60, 25, 190, 14, EditStyle, ClassEdit, string.Empty),
            (0xFFFF, 6, 44, 52, 10, WsChild | WsVisible, ClassStatic, "User:"),
            (IdUser, 60, 42, 190, 14, EditStyle, ClassEdit, string.Empty),
            (0xFFFF, 6, 61, 52, 10, WsChild | WsVisible, ClassStatic, "Port:"),
            (IdPort, 60, 59, 60, 14, EditStyle, ClassEdit, string.Empty),
            (0xFFFF, 6, 78, 52, 10, WsChild | WsVisible, ClassStatic, "Key file:"),
            (IdIdentity, 60, 76, 190, 14, EditStyle, ClassEdit, string.Empty),
            (IdStatus, 6, 98, 244, 22, WsChild | WsVisible, ClassStatic, string.Empty),
            (IdTest, 6, 150, 60, 14, ButtonStyle, ClassButton, "Test"),
            (IdCancel, 140, 150, 55, 14, ButtonStyle, ClassButton, "Cancel"),
            (IdOk, 200, 150, 55, 14, ButtonStyle | BsDefPushButton, ClassButton, "Save"),
        };

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);

        w.Write(WsPopup | WsCaption | WsSysMenu | DsSetFont | DsModalFrame | DsCenter);
        w.Write(0u);
        w.Write((ushort)items.Length);
        w.Write((short)0);
        w.Write((short)0);
        w.Write((short)260);
        w.Write((short)172);
        WriteWide(w, string.Empty);
        WriteWide(w, string.Empty);
        WriteWide(w, "Connect to remote docker");
        w.Write((ushort)8);
        WriteWide(w, "MS Shell Dlg");

        foreach (var item in items)
        {
            AlignToDword(ms);
            w.Write(item.Style);
            w.Write(0u);
            w.Write(item.X);
            w.Write(item.Y);
            w.Write(item.Width);
            w.Write(item.Height);
            w.Write(item.Id);
            w.Write((ushort)0xFFFF);
            w.Write(item.Class);
            WriteWide(w, item.Title);
            w.Write((ushort)0);
        }

        w.Flush();
        return ms.ToArray();
    }

    private const uint EditStyle = WsChild | WsVisible | WsBorder | WsTabStop | EsAutoHScroll;

    private const uint ButtonStyle = WsChild | WsVisible | WsTabStop;

    private static void WriteWide(BinaryWriter writer, string text) =>
        writer.Write(Encoding.Unicode.GetBytes(text + "\0"));

    private static void AlignToDword(MemoryStream stream)
    {
        while (stream.Length % 4 != 0)
            stream.WriteByte(0);
    }

    private static void StartTest(IntPtr hwnd, State state, RemoteConnection connection)
    {
        SetText(hwnd, IdStatus, $"Connecting to {connection.Host}...");
        SetButtonsEnabled(hwnd, enabled: false);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            string status;
            try
            {
                status = state.Test(connection);
            }
            catch (Exception ex)
            {
                status = ex.Message;
            }

            state.PendingStatus = status;
            if (!state.Closed)
                PostMessageW(hwnd, WmTestDone, IntPtr.Zero, IntPtr.Zero);
        });
    }

    private static void OnTestDone(IntPtr hwnd)
    {
        var state = s_state;
        if (state is null || state.Closed)
            return;

        SetText(hwnd, IdStatus, state.PendingStatus ?? string.Empty);
        SetButtonsEnabled(hwnd, enabled: true);
    }

    private static void SetButtonsEnabled(IntPtr hwnd, bool enabled)
    {
        EnableWindow(GetDlgItem(hwnd, IdTest), enabled);
        EnableWindow(GetDlgItem(hwnd, IdOk), enabled);
    }

    private sealed class State(IReadOnlyList<RemoteConnection> existing, RemoteConnection? initial, Func<RemoteConnection, string> test)
    {
        public IReadOnlyList<RemoteConnection> Existing { get; } = existing.Where(c => initial is null || c.Name != initial.Name).ToList();

        public RemoteConnection? Initial { get; } = initial;

        public Func<RemoteConnection, string> Test { get; } = test;

        public RemoteConnection? Result { get; set; }

        public volatile bool Closed;

        public volatile string? PendingStatus;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr DialogBoxIndirectParamW(IntPtr hInstance, IntPtr hDialogTemplate, IntPtr hWndParent, IntPtr lpDialogFunc, IntPtr dwInitParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EndDialog(IntPtr hDlg, IntPtr nResult);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDlgItem(IntPtr hDlg, int nIDDlgItem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnableWindow(IntPtr hWnd, bool bEnable);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetDlgItemTextW(IntPtr hDlg, int nIDDlgItem, IntPtr lpString, int cchMax);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetDlgItemTextW(IntPtr hDlg, int nIDDlgItem, IntPtr lpString);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int MessageBoxW(IntPtr hWnd, IntPtr lpText, IntPtr lpCaption, uint uType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(IntPtr lpModuleName);
}
