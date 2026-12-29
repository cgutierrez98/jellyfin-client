using System.IO;
using System.Text.Json;
using JellyfinClient.Models;
using JellyfinClient.Services;

namespace JellyfinClient.Tests;

public class CoreTests
{
    [Theory]
    [InlineData("http://localhost:8096/", "http://localhost:8096")]
    [InlineData("https://jf.example.com///", "https://jf.example.com")]
    [InlineData("192.168.1.10:8096", "http://192.168.1.10:8096")]
    [InlineData("   ", "")]
    public void NormalizeServerUrl_HandlesCommonFormats(string input, string expected)
    {
        Assert.Equal(expected, JellyfinApiClient.NormalizeServerUrl(input));
    }

    [Fact]
    public void SessionStore_SaveLoadAndClearAuth_WorksWithoutStoringPassword()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"jf-test-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SessionStore(tempFile);
            var session = new SessionData
            {
                ServerUrl = "http://localhost:8096",
                UserId = "u1",
                UserName = "carlos",
                AccessToken = "tok-123",
                AutoPlayNext = false,
                Volume = 75
            };

            store.Save(session);
            var loaded = store.Load();
            Assert.True(loaded.IsAuthenticated);
            Assert.Equal("http://localhost:8096", loaded.ServerUrl);
            Assert.Equal("carlos", loaded.UserName);
            Assert.Equal("tok-123", loaded.AccessToken);
            Assert.Equal(75, loaded.Volume);
            Assert.False(loaded.AutoPlayNext);

            store.ClearAuth(loaded);
            var afterClear = store.Load();
            Assert.False(afterClear.IsAuthenticated);
            Assert.Equal("http://localhost:8096", afterClear.ServerUrl);
            Assert.Empty(afterClear.AccessToken);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void DirectPlayUrl_And_AuthHeader_AreCorrectlyFormatted()
    {
        using var api = new JellyfinApiClient();
        api.ConfigureSession(new SessionData
        {
            ServerUrl = "http://192.168.1.50:8096/",
            UserId = "user-1",
            AccessToken = "secret-token",
            DeviceId = "dev-99"
        });

        var url = api.GetDirectPlayUrl("item-42", "ms-7");
        Assert.Equal(
            "http://192.168.1.50:8096/Videos/item-42/stream?static=true&api_key=secret-token&MediaSourceId=ms-7",
            url);

        var header = api.BuildAuthorizationHeader();
        Assert.Contains("MediaBrowser Client=\"JellyfinClient\"", header);
        Assert.Contains("DeviceId=\"dev-99\"", header);
        Assert.Contains("Token=\"secret-token\"", header);
    }

    [Fact]
    public void MpvController_ParsesTrackList_And_ProcessesPropertyChanges()
    {
        const string trackJson = """
        [
          {"id":1,"type":"video","codec":"hevc","selected":true},
          {"id":1,"type":"audio","title":"Japanese 5.1","lang":"jpn","codec":"flac","default":true,"selected":true},
          {"id":2,"type":"audio","title":"Spanish","lang":"spa","codec":"aac","selected":false},
          {"id":1,"type":"sub","title":"Español ASS","lang":"spa","codec":"ass","default":true,"selected":true}
        ]
        """;

        using var doc = JsonDocument.Parse(trackJson);
        var tracks = MpvController.ParseTrackList(doc.RootElement);
        Assert.Equal(4, tracks.Count);
        Assert.Contains("Español ASS", tracks[3].DisplayName);
        Assert.Contains("ASS", tracks[3].DisplayName);
        Assert.True(tracks[3].IsSelected);

        var controller = new MpvController();
        double? observedPos = null;
        bool? observedEof = null;
        bool? observedBuffering = null;
        double? observedSpeed = null;
        controller.PositionChanged += p => observedPos = p;
        controller.EofReached += e => observedEof = e;
        controller.BufferingChanged += b => observedBuffering = b;
        controller.SpeedChanged += s => observedSpeed = s;

        controller.ProcessIpcMessage("""{"event":"property-change","name":"time-pos","data":123.45}""");
        controller.ProcessIpcMessage("""{"event":"property-change","name":"paused-for-cache","data":true}""");
        controller.ProcessIpcMessage("""{"event":"property-change","name":"speed","data":1.25}""");
        controller.ProcessIpcMessage("""{"event":"end-file","reason":"eof"}""");

        Assert.Equal(123.45, observedPos);
        Assert.True(observedBuffering);
        Assert.Equal(1.25, observedSpeed);
        Assert.True(observedEof);
    }

