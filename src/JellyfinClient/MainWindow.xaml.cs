using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using JellyfinClient.Models;
using JellyfinClient.Services;
using JellyfinClient.ViewModels;
using JellyfinClient.Views;

namespace JellyfinClient;

public partial class MainWindow : Window
{
    private static readonly CubicEase SharedCubicOut = CreateFrozenCubicOut();
    private static readonly QuarticEase SharedQuarticOut = CreateFrozenQuarticOut();
    private static readonly System.Windows.Media.BitmapCache TransitionBitmapCache = CreateTransitionBitmapCache();

    private static CubicEase CreateFrozenCubicOut()
    {
        var e = new CubicEase { EasingMode = EasingMode.EaseOut };
        e.Freeze();
        return e;
    }

    private static QuarticEase CreateFrozenQuarticOut()
    {
        var e = new QuarticEase { EasingMode = EasingMode.EaseOut };
        e.Freeze();
        return e;
    }

    private static System.Windows.Media.BitmapCache CreateTransitionBitmapCache()
    {
        var cache = new System.Windows.Media.BitmapCache { RenderAtScale = 1.0, SnapsToDevicePixels = false };
        cache.Freeze();
        return cache;
    }

    private sealed class ScrollAnimState
    {
        public double StartOffset;
        public double TargetOffset;
        public long StartTicks;
        public EventHandler? Handler;
    }

    private readonly Dictionary<ScrollViewer, ScrollAnimState> _activeScrolls = new();

    private readonly JellyfinApiClient _api = new();
    private readonly SessionStore _sessionStore = new();
    private readonly MainViewModel _vm;
    private readonly MpvController _mpv = new();
    private readonly TrayIconService _tray = new();
    private readonly SmtcService _smtc = new();
    private GamepadService? _gamepad;
    private RemoteSessionService? _remoteSession;
    private RemoteSessionInfo? _activeOtherSession;
    private DispatcherTimer? _sleepTimer;
    private readonly DispatcherTimer _progressReportTimer;
    private readonly DispatcherTimer _upNextTimer;
    private readonly DispatcherTimer _globalToastTimer;
    private readonly DispatcherTimer _remoteBannerTimer;

    private PlayerOverlayWindow? _overlay;
    private BaseItemDto? _playingItem;
    private BaseItemDto? _nextEpisode;
    private BaseItemDto? _previousEpisode;
    private List<MediaSegmentDto> _mediaSegments = new();
    private MediaSegmentDto? _activeSegment;
    private List<MpvTrack> _lastTracks = new();
    private string? _playingMediaSourceId;
    private double _currentPosition;
    private double _currentDuration;
    private double _pendingResumeSeconds;
    private long _lastPositionUiTick;
    private int _lastFormattedSec = -1;
    private int _lastFormattedDur = -1;
    private bool _isPaused;
    private bool _isMuted;
    private bool _isMiniPlayer;
    private bool _isDraggingDockSeek;
    private bool _ignoreDockVolume;
    private double _volume = 100;
    private bool _isFullscreen;
    private WindowState _previousWindowState;
    private WindowStyle _previousWindowStyle;
    private ResizeMode _previousResizeMode;
    private Rect _previousBounds;
    private int _upNextCountdown;
    private bool _upNextCancelled;
    private bool _eofHandled;
    private bool _preferredTracksApplied;
    private bool _isClosingComplete;
    private EventHandler? _activePlayerAnim;
    private int _proxyAnimGen;
    private bool _suppressNextPageTransition;
    private string _pageBeforePlayer = "Home";

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel(_api, _sessionStore);
        DataContext = _vm;

