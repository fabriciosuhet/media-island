using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MediaIsland.Models;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace MediaIsland.Windows;

public partial class SettingsWindow : Window
{
    private readonly HotkeySettings _workingHotkeys;
    private WpfButton? _capturingButton;

    public event Action<AppSettings>? SettingsSaved;
    public event Action? ResetPositionRequested;

    public SettingsWindow(AppSettings current, bool isExtensionConnected)
    {
        InitializeComponent();

        _workingHotkeys = current.Hotkeys.Clone();

        StartWithWindowsCheck.IsChecked = current.StartWithWindows;
        SpotifyOnlyCheck.IsChecked = current.SpotifyOnlyMode;
        AlwaysOnTopCheck.IsChecked = current.AlwaysOnTop;
        PinnedExpandedCheck.IsChecked = current.PinnedExpanded;
        AutoHideIdleCheck.IsChecked = current.AutoHideWhenIdle;
        RestOpacitySlider.Value = current.RestOpacity;
        OpacityValueText.Text = $"{(int)Math.Round(current.RestOpacity * 100)}%";

        ExtensionStatusText.Text = isExtensionConnected
            ? "Extensão Spotify Web: Conectada ✓"
            : "Extensão Spotify Web: Não conectada";
        ExtensionStatusText.Foreground = isExtensionConnected
            ? new SolidColorBrush(WpfColor.FromRgb(94, 219, 148))
            : new SolidColorBrush(WpfColor.FromRgb(238, 192, 107));

        RefreshHotkeyLabels();
        PreviewKeyDown += SettingsWindow_PreviewKeyDown;
    }

    private void RefreshHotkeyLabels()
    {
        HkPlayPause.Content = _workingHotkeys.PlayPause.ToDisplayString();
        HkNextTrack.Content = _workingHotkeys.NextTrack.ToDisplayString();
        HkPrevTrack.Content = _workingHotkeys.PrevTrack.ToDisplayString();
        HkVolumeUp.Content = _workingHotkeys.VolumeUp.ToDisplayString();
        HkVolumeDown.Content = _workingHotkeys.VolumeDown.ToDisplayString();
        HkVolumeMute.Content = _workingHotkeys.VolumeMute.ToDisplayString();
        HkToggleVis.Content = _workingHotkeys.ToggleVisibility.ToDisplayString();
        HkSwitchPlayer.Content = _workingHotkeys.SwitchPlayer.ToDisplayString();
        HkOpenSearch.Content = _workingHotkeys.OpenSearch.ToDisplayString();
    }

    private void RestOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValueText is not null)
            OpacityValueText.Text = $"{(int)Math.Round(e.NewValue * 100)}%";
    }

    private void HotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton btn)
            return;

        if (_capturingButton is not null)
            StopCaptureVisual(_capturingButton);

        _capturingButton = btn;
        btn.Content = "Pressione as teclas...";
        btn.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(110, 128, 255));
    }

    private void SettingsWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (_capturingButton is null)
            return;

        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Ignore bare modifier presses
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        string tag = _capturingButton.Tag?.ToString() ?? string.Empty;

        if (key == Key.Escape)
        {
            AssignHotkey(tag, new HotkeyBinding(0, 0, enabled: false));
            StopCaptureVisual(_capturingButton);
            _capturingButton = null;
            RefreshHotkeyLabels();
            return;
        }

        uint mods = 0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods |= HotkeyBinding.ModControl;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= HotkeyBinding.ModAlt;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= HotkeyBinding.ModShift;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) mods |= HotkeyBinding.ModWin;

        // Allow media keys without modifiers, otherwise require at least one modifier so normal typing isn't hijacked
        bool isMediaKey = key is Key.MediaPlayPause or Key.MediaNextTrack or Key.MediaPreviousTrack or Key.VolumeUp or Key.VolumeDown or Key.VolumeMute;
        if (mods == 0 && !isMediaKey)
        {
            _capturingButton.Content = "Use Ctrl / Alt / Shift + tecla";
            return;
        }

        int vk = KeyInterop.VirtualKeyFromKey(key);
        AssignHotkey(tag, new HotkeyBinding(mods, (uint)vk, enabled: true));
        StopCaptureVisual(_capturingButton);
        _capturingButton = null;
        RefreshHotkeyLabels();
    }

    private void AssignHotkey(string tag, HotkeyBinding binding)
    {
        switch (tag)
        {
            case "PlayPause": _workingHotkeys.PlayPause = binding; break;
            case "NextTrack": _workingHotkeys.NextTrack = binding; break;
            case "PrevTrack": _workingHotkeys.PrevTrack = binding; break;
            case "VolumeUp": _workingHotkeys.VolumeUp = binding; break;
            case "VolumeDown": _workingHotkeys.VolumeDown = binding; break;
            case "VolumeMute": _workingHotkeys.VolumeMute = binding; break;
            case "ToggleVisibility": _workingHotkeys.ToggleVisibility = binding; break;
            case "SwitchPlayer": _workingHotkeys.SwitchPlayer = binding; break;
            case "OpenSearch": _workingHotkeys.OpenSearch = binding; break;
        }
    }

    private static void StopCaptureVisual(WpfButton btn)
    {
        btn.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(45, 53, 77));
    }

    private void ResetPosButton_Click(object sender, RoutedEventArgs e)
    {
        ResetPositionRequested?.Invoke();
    }

    private void OpenExtensionFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? dir = AppContext.BaseDirectory;
            string? found = null;
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
            {
                string candidate = Path.Combine(dir, "browser-extension");
                if (Directory.Exists(candidate))
                {
                    found = candidate;
                    break;
                }
                dir = Directory.GetParent(dir)?.FullName;
            }

            if (found is not null)
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{found}\"") { UseShellExecute = true });
            }
        }
        catch { }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var updated = new AppSettings
        {
            StartWithWindows = StartWithWindowsCheck.IsChecked == true,
            SpotifyOnlyMode = SpotifyOnlyCheck.IsChecked == true,
            AlwaysOnTop = AlwaysOnTopCheck.IsChecked == true,
            PinnedExpanded = PinnedExpandedCheck.IsChecked == true,
            AutoHideWhenIdle = AutoHideIdleCheck.IsChecked == true,
            RestOpacity = Math.Clamp(RestOpacitySlider.Value, 0.40, 1.0),
            Hotkeys = _workingHotkeys.Clone()
        };

        SettingsSaved?.Invoke(updated);
        Close();
    }
}
