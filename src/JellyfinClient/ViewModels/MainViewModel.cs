using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JellyfinClient.Models;
using JellyfinClient.Services;

namespace JellyfinClient.ViewModels;

public sealed class LatestShelf
{
    public string Title { get; set; } = string.Empty;
    public string LibraryId { get; set; } = string.Empty;
    public ObservableCollection<BaseItemDto> Items { get; set; } = new();
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly JellyfinApiClient _api;
    private readonly SessionStore _sessionStore;
    private readonly UpdateService _updateService = new();
    private readonly DownloadService _downloadService = new();
    private readonly Stack<string> _pageHistory = new();
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _downloadCts;
    private UpdateInfo? _pendingUpdate;
    private string? _cachedMpvVersion;
    private DateTime _watchStatsFetchedAtUtc;

    public MainViewModel(JellyfinApiClient api, SessionStore sessionStore)
    {
        _api = api;
        _sessionStore = sessionStore;
        Session = _sessionStore.Load();

        ServerUrlInput = string.IsNullOrWhiteSpace(Session.ServerUrl)
            ? "http://localhost:8096"
            : Session.ServerUrl;
        AutoPlayNext = Session.AutoPlayNext;
        AutoSkipIntro = Session.AutoSkipIntro;
        PauseOnVideoClick = Session.PauseOnVideoClick;
        SelectedQualityMbps = Session.MaxStreamingBitrateMbps;
        PreferredAudioLangInput = Session.PreferredAudioLang ?? string.Empty;
        PreferredSubLangInput = Session.PreferredSubLang ?? string.Empty;
        GitHubRepoInput = string.IsNullOrWhiteSpace(Session.GitHubRepo)
            ? UpdateService.DefaultGitHubRepo
            : Session.GitHubRepo;
        SelectedTheme = ThemeService.NormalizeTheme(Session.Theme);
        SelectedSkin = ThemeService.NormalizeSkin(Session.Skin);
        RefreshHomeShelfConfigs();
        RefreshSavedSmartViews();
        RefreshLocalDownloads();
        RestorePlaybackQueue();
        RefreshSearchHistory();
        RefreshMonitorOptions();
        LoadAdvancedSettingsFromSession();
        RefreshSavedAccounts();
        CurrentVersionLabel = $"v{UpdateService.GetCurrentVersionString()}";
        RefreshMpvStatus();

        _api.SessionExpired += () =>
        {
            SignOut();
            ErrorMessage = "La sesión ha caducado. Vuelve a iniciar sesión.";
        };
    }

    public SessionData Session { get; }

    public event Action<BaseItemDto, double>? PlayItemRequested;

    [ObservableProperty] private bool _isAuthenticated;
    [ObservableProperty] private bool _hasResumeItems;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _currentPage = "Home"; // Home, Library, Search, Detail, Settings, Player

    // Login fields
    [ObservableProperty] private string _serverUrlInput = string.Empty;
    [ObservableProperty] private string _usernameInput = string.Empty;

    // Navigation & Data
    public RangeObservableCollection<BaseItemDto> Libraries { get; } = new();
    public RangeObservableCollection<BaseItemDto> ResumeItems { get; } = new();
    public RangeObservableCollection<BaseItemDto> RecentlyPlayedItems { get; } = new();
    public RangeObservableCollection<BaseItemDto> FavoritesItems { get; } = new();
    public RangeObservableCollection<BaseItemDto> CollectionsItems { get; } = new();
    public RangeObservableCollection<BaseItemDto> PlaylistsItems { get; } = new();
    public RangeObservableCollection<DownloadedItem> DownloadedItems { get; } = new();
    public ObservableCollection<LatestShelf> LatestShelves { get; } = new();
    public RangeObservableCollection<BaseItemDto> LibraryItems { get; } = new();
    public RangeObservableCollection<string> LibraryGenres { get; } = new() { "Todos" };
    public RangeObservableCollection<string> LibraryYears { get; } = new() { "Todos" };
    public RangeObservableCollection<BaseItemDto> SearchResults { get; } = new();
    public RangeObservableCollection<BaseItemDto> DetailSeasons { get; } = new();
    public RangeObservableCollection<BaseItemDto> DetailEpisodes { get; } = new();
    public RangeObservableCollection<BaseItemDto> DetailCollectionItems { get; } = new();
    public RangeObservableCollection<BaseItemDto> SimilarItems { get; } = new();
    public RangeObservableCollection<BaseItemDto> PlaybackQueue { get; } = new();
    public RangeObservableCollection<SavedAccount> SavedAccounts { get; } = new();
    public RangeObservableCollection<RemoteSessionInfo> ConnectedDevices { get; } = new();
    public RangeObservableCollection<HomeShelfConfig> HomeShelfConfigs { get; } = new();
    public RangeObservableCollection<SavedSmartView> SavedSmartViews { get; } = new();
    public RangeObservableCollection<BaseItemDto> MarathonPlan { get; } = new();
    public RangeObservableCollection<string> SearchHistory { get; } = new();
    public RangeObservableCollection<MonitorOption> AvailableMonitors { get; } = new();

    [ObservableProperty] private bool _hasSearchHistory;
    [ObservableProperty] private bool _hasProfilePin;
    [ObservableProperty] private double _miniPlayerOpacity = 1.0;
    [ObservableProperty] private int _selectedMonitorIndex = -1;
    [ObservableProperty] private string _hotkeyPlayPause = "Space";
    [ObservableProperty] private string _hotkeyFullscreen = "F";
    [ObservableProperty] private string _hotkeyMiniPlayer = "I";
    [ObservableProperty] private string _hotkeyScreenshot = "S";
    [ObservableProperty] private string _hotkeySkipSegment = "Enter";
    [ObservableProperty] private string _hotkeySubtitles = "C";

    [ObservableProperty] private bool _isOfflineMode;
    [ObservableProperty] private bool _hasLocalDownloads;
    [ObservableProperty] private bool _showMarathonPanel;
    [ObservableProperty] private int _marathonMinutes = 120;
    [ObservableProperty] private string _marathonSummary = string.Empty;
    [ObservableProperty] private bool _hasSavedSmartViews;
    [ObservableProperty] private bool _showContinueWatchingShelf = true;
    [ObservableProperty] private bool _showLatestShelves = true;
    [ObservableProperty] private bool _showRecentlyPlayedShelf = true;
    [ObservableProperty] private int _continueWatchingRow;
    [ObservableProperty] private int _latestShelvesRow = 1;
    [ObservableProperty] private int _recentlyPlayedRow = 2;

    private readonly List<BaseItemDto> _allLoadedLibraryItems = new();

    [ObservableProperty] private BaseItemDto? _heroItem;
    [ObservableProperty] private BaseItemDto? _selectedLibrary;
    [ObservableProperty] private string _selectedLibraryId = string.Empty;
    [ObservableProperty] private string _selectedSort = "SortName";
    [ObservableProperty] private string _selectedFilter = "All";
    [ObservableProperty] private string _selectedGenre = "Todos";
    [ObservableProperty] private string _selectedYear = "Todos";
    [ObservableProperty] private string _selectedResolution = "Todas";
    [ObservableProperty] private string _selectedLetter = string.Empty;
    [ObservableProperty] private string _libraryCountLabel = string.Empty;

    public IReadOnlyList<string> AlphabetLetters { get; } =
    [
        "#", "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M",
        "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z"
    ];
    [ObservableProperty] private bool _hasActiveLibraryFilters;
    [ObservableProperty] private string _selectedSeasonId = string.Empty;
    [ObservableProperty] private bool _isSidebarVisible = true;
    [ObservableProperty] private bool _hasSavedAccounts;
    [ObservableProperty] private bool _showHomeSkeleton;
    [ObservableProperty] private bool _hasRecentlyPlayedItems;
    [ObservableProperty] private string _searchHeading = "Resultados de búsqueda";
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _searchTypeFilter = "Movie,Series,Episode";
    [ObservableProperty] private BaseItemDto? _detailItem;
    [ObservableProperty] private MediaSourceDto? _selectedMediaSource;
    [ObservableProperty] private bool _hasSimilarItems;
    [ObservableProperty] private bool _hasDetailCollectionItems;
    [ObservableProperty] private bool _hasQueueItems;
    [ObservableProperty] private string _queueButtonLabel = "≡ Cola";
    [ObservableProperty] private BaseItemDto? _selectedSeason;
    [ObservableProperty] private bool _isPlayerActive;
    [ObservableProperty] private bool _isMiniPlayerActive;
    [ObservableProperty] private bool _canNavigateBack;
    [ObservableProperty] private double _posterWidth = 166;
    [ObservableProperty] private string _userDisplayName = string.Empty;
    [ObservableProperty] private string _connectedServerUrl = string.Empty;
    [ObservableProperty] private bool _canLoadMoreLibrary;
    [ObservableProperty] private int _libraryTotalCount;
    [ObservableProperty] private string _preferredAudioLangInput = string.Empty;
    [ObservableProperty] private string _preferredSubLangInput = string.Empty;

    public bool IsHomeActive => string.Equals(CurrentPage, "Home", StringComparison.OrdinalIgnoreCase);
    public bool IsFavoritesActive => string.Equals(CurrentPage, "Favorites", StringComparison.OrdinalIgnoreCase);
    public bool IsCollectionsActive => string.Equals(CurrentPage, "Collections", StringComparison.OrdinalIgnoreCase);
    public bool IsPlaylistsActive => string.Equals(CurrentPage, "Playlists", StringComparison.OrdinalIgnoreCase);
    public bool IsDownloadsActive => string.Equals(CurrentPage, "Downloads", StringComparison.OrdinalIgnoreCase);
    public bool IsDetailEpisode => DetailItem is { IsEpisode: true } && !string.IsNullOrWhiteSpace(DetailItem.SeriesId);
    public bool IsDetailDownloadable => DetailItem is { IsMovie: true } or { IsEpisode: true };