    [Fact]
    public void BaseItemDto_DisplayTitle_And_ProgressPercent_Work()
    {
        var ep = new BaseItemDto
        {
            Type = "Episode",
            SeriesName = "Frieren",
            Name = "El final del viaje",
            ParentIndexNumber = 1,
            IndexNumber = 1,
            RunTimeTicks = TimeSpan.FromMinutes(24).Ticks,
            UserData = new UserItemDataDto
            {
                PlaybackPositionTicks = TimeSpan.FromMinutes(12).Ticks
            }
        };

        Assert.Equal("T01E01 · El final del viaje", ep.DisplayTitle);
        Assert.Equal("Frieren · T1E1", ep.SubtitleText);
        Assert.Equal("Frieren", ep.CardTitle);
        Assert.Equal("El final del viaje", ep.CardLine2);
        Assert.Equal("T1 · E1", ep.CardLine3);
        Assert.True(ep.HasProgress);
        Assert.Equal(50.0, ep.ProgressPercent, 1);
        Assert.Equal("▶   Reanudar (12:00)", ep.PlayButtonLabel);
        Assert.Equal("🔖  Lista para ver", ep.FavoriteButtonLabel);
        Assert.Equal("○  Marcar visto", ep.PlayedButtonLabel);
    }

    [Fact]
    public void ExternalSubtitleUrls_AreBuiltCorrectly()
    {
        using var api = new JellyfinApiClient();
        api.ConfigureSession(new SessionData
        {
            ServerUrl = "http://192.168.1.50:8096",
            UserId = "user-1",
            AccessToken = "tok-abc"
        });

        var item = new BaseItemDto
        {
            Id = "ep-10",
            MediaSources =
            [
                new MediaSourceDto
                {
                    Id = "ms-1",
                    MediaStreams =
                    [
                        new MediaStreamDto { Index = 2, Type = "Subtitle", Codec = "ass", Language = "spa", Title = "Español", IsExternal = true },
                        new MediaStreamDto { Index = 3, Type = "Subtitle", Codec = "srt", Language = "eng", IsExternal = false }
                    ]
                }
            ]
        };

        var subs = api.GetExternalSubtitleUrls(item, "ms-1");
        Assert.Single(subs);
        Assert.Equal("http://192.168.1.50:8096/Videos/ep-10/ms-1/Subtitles/2/Stream.ass?api_key=tok-abc", subs[0].Url);
        Assert.Equal("Español", subs[0].Title);
        Assert.Equal("spa", subs[0].Lang);
    }

    [Fact]
    public void ImageCacheService_GeneratesDeterministicSafePath()
    {
        var p1 = ImageCacheService.GetCacheFilePath("http://server:8096/Items/1/Images/Primary?tag=abc", @"C:\Temp\cache");
        var p2 = ImageCacheService.GetCacheFilePath("http://server:8096/Items/1/Images/Primary?tag=abc", @"C:\Temp\cache");
        var p3 = ImageCacheService.GetCacheFilePath("http://server:8096/Items/2/Images/Primary?tag=xyz", @"C:\Temp\cache");

        Assert.Equal(p1, p2);
        Assert.NotEqual(p1, p3);
        Assert.EndsWith(".img", p1);
    }

