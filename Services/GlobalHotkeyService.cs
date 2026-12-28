using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using MediaIsland.Models;

namespace MediaIsland.Services;

public enum HotkeyAction
{
    PlayPause = 1,
    NextTrack = 2,
    PrevTrack = 3,
    VolumeUp = 4,
    VolumeDown = 5,
    VolumeMute = 6,
    ToggleVisibility = 7,
    SwitchPlayer = 8,
    OpenSearch = 9
}

public sealed class GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private readonly List<int> _registeredIds = [];
    private bool _disposed;

    public event Action<HotkeyAction>? HotkeyPressed;

    public void Attach(Window window)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    public IReadOnlyList<HotkeyAction> RegisterAll(HotkeySettings settings)
    {
        UnregisterAll();

        var failed = new List<HotkeyAction>();
        if (_hwnd == IntPtr.Zero)
            return failed;

        TryRegister(HotkeyAction.PlayPause, settings.PlayPause, noRepeat: true, failed);
        TryRegister(HotkeyAction.NextTrack, settings.NextTrack, noRepeat: true, failed);
        TryRegister(HotkeyAction.PrevTrack, settings.PrevTrack, noRepeat: true, failed);
        TryRegister(HotkeyAction.VolumeUp, settings.VolumeUp, noRepeat: false, failed);
        TryRegister(HotkeyAction.VolumeDown, settings.VolumeDown, noRepeat: false, failed);
        TryRegister(HotkeyAction.VolumeMute, settings.VolumeMute, noRepeat: true, failed);
        TryRegister(HotkeyAction.ToggleVisibility, settings.ToggleVisibility, noRepeat: true, failed);
        TryRegister(HotkeyAction.SwitchPlayer, settings.SwitchPlayer, noRepeat: true, failed);
        TryRegister(HotkeyAction.OpenSearch, settings.OpenSearch, noRepeat: true, failed);

        return failed;
    }

    private void TryRegister(HotkeyAction action, HotkeyBinding binding, bool noRepeat, List<HotkeyAction> failed)
    {
        if (!binding.Enabled || binding.VirtualKey == 0)
            return;

        uint mods = binding.Modifiers | (noRepeat ? ModNoRepeat : 0);
        int id = (int)action;
        if (RegisterHotKey(_hwnd, id, mods, binding.VirtualKey))
        {
            _registeredIds.Add(id);
        }
        else
        {
            failed.Add(action);
        }
    }

    public void UnregisterAll()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        foreach (int id in _registeredIds)
        {
            UnregisterHotKey(_hwnd, id);
        }
        _registeredIds.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            int id = wParam.ToInt32();
            if (Enum.IsDefined(typeof(HotkeyAction), id))
            {
                HotkeyPressed?.Invoke((HotkeyAction)id);
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterAll();
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }
}