    partial void OnCurrentPageChanged(string value)
    {
        OnPropertyChanged(nameof(IsHomeActive));
        OnPropertyChanged(nameof(IsFavoritesActive));
        OnPropertyChanged(nameof(IsCollectionsActive));
        OnPropertyChanged(nameof(IsPlaylistsActive));
        OnPropertyChanged(nameof(IsDownloadsActive));
        if (!string.Equals(value, "Library", StringComparison.OrdinalIgnoreCase))
        {
            SelectedLibraryId = string.Empty;
        }
        else if (SelectedLibrary is not null)
        {
            SelectedLibraryId = SelectedLibrary.Id;
        }
    }

    partial void OnDetailItemChanged(BaseItemDto? value)
    {
        OnPropertyChanged(nameof(IsDetailEpisode));
        OnPropertyChanged(nameof(IsDetailDownloadable));
    }

    // Docked Bottom Bar (persistent player bar)
    [ObservableProperty] private string _miniTitle = string.Empty;
    [ObservableProperty] private string _miniSubtitle = string.Empty;
    [ObservableProperty] private string? _miniPosterUrl;
    [ObservableProperty] private string _miniTimeText = "00:00 / 00:00";
    [ObservableProperty] private string _miniPlayPauseGlyph = "❚❚";
    [ObservableProperty] private bool _hasNextEpisode;
    [ObservableProperty] private bool _hasPreviousEpisode;
    [ObservableProperty] private bool _canUndoRemove;
    [ObservableProperty] private string _cacheSummaryText = string.Empty;
    [ObservableProperty] private string _watchStatsSummary = "Cargando estadísticas...";
    [ObservableProperty] private string _statsMoviesText = "0";
    [ObservableProperty] private string _statsEpisodesText = "0";
    [ObservableProperty] private string _statsFavoritesText = "0";
    [ObservableProperty] private string _statsOfflineText = "0 MB";
    [ObservableProperty] private string _connectedDevicesStatus = "Pulsa Actualizar para ver sesiones activas.";
    [ObservableProperty] private bool _hasConnectedDevices;
    [ObservableProperty] private string _mpvVersionText = string.Empty;
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private string _downloadProgressText = string.Empty;
    [ObservableProperty] private string _currentVersionLabel = "v1.0.0";
    [ObservableProperty] private string _gitHubRepoInput = string.Empty;
    [ObservableProperty] private string _selectedTheme = ThemeService.DarkTheme;
    [ObservableProperty] private string _selectedSkin = ThemeService.ClassicSkin;

    public bool IsClassicSkin => string.Equals(SelectedSkin, ThemeService.ClassicSkin, StringComparison.OrdinalIgnoreCase);
    public bool IsSapphireSkin => string.Equals(SelectedSkin, ThemeService.SapphireSkin, StringComparison.OrdinalIgnoreCase);
    public bool IsCyanSkin => string.Equals(SelectedSkin, ThemeService.CyanSkin, StringComparison.OrdinalIgnoreCase);
    public bool IsAmethystSkin => string.Equals(SelectedSkin, ThemeService.AmethystSkin, StringComparison.OrdinalIgnoreCase);
    public bool UsesTopTabsNav => !IsClassicSkin;
    public bool ShowLibraryHubs => IsSapphireSkin;
    public bool UseLandscapeCards => IsCyanSkin;
    public bool IsHeroCentered => IsSapphireSkin;

    partial void OnSelectedThemeChanged(string value)
    {
        var normalized = ThemeService.NormalizeTheme(value);

        if (!string.Equals(Session.Theme, normalized, StringComparison.OrdinalIgnoreCase))
        {
            Session.Theme = normalized;
            _sessionStore.Save(Session);
        }

        ThemeService.ApplyTheme(normalized, SelectedSkin, System.Windows.Application.Current?.MainWindow);
    }

    partial void OnSelectedSkinChanged(string value)
    {
        var normalized = ThemeService.NormalizeSkin(value);

        if (!string.Equals(Session.Skin, normalized, StringComparison.OrdinalIgnoreCase))
        {
            Session.Skin = normalized;
            _sessionStore.Save(Session);
        }

        OnPropertyChanged(nameof(IsClassicSkin));
        OnPropertyChanged(nameof(IsSapphireSkin));
        OnPropertyChanged(nameof(IsCyanSkin));
        OnPropertyChanged(nameof(IsAmethystSkin));
        OnPropertyChanged(nameof(UsesTopTabsNav));
        OnPropertyChanged(nameof(ShowLibraryHubs));
        OnPropertyChanged(nameof(UseLandscapeCards));
        OnPropertyChanged(nameof(IsHeroCentered));

        ThemeService.ApplyTheme(SelectedTheme, normalized, System.Windows.Application.Current?.MainWindow);
    }
    [ObservableProperty] private string _updateStatusText = string.Empty;
    [ObservableProperty] private string _updateReleaseNotes = string.Empty;
    [ObservableProperty] private bool _isUpdateAvailable;
    [ObservableProperty] private bool _isUpdating;
    [ObservableProperty] private double _updateProgressPercent;
    [ObservableProperty] private string _updateButtonLabel = "Actualizar";
    private BaseItemDto? _lastRemovedResumeItem;
    private long _lastRemovedResumeTicks;

    public double PosterHeight => Math.Round(PosterWidth * 1.48);

    public string UserInitial =>
        string.IsNullOrWhiteSpace(UserDisplayName)
            ? "?"
            : UserDisplayName.Trim()[0].ToString().ToUpperInvariant();

    partial void OnPosterWidthChanged(double value) => OnPropertyChanged(nameof(PosterHeight));
    partial void OnUserDisplayNameChanged(string value) => OnPropertyChanged(nameof(UserInitial));

    public void NavigateTo(string page)
    {
        if (!string.Equals(CurrentPage, page, StringComparison.OrdinalIgnoreCase))
        {
            _pageHistory.Push(CurrentPage);
            CurrentPage = page;
            CanNavigateBack = _pageHistory.Count > 0;
        }
    }

    [RelayCommand]
    public void NavigateBack()
    {
        if (_pageHistory.Count > 0)
        {
            CurrentPage = _pageHistory.Pop();
            CanNavigateBack = _pageHistory.Count > 0;
        }
        else
        {
            CurrentPage = "Home";
        }
    }

    // Settings
    [ObservableProperty] private int _selectedQualityMbps;
    [ObservableProperty] private string _mpvStatusText = string.Empty;
    [ObservableProperty] private bool _isMpvFound;
    [ObservableProperty] private bool _autoPlayNext = true;
    [ObservableProperty] private bool _autoSkipIntro;
    [ObservableProperty] private bool _pauseOnVideoClick = true;
    [ObservableProperty] private string _settingsSection = "Player";

    partial void OnSelectedQualityMbpsChanged(int value)
    {
        if (Session.MaxStreamingBitrateMbps != value)
        {
            Session.MaxStreamingBitrateMbps = value;
            _sessionStore.Save(Session);
        }
    }

    public async Task InitializeAsync()
    {
        if (Session.IsAuthenticated)
        {
            _api.ConfigureSession(Session);
            SaveCurrentAccountToList();
            UserDisplayName = Session.UserName;
            ConnectedServerUrl = Session.ServerUrl;
            IsAuthenticated = true;
            await LoadHomeAsync();
            _ = CheckForUpdatesSilentlyAsync();
        }
    }

