using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using JellyfinClient.Models;
using JellyfinClient.Services;

namespace JellyfinClient.Views;

public partial class PlayerOverlayWindow : Window
{
    private static readonly double[] SpeedOptions = [0.75, 1.0, 1.25, 1.5, 2.0];

    private static readonly CubicEase SharedCubicOut = CreateFrozenCubicOut();
    private static readonly SolidColorBrush AccentBorderBrush = CreateFrozenBrush(Color.FromRgb(0xE5, 0x09, 0x14));
    private static readonly SolidColorBrush SubtleBorderBrush = CreateFrozenBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush ChapterMarkerBrush = CreateFrozenBrush(Color.FromArgb(200, 255, 255, 255));
    private static readonly SolidColorBrush MutedTextBrush = CreateFrozenBrush(Color.FromRgb(0xB3, 0xB3, 0xB3));

    private static Brush GetAccentBrush() =>
        Application.Current?.TryFindResource("Accent") as Brush ?? AccentBorderBrush;

    private static CubicEase CreateFrozenCubicOut()
    {
        var e = new CubicEase { EasingMode = EasingMode.EaseOut };
        e.Freeze();
        return e;
    }

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private readonly DispatcherTimer _hideTimer;
    private readonly DispatcherTimer _toastTimer;
    private bool _isDraggingSeek;
    private bool _isPaused;
    private bool _isMuted;
    private bool _isMiniMode;
    private bool _ignoreVolumeEvent;
    private double _currentPosition;
    private double _durationSeconds;
    private int _lastFormattedPosSec = -1;
    private int _lastFormattedDurSec = -1;
    private double _currentVolume = 100;
    private double _currentSpeed = 1.0;
    private double _subDelaySeconds;
    private double _audioDelaySeconds;
    private double _subScale = 1.0;
    private int _zoomMode;
    private string _playbackModeLabel = "Direct Play";
    private MpvStatsSnapshot _lastStats = new();
    private List<MpvTrack> _lastTracks = new();
    private List<MpvChapter> _chapters = new();
    private Func<double, Task<System.Windows.Media.ImageSource?>>? _trickplayProvider;
    private int _lastTrickplayIndex = -1;
    private bool _isDraggingMini;
    private Point _miniDragStartScreen;
    private readonly DispatcherTimer _singleClickTimer;
    public bool PauseOnVideoClick { get; set; } = true;

    public event Action<double, double>? MiniDragRequested;
    public event Action? MiniDragEnded;

    public event Action? BackRequested;
    public event Action? MinimizeRequested;
    public event Action? ExpandRequested;
    public event Action? PlayPauseRequested;
    public event Action<double>? SeekAbsoluteRequested;
    public event Action<double>? SeekRelativeRequested;
    public event Action<double>? VolumeChangedRequested;
    public event Action? MuteToggleRequested;
    public event Action? FullscreenToggleRequested;
    public event Action<int>? AudioTrackSelected;
    public event Action<int>? SubtitleTrackSelected;
    public event Action<double>? SpeedSelected;
    public event Action<double>? SubtitleDelayChanged;
    public event Action<double>? AudioDelayChanged;
    public event Action<int>? ZoomModeChanged;
    public event Action<double>? SubtitleScaleChanged;
    public event Action? NextEpisodeRequested;
    public event Action? PreviousEpisodeRequested;
    public event Action? SkipSegmentRequested;
    public event Action? CancelUpNextRequested;
    public event Action? ScreenshotRequested;
    public event Action<bool>? AudioNormalizationChanged;
    public event Action? TransferRequested;
    public event Action? StopRequested;

