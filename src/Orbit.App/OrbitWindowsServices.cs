using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using KeepAwake.Core;

namespace Orbit.App;

internal sealed class WindowsExecutionStateApi : IExecutionStateApi
{
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint SetThreadExecutionState(uint flags);
    public uint Set(ExecutionFlags flags)
    {
        var previous = SetThreadExecutionState((uint)flags);
        if (previous == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetThreadExecutionState falhou.");
        return previous;
    }
}

internal sealed class WindowsPresentationPowerApi : IPresentationPowerApi
{
    private const uint ContextVersion = 0, ContextSimpleString = 1;
    private static readonly IntPtr InvalidHandle = new(-1);
    private IntPtr _handle, _reason;
    [StructLayout(LayoutKind.Sequential)] private struct ReasonContext { public uint Version, Flags; public IntPtr SimpleReasonString; }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr PowerCreateRequest(ref ReasonContext context);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PowerSetRequest(IntPtr handle, PresentationPowerRequestType type);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PowerClearRequest(IntPtr handle, PresentationPowerRequestType type);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);

    public WindowsPresentationPowerApi()
    {
        _reason = Marshal.StringToHGlobalUni("Orbit: modo de apresentação ativado pelo usuário");
        try
        {
            var context = new ReasonContext { Version = ContextVersion, Flags = ContextSimpleString, SimpleReasonString = _reason };
            _handle = PowerCreateRequest(ref context);
            if (_handle == IntPtr.Zero || _handle == InvalidHandle) throw new Win32Exception(Marshal.GetLastWin32Error(), "PowerCreateRequest falhou.");
        }
        catch { Marshal.FreeHGlobal(_reason); _reason = IntPtr.Zero; throw; }
    }
    public void Set(PresentationPowerRequestType type) { EnsureOpen(); if (!PowerSetRequest(_handle, type)) throw new Win32Exception(Marshal.GetLastWin32Error(), $"PowerSetRequest({type}) falhou."); }
    public void Clear(PresentationPowerRequestType type) { EnsureOpen(); if (!PowerClearRequest(_handle, type)) throw new Win32Exception(Marshal.GetLastWin32Error(), $"PowerClearRequest({type}) falhou."); }
    public void Dispose()
    {
        if (_handle != IntPtr.Zero && _handle != InvalidHandle)
        {
            if (!CloseHandle(_handle)) throw new Win32Exception(Marshal.GetLastWin32Error(), "CloseHandle da solicitação de energia falhou.");
            _handle = IntPtr.Zero;
        }
        if (_reason != IntPtr.Zero) { Marshal.FreeHGlobal(_reason); _reason = IntPtr.Zero; }
    }
    private void EnsureOpen() { if (_handle == IntPtr.Zero || _handle == InvalidHandle) throw new ObjectDisposedException(nameof(WindowsPresentationPowerApi)); }
}