        _vm.PlayItemRequested += async (item, startSec) => await StartPlaybackAsync(item, startSec);
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentPage))
            {
                Dispatcher.BeginInvoke(AnimatePageTransition);
                if (_vm.CurrentPage == "Settings")
                {
                    QualityCombo.SelectedIndex = _vm.Session.MaxStreamingBitrateMbps switch
                    {
                        20 => 1,
                        10 => 2,
                        4 => 3,
                        _ => 0
                    };
                }
            }
            else if (e.PropertyName == nameof(MainViewModel.PauseOnVideoClick) && _overlay is not null)
            {
                _overlay.PauseOnVideoClick = _vm.PauseOnVideoClick;
            }
            else if (e.PropertyName == nameof(MainViewModel.MiniPlayerOpacity) && _overlay is not null && _isMiniPlayer)
            {
                _overlay.Opacity = Math.Clamp(_vm.MiniPlayerOpacity, 0.4, 1.0);
            }
            else if (e.PropertyName == nameof(MainViewModel.StatusMessage) && !string.IsNullOrWhiteSpace(_vm.StatusMessage))
            {
                Dispatcher.BeginInvoke(() => ShowGlobalToast(_vm.StatusMessage));
            }
            else if (e.PropertyName == nameof(MainViewModel.IsSidebarVisible))
            {
                if (_vm.UsesTopTabsNav)
                {
                    CancelActiveSidebarAnimation();
                    SidebarColumn.Width = new GridLength(0);
                    SidebarBorder.Visibility = Visibility.Collapsed;
                }
                else
                {
                    AnimateSidebarToggle(_vm.IsSidebarVisible);
                }
            }
            else if (e.PropertyName == nameof(MainViewModel.UsesTopTabsNav))
            {
                ApplyNavLayoutForSkin();
            }
        };

        _mpv.PositionChanged += pos => Dispatcher.BeginInvoke(() => OnMpvPositionChanged(pos));
        _mpv.DurationChanged += dur => Dispatcher.BeginInvoke(() =>
        {
            _currentDuration = dur;
            _overlay?.UpdatePosition(_currentPosition, _currentDuration);
        });
        _mpv.PauseChanged += paused => Dispatcher.BeginInvoke(() =>
        {
            _isPaused = paused;
            if (paused) NativePower.AllowSleep();
            else if (_vm.IsPlayerActive) NativePower.PreventSleep();
            _vm.MiniPlayPauseGlyph = paused ? "▶" : "❚❚";
            _smtc.UpdatePlaybackStatus(!paused, _vm.IsPlayerActive);
            _overlay?.UpdatePaused(paused);
            _ = ReportProgressSafeAsync();
        });
        _mpv.VolumeChanged += vol => Dispatcher.BeginInvoke(() =>
        {
            _volume = vol;
            _vm.Session.Volume = vol;
            _ignoreDockVolume = true;
            DockVolumeSlider.Value = Math.Clamp(vol, 0, 150);
            _ignoreDockVolume = false;
            _overlay?.UpdateVolume(_volume, _isMuted);
        });
        _mpv.MuteChanged += muted => Dispatcher.BeginInvoke(() =>
        {
            _isMuted = muted;
            _overlay?.UpdateVolume(_volume, _isMuted);
        });
        _mpv.TracksChanged += tracks => Dispatcher.BeginInvoke(() =>
        {
            _lastTracks = tracks;
            _overlay?.UpdateTracks(tracks);
            if (!_preferredTracksApplied && tracks.Count > 0)
            {
                _preferredTracksApplied = true;
                ApplyPreferredTrackLanguages(tracks);
            }
        });
        _mpv.ChaptersChanged += chapters => Dispatcher.BeginInvoke(() =>
        {
            _overlay?.UpdateChapters(chapters);
            // Fallback: use MKV chapter titles (OP/ED/Intro/Credits/Outro) if server has no MediaSegments
            if (_mediaSegments.Count == 0 && chapters.Count > 0)
            {
                var fallback = MpvController.ChaptersToSegments(chapters, _currentDuration);
                if (fallback.Count > 0)
                {
                    _mediaSegments = fallback;
                }
            }
        });
        _mpv.BufferingChanged += buffering => Dispatcher.BeginInvoke(() => _overlay?.ShowBuffering(buffering));
        _mpv.SpeedChanged += spd => Dispatcher.BeginInvoke(() => _overlay?.UpdateSpeed(spd));
        _mpv.StatsUpdated += stats => Dispatcher.BeginInvoke(() =>
        {
            var mode = _vm.Session.MaxStreamingBitrateMbps > 0
                ? $"HLS ({_vm.Session.MaxStreamingBitrateMbps} Mbps)"
                : "Direct Play";
            _overlay?.UpdateStats(stats, mode);
        });
        _mpv.PlaybackStarted += () => Dispatcher.BeginInvoke(async () =>
        {
            _overlay?.ShowBuffering(false);

            // Load external subtitle files (.srt / .ass) registered in Jellyfin
            if (_playingItem is not null)
            {
                foreach (var (subUrl, subTitle, subLang) in _api.GetExternalSubtitleUrls(_playingItem, _playingMediaSourceId))
                {
                    await _mpv.AddSubtitleFileAsync(subUrl, subTitle, subLang);
                }
            }

            if (_pendingResumeSeconds > 2)
            {
                var target = _pendingResumeSeconds;
                _pendingResumeSeconds = 0;
                // Wait briefly for stream metadata, then guarantee mpv is at the saved timestamp
                await Task.Delay(250);
                if (_currentPosition < target - 3)
                {
                    await _mpv.SeekAbsoluteAsync(target);
                }
                _overlay?.ShowToast($"Reanudando en {FormatShortTime(target)}");
            }
        });
        _mpv.EofReached += _ => Dispatcher.BeginInvoke(() => OnEofReached());
        _mpv.ErrorOccurred += msg => Dispatcher.BeginInvoke(() => _overlay?.ShowError(msg));

        _progressReportTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _progressReportTimer.Tick += async (_, _) => await ReportProgressSafeAsync();

        _upNextTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _upNextTimer.Tick += async (_, _) => await OnUpNextTickAsync();

        _globalToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        _remoteBannerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _remoteBannerTimer.Tick += async (_, _) =>
        {
            if (_vm.IsAuthenticated && !_vm.IsOfflineMode && (!_vm.IsPlayerActive || _isMiniPlayer))
            {
                await RefreshRemotePlayingBannerAsync();
            }
        };
        _globalToastTimer.Tick += (_, _) =>
        {
            _globalToastTimer.Stop();
            if (!SystemParameters.ClientAreaAnimation)
            {
                GlobalToast.Opacity = 0;
                GlobalToast.Visibility = Visibility.Collapsed;
                return;
            }
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = SharedCubicOut,
                FillBehavior = FillBehavior.Stop
            };
            fade.Completed += (_, _) =>
            {
                GlobalToast.Opacity = 0;
                GlobalToast.Visibility = Visibility.Collapsed;
            };
            GlobalToast.Opacity = 0;
            GlobalToast.BeginAnimation(OpacityProperty, fade);
        };
    }

    private void ShowGlobalToast(string message)
    {
        GlobalToastText.Text = message;
        GlobalToast.BeginAnimation(OpacityProperty, null);
        GlobalToastTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        GlobalToast.Opacity = 1;
        GlobalToastTransform.Y = 0;
        GlobalToast.Visibility = Visibility.Visible;
        if (SystemParameters.ClientAreaAnimation)
        {
            GlobalToast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = SharedCubicOut,
                FillBehavior = FillBehavior.Stop
            });
            GlobalToastTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = SharedCubicOut,
                FillBehavior = FillBehavior.Stop
            });
        }
        _globalToastTimer.Stop();
        _globalToastTimer.Start();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ThemeService.ApplyTheme(_vm.Session.Theme, _vm.Session.Skin, this);
        ApplyNavLayoutForSkin();
        ApplyWindowTaskbarIcon();
        _ = Task.Run(UpdateService.CleanupOldInstallers);
        _tray.RestoreRequested += () => Dispatcher.BeginInvoke(() =>
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        });
        _tray.ContextMenuRequested += () => Dispatcher.BeginInvoke(ShowTrayContextMenu);
        _tray.Initialize(this, "CStream");
        _smtc.PlayRequested += () => Dispatcher.BeginInvoke(async () => await _mpv.SetPauseAsync(false));
        _smtc.PauseRequested += () => Dispatcher.BeginInvoke(async () => await _mpv.SetPauseAsync(true));
        _smtc.NextRequested += () => Dispatcher.BeginInvoke(async () => await PlayNextEpisodeAsync());
        _smtc.PreviousRequested += () => Dispatcher.BeginInvoke(async () => await PlayPreviousEpisodeAsync());
        _smtc.StopRequested += () => Dispatcher.BeginInvoke(async () => await StopPlaybackAndExitAsync());
        _smtc.Initialize(this);
        _gamepad = new GamepadService(Dispatcher);
        _gamepad.ActionTriggered += OnGamepadAction;
        _gamepad.Start();
        _remoteSession = new RemoteSessionService(_api);
        _remoteSession.PlayRequested += cmd => Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                var item = await _api.GetItemAsync(cmd.ItemId);
                await StartPlaybackAsync(item, cmd.StartSeconds);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Remote PlayRequested failed", ex);
            }
        });
        _remoteSession.PlaystateCommandReceived += (cmd, seekSec) => Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                switch (cmd)
                {
                    case "PlayPause": await _mpv.TogglePauseAsync(); break;
                    case "Pause": await _mpv.SetPauseAsync(true); break;
                    case "Unpause": await _mpv.SetPauseAsync(false); break;
                    case "Stop": await StopPlaybackAndExitAsync(); break;
                    case "Rewind": await _mpv.SeekRelativeAsync(-10); break;
                    case "FastForward": await _mpv.SeekRelativeAsync(10); break;
                    case "NextTrack": await PlayNextEpisodeAsync(); break;
                    case "PreviousTrack": await PlayPreviousEpisodeAsync(); break;
                    case "Seek":
                        if (seekSec.HasValue) await _mpv.SeekAbsoluteAsync(Math.Max(0, seekSec.Value));
                        break;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Remote Playstate command failed", ex);
            }
        });
        _remoteSession.GeneralCommandReceived += (cmd, arg) => Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                switch (cmd)
                {
                    case "VolumeUp":
                        _volume = Math.Clamp(_volume + 5, 0, 150);
                        await _mpv.SetVolumeAsync(_volume);
                        ShowGlobalToast($"Volumen: {_volume:0}%");
                        break;
                    case "VolumeDown":
                        _volume = Math.Clamp(_volume - 5, 0, 150);
                        await _mpv.SetVolumeAsync(_volume);
                        ShowGlobalToast($"Volumen: {_volume:0}%");
                        break;
                    case "SetVolume":
                        if (double.TryParse(arg, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var targetVol))
                        {
                            _volume = Math.Clamp(targetVol, 0, 150);
                            await _mpv.SetVolumeAsync(_volume);
                            ShowGlobalToast($"Volumen: {_volume:0}%");
                        }
                        break;
                    case "ToggleMute":
                    case "Mute":
                        await _mpv.ToggleMuteAsync();
                        break;
                    case "Unmute":
                        if (_isMuted) await _mpv.ToggleMuteAsync();
                        break;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Remote GeneralCommand failed", ex);
            }
        });
        FallbackServerUrlBox.Text = _vm.Session.FallbackServerUrl ?? string.Empty;
        NormalizeAudioCheck.IsChecked = _vm.Session.NormalizeAudio;
        _ = Task.Run(async () =>
        {
            if (_vm.Session.IsAuthenticated)
            {
                var updated = await _api.SelectBestOrRediscoverServerAsync(_vm.Session);
                if (!string.IsNullOrWhiteSpace(updated))
                {
                    await Dispatcher.BeginInvoke(() =>
                    {
                        _sessionStore.Save(_vm.Session);
                        _remoteSession.StartOrRestart();
                        ShowGlobalToast($"Servidor conectado: {updated}");
                    });
                }
                await RefreshRemotePlayingBannerAsync();
            }
        });
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
        var s = _vm.Session;
        if (s.WindowWidth is >= 960 && s.WindowHeight is >= 620)
        {
            Width = s.WindowWidth.Value;
            Height = s.WindowHeight.Value;
        }
        if (s.WindowLeft.HasValue && s.WindowTop.HasValue &&
            s.WindowLeft.Value >= -200 && s.WindowTop.Value >= -200 &&
            s.WindowLeft.Value < SystemParameters.VirtualScreenWidth - 100 &&
            s.WindowTop.Value < SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = s.WindowLeft.Value;
            Top = s.WindowTop.Value;
        }
        if (s.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }

        _volume = Math.Clamp(s.Volume, 0, 100);
        await _vm.InitializeAsync();
        if (_vm.IsAuthenticated)
        {
            _remoteSession.StartOrRestart();
            _remoteBannerTimer.Start();
        }
    }

    private void SaveProfilePin_Click(object sender, RoutedEventArgs e)
    {
        var pin = ProfilePinBox.Password;
        ProfilePinBox.Password = string.Empty;
        _vm.SetProfilePin(pin);
    }

    private void SaveHotkeys_Click(object sender, RoutedEventArgs e)
    {
        _vm.SaveCustomHotkeys();
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        await _vm.LoginAsync(LoginPasswordBox.Password);
        LoginPasswordBox.Password = string.Empty;
        if (_vm.IsAuthenticated)
        {
            _remoteSession?.StartOrRestart();
        }
    }

    private async void LoginPasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            await _vm.LoginAsync(LoginPasswordBox.Password);
            LoginPasswordBox.Password = string.Empty;
            if (_vm.IsAuthenticated)
            {
                _remoteSession?.StartOrRestart();
            }
        }
    }

    private async void SortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || SortCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
        {
            return;
        }

        _vm.SelectedSort = tag;
        await _vm.ReloadLibraryItemsAsync();
        LibraryScrollViewer?.ScrollToTop();
    }

    private async void FilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || FilterCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
        {
            return;
        }

        _vm.SelectedFilter = tag;
        await _vm.ReloadLibraryItemsAsync();
        LibraryScrollViewer?.ScrollToTop();
    }

    private async void GenreCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || GenreCombo.SelectedItem is not string genre)
        {
            return;
        }

        _vm.SelectedGenre = genre;
        await _vm.ReloadLibraryItemsAsync();
        LibraryScrollViewer?.ScrollToTop();
    }

    private void ResolutionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || ResolutionCombo.SelectedItem is not ComboBoxItem { Tag: string res })
        {
            return;
        }

        _vm.SelectedResolution = res;
        _vm.ApplyLibraryResolutionFilter();
        LibraryScrollViewer?.ScrollToTop();
    }

    private bool _audioNormEnabled;

    private async void YearCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || YearCombo.SelectedItem is not string year)
        {
            return;
        }

        _vm.SelectedYear = year;
        await _vm.ReloadLibraryItemsAsync();
        LibraryScrollViewer?.ScrollToTop();
    }

    private void UpdatePill_Click(object sender, RoutedEventArgs e)
    {
        var notes = string.IsNullOrWhiteSpace(_vm.UpdateReleaseNotes)
            ? "Hay una nueva versión disponible."
            : _vm.UpdateReleaseNotes;
        var result = MessageBox.Show(
            this,
            $"{_vm.UpdateStatusText}\n\nNotas de la versión:\n{notes}\n\n¿Descargar e instalar ahora?",
            "Actualización disponible",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);
        if (result == MessageBoxResult.Yes)
        {
            _vm.OpenSettings();
            _ = _vm.InstallUpdateAsync();
        }
    }

    private void ApplyNavLayoutForSkin()
    {
        CancelActiveSidebarAnimation();
        if (_vm.UsesTopTabsNav)
        {
            SidebarColumn.Width = new GridLength(0);
            SidebarBorder.Visibility = Visibility.Collapsed;
        }
        else if (!_vm.IsPlayerActive || _isMiniPlayer)
        {
            var show = _vm.IsSidebarVisible;
            SidebarColumn.Width = new GridLength(show ? 204 : 0);
            SidebarBorder.Opacity = show ? 1 : 0;
            SidebarBorder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SystemEvents_UserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category == Microsoft.Win32.UserPreferenceCategory.General &&
            string.Equals(_vm.SelectedTheme, ThemeService.SystemTheme, StringComparison.OrdinalIgnoreCase))
        {
            Dispatcher.BeginInvoke(() => ThemeService.ApplyTheme(ThemeService.SystemTheme, _vm.SelectedSkin, this));
        }
    }

    private void ApplyWindowTaskbarIcon()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;

            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            var largeIcons = new IntPtr[1];
            var smallIcons = new IntPtr[1];
            var extracted = ExtractIconEx(exePath, 0, largeIcons, smallIcons, 1);
            if (extracted > 0)
            {
                if (largeIcons[0] != IntPtr.Zero)
                {
                    SendMessage(hwnd, WmSetIcon, new IntPtr(1), largeIcons[0]);
                }
                if (smallIcons[0] != IntPtr.Zero)
                {
                    SendMessage(hwnd, WmSetIcon, IntPtr.Zero, smallIcons[0]);
                }
            }
        }
        catch
        {
            // Keep XAML Icon fallback.
        }
    }

    private const uint WmSetIcon = 0x0080;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private void ShowTrayContextMenu()
    {
        var menu = new ContextMenu();
        var showMi = new MenuItem { Header = "Mostrar ventana" };
        showMi.Click += (_, _) =>
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        };
        menu.Items.Add(showMi);

        if (_vm.IsPlayerActive)
        {
            var ppMi = new MenuItem { Header = _isPaused ? "Reanudar reproducción" : "Pausar reproducción" };
            ppMi.Click += async (_, _) => await _mpv.TogglePauseAsync();
            menu.Items.Add(ppMi);
        }

        var sleepMenu = new MenuItem { Header = "Sleep Timer" };
        foreach (var min in new[] { 0, 15, 30, 45, 60 })
        {
            var mi = new MenuItem { Header = min == 0 ? "Desactivado" : $"{min} minutos" };
            mi.Click += (_, _) => SetSleepTimerMinutes(min);
            sleepMenu.Items.Add(mi);
        }
        menu.Items.Add(sleepMenu);

        menu.Items.Add(new Separator());
        var exitMi = new MenuItem { Header = "Salir" };
        exitMi.Click += (_, _) => Close();
        menu.Items.Add(exitMi);
        menu.IsOpen = true;
    }

    private void LibrariesMenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        if (_vm.Libraries.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "Sin bibliotecas cargadas", IsEnabled = false });
        }
        else
        {
            foreach (var lib in _vm.Libraries)
            {
                var target = lib;
                var mi = new MenuItem { Header = lib.Name };
                mi.Click += async (_, _) => await _vm.OpenLibraryAsync(target);
                menu.Items.Add(mi);
            }
        }

        if (sender is FrameworkElement fe)
        {
            menu.PlacementTarget = fe;
        }
        menu.IsOpen = true;
    }

    private void AvatarButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem
        {
            Header = $"{_vm.UserDisplayName} · {_vm.ConnectedServerUrl.Replace("http://", "").Replace("https://", "")}",
            IsEnabled = false
        });

        if (_vm.SavedAccounts.Count > 1)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Cambiar perfil", IsEnabled = false });
            foreach (var acc in _vm.SavedAccounts)
            {
                var isCurrent = string.Equals(acc.UserId, _vm.Session.UserId, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(acc.ServerUrl, _vm.Session.ServerUrl, StringComparison.OrdinalIgnoreCase);
                var target = acc;
                var mi = new MenuItem { Header = (isCurrent ? "✓  " : "    ") + acc.DisplayLabel };
                mi.Click += async (_, _) =>
                {
                    if (!isCurrent) await _vm.SwitchAccountAsync(target);
                };
                menu.Items.Add(mi);
            }
        }

        menu.Items.Add(new Separator());
        var settingsMi = new MenuItem { Header = "⚙  Cuenta y ajustes" };
        settingsMi.Click += (_, _) => _vm.OpenSettings();
        menu.Items.Add(settingsMi);

        var signOutMi = new MenuItem { Header = "Cerrar sesión" };
        signOutMi.Click += (_, _) => _vm.SignOut();
        menu.Items.Add(signOutMi);

        if (sender is FrameworkElement fe) menu.PlacementTarget = fe;
        menu.IsOpen = true;
    }

    private void MinimizeToTray_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        ShowGlobalToast("Minimizado a la bandeja del sistema.");
    }

    private async void PlayDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: DownloadedItem dl } && dl.ExistsOnDisk)
        {
            await PlayLocalFileAsync(dl.FilePath);
        }
    }

    private void OpenDownloadsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(_vm.DownloadsDirectory);
            System.Diagnostics.Process.Start("explorer.exe", _vm.DownloadsDirectory);
        }
        catch (Exception ex)
        {
            ShowGlobalToast($"No se pudo abrir la carpeta: {ex.Message}");
        }
    }

    private async void AddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var item = (sender as FrameworkElement)?.Tag as BaseItemDto ?? _vm.DetailItem;
        if (item is null) return;

        try
        {
            var playlists = await _api.GetPlaylistsAsync(100);
            var menu = new ContextMenu();
            foreach (var pl in playlists)
            {
                var plId = pl.Id;
                var plName = pl.Name;
                var mi = new MenuItem { Header = $"📑  {plName}" };
                mi.Click += async (_, _) => await _vm.AddItemToExistingPlaylistAsync(plId, plName, item);
                menu.Items.Add(mi);
            }

            if (playlists.Count > 0) menu.Items.Add(new Separator());

            var newMi = new MenuItem { Header = "➕  Nueva playlist..." };
            newMi.Click += async (_, _) =>
            {
                var dlg = new Window
                {
                    Title = "Nueva playlist",
                    Width = 340,
                    Height = 160,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Owner = this,
                    ResizeMode = ResizeMode.NoResize,
                    Background = (System.Windows.Media.Brush)FindResource("BgCard")
                };
                var sp = new StackPanel { Margin = new Thickness(18) };
                sp.Children.Add(new TextBlock
                {
                    Text = "Nombre de la playlist:",
                    Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary"),
                    Margin = new Thickness(0, 0, 0, 8)
                });
                var tb = new TextBox { Style = (Style)FindResource("DarkTextBox"), Margin = new Thickness(0, 0, 0, 12) };
                sp.Children.Add(tb);
                var okBtn = new Button { Content = "Crear y añadir", Style = (Style)FindResource("PrimaryButton"), HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(14, 7, 14, 7) };
                okBtn.Click += (_, _) => { dlg.DialogResult = true; dlg.Close(); };
                sp.Children.Add(okBtn);
                dlg.Content = sp;
                tb.Focus();
                if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(tb.Text))
                {
                    await _vm.AddItemToNewPlaylistAsync(tb.Text, item);
                }
            };
            menu.Items.Add(newMi);

            if (sender is FrameworkElement target)
            {
                menu.PlacementTarget = target;
            }
            menu.IsOpen = true;
        }
        catch (Exception ex)
        {
            ShowGlobalToast($"Error cargando playlists: {ex.Message}");
        }
    }

    private void ThumbPrev_Click(object? sender, EventArgs e) => DockPrev_Click(this, new RoutedEventArgs());
    private void ThumbPlayPause_Click(object? sender, EventArgs e) => DockPlayPause_Click(this, new RoutedEventArgs());
    private void ThumbNext_Click(object? sender, EventArgs e) => DockNext_Click(this, new RoutedEventArgs());

    private void EnsureOverlay()
    {
        if (_overlay is not null)
        {
            return;
        }

        _overlay = new PlayerOverlayWindow { Owner = this, PauseOnVideoClick = _vm.PauseOnVideoClick };
        _overlay.BackRequested += async () => await StopPlaybackAndExitAsync();
        _overlay.MinimizeRequested += MinimizePlayer;
        _overlay.ExpandRequested += RestorePlayer;
        _overlay.MiniDragRequested += OnMiniDragRequested;
        _overlay.MiniDragEnded += SnapMiniPlayerToNearestCorner;
        _overlay.PlayPauseRequested += async () => await _mpv.TogglePauseAsync();
        _overlay.SeekAbsoluteRequested += async pos =>
        {
            await _mpv.SeekAbsoluteAsync(pos);
            _currentPosition = pos;
            await ReportProgressSafeAsync();
        };
        _overlay.SeekRelativeRequested += async delta => await _mpv.SeekRelativeAsync(delta);
        _overlay.VolumeChangedRequested += async vol =>
        {
            _volume = vol;
            await _mpv.SetVolumeAsync(vol);
        };
        _overlay.MuteToggleRequested += async () => await _mpv.ToggleMuteAsync();
        _overlay.FullscreenToggleRequested += ToggleFullscreen;
        _overlay.AudioTrackSelected += async id =>
        {
            await _mpv.SetAudioTrackAsync(id);
            SaveCurrentSeriesTrackPref(audioId: id, subId: null);
        };
        _overlay.SubtitleTrackSelected += async id =>
        {
            await _mpv.SetSubtitleTrackAsync(id);
            SaveCurrentSeriesTrackPref(audioId: null, subId: id);
        };
        _overlay.SpeedSelected += async speed => await _mpv.SetSpeedAsync(speed);
        _overlay.SubtitleDelayChanged += async delay => await _mpv.SetSubtitleDelayAsync(delay);
        _overlay.AudioDelayChanged += async delay => await _mpv.SetAudioDelayAsync(delay);
        _overlay.ZoomModeChanged += async mode => await _mpv.SetZoomModeAsync(mode);
        _overlay.SubtitleScaleChanged += async scale => await _mpv.SetSubtitleScaleAsync(scale);
        _overlay.TransferRequested += async () => await ShowTransferMenuAsync();
        _overlay.ScreenshotRequested += async () =>
        {
            try
            {
                var path = await _mpv.TakeScreenshotAsync();
                _overlay?.ShowToast($"📸 Captura guardada: {System.IO.Path.GetFileName(path)}");
                ShowGlobalToast($"Captura guardada en Imágenes\\JellyfinClient");
            }
            catch (Exception ex)
            {
                _overlay?.ShowToast($"Error al capturar: {ex.Message}");
            }
        };
        _overlay.AudioNormalizationChanged += async enabled =>
        {
            _audioNormEnabled = enabled;
            await _mpv.SetAudioNormalizationAsync(enabled);
            _overlay?.ShowToast(enabled ? "Normalización de audio: ON" : "Normalización de audio: OFF");
        };
        _overlay.StopRequested += async () => await StopPlaybackAndExitAsync();
        _overlay.NextEpisodeRequested += async () => await PlayNextEpisodeAsync();
        _overlay.PreviousEpisodeRequested += async () => await PlayPreviousEpisodeAsync();
        _overlay.SkipSegmentRequested += async () =>
        {
            await SkipActiveSegmentAsync();
        };
        _overlay.CancelUpNextRequested += () =>
        {
            _upNextCancelled = true;
            _upNextTimer.Stop();
            _overlay?.HideUpNext();
        };
    }

    private async Task StartPlaybackAsync(BaseItemDto item, double startSeconds)
    {
        _pageBeforePlayer = _vm.CurrentPage;
        _playingItem = item;
        _playingMediaSourceId = _vm.DetailItem?.Id == item.Id && _vm.SelectedMediaSource is not null
            ? _vm.SelectedMediaSource.Id
            : item.MediaSources.FirstOrDefault()?.Id;
        _currentPosition = startSeconds;
        _pendingResumeSeconds = startSeconds > 2 ? startSeconds : 0;
        _lastFormattedSec = -1;
        _lastFormattedDur = -1;
        _preferredTracksApplied = false;
        _currentDuration = item.RunTimeTicks.HasValue ? TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalSeconds : 0;
        _eofHandled = false;
        _upNextCancelled = false;
        _upNextTimer.Stop();
        _nextEpisode = null;
        _previousEpisode = null;
        _vm.HasPreviousEpisode = false;
        _mediaSegments = new List<MediaSegmentDto>();
        _activeSegment = null;
        NativePower.PreventSleep();

        _ = Task.Run(async () =>
        {
            var segments = await _api.GetMediaSegmentsAsync(item.Id);
            if (segments.Count == 0) return;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (_playingItem?.Id == item.Id)
                {
                    _mediaSegments = segments;
                }
            });
        });

        _vm.IsPlayerActive = true;
        _vm.MiniTitle = item.CardTitle;
        _vm.MiniSubtitle = item.IsEpisode && !string.IsNullOrWhiteSpace(item.CardLine3)
            ? $"{item.CardLine3} · {item.Name}"
            : item.CardLine2;
        _vm.MiniPosterUrl = item.PosterUrl;
        _smtc.UpdateMetadata(item.DisplayTitle, item.SubtitleText, item.PosterUrl);
        _smtc.UpdatePlaybackStatus(isPlaying: true, isActive: true);
        _tray.UpdateTooltip($"Jellyfin — {item.DisplayTitle}");
        _vm.HasNextEpisode = false;
        _vm.MiniPlayPauseGlyph = "❚❚";
        ApplyFullPlayerLayout();
        TopNavBar.Visibility = Visibility.Collapsed;
        SidebarBorder.Visibility = Visibility.Collapsed;

        EnsureOverlay();
        _overlay!.ResetForNewMedia();
        _overlay.SetMiniMode(false);
        _overlay.Show();
        SyncOverlayBounds();
        if (_audioNormEnabled)
        {
            _ = _mpv.SetAudioNormalizationAsync(true);
        }

        // Lookup next & previous episode in background
        if (item.IsEpisode)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var (prev, next) = await _api.GetAdjacentEpisodesAsync(item);
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        _nextEpisode = next;
                        _previousEpisode = prev;
                        if (_playingItem?.Id == item.Id)
                        {
                            _vm.HasNextEpisode = next is not null;
                            _vm.HasPreviousEpisode = prev is not null;
                            _overlay?.SetMediaInfo(item.DisplayTitle, item.SubtitleText, next is not null, prev is not null);
                        }
                    });
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Error buscando episodios adyacentes: {ex.Message}");
                }
            });
        }

        _overlay.SetMediaInfo(item.DisplayTitle, item.SubtitleText, _nextEpisode is not null);
        _overlay.SetTrickplayProvider(CreateTrickplayProvider(item, _playingMediaSourceId));
        _overlay.ShowBuffering(true);
        _overlay.UpdateVolume(_volume, _isMuted);
        _overlay.UpdateSpeed(1.0);
        _overlay.UpdatePosition(startSeconds, _currentDuration);

        // Wait a layout tick so MpvHost creates its native HWND
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);

        if (!_mpv.IsRunning)
        {
            var started = await _mpv.StartAsync(MpvSurface.NativeHandle, _vm.Session.CustomMpvPath, _volume);
            if (!started)
            {
                return;
            }
        }

        var streamUrl = _vm.Session.MaxStreamingBitrateMbps > 0
            ? _api.GetHlsStreamUrl(item.Id, _playingMediaSourceId, _vm.Session.MaxStreamingBitrateMbps)
            : _api.GetDirectPlayUrl(item.Id, _playingMediaSourceId);
        await _mpv.LoadUrlAsync(streamUrl, startSeconds, item.DisplayTitle);
        _progressReportTimer.Start();

        try
        {
            await _api.ReportPlaybackStartAsync(new PlaybackStartInfo
            {
                ItemId = item.Id,
                MediaSourceId = _playingMediaSourceId,
                PlayMethod = "DirectPlay",
                PositionTicks = TimeSpan.FromSeconds(startSeconds).Ticks,
                IsPaused = false
            });
        }
        catch
        {
            // Non-fatal.
        }
    }

    private void OnMpvPositionChanged(double pos)
    {
        _currentPosition = pos;

        // Throttle UI updates to ~4 Hz (250 ms) to keep CPU usage minimal during playback
        var now = Environment.TickCount64;
        if (now - _lastPositionUiTick < 250)
        {
            return;
        }
        _lastPositionUiTick = now;

        if (!_isMiniPlayer)
        {
            _overlay?.UpdatePosition(_currentPosition, _currentDuration);
        }
        else
        {
            _overlay?.UpdatePosition(_currentPosition, _currentDuration);
            var sec = (int)_currentPosition;
            var dur = (int)_currentDuration;
            if (sec != _lastFormattedSec || dur != _lastFormattedDur)
            {
                _lastFormattedSec = sec;
                _lastFormattedDur = dur;
                _vm.MiniTimeText = $"{FormatShortTime(_currentPosition)} / {FormatShortTime(_currentDuration)}";
            }
            UpdateDockSeekBarVisual();
        }

        // Check Intro / Outro skip segments without LINQ closure allocations
        MediaSegmentDto? matchingSegment = null;
        for (var i = 0; i < _mediaSegments.Count; i++)
        {
            var seg = _mediaSegments[i];
            if (_currentPosition >= seg.StartSeconds && _currentPosition < seg.EndSeconds - 1.5)
            {
                matchingSegment = seg;
                break;
            }
        }
        if (matchingSegment is not null && matchingSegment.Id != _activeSegment?.Id)
        {
            _activeSegment = matchingSegment;
            if (_vm.AutoSkipIntro &&
                (string.Equals(matchingSegment.Type, "Intro", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(matchingSegment.Type, "Outro", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(matchingSegment.Type, "Recap", StringComparison.OrdinalIgnoreCase)))
            {
                _ = SkipActiveSegmentAsync();
            }
            else
            {
                var label = matchingSegment.Type.ToLowerInvariant() switch
                {
                    "intro" => "Saltar intro  ⏭",
                    "outro" => "Saltar créditos  ⏭",
                    "recap" => "Saltar resumen  ⏭",
                    _ => "Saltar  ⏭"
                };
                _overlay?.ShowSkipSegment(label);
            }
        }
        else if (matchingSegment is null && _activeSegment is not null)
        {
            _activeSegment = null;
            _overlay?.HideSkipSegment();
        }

        // Show "Up Next" card during last 12 seconds if enabled and available
        var upcoming = _vm.PlaybackQueue.Count > 0 ? _vm.PlaybackQueue[0] : _nextEpisode;
        if (_vm.AutoPlayNext &&
            upcoming is not null &&
            !_upNextCancelled &&
            !_upNextTimer.IsEnabled &&
            _currentDuration > 30 &&
            _currentDuration - _currentPosition <= 12)
        {
            StartUpNextCountdown(8);
        }
    }

    private async Task SkipActiveSegmentAsync()
    {
        if (_activeSegment is null) return;
        var seg = _activeSegment;
        var target = seg.EndSeconds;
        _activeSegment = null;
        _overlay?.HideSkipSegment();

        var isOutro = string.Equals(seg.Type, "Outro", StringComparison.OrdinalIgnoreCase);
        var upcoming = _vm.PlaybackQueue.Count > 0 ? _vm.PlaybackQueue[0] : _nextEpisode;
        if (isOutro && upcoming is not null && _currentDuration > 0 && target >= _currentDuration - 5)
        {
            _overlay?.ShowToast("Saltando créditos → Siguiente ⏭");
            await PlayNextEpisodeAsync();
            return;
        }

        await _mpv.SeekAbsoluteAsync(target);
        var toast = seg.Type.ToLowerInvariant() switch
        {
            "intro" => "Intro saltada ⏭",
            "outro" => "Créditos saltados ⏭",
            "recap" => "Resumen saltado ⏭",
            _ => "Segmento saltado ⏭"
        };
        _overlay?.ShowToast(toast);
    }

    private void OnEofReached()
    {
        if (_eofHandled || !_vm.IsPlayerActive)
        {
            return;
        }

        _eofHandled = true;
        var upcoming = _vm.PlaybackQueue.FirstOrDefault() ?? _nextEpisode;
        if (_vm.AutoPlayNext && upcoming is not null && !_upNextCancelled)
        {
            if (!_upNextTimer.IsEnabled)
            {
                StartUpNextCountdown(5);
            }
        }
        else
        {
            _ = StopPlaybackAndExitAsync();
        }
    }

    private void StartUpNextCountdown(int seconds)
    {
        var upcoming = _vm.PlaybackQueue.FirstOrDefault() ?? _nextEpisode;
        if (upcoming is null) return;
        _upNextCountdown = seconds;
        _overlay?.ShowUpNext(upcoming.DisplayTitle, _upNextCountdown, upcoming.EpisodeThumbUrl ?? upcoming.PosterUrl);
        _upNextTimer.Start();
    }

    private async Task OnUpNextTickAsync()
    {
        var upcoming = _vm.PlaybackQueue.FirstOrDefault() ?? _nextEpisode;
        if (upcoming is null || _upNextCancelled)
        {
            _upNextTimer.Stop();
            _overlay?.HideUpNext();
            return;
        }

        _upNextCountdown--;
        if (_upNextCountdown <= 0)
        {
            _upNextTimer.Stop();
            await PlayNextEpisodeAsync();
        }
        else
        {
            _overlay?.ShowUpNext(upcoming.DisplayTitle, _upNextCountdown, upcoming.EpisodeThumbUrl ?? upcoming.PosterUrl);
        }
    }

    private async Task PlayNextEpisodeAsync()
    {
        var nextItem = _vm.DequeueNext() ?? _nextEpisode;
        if (nextItem is null) return;
        _upNextTimer.Stop();
        _overlay?.HideUpNext();

        var previous = _playingItem;
        if (previous is not null)
        {
            await ReportStoppedSafeAsync(previous, _playingMediaSourceId, _currentDuration > 0 ? _currentDuration : _currentPosition);
        }

        var fullNext = await _api.GetItemAsync(nextItem.Id);
        await StartPlaybackAsync(fullNext, 0);
    }

    private async void SearchTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || SearchTypeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
        {
            return;
        }

        _vm.SearchTypeFilter = tag;
        await _vm.RefreshSearchAsync();
    }

    private void QueueButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var header = new MenuItem { Header = $"Cola de reproducción ({_vm.PlaybackQueue.Count})", IsEnabled = false };
        menu.Items.Add(header);
        menu.Items.Add(new Separator());

        if (_vm.PlaybackQueue.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "Cola vacía", IsEnabled = false });
        }
        else
        {
            foreach (var queued in _vm.PlaybackQueue.ToList())
            {
                var q = queued;
                var sub = new MenuItem { Header = q.DisplayTitle };
                var playItem = new MenuItem { Header = "▶  Reproducir ahora" };
                playItem.Click += async (_, _) =>
                {
                    _vm.RemoveFromQueue(q);
                    await _vm.PlayItemAsync(q);
                };
                var removeItem = new MenuItem { Header = "✕  Quitar de la cola" };
                removeItem.Click += (_, _) => _vm.RemoveFromQueue(q);
                sub.Items.Add(playItem);
                sub.Items.Add(removeItem);
                menu.Items.Add(sub);
            }

            menu.Items.Add(new Separator());
            var clear = new MenuItem { Header = "🗑  Vaciar cola" };
            clear.Click += (_, _) => _vm.ClearQueue();
            menu.Items.Add(clear);
        }

        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
    }

    private async Task StopPlaybackAndExitAsync()
    {
        _proxyAnimGen++;
        PlayerTransitionProxy.Visibility = Visibility.Collapsed;
        PlayerContainer.Opacity = 1;
        if (MpvSurface.NativeHandle != IntPtr.Zero)
        {
            ShowWindow(MpvSurface.NativeHandle, SwShowNa);
        }
        _progressReportTimer.Stop();
        _upNextTimer.Stop();
        _smtc.UpdatePlaybackStatus(isPlaying: false, isActive: false);
        _tray.UpdateTooltip("Jellyfin Client");
        _overlay?.HideUpNext();
        _overlay?.HidePopups();
        _overlay?.Hide();

        if (_isFullscreen)
        {
            ToggleFullscreen();
        }

        var item = _playingItem;
        var msid = _playingMediaSourceId;
        var pos = _currentPosition;
        _playingItem = null;

        await _mpv.StopPlaybackAsync();
        _sessionStore.Save(_vm.Session);

        _vm.IsPlayerActive = false;
        _vm.IsMiniPlayerActive = false;
        _vm.HasNextEpisode = false;
        _mediaSegments.Clear();
        _activeSegment = null;
        NativePower.AllowSleep();
        ApplyFullPlayerLayout();
        TopNavBar.Visibility = Visibility.Visible;
        SidebarBorder.Visibility = Visibility.Visible;
        _vm.CurrentPage = _pageBeforePlayer;

        if (item is not null)
        {
            await ReportStoppedSafeAsync(item, msid, pos);
        }

        if (_vm.CurrentPage == "Home")
        {
            await _vm.LoadHomeAsync();
        }
        else
        {
            _ = _vm.RefreshResumeSilentlyAsync();
        }
    }

    private void SaveCurrentSeriesTrackPref(int? audioId, int? subId)
    {
        var seriesId = _playingItem?.SeriesId;
        if (string.IsNullOrWhiteSpace(seriesId))
        {
            return;
        }

        if (!_vm.Session.SeriesTrackPreferences.TryGetValue(seriesId, out var pref))
        {
            pref = new SeriesTrackPreference();
            _vm.Session.SeriesTrackPreferences[seriesId] = pref;
        }

        if (audioId.HasValue)
        {
            pref.AudioTrackId = audioId.Value;
            pref.AudioLang = _lastTracks.FirstOrDefault(t => t.Type == "audio" && t.Id == audioId.Value)?.Lang;
        }
        if (subId.HasValue)
        {
            pref.SubtitleTrackId = subId.Value;
            pref.SubLang = subId.Value == 0
                ? "off"
                : _lastTracks.FirstOrDefault(t => t.Type == "sub" && t.Id == subId.Value)?.Lang;
        }
        _sessionStore.Save(_vm.Session);
    }

    private void ApplyPreferredTrackLanguages(List<MpvTrack> tracks)
    {
        // Per-series memory takes precedence over global preferred language
        var seriesId = _playingItem?.SeriesId;
        if (!string.IsNullOrWhiteSpace(seriesId) &&
            _vm.Session.SeriesTrackPreferences.TryGetValue(seriesId, out var seriesPref))
        {
            var audioMatch = !string.IsNullOrWhiteSpace(seriesPref.AudioLang)
                ? tracks.FirstOrDefault(t => t.Type == "audio" && string.Equals(t.Lang, seriesPref.AudioLang, StringComparison.OrdinalIgnoreCase))
                : null;
            if (audioMatch is not null)
            {
                _ = _mpv.SetAudioTrackAsync(audioMatch.Id);
            }
            else if (seriesPref.AudioTrackId is int aId && tracks.Any(t => t.Type == "audio" && t.Id == aId))
            {
                _ = _mpv.SetAudioTrackAsync(aId);
            }

            if (string.Equals(seriesPref.SubLang, "off", StringComparison.OrdinalIgnoreCase))
            {
                _ = _mpv.SetSubtitleTrackAsync(0);
            }
            else
            {
                var subMatch = !string.IsNullOrWhiteSpace(seriesPref.SubLang)
                    ? tracks.FirstOrDefault(t => t.Type == "sub" && string.Equals(t.Lang, seriesPref.SubLang, StringComparison.OrdinalIgnoreCase))
                    : null;
                if (subMatch is not null)
                {
                    _ = _mpv.SetSubtitleTrackAsync(subMatch.Id);
                }
                else if (seriesPref.SubtitleTrackId is int sId && (sId == 0 || tracks.Any(t => t.Type == "sub" && t.Id == sId)))
                {
                    _ = _mpv.SetSubtitleTrackAsync(sId);
                }
            }
            return;
        }

        var audioPref = _vm.Session.PreferredAudioLang?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(audioPref))
        {
            var match = tracks.FirstOrDefault(t =>
                string.Equals(t.Type, "audio", StringComparison.OrdinalIgnoreCase) &&
                (t.Lang?.ToLowerInvariant().StartsWith(audioPref) == true ||
                 t.Title?.ToLowerInvariant().Contains(audioPref) == true));
            if (match is not null && !match.IsSelected)
            {
                _ = _mpv.SetAudioTrackAsync(match.Id);
            }
        }

        var subPref = _vm.Session.PreferredSubLang?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(subPref))
        {
            if (subPref is "none" or "off" or "no")
            {
                _ = _mpv.SetSubtitleTrackAsync(0);
            }
            else
            {
                var match = tracks.FirstOrDefault(t =>
                    string.Equals(t.Type, "sub", StringComparison.OrdinalIgnoreCase) &&
                    (t.Lang?.ToLowerInvariant().StartsWith(subPref) == true ||
                     t.Title?.ToLowerInvariant().Contains(subPref) == true));
                if (match is not null && !match.IsSelected)
                {
                    _ = _mpv.SetSubtitleTrackAsync(match.Id);
                }
            }
        }
    }

    private Func<double, Task<System.Windows.Media.ImageSource?>>? CreateTrickplayProvider(BaseItemDto item, string? mediaSourceId)
    {
        if (item.Trickplay is null || item.Trickplay.Count == 0)
        {
            return null;
        }

        Dictionary<string, TrickplayInfoDto>? byWidth = null;
        if (!string.IsNullOrWhiteSpace(mediaSourceId) && item.Trickplay.TryGetValue(mediaSourceId, out var matched))
        {
            byWidth = matched;
        }
        else
        {
            byWidth = item.Trickplay.Values.FirstOrDefault();
        }

        if (byWidth is null || byWidth.Count == 0)
        {
            return null;
        }

        var entry = byWidth.OrderByDescending(kv => int.TryParse(kv.Key, out var w) ? w : 0).First();
        if (!int.TryParse(entry.Key, out var width) || entry.Value.Interval <= 0 || entry.Value.TileWidth <= 0 || entry.Value.TileHeight <= 0)
        {
            return null;
        }

        var info = entry.Value;
        var thumbsPerTile = info.TileWidth * info.TileHeight;
        var itemId = item.Id;
        var tileCache = new Dictionary<int, System.Windows.Media.Imaging.BitmapImage>();
        var tileOrder = new Queue<int>();

        return async seconds =>
        {
            var thumbIndex = (int)Math.Floor(seconds * 1000.0 / info.Interval);
            if (thumbIndex < 0 || (info.ThumbnailCount > 0 && thumbIndex >= info.ThumbnailCount))
            {
                return null;
            }

            var tileIndex = thumbIndex / thumbsPerTile;
            var offsetInTile = thumbIndex % thumbsPerTile;
            var col = offsetInTile % info.TileWidth;
            var row = offsetInTile / info.TileWidth;

            System.Windows.Media.Imaging.BitmapImage? cachedTile;
            lock (tileCache)
            {
                tileCache.TryGetValue(tileIndex, out cachedTile);
            }

            if (cachedTile is null)
            {
                var url = _api.GetTrickplayTileUrl(itemId, width, tileIndex, mediaSourceId);
                var localPath = await ImageCacheService.GetOrDownloadAsync(url);
                if (localPath is null || !System.IO.File.Exists(localPath))
                {
                    return null;
                }

                cachedTile = await Task.Run(() =>
                {
                    try
                    {
                        var bmp = new System.Windows.Media.Imaging.BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bmp.UriSource = new Uri(localPath, UriKind.Absolute);
                        bmp.EndInit();
                        bmp.Freeze();
                        return bmp;
                    }
                    catch
                    {
                        return null;
                    }
                });

                if (cachedTile is null) return null;

                lock (tileCache)
                {
                    if (!tileCache.ContainsKey(tileIndex))
                    {
                        if (tileCache.Count >= 6)
                        {
                            var oldest = tileOrder.Dequeue();
                            tileCache.Remove(oldest);
                        }
                        tileCache[tileIndex] = cachedTile;
                        tileOrder.Enqueue(tileIndex);
                    }
                }
            }

            try
            {
                var rect = new Int32Rect(col * info.Width, row * info.Height, info.Width, info.Height);
                if (rect.X + rect.Width > cachedTile.PixelWidth || rect.Y + rect.Height > cachedTile.PixelHeight)
                {
                    return null;
                }

                var cropped = new System.Windows.Media.Imaging.CroppedBitmap(cachedTile, rect);
                cropped.Freeze();
                return cropped;
            }
            catch
            {
                return null;
            }
        };
    }

    private void OnMiniDragRequested(double dx, double dy)
    {
        if (!_isMiniPlayer) return;
        var m = PlayerContainer.Margin;
        var maxRight = Math.Max(0, ActualWidth - PlayerContainer.ActualWidth - 16);
        var maxBottom = Math.Max(0, ActualHeight - PlayerContainer.ActualHeight - 68);
        var newRight = Math.Clamp(m.Right - dx, 12, maxRight);
        var newBottom = Math.Clamp(m.Bottom - dy, 80, maxBottom);
        PlayerContainer.Margin = new Thickness(0, 0, newRight, newBottom);
        SyncOverlayBounds();
    }

    private void SnapMiniPlayerToNearestCorner()
    {
        if (!_isMiniPlayer) return;
        var w = PlayerContainer.ActualWidth > 0 ? PlayerContainer.ActualWidth : 384;
        var h = PlayerContainer.ActualHeight > 0 ? PlayerContainer.ActualHeight : 216;
        var m = PlayerContainer.Margin;

        var leftMargin = ActualWidth - w - m.Right;
        var topMargin = ActualHeight - h - m.Bottom;

        var snapLeft = leftMargin < ActualWidth / 2.0 - w / 2.0;
        var snapTop = topMargin < ActualHeight / 2.0 - h / 2.0;

        var targetRight = snapLeft ? Math.Max(220, ActualWidth - w - 220) : 20;
        var targetBottom = snapTop ? Math.Max(88, ActualHeight - h - 72) : 88;
        AnimatePlayerBounds(w, h, w, h, m, new Thickness(0, 0, targetRight, targetBottom), 180, UpdateDockSeekBarVisual);
    }

    private void Shelf_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer sv && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            var delta = e.Delta > 0 ? -240 : 240;
            var baseOffset = _activeScrolls.TryGetValue(sv, out var state) ? state.TargetOffset : sv.HorizontalOffset;
            SmoothScrollHorizontal(sv, Math.Clamp(baseOffset + delta, 0, sv.ScrollableWidth));
            e.Handled = true;
        }
    }

    private void ShelfScrollLeft_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ScrollViewer sv)
        {
            var baseOffset = _activeScrolls.TryGetValue(sv, out var state) ? state.TargetOffset : sv.HorizontalOffset;
            SmoothScrollHorizontal(sv, Math.Max(0, baseOffset - 540));
        }
    }

    private void ShelfScrollRight_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ScrollViewer sv)
        {
            var baseOffset = _activeScrolls.TryGetValue(sv, out var state) ? state.TargetOffset : sv.HorizontalOffset;
            SmoothScrollHorizontal(sv, Math.Min(sv.ScrollableWidth, baseOffset + 540));
        }
    }

    private void SmoothScrollHorizontal(ScrollViewer sv, double targetOffset)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            sv.ScrollToHorizontalOffset(targetOffset);
            return;
        }

        if (_activeScrolls.TryGetValue(sv, out var existing))
        {
            // Retarget smoothly from current position within the existing single render loop
            existing.StartOffset = sv.HorizontalOffset;
            existing.TargetOffset = targetOffset;
            existing.StartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            return;
        }

        var startOffset = sv.HorizontalOffset;
        if (Math.Abs(targetOffset - startOffset) < 1) return;

        var state = new ScrollAnimState
        {
            StartOffset = startOffset,
            TargetOffset = targetOffset,
            StartTicks = System.Diagnostics.Stopwatch.GetTimestamp()
        };
        const double durationSec = 0.24;

        void OnRender(object? s, EventArgs a)
        {
            var elapsed = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - state.StartTicks) / System.Diagnostics.Stopwatch.Frequency;
            var t = Math.Clamp(elapsed / durationSec, 0, 1);
            var eased = 1.0 - Math.Pow(1.0 - t, 3); // CubicEaseOut
            sv.ScrollToHorizontalOffset(state.StartOffset + (state.TargetOffset - state.StartOffset) * eased);
            if (t >= 1)
            {
                System.Windows.Media.CompositionTarget.Rendering -= OnRender;
                _activeScrolls.Remove(sv);
            }
        }

        state.Handler = OnRender;
        _activeScrolls[sv] = state;
        System.Windows.Media.CompositionTarget.Rendering += OnRender;
    }

    private void DockSeekBar_MouseEnter(object sender, MouseEventArgs e)
    {
        DockSeekTrackScale.ScaleY = 1.67;
        DockSeekFillScale.ScaleY = 1.67;
        if (SystemParameters.ClientAreaAnimation)
        {
            var anim = new DoubleAnimation(1.0, 1.67, TimeSpan.FromMilliseconds(110))
            {
                EasingFunction = SharedCubicOut,
                FillBehavior = FillBehavior.Stop
            };
            DockSeekTrackScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, anim);
            DockSeekFillScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, anim);
        }
        if (_currentDuration > 0)
        {
            DockSeekHoverTip.Visibility = Visibility.Visible;
        }
    }

    private void DockSeekBar_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_isDraggingDockSeek) return;
        DockSeekTrackScale.ScaleY = 1.0;
        DockSeekFillScale.ScaleY = 1.0;
        if (SystemParameters.ClientAreaAnimation)
        {
            var anim = new DoubleAnimation(1.67, 1.0, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = SharedCubicOut,
                FillBehavior = FillBehavior.Stop
            };
            DockSeekTrackScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, anim);
            DockSeekFillScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, anim);
        }
        DockSeekHoverTip.Visibility = Visibility.Collapsed;
    }

    private async Task ReportProgressSafeAsync()
    {
        if (_playingItem is null || !_vm.IsPlayerActive)
        {
            return;
        }

        try
        {
            await _api.ReportPlaybackProgressAsync(new PlaybackProgressInfo
            {
                ItemId = _playingItem.Id,
                MediaSourceId = _playingMediaSourceId,
                PlayMethod = "DirectPlay",
                IsPaused = _isPaused,
                IsMuted = _isMuted,
                VolumeLevel = (int)Math.Clamp(_volume, 0, 100),
                PositionTicks = TimeSpan.FromSeconds(Math.Max(0, _currentPosition)).Ticks
            });
        }
        catch
        {
            // Ignore transient network errors.
        }
    }

    private async Task ReportStoppedSafeAsync(BaseItemDto item, string? mediaSourceId, double positionSeconds)
    {
        try
        {
            await _api.ReportPlaybackStoppedAsync(new PlaybackStopInfo
            {
                ItemId = item.Id,
                MediaSourceId = mediaSourceId,
                PositionTicks = TimeSpan.FromSeconds(Math.Max(0, positionSeconds)).Ticks
            });
        }
        catch
        {
            // Ignore.
        }
    }

    private void MinimizePlayer()
    {
        if (!_vm.IsPlayerActive || _isMiniPlayer)
        {
            return;
        }

        if (_isFullscreen)
        {
            ToggleFullscreen();
        }

        _isMiniPlayer = true;
        _vm.IsMiniPlayerActive = true;

        var startW = PlayerContainer.ActualWidth > 0 ? PlayerContainer.ActualWidth : ActualWidth;
        var startH = PlayerContainer.ActualHeight > 0 ? PlayerContainer.ActualHeight : ActualHeight;

        // Hide the transparent overlay HWND during resize to avoid cross-HWND tearing/lag
        _overlay?.Hide();
        _overlay?.SetMiniMode(true);

        TopNavBar.BeginAnimation(OpacityProperty, null);
        SidebarBorder.BeginAnimation(OpacityProperty, null);
        TopNavBar.Opacity = 0;
        SidebarBorder.Opacity = 0;
        TopNavBar.Visibility = Visibility.Visible;
        SidebarBorder.Visibility = _vm.IsSidebarVisible ? Visibility.Visible : Visibility.Collapsed;
        _suppressNextPageTransition = true;
        _vm.CurrentPage = _pageBeforePlayer;

        BottomPlayerBar.BeginAnimation(OpacityProperty, null);
        BottomPlayerBarTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        BottomPlayerBar.Opacity = 0;
        BottomPlayerBarTransform.Y = 64;

        var miniW = ActualWidth >= 1400 ? 432.0 : 384.0;
        var miniH = Math.Round(miniW * 9.0 / 16.0);

        // Defer animation start until after layout of the revealed shell completes, so t=0 never skips frames
        Dispatcher.BeginInvoke(() =>
        {
            if (!_vm.IsPlayerActive || !_isMiniPlayer) return;

            TopNavBar.Opacity = 1;
            SidebarBorder.Opacity = 1;
            BottomPlayerBar.Opacity = 1;
            BottomPlayerBarTransform.Y = 0;

            if (SystemParameters.ClientAreaAnimation)
            {
                var chromeFade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = SharedCubicOut,
                    FillBehavior = FillBehavior.Stop
                };
                TopNavBar.BeginAnimation(OpacityProperty, chromeFade);
                SidebarBorder.BeginAnimation(OpacityProperty, chromeFade);

                BottomPlayerBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = SharedCubicOut,
                    FillBehavior = FillBehavior.Stop
                });
                BottomPlayerBarTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(64, 0, TimeSpan.FromMilliseconds(240))
                {
                    EasingFunction = SharedQuarticOut,
                    FillBehavior = FillBehavior.Stop
                });
            }

            var hostW = PlayerContainer.Parent is FrameworkElement p1 && p1.ActualWidth > 0 ? p1.ActualWidth : ActualWidth;
            var hostH = PlayerContainer.Parent is FrameworkElement p2 && p2.ActualHeight > 0 ? p2.ActualHeight : ActualHeight;
            var fromRect = new Rect(0, 0, hostW, hostH);
            var toRect = new Rect(Math.Max(0, hostW - miniW - 20), Math.Max(0, hostH - miniH - 88), miniW, miniH);

            AnimatePlayerWithGpuProxy(
                fromRect,
                toRect,
                210,
                () =>
                {
                    PlayerContainer.HorizontalAlignment = HorizontalAlignment.Right;
                    PlayerContainer.VerticalAlignment = VerticalAlignment.Bottom;
                    PlayerContainer.Width = miniW;
                    PlayerContainer.Height = miniH;
                    PlayerContainer.Margin = new Thickness(0, 0, 20, 88);
                },
                () =>
                {
                    UpdateDockSeekBarVisual();
                    SyncOverlayBounds();
                    if (_overlay is not null && _vm.IsPlayerActive && _isMiniPlayer)
                    {
                        _overlay.Show();
                        SyncOverlayBounds();
                    }
                });
        }, DispatcherPriority.Render);
    }

    private void AnimatePlayerWithGpuProxy(
        Rect fromRect,
        Rect toRect,
        int durationMs,
        Action applyTargetLayoutOnce,
        Action onComplete)
    {
        CancelActivePlayerAnimation();
        var gen = ++_proxyAnimGen;

        ProxyScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, null);
        ProxyScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
        ProxyTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
        ProxyTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        PlayerTransitionProxy.BeginAnimation(OpacityProperty, null);

        var hostW = PlayerContainer.Parent is FrameworkElement p1 && p1.ActualWidth > 0 ? p1.ActualWidth : ActualWidth;
        var hostH = PlayerContainer.Parent is FrameworkElement p2 && p2.ActualHeight > 0 ? p2.ActualHeight : ActualHeight;

        if (!SystemParameters.ClientAreaAnimation || hostW <= 0 || hostH <= 0 || durationMs <= 0)
        {
            PlayerTransitionProxy.Visibility = Visibility.Collapsed;
            applyTargetLayoutOnce();
            onComplete();
            return;
        }

        Controls.CachedImage.SetSourceUrl(
            ProxyBackdropImg,
            _playingItem?.BackdropUrl ?? _playingItem?.EpisodeThumbUrl ?? _playingItem?.PosterUrl);

        var hwnd = MpvSurface.NativeHandle;
        if (hwnd != IntPtr.Zero)
        {
            // Hide native mpv HWND while pure-WPF GPU proxy animates at 60/120/144Hz
            ShowWindow(hwnd, SwHide);
        }
        PlayerContainer.Opacity = 0;

        // Resize mpv ONCE to its final target size invisibly (eliminates 30x DXGI ResizeBuffers stutter)
        applyTargetLayoutOnce();

        var fromSx = Math.Clamp(fromRect.Width / hostW, 0.05, 1.0);
        var fromSy = Math.Clamp(fromRect.Height / hostH, 0.05, 1.0);
        var toSx = Math.Clamp(toRect.Width / hostW, 0.05, 1.0);
        var toSy = Math.Clamp(toRect.Height / hostH, 0.05, 1.0);

        ProxyScale.ScaleX = toSx;
        ProxyScale.ScaleY = toSy;
        ProxyTranslate.X = toRect.X;
        ProxyTranslate.Y = toRect.Y;
        PlayerTransitionProxy.Opacity = 1;
        PlayerTransitionProxy.Visibility = Visibility.Visible;

        var dur = TimeSpan.FromMilliseconds(durationMs);
        var sxAnim = new DoubleAnimation(fromSx, toSx, dur) { EasingFunction = SharedQuarticOut, FillBehavior = FillBehavior.Stop };
        var syAnim = new DoubleAnimation(fromSy, toSy, dur) { EasingFunction = SharedQuarticOut, FillBehavior = FillBehavior.Stop };
        var xAnim = new DoubleAnimation(fromRect.X, toRect.X, dur) { EasingFunction = SharedQuarticOut, FillBehavior = FillBehavior.Stop };
        var yAnim = new DoubleAnimation(fromRect.Y, toRect.Y, dur) { EasingFunction = SharedQuarticOut, FillBehavior = FillBehavior.Stop };

        yAnim.Completed += (_, _) =>
        {
            if (gen != _proxyAnimGen) return;
            PlayerContainer.Opacity = 1;
            PlayerTransitionProxy.Visibility = Visibility.Collapsed;
            if (hwnd != IntPtr.Zero && _vm.IsPlayerActive)
            {
                ShowWindow(hwnd, SwShowNa);
            }
            onComplete();
        };

        ProxyScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, sxAnim);
        ProxyScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, syAnim);
        ProxyTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, xAnim);
        ProxyTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, yAnim);
    }

    private void CancelActivePlayerAnimation()
    {
        if (_activePlayerAnim is not null)
        {
            System.Windows.Media.CompositionTarget.Rendering -= _activePlayerAnim;
            _activePlayerAnim = null;
        }
    }

    private void AnimatePlayerBounds(
        double fromW,
        double fromH,
        double toW,
        double toH,
        Thickness fromM,
        Thickness toM,
        int durationMs,
        Action? onComplete = null,
        bool syncOverlayEachFrame = true)
    {
        CancelActivePlayerAnimation();

        PlayerContainer.HorizontalAlignment = HorizontalAlignment.Right;
        PlayerContainer.VerticalAlignment = VerticalAlignment.Bottom;

        if (!SystemParameters.ClientAreaAnimation || durationMs <= 0)
        {
            PlayerContainer.Width = Math.Round(toW);
            PlayerContainer.Height = Math.Round(toH);
            PlayerContainer.Margin = toM;
            onComplete?.Invoke();
            return;
        }

        var lastW = Math.Round(fromW);
        var lastH = Math.Round(fromH);
        var lastR = Math.Round(fromM.Right);
        var lastB = Math.Round(fromM.Bottom);

        PlayerContainer.Width = lastW;
        PlayerContainer.Height = lastH;
        PlayerContainer.Margin = new Thickness(Math.Round(fromM.Left), Math.Round(fromM.Top), lastR, lastB);

        var hwnd = MpvSurface.NativeHandle;
        var source = PresentationSource.FromVisual(this);
        var hostW = PlayerContainer.Parent is FrameworkElement parent ? parent.ActualWidth : ActualWidth;
        var hostH = PlayerContainer.Parent is FrameworkElement parent2 ? parent2.ActualHeight : ActualHeight;

        var startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        var durationSec = durationMs / 1000.0;
        double dpiX = 1.0, dpiY = 1.0;
        if (source?.CompositionTarget is not null)
        {
            dpiX = source.CompositionTarget.TransformToDevice.M11;
            dpiY = source.CompositionTarget.TransformToDevice.M22;
        }

        var canUseWin32Direct = !syncOverlayEachFrame && hwnd != IntPtr.Zero && hostW > 0 && hostH > 0;
        if (canUseWin32Direct)
        {
            // Keep WPF container background transparent while native HWND animates directly, so the library shows through
            PlayerContainer.Background = System.Windows.Media.Brushes.Transparent;
        }

        void ApplyFinalWpfLayout()
        {
            PlayerContainer.Background = System.Windows.Media.Brushes.Black;
            PlayerContainer.Width = Math.Round(toW);
            PlayerContainer.Height = Math.Round(toH);
            PlayerContainer.Margin = new Thickness(
                Math.Round(toM.Left),
                Math.Round(toM.Top),
                Math.Round(toM.Right),
                Math.Round(toM.Bottom));
        }

        void OnRender(object? s, EventArgs a)
        {
            var elapsed = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) / System.Diagnostics.Stopwatch.Frequency;
            var t = Math.Clamp(elapsed / durationSec, 0, 1);
            // Smooth CubicEaseInOut avoids harsh snap at t=0 and lands gently
            var e = t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3) / 2.0;

            var w = Math.Round(fromW + (toW - fromW) * e);
            var h = Math.Round(fromH + (toH - fromH) * e);
            var r = Math.Round(fromM.Right + (toM.Right - fromM.Right) * e);
            var b = Math.Round(fromM.Bottom + (toM.Bottom - fromM.Bottom) * e);

            if (w != lastW || h != lastH || r != lastR || b != lastB || t >= 1)
            {
                lastW = w;
                lastH = h;
                lastR = r;
                lastB = b;

                if (canUseWin32Direct)
                {
                    // Move native mpv child HWND directly with zero WPF Measure/Arrange layout passes!
                    var xDip = Math.Max(0, hostW - w - r);
                    var yDip = Math.Max(0, hostH - h - b);
                    SetWindowPos(
                        hwnd,
                        IntPtr.Zero,
                        (int)Math.Round(xDip * dpiX),
                        (int)Math.Round(yDip * dpiY),
                        Math.Max(1, (int)Math.Round(w * dpiX)),
                        Math.Max(1, (int)Math.Round(h * dpiY)),
                        SwpNoZOrder | SwpNoActivate | SwpNoCopyBits);
                }
                else
                {
                    PlayerContainer.Width = w;
                    PlayerContainer.Height = h;
                    PlayerContainer.Margin = new Thickness(
                        Math.Round(fromM.Left + (toM.Left - fromM.Left) * e),
                        Math.Round(fromM.Top + (toM.Top - fromM.Top) * e),
                        r,
                        b);

                    if (syncOverlayEachFrame)
                    {
                        SyncOverlayBounds();
                    }
                }
            }

            if (t >= 1)
            {
                CancelActivePlayerAnimation();
                ApplyFinalWpfLayout();
                onComplete?.Invoke();
            }
        }

        _activePlayerAnim = OnRender;
        System.Windows.Media.CompositionTarget.Rendering += OnRender;
    }

    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoCopyBits = 0x0100;
    private const int SwHide = 0;
    private const int SwShowNa = 8;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private EventHandler? _activeSidebarAnim;

    private void CancelActiveSidebarAnimation()
    {
        if (_activeSidebarAnim is not null)
        {
            System.Windows.Media.CompositionTarget.Rendering -= _activeSidebarAnim;
            _activeSidebarAnim = null;
        }
    }

    private void AnimateSidebarToggle(bool show)
    {
        var wasCollapsed = SidebarBorder.Visibility != Visibility.Visible;
        var fromOpacity = wasCollapsed ? 0.0 : SidebarBorder.Opacity;

        CancelActiveSidebarAnimation();
        SidebarBorder.BeginAnimation(OpacityProperty, null);

        var targetWidth = show ? 204.0 : 0.0;
        var targetOpacity = show ? 1.0 : 0.0;

        if (!SystemParameters.ClientAreaAnimation)
        {
            SidebarBorder.CacheMode = null;
            SidebarColumn.Width = new GridLength(targetWidth);
            SidebarBorder.Opacity = targetOpacity;
            SidebarBorder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (show)
        {
            SidebarBorder.Visibility = Visibility.Visible;
        }

        var startWidth = SidebarColumn.ActualWidth;
        if (Math.Abs(targetWidth - startWidth) < 1)
        {
            SidebarBorder.CacheMode = null;
            SidebarColumn.Width = new GridLength(targetWidth);
            SidebarBorder.Opacity = targetOpacity;
            SidebarBorder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        SidebarToggleRotate.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,
            new DoubleAnimation(0, 90, TimeSpan.FromMilliseconds(140))
            {
                AutoReverse = true,
                EasingFunction = SharedCubicOut,
                FillBehavior = FillBehavior.Stop
            });

        var startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        const double durationSec = 0.22;
        var lastRounded = Math.Round(startWidth);

        SidebarBorder.CacheMode = TransitionBitmapCache;
        SidebarBorder.Opacity = targetOpacity;
        SidebarBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(fromOpacity, targetOpacity, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = SharedCubicOut,
            FillBehavior = FillBehavior.Stop
        });

        void OnRender(object? s, EventArgs a)
        {
            var elapsed = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) / System.Diagnostics.Stopwatch.Frequency;
            var t = Math.Clamp(elapsed / durationSec, 0, 1);
            var eased = 1.0 - Math.Pow(1.0 - t, 3); // CubicEaseOut
            var w = Math.Round(startWidth + (targetWidth - startWidth) * eased);

            if (w != lastRounded || t >= 1)
            {
                lastRounded = w;
                SidebarColumn.Width = new GridLength(w);
            }

            if (t >= 1)
            {
                CancelActiveSidebarAnimation();
                SidebarBorder.CacheMode = null;
                SidebarColumn.Width = new GridLength(targetWidth);
                if (!show)
                {
                    SidebarBorder.Visibility = Visibility.Collapsed;
                }
            }
        }

        _activeSidebarAnim = OnRender;
        System.Windows.Media.CompositionTarget.Rendering += OnRender;
    }

    private void AnimatePageTransition()
    {
        if (_suppressNextPageTransition)
        {
            _suppressNextPageTransition = false;
            return;
        }

        if (ContentHost is null || !SystemParameters.ClientAreaAnimation)
        {
            return;
        }

        // Skip invisible background transitions while full-window video covers ContentHost
        if (_vm.IsPlayerActive && !_isMiniPlayer)
        {
            return;
        }

        ContentHost.BeginAnimation(OpacityProperty, null);
        ContentHostTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        ContentHost.Opacity = 1.0;
        ContentHostTransform.Y = 0.0;
        ContentHost.CacheMode = TransitionBitmapCache;

        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(165))
        {
            EasingFunction = SharedCubicOut,
            FillBehavior = FillBehavior.Stop
        };
        var slide = new DoubleAnimation(12.0, 0.0, TimeSpan.FromMilliseconds(185))
        {
            EasingFunction = SharedCubicOut,
            FillBehavior = FillBehavior.Stop
        };
        slide.Completed += (_, _) =>
        {
            // Release BitmapCache so resting text keeps crisp ClearType sub-pixel rendering
            ContentHost.CacheMode = null;
        };

        ContentHost.BeginAnimation(OpacityProperty, fade);
        ContentHostTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slide);
    }

    private void RestorePlayer()
    {
        if (!_vm.IsPlayerActive)
        {
            return;
        }

        _pageBeforePlayer = _vm.CurrentPage;
        var hostW = PlayerContainer.Parent is FrameworkElement p1 && p1.ActualWidth > 0 ? p1.ActualWidth : ActualWidth;
        var hostH = PlayerContainer.Parent is FrameworkElement p2 && p2.ActualHeight > 0 ? p2.ActualHeight : ActualHeight;

        var curW = PlayerContainer.ActualWidth > 0 ? PlayerContainer.ActualWidth : 384;
        var curH = PlayerContainer.ActualHeight > 0 ? PlayerContainer.ActualHeight : 216;
        var curM = PlayerContainer.Margin;
        var fromRect = new Rect(
            Math.Max(0, hostW - curW - curM.Right),
            Math.Max(0, hostH - curH - curM.Bottom),
            curW,
            curH);
        var toRect = new Rect(0, 0, hostW, hostH);

        // Hide overlay while expanding so video expands cleanly with zero trailing HWND lag
        _overlay?.Hide();

        if (SystemParameters.ClientAreaAnimation)
        {
            BottomPlayerBar.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = SharedQuarticOut,
                FillBehavior = FillBehavior.Stop
            });
            BottomPlayerBarTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(0, 64, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = SharedQuarticOut,
                FillBehavior = FillBehavior.Stop
            });
        }

        AnimatePlayerWithGpuProxy(
            fromRect,
            toRect,
            210,
            ApplyFullPlayerLayout,
            () =>
            {
                TopNavBar.Visibility = Visibility.Collapsed;
                SidebarBorder.Visibility = Visibility.Collapsed;
                _overlay?.SetMiniMode(false);
                if (_overlay is not null && _vm.IsPlayerActive && !_isMiniPlayer)
                {
                    _overlay.Show();
                    Dispatcher.BeginInvoke(SyncOverlayBounds, DispatcherPriority.Loaded);
                }
            });
    }

    private void ApplyFullPlayerLayout()
    {
        _isMiniPlayer = false;
        _vm.IsMiniPlayerActive = false;
        PlayerContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
        PlayerContainer.VerticalAlignment = VerticalAlignment.Stretch;
        PlayerContainer.Width = double.NaN;
        PlayerContainer.Height = double.NaN;
        PlayerContainer.Margin = new Thickness(0);
    }

    private void UpdateDockSeekBarVisual()
    {
        var width = DockSeekBarHitArea.ActualWidth;
        if (width <= 0 || _currentDuration <= 0)
        {
            DockSeekBarFill.Width = 0;
            return;
        }

        DockSeekBarFill.Width = width * Math.Clamp(_currentPosition / _currentDuration, 0, 1);
    }

    private static string FormatShortTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) return "00:00";
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }

    private void DockSeekBar_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateDockSeekBarVisual();

    private void DockSeekBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_currentDuration <= 0 || DockSeekBarHitArea.ActualWidth <= 0) return;
        _isDraggingDockSeek = true;
        DockSeekBarHitArea.CaptureMouse();
        var ratio = Math.Clamp(e.GetPosition(DockSeekBarHitArea).X / DockSeekBarHitArea.ActualWidth, 0, 1);
        _currentPosition = ratio * _currentDuration;
        UpdateDockSeekBarVisual();
        _vm.MiniTimeText = $"{FormatShortTime(_currentPosition)} / {FormatShortTime(_currentDuration)}";
    }

    private void DockSeekBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (_currentDuration <= 0 || DockSeekBarHitArea.ActualWidth <= 0) return;
        var pos = e.GetPosition(DockSeekBarHitArea);
        var ratio = Math.Clamp(pos.X / DockSeekBarHitArea.ActualWidth, 0, 1);
        var hoverSeconds = ratio * _currentDuration;

        DockSeekHoverTip.Visibility = Visibility.Visible;
        DockSeekHoverTipText.Text = FormatShortTime(hoverSeconds);
        double tipWidth = DockSeekHoverTip.ActualWidth;
        if (tipWidth <= 0)
        {
            DockSeekHoverTip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            tipWidth = DockSeekHoverTip.DesiredSize.Width;
        }
        var maxX = Math.Max(8, DockSeekBarHitArea.ActualWidth - tipWidth - 8);
        DockSeekHoverTipTransform.X = Math.Clamp(pos.X - tipWidth / 2.0, 8, maxX);

        if (!_isDraggingDockSeek) return;
        _currentPosition = hoverSeconds;
        UpdateDockSeekBarVisual();
        var sec = (int)_currentPosition;
        var dur = (int)_currentDuration;
        if (sec != _lastFormattedSec || dur != _lastFormattedDur)
        {
            _lastFormattedSec = sec;
            _lastFormattedDur = dur;
            _vm.MiniTimeText = $"{FormatShortTime(_currentPosition)} / {FormatShortTime(_currentDuration)}";
        }
    }

    private async void DockSeekBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingDockSeek) return;
        _isDraggingDockSeek = false;
        DockSeekBarHitArea.ReleaseMouseCapture();
        if (_currentDuration <= 0 || DockSeekBarHitArea.ActualWidth <= 0) return;
        var ratio = Math.Clamp(e.GetPosition(DockSeekBarHitArea).X / DockSeekBarHitArea.ActualWidth, 0, 1);
        var target = ratio * _currentDuration;
        _currentPosition = target;
        UpdateDockSeekBarVisual();
        await _mpv.SeekAbsoluteAsync(target);
        await ReportProgressSafeAsync();
    }

    private void DockTracksBtn_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var audioHeader = new MenuItem { Header = "Audio", IsEnabled = false };
        menu.Items.Add(audioHeader);
        foreach (var t in _lastTracks.Where(x => string.Equals(x.Type, "audio", StringComparison.OrdinalIgnoreCase)))
        {
            var id = t.Id;
            var mi = new MenuItem { Header = (t.IsSelected ? "✓ " : "   ") + t.DisplayName };
            mi.Click += async (_, _) =>
            {
                await _mpv.SetAudioTrackAsync(id);
                SaveCurrentSeriesTrackPref(audioId: id, subId: null);
            };
            menu.Items.Add(mi);
        }

        menu.Items.Add(new Separator());
        var subHeader = new MenuItem { Header = "Subtítulos", IsEnabled = false };
        menu.Items.Add(subHeader);
        var offMi = new MenuItem { Header = "Desactivados" };
        offMi.Click += async (_, _) =>
        {
            await _mpv.SetSubtitleTrackAsync(0);
            SaveCurrentSeriesTrackPref(audioId: null, subId: 0);
        };
        menu.Items.Add(offMi);
        foreach (var t in _lastTracks.Where(x => string.Equals(x.Type, "sub", StringComparison.OrdinalIgnoreCase)))
        {
            var id = t.Id;
            var mi = new MenuItem { Header = (t.IsSelected ? "✓ " : "   ") + t.DisplayName };
            mi.Click += async (_, _) =>
            {
                await _mpv.SetSubtitleTrackAsync(id);
                SaveCurrentSeriesTrackPref(audioId: null, subId: id);
            };
            menu.Items.Add(mi);
        }

        menu.Items.Add(new Separator());
        var normMi = new MenuItem { Header = (_audioNormEnabled ? "✓ " : "   ") + "Normalizar audio (dynaudnorm)" };
        normMi.Click += async (_, _) =>
        {
            _audioNormEnabled = !_audioNormEnabled;
            await _mpv.SetAudioNormalizationAsync(_audioNormEnabled);
            ShowGlobalToast(_audioNormEnabled ? "Normalización de audio activada." : "Normalización de audio desactivada.");
        };
        menu.Items.Add(normMi);

        menu.Items.Add(new Separator());
        var speedHeader = new MenuItem { Header = "Velocidad", IsEnabled = false };
        menu.Items.Add(speedHeader);
        foreach (var spd in new[] { 0.75, 1.0, 1.25, 1.5, 2.0 })
        {
            var s = spd;
            var mi = new MenuItem { Header = $"{s:0.##}x" };
            mi.Click += async (_, _) => await _mpv.SetSpeedAsync(s);
            menu.Items.Add(mi);
        }

        menu.Items.Add(new Separator());
        var eqHeader = new MenuItem { Header = "Imagen (Brillo / Contraste)", IsEnabled = false };
        menu.Items.Add(eqHeader);
        foreach (var (label, prop, val) in new[]
        {
            ("Brillo +10", "brightness", 10),
            ("Brillo normal", "brightness", 0),
            ("Contraste +10", "contrast", 10),
            ("Contraste normal", "contrast", 0),
            ("Saturación +15", "saturation", 15),
            ("Saturación normal", "saturation", 0)
        })
        {
            var p = prop;
            var v = val;
            var mi = new MenuItem { Header = label };
            mi.Click += async (_, _) => await _mpv.SetVideoEqAsync(p, v);
            menu.Items.Add(mi);
        }

        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
    }

    private void DockExpand_Click(object sender, RoutedEventArgs e) => RestorePlayer();
    private async void DockPlayPause_Click(object sender, RoutedEventArgs e) => await _mpv.TogglePauseAsync();
    private async void DockSeekBack_Click(object sender, RoutedEventArgs e) => await _mpv.SeekRelativeAsync(-10);
    private async void DockSeekForward_Click(object sender, RoutedEventArgs e) => await _mpv.SeekRelativeAsync(30);
    private async Task PlayPreviousEpisodeAsync()
    {
        if (_previousEpisode is null) return;
        _upNextTimer.Stop();
        _overlay?.HideUpNext();

        var previous = _playingItem;
        if (previous is not null)
        {
            await ReportStoppedSafeAsync(previous, _playingMediaSourceId, _currentPosition);
        }

        var fullPrev = await _api.GetItemAsync(_previousEpisode.Id);
        await StartPlaybackAsync(fullPrev, 0);
    }

    private void OpenLogsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppLogger.LogDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = AppLogger.LogDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("No se pudo abrir la carpeta de logs", ex);
        }
    }

    private async void DockPrev_Click(object sender, RoutedEventArgs e) => await PlayPreviousEpisodeAsync();
    private async void DockNext_Click(object sender, RoutedEventArgs e) => await PlayNextEpisodeAsync();
    private async void DockStop_Click(object sender, RoutedEventArgs e) => await StopPlaybackAndExitAsync();
    private async void DockMute_Click(object sender, RoutedEventArgs e) => await _mpv.ToggleMuteAsync();

    private async void DockVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ignoreDockVolume && _vm is { IsPlayerActive: true })
        {
            _volume = e.NewValue;
            await _mpv.SetVolumeAsync(e.NewValue);
        }
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _previousWindowState = WindowState;
            _previousWindowStyle = WindowStyle;
            _previousResizeMode = ResizeMode;
            _previousBounds = new Rect(Left, Top, Width, Height);

            var monitorBounds = GetCurrentMonitorBounds();
            if (_vm.SelectedMonitorIndex >= 0)
            {
                var monitors = ScreenHelper.GetMonitorBounds();
                if (_vm.SelectedMonitorIndex < monitors.Count)
                {
                    monitorBounds = monitors[_vm.SelectedMonitorIndex];
                }
            }

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Normal;
            Topmost = true;
            Left = monitorBounds.Left;
            Top = monitorBounds.Top;
            Width = monitorBounds.Width;
            Height = monitorBounds.Height;
            _isFullscreen = true;
            if (_overlay is not null)
            {
                _overlay.Topmost = true;
            }
        }
        else
        {
            Topmost = false;
            if (_overlay is not null)
            {
                _overlay.Topmost = false;
            }
            WindowStyle = _previousWindowStyle;
            ResizeMode = _previousResizeMode;
            Left = _previousBounds.Left;
            Top = _previousBounds.Top;
            Width = _previousBounds.Width;
            Height = _previousBounds.Height;
            WindowState = _previousWindowState;
            _isFullscreen = false;
        }

        Dispatcher.BeginInvoke(SyncOverlayBounds, DispatcherPriority.Loaded);
    }

    private Rect GetCurrentMonitorBounds()
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var topLeft = new Point(info.rcMonitor.Left, info.rcMonitor.Top);
                var bottomRight = new Point(info.rcMonitor.Right, info.rcMonitor.Bottom);
                var source = PresentationSource.FromVisual(this);
                if (source?.CompositionTarget is not null)
                {
                    topLeft = source.CompositionTarget.TransformFromDevice.Transform(topLeft);
                    bottomRight = source.CompositionTarget.TransformFromDevice.Transform(bottomRight);
                }

                return new Rect(topLeft, bottomRight);
            }
        }
        catch
        {
            // Fallback to primary screen dimensions.
        }

        return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
    }

    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        _vm.SearchQuery = string.Empty;
        GlobalSearchBox.Focus();
    }

    private void QualityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string tag } } || !int.TryParse(tag, out var mbps))
        {
            return;
        }
        _vm.SelectedQualityMbps = mbps;
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is ComboBox { SelectedItem: ComboBoxItem { Tag: string theme } })
        {
            _vm.SelectedTheme = theme;
        }
    }

    private void SkinCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is ComboBox { SelectedItem: ComboBoxItem { Tag: string skin } })
        {
            _vm.SelectedSkin = skin;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    private void SyncOverlayBounds()
    {
        if (_overlay is null || !_vm.IsPlayerActive || PlayerContainer.ActualWidth <= 0 || PlayerContainer.ActualHeight <= 0)
        {
            return;
        }

        try
        {
            var topLeft = PlayerContainer.PointToScreen(new Point(0, 0));
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget is not null)
            {
                topLeft = source.CompositionTarget.TransformFromDevice.Transform(topLeft);
            }

            _overlay.Left = topLeft.X;
            _overlay.Top = topLeft.Y;
            _overlay.Width = PlayerContainer.ActualWidth;
            _overlay.Height = PlayerContainer.ActualHeight;
        }
        catch
        {
            // Ignore if visual is not yet connected.
        }
    }

    private void MainWindow_BoundsChanged(object? sender, EventArgs e) => SyncOverlayBounds();

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (_overlay is null) return;
        if (WindowState == WindowState.Minimized)
        {
            _overlay.Hide();
        }
        else if (_vm.IsPlayerActive)
        {
            _overlay.Show();
            SyncOverlayBounds();
        }
    }

    private static readonly HashSet<string> SupportedVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".ts", ".m2ts"
    };

    private static readonly HashSet<string> SupportedSubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".vtt", ".sub"
    };

    private void MainWindow_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            var ext = System.IO.Path.GetExtension(files[0]);
            var canAccept = SupportedVideoExtensions.Contains(ext) ||
                            (_vm.IsPlayerActive && SupportedSubtitleExtensions.Contains(ext));
            e.Effects = canAccept ? DragDropEffects.Copy : DragDropEffects.None;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private async void MainWindow_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
        {
            return;
        }

        var path = files[0];
        if (!System.IO.File.Exists(path))
        {
            return;
        }

        var ext = System.IO.Path.GetExtension(path);
        if (_vm.IsPlayerActive && SupportedSubtitleExtensions.Contains(ext))
        {
            var label = System.IO.Path.GetFileNameWithoutExtension(path);
            await _mpv.AddSubtitleFileAsync(path, label, null);
            _overlay?.ShowToast($"Subtítulo cargado: {label}");
            ShowGlobalToast($"Subtítulo cargado: {label}");
            return;
        }

        if (!SupportedVideoExtensions.Contains(ext))
        {
            return;
        }

        await PlayLocalFileAsync(path);
    }

    private async Task PlayLocalFileAsync(string filePath)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(filePath);
        _pageBeforePlayer = _vm.CurrentPage;
        _playingItem = null;
        _playingMediaSourceId = null;
        _currentPosition = 0;
        _currentDuration = 0;
        _pendingResumeSeconds = 0;
        _lastFormattedSec = -1;
        _lastFormattedDur = -1;
        _eofHandled = false;
        _upNextCancelled = true;
        _upNextTimer.Stop();
        _nextEpisode = null;
        _previousEpisode = null;
        _mediaSegments = new List<MediaSegmentDto>();
        _activeSegment = null;
        NativePower.PreventSleep();

        _vm.IsPlayerActive = true;
        _vm.MiniTitle = name;
        _vm.MiniSubtitle = "Archivo local";
        _vm.MiniPosterUrl = null;
        _smtc.UpdateMetadata(name, "Archivo local", null);
        _smtc.UpdatePlaybackStatus(isPlaying: true, isActive: true);
        _tray.UpdateTooltip($"Jellyfin — {name}");
        _vm.HasNextEpisode = false;
        _vm.HasPreviousEpisode = false;
        _vm.MiniPlayPauseGlyph = "❚❚";
        ApplyFullPlayerLayout();
        TopNavBar.Visibility = Visibility.Collapsed;
        SidebarBorder.Visibility = Visibility.Collapsed;

        EnsureOverlay();
        _overlay!.SetMiniMode(false);
        _overlay.HideUpNext();
        _overlay.HidePopups();
        _overlay.SetTrickplayProvider(null);
        _overlay.SetMediaInfo(name, "Archivo local", false, false);
        _overlay.Show();
        SyncOverlayBounds();

        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        if (!_mpv.IsRunning)
        {
            var started = await _mpv.StartAsync(MpvSurface.NativeHandle, _vm.Session.CustomMpvPath, _volume);
            if (!started) return;
        }

        await _mpv.LoadUrlAsync(filePath, 0, name);
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Refresh current view (F5 or Ctrl+R)
        if (e.Key == Key.F5 || (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control))
        {
            if (_vm.IsAuthenticated && (!_vm.IsPlayerActive || _isMiniPlayer))
            {
                _ = _vm.RefreshCurrentPageCommand.ExecuteAsync(null);
                e.Handled = true;
                return;
            }
        }

        // Global search shortcut (Ctrl+K or Ctrl+F)
        if ((e.Key == Key.K || e.Key == Key.F) && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (_vm.IsAuthenticated && (!_vm.IsPlayerActive || _isMiniPlayer))
            {
                GlobalSearchBox.Focus();
                GlobalSearchBox.SelectAll();
                e.Handled = true;
                return;
            }
        }

        // Physical Windows media keys
        if (_vm.IsPlayerActive)
        {
            switch (e.Key)
            {
                case Key.MediaPlayPause:
                    _ = _mpv.TogglePauseAsync();
                    e.Handled = true;
                    return;
                case Key.MediaNextTrack:
                    _ = PlayNextEpisodeAsync();
                    e.Handled = true;
                    return;
                case Key.MediaPreviousTrack:
                    _ = PlayPreviousEpisodeAsync();
                    e.Handled = true;
                    return;
                case Key.PageDown:
                    _overlay?.JumpChapter(1);
                    e.Handled = true;
                    return;
                case Key.PageUp:
                    _overlay?.JumpChapter(-1);
                    e.Handled = true;
                    return;
                case Key.MediaStop:
                    _ = StopPlaybackAndExitAsync();
                    e.Handled = true;
                    return;
                case Key.S:
                    _ = TakeScreenshotFromShortcutAsync();
                    e.Handled = true;
                    return;
            }
        }

        if (!_vm.IsPlayerActive) return;

        switch (e.Key)
        {
            case Key.Space:
            case Key.K:
                _ = _mpv.TogglePauseAsync();
                e.Handled = true;
                break;
            case Key.Left:
            case Key.J:
                _ = _mpv.SeekRelativeAsync(-10);
                _overlay?.ShowToast("↺ -10s");
                e.Handled = true;
                break;
            case Key.Right:
            case Key.L:
                _ = _mpv.SeekRelativeAsync(30);
                _overlay?.ShowToast("↻ +30s");
                e.Handled = true;
                break;
            case Key.Up:
                _volume = Math.Clamp(_volume + 5, 0, 100);
                _ = _mpv.SetVolumeAsync(_volume);
                _overlay?.UpdateVolume(_volume, _isMuted);
                _overlay?.ShowToast($"🔊 {Math.Round(_volume)}%");
                e.Handled = true;
                break;
            case Key.Down:
                _volume = Math.Clamp(_volume - 5, 0, 100);
                _ = _mpv.SetVolumeAsync(_volume);
                _overlay?.UpdateVolume(_volume, _isMuted);
                _overlay?.ShowToast($"🔊 {Math.Round(_volume)}%");
                e.Handled = true;
                break;
            case Key.C:
                _overlay?.CycleSubtitleTrack();
                e.Handled = true;
                break;
            case Key.A:
                _overlay?.CycleAudioTrack();
                e.Handled = true;
                break;
            case Key.F:
                ToggleFullscreen();
                e.Handled = true;
                break;
            case Key.I:
                if (_isMiniPlayer)
                {
                    RestorePlayer();
                }
                else
                {
                    MinimizePlayer();
                }
                e.Handled = true;
                break;
            case Key.M:
                _ = _mpv.ToggleMuteAsync();
                e.Handled = true;
                break;
            case Key.Escape:
                if (!_isMiniPlayer)
                {
                    _ = StopPlaybackAndExitAsync();
                    e.Handled = true;
                }
                break;
        }
    }

    private async Task TakeScreenshotFromShortcutAsync()
    {
        try
        {
            var path = await _mpv.TakeScreenshotAsync();
            _overlay?.ShowToast($"📸 Captura guardada: {System.IO.Path.GetFileName(path)}");
            ShowGlobalToast("Captura guardada en Imágenes\\JellyfinClient");
        }
        catch (Exception ex)
        {
            _overlay?.ShowToast($"Error al capturar: {ex.Message}");
        }
    }

    private async void OnGamepadAction(GamepadAction action)
    {
        try
        {
            if (_vm.IsPlayerActive && !_isMiniPlayer)
            {
                switch (action)
                {
                    case GamepadAction.A:
                    case GamepadAction.Start:
                        await _mpv.TogglePauseAsync();
                        break;
                    case GamepadAction.B:
                        await StopPlaybackAndExitAsync();
                        break;
                    case GamepadAction.LeftShoulder:
                        await _mpv.SeekRelativeAsync(-10);
                        break;
                    case GamepadAction.RightShoulder:
                        await _mpv.SeekRelativeAsync(30);
                        break;
                    case GamepadAction.Up:
                        _volume = Math.Clamp(_volume + 5, 0, 150);
                        await _mpv.SetVolumeAsync(_volume);
                        ShowGlobalToast($"Volumen: {_volume:0}%");
                        break;
                    case GamepadAction.Down:
                        _volume = Math.Clamp(_volume - 5, 0, 150);
                        await _mpv.SetVolumeAsync(_volume);
                        ShowGlobalToast($"Volumen: {_volume:0}%");
                        break;
                    case GamepadAction.X:
                        if (_activeSegment is not null)
                            await SkipActiveSegmentAsync();
                        break;
                    case GamepadAction.Y:
                        await CycleSubtitleTrackFromGamepadAsync();
                        break;
                    case GamepadAction.Back:
                        ToggleFullscreen();
                        break;
                }
                return;
            }

            switch (action)
            {
                case GamepadAction.Up:
                    MoveFocusDirection(FocusNavigationDirection.Up);
                    break;
                case GamepadAction.Down:
                    MoveFocusDirection(FocusNavigationDirection.Down);
                    break;
                case GamepadAction.Left:
                    MoveFocusDirection(FocusNavigationDirection.Left);
                    break;
                case GamepadAction.Right:
                    MoveFocusDirection(FocusNavigationDirection.Right);
                    break;
                case GamepadAction.A:
                    if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase btn)
                    {
                        if (btn.Command is not null && btn.Command.CanExecute(btn.CommandParameter))
                        {
                            btn.Command.Execute(btn.CommandParameter);
                        }
                        else
                        {
                            btn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        }
                    }
                    else if (Keyboard.FocusedElement is UIElement el)
                    {
                        el.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                    }
                    break;
                case GamepadAction.B:
                    if (_vm.ShowMarathonPanel)
                        _vm.CloseMarathonPanel();
                    else
                        _vm.NavigateBack();
                    break;
                case GamepadAction.Start:
                    if (_vm.CurrentPage == "Home")
                        _ = _vm.OpenMarathonPanelAsync();
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Gamepad action failed", ex);
        }
    }

    private void MoveFocusDirection(FocusNavigationDirection dir)
    {
        if (Keyboard.FocusedElement is UIElement focused)
        {
            focused.MoveFocus(new TraversalRequest(dir));
        }
        else
        {
            MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }
    }

    private async Task CycleSubtitleTrackFromGamepadAsync()
    {
        var subs = _lastTracks.Where(t => string.Equals(t.Type, "sub", StringComparison.OrdinalIgnoreCase)).ToList();
        if (subs.Count == 0)
        {
            ShowGlobalToast("Sin subtítulos disponibles");
            return;
        }
        var currentIdx = subs.FindIndex(t => t.IsSelected);
        if (currentIdx >= subs.Count - 1)
        {
            await _mpv.SetSubtitleTrackAsync(0);
            ShowGlobalToast("Subtítulos: Desactivados");
        }
        else
        {
            var next = subs[currentIdx + 1];
            await _mpv.SetSubtitleTrackAsync(next.Id);
            ShowGlobalToast($"Subtítulos: {next.DisplayName}");
        }
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_isClosingComplete)
        {
            return;
        }

        e.Cancel = true;
        CancelActivePlayerAnimation();
        CancelActiveSidebarAnimation();
        foreach (var kv in _activeScrolls)
        {
            if (kv.Value.Handler is not null)
            {
                System.Windows.Media.CompositionTarget.Rendering -= kv.Value.Handler;
            }
        }
        _activeScrolls.Clear();
        _smtc.Dispose();
        _gamepad?.Dispose();
        _remoteSession?.Dispose();
        _sleepTimer?.Stop();
        _tray.Dispose();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
        _progressReportTimer.Stop();
        _upNextTimer.Stop();
        _remoteBannerTimer.Stop();
        NativePower.AllowSleep();

        // Hide immediately so closing feels instantaneous while cleanup finishes
        _overlay?.Hide();
        Hide();

        // Save window geometry for next launch (guard against NaN/Infinity if closed before shown)
        if (!_isFullscreen && IsLoaded)
        {
            _vm.Session.WindowMaximized = WindowState == WindowState.Maximized;
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top) &&
                double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) &&
                bounds.Width >= 960 && bounds.Height >= 620)
            {
                _vm.Session.WindowLeft = bounds.Left;
                _vm.Session.WindowTop = bounds.Top;
                _vm.Session.WindowWidth = bounds.Width;
                _vm.Session.WindowHeight = bounds.Height;
            }
            _sessionStore.Save(_vm.Session);
        }

        try
        {
            var tasks = new List<Task>();
            if (_playingItem is not null)
            {
                var item = _playingItem;
                var msid = _playingMediaSourceId;
                var pos = _currentPosition;
                _playingItem = null;
                tasks.Add(Task.WhenAny(
                    ReportStoppedSafeAsync(item, msid, pos),
                    Task.Delay(1500)));
            }

            tasks.Add(_mpv.DisposeAsync().AsTask());
            await Task.WhenAll(tasks);
        }
        catch
        {
            // Ignore shutdown failures.
        }

        try
        {
            _overlay?.Close();
            _api.Dispose();
        }
        catch
        {
            // Ignore cleanup failures.
        }

        _isClosingComplete = true;
        Close();
    }

    private async Task RefreshRemotePlayingBannerAsync()
    {
        try
        {
            var sessions = await _api.GetActiveRemoteSessionsAsync();
            var playing = sessions.FirstOrDefault(s => s.NowPlayingItem is { Id.Length: > 0 });
            await Dispatcher.BeginInvoke(() =>
            {
                _activeOtherSession = playing;
                if (playing?.NowPlayingItem is { } np)
                {
                    var device = !string.IsNullOrWhiteSpace(playing.DeviceName) ? playing.DeviceName :
                                 !string.IsNullOrWhiteSpace(playing.Client) ? playing.Client : "otro dispositivo";
                    var posSec = (int)((playing.PlayState?.PositionTicks ?? 0L) / 10_000_000L);
                    RemotePlayingTitle.Text = $"Viéndose en {device}";
                    RemotePlayingSubtitle.Text = $"{np.Name} • min. {posSec / 60}:{posSec % 60:00}";
                    RemotePlayingBanner.Visibility = Visibility.Visible;
                }
                else
                {
                    RemotePlayingBanner.Visibility = Visibility.Collapsed;
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("RefreshRemotePlayingBannerAsync failed", ex);
        }
    }

    private async void PullRemoteSession_Click(object sender, RoutedEventArgs e)
    {
        var session = _activeOtherSession;
        var np = session?.NowPlayingItem;
        if (session is null || np is null || string.IsNullOrWhiteSpace(np.Id)) return;
        try
        {
            // Fetch fresh position right before pulling so the handoff is accurate to the second.
            var freshSessions = await _api.GetActiveRemoteSessionsAsync();
            var fresh = freshSessions.FirstOrDefault(s => string.Equals(s.Id, session.Id, StringComparison.OrdinalIgnoreCase)) ?? session;
            var startSec = (fresh.PlayState?.PositionTicks ?? 0L) / 10_000_000.0;
            var item = await _api.GetItemAsync(np.Id);

            RemotePlayingBanner.Visibility = Visibility.Collapsed;
            _activeOtherSession = null;

            await StartPlaybackAsync(item, startSec);

            // Stop playback on the source device (best-effort) so it doesn't keep playing in two places.
            try
            {
                await _api.SendPlaystateCommandAsync(fresh.Id, "Stop");
            }
            catch (Exception stopEx)
            {
                AppLogger.Warn($"No se pudo detener la sesión origen: {stopEx.Message}");
            }
            ShowGlobalToast("Reproducción traída a este equipo");
        }
        catch (Exception ex)
        {
            ShowGlobalToast($"No se pudo traer la reproducción: {ex.Message}");
        }
    }

    private async Task ShowTransferMenuAsync()
    {
        if (_playingItem is null)
        {
            ShowGlobalToast("No hay ningún vídeo reproduciéndose");
            return;
        }

        try
        {
            var sessions = await _api.GetActiveRemoteSessionsAsync();
            var targets = sessions.Where(s => s.SupportsRemoteControl).ToList();
            if (targets.Count == 0)
            {
                ShowGlobalToast("No hay otros dispositivos compatibles activos");
                return;
            }

            var menu = new ContextMenu();
            foreach (var target in targets)
            {
                var label = !string.IsNullOrWhiteSpace(target.DeviceName) ? target.DeviceName :
                            !string.IsNullOrWhiteSpace(target.Client) ? target.Client : "Dispositivo";
                if (!string.IsNullOrWhiteSpace(target.Client) && !label.Contains(target.Client, StringComparison.OrdinalIgnoreCase))
                {
                    label += $" ({target.Client})";
                }

                var mi = new MenuItem { Header = $"Enviar a {label}" };
                var capturedTarget = target;
                mi.Click += async (_, _) =>
                {
                    try
                    {
                        var itemId = _playingItem.Id;
                        var ticks = (long)Math.Max(0, _currentPosition * 10_000_000.0);
                        var ok = await _api.SendPlayToSessionAsync(capturedTarget.Id, itemId, ticks);
                        if (ok)
                        {
                            ShowGlobalToast($"Vídeo enviado a {label}");
                            await StopPlaybackAndExitAsync();
                        }
                        else
                        {
                            ShowGlobalToast($"No se pudo enviar a {label}");
                        }
                    }
                    catch (Exception ex)
                    {
                        ShowGlobalToast($"Error al enviar: {ex.Message}");
                    }
                };
                menu.Items.Add(mi);
            }

            menu.PlacementTarget = _overlay ?? (UIElement)this;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Center;
            menu.IsOpen = true;
        }
        catch (Exception ex)
        {
            ShowGlobalToast($"Error buscando dispositivos: {ex.Message}");
        }
    }

    private void SaveFallbackUrl_Click(object sender, RoutedEventArgs e)
    {
        var url = JellyfinApiClient.NormalizeServerUrl(FallbackServerUrlBox.Text);
        _vm.Session.FallbackServerUrl = url;
        FallbackServerUrlBox.Text = url;
        _sessionStore.Save(_vm.Session);
        FallbackUrlStatus.Text = string.IsNullOrWhiteSpace(url)
            ? "URL de respaldo eliminada."
            : $"URL de respaldo guardada: {url}";
        ShowGlobalToast("URL de respaldo guardada");
    }

    private async void ScanLanIp_Click(object sender, RoutedEventArgs e)
    {
        FallbackUrlStatus.Text = "Escaneando red local (UDP 7359)...";
        try
        {
            var found = await ServerDiscoveryService.DiscoverLocalServersAsync(2200);
            var working = found.FirstOrDefault();
            if (working is not null)
            {
                var ping = await _api.PingServerAsync(working.Address);
                if (ping is not null)
                {
                    _vm.Session.ServerUrl = working.Address;
                    _api.ConfigureSession(_vm.Session);
                    _sessionStore.Save(_vm.Session);
                    _remoteSession?.StartOrRestart();
                    FallbackUrlStatus.Text = $"Encontrado: {working.Address} ({ping} ms)";
                    ShowGlobalToast($"Servidor actualizado: {working.Address}");
                    return;
                }
            }
            FallbackUrlStatus.Text = "No se encontró ningún servidor Jellyfin en la red local.";
        }
        catch (Exception ex)
        {
            FallbackUrlStatus.Text = $"Error escaneando red: {ex.Message}";
        }
    }

    private async void NormalizeAudioCheck_Changed(object sender, RoutedEventArgs e)
    {
        var enabled = NormalizeAudioCheck.IsChecked == true;
        _vm.Session.NormalizeAudio = enabled;
        _sessionStore.Save(_vm.Session);
        if (_mpv.IsRunning)
        {
            await _mpv.SetAudioNormalizationAsync(enabled);
        }
    }

    private void SleepTimerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (SleepTimerCombo?.SelectedItem is ComboBoxItem cbi && int.TryParse(cbi.Tag?.ToString(), out var minutes))
        {
            SetSleepTimerMinutes(minutes);
        }
    }

    private void SetSleepTimerMinutes(int minutes)
    {
        _sleepTimer?.Stop();
        if (minutes <= 0)
        {
            ShowGlobalToast("Sleep Timer desactivado");
            return;
        }
        _sleepTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(minutes) };
        _sleepTimer.Tick += async (_, _) =>
        {
            _sleepTimer?.Stop();
            if (_vm.IsPlayerActive)
            {
                await _mpv.SetPauseAsync(true);
                ShowGlobalToast("Sleep Timer finalizado — reproducción pausada");
            }
        };
        _sleepTimer.Start();
        ShowGlobalToast($"Sleep Timer activado: {minutes} min");
    }

    private void SearchRemoteSubtitles_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not BaseItemDto item) return;

        var dialog = new Window
        {
            Title = $"Subtítulos online — {item.Name}",
            Width = 540,
            Height = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            Background = (System.Windows.Media.Brush)FindResource("BgDeep"),
            ResizeMode = ResizeMode.NoResize
        };

        var root = new DockPanel { Margin = new Thickness(18) };
        var topBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var langCombo = new ComboBox { Width = 140, Height = 30, Margin = new Thickness(0, 0, 10, 0) };
        langCombo.Items.Add(new ComboBoxItem { Content = "Español (spa)", Tag = "spa" });
        langCombo.Items.Add(new ComboBoxItem { Content = "Inglés (eng)", Tag = "eng" });
        langCombo.SelectedIndex = 0;
        var searchBtn = new Button { Content = "Buscar", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(14, 5, 14, 5) };
        var status = new TextBlock { Margin = new Thickness(0, 8, 0, 0), FontSize = 12, Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary"), TextWrapping = TextWrapping.Wrap };
        var listBox = new ListBox
        {
            Background = (System.Windows.Media.Brush)FindResource("BgCard"),
            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("Divider"),
            BorderThickness = new Thickness(1)
        };

        topBar.Children.Add(langCombo);
        topBar.Children.Add(searchBtn);
        DockPanel.SetDock(topBar, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(topBar);
        root.Children.Add(status);
        root.Children.Add(listBox);
        dialog.Content = root;

        async Task RunSearchAsync()
        {
            var lang = (langCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "spa";
            status.Text = "Buscando subtítulos...";
            listBox.Items.Clear();
            try
            {
                var subs = await _api.SearchRemoteSubtitlesAsync(item.Id, lang);
                if (subs.Count == 0)
                {
                    status.Text = "No se encontraron subtítulos en este idioma.";
                    return;
                }
                foreach (var sub in subs.Take(25))
                {
                    var label = $"{sub.Name} [{sub.Format.ToUpperInvariant()}]" + (sub.IsHashMatch ? " • Hash exacto" : string.Empty);
                    var b = new Button
                    {
                        Content = label,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Style = (Style)FindResource("SecondaryButton"),
                        Margin = new Thickness(2),
                        Padding = new Thickness(10, 6, 10, 6),
                        Tag = sub
                    };
                    b.Click += async (_, _) =>
                    {
                        status.Text = "Descargando subtítulo al servidor...";
                        try
                        {
                            await _api.DownloadRemoteSubtitleAsync(item.Id, sub.Id);
                            status.Text = "Subtítulo añadido al servidor. Reabre el vídeo para verlo.";
                        }
                        catch (Exception ex)
                        {
                            status.Text = $"Error descargando: {ex.Message}";
                        }
                    };
                    listBox.Items.Add(b);
                }
                status.Text = $"Encontrados {subs.Count} subtítulo(s). Pulsa uno para descargarlo a Jellyfin.";
            }
            catch (Exception ex)
            {
                status.Text = $"Error buscando subtítulos (revisa el plugin OpenSubtitles): {ex.Message}";
            }
        }

        searchBtn.Click += async (_, _) => await RunSearchAsync();
        dialog.Loaded += async (_, _) => await RunSearchAsync();
        dialog.ShowDialog();
    }
}