    private async Task CheckForUpdatesSilentlyAsync()
    {
        var repo = string.IsNullOrWhiteSpace(Session.GitHubRepo)
            ? UpdateService.DefaultGitHubRepo
            : Session.GitHubRepo;

        try
        {
            var info = await _updateService.CheckLatestReleaseAsync(repo);
            if (info is not null)
            {
                _pendingUpdate = info;
                IsUpdateAvailable = true;
                UpdateButtonLabel = $"↑ {info.TagName}";
                UpdateStatusText = $"Nueva versión disponible: {info.TagName}";
                UpdateReleaseNotes = (info.ReleaseNotes ?? string.Empty).Trim();
                StatusMessage = $"Nueva actualización {info.TagName} disponible en Ajustes.";
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Error comprobando actualizaciones: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task CheckForUpdatesAsync()
    {
        var repo = UpdateService.NormalizeRepo(GitHubRepoInput);
        if (string.IsNullOrEmpty(repo))
        {
            UpdateStatusText = "Introduce tu repositorio (formato usuario/repositorio).";
            return;
        }

        Session.GitHubRepo = repo;
        _sessionStore.Save(Session);
        UpdateStatusText = "Buscando actualizaciones...";
        try
        {
            var info = await _updateService.CheckLatestReleaseAsync(repo);
            if (info is null)
            {
                _pendingUpdate = null;
                IsUpdateAvailable = false;
                UpdateReleaseNotes = string.Empty;
                UpdateStatusText = $"Ya tienes la última versión ({CurrentVersionLabel}).";
            }
            else
            {
                _pendingUpdate = info;
                IsUpdateAvailable = true;
                UpdateButtonLabel = $"↑ {info.TagName}";
                UpdateStatusText = $"Nueva versión disponible: {info.TagName}";
                UpdateReleaseNotes = (info.ReleaseNotes ?? string.Empty).Trim();
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"No se pudo comprobar: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task InstallUpdateAsync()
    {
        if (_pendingUpdate is null || IsUpdating) return;
        IsUpdating = true;
        UpdateProgressPercent = 0;
        try
        {
            var tag = _pendingUpdate.TagName;
            UpdateStatusText = $"Descargando {tag}...";
            var progress = new Progress<(double Percent, long DownloadedBytes, long TotalBytes)>(p =>
            {
                UpdateProgressPercent = p.Percent;
                var dlMb = p.DownloadedBytes / (1024.0 * 1024.0);
                UpdateStatusText = p.TotalBytes > 0
                    ? $"Descargando {tag}: {p.Percent:0}% ({dlMb:0.0} / {p.TotalBytes / (1024.0 * 1024.0):0.0} MB)"
                    : $"Descargando {tag}: {dlMb:0.0} MB";
            });

            var msiPath = await _updateService.DownloadInstallerAsync(_pendingUpdate, progress);
            UpdateProgressPercent = 100;
            UpdateStatusText = "Iniciando instalador...";
            UpdateService.LaunchInstaller(msiPath);
            System.Windows.Application.Current?.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"Error descargando actualización: {ex.Message}";
            ErrorMessage = UpdateStatusText;
        }
        finally
        {
            IsUpdating = false;
        }
    }

    public void RefreshMpvStatus()
    {
        var path = MpvController.FindMpvExecutable(Session.CustomMpvPath);
        if (path is not null)
        {
            IsMpvFound = true;
            MpvStatusText = $"mpv listo: {path}";
            if (_cachedMpvVersion is null)
            {
                _ = Task.Run(() =>
                {
                    var ver = MpvController.GetMpvVersion(path);
                    if (!string.IsNullOrWhiteSpace(ver))
                    {
                        _cachedMpvVersion = ver;
                        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => MpvVersionText = ver);
                    }
                });
            }
            else
            {
                MpvVersionText = _cachedMpvVersion;
            }
        }
        else
        {
            IsMpvFound = false;
            MpvStatusText = "mpv.exe no encontrado. Instálalo con: winget install shinchiro.mpv";
        }
    }

    public async Task LoginAsync(string password)
    {
        ErrorMessage = string.Empty;
        IsBusy = true;
        try
        {
            var auth = await _api.AuthenticateByNameAsync(
                ServerUrlInput,
                UsernameInput,
                password,
                Session.DeviceId);

            Session.ServerUrl = _api.ServerUrl;
            Session.ServerId = auth.ServerId;
            Session.UserId = auth.User?.Id ?? string.Empty;
            Session.UserName = auth.User?.Name ?? UsernameInput;
            Session.AccessToken = auth.AccessToken;
            SaveCurrentAccountToList();
            _sessionStore.Save(Session);

            UserDisplayName = Session.UserName;
            ConnectedServerUrl = Session.ServerUrl;
            IsAuthenticated = true;
            CurrentPage = "Home";
            await LoadHomeAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RefreshCurrentPageAsync()
    {
        if (!IsAuthenticated) return;
        switch (CurrentPage)
        {
            case "Home":
                await LoadHomeAsync();
                break;
            case "Favorites":
                await LoadFavoritesAsync();
                break;
            case "Collections":
                await LoadCollectionsAsync();
                break;
            case "Library":
                await ReloadLibraryItemsAsync();
                break;
            case "Search":
                await RefreshSearchAsync();
                break;
            case "Detail" when DetailItem is not null:
                await OpenItemAsync(DetailItem);
                break;
        }
    }

    [RelayCommand]
    public async Task LoadHomeAsync()
    {
        if (!IsAuthenticated) return;
        CurrentPage = "Home";
        IsBusy = true;
        ShowHomeSkeleton = LatestShelves.Count == 0 && !HasResumeItems;
        ErrorMessage = string.Empty;
        try
        {
            var views = await _api.GetViewsAsync();
            Libraries.ReplaceAll(views);

            // Load Resume, NextUp, RecentlyPlayed, and every library's Latest shelf in parallel!
            var resumeTask = _api.GetResumeItemsAsync(16);
            var nextUpTask = _api.GetNextUpAsync(16).ContinueWith(
                t => t.Status == TaskStatus.RanToCompletion ? t.Result : new List<BaseItemDto>(),
                TaskScheduler.Default);
            var recentlyPlayedTask = _api.GetRecentlyPlayedAsync(16).ContinueWith(
                t => t.Status == TaskStatus.RanToCompletion ? t.Result : new List<BaseItemDto>(),
                TaskScheduler.Default);
            var latestTasks = views.Select(async lib =>
            {
                try
                {
                    var items = await _api.GetLatestItemsAsync(lib.Id, 16);
                    return (lib, items);
                }
                catch
                {
                    return (lib, new List<BaseItemDto>());
                }
            }).ToArray();

            await Task.WhenAll(new Task[] { resumeTask, nextUpTask, recentlyPlayedTask }.Concat(latestTasks));

            var resume = resumeTask.Result;
            var nextUp = nextUpTask.Result;
            var recentlyPlayed = recentlyPlayedTask.Result;
            RecentlyPlayedItems.ReplaceAll(recentlyPlayed);
            HasRecentlyPlayedItems = RecentlyPlayedItems.Count > 0;

            var hidden = new HashSet<string>(Session.HiddenContinueWatchingIds, StringComparer.OrdinalIgnoreCase);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var mergedResume = new List<BaseItemDto>(resume.Count + nextUp.Count);
            foreach (var r in resume)
            {
                if (!hidden.Contains(r.Id) && seenIds.Add(r.Id))
                {
                    mergedResume.Add(r);
                }
            }
            foreach (var n in nextUp)
            {
                if (!hidden.Contains(n.Id) && seenIds.Add(n.Id))
                {
                    mergedResume.Add(n);
                }
            }
            ResumeItems.ReplaceAll(mergedResume);
            HasResumeItems = ResumeItems.Count > 0;

            LatestShelves.Clear();
            foreach (var task in latestTasks)
            {
                var (lib, latest) = task.Result;
                if (latest.Count > 0)
                {
                    var shelf = new LatestShelf
                    {
                        Title = $"Añadido recientemente en {lib.Name}",
                        LibraryId = lib.Id
                    };
                    foreach (var item in latest)
                    {
                        shelf.Items.Add(item);
                    }
                    LatestShelves.Add(shelf);
                }
            }

            HeroItem = ResumeItems.FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.BackdropUrl))
                       ?? LatestShelves.SelectMany(s => s.Items).FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.BackdropUrl))
                       ?? ResumeItems.FirstOrDefault()
                       ?? LatestShelves.SelectMany(s => s.Items).FirstOrDefault();
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            RefreshLocalDownloads();
            if (HasLocalDownloads)
            {
                IsOfflineMode = true;
                IsAuthenticated = true;
                CurrentPage = "Downloads";
                StatusMessage = "Servidor no disponible · Modo sin conexión (solo descargas)";
                ErrorMessage = string.Empty;
            }
            else
            {
                ErrorMessage = $"No se pudo conectar al servidor: {ex.Message}";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"No se pudo cargar Inicio: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            ShowHomeSkeleton = false;
        }
    }

    [RelayCommand]
    public async Task PlayRandomAsync(string? scope)
    {
        if (!IsAuthenticated) return;
        IsBusy = true;
        try
        {
            var parentId = string.Equals(scope, "library", StringComparison.OrdinalIgnoreCase)
                ? SelectedLibrary?.Id
                : null;
            var item = await _api.GetRandomUnplayedItemAsync(parentId);
            if (item is null)
            {
                StatusMessage = "No hay elementos sin ver disponibles para elegir al azar.";
                return;
            }
            StatusMessage = $"🎲 Reproduciendo: {item.DisplayTitle}";
            PlayItemRequested?.Invoke(item, 0);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error al elegir aleatorio: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SaveCurrentAccountToList()
    {
        if (!Session.IsAuthenticated) return;
        var existing = Session.SavedAccounts.FirstOrDefault(a =>
            string.Equals(a.ServerUrl, Session.ServerUrl, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.UserId, Session.UserId, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.UserName = Session.UserName;
            existing.AccessToken = Session.AccessToken;
        }
        else
        {
            Session.SavedAccounts.Add(new SavedAccount
            {
                ServerUrl = Session.ServerUrl,
                UserId = Session.UserId,
                UserName = Session.UserName,
                AccessToken = Session.AccessToken
            });
        }
        RefreshSavedAccounts();
    }

    private void RefreshSavedAccounts()
    {
        SavedAccounts.ReplaceAll(Session.SavedAccounts);
        HasSavedAccounts = SavedAccounts.Count > 0;
    }

    [RelayCommand]
    public async Task SwitchAccountAsync(SavedAccount? account)
    {
        if (account is null || string.IsNullOrWhiteSpace(account.AccessToken)) return;
        Session.ServerUrl = account.ServerUrl;
        Session.UserId = account.UserId;
        Session.UserName = account.UserName;
        Session.AccessToken = account.AccessToken;
        _sessionStore.Save(Session);
        _api.ConfigureSession(Session);

        UserDisplayName = Session.UserName;
        ConnectedServerUrl = Session.ServerUrl;
        ClearUserCollections();
        IsAuthenticated = true;
        CurrentPage = "Home";
        StatusMessage = $"Sesión cambiada a {account.UserName}.";
        await LoadHomeAsync();
    }

    [RelayCommand]
    public async Task OpenPersonAsync(PersonDto? person)
    {
        if (person is null || string.IsNullOrWhiteSpace(person.Id)) return;
        SearchHeading = $"Con {person.Name}";
        NavigateTo("Search");
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var items = await _api.GetItemsByPersonAsync(person.Id, 60);
            SearchResults.ReplaceAll(items);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error buscando títulos de {person.Name}: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void RemoveSavedAccount(SavedAccount? account)
    {
        if (account is null) return;
        Session.SavedAccounts.RemoveAll(a => string.Equals(a.Id, account.Id, StringComparison.OrdinalIgnoreCase));
        _sessionStore.Save(Session);
        RefreshSavedAccounts();
        StatusMessage = $"Perfil «{account.UserName}» eliminado.";
    }

    [RelayCommand]
    public async Task OpenLibraryAsync(BaseItemDto? library)
    {
        if (library is null) return;
        SelectedLibrary = library;
        SelectedLibraryId = library.Id;
        SelectedGenre = "Todos";
        SelectedLetter = string.Empty;
        NavigateTo("Library");
        _ = LoadLibraryGenresAsync(library.Id);
        await ReloadLibraryItemsAsync();
    }

    private async Task LoadLibraryGenresAsync(string parentId)
    {
        try
        {
            var genres = await _api.GetGenresAsync(parentId);
            var list = new List<string>(genres.Count + 1) { "Todos" };
            list.AddRange(genres);
            LibraryGenres.ReplaceAll(list);
        }
        catch
        {
            // Non-fatal.
        }
    }

    public async Task RefreshResumeSilentlyAsync()
    {
        if (!IsAuthenticated) return;
        try
        {
            var resume = await _api.GetResumeItemsAsync(16);
            var nextUp = new List<BaseItemDto>();
            try
            {
                nextUp = await _api.GetNextUpAsync(16);
            }
            catch
            {
                // Optional.
            }

            var hidden = new HashSet<string>(Session.HiddenContinueWatchingIds, StringComparer.OrdinalIgnoreCase);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var merged = new List<BaseItemDto>(resume.Count + nextUp.Count);
            foreach (var r in resume)
            {
                if (!hidden.Contains(r.Id) && seenIds.Add(r.Id)) merged.Add(r);
            }
            foreach (var n in nextUp)
            {
                if (!hidden.Contains(n.Id) && seenIds.Add(n.Id)) merged.Add(n);
            }
            ResumeItems.ReplaceAll(merged);
            HasResumeItems = ResumeItems.Count > 0;
        }
        catch
        {
            // Non-fatal background refresh.
        }
    }

    public async Task ReloadLibraryItemsAsync()
    {
        if (SelectedLibrary is null) return;
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var order = SelectedSort is "DateCreated" or "PremiereDate" or "CommunityRating"
                ? "Descending"
                : "Ascending";
            int? year = int.TryParse(SelectedYear, out var parsedYear) ? parsedYear : null;
            var page = await _api.GetLibraryItemsPageAsync(
                SelectedLibrary.Id, SelectedSort, order, 120, 0, SelectedFilter, SelectedGenre, year, SelectedLetter);
            _allLoadedLibraryItems.Clear();
            _allLoadedLibraryItems.AddRange(page.Items);
            if (!year.HasValue)
            {
                var years = page.Items
                    .Where(i => i.ProductionYear.HasValue)
                    .Select(i => i.ProductionYear!.Value)
                    .Distinct()
                    .OrderByDescending(y => y)
                    .Select(y => y.ToString())
                    .ToList();
                var list = new List<string> { "Todos" };
                list.AddRange(years);
                LibraryYears.ReplaceAll(list);
            }
            ApplyLibraryResolutionFilter();
            LibraryTotalCount = page.TotalRecordCount;
            CanLoadMoreLibrary = _allLoadedLibraryItems.Count < LibraryTotalCount;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error cargando biblioteca: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void ApplyLibraryResolutionFilter()
    {
        var items = SelectedResolution switch
        {
            "4K" => _allLoadedLibraryItems.Where(i => i.MaxVideoWidth >= 3800 || i.IsSeries).ToList(),
            "1080p" => _allLoadedLibraryItems.Where(i => (i.MaxVideoWidth is >= 1900 and < 3800) || i.IsSeries).ToList(),
            "720p" => _allLoadedLibraryItems.Where(i => (i.MaxVideoWidth is >= 1200 and < 1900) || i.IsSeries).ToList(),
            _ => _allLoadedLibraryItems
        };
        LibraryItems.ReplaceAll(items);
        UpdateLibraryFilterIndicators();
    }

    private void UpdateLibraryFilterIndicators()
    {
        LibraryCountLabel = LibraryTotalCount > LibraryItems.Count && !HasActiveLibraryFilters
            ? $"{LibraryItems.Count} de {LibraryTotalCount}"
            : $"{LibraryItems.Count} títulos";
        HasActiveLibraryFilters =
            !string.Equals(SelectedFilter, "All", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(SelectedGenre, "Todos", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(SelectedYear, "Todos", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(SelectedResolution, "Todas", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(SelectedLetter);
    }

    [RelayCommand]
    public async Task SelectLibraryLetterAsync(string? letter)
    {
        if (string.IsNullOrWhiteSpace(letter)) return;
        SelectedLetter = string.Equals(SelectedLetter, letter, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : letter;
        await ReloadLibraryItemsAsync();
    }

    [RelayCommand]
    public async Task ClearLibraryFiltersAsync()
    {
        SelectedFilter = "All";
        SelectedGenre = "Todos";
        SelectedYear = "Todos";
        SelectedResolution = "Todas";
        SelectedLetter = string.Empty;
        await ReloadLibraryItemsAsync();
    }

    [RelayCommand]
    public void ToggleSidebar() => IsSidebarVisible = !IsSidebarVisible;

    [RelayCommand]
    public async Task LoadMoreLibraryItemsAsync()
    {
        if (SelectedLibrary is null || IsBusy || !CanLoadMoreLibrary) return;
        IsBusy = true;
        try
        {
            var order = SelectedSort is "DateCreated" or "PremiereDate" or "CommunityRating"
                ? "Descending"
                : "Ascending";
            int? year = int.TryParse(SelectedYear, out var parsedYear) ? parsedYear : null;
            var page = await _api.GetLibraryItemsPageAsync(
                SelectedLibrary.Id, SelectedSort, order, 120, _allLoadedLibraryItems.Count, SelectedFilter, SelectedGenre, year, SelectedLetter);
            _allLoadedLibraryItems.AddRange(page.Items);
            if (!year.HasValue && page.Items.Count > 0)
            {
                var years = _allLoadedLibraryItems
                    .Where(i => i.ProductionYear.HasValue)
                    .Select(i => i.ProductionYear!.Value)
                    .Distinct()
                    .OrderByDescending(y => y)
                    .Select(y => y.ToString())
                    .ToList();
                var list = new List<string>(years.Count + 1) { "Todos" };
                list.AddRange(years);
                if (list.Count != LibraryYears.Count)
                {
                    LibraryYears.ReplaceAll(list);
                }
            }
            ApplyLibraryResolutionFilter();
            LibraryTotalCount = page.TotalRecordCount;
            CanLoadMoreLibrary = _allLoadedLibraryItems.Count < LibraryTotalCount;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error cargando más elementos: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task LoadFavoritesAsync()
    {
        if (!IsAuthenticated) return;
        NavigateTo("Favorites");
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var items = await _api.GetFavoritesAsync(200);
            FavoritesItems.ReplaceAll(items);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error cargando Lista para ver: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task LoadCollectionsAsync()
    {
        if (!IsAuthenticated) return;
        NavigateTo("Collections");
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var items = await _api.GetCollectionsAsync(200);
            CollectionsItems.ReplaceAll(items);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error cargando colecciones: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void AddToQueue(BaseItemDto? item)
    {
        var target = item ?? DetailItem;
        if (target is null) return;
        if (!PlaybackQueue.Any(q => string.Equals(q.Id, target.Id, StringComparison.OrdinalIgnoreCase)))
        {
            PlaybackQueue.Add(target);
            UpdateQueueMeta();
            StatusMessage = $"«{target.CardTitle}» añadido a la cola.";
        }
        else
        {
            StatusMessage = $"«{target.CardTitle}» ya está en la cola.";
        }
    }

    [RelayCommand]
    public void RemoveFromQueue(BaseItemDto? item)
    {
        if (item is null) return;
        for (var i = PlaybackQueue.Count - 1; i >= 0; i--)
        {
            if (string.Equals(PlaybackQueue[i].Id, item.Id, StringComparison.OrdinalIgnoreCase))
            {
                PlaybackQueue.RemoveAt(i);
            }
        }
        UpdateQueueMeta();
    }

    [RelayCommand]
    public void ClearQueue()
    {
        PlaybackQueue.Clear();
        UpdateQueueMeta();
        StatusMessage = "Cola de reproducción vaciada.";
    }

    public BaseItemDto? DequeueNext()
    {
        if (PlaybackQueue.Count == 0)
        {
            return null;
        }

        var next = PlaybackQueue[0];
        PlaybackQueue.RemoveAt(0);
        UpdateQueueMeta();
        return next;
    }

    private void UpdateQueueMeta()
    {
        HasQueueItems = PlaybackQueue.Count > 0;
        QueueButtonLabel = PlaybackQueue.Count > 0 ? $"≡ Cola ({PlaybackQueue.Count})" : "≡ Cola";
        Session.SavedQueueItems = PlaybackQueue
            .Select(q => new SavedQueueItem
            {
                Id = q.Id,
                Name = q.Name,
                SeriesName = q.SeriesName,
                Type = q.Type,
                RunTimeTicks = q.RunTimeTicks
            })
            .ToList();
        _sessionStore.Save(Session);
    }

    private void RestorePlaybackQueue()
    {
        if (Session.SavedQueueItems.Count == 0) return;
        var restored = Session.SavedQueueItems
            .Where(s => !string.IsNullOrWhiteSpace(s.Id))
            .Select(s => new BaseItemDto
            {
                Id = s.Id,
                Name = s.Name,
                SeriesName = s.SeriesName,
                Type = string.IsNullOrWhiteSpace(s.Type) ? "Movie" : s.Type,
                RunTimeTicks = s.RunTimeTicks
            })
            .ToList();
        PlaybackQueue.ReplaceAll(restored);
        HasQueueItems = PlaybackQueue.Count > 0;
        QueueButtonLabel = PlaybackQueue.Count > 0 ? $"≡ Cola ({PlaybackQueue.Count})" : "≡ Cola";
    }

    private void RefreshSearchHistory()
    {
        SearchHistory.ReplaceAll(Session.SearchHistory.Take(10).ToList());
        HasSearchHistory = SearchHistory.Count > 0;
    }

    private void RecordSearchHistory(string query)
    {
        var q = query.Trim();
        if (q.Length < 2) return;
        Session.SearchHistory.RemoveAll(h => string.Equals(h, q, StringComparison.OrdinalIgnoreCase));
        Session.SearchHistory.Insert(0, q);
        if (Session.SearchHistory.Count > 10)
        {
            Session.SearchHistory.RemoveRange(10, Session.SearchHistory.Count - 10);
        }
        _sessionStore.Save(Session);
        RefreshSearchHistory();
    }

    [RelayCommand]
    public void ClearSearchHistory()
    {
        Session.SearchHistory.Clear();
        _sessionStore.Save(Session);
        RefreshSearchHistory();
    }

    [RelayCommand]
    public void UseSearchHistory(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return;
        SearchQuery = query;
    }

    public void RefreshMonitorOptions()
    {
        var options = new List<MonitorOption> { new() { Index = -1, Label = "Automático (pantalla actual)" } };
        var monitors = ScreenHelper.GetMonitorBounds();
        for (var i = 0; i < monitors.Count; i++)
        {
            var r = monitors[i];
            options.Add(new MonitorOption
            {
                Index = i,
                Label = $"Monitor {i + 1} ({(int)r.Width}×{(int)r.Height})"
            });
        }
        AvailableMonitors.ReplaceAll(options);
    }

    private void LoadAdvancedSettingsFromSession()
    {
        HasProfilePin = !string.IsNullOrWhiteSpace(Session.ProfilePinHash);
        MiniPlayerOpacity = Math.Clamp(Session.MiniPlayerOpacity <= 0 ? 1.0 : Session.MiniPlayerOpacity, 0.4, 1.0);
        SelectedMonitorIndex = Session.PreferredMonitorIndex;
        HotkeyPlayPause = GetCustomHotkey("PlayPause", "Space");
        HotkeyFullscreen = GetCustomHotkey("Fullscreen", "F");
        HotkeyMiniPlayer = GetCustomHotkey("MiniPlayer", "I");
        HotkeyScreenshot = GetCustomHotkey("Screenshot", "S");
        HotkeySkipSegment = GetCustomHotkey("SkipSegment", "Enter");
        HotkeySubtitles = GetCustomHotkey("Subtitles", "C");
    }

    public string GetCustomHotkey(string action, string fallback) =>
        Session.CustomHotkeys.TryGetValue(action, out var k) && !string.IsNullOrWhiteSpace(k)
            ? k.Trim()
            : fallback;

    partial void OnMiniPlayerOpacityChanged(double value)
    {
        var clamped = Math.Clamp(value, 0.4, 1.0);
        if (Math.Abs(Session.MiniPlayerOpacity - clamped) > 0.005)
        {
            Session.MiniPlayerOpacity = clamped;
            _sessionStore.Save(Session);
        }
    }

    partial void OnSelectedMonitorIndexChanged(int value)
    {
        if (Session.PreferredMonitorIndex != value)
        {
            Session.PreferredMonitorIndex = value;
            _sessionStore.Save(Session);
        }
    }

    public void SaveCustomHotkeys()
    {
        Session.CustomHotkeys["PlayPause"] = NormalizeKeyName(HotkeyPlayPause, "Space");
        Session.CustomHotkeys["Fullscreen"] = NormalizeKeyName(HotkeyFullscreen, "F");
        Session.CustomHotkeys["MiniPlayer"] = NormalizeKeyName(HotkeyMiniPlayer, "I");
        Session.CustomHotkeys["Screenshot"] = NormalizeKeyName(HotkeyScreenshot, "S");
        Session.CustomHotkeys["SkipSegment"] = NormalizeKeyName(HotkeySkipSegment, "Enter");
        Session.CustomHotkeys["Subtitles"] = NormalizeKeyName(HotkeySubtitles, "C");
        _sessionStore.Save(Session);
        LoadAdvancedSettingsFromSession();
        StatusMessage = "Atajos de teclado guardados.";
    }

    private static string NormalizeKeyName(string? value, string fallback)
    {
        var cleaned = (value ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }

    private string HashPin(string pin)
    {
        var salted = System.Text.Encoding.UTF8.GetBytes($"{Session.DeviceId}:{pin}");
        var hash = System.Security.Cryptography.SHA256.HashData(salted);
        return Convert.ToHexString(hash);
    }

    public void SetProfilePin(string pin)
    {
        var trimmed = (pin ?? string.Empty).Trim();
        if (trimmed.Length < 4 || !trimmed.All(char.IsAsciiDigit))
        {
            ErrorMessage = "El PIN debe tener al menos 4 dígitos numéricos.";
            return;
        }
        Session.ProfilePinHash = HashPin(trimmed);
        _sessionStore.Save(Session);
        HasProfilePin = true;
        StatusMessage = "PIN de perfil activado.";
    }

    [RelayCommand]
    public void ClearProfilePin()
    {
        Session.ProfilePinHash = null;
        _sessionStore.Save(Session);
        HasProfilePin = false;
        StatusMessage = "PIN de perfil eliminado.";
    }

    public bool VerifyProfilePin(string pin)
    {
        if (string.IsNullOrWhiteSpace(Session.ProfilePinHash)) return true;
        var expected = System.Text.Encoding.ASCII.GetBytes(Session.ProfilePinHash);
        var actual = System.Text.Encoding.ASCII.GetBytes(HashPin((pin ?? string.Empty).Trim()));
        return expected.Length == actual.Length &&
               System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    [RelayCommand]
    public void OpenSearch()
    {
        NavigateTo("Search");
        ErrorMessage = string.Empty;
    }

    partial void OnSearchQueryChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && CurrentPage != "Search")
        {
            NavigateTo("Search");
        }
        _ = PerformSearchDebouncedAsync(value);
    }

    public async Task RefreshSearchAsync()
    {
        await PerformSearchDebouncedAsync(SearchQuery, immediate: true);
    }

    private async Task PerformSearchDebouncedAsync(string query, bool immediate = false)
    {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        if (string.IsNullOrWhiteSpace(query))
        {
            SearchResults.Clear();
            return;
        }

        try
        {
            if (!immediate)
            {
                await Task.Delay(300, ct);
            }
            var results = await _api.SearchAsync(query, 48, ct, SearchTypeFilter);
            if (!ct.IsCancellationRequested)
            {
                SearchResults.ReplaceAll(results);
                RecordSearchHistory(query);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer keystroke.
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error en la búsqueda: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task OpenItemAsync(BaseItemDto? item)
    {
        if (item is null) return;
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            // If user clicked a Resume episode, fetch full item metadata and open its detail or play directly
            var full = await _api.GetItemAsync(item.Id);
            DetailItem = full;
            SelectedMediaSource = full.MediaSources.FirstOrDefault();
            DetailSeasons.Clear();
            DetailEpisodes.Clear();
            DetailCollectionItems.Clear();
            HasDetailCollectionItems = false;
            SimilarItems.Clear();
            HasSimilarItems = false;
            SelectedSeason = null;

            if (full.IsBoxSet)
            {
                var children = await _api.GetCollectionItemsAsync(full.Id);
                DetailCollectionItems.ReplaceAll(children);
                HasDetailCollectionItems = DetailCollectionItems.Count > 0;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var similar = await _api.GetSimilarItemsAsync(full.Id, 12);
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        if (DetailItem?.Id == full.Id)
                        {
                            SimilarItems.ReplaceAll(similar);
                            HasSimilarItems = SimilarItems.Count > 0;
                        }
                    });
                }
                catch
                {
                    // Non-fatal.
                }
            });

            if (full.IsSeries)
            {
                var seasons = await _api.GetSeasonsAsync(full.Id);
                DetailSeasons.ReplaceAll(seasons);

                if (DetailSeasons.Count > 0)
                {
                    SelectedSeason = DetailSeasons[0];
                    await LoadSeasonEpisodesAsync(DetailSeasons[0]);
                }
            }

            NavigateTo("Detail");
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error abriendo detalle: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnSelectedSeasonChanged(BaseItemDto? value)
    {
        SelectedSeasonId = value?.Id ?? string.Empty;
    }

    [RelayCommand]
    public async Task SelectSeasonAsync(BaseItemDto? season)
    {
        if (season is null) return;
        SelectedSeason = season;
        await LoadSeasonEpisodesAsync(season);
    }

    private async Task LoadSeasonEpisodesAsync(BaseItemDto season)
    {
        if (DetailItem is null) return;
        try
        {
            var episodes = await _api.GetEpisodesAsync(DetailItem.Id, season.Id);
            DetailEpisodes.ReplaceAll(episodes);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error cargando episodios: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task PlayItemFromStartAsync(BaseItemDto? item)
    {
        await PlayItemInternalAsync(item, forceFromStart: true);
    }

    [RelayCommand]
    public async Task PlayItemAsync(BaseItemDto? item)
    {
        await PlayItemInternalAsync(item, forceFromStart: false);
    }

    [RelayCommand]
    public async Task OpenSeriesOfEpisodeAsync()
    {
        if (DetailItem is not { IsEpisode: true } ep || string.IsNullOrWhiteSpace(ep.SeriesId))
        {
            return;
        }

        await OpenItemAsync(new BaseItemDto { Id = ep.SeriesId, Type = "Series" });
    }

    private async Task PlayItemInternalAsync(BaseItemDto? item, bool forceFromStart)
    {
        var target = item ?? DetailItem;
        if (target is null) return;

        // If Play is pressed on a Series, prefer Jellyfin's NextUp (covers Season 2, 3, etc.!).
        if (target.IsSeries)
        {
            BaseItemDto? nextUp = null;
            try
            {
                nextUp = await _api.GetSeriesNextUpAsync(target.Id);
            }
            catch
            {
                // Fallback below.
            }

            if (nextUp is not null)
            {
                target = nextUp;
            }
            else
            {
                if (DetailEpisodes.Count == 0 && DetailSeasons.Count > 0)
                {
                    await LoadSeasonEpisodesAsync(DetailSeasons[0]);
                }

                target = DetailEpisodes.FirstOrDefault(e => e.HasProgress)
                         ?? DetailEpisodes.FirstOrDefault(e => e.UserData?.Played != true)
                         ?? DetailEpisodes.FirstOrDefault();
                if (target is null)
                {
                    return;
                }
            }
        }

        var full = await _api.GetItemAsync(target.Id);
        if (Session.HiddenContinueWatchingIds.RemoveAll(id => string.Equals(id, full.Id, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            _sessionStore.Save(Session);
        }

        var startSeconds = !forceFromStart && full.UserData?.PlaybackPositionTicks > 0 && full.UserData.Played != true
            ? TimeSpan.FromTicks(full.UserData.PlaybackPositionTicks).TotalSeconds
            : 0;

        PlayItemRequested?.Invoke(full, startSeconds);
    }

    [RelayCommand]
    public async Task RemoveFromContinueWatchingAsync(BaseItemDto? item)
    {
        if (item is null) return;
        try
        {
            _lastRemovedResumeItem = item;
            _lastRemovedResumeTicks = item.UserData?.PlaybackPositionTicks ?? 0;

            await _api.ReportPlaybackStoppedAsync(new PlaybackStopInfo
            {
                ItemId = item.Id,
                MediaSourceId = item.MediaSources.FirstOrDefault()?.Id,
                PositionTicks = 0
            });

            if (item.UserData is not null)
            {
                item.UserData.PlaybackPositionTicks = 0;
                item.UserData.PlayedPercentage = 0;
            }

            if (!Session.HiddenContinueWatchingIds.Any(id => string.Equals(id, item.Id, StringComparison.OrdinalIgnoreCase)))
            {
                Session.HiddenContinueWatchingIds.Add(item.Id);
                _sessionStore.Save(Session);
            }

            for (var i = ResumeItems.Count - 1; i >= 0; i--)
            {
                if (string.Equals(ResumeItems[i].Id, item.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ResumeItems.RemoveAt(i);
                }
            }
            HasResumeItems = ResumeItems.Count > 0;
            CanUndoRemove = true;
            StatusMessage = $"«{item.CardTitle}» quitado de Continuar viendo.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"No se pudo quitar de Continuar viendo: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task UndoRemoveFromContinueWatchingAsync()
    {
        if (_lastRemovedResumeItem is null) return;
        var item = _lastRemovedResumeItem;
        var ticks = _lastRemovedResumeTicks;
        _lastRemovedResumeItem = null;
        CanUndoRemove = false;

        try
        {
            Session.HiddenContinueWatchingIds.RemoveAll(id => string.Equals(id, item.Id, StringComparison.OrdinalIgnoreCase));
            _sessionStore.Save(Session);

            if (ticks > 0)
            {
                await _api.ReportPlaybackStoppedAsync(new PlaybackStopInfo
                {
                    ItemId = item.Id,
                    MediaSourceId = item.MediaSources.FirstOrDefault()?.Id,
                    PositionTicks = ticks
                });
                if (item.UserData is not null)
                {
                    item.UserData.PlaybackPositionTicks = ticks;
                }
            }

            await RefreshResumeSilentlyAsync();
            StatusMessage = $"«{item.CardTitle}» restaurado en Continuar viendo.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"No se pudo restaurar: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task TogglePlayedAsync(BaseItemDto? item)
    {
        var target = item ?? DetailItem;
        if (target is null) return;
        try
        {
            if (target.UserData?.Played == true)
            {
                await _api.MarkUnplayedAsync(target.Id);
            }
            else
            {
                await _api.MarkPlayedAsync(target.Id);
            }
            _watchStatsFetchedAtUtc = default;

            var refreshed = await _api.GetItemAsync(target.Id);
            if (DetailItem?.Id == refreshed.Id)
            {
                DetailItem = refreshed;
            }

            // Replace in visible collections so UI updates immediately
            ReplaceInCollection(DetailEpisodes, refreshed);
            ReplaceInCollection(ResumeItems, refreshed);
            ReplaceInCollection(LibraryItems, refreshed);
            ReplaceInCollection(FavoritesItems, refreshed);
            ReplaceInCollection(SearchResults, refreshed);
            ReplaceInCollection(SimilarItems, refreshed);
            foreach (var shelf in LatestShelves)
            {
                ReplaceInCollection(shelf.Items, refreshed);
            }

            _ = RefreshResumeSilentlyAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"No se pudo actualizar el estado: {ex.Message}";
        }
    }

    private static void ReplaceInCollection(ObservableCollection<BaseItemDto> collection, BaseItemDto updated)
    {
        for (var i = 0; i < collection.Count; i++)
        {
            if (string.Equals(collection[i].Id, updated.Id, StringComparison.OrdinalIgnoreCase))
            {
                collection[i] = updated;
            }
        }
    }

    [RelayCommand]
    public async Task MarkSeasonUnplayedAsync()
    {
        if (SelectedSeason is null || DetailItem is null) return;
        try
        {
            await _api.MarkUnplayedAsync(SelectedSeason.Id);
            _watchStatsFetchedAtUtc = default;
            await LoadSeasonEpisodesAsync(SelectedSeason);
            _ = RefreshResumeSilentlyAsync();
            StatusMessage = $"{SelectedSeason.Name} marcada como no vista.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"No se pudo desmarcar la temporada: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task MarkSeasonPlayedAsync()
    {
        if (SelectedSeason is null || DetailItem is null) return;
        try
        {
            await _api.MarkPlayedAsync(SelectedSeason.Id);
            _watchStatsFetchedAtUtc = default;
            await LoadSeasonEpisodesAsync(SelectedSeason);
            _ = RefreshResumeSilentlyAsync();
            StatusMessage = $"{SelectedSeason.Name} marcada como vista.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"No se pudo marcar la temporada: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task ToggleFavoriteAsync(BaseItemDto? item)
    {
        var target = item ?? DetailItem;
        if (target is null) return;
        try
        {
            if (target.IsFavorite)
            {
                await _api.UnmarkFavoriteAsync(target.Id);
            }
            else
            {
                await _api.MarkFavoriteAsync(target.Id);
            }

            var refreshed = await _api.GetItemAsync(target.Id);
            if (DetailItem?.Id == refreshed.Id)
            {
                DetailItem = refreshed;
            }

            // Update immediately across all visible shelves/grids
            ReplaceInCollection(DetailEpisodes, refreshed);
            ReplaceInCollection(ResumeItems, refreshed);
            ReplaceInCollection(LibraryItems, refreshed);
            ReplaceInCollection(SearchResults, refreshed);
            ReplaceInCollection(SimilarItems, refreshed);
            foreach (var shelf in LatestShelves)
            {
                ReplaceInCollection(shelf.Items, refreshed);
            }

            if (!refreshed.IsFavorite)
            {
                for (var i = FavoritesItems.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(FavoritesItems[i].Id, refreshed.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        FavoritesItems.RemoveAt(i);
                    }
                }
            }
            else if (CurrentPage == "Favorites")
            {
                await LoadFavoritesAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"No se pudo actualizar Favoritos: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task LoadPlaylistsAsync()
    {
        if (!IsAuthenticated) return;
        NavigateTo("Playlists");
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var items = await _api.GetPlaylistsAsync(100);
            PlaylistsItems.ReplaceAll(items);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error cargando playlists: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task AddItemToNewPlaylistAsync(string playlistName, BaseItemDto item)
    {
        if (string.IsNullOrWhiteSpace(playlistName)) return;
        try
        {
            await _api.CreatePlaylistAsync(playlistName.Trim(), item.Id);
            StatusMessage = $"Playlist «{playlistName.Trim()}» creada con «{item.CardTitle}».";
            var items = await _api.GetPlaylistsAsync(100);
            PlaylistsItems.ReplaceAll(items);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"No se pudo crear la playlist: {ex.Message}";
        }
    }

    public async Task AddItemToExistingPlaylistAsync(string playlistId, string playlistName, BaseItemDto item)
    {
        try
        {
            await _api.AddToPlaylistAsync(playlistId, item.Id);
            StatusMessage = $"«{item.CardTitle}» añadido a «{playlistName}».";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"No se pudo añadir a la playlist: {ex.Message}";
        }
    }

    [RelayCommand]
    public void OpenDownloads()
    {
        DownloadedItems.ReplaceAll(_downloadService.LoadAll());
        NavigateTo("Downloads");
    }

    public string DownloadsDirectory => _downloadService.DownloadsDirectory;

    [RelayCommand]
    public async Task DownloadItemAsync(BaseItemDto? item)
    {
        var target = item ?? DetailItem;
        if (target is null || (!target.IsMovie && !target.IsEpisode)) return;
        if (IsDownloading)
        {
            StatusMessage = "Ya hay una descarga en curso.";
            return;
        }

        IsDownloading = true;
        DownloadProgressText = "Preparando descarga...";
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        try
        {
            var full = await _api.GetItemAsync(target.Id, _downloadCts.Token);
            var source = full.MediaSources.FirstOrDefault();
            var url = _api.GetDirectPlayUrl(full.Id, source?.Id);
            var ext = source?.Container ?? "mkv";
            var progress = new Progress<double>(pct => DownloadProgressText = $"Descargando «{full.DisplayTitle}»: {pct:0}%");

            await _downloadService.DownloadAsync(full, url, ext, progress, _downloadCts.Token);
            DownloadedItems.ReplaceAll(_downloadService.LoadAll());
            StatusMessage = $"✓ Descarga completada: {full.DisplayTitle}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Descarga cancelada.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error en descarga: {ex.Message}";
        }
        finally
        {
            IsDownloading = false;
            DownloadProgressText = string.Empty;
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    [RelayCommand]
    public void CancelDownload()
    {
        _downloadCts?.Cancel();
    }

    [RelayCommand]
    public void DeleteDownload(DownloadedItem? item)
    {
        if (item is null) return;
        _downloadService.Delete(item);
        DownloadedItems.ReplaceAll(_downloadService.LoadAll());
        StatusMessage = $"Descarga eliminada: {item.Title}";
    }

    [RelayCommand]
    public void OpenSettings()
    {
        RefreshMpvStatus();
        CacheSummaryText = ImageCacheService.GetCacheSummary();
        AutoPlayNext = Session.AutoPlayNext;
        AutoSkipIntro = Session.AutoSkipIntro;
        PauseOnVideoClick = Session.PauseOnVideoClick;
        SelectedQualityMbps = Session.MaxStreamingBitrateMbps;
        PreferredAudioLangInput = Session.PreferredAudioLang ?? string.Empty;
        PreferredSubLangInput = Session.PreferredSubLang ?? string.Empty;
        GitHubRepoInput = string.IsNullOrWhiteSpace(Session.GitHubRepo)
            ? UpdateService.DefaultGitHubRepo
            : Session.GitHubRepo;
        SelectedTheme = ThemeService.NormalizeTheme(Session.Theme);
        SelectedSkin = ThemeService.NormalizeSkin(Session.Skin);
        RefreshHomeShelfConfigs();
        RefreshSavedSmartViews();
        RefreshLocalDownloads();
        RestorePlaybackQueue();
        RefreshSearchHistory();
        RefreshMonitorOptions();
        LoadAdvancedSettingsFromSession();
        RefreshSavedAccounts();
        _ = LoadWatchStatsAsync();
        _ = RefreshConnectedDevicesAsync();
        NavigateTo("Settings");
    }

    [RelayCommand]
    public async Task RefreshConnectedDevicesAsync()
    {
        if (!IsAuthenticated) return;
        try
        {
            ConnectedDevicesStatus = "Cargando dispositivos...";
            var list = await _api.GetAllSessionsAsync();
            ConnectedDevices.ReplaceAll(list);
            HasConnectedDevices = list.Count > 0;
            ConnectedDevicesStatus = list.Count == 0
                ? "Sin sesiones activas en Jellyfin."
                : $"{list.Count} dispositivo(s) conectado(s).";
        }
        catch
        {
            ConnectedDevicesStatus = "No se pudieron cargar los dispositivos.";
        }
    }

    [RelayCommand]
    public async Task DisconnectDeviceAsync(RemoteSessionInfo? device)
    {
        if (device is null || string.IsNullOrWhiteSpace(device.DeviceId) || device.IsCurrentDevice) return;
        try
        {
            var ok = await _api.DeleteDeviceAsync(device.DeviceId);
            if (ok)
            {
                ConnectedDevices.Remove(device);
                HasConnectedDevices = ConnectedDevices.Count > 0;
                ConnectedDevicesStatus = $"Dispositivo desconectado: {device.DisplayTitle}";
            }
            else
            {
                ConnectedDevicesStatus = "No se pudo desconectar (requiere permisos de administrador).";
            }
        }
        catch
        {
            ConnectedDevicesStatus = "Error al desconectar el dispositivo.";
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 MB";
        var gb = bytes / (1024.0 * 1024.0 * 1024.0);
        return gb >= 1 ? $"{gb:0.00} GB" : $"{bytes / (1024.0 * 1024.0):0.0} MB";
    }

    private async Task LoadWatchStatsAsync()
    {
        if (!IsAuthenticated) return;
        var offlineBytes = DownloadedItems.Sum(d => d.FileSizeBytes);
        StatsOfflineText = FormatBytes(offlineBytes);
        if (_watchStatsFetchedAtUtc != default && DateTime.UtcNow - _watchStatsFetchedAtUtc < TimeSpan.FromMinutes(5))
        {
            return;
        }
        try
        {
            var (movies, episodes, favorites, hours) = await _api.GetWatchStatsAsync();
            StatsMoviesText = movies.ToString();
            StatsEpisodesText = episodes.ToString();
            StatsFavoritesText = favorites.ToString();
            WatchStatsSummary = $"{movies} películas vistas · {episodes} episodios vistos · {favorites} favoritos · {hours:0.0} h totales";
            _watchStatsFetchedAtUtc = DateTime.UtcNow;
        }
        catch
        {
            WatchStatsSummary = "No disponible en este momento.";
        }
    }

    [RelayCommand]
    public void ClearImageCache()
    {
        ImageCacheService.ClearCache();
        Controls.CachedImage.ClearMemoryCache();
        CacheSummaryText = ImageCacheService.GetCacheSummary();
        StatusMessage = "Caché de imágenes vaciada.";
    }

    [RelayCommand]
    public void SelectSettingsSection(string? section)
    {
        if (!string.IsNullOrWhiteSpace(section))
        {
            SettingsSection = section;
        }
    }

    partial void OnPauseOnVideoClickChanged(bool value)
    {
        if (Session.PauseOnVideoClick != value)
        {
            Session.PauseOnVideoClick = value;
            _sessionStore.Save(Session);
        }
    }

    [RelayCommand]
    public void SaveSettings()
    {
        Session.MaxStreamingBitrateMbps = SelectedQualityMbps;
        Session.AutoPlayNext = AutoPlayNext;
        Session.AutoSkipIntro = AutoSkipIntro;
        Session.PauseOnVideoClick = PauseOnVideoClick;
        Session.PreferredAudioLang = string.IsNullOrWhiteSpace(PreferredAudioLangInput)
            ? null
            : PreferredAudioLangInput.Trim().ToLowerInvariant();
        Session.PreferredSubLang = string.IsNullOrWhiteSpace(PreferredSubLangInput)
            ? null
            : PreferredSubLangInput.Trim().ToLowerInvariant();
        Session.GitHubRepo = string.IsNullOrWhiteSpace(GitHubRepoInput)
            ? null
            : UpdateService.NormalizeRepo(GitHubRepoInput);
        _sessionStore.Save(Session);
        RefreshMpvStatus();
        StatusMessage = "Ajustes guardados.";
    }

    private void ClearUserCollections()
    {
        Libraries.Clear();
        ResumeItems.Clear();
        RecentlyPlayedItems.Clear();
        FavoritesItems.Clear();
        CollectionsItems.Clear();
        PlaylistsItems.Clear();
        LatestShelves.Clear();
        LibraryItems.Clear();
        _allLoadedLibraryItems.Clear();
        LibraryGenres.ReplaceAll(["Todos"]);
        LibraryYears.ReplaceAll(["Todos"]);
        SearchResults.Clear();
        DetailSeasons.Clear();
        DetailEpisodes.Clear();
        DetailCollectionItems.Clear();
        SimilarItems.Clear();
        DetailItem = null;
        HasResumeItems = false;
        HasRecentlyPlayedItems = false;
        HasSimilarItems = false;
        HasDetailCollectionItems = false;
        _watchStatsFetchedAtUtc = default;
    }

    private static string GetHomeShelfTitle(string key) => key switch
    {
        HomeShelfConfig.ContinueWatchingKey => "Continuar viendo",
        HomeShelfConfig.LatestKey => "Añadido recientemente por biblioteca",
        HomeShelfConfig.RecentlyPlayedKey => "Visto recientemente",
        _ => key
    };

    private void NormalizeHomeShelfState()
    {
        var order = Session.HomeShelfOrder
            .Where(k => HomeShelfConfig.DefaultOrder.Contains(k))
            .Distinct()
            .ToList();
        foreach (var k in HomeShelfConfig.DefaultOrder)
        {
            if (!order.Contains(k)) order.Add(k);
        }
        Session.HomeShelfOrder = order;
    }

    public void RefreshHomeShelfConfigs()
    {
        NormalizeHomeShelfState();
        var hidden = new HashSet<string>(Session.HiddenHomeShelves, StringComparer.OrdinalIgnoreCase);
        var list = Session.HomeShelfOrder.Select(k => new HomeShelfConfig
        {
            Key = k,
            Title = GetHomeShelfTitle(k),
            IsVisible = !hidden.Contains(k)
        }).ToList();
        HomeShelfConfigs.ReplaceAll(list);

        ContinueWatchingRow = Session.HomeShelfOrder.IndexOf(HomeShelfConfig.ContinueWatchingKey);
        LatestShelvesRow = Session.HomeShelfOrder.IndexOf(HomeShelfConfig.LatestKey);
        RecentlyPlayedRow = Session.HomeShelfOrder.IndexOf(HomeShelfConfig.RecentlyPlayedKey);
        ShowContinueWatchingShelf = !hidden.Contains(HomeShelfConfig.ContinueWatchingKey);
        ShowLatestShelves = !hidden.Contains(HomeShelfConfig.LatestKey);
        ShowRecentlyPlayedShelf = !hidden.Contains(HomeShelfConfig.RecentlyPlayedKey);
    }

    [RelayCommand]
    public void MoveHomeShelfUp(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        NormalizeHomeShelfState();
        var idx = Session.HomeShelfOrder.IndexOf(key);
        if (idx <= 0) return;
        (Session.HomeShelfOrder[idx - 1], Session.HomeShelfOrder[idx]) = (Session.HomeShelfOrder[idx], Session.HomeShelfOrder[idx - 1]);
        _sessionStore.Save(Session);
        RefreshHomeShelfConfigs();
    }

    [RelayCommand]
    public void MoveHomeShelfDown(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        NormalizeHomeShelfState();
        var idx = Session.HomeShelfOrder.IndexOf(key);
        if (idx < 0 || idx >= Session.HomeShelfOrder.Count - 1) return;
        (Session.HomeShelfOrder[idx + 1], Session.HomeShelfOrder[idx]) = (Session.HomeShelfOrder[idx], Session.HomeShelfOrder[idx + 1]);
        _sessionStore.Save(Session);
        RefreshHomeShelfConfigs();
    }

    [RelayCommand]
    public void ToggleHomeShelf(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        var existing = Session.HiddenHomeShelves.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            Session.HiddenHomeShelves.Remove(existing);
        else
            Session.HiddenHomeShelves.Add(key);
        _sessionStore.Save(Session);
        RefreshHomeShelfConfigs();
    }

    public void RefreshSavedSmartViews()
    {
        SavedSmartViews.ReplaceAll(Session.SavedSmartViews.ToList());
        HasSavedSmartViews = SavedSmartViews.Count > 0;
    }

    [RelayCommand]
    public void SaveCurrentSmartView()
    {
        if (SelectedLibrary is null) return;
        var parts = new List<string> { SelectedLibrary.Name };
        if (SelectedResolution != "Todas") parts.Add(SelectedResolution);
        if (SelectedGenre != "Todos") parts.Add(SelectedGenre);
        if (SelectedYear != "Todos") parts.Add(SelectedYear);
        if (SelectedFilter == "IsUnplayed") parts.Add("Sin ver");
        else if (SelectedFilter == "IsResumable") parts.Add("Empezados");
        else if (SelectedFilter == "IsFavorite") parts.Add("Favoritos");

        var name = string.Join(" · ", parts);
        if (Session.SavedSmartViews.Any(v =>
                v.LibraryId == SelectedLibrary.Id &&
                v.Filter == SelectedFilter &&
                v.Genre == SelectedGenre &&
                v.Year == SelectedYear &&
                v.Resolution == SelectedResolution &&
                v.Sort == SelectedSort))
        {
            StatusMessage = "Esta vista ya está guardada.";
            return;
        }

        Session.SavedSmartViews.Add(new SavedSmartView
        {
            Name = name,
            LibraryId = SelectedLibrary.Id,
            LibraryName = SelectedLibrary.Name,
            Filter = SelectedFilter,
            Genre = SelectedGenre,
            Year = SelectedYear,
            Resolution = SelectedResolution,
            Sort = SelectedSort
        });
        _sessionStore.Save(Session);
        RefreshSavedSmartViews();
        StatusMessage = $"Vista guardada: {name}";
    }

    [RelayCommand]
    public async Task ApplySmartViewAsync(SavedSmartView? view)
    {
        if (view is null) return;
        var lib = Libraries.FirstOrDefault(l => l.Id == view.LibraryId);
        if (lib is null)
        {
            ErrorMessage = "La biblioteca de esta vista ya no existe.";
            return;
        }

        SelectedLibrary = lib;
        SelectedLibraryId = lib.Id;
        SelectedFilter = string.IsNullOrWhiteSpace(view.Filter) ? "All" : view.Filter;
        SelectedGenre = string.IsNullOrWhiteSpace(view.Genre) ? "Todos" : view.Genre;
        SelectedYear = string.IsNullOrWhiteSpace(view.Year) ? "Todos" : view.Year;
        SelectedResolution = string.IsNullOrWhiteSpace(view.Resolution) ? "Todas" : view.Resolution;
        SelectedSort = string.IsNullOrWhiteSpace(view.Sort) ? "SortName" : view.Sort;
        SelectedLetter = string.Empty;
        NavigateTo("Library");
        await ReloadLibraryItemsAsync();
    }

    [RelayCommand]
    public void DeleteSmartView(SavedSmartView? view)
    {
        if (view is null) return;
        Session.SavedSmartViews.RemoveAll(v => v.Id == view.Id);
        _sessionStore.Save(Session);
        RefreshSavedSmartViews();
    }

    [RelayCommand]
    public async Task PlayTrailerAsync(BaseItemDto? item)
    {
        if (item is null || !IsAuthenticated) return;
        try
        {
            if ((item.LocalTrailerCount ?? 0) > 0)
            {
                var locals = await _api.GetLocalTrailersAsync(item.Id);
                var trailer = locals.FirstOrDefault();
                if (trailer is not null)
                {
                    PlayItemRequested?.Invoke(trailer, 0);
                    return;
                }
            }

            var remoteUrl = item.RemoteTrailers.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Url))?.Url;
            if (!string.IsNullOrWhiteSpace(remoteUrl) &&
                (remoteUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                 remoteUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(remoteUrl)
                {
                    UseShellExecute = true
                });
                return;
            }

            ErrorMessage = "No hay tráiler disponible para este título.";
        }
        catch (Exception ex)
        {
            AppLogger.Error("Error playing trailer", ex);
            ErrorMessage = "No se pudo abrir el tráiler.";
        }
    }

    [RelayCommand]
    public void SignOut()
    {
        _sessionStore.ClearAuth(Session);
        ClearUserCollections();
        IsOfflineMode = false;
        IsAuthenticated = false;
        CurrentPage = "Home";
    }

    public void RefreshLocalDownloads()
    {
        try
        {
            var items = _downloadService.LoadAll();
            DownloadedItems.ReplaceAll(items);
            HasLocalDownloads = DownloadedItems.Count > 0;
        }
        catch
        {
            HasLocalDownloads = DownloadedItems.Count > 0;
        }
    }

    [RelayCommand]
    public void EnterOfflineMode()
    {
        RefreshLocalDownloads();
        if (!HasLocalDownloads)
        {
            ErrorMessage = "No hay descargas locales disponibles para ver sin conexión.";
            return;
        }

        IsOfflineMode = true;
        IsAuthenticated = true;
        ErrorMessage = string.Empty;
        StatusMessage = "Modo sin conexión activado · Mostrando descargas locales.";
        CurrentPage = "Downloads";
    }

    [RelayCommand]
    public async Task RetryConnectionAsync()
    {
        IsOfflineMode = false;
        ErrorMessage = string.Empty;
        await LoadHomeAsync();
    }

    [RelayCommand]
    public async Task OpenMarathonPanelAsync()
    {
        ShowMarathonPanel = true;
        await BuildMarathonPlanAsync(MarathonMinutes.ToString());
    }

    [RelayCommand]
    public void CloseMarathonPanel() => ShowMarathonPanel = false;

    [RelayCommand]
    public async Task BuildMarathonPlanAsync(string? minutesStr)
    {
        if (int.TryParse(minutesStr, out var parsed) && parsed >= 20)
        {
            MarathonMinutes = parsed;
        }

        var maxTicks = TimeSpan.FromMinutes(MarathonMinutes).Ticks;
        var candidates = new List<BaseItemDto>();
        candidates.AddRange(ResumeItems.Where(i => !i.IsPlayed && i.RunTimeTicks > 0));
        candidates.AddRange(LatestShelves.SelectMany(s => s.Items).Where(i => !i.IsPlayed && i.RunTimeTicks > 0));

        if (IsAuthenticated && candidates.Count < 6)
        {
            try
            {
                var libIds = Libraries.Select(l => l.Id).Take(3).ToList();
                foreach (var libId in libIds)
                {
                    var page = await _api.GetLibraryItemsPageAsync(libId, sortBy: "Random", sortOrder: "Ascending", filter: "IsUnplayed", limit: 24);
                    candidates.AddRange(page.Items.Where(i => i.RunTimeTicks > 0));
                }
            }
            catch
            {
                // Keep local candidates
            }
        }

        var unique = candidates
            .GroupBy(i => i.Id)
            .Select(g => g.First())
            .Where(i => (i.RunTimeTicks ?? 0) > 0 && (i.RunTimeTicks ?? 0) <= maxTicks)
            .ToList();

        var plan = new List<BaseItemDto>();
        long totalTicks = 0;

        // Prefer either one movie close to the time budget, or a greedy sequence of episodes
        var bestMovie = unique
            .Where(i => i.IsMovie)
            .OrderByDescending(i => i.RunTimeTicks ?? 0)
            .FirstOrDefault();

        var episodes = unique
            .Where(i => i.IsEpisode)
            .OrderByDescending(i => i.HasProgress)
            .ThenBy(i => i.RunTimeTicks ?? 0)
            .ToList();

        if (bestMovie is not null && (MarathonMinutes >= 85 || episodes.Count == 0))
        {
            plan.Add(bestMovie);
            totalTicks = bestMovie.RunTimeTicks ?? 0;
        }
        else
        {
            foreach (var ep in episodes)
            {
                var t = ep.RunTimeTicks ?? 0;
                if (totalTicks + t <= maxTicks)
                {
                    plan.Add(ep);
                    totalTicks += t;
                }
                if (plan.Count >= 6) break;
            }

            if (plan.Count == 0 && bestMovie is not null)
            {
                plan.Add(bestMovie);
                totalTicks = bestMovie.RunTimeTicks ?? 0;
            }
        }

        MarathonPlan.ReplaceAll(plan);
        if (plan.Count == 0)
        {
            MarathonSummary = $"No encontré títulos sin ver que encajen en {MarathonMinutes} min.";
        }
        else
        {
            var totalMin = (int)Math.Round(TimeSpan.FromTicks(totalTicks).TotalMinutes);
            MarathonSummary = plan.Count == 1
                ? $"1 título recomendado · ~{totalMin} min (de {MarathonMinutes} min)"
                : $"{plan.Count} episodios encadenados · ~{totalMin} min (de {MarathonMinutes} min)";
        }
    }

    [RelayCommand]
    public void StartMarathonPlan()
    {
        if (MarathonPlan.Count == 0) return;
        PlaybackQueue.Clear();
        foreach (var item in MarathonPlan.Skip(1))
        {
            PlaybackQueue.Add(item);
        }
        HasQueueItems = PlaybackQueue.Count > 0;
        QueueButtonLabel = HasQueueItems ? $"≡ Cola ({PlaybackQueue.Count})" : "≡ Cola";
        var first = MarathonPlan[0];
        ShowMarathonPanel = false;
        PlayItemRequested?.Invoke(first, 0);
    }
}