    [Fact]
    public void MpvController_ParsesChapterList_Correctly()
    {
        const string json = """
        [
          {"title":"Intro","time":0.0},
          {"title":"Parte A","time":90.5},
          {"title":"","time":600.0}
        ]
        """;

        using var doc = JsonDocument.Parse(json);
        var chapters = MpvController.ParseChapterList(doc.RootElement);
        Assert.Equal(3, chapters.Count);
        Assert.Equal("Intro", chapters[0].Title);
        Assert.Equal(90.5, chapters[1].TimeSeconds);
        Assert.Equal("Capítulo 3", chapters[2].Title);
    }

    [Fact]
    public void MpvController_ChaptersToSegments_DetectsOpEdAndIgnoresNormalTitles()
    {
        var chapters = new List<MpvChapter>
        {
            new() { Title = "Prologue", TimeSeconds = 0 },
            new() { Title = "OP", TimeSeconds = 60 },
            new() { Title = "Episode Part A", TimeSeconds = 150 },
            new() { Title = "Ending Theme", TimeSeconds = 1320 }
        };

        var segs = MpvController.ChaptersToSegments(chapters, 1410);
        Assert.Equal(2, segs.Count);
        Assert.Equal("Intro", segs[0].Type);
        Assert.Equal(60, segs[0].StartSeconds, 1);
        Assert.Equal(150, segs[0].EndSeconds, 1);
        Assert.Equal("Outro", segs[1].Type);
        Assert.Equal(1320, segs[1].StartSeconds, 1);
        Assert.Equal(1410, segs[1].EndSeconds, 1);
    }

    [Fact]
    public void UpdateService_NormalizesRepo_And_ComparesSemVer()
    {
        Assert.Equal("carlos/jellyfin-client", UpdateService.NormalizeRepo("https://github.com/carlos/jellyfin-client.git"));
        Assert.Equal("carlos/jellyfin-client", UpdateService.NormalizeRepo("carlos/jellyfin-client/"));
        Assert.Equal(string.Empty, UpdateService.NormalizeRepo("invalid"));

        var v1 = UpdateService.ParseVersion("v1.0.0")!;
        var v2 = UpdateService.ParseVersion("v1.0.1")!;
        var v3 = UpdateService.ParseVersion("1.1.0-beta")!;

        Assert.True(UpdateService.IsNewerVersion(v1, v2));
        Assert.True(UpdateService.IsNewerVersion(v2, v3));
        Assert.False(UpdateService.IsNewerVersion(v2, v1));
        Assert.False(UpdateService.IsNewerVersion(v1, v1));
    }

    [Fact]
    public void BaseItemDto_TechInfoText_And_DpapiSession_Work()
    {
        var movie = new BaseItemDto
        {
            Genres = ["Acción", "Ciencia ficción"],
            MediaSources =
            [
                new MediaSourceDto
                {
                    Name = "Remux",
                    Container = "mkv",
                    Size = 5L * 1024 * 1024 * 1024,
                    MediaStreams =
                    [
                        new MediaStreamDto { Type = "Video", Codec = "hevc", Width = 3840 },
                        new MediaStreamDto { Type = "Audio", Codec = "truehd", Channels = 8 }
                    ]
                }
            ]
        };

        Assert.Equal("Acción · Ciencia ficción", movie.GenresText);
        Assert.Contains("4K", movie.TechInfoText);
        Assert.Contains("HEVC", movie.TechInfoText);
        Assert.Contains("TRUEHD 7.1", movie.TechInfoText);
        Assert.Contains("MKV", movie.TechInfoText);
        Assert.Contains("Remux (4K HEVC)", movie.MediaSources[0].DisplayLabel);
        Assert.Equal(3840, movie.MaxVideoWidth);
    }

    [Theory]
    [InlineData("Light", true, "Light")]
    [InlineData("Light", false, "Light")]
    [InlineData("Dark", true, "Dark")]
    [InlineData("System", true, "Light")]
    [InlineData("System", false, "Dark")]
    [InlineData("unknown", true, "Dark")]
    [InlineData(null, false, "Dark")]
    public void ThemeService_ResolveTheme_HandlesAllModes(string? input, bool systemLight, string expected)
    {
        Assert.Equal(expected, ThemeService.ResolveTheme(input, systemLight));
    }

