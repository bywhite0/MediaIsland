
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Extensions.Registry;
using ClassIsland.Core.Controls.Ruleset;
using ClassIsland.Core.Models.Ruleset;
using ClassIsland.Core.Models.Automation;
using ClassIsland.Shared.Helpers;
using ClassIsland.Shared;
using MediaIsland.Components;
using MediaIsland.Models;
using MediaIsland.Services;
using MediaIsland.Services.EasterEggs;
using MediaIsland.Services.Lyrics;
using MediaIsland.Services.Lyrics.Storage;
using MediaIsland.Services.Lyrics.Models;
using MediaIsland.Services.Lyrics.Native;
using MediaIsland.Services.Lyrics.Parsers;
using MediaIsland.Services.Lyrics.Providers;
using MediaIsland.Services.Media;
using MediaIsland.Services.Media.Actions;
using MediaIsland.Services.Media.Playback;
using MediaIsland.Services.Media.Platform;
using MediaIsland.Services.Media.SourceDisplay;
using MediaIsland.Services.MediaLink;
using MediaIsland.SettingsPages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaIsland
{
    [PluginEntrance]
    public class Plugin : PluginBase
    {
        public PluginSettings Settings { get; set; } = new();
        public static Plugin? Instance { get; private set; }
        public static string? globalConfigFolder;
        public override void Initialize(HostBuilderContext context, IServiceCollection services)
        {
            Instance = this;
            PluginStartupLog.WriteBanner();
            // 最先注册：托管服务按注册顺序启动，标志因此排在本插件其它运行日志之前。
            var startupLog = new PluginStartupLog(Info.Manifest.Version);
            services.AddHostedService(provider =>
            {
                startupLog.Logger = provider.GetService<ILogger<PluginStartupLog>>();
                return startupLog;
            });
            services.AddSingleton<NoOpMediaSourceInfoProvider>();
            RegisterPlatformProviders(services, startupLog);
            services.AddSingleton<IMediaPlatformProvider, NoOpMediaPlatformProvider>();
            services.AddSingleton<MediaPlatformProviderResolver>();
            services.AddSingleton<MediaService>();
            services.AddSingleton<IMediaService>(provider => provider.GetRequiredService<MediaService>());
            services.AddSingleton<SongPartService>();
            services.AddSingleton<MediaSourceDisplayService>();
            services.AddSingleton<IMediaSourceDisplayService>(provider => provider.GetRequiredService<MediaSourceDisplayService>());
            services.AddSingleton<TtmlNativeParser>();
            services.AddSingleton<ILyricsProvider, AmllTtmlLyricsProvider>();
            services.AddSingleton<ILyricsProvider, QqMusicLyricsProvider>();
            services.AddSingleton<ILyricsProvider, KugouLyricsProvider>();
            services.AddSingleton<ILyricsProvider, NeteaseLyricsProvider>();
            services.AddSingleton<ISPlayerNextLyricsClient, SPlayerNextLyricsClient>();
            services.AddSingleton<ILyricsPayloadParser, ManagedLyricsPayloadParser>();
            services.AddSingleton<ILyricsPayloadParser, TtmlLyricsPayloadParser>();
            // 落盘根目录懒创建：插件加载时不碰磁盘，首次写入歌词才建目录。
            services.AddSingleton<ILyricsStore>(provider => new LyricsFileStore(
                Path.Combine(PluginConfigFolder, "Lyrics"),
                provider.GetService<Microsoft.Extensions.Logging.ILogger<LyricsFileStore>>()));
            services.AddSingleton<LyricsSearchService>(provider => new LyricsSearchService(
                provider.GetServices<ILyricsProvider>(),
                provider.GetServices<ILyricsPayloadParser>(),
                () => (Instance ?? throw new InvalidOperationException("MediaIsland 插件尚未初始化。")).Settings.Lyrics,
                provider.GetService<Microsoft.Extensions.Logging.ILogger<LyricsSearchService>>(),
                provider.GetRequiredService<ISPlayerNextLyricsClient>(),
                provider.GetRequiredService<ILyricsStore>()));
            services.AddHostedService(provider => provider.GetRequiredService<MediaService>());
            services.AddSingleton<MediaRuleService>();
            services.AddHostedService(provider => provider.GetRequiredService<MediaRuleService>());

            // 播放控制：平台差异由 IMediaPlaybackControl 收敛，行动只发命令。
            services.AddSingleton<IMediaPlaybackControl, MediaPlaybackControl>();

            // 行动分组：宿主按名称复用已存在的组，先建好才能带上图标——
            // ProcessAddToGroup 遇到未建的组只会用名称新建，不给图标。
            const string mediaActionGroup = "MediaIsland 媒体控制";
            if (!IActionService.ActionMenuTree.Contains(mediaActionGroup))
            {
                IActionService.ActionMenuTree.Add(new ActionMenuTreeGroup(mediaActionGroup, "\uEBCB"));
            }
            services.AddAction<PlayMediaAction>();
            services.AddAction<PauseMediaAction>();
            services.AddAction<TogglePlayPauseAction>();
            services.AddAction<NextTrackAction>();
            services.AddAction<PreviousTrackAction>();

            // 注册媒体规则。宿主判定时调用处理器，宿主容器已就绪，服务因此惰性取一次。
            MediaRuleService? ruleServiceCache = null;
            MediaRuleService? Rules() => ruleServiceCache ??= IAppHost.Host?.Services.GetService<MediaRuleService>();

            services.AddRule("mediaisland.media.sessionAvailable", "媒体会话可用", "\uEBC9",
                settings => Rules()?.IsMediaSessionAvailable(settings) ?? false);
            services.AddRule("mediaisland.media.playing", "媒体正在播放", "\uEDB8",
                settings => Rules()?.IsMediaPlaying(settings) ?? false);
            services.AddRule("mediaisland.media.paused", "媒体已暂停", "\uEC90",
                settings => Rules()?.IsMediaPaused(settings) ?? false);
            services.AddRule("mediaisland.media.stopped", "媒体已停止", "\uF086",
                settings => Rules()?.IsMediaStopped(settings) ?? false);
            services.AddRule<StringMatchingSettings, RulesetStringMatchingSettingsControl>(
                "mediaisland.media.sourceApp", "媒体源是", "\uE066",
                settings => settings is StringMatchingSettings text && Rules() is { } rules
                    ? rules.MatchesSourceApp(text.Text, text.UseRegex)
                    : false);
            services.AddRule<StringMatchingSettings, RulesetStringMatchingSettingsControl>(
                "mediaisland.media.title", "曲目名是", "\uEBC7",
                settings => settings is StringMatchingSettings text && Rules() is { } rules
                    ? rules.MatchesTitle(text.Text, text.UseRegex)
                    : false);
            services.AddRule<StringMatchingSettings, RulesetStringMatchingSettingsControl>(
                "mediaisland.media.artist", "歌手是", "\uECE4",
                settings => settings is StringMatchingSettings text && Rules() is { } rules
                    ? rules.MatchesArtist(text.Text, text.UseRegex)
                    : false);

            services.AddMediaLink(
                () => (Instance ?? throw new InvalidOperationException("MediaIsland 插件尚未初始化。")).Settings);
            services.AddComponent<NowPlayingComponent, NowPlayingComponentSettings>();
            services.AddComponent<SimplyNowPlayingComponent, SimplyNowPlayingComponentSettings>();
            services.AddComponent<LyricsComponent, LyricsComponentSettings>();
            services.AddComponent<AudioEnergyComponent, AudioEnergyComponentSettings>();
            services.AddComponent<AudioSpectrumComponent, AudioSpectrumComponentSettings>();
            services.AddComponent<AudioWaveformComponent, AudioWaveformComponentSettings>();
            services.AddComponent<AudioLevelComponent, AudioLevelComponentSettings>();
            globalConfigFolder = PluginConfigFolder; 
            Settings = ConfigureFileHelper.LoadConfig<PluginSettings>(Path.Combine(PluginConfigFolder, "Settings.json"));
            Settings.Lyrics = LyricsSourceSettings.Normalize(Settings.Lyrics);
            Settings.PropertyChanged += (sender, args) =>
            {
                ConfigureFileHelper.SaveConfig<PluginSettings>(Path.Combine(PluginConfigFolder, "Settings.json"), Settings);
            };
            services.AddSettingsPageGroup(MediaIslandSettingsPage.GroupId, "\uEBCA", "MediaIsland");
            services.AddSettingsPage<MediaSettingsPage>();
            services.AddSettingsPage<LyricsSettingsPage>();
            services.AddSettingsPage<DisplaySettingsPage>();
            services.AddSettingsPage<MediaLinkShareSettingsPage>();
            services.AddSettingsPage<MediaLinkReceiveSettingsPage>();
#if !DEBUG
            if (Settings.IsTodayEatSentry)
            {
                SentrySdk.Init(o =>
                {
                    o.Dsn = "https://b86194d67d9ae75813f08deff24ce4f2@o4503936977666048.ingest.us.sentry.io/4509413290606592";
                    o.TracesSampleRate = 1.0;
                    o.Release = Info.Manifest.Version;
                    o.AutoSessionTracking = true;
                });
                // ClassIsland.Core.AppBase.Current.DispatcherUnhandledException += (_,e) => {
            //     if (e.Exception.StackTrace == null) SentrySdk.CaptureException(e.Exception);
            //     else if (e.Exception.StackTrace.Contains("MediaIsland")) SentrySdk.CaptureException(e.Exception);
            // };
            }
#endif
        }

        private static void RegisterPlatformProviders(IServiceCollection services, PluginStartupLog startupLog)
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            try
            {
                var assembly = LoadOptionalProviderAssembly("MediaIsland.Windows");
                var registrationType = assembly.GetType(
                    "MediaIsland.Services.Media.Platform.Windows.WindowsMediaPlatformProviderRegistration",
                    throwOnError: true);
                var registrationMethod = registrationType?.GetMethod(
                    "AddWindowsMediaPlatformProvider",
                    BindingFlags.Public | BindingFlags.Static);

                if (registrationMethod == null)
                {
                    startupLog.Defer(LogLevel.Error, "未找到 Windows 媒体提供程序的注册方法");
                    return;
                }

                registrationMethod.Invoke(null, new object[] { services });
                startupLog.Defer(LogLevel.Information, "已注册 Windows 媒体提供程序");
            }
            catch (Exception ex)
            {
                startupLog.Defer(LogLevel.Error, "注册 Windows 媒体提供程序失败", ex);
            }
        }

        private static Assembly LoadOptionalProviderAssembly(string assemblyName)
        {
            var pluginAssembly = typeof(Plugin).Assembly;
            var loadContext = AssemblyLoadContext.GetLoadContext(pluginAssembly);
            var pluginFolder = Path.GetDirectoryName(pluginAssembly.Location) ?? AppContext.BaseDirectory;
            var providerPath = Path.Combine(pluginFolder, $"{assemblyName}.dll");

            if (File.Exists(providerPath) && loadContext != null)
            {
                return loadContext.LoadFromAssemblyPath(providerPath);
            }

            return Assembly.Load(new AssemblyName(assemblyName));
        }

    }
}

