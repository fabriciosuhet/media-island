using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MediaIsland.Models;
using MediaIsland.Services;
using TrackMediaState = MediaIsland.Models.MediaState;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfImage = System.Windows.Controls.Image;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace MediaIsland.Windows;

public partial class MainWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;

    private const double CollapsedWidth = 252;
    private const double CollapsedHeight = 44;
    private const double ExpandedWidth = 368;
    private const double ExpandedHeight = 156;

    private static readonly Geometry PlayGeometry = Geometry.Parse("M8,5.14V19.14L19,12.14L8,5.14Z");
    private static readonly Geometry PauseGeometry = Geometry.Parse("M14,19H18V5H14M6,19H10V5H6V19Z");
    private static readonly Geometry RepeatAllGeometry = Geometry.Parse("M17,17H7V14L3,18L7,22V19H19V13H17M7,7H17V10L21,6L17,2V5H5V11H7V7Z");
    private static readonly Geometry RepeatOneGeometry = Geometry.Parse("M13,15V9H12L10,10V11H11.5V15M17,17H7V14L3,18L7,22V19H19V13H17M7,7H17V10L21,6L17,2V5H5V11H7V7Z");
    private static readonly Geometry VolumeMutedGeometry = Geometry.Parse("M12,4L9.91,6.09L12,8.18M4.27,3L3,4.27L7.73,9H3V15H7L12,20V13.27L16.25,17.53C15.58,18.04 14.83,18.46 14,18.7V20.77C15.38,20.45 16.63,19.82 17.68,18.96L19.73,21L21,19.73L12,10.73M19,12C19,12.94 18.8,13.82 18.46,14.64L19.97,16.15C20.62,14.91 21,13.5 21,12C21,7.72 18,4.14 14,3.23V5.29C16.89,6.15 19,8.83 19,12M16.5,12C16.5,10.23 15.5,8.71 14,7.97V10.18L16.45,12.63C16.5,12.43 16.5,12.21 16.5,12Z");
    private static readonly Geometry VolumeLowGeometry = Geometry.Parse("M5,9V15H9L14,20V4L9,9M18.5,12C18.5,10.23 17.5,8.71 16,7.97V16C17.5,15.29 18.5,13.76 18.5,12Z");
    private static readonly Geometry VolumeHighGeometry = Geometry.Parse("M14,3.23V5.29C16.89,6.15 19,8.83 19,12C19,15.17 16.89,17.84 14,18.7V20.77C18,19.86 21,16.28 21,12C21,7.72 18,4.14 14,3.23M16.5,12C16.5,10.23 15.5,8.71 14,7.97V16C15.5,15.29 16.5,13.76 16.5,12M3,9V15H7L12,20V4L7,9H3Z");

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private readonly AppSettings _settings;
    private readonly SmtcService _smtcService = new();
    private readonly WasapiVolumeService _volumeService = new();
    private readonly GlobalHotkeyService _hotkeyService = new();
    private readonly LocalSearchBridgeService _searchBridge = new();
    private readonly TrayIconService _trayService;

    private readonly DispatcherTimer _collapseTimer;
    private readonly DispatcherTimer _progressTimer;
    private readonly DispatcherTimer _eqTimer;
    private readonly DispatcherTimer _volumeToastTimer;
    private readonly DispatcherTimer _searchDebounceTimer;
    private readonly Random _eqRandom = new();

    private CancellationTokenSource? _searchCts;
    private List<SearchResultItem> _searchResults = [];
    private List<Border> _searchResultRows = [];
    private int _selectedSearchIndex = -1;
    private string _lastCompletedSearchQuery = string.Empty;

    private static readonly HttpClient ArtworkHttpClient = new() { Timeout = TimeSpan.FromSeconds(5) };

    private TrackMediaState _smtcMedia = TrackMediaState.Empty;
    private TrackMediaState? _spotifyBridgeMedia;
    private TrackMediaState _currentMedia = TrackMediaState.Empty;
    private VolumeSnapshot _currentVolume = new(1f, false, "Spotify", IsPerApp: true, IsAvailable: false);
    private DateTime _spotifyVolumeHoldUntilUtc = DateTime.MinValue;
    private DateTime _lastSpotifyVolumeSendUtc = DateTime.MinValue;
    private float _lastKnownNonZeroSpotifyVolume = 0.7f;
    private byte[]? _lastThumbBytes;
    private string? _lastThumbUrl;
    private WpfColor _currentAccent = ColorExtractor.DefaultAccent;

    private bool _isExpanded;
    private bool _isDraggingWindow;
    private WpfPoint _dragStartScreen;
    private double _dragStartLeft;
    private double _dragStartTop;

    private bool _isDraggingSeek;
    private double _seekPreviewRatio;
    private bool _isDraggingVolume;
    private bool _isMenuOpen;
    private bool _isSearchOpen;
    private int _volumePollCounter;
    private int _topmostReinforceCounter;
    private bool _userHidWidget;
    private SettingsWindow? _settingsWindow;

    public MainWindow()
    {
        InitializeComponent();

        _settings = SettingsService.Load();
        _trayService = new TrayIconService(_settings);

        _collapseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (!_settings.PinnedExpanded && !_isDraggingWindow && !_isDraggingSeek && !_isDraggingVolume && !_isMenuOpen && !_isSearchOpen && !IslandShell.IsMouseOver)
            {
                SetExpanded(false);
            }
        };

        _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _progressTimer.Tick += ProgressTimer_Tick;

        _eqTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _eqTimer.Tick += EqTimer_Tick;

        _volumeToastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _volumeToastTimer.Tick += (_, _) =>
        {
            _volumeToastTimer.Stop();
            CollapsedVolumeToast.Visibility = Visibility.Collapsed;
            CollapsedTrackPanel.Visibility = Visibility.Visible;
        };

        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            if (_isSearchOpen)
                _ = ExecuteInlineSearchAsync(SearchTextBox.Text);
        };

        IslandShell.SizeChanged += (_, _) => UpdateInnerClip();
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Deactivated += MainWindow_Deactivated;

        WireTrayEvents();
        WireHotkeyEvents();
        _smtcService.StateChanged += OnSmtcStateChanged;
        _searchBridge.SpotifyStateChanged += OnSpotifyBridgeStateChanged;
        _searchBridge.Start();

        ApplySettingsToWindow(initialLoad: true);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        SetNoActivate(true);

        _hotkeyService.Attach(this);
        _hotkeyService.RegisterAll(_settings.Hotkeys);
    }

    private void SetNoActivate(bool noActivate)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        IntPtr exStyle = IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, GwlExStyle) : new IntPtr(GetWindowLong32(hwnd, GwlExStyle));
        long flags = exStyle.ToInt64() | WsExToolWindow;
        flags = noActivate ? (flags | WsExNoActivate) : (flags & ~WsExNoActivate);

        if (IntPtr.Size == 8)
            SetWindowLongPtr64(hwnd, GwlExStyle, new IntPtr(flags));
        else
            SetWindowLong32(hwnd, GwlExStyle, (int)flags);
    }

    private void ReinforceTopmost()
    {
        if (!_settings.AlwaysOnTop || !IsVisible)
            return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateInnerClip();
        _progressTimer.Start();
        await _smtcService.InitializeAsync();
        RefreshVolume(showToastIfCollapsed: false);
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _collapseTimer.Stop();
        _progressTimer.Stop();
        _eqTimer.Stop();
        _volumeToastTimer.Stop();
        _searchDebounceTimer.Stop();
        _searchCts?.Cancel();
        _searchCts?.Dispose();

        _smtcService.Dispose();
        _hotkeyService.Dispose();
        _searchBridge.Dispose();
        _trayService.Dispose();
    }

    private void WireTrayEvents()
    {
        _trayService.ToggleVisibilityRequested += () => Dispatcher.Invoke(ToggleWidgetVisibility);
        _trayService.PlayPauseRequested += () => Dispatcher.Invoke(TriggerPlayPause);
        _trayService.NextTrackRequested += () => Dispatcher.Invoke(TriggerSkipNext);
        _trayService.PrevTrackRequested += () => Dispatcher.Invoke(TriggerSkipPrevious);
        _trayService.SelectSessionRequested += key => _ = _smtcService.SelectSessionAsync(key);
        _trayService.SpotifyOnlyModeChanged += spotifyOnly => Dispatcher.Invoke(() =>
        {
            _settings.SpotifyOnlyMode = spotifyOnly;
            SettingsService.Save(_settings);
            ResolveAndApplyActiveMedia();
            SyncTrayState();
        });
        _trayService.ResetPositionRequested += () => Dispatcher.Invoke(ResetPositionToTopCenter);
        _trayService.PinnedExpandedChanged += pinned => Dispatcher.Invoke(() =>
        {
            _settings.PinnedExpanded = pinned;
            SettingsService.Save(_settings);
            UpdatePinVisual();
            SetExpanded(pinned || IslandShell.IsMouseOver);
        });
        _trayService.AlwaysOnTopChanged += topmost => Dispatcher.Invoke(() =>
        {
            _settings.AlwaysOnTop = topmost;
            Topmost = topmost;
            SettingsService.Save(_settings);
        });
        _trayService.StartWithWindowsChanged += start => Dispatcher.Invoke(() =>
        {
            StartupService.SetEnabled(start);
            _settings.StartWithWindows = StartupService.IsEnabled();
            SettingsService.Save(_settings);
            SyncTrayState();
        });
        _trayService.SettingsRequested += () => Dispatcher.Invoke(OpenSettingsWindow);
        _trayService.ExitRequested += () => Dispatcher.Invoke(() =>
        {
            Close();
            System.Windows.Application.Current.Shutdown();
        });
    }

    private void WireHotkeyEvents()
    {
        _hotkeyService.HotkeyPressed += action => Dispatcher.Invoke(() =>
        {
            switch (action)
            {
                case HotkeyAction.PlayPause:
                    TriggerPlayPause();
                    break;
                case HotkeyAction.NextTrack:
                    TriggerSkipNext();
                    break;
                case HotkeyAction.PrevTrack:
                    TriggerSkipPrevious();
                    break;
                case HotkeyAction.VolumeUp:
                    AdjustVolumeBy(0.05f);
                    break;
                case HotkeyAction.VolumeDown:
                    AdjustVolumeBy(-0.05f);
                    break;
                case HotkeyAction.VolumeMute:
                    ToggleMute();
                    break;
                case HotkeyAction.ToggleVisibility:
                    ToggleWidgetVisibility();
                    break;
                case HotkeyAction.SwitchPlayer:
                    _ = SwitchToNextPlayerAsync();
                    break;
                case HotkeyAction.OpenSearch:
                    OpenInlineSearch();
                    break;
            }
        });
    }

    private void ApplySettingsToWindow(bool initialLoad = false)
    {
        Topmost = _settings.AlwaysOnTop;
        UpdatePinVisual();

        if (initialLoad)
        {
            if (_settings.WindowLeft.HasValue && _settings.WindowTop.HasValue)
            {
                Left = _settings.WindowLeft.Value;
                Top = _settings.WindowTop.Value;
                ClampPositionToScreens();
            }
            else
            {
                PositionAtTopCenter();
            }
        }

        if (_settings.PinnedExpanded)
            SetExpanded(true, animate: !initialLoad);
        else if (!IslandShell.IsMouseOver)
            SetExpanded(false, animate: !initialLoad);

        UpdateRestOpacity();
        UpdateAutoHideVisibility();
        SyncTrayState();
    }

    private void PositionAtTopCenter()
    {
        double screenWidth = SystemParameters.PrimaryScreenWidth;
        Left = Math.Round((screenWidth - Width) / 2.0);
        Top = 4;
    }

    private void ResetPositionToTopCenter()
    {
        PositionAtTopCenter();
        _settings.WindowLeft = Left;
        _settings.WindowTop = Top;
        SettingsService.Save(_settings);

        if (!IsVisible)
        {
            _userHidWidget = false;
            Show();
            SyncTrayState();
        }
    }

    private void ClampPositionToScreens()
    {
        double minX = SystemParameters.VirtualScreenLeft - Width + 120;
        double maxX = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 120;
        double minY = SystemParameters.VirtualScreenTop - 8;
        double maxY = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60;

        Left = Math.Clamp(Left, minX, maxX);
        Top = Math.Clamp(Top, minY, maxY);
    }

    private void ToggleWidgetVisibility()
    {
        if (IsVisible)
        {
            _userHidWidget = true;
            Hide();
        }
        else
        {
            _userHidWidget = false;
            Show();
            ClampPositionToScreens();
        }
        SyncTrayState();
    }

    private void UpdateAutoHideVisibility()
    {
        if (_userHidWidget)
            return;

        if (_settings.AutoHideWhenIdle && !_currentMedia.HasSession)
        {
            if (IsVisible) Hide();
        }
        else
        {
            if (!IsVisible) Show();
        }
    }

    private void UpdateRestOpacity()
    {
        double targetOpacity = _isExpanded ? 1.0 : _settings.RestOpacity;
        IslandShell.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(180)));
    }

    private void UpdateInnerClip()
    {
        double w = Math.Max(0, IslandShell.ActualWidth - 2);
        double h = Math.Max(0, IslandShell.ActualHeight - 2);
        InnerClipGeometry.Rect = new Rect(0, 0, w, h);
    }

    private void SetExpanded(bool expand, bool animate = true)
    {
        if (_isExpanded == expand && animate)
            return;

        _isExpanded = expand;
        double targetW = expand ? ExpandedWidth : CollapsedWidth;
        double targetH = expand ? ExpandedHeight : CollapsedHeight;
        double targetOpacity = expand ? 1.0 : _settings.RestOpacity;

        if (expand)
        {
            RefreshVolume(showToastIfCollapsed: false);
            ExpandedLayer.Visibility = Visibility.Visible;
        }
        else
        {
            CollapsedLayer.Visibility = Visibility.Visible;
        }

        if (!animate)
        {
            IslandShell.Width = targetW;
            IslandShell.Height = targetH;
            IslandShell.Opacity = targetOpacity;
            CollapsedLayer.Opacity = expand ? 0 : 1;
            CollapsedLayer.Visibility = expand ? Visibility.Collapsed : Visibility.Visible;
            ExpandedLayer.Opacity = expand ? 1 : 0;
            ExpandedLayer.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            UpdateProgressBars();
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(220);

        IslandShell.BeginAnimation(WidthProperty, new DoubleAnimation(targetW, duration) { EasingFunction = ease });
        IslandShell.BeginAnimation(HeightProperty, new DoubleAnimation(targetH, duration) { EasingFunction = ease });
        IslandShell.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(180)));

        var collapsedAnim = new DoubleAnimation(expand ? 0 : 1, TimeSpan.FromMilliseconds(expand ? 110 : 190));
        collapsedAnim.Completed += (_, _) =>
        {
            if (_isExpanded) CollapsedLayer.Visibility = Visibility.Collapsed;
        };
        CollapsedLayer.BeginAnimation(OpacityProperty, collapsedAnim);

        var expandedAnim = new DoubleAnimation(expand ? 1 : 0, TimeSpan.FromMilliseconds(expand ? 200 : 110));
        expandedAnim.Completed += (_, _) =>
        {
            if (!_isExpanded) ExpandedLayer.Visibility = Visibility.Collapsed;
        };
        ExpandedLayer.BeginAnimation(OpacityProperty, expandedAnim);

        UpdateProgressBars();
    }

    private void OnSmtcStateChanged(TrackMediaState state)
    {
        Dispatcher.Invoke(() =>
        {
            _smtcMedia = state;
            ResolveAndApplyActiveMedia();
        });
    }

    private void OnSpotifyBridgeStateChanged(TrackMediaState? state)
    {
        Dispatcher.Invoke(() =>
        {
            _spotifyBridgeMedia = state;
            ResolveAndApplyActiveMedia();
        });
    }

    private void ResolveAndApplyActiveMedia()
    {
        TrackMediaState chosen;
        if (_settings.SpotifyOnlyMode)
        {
            if (_spotifyBridgeMedia is not null)
            {
                chosen = _spotifyBridgeMedia;
            }
            else if (_smtcMedia.HasSession && _smtcMedia.SourceAppId.Contains("spotify", StringComparison.OrdinalIgnoreCase))
            {
                chosen = _smtcMedia;
            }
            else
            {
                chosen = new TrackMediaState
                {
                    HasSession = false,
                    Title = "Spotify Web",
                    Artist = "Abra o Spotify Web no navegador",
                    SourceDisplayName = "Spotify Web",
                    AvailableSessions = _smtcMedia.AvailableSessions
                };
            }
        }
        else
        {
            chosen = _spotifyBridgeMedia is not null && (!_smtcMedia.HasSession || _spotifyBridgeMedia.IsPlaying)
                ? _spotifyBridgeMedia
                : _smtcMedia;
        }

        ApplyMediaStateToUi(chosen);
    }

    private void ApplyMediaStateToUi(TrackMediaState state)
    {
        bool sourceChanged = !string.Equals(_currentMedia.SourceAppId, state.SourceAppId, StringComparison.OrdinalIgnoreCase);
        _currentMedia = state;

        CollapsedTitleText.Text = state.HasSession ? state.Title : state.Title;
        CollapsedArtistText.Text = state.HasSession ? state.Artist : state.Artist;
        ExpandedTitleText.Text = state.Title;
        ExpandedArtistText.Text = state.Artist;
        SourceBadgeText.Text = string.IsNullOrWhiteSpace(state.SourceDisplayName) ? "Mídia" : state.SourceDisplayName;

        bool hasMultiplePlayers = !state.IsFromSpotifyBridge && state.AvailableSessions.Count > 1;
        if (hasMultiplePlayers)
        {
            SourceCountText.Text = $"• {state.SelectedSessionIndex + 1}/{state.AvailableSessions.Count} ▾";
            SourceCountText.Visibility = Visibility.Visible;
            CyclePlayerButton.Visibility = Visibility.Visible;
        }
        else
        {
            SourceCountText.Text = string.Empty;
            SourceCountText.Visibility = Visibility.Collapsed;
            CyclePlayerButton.Visibility = Visibility.Collapsed;
        }

        PlayPauseIcon.Data = state.IsPlaying ? PauseGeometry : PlayGeometry;
        NextButton.IsEnabled = state.HasSession && state.CanSkipNext;
        PrevButton.IsEnabled = state.HasSession && state.CanSkipPrevious;
        PlayPauseButton.IsEnabled = state.HasSession;
        ShuffleButton.IsEnabled = state.IsFromSpotifyBridge;
        RepeatButton.IsEnabled = state.IsFromSpotifyBridge;
        UpdateShuffleAndRepeatVisuals();
        SeekTrackHitArea.Cursor = state.CanSeek ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;
        SeekThumb.Visibility = state.CanSeek ? Visibility.Visible : Visibility.Collapsed;

        if (state.ThumbnailBytes is not null && state.ThumbnailBytes.Length > 0)
        {
            _lastThumbUrl = null;
            UpdateAlbumArtAndAccent(state.ThumbnailBytes);
        }
        else if (!string.IsNullOrWhiteSpace(state.ThumbnailUrl))
        {
            _ = LoadAlbumArtFromUrlAsync(state.ThumbnailUrl);
        }
        else
        {
            _lastThumbUrl = null;
            UpdateAlbumArtAndAccent(null);
        }

        UpdateProgressBars();
        UpdateEqualizerState(state.IsPlaying && state.HasSession);
        UpdateAutoHideVisibility();

        if (state.IsFromSpotifyBridge && state.HasSpotifyVolume && _searchBridge.IsExtensionConnected)
        {
            if (!_isDraggingVolume && DateTime.UtcNow >= _spotifyVolumeHoldUntilUtc)
            {
                if (state.SpotifyVolume > 0.01f)
                    _lastKnownNonZeroSpotifyVolume = state.SpotifyVolume;

                _currentVolume = new VolumeSnapshot(
                    state.SpotifyVolume,
                    state.IsSpotifyMuted,
                    "Spotify",
                    IsPerApp: true,
                    IsAvailable: true);
                ApplyVolumeToUi(_currentVolume, showToastIfCollapsed: false);
            }
        }
        else if (sourceChanged)
        {
            RefreshVolume(showToastIfCollapsed: false);
        }

        SyncTrayState();
    }

    private async Task LoadAlbumArtFromUrlAsync(string url)
    {
        if (string.Equals(_lastThumbUrl, url, StringComparison.OrdinalIgnoreCase))
            return;

        _lastThumbUrl = url;
        try
        {
            byte[] bytes = await ArtworkHttpClient.GetByteArrayAsync(url);
            if (!string.Equals(_lastThumbUrl, url, StringComparison.OrdinalIgnoreCase))
                return;

            Dispatcher.Invoke(() => UpdateAlbumArtAndAccent(bytes));
        }
        catch { }
    }

    private void TriggerPlayPause()
    {
        if (_currentMedia.IsFromSpotifyBridge)
            _searchBridge.SendPlaybackCommand("playpause");
        else
            _ = _smtcService.TogglePlayPauseAsync();
    }

    private void TriggerSkipNext()
    {
        if (_currentMedia.IsFromSpotifyBridge)
            _searchBridge.SendPlaybackCommand("next");
        else
            _ = _smtcService.SkipNextAsync();
    }

    private void TriggerSkipPrevious()
    {
        if (_currentMedia.IsFromSpotifyBridge)
            _searchBridge.SendPlaybackCommand("prev");
        else
            _ = _smtcService.SkipPreviousAsync();
    }

    private void UpdateAlbumArtAndAccent(byte[]? thumbBytes)
    {
        if (BytesEqual(_lastThumbBytes, thumbBytes))
            return;

        _lastThumbBytes = thumbBytes;

        if (thumbBytes is null || thumbBytes.Length == 0)
        {
            MiniAlbumArt.Source = null;
            ExpandedAlbumArt.Source = null;
            MiniFallbackIcon.Visibility = Visibility.Visible;
            ExpandedFallbackIcon.Visibility = Visibility.Visible;
            AnimateAccentColor(ColorExtractor.DefaultAccent);
            return;
        }

        try
        {
            using var ms = new MemoryStream(thumbBytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 128;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();

            MiniAlbumArt.Source = bitmap;
            ExpandedAlbumArt.Source = bitmap;
            MiniFallbackIcon.Visibility = Visibility.Collapsed;
            ExpandedFallbackIcon.Visibility = Visibility.Collapsed;

            var accent = ColorExtractor.ExtractAccentColor(thumbBytes);
            AnimateAccentColor(accent);
        }
        catch
        {
            MiniAlbumArt.Source = null;
            ExpandedAlbumArt.Source = null;
            MiniFallbackIcon.Visibility = Visibility.Visible;
            ExpandedFallbackIcon.Visibility = Visibility.Visible;
            AnimateAccentColor(ColorExtractor.DefaultAccent);
        }
    }

    private void AnimateAccentColor(WpfColor accent)
    {
        _currentAccent = accent;
        var dur = TimeSpan.FromMilliseconds(420);

        GlowColorPrimary.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(WpfColor.FromArgb(0x62, accent.R, accent.G, accent.B), dur));
        GlowColorSecondary.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(WpfColor.FromArgb(0x22, accent.R, accent.G, accent.B), dur));
        BorderMidStop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(WpfColor.FromArgb(0x3E, accent.R, accent.G, accent.B), dur));

        var accentAnim = new ColorAnimation(accent, dur);
        SeekAccentBrush.BeginAnimation(SolidColorBrush.ColorProperty, accentAnim);
        VolumeAccentBrush.BeginAnimation(SolidColorBrush.ColorProperty, accentAnim);
        PlayButtonAccentBrush.BeginAnimation(SolidColorBrush.ColorProperty, accentAnim);
        MiniProgressBrush.BeginAnimation(SolidColorBrush.ColorProperty, accentAnim);
        ToastAccentBrush.BeginAnimation(SolidColorBrush.ColorProperty, accentAnim);
        EqBrush1.BeginAnimation(SolidColorBrush.ColorProperty, accentAnim);
        EqBrush2.BeginAnimation(SolidColorBrush.ColorProperty, accentAnim);
        EqBrush3.BeginAnimation(SolidColorBrush.ColorProperty, accentAnim);
        SearchIconAccentBrush.BeginAnimation(SolidColorBrush.ColorProperty, accentAnim);
        SearchBorderAccentBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(WpfColor.FromArgb(0x99, accent.R, accent.G, accent.B), dur));

        double luminance = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255.0;
        PlayPauseIcon.Fill = new SolidColorBrush(luminance > 0.56 ? WpfColor.FromRgb(13, 16, 23) : WpfColor.FromRgb(255, 255, 255));
        UpdateShuffleAndRepeatVisuals();
    }

    private void UpdateShuffleAndRepeatVisuals()
    {
        var inactiveBrush = new SolidColorBrush(WpfColor.FromRgb(142, 153, 173));
        var activeBrush = new SolidColorBrush(_currentAccent);
        var activeBg = new SolidColorBrush(WpfColor.FromArgb(0x36, _currentAccent.R, _currentAccent.G, _currentAccent.B));

        bool shuffleOn = _currentMedia.IsShuffle;
        ShuffleButton.Background = shuffleOn ? activeBg : System.Windows.Media.Brushes.Transparent;
        ShuffleIconPath.Fill = shuffleOn ? activeBrush : inactiveBrush;
        ShuffleActiveDot.Fill = activeBrush;
        ShuffleActiveDot.Width = 4;
        ShuffleActiveDot.Height = 4;
        ShuffleActiveDot.Visibility = shuffleOn ? Visibility.Visible : Visibility.Collapsed;
        ShuffleButton.ToolTip = shuffleOn ? "Ordem aleatória: ATIVADA" : "Ordem aleatória: Desativada";

        string repeatMode = _currentMedia.RepeatMode ?? "off";
        bool repeatOn = repeatMode is "all" or "one";
        RepeatButton.Background = repeatOn ? activeBg : System.Windows.Media.Brushes.Transparent;
        RepeatIconPath.Data = repeatMode == "one" ? RepeatOneGeometry : RepeatAllGeometry;
        RepeatIconPath.Fill = repeatOn ? activeBrush : inactiveBrush;
        RepeatActiveDot.Fill = activeBrush;
        RepeatActiveDot.Width = 4;
        RepeatActiveDot.Height = 4;
        RepeatActiveDot.Visibility = repeatOn ? Visibility.Visible : Visibility.Collapsed;
        RepeatButton.ToolTip = repeatMode switch
        {
            "one" => "Repetir: UMA MÚSICA (ativado)",
            "all" => "Repetir: LISTA (ativado)",
            _ => "Repetir: Desativado"
        };
    }

    private void UpdateEqualizerState(bool playing)
    {
        if (playing)
        {
            if (!_eqTimer.IsEnabled) _eqTimer.Start();
        }
        else
        {
            _eqTimer.Stop();
            AnimateBarHeight(EqBar1, 4);
            AnimateBarHeight(EqBar2, 4);
            AnimateBarHeight(EqBar3, 4);
        }
    }

    private void EqTimer_Tick(object? sender, EventArgs e)
    {
        if (!_currentMedia.IsPlaying || _isExpanded)
            return;

        AnimateBarHeight(EqBar1, _eqRandom.Next(4, 15));
        AnimateBarHeight(EqBar2, _eqRandom.Next(6, 16));
        AnimateBarHeight(EqBar3, _eqRandom.Next(4, 14));
    }

    private static void AnimateBarHeight(Border bar, double height)
    {
        bar.BeginAnimation(HeightProperty, new DoubleAnimation(height, TimeSpan.FromMilliseconds(130)));
    }

    private void ProgressTimer_Tick(object? sender, EventArgs e)
    {
        UpdateProgressBars();

        _volumePollCounter++;
        if (_isExpanded && !_isDraggingVolume && _volumePollCounter >= 4)
        {
            _volumePollCounter = 0;
            RefreshVolume(showToastIfCollapsed: false);
        }

        // Reinforce HWND_TOPMOST every ~800ms (without stealing focus) so Borderless games like LoL don't push behind
        _topmostReinforceCounter++;
        if (_topmostReinforceCounter >= 2)
        {
            _topmostReinforceCounter = 0;
            ReinforceTopmost();
        }
    }

    private void UpdateProgressBars()
    {
        var duration = _currentMedia.Duration;
        if (duration <= TimeSpan.Zero)
        {
            PositionTimeText.Text = "0:00";
            DurationTimeText.Text = "0:00";
            SeekTrackFill.Width = 0;
            SeekThumb.Margin = new Thickness(-5, 0, 0, 0);
            MiniProgressFill.Width = 0;
            return;
        }

        double ratio = _isDraggingSeek
            ? _seekPreviewRatio
            : Math.Clamp(_currentMedia.EstimatedPosition.TotalSeconds / duration.TotalSeconds, 0, 1);

        TimeSpan displayPos = TimeSpan.FromSeconds(duration.TotalSeconds * ratio);
        PositionTimeText.Text = FormatTime(displayPos);
        DurationTimeText.Text = FormatTime(duration);

        double trackWidth = SeekTrackHitArea.ActualWidth;
        if (trackWidth > 0)
        {
            double fillW = trackWidth * ratio;
            SeekTrackFill.Width = fillW;
            SeekThumb.Margin = new Thickness(fillW - 5, 0, 0, 0);
        }

        double miniMax = Math.Max(0, CollapsedWidth - 42);
        MiniProgressFill.Width = miniMax * ratio;
    }

    private bool UseSpotifyWebVolume =>
        _currentMedia.IsFromSpotifyBridge &&
        _currentMedia.HasSpotifyVolume &&
        _searchBridge.IsExtensionConnected;

    private void RefreshVolume(bool showToastIfCollapsed)
    {
        if (UseSpotifyWebVolume)
        {
            if (DateTime.UtcNow < _spotifyVolumeHoldUntilUtc)
                return;

            if (_currentMedia.SpotifyVolume > 0.01f)
                _lastKnownNonZeroSpotifyVolume = _currentMedia.SpotifyVolume;

            _currentVolume = new VolumeSnapshot(
                _currentMedia.SpotifyVolume,
                _currentMedia.IsSpotifyMuted,
                "Spotify",
                IsPerApp: true,
                IsAvailable: true);
            ApplyVolumeToUi(_currentVolume, showToastIfCollapsed);
            return;
        }

        _currentVolume = _volumeService.GetVolume(_currentMedia.SourceAppId, _settings.SpotifyOnlyMode);
        ApplyVolumeToUi(_currentVolume, showToastIfCollapsed);
    }

    private void AdjustVolumeBy(float delta)
    {
        if (UseSpotifyWebVolume)
        {
            float baseLevel = _currentVolume.IsAvailable
                ? (_currentVolume.IsMuted && delta > 0 ? 0f : _currentVolume.Level)
                : _currentMedia.SpotifyVolume;
            float target = Math.Clamp(MathF.Round((baseLevel + delta) * 100f) / 100f, 0f, 1f);
            if (target > 0.01f)
                _lastKnownNonZeroSpotifyVolume = target;

            _spotifyVolumeHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
            _currentVolume = new VolumeSnapshot(target, target <= 0.001f, "Spotify", IsPerApp: true, IsAvailable: true);
            _searchBridge.SendVolumeCommand(target);
            ApplyVolumeToUi(_currentVolume, showToastIfCollapsed: true);
            return;
        }

        _currentVolume = _volumeService.AdjustVolume(_currentMedia.SourceAppId, delta, _settings.SpotifyOnlyMode);
        ApplyVolumeToUi(_currentVolume, showToastIfCollapsed: true);
    }

    private void ToggleMute()
    {
        if (UseSpotifyWebVolume)
        {
            bool nextMuted = !_currentVolume.IsMuted;
            float displayLevel = nextMuted
                ? 0f
                : (_currentVolume.Level > 0.01f ? _currentVolume.Level : _lastKnownNonZeroSpotifyVolume);

            _spotifyVolumeHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
            _currentVolume = new VolumeSnapshot(displayLevel, nextMuted, "Spotify", IsPerApp: true, IsAvailable: true);
            _searchBridge.SendMuteToggleCommand();
            ApplyVolumeToUi(_currentVolume, showToastIfCollapsed: true);
            return;
        }

        _currentVolume = _volumeService.ToggleMute(_currentMedia.SourceAppId, _settings.SpotifyOnlyMode);
        ApplyVolumeToUi(_currentVolume, showToastIfCollapsed: true);
    }

    private void ApplyVolumeToUi(VolumeSnapshot snapshot, bool showToastIfCollapsed)
    {
        double trackW = VolumeTrackHitArea.Width;

        if (!snapshot.IsAvailable)
        {
            VolumePercentText.Text = "--";
            VolumeTrackFill.Width = 0;
            VolumeThumb.Margin = new Thickness(-2, 0, 0, 0);
            VolumeIconPath.Data = VolumeMutedGeometry;
            VolumeCluster.Opacity = 0.55;
            VolumeCluster.ToolTip = $"Nenhuma sessão de áudio ativa para {snapshot.TargetName}\nO volume do sistema não será alterado";

            if (showToastIfCollapsed && !_isExpanded)
            {
                ToastVolumeLabel.Text = $"{snapshot.TargetName} (sem áudio)";
                ToastVolumePercent.Text = "--";
                ToastVolumeFill.Width = 0;

                CollapsedTrackPanel.Visibility = Visibility.Collapsed;
                CollapsedVolumeToast.Visibility = Visibility.Visible;
                _volumeToastTimer.Stop();
                _volumeToastTimer.Start();
            }
            return;
        }

        VolumeCluster.Opacity = 1.0;
        float effectiveLevel = snapshot.IsMuted ? 0f : snapshot.Level;
        int pct = (int)Math.Round(snapshot.Level * 100f);

        VolumePercentText.Text = snapshot.IsMuted ? "Mudo" : $"{pct}%";
        double fillW = trackW * effectiveLevel;
        VolumeTrackFill.Width = fillW;
        VolumeThumb.Margin = new Thickness(Math.Clamp(fillW - 5, -2, trackW - 8), 0, 0, 0);

        if (snapshot.IsMuted || snapshot.Level <= 0.005f)
            VolumeIconPath.Data = VolumeMutedGeometry;
        else if (snapshot.Level < 0.5f)
            VolumeIconPath.Data = VolumeLowGeometry;
        else
            VolumeIconPath.Data = VolumeHighGeometry;

        VolumeCluster.ToolTip = $"Volume exclusivo de {snapshot.TargetName}: {(snapshot.IsMuted ? "Mudo" : $"{pct}%")}\nScroll do mouse ajusta • Clique do meio muta";

        if (showToastIfCollapsed && !_isExpanded)
        {
            ToastVolumeLabel.Text = snapshot.IsMuted ? $"{snapshot.TargetName} (Mudo)" : $"Vol · {snapshot.TargetName}";
            ToastVolumePercent.Text = snapshot.IsMuted ? "0%" : $"{pct}%";
            ToastVolumeFill.Width = 148 * effectiveLevel;

            CollapsedTrackPanel.Visibility = Visibility.Collapsed;
            CollapsedVolumeToast.Visibility = Visibility.Visible;
            _volumeToastTimer.Stop();
            _volumeToastTimer.Start();
        }
    }

    private void UpdatePinVisual()
    {
        PinIconPath.Fill = _settings.PinnedExpanded
            ? new SolidColorBrush(_currentAccent)
            : new SolidColorBrush(WpfColor.FromRgb(142, 153, 173));
        PinButton.ToolTip = _settings.PinnedExpanded ? "Desafixar (recolher ao sair)" : "Manter expandido";
    }

    private void SyncTrayState()
    {
        string? nowPlaying = _currentMedia.HasSession ? $"{_currentMedia.Title} — {_currentMedia.Artist}" : null;
        _trayService.UpdateState(IsVisible, _settings, nowPlaying, _currentMedia.AvailableSessions);
    }

    // ===================== INTERACTION HANDLERS =====================

    private void IslandShell_MouseEnter(object sender, WpfMouseEventArgs e)
    {
        _collapseTimer.Stop();
        SetExpanded(true);
    }

    private void IslandShell_MouseLeave(object sender, WpfMouseEventArgs e)
    {
        if (!_settings.PinnedExpanded && !_isDraggingWindow && !_isDraggingSeek && !_isDraggingVolume && !_isMenuOpen && !_isSearchOpen)
        {
            _collapseTimer.Stop();
            _collapseTimer.Start();
        }
    }

    private void IslandShell_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_isSearchOpen)
        {
            double nextOffset = SearchResultsScrollViewer.VerticalOffset - (e.Delta * 0.45);
            SearchResultsScrollViewer.ScrollToVerticalOffset(Math.Max(0, nextOffset));
            e.Handled = true;
            return;
        }

        float step = e.Delta > 0 ? 0.05f : -0.05f;
        AdjustVolumeBy(step);
        e.Handled = true;
    }

    private void IslandShell_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle)
        {
            ToggleMute();
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            OpenPillContextMenu();
            e.Handled = true;
        }
    }

    private void IslandShell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveControl(e.OriginalSource as DependencyObject))
            return;

        _isDraggingWindow = true;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _dragStartLeft = Left;
        _dragStartTop = Top;
        IslandShell.CaptureMouse();
        e.Handled = true;
    }

    private void IslandShell_MouseMove(object sender, WpfMouseEventArgs e)
    {
        if (!_isDraggingWindow)
            return;

        var currentScreen = PointToScreen(e.GetPosition(this));
        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        double dx = (currentScreen.X - _dragStartScreen.X) / dpiX;
        double dy = (currentScreen.Y - _dragStartScreen.Y) / dpiY;

        Left = _dragStartLeft + dx;
        Top = _dragStartTop + dy;
    }

    private void IslandShell_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingWindow)
            return;

        _isDraggingWindow = false;
        IslandShell.ReleaseMouseCapture();

        // Soft magnetic snap to top-center when dropped close to it
        double centerLeft = Math.Round((SystemParameters.PrimaryScreenWidth - Width) / 2.0);
        if (Math.Abs(Left - centerLeft) < 28 && Top < 36)
        {
            Left = centerLeft;
            Top = 4;
        }

        ClampPositionToScreens();
        _settings.WindowLeft = Left;
        _settings.WindowTop = Top;
        SettingsService.Save(_settings);
    }

    // ===================== PLAYBACK & UTILITY BUTTONS =====================

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) => TriggerPlayPause();
    private void NextButton_Click(object sender, RoutedEventArgs e) => TriggerSkipNext();
    private void PrevButton_Click(object sender, RoutedEventArgs e) => TriggerSkipPrevious();
    private void ShuffleButton_Click(object sender, RoutedEventArgs e) => _searchBridge.SendPlaybackCommand("shuffle");
    private void RepeatButton_Click(object sender, RoutedEventArgs e) => _searchBridge.SendPlaybackCommand("repeat");
    private void MuteButton_Click(object sender, RoutedEventArgs e) => ToggleMute();
    private void HideButton_Click(object sender, RoutedEventArgs e) => ToggleWidgetVisibility();
    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettingsWindow();
    private void SearchButton_Click(object sender, RoutedEventArgs e) => OpenInlineSearch();
    private void SearchCloseButton_Click(object sender, RoutedEventArgs e) => CloseInlineSearch();
    private void SearchSubmitButton_Click(object sender, RoutedEventArgs e) => SubmitInlineSearch();
    private void SourceSwitcherButton_Click(object sender, RoutedEventArgs e) => OpenPlayerPickerMenu();

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        if (_isSearchOpen)
            CloseInlineSearch();
    }

    private void OpenInlineSearch()
    {
        if (!IsVisible)
        {
            _userHidWidget = false;
            Show();
            ClampPositionToScreens();
            SyncTrayState();
        }

        _collapseTimer.Stop();
        if (!_isExpanded)
            SetExpanded(true, animate: true);

        _isSearchOpen = true;
        SetNoActivate(false);

        SearchPlaceholderText.Text = "Pesquisar música no Spotify...";
        ClearSearchResults();
        ShowSearchStatus(
            _searchBridge.IsExtensionConnected
                ? "Digite o nome da música ou artista..."
                : "Extensão do navegador não conectada",
            showSettingsButton: !_searchBridge.IsExtensionConnected);

        SearchOverlayBorder.Visibility = Visibility.Visible;
        SearchResultsLayer.Visibility = Visibility.Visible;

        double targetWidth = ExpandedWidth - 30;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        SearchOverlayBorder.BeginAnimation(WidthProperty, new DoubleAnimation(28, targetWidth, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        ExpandedHeaderContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)));
        PlaybackBottomLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)));
        PlaybackBottomLayer.IsHitTestVisible = false;
        SearchResultsLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(200)));

        Activate();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            SearchTextBox.Focus();
            Keyboard.Focus(SearchTextBox);
            SearchTextBox.SelectAll();
        });
    }

    private void CloseInlineSearch()
    {
        if (!_isSearchOpen)
            return;

        _isSearchOpen = false;
        _searchDebounceTimer.Stop();
        _searchCts?.Cancel();
        SetNoActivate(true);

        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var barAnim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease };
        barAnim.Completed += (_, _) =>
        {
            if (!_isSearchOpen)
            {
                SearchOverlayBorder.Visibility = Visibility.Collapsed;
                SearchResultsLayer.Visibility = Visibility.Collapsed;
                SearchTextBox.Clear();
                ClearSearchResults();
            }
        };

        SearchOverlayBorder.BeginAnimation(WidthProperty, barAnim);
        SearchResultsLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)));
        ExpandedHeaderContent.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)));
        PlaybackBottomLayer.IsHitTestVisible = true;
        PlaybackBottomLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)));

        if (!_settings.PinnedExpanded && !IslandShell.IsMouseOver)
        {
            _collapseTimer.Stop();
            _collapseTimer.Start();
        }
    }

    private void SubmitInlineSearch()
    {
        string query = SearchTextBox.Text.Trim();
        if (string.IsNullOrEmpty(query))
        {
            CloseInlineSearch();
            return;
        }

        // If results for this exact query are already listed, Enter plays the highlighted result immediately
        if (_searchResults.Count > 0 &&
            string.Equals(query, _lastCompletedSearchQuery, StringComparison.OrdinalIgnoreCase))
        {
            int idx = _selectedSearchIndex >= 0 && _selectedSearchIndex < _searchResults.Count ? _selectedSearchIndex : 0;
            PlaySelectedSearchResult(_searchResults[idx]);
            return;
        }

        _searchDebounceTimer.Stop();
        _ = ExecuteInlineSearchAsync(query);
    }

    private async Task ExecuteInlineSearchAsync(string rawQuery)
    {
        string query = rawQuery.Trim();
        if (string.IsNullOrEmpty(query) || !_isSearchOpen)
            return;

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        ClearSearchResults();
        ShowSearchStatus("Buscando no Spotify...", showSettingsButton: false);

        var response = await _searchBridge.SearchTracksAsync(query, ct);
        if (ct.IsCancellationRequested || !_isSearchOpen)
            return;

        if (!response.ExtensionConnected)
        {
            ShowSearchStatus("Extensão não conectada (ative para buscar sem sair do jogo)", showSettingsButton: true);
            return;
        }

        if (!string.IsNullOrWhiteSpace(response.ErrorMessage))
        {
            ShowSearchStatus(response.ErrorMessage, showSettingsButton: false);
            return;
        }

        if (response.Items.Count == 0)
        {
            ShowSearchStatus("Nenhuma música encontrada (deixe o Spotify Web aberto em uma aba)", showSettingsButton: false);
            return;
        }

        _lastCompletedSearchQuery = query;
        RenderSearchResults(response.Items);
    }

    private void RenderSearchResults(IReadOnlyList<SearchResultItem> items)
    {
        SearchResultsPanel.Children.Clear();
        _searchResults = [.. items];
        _searchResultRows = [];
        _selectedSearchIndex = items.Count > 0 ? 0 : -1;
        SearchStatusPanel.Visibility = Visibility.Collapsed;
        SearchResultsScrollViewer.ScrollToVerticalOffset(0);

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            int rowIndex = i;

            var rowBorder = new Border
            {
                Height = 26,
                CornerRadius = new CornerRadius(7),
                Margin = new Thickness(0, 1, 0, 1),
                Padding = new Thickness(5, 0, 7, 0),
                Background = System.Windows.Media.Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Proportional compact cover thumbnail (20x20)
            var thumbBorder = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(WpfColor.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Center
            };

            var thumbGrid = new Grid();
            thumbGrid.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M12,3V13.55C11.41,13.21 10.73,13 10,13A4,4 0 0,0 6,17A4,4 0 0,0 10,21A4,4 0 0,0 14,17V7H18V3H12Z"),
                Fill = new SolidColorBrush(WpfColor.FromRgb(145, 158, 182)),
                Width = 10,
                Height = 10,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (!string.IsNullOrWhiteSpace(item.ArtworkUrl))
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(item.ArtworkUrl, UriKind.Absolute);
                    bmp.DecodePixelWidth = 40;
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.EndInit();

                    var img = new WpfImage
                    {
                        Source = bmp,
                        Stretch = Stretch.UniformToFill
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    thumbGrid.Children.Add(img);
                }
                catch { }
            }

            thumbBorder.Child = thumbGrid;
            Grid.SetColumn(thumbBorder, 0);

            // Title · Artist proportional single line
            var textBlock = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            textBlock.Inlines.Add(new Run(item.Title)
            {
                Foreground = new SolidColorBrush(WpfColor.FromRgb(244, 247, 252)),
                FontSize = 11.2,
                FontWeight = FontWeights.SemiBold
            });
            if (!string.IsNullOrWhiteSpace(item.Artist))
            {
                textBlock.Inlines.Add(new Run($"  ·  {item.Artist}")
                {
                    Foreground = new SolidColorBrush(WpfColor.FromRgb(146, 160, 184)),
                    FontSize = 10.5
                });
            }
            Grid.SetColumn(textBlock, 1);

            // Mini Play glyph
            var playGlyph = new System.Windows.Shapes.Path
            {
                Data = PlayGeometry,
                Width = 8,
                Height = 8,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(WpfColor.FromRgb(138, 152, 178))
            };
            Grid.SetColumn(playGlyph, 2);

            rowGrid.Children.Add(thumbBorder);
            rowGrid.Children.Add(textBlock);
            rowGrid.Children.Add(playGlyph);
            rowBorder.Child = rowGrid;
            rowBorder.Tag = playGlyph;

            rowBorder.MouseEnter += (_, _) =>
            {
                _selectedSearchIndex = rowIndex;
                UpdateSearchRowHighlights();
            };

            rowBorder.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                PlaySelectedSearchResult(item);
            };

            _searchResultRows.Add(rowBorder);
            SearchResultsPanel.Children.Add(rowBorder);
        }

        UpdateSearchRowHighlights();
    }

    private void UpdateSearchRowHighlights()
    {
        for (int i = 0; i < _searchResultRows.Count; i++)
        {
            var row = _searchResultRows[i];
            bool selected = i == _selectedSearchIndex;
            row.Background = selected
                ? new SolidColorBrush(WpfColor.FromArgb(0x28, _currentAccent.R, _currentAccent.G, _currentAccent.B))
                : System.Windows.Media.Brushes.Transparent;

            if (row.Tag is System.Windows.Shapes.Path playGlyph)
            {
                playGlyph.Fill = selected
                    ? new SolidColorBrush(_currentAccent)
                    : new SolidColorBrush(WpfColor.FromRgb(126, 140, 166));
            }
        }
    }

    private void PlaySelectedSearchResult(SearchResultItem item)
    {
        _searchBridge.PlayTrack(item);
        CloseInlineSearch();
    }

    private void ClearSearchResults()
    {
        SearchResultsPanel.Children.Clear();
        _searchResults.Clear();
        _searchResultRows.Clear();
        _selectedSearchIndex = -1;
        _lastCompletedSearchQuery = string.Empty;
    }

    private void ShowSearchStatus(string message, bool showSettingsButton)
    {
        SearchStatusText.Text = message;
        SearchOpenSettingsButton.Visibility = showSettingsButton ? Visibility.Visible : Visibility.Collapsed;
        SearchStatusPanel.Visibility = Visibility.Visible;
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string text = SearchTextBox.Text;
        SearchPlaceholderText.Visibility = string.IsNullOrEmpty(text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        _searchDebounceTimer.Stop();
        if (!_isSearchOpen)
            return;

        if (string.IsNullOrWhiteSpace(text))
        {
            _searchCts?.Cancel();
            ClearSearchResults();
            ShowSearchStatus(
                _searchBridge.IsExtensionConnected
                    ? "Digite o nome da música ou artista..."
                    : "Extensão do navegador não conectada",
                showSettingsButton: !_searchBridge.IsExtensionConnected);
            return;
        }

        if (text.Trim().Length >= 2)
        {
            _searchDebounceTimer.Start();
        }
    }

    private void SearchTextBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Down && _searchResults.Count > 0)
        {
            e.Handled = true;
            _selectedSearchIndex = (_selectedSearchIndex + 1) % _searchResults.Count;
            UpdateSearchRowHighlights();
            EnsureSearchRowVisible(_selectedSearchIndex);
        }
        else if (e.Key == Key.Up && _searchResults.Count > 0)
        {
            e.Handled = true;
            _selectedSearchIndex = _selectedSearchIndex <= 0 ? _searchResults.Count - 1 : _selectedSearchIndex - 1;
            UpdateSearchRowHighlights();
            EnsureSearchRowVisible(_selectedSearchIndex);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SubmitInlineSearch();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseInlineSearch();
        }
    }

    private void EnsureSearchRowVisible(int index)
    {
        if (index < 0 || index >= _searchResultRows.Count)
            return;

        double rowTop = index * 28.0;
        double rowBottom = rowTop + 28.0;
        double viewportTop = SearchResultsScrollViewer.VerticalOffset;
        double viewportBottom = viewportTop + SearchResultsScrollViewer.ViewportHeight;

        if (rowTop < viewportTop)
            SearchResultsScrollViewer.ScrollToVerticalOffset(rowTop);
        else if (rowBottom > viewportBottom)
            SearchResultsScrollViewer.ScrollToVerticalOffset(Math.Max(0, rowBottom - SearchResultsScrollViewer.ViewportHeight));
    }
    private void CyclePlayerButton_Click(object sender, RoutedEventArgs e) => _ = SwitchToNextPlayerAsync();

    private async Task SwitchToNextPlayerAsync()
    {
        var switched = await _smtcService.CycleNextSessionAsync();
        if (switched is not null)
        {
            Dispatcher.Invoke(() => RefreshVolume(showToastIfCollapsed: false));
        }
    }

    private void OpenPlayerPickerMenu()
    {
        var sessions = _currentMedia.AvailableSessions;
        var menu = new ContextMenu();
        _isMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _isMenuOpen = false;
            if (!_settings.PinnedExpanded && !IslandShell.IsMouseOver)
            {
                _collapseTimer.Stop();
                _collapseTimer.Start();
            }
        };

        if (sessions.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "Nenhum player detectado", IsEnabled = false });
        }
        else
        {
            foreach (var session in sessions)
            {
                string glyph = session.IsPlaying ? "▶" : "⏸";
                string shortTitle = session.Title.Length > 34 ? session.Title[..31] + "..." : session.Title;
                string key = session.Key;
                var item = new MenuItem
                {
                    Header = $"{glyph}  {session.SourceDisplayName} — {shortTitle}",
                    IsCheckable = true,
                    IsChecked = session.IsSelected
                };
                item.Click += (_, _) => _ = _smtcService.SelectSessionAsync(key);
                menu.Items.Add(item);
            }
        }

        menu.PlacementTarget = SourceSwitcherButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.PinnedExpanded = !_settings.PinnedExpanded;
        SettingsService.Save(_settings);
        UpdatePinVisual();
        SyncTrayState();
    }

    // ===================== SEEK SLIDER =====================

    private void SeekTrack_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_currentMedia.CanSeek || _currentMedia.Duration <= TimeSpan.Zero)
            return;

        _isDraggingSeek = true;
        SeekTrackHitArea.CaptureMouse();
        UpdateSeekFromMouse(e.GetPosition(SeekTrackHitArea).X);
        e.Handled = true;
    }

    private void SeekTrack_MouseMove(object sender, WpfMouseEventArgs e)
    {
        if (!_isDraggingSeek)
            return;

        UpdateSeekFromMouse(e.GetPosition(SeekTrackHitArea).X);
    }

    private void SeekTrack_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSeek)
            return;

        _isDraggingSeek = false;
        SeekTrackHitArea.ReleaseMouseCapture();
        UpdateSeekFromMouse(e.GetPosition(SeekTrackHitArea).X);

        if (_currentMedia.IsFromSpotifyBridge)
        {
            _searchBridge.SendPlaybackCommand("seek", _seekPreviewRatio);
        }
        else
        {
            var target = TimeSpan.FromSeconds(_currentMedia.Duration.TotalSeconds * _seekPreviewRatio);
            _ = _smtcService.SeekAsync(target);
        }
        e.Handled = true;
    }

    private void UpdateSeekFromMouse(double x)
    {
        double w = SeekTrackHitArea.ActualWidth;
        if (w <= 0) return;
        _seekPreviewRatio = Math.Clamp(x / w, 0, 1);
        UpdateProgressBars();
    }

    // ===================== VOLUME SLIDER =====================

    private void VolumeTrack_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingVolume = true;
        VolumeTrackHitArea.CaptureMouse();
        SetVolumeFromMouse(e.GetPosition(VolumeTrackHitArea).X, forceSend: true);
        e.Handled = true;
    }

    private void VolumeTrack_MouseMove(object sender, WpfMouseEventArgs e)
    {
        if (!_isDraggingVolume)
            return;

        SetVolumeFromMouse(e.GetPosition(VolumeTrackHitArea).X, forceSend: false);
    }

    private void VolumeTrack_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingVolume)
            return;

        _isDraggingVolume = false;
        VolumeTrackHitArea.ReleaseMouseCapture();
        SetVolumeFromMouse(e.GetPosition(VolumeTrackHitArea).X, forceSend: true);
        e.Handled = true;
    }

    private void SetVolumeFromMouse(double x, bool forceSend = false)
    {
        double w = VolumeTrackHitArea.ActualWidth;
        if (w <= 0) return;
        float ratio = (float)Math.Clamp(x / w, 0, 1);

        if (UseSpotifyWebVolume)
        {
            float rounded = MathF.Round(ratio * 100f) / 100f;
            if (rounded > 0.01f)
                _lastKnownNonZeroSpotifyVolume = rounded;

            _spotifyVolumeHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
            _currentVolume = new VolumeSnapshot(rounded, rounded <= 0.001f, "Spotify", IsPerApp: true, IsAvailable: true);
            ApplyVolumeToUi(_currentVolume, showToastIfCollapsed: false);

            var now = DateTime.UtcNow;
            if (forceSend || (now - _lastSpotifyVolumeSendUtc).TotalMilliseconds >= 60)
            {
                _lastSpotifyVolumeSendUtc = now;
                _searchBridge.SendVolumeCommand(rounded);
            }
            return;
        }

        _currentVolume = _volumeService.SetVolume(_currentMedia.SourceAppId, ratio, _settings.SpotifyOnlyMode);
        ApplyVolumeToUi(_currentVolume, showToastIfCollapsed: false);
    }

    // ===================== CONTEXT MENU & SETTINGS =====================

    private void OpenPillContextMenu()
    {
        var menu = new ContextMenu();
        _isMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _isMenuOpen = false;
            if (!_settings.PinnedExpanded && !IslandShell.IsMouseOver)
            {
                _collapseTimer.Stop();
                _collapseTimer.Start();
            }
        };

        if (_currentMedia.AvailableSessions.Count > 0)
        {
            var playersMenu = new MenuItem { Header = "Player ativo" };
            foreach (var session in _currentMedia.AvailableSessions)
            {
                string glyph = session.IsPlaying ? "▶" : "⏸";
                string shortTitle = session.Title.Length > 32 ? session.Title[..29] + "..." : session.Title;
                string key = session.Key;
                var sessionItem = new MenuItem
                {
                    Header = $"{glyph}  {session.SourceDisplayName} — {shortTitle}",
                    IsCheckable = true,
                    IsChecked = session.IsSelected
                };
                sessionItem.Click += (_, _) => _ = _smtcService.SelectSessionAsync(key);
                playersMenu.Items.Add(sessionItem);
            }
            menu.Items.Add(playersMenu);
            menu.Items.Add(new Separator());
        }

        var pinItem = new MenuItem { Header = "Manter expandido", IsCheckable = true, IsChecked = _settings.PinnedExpanded };
        pinItem.Click += (_, _) =>
        {
            _settings.PinnedExpanded = pinItem.IsChecked;
            SettingsService.Save(_settings);
            UpdatePinVisual();
            SetExpanded(_settings.PinnedExpanded || IslandShell.IsMouseOver);
            SyncTrayState();
        };

        var centerItem = new MenuItem { Header = "Centralizar no topo" };
        centerItem.Click += (_, _) => ResetPositionToTopCenter();

        var settingsItem = new MenuItem { Header = "Configurações e Atalhos..." };
        settingsItem.Click += (_, _) => OpenSettingsWindow();

        var hideItem = new MenuItem { Header = "Ocultar para bandeja" };
        hideItem.Click += (_, _) => ToggleWidgetVisibility();

        var exitItem = new MenuItem { Header = "Sair" };
        exitItem.Click += (_, _) =>
        {
            Close();
            System.Windows.Application.Current.Shutdown();
        };

        menu.Items.Add(pinItem);
        menu.Items.Add(centerItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(settingsItem);
        menu.Items.Add(hideItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);
        menu.IsOpen = true;
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_settings, _searchBridge.IsExtensionConnected);
        _settingsWindow.SettingsSaved += updated =>
        {
            _settings.AlwaysOnTop = updated.AlwaysOnTop;
            _settings.PinnedExpanded = updated.PinnedExpanded;
            _settings.AutoHideWhenIdle = updated.AutoHideWhenIdle;
            _settings.SpotifyOnlyMode = updated.SpotifyOnlyMode;
            _settings.RestOpacity = updated.RestOpacity;
            _settings.Hotkeys = updated.Hotkeys.Clone();

            StartupService.SetEnabled(updated.StartWithWindows);
            _settings.StartWithWindows = StartupService.IsEnabled();

            SettingsService.Save(_settings);
            _hotkeyService.RegisterAll(_settings.Hotkeys);
            ApplySettingsToWindow(initialLoad: false);
            ResolveAndApplyActiveMedia();
        };
        _settingsWindow.ResetPositionRequested += ResetPositionToTopCenter;
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    // ===================== HELPERS =====================

    private static bool IsInteractiveControl(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is System.Windows.Controls.Primitives.ButtonBase ||
                source is System.Windows.Controls.TextBox ||
                source is ScrollViewer ||
                source is Grid g && (g.Name is "SeekTrackHitArea" or "VolumeTrackHitArea" or "SearchResultsLayer"))
                return true;

            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private static string FormatTime(TimeSpan ts)
    {
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}";
        return $"{(int)ts.TotalMinutes}:{ts.Seconds:D2}";
    }

    private static bool BytesEqual(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Length != b.Length) return false;
        return a.AsSpan().SequenceEqual(b.AsSpan());
    }
}