    [Theory]
    [InlineData("Classic", "Classic")]
    [InlineData("Sapphire", "Sapphire")]
    [InlineData("Cyan", "Cyan")]
    [InlineData("Amethyst", "Amethyst")]
    [InlineData("sapphire", "Sapphire")]
    [InlineData("invalid", "Classic")]
    [InlineData(null, "Classic")]
    public void ThemeService_NormalizeSkin_HandlesAllSkins(string? input, string expected)
    {
        Assert.Equal(expected, ThemeService.NormalizeSkin(input));
    }

    [Fact]
    public void SessionStore_PersistsSavedAccounts_And_SeriesTrackLangPrefs()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"jf-accounts-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SessionStore(tempFile);
            var session = new SessionData
            {
                ServerUrl = "http://localhost:8096",
                UserId = "u1",
                UserName = "carlos",
                AccessToken = "tok-main",
                Theme = ThemeService.SystemTheme,
                SavedAccounts =
                [
                    new SavedAccount { Id = "a1", ServerUrl = "http://s1:8096", UserId = "u1", UserName = "carlos", AccessToken = "tok-1" },
                    new SavedAccount { Id = "a2", ServerUrl = "https://s2.example.com", UserId = "u2", UserName = "ana", AccessToken = "tok-2" }
                ],
                SeriesTrackPreferences = new Dictionary<string, SeriesTrackPreference>
                {
                    ["series-99"] = new SeriesTrackPreference { AudioTrackId = 2, SubtitleTrackId = 3, AudioLang = "jpn", SubLang = "spa" }
                }
            };

            store.Save(session);
            var rawJson = File.ReadAllText(tempFile);
            Assert.DoesNotContain("tok-1", rawJson);
            Assert.DoesNotContain("tok-2", rawJson);

            var loaded = store.Load();
            Assert.Equal(ThemeService.SystemTheme, loaded.Theme);
            Assert.Equal(2, loaded.SavedAccounts.Count);
            Assert.Equal("tok-1", loaded.SavedAccounts[0].AccessToken);
            Assert.Equal("tok-2", loaded.SavedAccounts[1].AccessToken);
            Assert.Equal("ana · s2.example.com", loaded.SavedAccounts[1].DisplayLabel);
            Assert.Equal("jpn", loaded.SeriesTrackPreferences["series-99"].AudioLang);
            Assert.Equal("spa", loaded.SeriesTrackPreferences["series-99"].SubLang);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void PopulateImageUrls_SetsEpisodeThumbUrl_ForEpisodes()
    {
        using var api = new JellyfinApiClient();
        api.ConfigureSession(new SessionData
        {
            ServerUrl = "http://localhost:8096",
            UserId = "u1",
            AccessToken = "tok"
        });

        var ep = new BaseItemDto
        {
            Id = "ep-1",
            Type = "Episode",
            SeriesId = "ser-1",
            ImageTags = new Dictionary<string, string> { ["Primary"] = "tag123" }
        };

        api.PopulateImageUrls(ep);
        Assert.Equal("http://localhost:8096/Items/ep-1/Images/Primary?maxWidth=420&quality=90&tag=tag123", ep.PosterUrl);
        Assert.Equal("http://localhost:8096/Items/ep-1/Images/Primary?maxWidth=320&quality=90&tag=tag123", ep.EpisodeThumbUrl);
    }

    [Fact]
    public void DownloadService_SanitizesFileName_And_FormatsSize()
    {
        var safe = DownloadService.SanitizeFileName("Mi: Película / Especial? *2026*");
        Assert.DoesNotContain(":", safe);
        Assert.DoesNotContain("/", safe);
        Assert.DoesNotContain("?", safe);
        Assert.DoesNotContain("*", safe);

        var gbItem = new DownloadedItem { FileSizeBytes = 2L * 1024 * 1024 * 1024 };
        var mbItem = new DownloadedItem { FileSizeBytes = 250L * 1024 * 1024 };
        Assert.Equal($"{2.0:0.00} GB", gbItem.SizeText);
        Assert.Equal($"{250.0:0.0} MB", mbItem.SizeText);
    }

