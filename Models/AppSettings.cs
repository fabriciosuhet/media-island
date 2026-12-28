using System.Windows.Input;

namespace MediaIsland.Models;

public sealed class HotkeyBinding
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;

    public uint Modifiers { get; set; }
    public uint VirtualKey { get; set; }
    public bool Enabled { get; set; } = true;

    public HotkeyBinding() { }

    public HotkeyBinding(uint modifiers, uint virtualKey, bool enabled = true)
    {
        Modifiers = modifiers;
        VirtualKey = virtualKey;
        Enabled = enabled;
    }

    public HotkeyBinding Clone() => new(Modifiers, VirtualKey, Enabled);

    public string ToDisplayString()
    {
        if (!Enabled || VirtualKey == 0)
            return "Desativado";

        var parts = new List<string>(4);
        if ((Modifiers & ModControl) != 0) parts.Add("Ctrl");
        if ((Modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((Modifiers & ModShift) != 0) parts.Add("Shift");
        if ((Modifiers & ModWin) != 0) parts.Add("Win");

        var key = KeyInterop.KeyFromVirtualKey((int)VirtualKey);
        parts.Add(FormatKeyName(key));
        return string.Join(" + ", parts);
    }

    private static string FormatKeyName(Key key) => key switch
    {
        Key.Left => "←",
        Key.Right => "→",
        Key.Up => "↑",
        Key.Down => "↓",
        Key.Space => "Space",
        Key.OemPlus => "+",
        Key.OemMinus => "-",
        Key.MediaPlayPause => "Play/Pause",
        Key.MediaNextTrack => "Next",
        Key.MediaPreviousTrack => "Prev",
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        _ => key.ToString()
    };
}

public sealed class HotkeySettings
{
    public HotkeyBinding PlayPause { get; set; } = new(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x20); // Ctrl+Alt+Space
    public HotkeyBinding NextTrack { get; set; } = new(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x27); // Ctrl+Alt+Right
    public HotkeyBinding PrevTrack { get; set; } = new(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x25); // Ctrl+Alt+Left
    public HotkeyBinding VolumeUp { get; set; } = new(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x26);  // Ctrl+Alt+Up
    public HotkeyBinding VolumeDown { get; set; } = new(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x28); // Ctrl+Alt+Down
    public HotkeyBinding VolumeMute { get; set; } = new(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x4D); // Ctrl+Alt+M
    public HotkeyBinding ToggleVisibility { get; set; } = new(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x48); // Ctrl+Alt+H
    public HotkeyBinding SwitchPlayer { get; set; } = new(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x53); // Ctrl+Alt+S
    public HotkeyBinding OpenSearch { get; set; } = new(HotkeyBinding.ModControl | HotkeyBinding.ModAlt, 0x46); // Ctrl+Alt+F

    public HotkeySettings Clone() => new()
    {
        PlayPause = PlayPause.Clone(),
        NextTrack = NextTrack.Clone(),
        PrevTrack = PrevTrack.Clone(),
        VolumeUp = VolumeUp.Clone(),
        VolumeDown = VolumeDown.Clone(),
        VolumeMute = VolumeMute.Clone(),
        ToggleVisibility = ToggleVisibility.Clone(),
        SwitchPlayer = SwitchPlayer.Clone(),
        OpenSearch = OpenSearch.Clone()
    };
}

public sealed class AppSettings
{
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
    public bool PinnedExpanded { get; set; } = false;
    public bool AutoHideWhenIdle { get; set; } = false;
    public bool SpotifyOnlyMode { get; set; } = true;
    public double RestOpacity { get; set; } = 0.94;
    public bool StartWithWindows { get; set; } = false;
    public HotkeySettings Hotkeys { get; set; } = new();
}