    public PlayerOverlayWindow()
    {
        InitializeComponent();

        _singleClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _singleClickTimer.Tick += (_, _) =>
        {
            _singleClickTimer.Stop();
            if (PauseOnVideoClick)
            {
                PlayPauseRequested?.Invoke();
            }
        };

        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.0) };
        _hideTimer.Tick += (_, _) =>
        {
            if (!_isPaused && !AnyPopupOpen())
            {
                SetChromeVisible(false);
            }
            _hideTimer.Stop();
        };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (!SystemParameters.ClientAreaAnimation)
            {
                ToastBadge.Opacity = 0;
                ToastBadge.Visibility = Visibility.Collapsed;
                return;
            }
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = SharedCubicOut,
                FillBehavior = FillBehavior.Stop
            };
            fadeOut.Completed += (_, _) =>
            {
                ToastBadge.Opacity = 0;
                ToastBadge.Visibility = Visibility.Collapsed;
            };
            ToastBadge.Opacity = 0;
            ToastBadge.BeginAnimation(OpacityProperty, fadeOut);
        };

        BuildSpeedMenu();
    }

    private bool AnyPopupOpen() =>
        AudioPopup.Visibility == Visibility.Visible ||
        SubPopup.Visibility == Visibility.Visible ||
        SpeedPopup.Visibility == Visibility.Visible ||
        ChaptersPopup.Visibility == Visibility.Visible;

    public void ResetForNewMedia()
    {
        _currentPosition = 0;
        _durationSeconds = 0;
        _lastFormattedPosSec = -1;
        _lastFormattedDurSec = -1;
        _lastTrickplayIndex = -1;
        _audioDelaySeconds = 0;
        _zoomMode = 0;
        AudioDelayText.Text = "0.00s";
        _lastStats = new MpvStatsSnapshot();
        StatsPanel.Visibility = Visibility.Collapsed;
        CurrentTimeText.Text = "00:00";
        TotalTimeText.Text = "00:00";
        UpdateChapters(new List<MpvChapter>());
        HideSkipSegment();
        HideUpNext();
        HidePopups();
    }

    public void SetMediaInfo(string title, string subtitle, bool hasNextEpisode, bool hasPreviousEpisode = false)
    {
        TitleText.Text = title;
        MiniTitleText.Text = title;
        SubtitleText.Text = subtitle;
        NextEpisodeBtn.Visibility = hasNextEpisode ? Visibility.Visible : Visibility.Collapsed;
        PrevEpisodeBtn.Visibility = hasPreviousEpisode ? Visibility.Visible : Visibility.Collapsed;
        ErrorBanner.Visibility = Visibility.Collapsed;
        _subDelaySeconds = 0;
        _subScale = 1.0;
        SubDelayText.Text = "0.0s";
        SubScaleText.Text = "100%";
        ShowChromeTemporarily();
    }

    public void UpdateStats(MpvStatsSnapshot stats, string? playbackMode = null)
    {
        _lastStats = stats;
        if (!string.IsNullOrWhiteSpace(playbackMode))
        {
            _playbackModeLabel = playbackMode;
        }
        RefreshStatsDisplay();
    }

    private void RefreshStatsDisplay()
    {
        if (StatsPanel.Visibility != Visibility.Visible) return;
        var res = _lastStats.Width > 0 && _lastStats.Height > 0
            ? $"{_lastStats.Width}×{_lastStats.Height}"
            : "—";
        var zoomName = _zoomMode switch { 1 => "Rellenar (21:9)", 2 => "Estirar", _ => "Ajustar" };
        var hw = string.IsNullOrWhiteSpace(_lastStats.HwDec) || _lastStats.HwDec == "no" ? "Software" : _lastStats.HwDec;
        StatsText.Text =
            $"Modo:       {_playbackModeLabel}\n" +
            $"Resolución: {res}\n" +
            $"Vídeo:      {(string.IsNullOrWhiteSpace(_lastStats.VideoCodec) ? "—" : _lastStats.VideoCodec)}\n" +
            $"Audio:      {(string.IsNullOrWhiteSpace(_lastStats.AudioCodec) ? "—" : _lastStats.AudioCodec)}\n" +
            $"HW Decode:  {hw}\n" +
            $"Drops:      {_lastStats.DroppedFrames}\n" +
            $"Zoom:       {zoomName}\n" +
            $"AudioSync:  {_audioDelaySeconds:+0.00;-0.00;0.00}s";
    }

    public void UpdateChapters(List<MpvChapter> chapters)
    {
        _chapters = chapters;
        RenderChapterMarkers();
        ChaptersBtn.Visibility = _chapters.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChaptersPanel.Children.Clear();
        foreach (var ch in _chapters)
        {
            var btn = new Button
            {
                Style = (Style)Resources["OsdMenuItemBtn"],
                Content = $"{FormatTime(ch.TimeSeconds)}  ·  {ch.Title}"
            };
            var targetTime = ch.TimeSeconds;
            var title = ch.Title;
            btn.Click += (_, _) =>
            {
                ChaptersPopup.Visibility = Visibility.Collapsed;
                SeekAbsoluteRequested?.Invoke(targetTime);
                ShowToast(title);
            };
            ChaptersPanel.Children.Add(btn);
        }
    }

    private void RenderChapterMarkers()
    {
        ChapterMarkersCanvas.Children.Clear();
        var width = SeekBarHitArea.ActualWidth;
        if (width <= 0 || _durationSeconds <= 0 || _chapters.Count <= 1)
        {
            return;
        }

        foreach (var ch in _chapters)
        {
            if (ch.TimeSeconds <= 1 || ch.TimeSeconds >= _durationSeconds - 1)
            {
                continue;
            }

            var x = width * Math.Clamp(ch.TimeSeconds / _durationSeconds, 0, 1);
            var marker = new System.Windows.Shapes.Rectangle
            {
                Width = 2,
                Height = 7,
                Fill = ChapterMarkerBrush
            };
            Canvas.SetLeft(marker, x - 1);
            Canvas.SetTop(marker, -1);
            ChapterMarkersCanvas.Children.Add(marker);
        }
    }

    public void JumpChapter(int direction)
    {
        if (_chapters.Count == 0)
        {
            return;
        }

        MpvChapter? target;
        if (direction > 0)
        {
            target = _chapters.FirstOrDefault(c => c.TimeSeconds > _currentPosition + 1.5);
        }
        else
        {
            target = _chapters.LastOrDefault(c => c.TimeSeconds < _currentPosition - 3.0) ?? _chapters.FirstOrDefault();
        }

        if (target is not null)
        {
            SeekAbsoluteRequested?.Invoke(target.TimeSeconds);
            ShowToast(target.Title);
        }
    }

    public void SetTrickplayProvider(Func<double, Task<System.Windows.Media.ImageSource?>>? provider)
    {
        _trickplayProvider = provider;
        _lastTrickplayIndex = -1;
        if (provider is null)
        {
            TrickplayFrame.Visibility = Visibility.Collapsed;
            TrickplayImage.Source = null;
        }
    }

    public void ShowBuffering(bool buffering)
    {
        BufferingBadge.Visibility = buffering ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowToast(string text)
    {
        ToastText.Text = text;
        ToastBadge.Visibility = Visibility.Visible;
        AnimateFadeSlideIn(ToastBadge, ToastTransform, 8, 140);
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private static void AnimateFadeSlideIn(UIElement element, TranslateTransform? transform = null, double fromY = 10, int durationMs = 150)
    {
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = 1;
        var tt = transform ?? element.RenderTransform as TranslateTransform;
        if (tt is not null)
        {
            tt.BeginAnimation(TranslateTransform.YProperty, null);
            tt.Y = 0;
        }

        if (!SystemParameters.ClientAreaAnimation)
        {
            return;
        }

        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = SharedCubicOut,
            FillBehavior = FillBehavior.Stop
        });
        tt?.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = SharedCubicOut,
            FillBehavior = FillBehavior.Stop
        });
    }

    private static void TogglePopupAnimated(UIElement target, params UIElement[] others)
    {
        foreach (var o in others)
        {
            o.Visibility = Visibility.Collapsed;
        }

        if (target.Visibility == Visibility.Visible)
        {
            target.Visibility = Visibility.Collapsed;
        }
        else
        {
            target.Visibility = Visibility.Visible;
            AnimateFadeSlideIn(target, null, 10, 160);
        }
    }

    public void ShowError(string message)
    {
        ErrorMessageText.Text = message;
        ErrorBanner.Visibility = Visibility.Visible;
        BufferingBadge.Visibility = Visibility.Collapsed;
        SetChromeVisible(true);
        _hideTimer.Stop();
    }

    public void UpdatePosition(double positionSeconds, double durationSeconds)
    {
        if (durationSeconds > 0)
        {
            _durationSeconds = durationSeconds;
            var durSec = (int)durationSeconds;
            if (durSec != _lastFormattedDurSec)
            {
                _lastFormattedDurSec = durSec;
                MiniProgressBar.Maximum = durationSeconds;
                TotalTimeText.Text = FormatTime(durationSeconds);
            }
        }

        if (!_isDraggingSeek)
        {
            _currentPosition = Math.Clamp(positionSeconds, 0, Math.Max(0, _durationSeconds > 0 ? _durationSeconds : positionSeconds));

            // Skip seek-bar & timestamp DOM updates while OSD chrome is hidden during playback
            if (!_isMiniMode && BottomBar.Visibility == Visibility.Visible)
            {
                UpdateSeekBarVisual(_currentPosition);
                var posSec = (int)_currentPosition;
                if (posSec != _lastFormattedPosSec)
                {
                    _lastFormattedPosSec = posSec;
                    CurrentTimeText.Text = FormatTime(_currentPosition);
                }
            }
        }

        if (_isMiniMode)
        {
            MiniProgressBar.Value = Math.Clamp(positionSeconds, 0, Math.Max(0, MiniProgressBar.Maximum));
        }
    }

    private void UpdateSeekBarVisual(double seconds)
    {
        var width = SeekBarHitArea.ActualWidth;
        if (width <= 0 || _durationSeconds <= 0)
        {
            SeekBarFill.Width = 0;
            SeekBarThumbTransform.X = 0;
            return;
        }

        var ratio = Math.Clamp(seconds / _durationSeconds, 0, 1);
        var x = width * ratio;
        SeekBarFill.Width = x;
        SeekBarThumbTransform.X = x;
    }

    private double GetSeekSecondsFromPoint(Point point)
    {
        var width = SeekBarHitArea.ActualWidth;
        if (width <= 0 || _durationSeconds <= 0)
        {
            return 0;
        }

        var ratio = Math.Clamp(point.X / width, 0, 1);
        return ratio * _durationSeconds;
    }

    public void UpdatePaused(bool paused)
    {
        _isPaused = paused;
        PlayPauseBtn.Content = paused ? "▶" : "❚❚";
        MiniPlayPauseBtn.Content = paused ? "▶" : "❚❚";
        if (_isMiniMode)
        {
            return;
        }
        if (paused)
        {
            SetChromeVisible(true);
            _hideTimer.Stop();
        }
        else
        {
            ShowChromeTemporarily();
        }
    }

    public void UpdateVolume(double volume, bool muted)
    {
        _currentVolume = Math.Clamp(volume, 0, 100);
        _isMuted = muted;
        _ignoreVolumeEvent = true;
        VolumeSlider.Value = _currentVolume;
        _ignoreVolumeEvent = false;
        MuteBtn.Content = muted || _currentVolume <= 0.1 ? "🔇" : "🔊";
        MiniMuteBtn.Content = MuteBtn.Content;
    }

    public void UpdateSpeed(double speed)
    {
        _currentSpeed = speed;
        SpeedBtn.Content = $"{speed:0.##}x";
        BuildSpeedMenu();
    }

    public void UpdateTracks(List<MpvTrack> tracks)
    {
        _lastTracks = tracks;
        BuildTrackMenu(
            AudioTracksPanel,
            tracks.Where(t => string.Equals(t.Type, "audio", StringComparison.OrdinalIgnoreCase)).ToList(),
            includeDisable: false,
            id =>
            {
                AudioTrackSelected?.Invoke(id);
                AudioPopup.Visibility = Visibility.Collapsed;
            });

        BuildTrackMenu(
            SubTracksPanel,
            tracks.Where(t => string.Equals(t.Type, "sub", StringComparison.OrdinalIgnoreCase)).ToList(),
            includeDisable: true,
            id =>
            {
                SubtitleTrackSelected?.Invoke(id);
                SubPopup.Visibility = Visibility.Collapsed;
            });
    }

    public void CycleAudioTrack()
    {
        var audio = _lastTracks.Where(t => string.Equals(t.Type, "audio", StringComparison.OrdinalIgnoreCase)).ToList();
        if (audio.Count == 0) return;
        var idx = audio.FindIndex(t => t.IsSelected);
        var next = audio[(idx + 1) % audio.Count];
        AudioTrackSelected?.Invoke(next.Id);
        ShowToast($"Audio: {next.DisplayName}");
    }

    public void CycleSubtitleTrack()
    {
        var subs = _lastTracks.Where(t => string.Equals(t.Type, "sub", StringComparison.OrdinalIgnoreCase)).ToList();
        if (subs.Count == 0) return;
        var idx = subs.FindIndex(t => t.IsSelected);
        if (idx == subs.Count - 1)
        {
            SubtitleTrackSelected?.Invoke(0);
            ShowToast("Subtítulos: Desactivados");
        }
        else
        {
            var next = subs[idx + 1];
            SubtitleTrackSelected?.Invoke(next.Id);
            ShowToast($"Subtítulos: {next.DisplayName}");
        }
    }

    private void BuildSpeedMenu()
    {
        SpeedPanel.Children.Clear();
        var menuStyle = (Style)Resources["TrackMenuItem"];
        foreach (var speed in SpeedOptions)
        {
            var selected = Math.Abs(speed - _currentSpeed) < 0.01;
            var btn = new Button
            {
                Style = menuStyle,
                Content = (selected ? "✓  " : "   ") + $"{speed:0.##}x",
                Foreground = selected ? GetAccentBrush() : Brushes.White
            };
            var s = speed;
            btn.Click += (_, _) =>
            {
                _currentSpeed = s;
                SpeedBtn.Content = $"{s:0.##}x";
                SpeedPopup.Visibility = Visibility.Collapsed;
                BuildSpeedMenu();
                SpeedSelected?.Invoke(s);
                ShowToast($"Velocidad {s:0.##}x");
            };
            SpeedPanel.Children.Add(btn);
        }
    }

    private void BuildTrackMenu(StackPanel panel, List<MpvTrack> tracks, bool includeDisable, Action<int> onPick)
    {
        panel.Children.Clear();
        var menuStyle = (Style)Resources["TrackMenuItem"];

        if (includeDisable)
        {
            var anySelected = tracks.Any(t => t.IsSelected);
            var disableBtn = new Button
            {
                Style = menuStyle,
                Content = anySelected ? "   Desactivado" : "✓  Desactivado",
                Foreground = anySelected ? Brushes.White : GetAccentBrush()
            };
            disableBtn.Click += (_, _) => onPick(0);
            panel.Children.Add(disableBtn);
        }

        if (tracks.Count == 0 && !includeDisable)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Sin pistas disponibles",
                Foreground = MutedTextBrush,
                Margin = new Thickness(10, 6, 10, 6),
                FontSize = 12
            });
            return;
        }

        foreach (var track in tracks)
        {
            var prefix = track.IsSelected ? "✓  " : "   ";
            var btn = new Button
            {
                Style = menuStyle,
                Content = prefix + track.DisplayName,
                Foreground = track.IsSelected ? GetAccentBrush() : Brushes.White
            };
            var trackId = track.Id;
            btn.Click += (_, _) => onPick(trackId);
            panel.Children.Add(btn);
        }
    }

    public void ShowSkipSegment(string label)
    {
        if (_isMiniMode)
        {
            SkipSegmentBtn.Visibility = Visibility.Collapsed;
            return;
        }
        var wasHidden = SkipSegmentBtn.Visibility != Visibility.Visible;
        SkipSegmentBtn.Content = label;
        SkipSegmentBtn.Visibility = Visibility.Visible;
        if (wasHidden)
        {
            AnimateFadeSlideIn(SkipSegmentBtn, SkipSegmentTransform, 12, 170);
        }
    }

    public void HideSkipSegment()
    {
        SkipSegmentBtn.Visibility = Visibility.Collapsed;
    }

    public void ShowUpNext(string episodeTitle, int secondsRemaining, string? thumbUrl = null)
    {
        UpNextHeaderText.Text = secondsRemaining > 0
            ? $"Siguiente episodio en {secondsRemaining}s"
            : "Siguiente episodio";
        UpNextTitleText.Text = episodeTitle;
        if (!string.IsNullOrWhiteSpace(thumbUrl))
        {
            Controls.CachedImage.SetSourceUrl(UpNextThumbImg, thumbUrl);
            UpNextThumbBorder.Visibility = Visibility.Visible;
        }
        else if (string.IsNullOrWhiteSpace(UpNextTitleText.Text))
        {
            UpNextThumbBorder.Visibility = Visibility.Collapsed;
        }
        var wasHidden = UpNextCard.Visibility != Visibility.Visible;
        UpNextCard.Visibility = Visibility.Visible;
        if (wasHidden)
        {
            AnimateFadeSlideIn(UpNextCard, UpNextCardTransform, 14, 180);
        }
    }

    public void HideUpNext()
    {
        UpNextCard.Visibility = Visibility.Collapsed;
        UpNextThumbBorder.Visibility = Visibility.Collapsed;
        Controls.CachedImage.SetSourceUrl(UpNextThumbImg, null);
    }

    public void HidePopups()
    {
        AudioPopup.Visibility = Visibility.Collapsed;
        SubPopup.Visibility = Visibility.Collapsed;
        SpeedPopup.Visibility = Visibility.Collapsed;
        ChaptersPopup.Visibility = Visibility.Collapsed;
    }

    public void SetMiniMode(bool isMini)
    {
        _isMiniMode = isMini;
        if (isMini)
        {
            _hideTimer.Stop();
            HidePopups();
            TopBar.Visibility = Visibility.Collapsed;
            BottomBar.Visibility = Visibility.Collapsed;
            UpNextCard.Visibility = Visibility.Collapsed;
            SkipSegmentBtn.Visibility = Visibility.Collapsed;
            SeekHoverTip.Visibility = Visibility.Collapsed;
            ToastBadge.Visibility = Visibility.Collapsed;
            BufferingBadge.Visibility = Visibility.Collapsed;
            MiniOverlayGrid.Visibility = Visibility.Visible;
            MiniControls.Visibility = Visibility.Collapsed;
            Cursor = Cursors.Arrow;
        }
        else
        {
            MiniOverlayGrid.Visibility = Visibility.Collapsed;
            ShowChromeTemporarily();
        }
    }

    private void SetChromeVisible(bool visible)
    {
        if (_isMiniMode)
        {
            return;
        }

        var duration = TimeSpan.FromMilliseconds(visible ? 150 : 210);
        var fromOpacity = TopBar.Opacity;
        var targetOpacity = visible ? 1.0 : 0.0;

        TopBar.BeginAnimation(OpacityProperty, null);
        BottomBar.BeginAnimation(OpacityProperty, null);

        if (visible)
        {
            TopBar.Visibility = Visibility.Visible;
            BottomBar.Visibility = Visibility.Visible;
            if (!_isDraggingSeek)
            {
                UpdateSeekBarVisual(_currentPosition);
                var posSec = (int)_currentPosition;
                if (posSec != _lastFormattedPosSec)
                {
                    _lastFormattedPosSec = posSec;
                    CurrentTimeText.Text = FormatTime(_currentPosition);
                }
            }
        }

        if (!SystemParameters.ClientAreaAnimation)
        {
            TopBar.Opacity = targetOpacity;
            BottomBar.Opacity = targetOpacity;
            if (!visible)
            {
                TopBar.Visibility = Visibility.Collapsed;
                BottomBar.Visibility = Visibility.Collapsed;
                SeekHoverTip.Visibility = Visibility.Collapsed;
            }
            Cursor = visible ? Cursors.Arrow : Cursors.None;
            return;
        }

        TopBar.Opacity = targetOpacity;
        BottomBar.Opacity = targetOpacity;

        var topAnim = new DoubleAnimation(fromOpacity, targetOpacity, duration)
        {
            EasingFunction = SharedCubicOut,
            FillBehavior = FillBehavior.Stop
        };
        var botAnim = new DoubleAnimation(fromOpacity, targetOpacity, duration)
        {
            EasingFunction = SharedCubicOut,
            FillBehavior = FillBehavior.Stop
        };
        if (!visible)
        {
            botAnim.Completed += (_, _) =>
            {
                if (BottomBar.Opacity < 0.05)
                {
                    TopBar.Visibility = Visibility.Collapsed;
                    BottomBar.Visibility = Visibility.Collapsed;
                    SeekHoverTip.Visibility = Visibility.Collapsed;
                }
            };
        }

        TopBar.BeginAnimation(OpacityProperty, topAnim);
        BottomBar.BeginAnimation(OpacityProperty, botAnim);
        Cursor = visible ? Cursors.Arrow : Cursors.None;
    }

    private void ShowChromeTemporarily()
    {
        if (_isMiniMode)
        {
            return;
        }
        SetChromeVisible(true);
        _hideTimer.Stop();
        if (!_isPaused)
        {
            _hideTimer.Start();
        }
    }

    private static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0)
        {
            return "00:00";
        }

        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }

    private void AdjustVolume(double delta)
    {
        var next = Math.Clamp(_currentVolume + delta, 0, 100);
        _currentVolume = next;
        _ignoreVolumeEvent = true;
        VolumeSlider.Value = next;
        _ignoreVolumeEvent = false;
        MuteBtn.Content = next <= 0.1 ? "🔇" : "🔊";
        VolumeChangedRequested?.Invoke(next);
        ShowToast($"🔊 {Math.Round(next)}%");
    }

    private void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        ShowChromeTemporarily();
    }

    private void Overlay_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        AdjustVolume(e.Delta > 0 ? 5 : -5);
        e.Handled = true;
    }

    private void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, RootGrid))
        {
            return;
        }

        HidePopups();
        if (e.ClickCount >= 2)
        {
            _singleClickTimer.Stop();
            FullscreenToggleRequested?.Invoke();
            return;
        }

        if (PauseOnVideoClick)
        {
            _singleClickTimer.Stop();
            _singleClickTimer.Start();
        }
    }

    private void Overlay_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        ShowChromeTemporarily();
        switch (e.Key)
        {
            case Key.Space:
            case Key.K:
                PlayPauseRequested?.Invoke();
                e.Handled = true;
                break;
            case Key.Left:
            case Key.J:
                SeekRelativeRequested?.Invoke(-10);
                ShowToast("↺ -10s");
                e.Handled = true;
                break;
            case Key.Right:
            case Key.L:
                SeekRelativeRequested?.Invoke(30);
                ShowToast("↻ +30s");
                e.Handled = true;
                break;
            case Key.Up:
                AdjustVolume(5);
                e.Handled = true;
                break;
            case Key.Down:
                AdjustVolume(-5);
                e.Handled = true;
                break;
            case Key.M:
                MuteToggleRequested?.Invoke();
                ShowToast(_isMuted ? "🔊 Audio activado" : "🔇 Silenciado");
                e.Handled = true;
                break;
            case Key.F:
                FullscreenToggleRequested?.Invoke();
                e.Handled = true;
                break;
            case Key.C:
                CycleSubtitleTrack();
                e.Handled = true;
                break;
            case Key.A:
                CycleAudioTrack();
                e.Handled = true;
                break;
            case Key.S:
                ScreenshotRequested?.Invoke();
                e.Handled = true;
                break;
            case Key.Enter:
                if (SkipSegmentBtn.Visibility == Visibility.Visible)
                {
                    SkipSegmentRequested?.Invoke();
                    e.Handled = true;
                }
                break;
            case Key.Z:
                CycleZoomMode();
                e.Handled = true;
                break;
            case Key.Tab:
                ToggleStatsPanel();
                e.Handled = true;
                break;
            case Key.MediaPlayPause:
                PlayPauseRequested?.Invoke();
                e.Handled = true;
                break;
            case Key.MediaNextTrack:
                NextEpisodeRequested?.Invoke();
                e.Handled = true;
                break;
            case Key.MediaPreviousTrack:
                PreviousEpisodeRequested?.Invoke();
                e.Handled = true;
                break;
            case Key.MediaStop:
                StopRequested?.Invoke();
                e.Handled = true;
                break;
            case Key.I:
                if (_isMiniMode)
                {
                    ExpandRequested?.Invoke();
                }
                else
                {
                    MinimizeRequested?.Invoke();
                }
                e.Handled = true;
                break;
            case Key.PageDown:
                JumpChapter(1);
                e.Handled = true;
                break;
            case Key.PageUp:
                JumpChapter(-1);
                e.Handled = true;
                break;
            case Key.Escape:
                if (AnyPopupOpen())
                {
                    HidePopups();
                }
                else
                {
                    BackRequested?.Invoke();
                }
                e.Handled = true;
                break;
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();
    private void Stop_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();
    private void Minimize_Click(object sender, RoutedEventArgs e) => MinimizeRequested?.Invoke();
    private void Expand_Click(object sender, RoutedEventArgs e) => ExpandRequested?.Invoke();
    private void MiniOverlay_MouseEnter(object sender, MouseEventArgs e)
    {
        MiniControls.BeginAnimation(OpacityProperty, null);
        MiniControls.Opacity = 1;
        MiniControls.Visibility = Visibility.Visible;
        if (SystemParameters.ClientAreaAnimation)
        {
            MiniControls.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = SharedCubicOut,
                FillBehavior = FillBehavior.Stop
            });
        }
        MiniFrameBorder.BorderBrush = GetAccentBrush();
    }

    private void MiniOverlay_MouseLeave(object sender, MouseEventArgs e)
    {
        MiniControls.BeginAnimation(OpacityProperty, null);
        MiniControls.Opacity = 0;
        if (!SystemParameters.ClientAreaAnimation)
        {
            MiniControls.Visibility = Visibility.Collapsed;
        }
        else
        {
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = SharedCubicOut,
                FillBehavior = FillBehavior.Stop
            };
            fadeOut.Completed += (_, _) =>
            {
                if (MiniControls.Opacity < 0.05) MiniControls.Visibility = Visibility.Collapsed;
            };
            MiniControls.BeginAnimation(OpacityProperty, fadeOut);
        }
        MiniFrameBorder.BorderBrush = SubtleBorderBrush;
    }
    private void MiniOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2)
        {
            _isDraggingMini = false;
            ExpandRequested?.Invoke();
            e.Handled = true;
            return;
        }

        if (e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase)
        {
            return;
        }

        _isDraggingMini = true;
        _miniDragStartScreen = PointToScreen(e.GetPosition(this));
        MiniOverlayGrid.CaptureMouse();
    }

    private void MiniOverlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingMini)
        {
            return;
        }

        var currentScreen = PointToScreen(e.GetPosition(this));
        var dx = currentScreen.X - _miniDragStartScreen.X;
        var dy = currentScreen.Y - _miniDragStartScreen.Y;
        if (Math.Abs(dx) < 1 && Math.Abs(dy) < 1)
        {
            return;
        }

        _miniDragStartScreen = currentScreen;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            var scale = source.CompositionTarget.TransformFromDevice;
            var scaled = scale.Transform(new Point(dx, dy));
            MiniDragRequested?.Invoke(scaled.X, scaled.Y);
        }
        else
        {
            MiniDragRequested?.Invoke(dx, dy);
        }
    }

    private void MiniOverlay_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingMini)
        {
            return;
        }

        _isDraggingMini = false;
        MiniOverlayGrid.ReleaseMouseCapture();
        MiniDragEnded?.Invoke();
    }
    private void PlayPause_Click(object sender, RoutedEventArgs e) => PlayPauseRequested?.Invoke();
    private void SeekBack_Click(object sender, RoutedEventArgs e)
    {
        SeekRelativeRequested?.Invoke(-10);
        ShowToast("↺ -10s");
    }
    private void SeekForward_Click(object sender, RoutedEventArgs e)
    {
        SeekRelativeRequested?.Invoke(30);
        ShowToast("↻ +30s");
    }
    private void Mute_Click(object sender, RoutedEventArgs e) => MuteToggleRequested?.Invoke();
    private void Fullscreen_Click(object sender, RoutedEventArgs e) => FullscreenToggleRequested?.Invoke();
    private void NextEpisode_Click(object sender, RoutedEventArgs e) => NextEpisodeRequested?.Invoke();
    private void PrevEpisode_Click(object sender, RoutedEventArgs e) => PreviousEpisodeRequested?.Invoke();
    private void SkipSegment_Click(object sender, RoutedEventArgs e) => SkipSegmentRequested?.Invoke();
    private void CancelUpNext_Click(object sender, RoutedEventArgs e) => CancelUpNextRequested?.Invoke();

    private void ChaptersMenu_Click(object sender, RoutedEventArgs e) =>
        TogglePopupAnimated(ChaptersPopup, SpeedPopup, AudioPopup, SubPopup);

    private void SpeedMenu_Click(object sender, RoutedEventArgs e) =>
        TogglePopupAnimated(SpeedPopup, AudioPopup, SubPopup, ChaptersPopup);

    private void AudioMenu_Click(object sender, RoutedEventArgs e) =>
        TogglePopupAnimated(AudioPopup, SpeedPopup, SubPopup, ChaptersPopup);

    private void SubMenu_Click(object sender, RoutedEventArgs e) =>
        TogglePopupAnimated(SubPopup, SpeedPopup, AudioPopup, ChaptersPopup);

    private void Screenshot_Click(object sender, RoutedEventArgs e) =>
        ScreenshotRequested?.Invoke();

    private void Zoom_Click(object sender, RoutedEventArgs e) => CycleZoomMode();
    private void Stats_Click(object sender, RoutedEventArgs e) => ToggleStatsPanel();
    private void Transfer_Click(object sender, RoutedEventArgs e) => TransferRequested?.Invoke();

    private void CycleZoomMode()
    {
        _zoomMode = (_zoomMode + 1) % 3;
        ZoomModeChanged?.Invoke(_zoomMode);
        var label = _zoomMode switch
        {
            1 => "Zoom: Rellenar (21:9)",
            2 => "Zoom: Estirar",
            _ => "Zoom: Ajustar (Original)"
        };
        ShowToast(label);
        RefreshStatsDisplay();
    }

    private void ToggleStatsPanel()
    {
        if (StatsPanel.Visibility == Visibility.Visible)
        {
            StatsPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            StatsPanel.Visibility = Visibility.Visible;
            RefreshStatsDisplay();
        }
    }

    private void AudioDelayMinus_Click(object sender, RoutedEventArgs e)
    {
        _audioDelaySeconds = Math.Round(Math.Clamp(_audioDelaySeconds - 0.05, -5.0, 5.0), 2);
        AudioDelayText.Text = $"{_audioDelaySeconds:+0.00;-0.00;0.00}s";
        AudioDelayChanged?.Invoke(_audioDelaySeconds);
        ShowToast($"Audio: {AudioDelayText.Text}");
        RefreshStatsDisplay();
    }

    private void AudioDelayPlus_Click(object sender, RoutedEventArgs e)
    {
        _audioDelaySeconds = Math.Round(Math.Clamp(_audioDelaySeconds + 0.05, -5.0, 5.0), 2);
        AudioDelayText.Text = $"{_audioDelaySeconds:+0.00;-0.00;0.00}s";
        AudioDelayChanged?.Invoke(_audioDelaySeconds);
        ShowToast($"Audio: {AudioDelayText.Text}");
        RefreshStatsDisplay();
    }

    private void AudioNormCheck_Changed(object sender, RoutedEventArgs e) =>
        AudioNormalizationChanged?.Invoke(AudioNormCheck.IsChecked == true);

    private void SubDelayMinus_Click(object sender, RoutedEventArgs e)
    {
        _subDelaySeconds = Math.Round(_subDelaySeconds - 0.1, 2);
        SubDelayText.Text = $"{_subDelaySeconds:+0.0;-0.0;0.0}s";
        SubtitleDelayChanged?.Invoke(_subDelaySeconds);
        ShowToast($"Subtítulos: {SubDelayText.Text}");
    }

    private void SubDelayPlus_Click(object sender, RoutedEventArgs e)
    {
        _subDelaySeconds = Math.Round(_subDelaySeconds + 0.1, 2);
        SubDelayText.Text = $"{_subDelaySeconds:+0.0;-0.0;0.0}s";
        SubtitleDelayChanged?.Invoke(_subDelaySeconds);
        ShowToast($"Subtítulos: {SubDelayText.Text}");
    }

    private void SubScaleMinus_Click(object sender, RoutedEventArgs e)
    {
        _subScale = Math.Clamp(Math.Round(_subScale - 0.1, 2), 0.5, 2.5);
        SubScaleText.Text = $"{Math.Round(_subScale * 100)}%";
        SubtitleScaleChanged?.Invoke(_subScale);
        ShowToast($"Tamaño sub: {SubScaleText.Text}");
    }

    private void SubScalePlus_Click(object sender, RoutedEventArgs e)
    {
        _subScale = Math.Clamp(Math.Round(_subScale + 0.1, 2), 0.5, 2.5);
        SubScaleText.Text = $"{Math.Round(_subScale * 100)}%";
        SubtitleScaleChanged?.Invoke(_subScale);
        ShowToast($"Tamaño sub: {SubScaleText.Text}");
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ignoreVolumeEvent)
        {
            _currentVolume = e.NewValue;
            VolumeChangedRequested?.Invoke(e.NewValue);
            MuteBtn.Content = e.NewValue <= 0.1 || _isMuted ? "🔇" : "🔊";
        }
    }

    private void SeekBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateSeekBarVisual(_currentPosition);
        RenderChapterMarkers();
    }

    private void SeekBar_MouseEnter(object sender, MouseEventArgs e)
    {
        SeekBarThumb.Width = 17;
        SeekBarThumb.Height = 17;
        SeekBarThumb.Margin = new Thickness(-8.5, 0, 0, 0);
        if (_durationSeconds > 0)
        {
            SeekHoverTip.Visibility = Visibility.Visible;
        }
    }

    private void SeekBar_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isDraggingSeek)
        {
            SeekBarThumb.Width = 14;
            SeekBarThumb.Height = 14;
            SeekBarThumb.Margin = new Thickness(-7, 0, 0, 0);
            SeekHoverTip.Visibility = Visibility.Collapsed;
        }
    }

    private void SeekBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_durationSeconds <= 0)
        {
            return;
        }

        _isDraggingSeek = true;
        SeekBarHitArea.CaptureMouse();
        var target = GetSeekSecondsFromPoint(e.GetPosition(SeekBarHitArea));
        _currentPosition = target;
        UpdateSeekBarVisual(target);
        CurrentTimeText.Text = FormatTime(target);
        e.Handled = true;
    }

    private void SeekBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (_durationSeconds <= 0)
        {
            return;
        }

        var pos = e.GetPosition(SeekBarHitArea);
        var hoverSeconds = GetSeekSecondsFromPoint(pos);
        SeekHoverTip.Visibility = Visibility.Visible;
        SeekHoverTipText.Text = FormatTime(hoverSeconds);
        double tipWidth = SeekHoverTip.ActualWidth;
        if (tipWidth <= 0)
        {
            SeekHoverTip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            tipWidth = SeekHoverTip.DesiredSize.Width;
        }
        var rootX = SeekBarHitArea.TranslatePoint(pos, RootGrid).X;
        var maxX = Math.Max(12, RootGrid.ActualWidth - tipWidth - 12);
        SeekHoverTipTransform.X = Math.Clamp(rootX - tipWidth / 2.0, 12, maxX);

        if (_trickplayProvider is not null)
        {
            var bucket = (int)(hoverSeconds / 10);
            if (bucket != _lastTrickplayIndex)
            {
                _lastTrickplayIndex = bucket;
                _ = UpdateTrickplayAsync(hoverSeconds, bucket);
            }
        }
        else
        {
            TrickplayFrame.Visibility = Visibility.Collapsed;
        }

        if (!_isDraggingSeek)
        {
            return;
        }

        _currentPosition = hoverSeconds;
        UpdateSeekBarVisual(hoverSeconds);
        CurrentTimeText.Text = FormatTime(hoverSeconds);
        e.Handled = true;
    }

    private async Task UpdateTrickplayAsync(double seconds, int bucket)
    {
        if (_trickplayProvider is null) return;
        try
        {
            var img = await _trickplayProvider(seconds);
            if (bucket != _lastTrickplayIndex) return;
            if (img is not null)
            {
                TrickplayImage.Source = img;
                TrickplayFrame.Visibility = Visibility.Visible;
            }
            else
            {
                TrickplayFrame.Visibility = Visibility.Collapsed;
            }
        }
        catch
        {
            TrickplayFrame.Visibility = Visibility.Collapsed;
        }
    }

    private void SeekBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSeek)
        {
            return;
        }

        var target = GetSeekSecondsFromPoint(e.GetPosition(SeekBarHitArea));
        _isDraggingSeek = false;
        SeekBarHitArea.ReleaseMouseCapture();
        _currentPosition = target;
        UpdateSeekBarVisual(target);
        CurrentTimeText.Text = FormatTime(target);
        SeekAbsoluteRequested?.Invoke(target);
        e.Handled = true;
    }
}