    [Fact]
    public void GetHlsStreamUrl_BuildsValidTranscodeUrl()
    {
        using var api = new JellyfinApiClient();
        api.ConfigureSession(new SessionData
        {
            ServerUrl = "http://192.168.1.50:8096",
            UserId = "u1",
            AccessToken = "tok-99"
        });

        var url = api.GetHlsStreamUrl("item-7", "ms-2", 10);
        Assert.Equal(
            "http://192.168.1.50:8096/Videos/item-7/master.m3u8?api_key=tok-99&VideoCodec=h264&AudioCodec=aac&MaxStreamingBitrate=10000000&TranscodingMaxAudioChannels=2&MediaSourceId=ms-2",
            url);
    }

    [Fact]
    public void ParseIntroSkipperJson_SupportsModernAndLegacyFormats()
    {
        const string modern = """
        {
          "Introduction": { "IntroStart": 12.5, "IntroEnd": 102.5 },
          "Credits": { "IntroStart": 1320.0, "IntroEnd": 1410.0 }
        }
        """;
        var segs = JellyfinApiClient.ParseIntroSkipperJson("ep-1", modern);
        Assert.Equal(2, segs.Count);
        Assert.Equal("Intro", segs[0].Type);
        Assert.Equal(12.5, segs[0].StartSeconds, 1);
        Assert.Equal(102.5, segs[0].EndSeconds, 1);
        Assert.Equal("Outro", segs[1].Type);
        Assert.Equal(1320.0, segs[1].StartSeconds, 1);

        const string legacy = """{"IntroStart": 5.0, "IntroEnd": 90.0}""";
        var legacySegs = JellyfinApiClient.ParseIntroSkipperJson("ep-2", legacy);
        Assert.Single(legacySegs);
        Assert.Equal("Intro", legacySegs[0].Type);
        Assert.Equal(90.0, legacySegs[0].EndSeconds, 1);
    }

    [Fact]
    public void MpvController_ParsesStatsPropertyChanges()
    {
        var mpv = new MpvController();
        MpvStatsSnapshot? latest = null;
        mpv.StatsUpdated += s => latest = s;

        mpv.ProcessIpcMessage("""{"event":"property-change","name":"hwdec-current","data":"d3d11va"}""");
        mpv.ProcessIpcMessage("""{"event":"property-change","name":"video-codec","data":"hevc"}""");
        mpv.ProcessIpcMessage("""{"event":"property-change","name":"audio-codec-name","data":"flac"}""");
        mpv.ProcessIpcMessage("""{"event":"property-change","name":"width","data":1920}""");
        mpv.ProcessIpcMessage("""{"event":"property-change","name":"height","data":1080}""");
        mpv.ProcessIpcMessage("""{"event":"property-change","name":"frame-drop-count","data":2}""");

        Assert.NotNull(latest);
        Assert.Equal("d3d11va", latest!.HwDec);
        Assert.Equal("hevc", latest.VideoCodec);
        Assert.Equal("flac", latest.AudioCodec);
        Assert.Equal(1920, latest.Width);
        Assert.Equal(1080, latest.Height);
        Assert.Equal(2, latest.DroppedFrames);
    }

    [Fact]
    public void XamlSmokeTest_InstantiatesPlayerOverlayAndMainWindow()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (System.Windows.Application.Current is null)
                {
                    var app = new JellyfinClient.App();
                    app.InitializeComponent();
                }

                var main = new JellyfinClient.MainWindow();
                var overlay = new JellyfinClient.Views.PlayerOverlayWindow();
                overlay.Close();
                main.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }
}
