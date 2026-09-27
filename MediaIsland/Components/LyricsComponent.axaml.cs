using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using MediaIsland.Controls;
using MediaIsland.Helpers;
using MediaIsland.Models;
using MediaIsland.Services.Audio.Playback;
using MediaIsland.Services.EasterEggs;
using MediaIsland.Services.Lyrics;
using MediaIsland.Services.Lyrics.Models;
using MediaIsland.Services.Media;
using MediaIsland.Services.MediaLink;
using Microsoft.Extensions.Logging;
using RoutedEventArgs = Avalonia.Interactivity.RoutedEventArgs;

namespace MediaIsland.Components;

[ComponentInfo(
    "A681FD00-04F7-4E7B-9236-FAC85780D518",
    "实时歌词",
    "\uEBC9",
    "根据当前播放媒体搜索并显示同步歌词。"
)]
public partial class LyricsComponent : ComponentBase<LyricsComponentConfig>
{
    // AMLL 主歌词行：不透明度 0.3 秒、延迟 0.1 秒；背景人声行：0.5 秒 / 延迟 0.25 秒，目标约 0.4。
    // 逐字背景行在字形画刷上施加 0.4（而不是控件整体不透明度），使已完成单词保持约 0.4。
    private const double TransitionDurationMs = 300;
    private const double TransitionDelayMs = 100;
    private const double BackgroundTransitionDurationMs = 500;
    private const double BackgroundTransitionDelayMs = 250;
    private const double BackgroundActiveOpacity = 0.4;
    private static readonly TimeSpan LineRenderInterval = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan TransitionFrameInterval = TimeSpan.FromMilliseconds(16);

    private readonly IMediaService _mediaService;
    private readonly IEffectiveMediaSource? _effectiveSource;
    private readonly SongPartService? _songParts;
    // 媒体回调线程写、渲染路径读：内置歌割り表要按生效媒体的曲名与时长判定，标签路径要按艺人把关
    private volatile MediaInfo? _outlineMedia;
    // 渲染路径每帧取一次、UI 线程赋给各行；服务按引用缓存，同一媒体与同一份歌词总是同一实例，
    // 赋给渲染器时不会反复触发排版重建
    private volatile Func<LyricsLine, Func<TimeSpan, LyricsOutlineStyle?>?>? _lineOutlines;
    /// <summary>
    /// 本机输出延迟的来源。为 null 时按零延迟处理——没有播放层的场景下
    /// 媒体时钟本身就对齐可听内容，不需要补偿。
    /// </summary>
    private readonly IAudioOutputLatency? _outputLatency;
    private readonly LyricsSearchService _lyricsSearchService;
    private readonly ILogger<LyricsComponent> _logger;
    private readonly DispatcherTimer _lyricsTimer;
    private readonly DispatcherTimer _transitionTimer;
    private readonly LyricsPlaybackClock _clock = new();
    private readonly object _syncLock = new();
    private readonly List<ActiveLineVisual> _activeLineVisuals = [];
    private readonly LyricsSearchSkipTracker _lyricsSearchSkipTracker = new();

    private StackPanel _front = null!;
    private StackPanel _back = null!;
    private Canvas _exitLayer = null!;
    private TransitionState? _transition;
    private readonly List<(Control Control, double TargetOpacity)> _backgroundFadeTargets = [];
    private readonly List<LineMotion> _lineMotions = [];
    private bool _backgroundOnlyFade;
    private long _backgroundOnlyFadeStartedAt;
    private InterludeDotsPresenter? _interludeDots;
    private string _displayedStatusText = string.Empty;
    private double _displayedStatusOpacity = -1;
    private bool _isShowingInterlude;
    private bool _isShowingActiveLines;

    private LyricsDocument? _currentLyrics;
    private int[] _activeLineIndices = [];
    private string? _lastTitle;
    private string? _lastArtist;
    private string _lastStatusText = string.Empty;
    private bool _isCurrentTextStatus = true;
    private bool _isWordMode;
    private bool _isInterludeAnimationActive;
    private bool _isLoaded;
    private double _availableContentHeight;
    private PluginSettings? _pluginSettings;
    private CancellationTokenSource? _searchCts;
    private int _searchVersion;

    public LyricsComponent(
        IMediaService mediaService,
        LyricsSearchService lyricsSearchService,
        ILogger<LyricsComponent> logger,
        IEffectiveMediaSource? effectiveSource = null,
        IAudioOutputLatency? outputLatency = null,
        SongPartService? songParts = null)
    {
        InitializeComponent();
        _front = LyricsFrontLayer;
        _back = LyricsBackLayer;
        _exitLayer = LyricsExitLayer;
        _mediaService = mediaService;
        _lyricsSearchService = lyricsSearchService;
        _logger = logger;
        _effectiveSource = effectiveSource;
        _outputLatency = outputLatency;
        _songParts = songParts;
        _lyricsTimer = new DispatcherTimer
        {
            Interval = LineRenderInterval
        };
        _lyricsTimer.Tick += LyricsTimer_OnTick;
        _transitionTimer = new DispatcherTimer
        {
            Interval = TransitionFrameInterval
        };
        _transitionTimer.Tick += TransitionTimer_OnTick;
    }

    private async void LyricsComponent_OnLoaded(object? sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        SubscribeMediaSource();
        if (_effectiveSource is not null)
        {
            _effectiveSource.EffectiveLyricsChanged -= EffectiveSource_OnEffectiveLyricsChanged;
            _effectiveSource.EffectiveLyricsChanged += EffectiveSource_OnEffectiveLyricsChanged;
        }
        _lyricsSearchService.CandidateApplied -= LyricsSearchService_OnCandidateApplied;
        _lyricsSearchService.CandidateApplied += LyricsSearchService_OnCandidateApplied;
        Settings.PropertyChanged += Settings_OnPropertyChanged;
        UpdateMargin();
        _pluginSettings = Plugin.Instance?.Settings;
        if (_pluginSettings != null)
        {
            _pluginSettings.PropertyChanged -= PluginSettings_OnPropertyChanged;
            _pluginSettings.PropertyChanged += PluginSettings_OnPropertyChanged;
            _pluginSettings.MediaSourceSettingsSaved -= PluginSettings_OnMediaSourceSettingsSaved;
            _pluginSettings.MediaSourceSettingsSaved += PluginSettings_OnMediaSourceSettingsSaved;
        }

        SetStatus("等待媒体信息...");
        UpdateRenderCadence();

        try
        {
            await _mediaService.EnsureStartedAsync();
            await HandleMediaInfoAsync(CurrentUiMediaInfo);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[歌词] 启动媒体服务失败");
            ClearLyrics("无法获取媒体信息");
        }
    }

    private void LyricsComponent_OnUnloaded(object? sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        _lyricsTimer.Stop();
        UnsubscribeMediaSource();
        if (_effectiveSource is not null)
        {
            _effectiveSource.EffectiveLyricsChanged -= EffectiveSource_OnEffectiveLyricsChanged;
        }
        _lyricsSearchService.CandidateApplied -= LyricsSearchService_OnCandidateApplied;
        Settings.PropertyChanged -= Settings_OnPropertyChanged;
        if (_pluginSettings != null)
        {
            _pluginSettings.PropertyChanged -= PluginSettings_OnPropertyChanged;
            _pluginSettings.MediaSourceSettingsSaved -= PluginSettings_OnMediaSourceSettingsSaved;
            _pluginSettings = null;
        }
        CancelCurrentSearch();
        CompleteTransition();
        lock (_syncLock)
        {
            _currentLyrics = null;
            _activeLineIndices = [];
            _isWordMode = false;
            _isInterludeAnimationActive = false;
        }
        _clock.Reset();
    }


    private void ApplyFixedLyricsContentWidth()
    {
        if (!_isLoaded)
        {
            return;
        }

        if (!Settings.IsFixedWidthToMaxLineEnabled)
        {
            ClearFixedLyricsContentWidth();
            return;
        }

        LyricsDocument? document;
        lock (_syncLock)
        {
            document = _currentLyrics;
        }

        if (document == null || document.Lines.Count == 0)
        {
            ClearFixedLyricsContentWidth();
            return;
        }

        var displayPart = Settings.DisplayPart;
        var maxWidth = LyricsLayoutMetrics.ComputeMaxSongLineWidth(
            document.Lines.Select(line => (
                LyricsDisplayText.Resolve(line, displayPart),
                line.IsBackground,
                LyricsDisplayText.ResolveEffectivePart(line, displayPart))),
            LyricsText.FontSize,
            MeasureLyricsTextWidth);

        if (maxWidth <= 0)
        {
            ClearFixedLyricsContentWidth();
            return;
        }

        LyricsContentHost.MinWidth = maxWidth;
        LyricsContentHost.Width = maxWidth;
    }

    private void ClearFixedLyricsContentWidth()
    {
        LyricsContentHost.MinWidth = 0;
        LyricsContentHost.ClearValue(Layoutable.WidthProperty);
    }

    private double MeasureLyricsTextWidth(string text, double fontSize, LyricsDisplayPart part)
    {
        var typography = ResolvePartTypography(part);
        var typeface = new Typeface(typography.Family, LyricsText.FontStyle, typography.Weight);
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            LyricsText.Foreground ?? Brushes.White);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    private LyricsPartTypography ResolvePartTypography(LyricsDisplayPart part) =>
        LyricsTypography.Resolve(
            _pluginSettings,
            part,
            LyricsText.FontFamily,
            LyricsText.FontWeight);

    private LyricsPartTypography ResolveLineTypography(LyricsLine line) =>
        ResolvePartTypography(LyricsDisplayText.ResolveEffectivePart(line, Settings.DisplayPart));

    /// <summary>
    /// 把选中的活跃行压进灵动岛的纵向预算：先整体等比缩小，缩到可读性下限仍装不下时丢弃末尾的背景人声行。
    /// 「无则不显示」模式下解析为空的行会先剔除，避免留下空白 TextBlock。
    /// </summary>
    private IReadOnlyList<LineLayoutItem> ResolveLineLayout(IReadOnlyList<LyricsLineSelection> activeLines)
    {
        var displayPart = Settings.DisplayPart;
        var visibleLines = activeLines
            .Where(item => !string.IsNullOrWhiteSpace(LyricsDisplayText.Resolve(item.Line, displayPart)))
            .ToArray();
        if (visibleLines.Length == 0)
        {
            return [];
        }

        var plan = LyricsLayoutMetrics.ResolveFitPlan(
            visibleLines.Select(item => item.Line.IsBackground).ToArray(),
            LyricsText.FontSize,
            Settings.LineSpacing,
            Settings.IsShowLyricsKana &&
            visibleLines.Any(item =>
                item.Line.RubySpans is { Count: > 0 } &&
                LyricsDisplayText.UsesOriginalText(item.Line, displayPart)));

        var items = new List<LineLayoutItem>(visibleLines.Length);
        for (var i = 0; i < visibleLines.Length; i++)
        {
            if (plan.KeepLine[i])
            {
                items.Add(new LineLayoutItem(visibleLines[i], plan.FontSizes[i]));
            }
        }

        return items;
    }

    private bool ShouldShowLyricsKana(LyricsLine line, LyricsDisplayPart displayPart) =>
        Settings.IsShowLyricsKana &&
        LyricsDisplayText.UsesOriginalText(line, displayPart) &&
        line.RubySpans is { Count: > 0 };

    private Thickness ResolveLineMargin(bool isMultiLine, bool isFirstLine)
    {
        if (!isMultiLine)
        {
            return default;
        }

        // 原有的 -1 保持默认观感不变；用户行距只加在行与行之间（首行不加），
        // 使实际占用恰好等于纵向适配所用的 LineSpacing * (行数 - 1)。
        var extra = isFirstLine ? 0 : Settings.LineSpacing;
        return new Thickness(0, -1 + extra, 0, -1);
    }

    private void UpdateMargin()
    {
        Dispatcher.UIThread.Post(() =>
        {
            MarginHost.Margin = new Thickness(
                Settings.IsLeftNegativeMargin ? -12 : 0,
                0,
                Settings.IsRightNegativeMargin ? -12 : 0,
                0);
        });
    }

    private void Settings_OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LyricsComponentConfig.IsLeftNegativeMargin)
            or nameof(LyricsComponentConfig.IsRightNegativeMargin))
        {
            UpdateMargin();
            return;
        }

        if (e.PropertyName == nameof(LyricsComponentConfig.IsShowStatusText))
        {
            ApplyCurrentDisplaySettings();
            return;
        }

        if (e.PropertyName == nameof(LyricsComponentConfig.IsHideWhenEmpty))
        {
            Dispatcher.UIThread.InvokeAsync(UpdateEmptyVisibility);
            return;
        }

        if (e.PropertyName == nameof(LyricsComponentConfig.IsFixedWidthToMaxLineEnabled))
        {
            Dispatcher.UIThread.InvokeAsync(ApplyFixedLyricsContentWidth);
            return;
        }

        if (e.PropertyName == nameof(LyricsComponentConfig.RenderFrameRate))
        {
            UpdateRenderCadence();
            return;
        }

        if (e.PropertyName is nameof(LyricsComponentConfig.DisplayPart)
            or nameof(LyricsComponentConfig.LineSpacing)
            or nameof(LyricsComponentConfig.IsShowLyricsKana))
        {
            Dispatcher.UIThread.Post(() =>
            {
                lock (_syncLock)
                {
                    _activeLineIndices = [];
                }

                ApplyFixedLyricsContentWidth();
                RenderCurrentPositionOnce();
                UpdateRenderCadence();
            });
        }
    }

    private void PluginSettings_OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PluginSettings.IsWordLyricsEnabled))
        {
            Dispatcher.UIThread.Post(() =>
            {
                lock (_syncLock)
                {
                    _activeLineIndices = [];
                }

                RenderCurrentPositionOnce();
                UpdateRenderCadence();
            });
            return;
        }

        if (e.PropertyName == nameof(PluginSettings.IsLyricsInterludeAnimationEnabled))
        {
            Dispatcher.UIThread.Post(() =>
            {
                lock (_syncLock)
                {
                    _activeLineIndices = [];
                    _isInterludeAnimationActive = false;
                }

                RenderCurrentPositionOnce();
                UpdateRenderCadence();
            });
            return;
        }

        if (e.PropertyName == nameof(PluginSettings.IsLyricsTransitionEnabled))
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsLyricsTransitionEnabled)
                {
                    CompleteTransition();
                }
            });
            return;
        }

        if (e.PropertyName is nameof(PluginSettings.LyricsOriginalFontFamily)
            or nameof(PluginSettings.LyricsTranslationFontFamily)
            or nameof(PluginSettings.LyricsRomanizationFontFamily)
            or nameof(PluginSettings.LyricsOriginalFontWeight)
            or nameof(PluginSettings.LyricsTranslationFontWeight)
            or nameof(PluginSettings.LyricsRomanizationFontWeight))
        {
            Dispatcher.UIThread.Post(() =>
            {
                lock (_syncLock)
                {
                    _activeLineIndices = [];
                }

                ApplyFixedLyricsContentWidth();
                RenderCurrentPositionOnce();
            });
            return;
        }

        if (e.PropertyName != nameof(PluginSettings.IsWordLyricsLiftEnabled) &&
            e.PropertyName != nameof(PluginSettings.IsWordLyricsEmphasisEnabled) &&
            e.PropertyName != nameof(PluginSettings.IsWordLyricsEmphasisGlowEnabled) &&
            e.PropertyName != nameof(PluginSettings.IsWordLyricsEdgeFeatherEnabled))
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            foreach (var visual in _activeLineVisuals)
            {
                if (visual.WordPresenter != null)
                {
                    ApplyWordLyricsAnimationSettings(visual.WordPresenter);
                }
            }
        });
    }

    private void PluginSettings_OnMediaSourceSettingsSaved(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (CurrentUiMediaInfo is { } mediaInfo)
            {
                _ = HandleMediaInfoAsync(mediaInfo);
            }
        });
    }

    private bool CanSearchLyrics(MediaInfo info)
    {
        if (!MediaSourceFilter.IsEnabled(info.SourceApp, _pluginSettings?.MediaSourceList))
        {
            SkipLyricsSearch(info, "当前媒体来源已禁用", "已禁用");
            return false;
        }

        // SPlayer-Next 默认关闭通用搜索，但仍允许走其外部 API 直出路径。
        if (!MediaSourceFilter.IsLyricsSearchEnabled(info.SourceApp, _pluginSettings?.MediaSourceList) &&
            !SPlayerNextMediaSource.Matches(info.SourceApp))
        {
            SkipLyricsSearch(info, "当前媒体来源已禁用歌词搜索", "已禁用歌词搜索");
            return false;
        }

        _lyricsSearchSkipTracker.Reset();
        return true;
    }

    private void SkipLyricsSearch(MediaInfo info, string status, string reason)
    {
        if (!_lyricsSearchSkipTracker.TryRegister(info.SourceApp, reason))
        {
            return;
        }

        _logger.LogInformation("[歌词] 当前媒体会话 [{SourceApp}] {Reason}，跳过歌词搜索", info.SourceApp, reason);
        ClearLyrics(status);
    }

    private void ResetSkippedLyricsSearchState()
    {
        _lyricsSearchSkipTracker.Reset();
    }

    private async void MediaService_OnMediaInfoChanged(object? sender, MediaInfoChangedEventArgs e)
    {
        if (!_isLoaded)
        {
            return;
        }

        SetOutlineMedia(e.MediaInfo);
        if (e.MediaInfo == null)
        {
            ResetSkippedLyricsSearchState();
            ClearLyrics("没有可用的媒体会话");
            return;
        }

        if (_effectiveSource?.IsExternalMediaEffective == true)
        {
            _clock.Update(e.MediaInfo);
            switch (e.ChangeKind)
            {
                case MediaInfoChangeKind.CurrentSession:
                case MediaInfoChangeKind.MediaProperties:
                    await HandleMediaInfoAsync(e.MediaInfo);
                    break;
                case MediaInfoChangeKind.Playback:
                case MediaInfoChangeKind.Timeline:
                    RenderCurrentPositionOnce();
                    UpdateRenderCadence();
                    break;
            }
            return;
        }

        if (!CanSearchLyrics(e.MediaInfo))
        {
            return;
        }

        _clock.Update(e.MediaInfo);
        switch (e.ChangeKind)
        {
            case MediaInfoChangeKind.CurrentSession:
            case MediaInfoChangeKind.MediaProperties:
                await HandleMediaInfoAsync(e.MediaInfo);
                break;
            case MediaInfoChangeKind.Playback:
                _logger.LogInformation("[歌词] 播放状态：{Status}", e.MediaInfo.PlaybackInfo.PlaybackState);
                RenderCurrentPositionOnce();
                UpdateRenderCadence();
                break;
            case MediaInfoChangeKind.Timeline:
                RenderCurrentPositionOnce();
                break;
        }
    }

    private MediaInfo? CurrentUiMediaInfo =>
        _effectiveSource.GetCurrentUiMediaInfo(_mediaService);

    private void SubscribeMediaSource()
    {
        UnsubscribeMediaSource();
        if (_effectiveSource is not null)
        {
            _effectiveSource.EffectiveMediaChanged += MediaService_OnMediaInfoChanged;
        }
        else
        {
            _mediaService.MediaInfoChanged += MediaService_OnMediaInfoChanged;
        }
    }

    private void UnsubscribeMediaSource()
    {
        if (_effectiveSource is not null)
        {
            _effectiveSource.EffectiveMediaChanged -= MediaService_OnMediaInfoChanged;
        }

        _mediaService.MediaInfoChanged -= MediaService_OnMediaInfoChanged;
    }

    private void EffectiveSource_OnEffectiveLyricsChanged(object? sender, LyricsSearchResultChangedEventArgs e)
    {
        if (!_isLoaded)
        {
            return;
        }

        if (LyricsInjectionRouting.ShouldApplyDirectly(
                _effectiveSource?.IsExternalMediaEffective == true,
                e.Result?.Source))
        {
            ApplyExternalLyrics(e.Result);
        }
    }

    private void ApplyExternalLyrics(LyricsSearchResult? result)
    {
        var document = result?.Document;

        // 同一份歌词重复套用必须是空操作。下面那段会把高亮行与间奏动画状态清零，
        // 重复执行的可见表现就是歌词不断从头闪一遍——注入源每报一次变更就闪一次。
        //
        // 比引用而非比值是刻意的：LyricsDocument 是 record，但其 Lines 是 List，
        // 值相等本就退化为引用相等；而注入存储在收到新歌词前一直返回同一实例。
        // document 为 null 时不走这条捷径：首次「未找到歌词」的状态文案还没设过。
        lock (_syncLock)
        {
            if (document is not null && ReferenceEquals(_currentLyrics, document))
            {
                return;
            }
        }

        Interlocked.Increment(ref _searchVersion);
        CancelCurrentSearch();
        lock (_syncLock)
        {
            _currentLyrics = document;
            _activeLineIndices = [];
            _isWordMode = document?.SyncMode == LyricsSyncMode.Word;
            _isInterludeAnimationActive = false;
        }

        if (CurrentUiMediaInfo is { } media)
        {
            _clock.Update(media);
            _lastTitle = media.Title;
            _lastArtist = media.Artist;
        }

        SetStatus(document == null ? "未找到歌词" : string.Empty);
        Dispatcher.UIThread.InvokeAsync(ApplyFixedLyricsContentWidth);
        RenderCurrentPositionOnce();
        UpdateRenderCadence();
    }

    // 时长常晚于曲名到达，且可能只随 Timeline 事件到来，所以任何媒体变化都要记下；
    // 实际判定在渲染路径里按帧取，那里同时拿得到当前歌词
    private void SetOutlineMedia(MediaInfo? info)
    {
        _outlineMedia = info;
    }

    // 和声行查到的是主唱，拿来上色会错，所以不画外环
    private Func<TimeSpan, LyricsOutlineStyle?>? OutlineFor(LyricsLine? line) =>
        line is null || line.IsBackground ? null : _lineOutlines?.Invoke(line);

    private async Task HandleMediaInfoAsync(MediaInfo? info)
    {
        try
        {
            // 加载与来源设置保存这两个入口不经过媒体事件，这里也要重算
            SetOutlineMedia(info);
            if (info == null)
            {
                ResetSkippedLyricsSearchState();
                ClearLyrics("没有可用的媒体会话");
                return;
            }

            // External inject: display EffectiveLyrics only; do not trigger online search.
            if (_effectiveSource?.IsExternalMediaEffective == true)
            {
                ResetSkippedLyricsSearchState();
                _clock.Update(info);
                ApplyExternalLyrics(_effectiveSource.EffectiveLyrics);
                return;
            }

            if (!CanSearchLyrics(info))
            {
                return;
            }

            _clock.Update(info);
            if (string.Equals(info.Title, _lastTitle, StringComparison.Ordinal) &&
                string.Equals(info.Artist, _lastArtist, StringComparison.Ordinal))
            {
                return;
            }

            _lastTitle = info.Title;
            _lastArtist = info.Artist;
            var searchCts = new CancellationTokenSource();
            var previousSearchCts = Interlocked.Exchange(ref _searchCts, searchCts);
            CancelSearch(previousSearchCts);
            var token = searchCts.Token;
            var version = Interlocked.Increment(ref _searchVersion);

            try
            {
                lock (_syncLock)
                {
                    _currentLyrics = null;
                    _activeLineIndices = [];
                    _isWordMode = false;
                    _isInterludeAnimationActive = false;
                }

                _ = Dispatcher.UIThread.InvokeAsync(ClearFixedLyricsContentWidth);

                _logger.LogInformation(
                    "[歌词] 媒体信息：{Title} - {Artist}（{Album}），时长 {Duration}，来源 {Source}",
                    info.Title,
                    info.Artist,
                    info.AlbumTitle,
                    info.Duration,
                    info.SourceApp);
                SetStatus($"正在查找歌词: {info.Title ?? "未知标题"}");

                var allowProviderSearch = MediaSourceFilter.IsLyricsSearchEnabled(
                    info.SourceApp,
                    _pluginSettings?.MediaSourceList);
                var result = await _lyricsSearchService.SearchAsync(info, token, allowProviderSearch);
                token.ThrowIfCancellationRequested();
                if (version != _searchVersion || token.IsCancellationRequested)
                {
                    return;
                }

                var document = result?.Document;
                lock (_syncLock)
                {
                    _currentLyrics = document;
                    _activeLineIndices = [];
                    _isWordMode = document?.SyncMode == LyricsSyncMode.Word;
                    _isInterludeAnimationActive = false;
                }

                SetStatus(document == null ? "未找到歌词" : string.Empty);
                _ = Dispatcher.UIThread.InvokeAsync(ApplyFixedLyricsContentWidth);
                RenderCurrentPositionOnce();
                UpdateRenderCadence();
            }
            finally
            {
                Interlocked.CompareExchange(ref _searchCts, null, searchCts);
                searchCts.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[歌词] 处理媒体信息时发生错误");
            ClearLyrics("查找歌词失败");
        }
    }

    private void LyricsSearchService_OnCandidateApplied(
        object? sender,
        LyricsSearchResultChangedEventArgs e)
    {
        if (e.Result == null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!_isLoaded ||
                !ReferenceEquals(_lyricsSearchService.GetCurrentResultFor(
                    _effectiveSource is null || _effectiveSource.IsExternalMediaEffective
                        ? _mediaService.CurrentMediaInfo
                        : CurrentUiMediaInfo), e.Result))
            {
                return;
            }

            Interlocked.Increment(ref _searchVersion);
            CancelCurrentSearch();
            lock (_syncLock)
            {
                _currentLyrics = e.Result.Document;
                _activeLineIndices = [];
                _isWordMode = e.Result.Document.SyncMode == LyricsSyncMode.Word;
                _isInterludeAnimationActive = false;
            }

            SetStatus(string.Empty);
            ApplyFixedLyricsContentWidth();
            RenderCurrentPositionOnce();
            UpdateRenderCadence();
        });
    }

    private void LyricsTimer_OnTick(object? sender, EventArgs e)
    {
        RenderCurrentPositionOnce();
    }

    private void RenderCurrentPositionOnce()
    {
        LyricsDocument? lyrics;
        bool wordMode;
        TimeSpan position;

        lock (_syncLock)
        {
            lyrics = _currentLyrics;
            wordMode = _isWordMode && IsWordLyricsEnabled;
        }

        if (lyrics == null || lyrics.Lines.Count == 0)
        {
            SetInterludeAnimationActive(false);
            return;
        }

        // 换歌、应用候选、外部来源、清理规则都会换掉歌词文档；在这里按帧取，不必逐个入口去重算
        _lineOutlines = _songParts?.OutlineResolversFor(_outlineMedia, lyrics.Lines);

        position = LyricsPresentationPosition.Compose(
            _clock.GetCurrentPosition(),
            _pluginSettings?.Lyrics.GetGlobalOffset(lyrics.Source) ?? TimeSpan.Zero,
            _outputLatency?.OutputLatency ?? TimeSpan.Zero);
        var activeLines = LyricsLineSelector.SelectActive(lyrics, position);
        var currentIndex = activeLines.Count > 0 ? activeLines[0].LineIndex : 0;
        var interlude = IsLyricsInterludeAnimationEnabled
            ? LyricsInterludeDetector.ComputeCurrentInterlude(lyrics.Lines, position, currentIndex)
            : null;
        var nextLinePreview = IsLyricsInterludeAnimationEnabled
            ? LyricsInterludeDetector.ComputeNextLinePreview(lyrics.Lines, position, currentIndex)
            : null;
        SetInterludeAnimationActive(interlude != null);
        if (interlude != null)
        {
            lock (_syncLock)
            {
                _activeLineIndices = [];
            }

            UpdateInterlude(interlude, position);
            return;
        }

        if (nextLinePreview != null)
        {
            UpdateActiveLines([nextLinePreview], wordMode, position);
            return;
        }

        if (activeLines.Count == 0)
        {
            HideInterludeDots();
            return;
        }

        UpdateActiveLines(activeLines, wordMode, position);
    }

    private void UpdateActiveLines(
        IReadOnlyList<LyricsLineSelection> activeLines,
        bool wordMode,
        TimeSpan position)
    {
        var lineIndices = activeLines.Select(item => item.LineIndex).ToArray();
        int[] previousIndices;
        bool linesChanged;
        lock (_syncLock)
        {
            previousIndices = _activeLineIndices;
            linesChanged = !previousIndices.SequenceEqual(lineIndices);
            if (linesChanged)
            {
                _activeLineIndices = lineIndices;
            }
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!_isLoaded)
            {
                return;
            }

            if (linesChanged)
            {
                // 活跃集合有重叠时，按行做进入/离开动画；仅在硬切换
                // （无共享行索引）时重放整组件双层滑动/淡入淡出。
                var animateFullTransition = ShouldAnimateFullLineTransition(previousIndices, lineIndices);
                RebuildActiveLineVisuals(
                    activeLines,
                    wordMode,
                    position,
                    animateFullTransition,
                    previousIndices);
            }
            else
            {
                foreach (var visual in _activeLineVisuals)
                {
                    if (visual.WordPresenter != null)
                    {
                        visual.WordPresenter.Position = position;
                        // 解析函数可能在行已上屏后才到位（时长随时间线事件才到），逐帧补上；赋同一实例是空操作
                        visual.WordPresenter.OutlineStyleResolver = OutlineFor(visual.WordPresenter.Line);
                    }
                }
            }

            _isCurrentTextStatus = false;
            UpdateEmptyVisibility();
        });
    }

    private bool ShouldAnimateFullLineTransition(int[] previousIndices, int[] nextIndices) =>
        LyricsLayoutMetrics.ShouldAnimateFullLineTransition(
            _isShowingActiveLines,
            previousIndices,
            nextIndices);

    private void UpdateInterlude(LyricsInterlude interlude, TimeSpan position)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isLoaded)
            {
                return;
            }

            if (_isShowingInterlude && _interludeDots != null)
            {
                _interludeDots.StartTime = interlude.StartTime;
                _interludeDots.EndTime = interlude.EndTime;
                _interludeDots.Position = position;
                _interludeDots.HorizontalAlignment = ResolveInterludeHorizontalAlignment(interlude.IsNextDuet);
                _isCurrentTextStatus = false;
                UpdateEmptyVisibility();
                return;
            }

            RebuildInterludeVisual(interlude, position);
            _isCurrentTextStatus = false;
            UpdateEmptyVisibility();
        });
    }

    private void HideInterludeDots()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isShowingInterlude)
            {
                return;
            }

            ClearActiveLineVisuals();
            UpdateEmptyVisibility();
        });
    }

    /// <summary>
    /// 记录宿主给出的可用高度。灵动岛给的是固定值（与本组件内容无关），因此不会形成布局反馈环。
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        if (double.IsFinite(availableSize.Height) && availableSize.Height > 0)
        {
            _availableContentHeight = availableSize.Height;
        }

        return base.MeasureOverride(availableSize);
    }

    /// <summary>
    /// 用真实测量把多行歌词收敛进可用高度：先整体缩小，缩到可读性下限仍超高时丢弃末尾背景人声行。
    /// 逐字呈现器会为上浮/强调预留额外高度，日文字体行高也偏大，估算模型覆盖不了，所以这里以实测为准。
    /// </summary>
    private void ApplyVerticalFit(Panel layer, List<ActiveLineVisual> visuals)
    {
        if (_availableContentHeight <= 0 || visuals.Count <= 1)
        {
            return;
        }

        var width = LyricsContentHost.Bounds.Width > 0
            ? LyricsContentHost.Bounds.Width
            : Math.Max(LyricsText.FontSize * 20, 240);
        var constraint = new Size(width, double.PositiveInfinity);
        var spacing = layer is StackPanel stack ? stack.Spacing : 0;

        for (var attempt = 0; attempt < 6 && visuals.Count > 1; attempt++)
        {
            var desired = MeasureStackHeight(visuals, constraint, spacing);
            if (desired <= _availableContentHeight + 0.5)
            {
                return;
            }

            if (TryScaleVisualFontSizes(visuals, _availableContentHeight / desired))
            {
                continue;
            }

            if (!TryDropTrailingBackgroundVisual(layer, visuals))
            {
                return;
            }
        }
    }

    /// <summary>
    /// 逐行测量再求和。父层在整帧过渡期间可能不可见，直接量父层会得到 0。
    /// </summary>
    private static double MeasureStackHeight(
        List<ActiveLineVisual> visuals,
        Size constraint,
        double spacing)
    {
        var total = 0d;
        foreach (var visual in visuals)
        {
            visual.Control.Measure(constraint);
            total += visual.Control.DesiredSize.Height;
        }

        return total + (spacing * Math.Max(0, visuals.Count - 1));
    }

    private static bool TryScaleVisualFontSizes(List<ActiveLineVisual> visuals, double scale)
    {
        if (scale >= 0.999)
        {
            return false;
        }

        var changed = false;
        foreach (var visual in visuals)
        {
            var floor = visual.IsBackground
                ? LyricsLayoutMetrics.MinimumScaledBackgroundFontSize
                : LyricsLayoutMetrics.MinimumScaledMainFontSize;
            var current = GetLineFontSize(visual);
            var next = Math.Max(floor, current * scale);
            if (next < current - 0.05)
            {
                SetLineFontSize(visual, next);
                changed = true;
            }
        }

        return changed;
    }

    private bool TryDropTrailingBackgroundVisual(Panel layer, List<ActiveLineVisual> visuals)
    {
        for (var i = visuals.Count - 1; i >= 0; i--)
        {
            if (!visuals[i].IsBackground)
            {
                continue;
            }

            var dropped = visuals[i];
            visuals.RemoveAt(i);
            layer.Children.Remove(dropped.Control);
            _backgroundFadeTargets.RemoveAll(item => ReferenceEquals(item.Control, dropped.Control));
            _lineMotions.RemoveAll(item => ReferenceEquals(item.Control, dropped.Control));
            return true;
        }

        return false;
    }

    private static void SetLineFontSize(ActiveLineVisual visual, double fontSize)
    {
        if (visual.WordPresenter != null)
        {
            visual.WordPresenter.FontSize = fontSize;
            return;
        }

        if (visual.Control is TextBlock textBlock)
        {
            textBlock.FontSize = fontSize;
        }
    }

    private void RebuildActiveLineVisuals(
        IReadOnlyList<LyricsLineSelection> activeLines,
        bool wordMode,
        TimeSpan position,
        bool animateFullTransition = true,
        IReadOnlyList<int>? previousIndices = null)
    {
        _interludeDots = null;
        _isShowingInterlude = false;
        _displayedStatusText = string.Empty;
        _displayedStatusOpacity = -1;

        var layoutItems = ResolveLineLayout(activeLines);
        if (layoutItems.Count == 0)
        {
            // 「无则不显示」等模式下当前活跃行全部无内容：清空视觉，但保留活跃索引，
            // 避免下一帧再次判定 linesChanged 而每帧重建。
            ClearActiveLineVisuals(resetActiveLineIndices: false);
            return;
        }

        _isShowingActiveLines = true;

        // 共享行交接：把上一布局渐变到下一布局，而不是整帧替换。
        if (!animateFullTransition &&
            IsLyricsTransitionEnabled &&
            _activeLineVisuals.Count > 0)
        {
            ApplyPartialLineTransition(activeLines, wordMode, position);
            return;
        }

        CompleteTransition();
        _activeLineVisuals.Clear();
        _backgroundFadeTargets.Clear();
        _lineMotions.Clear();

        var previousSet = previousIndices is { Count: > 0 }
            ? previousIndices.ToHashSet()
            : [];
        var targetLayer = animateFullTransition ? _back : _front;
        targetLayer.Children.Clear();

        var hasDuet = GetDocumentHasDuet();
        var isMultiLine = layoutItems.Count > 1;
        targetLayer.Spacing = isMultiLine ? 0 : 1;

        foreach (var item in layoutItems)
        {
            var visual = CreateLineVisual(
                item,
                hasDuet,
                isMultiLine,
                isFirstLine: ReferenceEquals(item, layoutItems[0]),
                wordMode,
                position);
            targetLayer.Children.Add(visual.Control);
            _activeLineVisuals.Add(visual);
        }

        // 估算模型只是初值，最终以实测收敛为准。
        ApplyVerticalFit(targetLayer, _activeLineVisuals);

        foreach (var visual in _activeLineVisuals)
        {
            if (visual.IsBackground)
            {
                var isNewBackground = !previousSet.Contains(visual.LineIndex);
                var shouldFadeBackground = IsLyricsTransitionEnabled &&
                                           (animateFullTransition || isNewBackground);
                if (shouldFadeBackground)
                {
                    visual.Control.Opacity = 0.0001;
                    _backgroundFadeTargets.Add((visual.Control, visual.TargetOpacity));
                }
            }
        }

        if (animateFullTransition)
        {
            StartTransition();
            return;
        }

        _front.IsVisible = true;
        _front.Opacity = 1;
        ((TranslateTransform)_front.RenderTransform!).Y = 0;
        _back.Children.Clear();
        _back.IsVisible = false;
        _back.Opacity = 0;
        ((TranslateTransform)_back.RenderTransform!).Y = 0;

        if (_backgroundFadeTargets.Count > 0)
        {
            StartBackgroundOnlyFade();
        }
        else
        {
            SettleBackgroundFadeTargets();
        }
    }

    private void ApplyPartialLineTransition(
        IReadOnlyList<LyricsLineSelection> activeLines,
        bool wordMode,
        TimeSpan position)
    {
        // 结束任何整帧动画，但保留当前行控件以便复用。
        CompleteFullFrameTransitionOnly();
        FinishLineMotions(removeExiting: true, settleRemaining: true);
        ClearExitLayer();

        // 在重建最终堆叠前，以宿主坐标系快照上一帧各行的屏幕位置。
        var previousByIndex = _activeLineVisuals.ToDictionary(item => item.LineIndex);
        var firstFrames = previousByIndex.ToDictionary(
            item => item.Key,
            item => new LineFirstFrame(
                GetHostY(item.Value.Control),
                item.Value.Control.Bounds.Height,
                item.Value.Control.Bounds.Width,
                item.Value.Control.Opacity,
                item.Value.TargetOpacity,
                GetLineFontSize(item.Value)));

        var layoutItems = ResolveLineLayout(activeLines);
        if (layoutItems.Count == 0)
        {
            ClearActiveLineVisuals(resetActiveLineIndices: false);
            return;
        }

        var hasDuet = GetDocumentHasDuet();
        var isMultiLine = layoutItems.Count > 1;
        var plan = PrecomputeLinePlan(layoutItems, hasDuet, isMultiLine);
        var nextIndices = plan.Select(item => item.LineIndex).ToHashSet();
        var leaving = _activeLineVisuals
            .Where(item => !nextIndices.Contains(item.LineIndex))
            .ToList();

        var offset = Math.Max(12, LyricsText.FontSize * 0.75);
        var now = Environment.TickCount64;
        _lineMotions.Clear();
        _backgroundFadeTargets.Clear();
        _front.Spacing = isMultiLine ? 0 : 1;

        // 前景堆叠只保留最终活跃集合，使布局本身已是目标帧。
        var nextVisuals = new List<ActiveLineVisual>(plan.Count);
        var stayingControls = new List<ActiveLineVisual>();
        _front.Children.Clear();
        foreach (var planned in plan)
        {
            if (previousByIndex.TryGetValue(planned.LineIndex, out var kept))
            {
                var first = firstFrames[planned.LineIndex];
                UpdateLineVisual(
                    kept,
                    planned.Item,
                    hasDuet,
                    isMultiLine,
                    planned.Order == 0,
                    wordMode,
                    position);
                var transform = EnsureLineTransform(kept.Control);
                kept.Control.Opacity = first.Opacity;
                transform.Y = 0;
                _front.Children.Add(kept.Control);
                nextVisuals.Add(kept);
                stayingControls.Add(kept);
                continue;
            }

            var created = CreateLineVisual(
                planned.Item,
                hasDuet,
                isMultiLine,
                planned.Order == 0,
                wordMode,
                position);
            var enterTransform = EnsureLineTransform(created.Control);
            created.Control.Opacity = 0.0001;
            enterTransform.Y = offset;
            _front.Children.Add(created.Control);
            nextVisuals.Add(created);

            var delay = created.IsBackground ? BackgroundTransitionDelayMs : TransitionDelayMs;
            var duration = created.IsBackground ? BackgroundTransitionDurationMs : TransitionDurationMs;
            _lineMotions.Add(new LineMotion(
                created.Control,
                0.0001,
                created.TargetOpacity,
                offset,
                0,
                delay,
                duration,
                RemoveWhenDone: false,
                now,
                enterTransform,
                IsBackgroundStyle: created.IsBackground,
                RemoveFromExitLayer: false));
        }

        // 离开中的行停在叠加层上的原宿主 Y，避免它们参与堆叠回流。
        foreach (var leave in leaving)
        {
            var first = firstFrames[leave.LineIndex];
            if (leave.Control.Parent is Panel parent)
            {
                parent.Children.Remove(leave.Control);
            }

            var transform = EnsureLineTransform(leave.Control);
            transform.Y = 0;
            leave.Control.Opacity = first.Opacity;
            // 画布不会拉伸子元素；保持原先宿主宽度，
            // 使居中/右对齐（非对唱背景离开、对唱离开）仍然正确。
            var leaveWidth = first.Width > 0 ? first.Width : LyricsContentHost.Bounds.Width;
            if (leaveWidth > 0)
            {
                leave.Control.Width = leaveWidth;
            }

            if (first.Height > 0)
            {
                leave.Control.Height = first.Height;
            }

            Canvas.SetLeft(leave.Control, 0);
            Canvas.SetTop(leave.Control, first.Y);
            _exitLayer.Children.Add(leave.Control);
            _lineMotions.Add(new LineMotion(
                leave.Control,
                first.Opacity,
                0,
                0,
                -offset,
                DelayMs: 0,
                DurationMs: TransitionDurationMs,
                RemoveWhenDone: true,
                now,
                transform,
                IsBackgroundStyle: leave.IsBackground,
                RemoveFromExitLayer: true));
        }

        _activeLineVisuals.Clear();
        _activeLineVisuals.AddRange(nextVisuals);
        ApplyVerticalFit(_front, _activeLineVisuals);
        _front.IsVisible = true;
        _front.Opacity = 1;
        ((TranslateTransform)_front.RenderTransform!).Y = 0;
        _back.Children.Clear();
        _back.IsVisible = false;
        _back.Opacity = 0;
        ((TranslateTransform)_back.RenderTransform!).Y = 0;

        // 最终前景布局已是目标位置；对共享行做 FLIP，从首帧宿主 Y 过渡到末帧宿主 Y。
        ForceLineHostLayout();
        foreach (var kept in stayingControls)
        {
            // 纵向收敛可能已经丢弃了某条背景行，跳过不再挂在前景堆叠上的控件。
            if (kept.Control.Parent == null)
            {
                continue;
            }

            if (!firstFrames.TryGetValue(kept.LineIndex, out var first))
            {
                continue;
            }

            var transform = EnsureLineTransform(kept.Control);
            var lastY = GetHostY(kept.Control);
            var deltaY = first.Y - lastY;
            if (Math.Abs(deltaY) < 0.5)
            {
                deltaY = EstimateSharedLineDeltaY(kept.LineIndex, firstFrames, plan);
            }

            transform.Y = deltaY;
            kept.Control.Opacity = first.Opacity;
            _lineMotions.Add(new LineMotion(
                kept.Control,
                first.Opacity,
                kept.TargetOpacity,
                deltaY,
                0,
                DelayMs: TransitionDelayMs * 0.5,
                DurationMs: TransitionDurationMs,
                RemoveWhenDone: false,
                StartedAtTick: now,
                transform,
                IsBackgroundStyle: kept.IsBackground,
                RemoveFromExitLayer: false));
        }

        if (_lineMotions.Count > 0)
        {
            _transitionTimer.Start();
        }
    }

    private double GetHostY(Control control)
    {
        var point = control.TranslatePoint(new Point(0, 0), LyricsContentHost);
        if (point.HasValue)
        {
            return point.Value.Y;
        }

        return control.Bounds.Y;
    }

    private void ClearExitLayer()
    {
        _exitLayer.Children.Clear();
    }

    private IReadOnlyList<PlannedLineState> PrecomputeLinePlan(
        IReadOnlyList<LineLayoutItem> layoutItems,
        bool hasDuet,
        bool isMultiLine)
    {
        var plan = new List<PlannedLineState>(layoutItems.Count);
        for (var order = 0; order < layoutItems.Count; order++)
        {
            var item = layoutItems[order];
            var line = item.Selection.Line;
            var opacity = line.IsBackground ? BackgroundActiveOpacity : 1.0;
            var textAlignment = LyricsLayoutMetrics.ResolveLineTextAlignment(
                item.Selection.IsDuetSide,
                hasDuet);
            plan.Add(new PlannedLineState(
                item.Selection.LineIndex,
                order,
                item,
                item.FontSize,
                opacity,
                textAlignment,
                isMultiLine,
                line.IsBackground));
        }

        return plan;
    }

    private void ForceLineHostLayout()
    {
        var width = LyricsContentHost.Bounds.Width;
        if (width <= 0)
        {
            width = Math.Max(LyricsText.FontSize * 20, 240);
        }

        // 先排列最终前景堆叠再排列宿主，这样在多行变为单行、高度变化后
        // （垂直居中时）TranslatePoint 得到的宿主 Y 仍然准确。
        var available = new Size(width, double.PositiveInfinity);
        _front.Measure(available);
        var frontHeight = Math.Max(_front.DesiredSize.Height, 1);
        _front.Arrange(new Rect(0, 0, width, frontHeight));

        LyricsContentHost.Measure(available);
        var hostHeight = Math.Max(LyricsContentHost.DesiredSize.Height, frontHeight);
        var hostWidth = Math.Max(LyricsContentHost.DesiredSize.Width, width);
        var hostBounds = LyricsContentHost.Bounds;
        if (hostBounds.Width > 0 && hostBounds.Height > 0)
        {
            // 宿主 ClipToBounds=True：沿用旧高度会把新增的行（例如第二条背景人声）底部裁掉，
            // 因此这里取旧高度与本帧内容高度的较大值，宽度仍保持稳定避免抖动。
            LyricsContentHost.Arrange(new Rect(
                hostBounds.X,
                hostBounds.Y,
                hostBounds.Width,
                Math.Max(hostBounds.Height, hostHeight)));
        }
        else
        {
            LyricsContentHost.Arrange(new Rect(0, 0, hostWidth, hostHeight));
        }
    }

    private static double EstimateSharedLineDeltaY(
        int lineIndex,
        IReadOnlyDictionary<int, LineFirstFrame> firstFrames,
        IReadOnlyList<PlannedLineState> plan)
    {
        static double HeightOf(LineFirstFrame frame, double fallbackFontSize) =>
            frame.Height > 0 ? frame.Height : Math.Max(fallbackFontSize * 1.25, 14);

        double nextY = 0;
        foreach (var planned in plan)
        {
            if (planned.LineIndex == lineIndex)
            {
                break;
            }

            if (firstFrames.TryGetValue(planned.LineIndex, out var frame))
            {
                nextY += HeightOf(frame, planned.TargetFontSize);
            }
            else
            {
                nextY += Math.Max(planned.TargetFontSize * 1.25, 14);
            }
        }

        double previousY;
        if (firstFrames.TryGetValue(lineIndex, out var self) && self.Y > 0.5)
        {
            previousY = self.Y;
        }
        else
        {
            previousY = 0;
            foreach (var item in firstFrames.OrderBy(frame => frame.Value.Y).ThenBy(frame => frame.Key))
            {
                if (item.Key == lineIndex)
                {
                    break;
                }

                previousY += HeightOf(item.Value, 14);
            }
        }

        return previousY - nextY;
    }

    private static double GetLineFontSize(ActiveLineVisual visual)
    {
        if (visual.WordPresenter != null)
        {
            return visual.WordPresenter.FontSize;
        }

        return visual.Control is TextBlock textBlock ? textBlock.FontSize : 14;
    }

    private ActiveLineVisual CreateLineVisual(
        LineLayoutItem item,
        bool hasDuet,
        bool isMultiLine,
        bool isFirstLine,
        bool wordMode,
        TimeSpan position)
    {
        var selection = item.Selection;
        var line = selection.Line;
        var displayPart = Settings.DisplayPart;
        var displayText = LyricsDisplayText.Resolve(line, displayPart);
        var fontSize = item.FontSize;
        var typography = ResolveLineTypography(line);
        // 逐字背景行使用控件满不透明度；0.4 在呈现器画刷内部施加。
        // 翻译/音译只有行级文本，不使用原文逐字时间轴。
        var useWordVisual = wordMode &&
                            line.Words.Count > 0 &&
                            LyricsDisplayText.UsesOriginalText(line, displayPart);
        var opacity = line.IsBackground
            ? (useWordVisual ? 1.0 : BackgroundActiveOpacity)
            : 1.0;
        var textAlignment = LyricsLayoutMetrics.ResolveLineTextAlignment(
            selection.IsDuetSide,
            hasDuet);
        WordLyricsPresenter? wordPresenter = null;
        Control visual;
        if (useWordVisual)
        {
            wordPresenter = new WordLyricsPresenter
            {
                Line = line,
                Position = position,
                FontSize = fontSize,
                FontFamily = typography.Family,
                FontWeight = typography.Weight,
                Foreground = LyricsText.Foreground,
                TextAlignment = textAlignment,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Opacity = opacity,
                IsBackgroundLine = line.IsBackground,
                OutlineStyleResolver = OutlineFor(line),
                IsRubyEnabled = ShouldShowLyricsKana(line, displayPart),
                RenderTransform = new TranslateTransform()
            };
            ApplyWordLyricsAnimationSettings(wordPresenter);
            AutomationProperties.SetName(wordPresenter, displayText);
            visual = wordPresenter;
        }
        else
        {
            visual = new TextBlock
            {
                Text = displayText,
                FontSize = fontSize,
                FontFamily = typography.Family,
                FontWeight = typography.Weight,
                Foreground = LyricsText.Foreground,
                TextAlignment = textAlignment,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Opacity = opacity,
                RenderTransform = new TranslateTransform()
            };
        }

        visual.Margin = ResolveLineMargin(isMultiLine, isFirstLine);

        return new ActiveLineVisual(
            selection.LineIndex,
            visual,
            wordPresenter,
            opacity,
            line.IsBackground);
    }

    private void UpdateLineVisual(
        ActiveLineVisual visual,
        LineLayoutItem item,
        bool hasDuet,
        bool isMultiLine,
        bool isFirstLine,
        bool wordMode,
        TimeSpan position)
    {
        var selection = item.Selection;
        var line = selection.Line;
        var displayPart = Settings.DisplayPart;
        var displayText = LyricsDisplayText.Resolve(line, displayPart);
        var fontSize = item.FontSize;
        var typography = ResolveLineTypography(line);
        var useWordVisual = visual.WordPresenter != null &&
                            wordMode &&
                            line.Words.Count > 0 &&
                            LyricsDisplayText.UsesOriginalText(line, displayPart);
        var opacity = line.IsBackground
            ? (useWordVisual ? 1.0 : BackgroundActiveOpacity)
            : 1.0;
        var textAlignment = LyricsLayoutMetrics.ResolveLineTextAlignment(
            selection.IsDuetSide,
            hasDuet);
        visual.TargetOpacity = opacity;

        if (useWordVisual && visual.WordPresenter != null)
        {
            visual.WordPresenter.Line = line;
            visual.WordPresenter.Position = position;
            visual.WordPresenter.FontSize = fontSize;
            visual.WordPresenter.FontFamily = typography.Family;
            visual.WordPresenter.FontWeight = typography.Weight;
            visual.WordPresenter.Foreground = LyricsText.Foreground;
            visual.WordPresenter.TextAlignment = textAlignment;
            visual.WordPresenter.Opacity = opacity;
            visual.WordPresenter.IsBackgroundLine = line.IsBackground;
            visual.WordPresenter.OutlineStyleResolver = OutlineFor(line);
            visual.WordPresenter.IsRubyEnabled = ShouldShowLyricsKana(line, displayPart);
            ApplyWordLyricsAnimationSettings(visual.WordPresenter);
            AutomationProperties.SetName(visual.WordPresenter, displayText);
        }
        else if (visual.Control is TextBlock textBlock)
        {
            textBlock.Text = displayText;
            textBlock.FontSize = fontSize;
            textBlock.FontFamily = typography.Family;
            textBlock.FontWeight = typography.Weight;
            textBlock.Foreground = LyricsText.Foreground;
            textBlock.TextAlignment = textAlignment;
            textBlock.Opacity = opacity;
        }

        visual.Control.Margin = ResolveLineMargin(isMultiLine, isFirstLine);
    }

    private void RebuildInterludeVisual(LyricsInterlude interlude, TimeSpan position)
    {
        CompleteTransition();
        _activeLineVisuals.Clear();
        _backgroundFadeTargets.Clear();
        _lineMotions.Clear();
        _isShowingActiveLines = false;
        _isShowingInterlude = true;
        _displayedStatusText = string.Empty;
        _displayedStatusOpacity = -1;
        _back.Children.Clear();
        _back.Spacing = 1;

        var dots = new InterludeDotsPresenter
        {
            Foreground = LyricsText.Foreground,
            FontSize = LyricsText.FontSize,
            HorizontalAlignment = ResolveInterludeHorizontalAlignment(interlude.IsNextDuet),
            StartTime = interlude.StartTime,
            EndTime = interlude.EndTime,
            Position = position
        };
        _interludeDots = dots;
        _back.Children.Add(dots);
        StartTransition();
    }

    private bool GetDocumentHasDuet()
    {
        lock (_syncLock)
        {
            return _currentLyrics != null &&
                   LyricsLayoutMetrics.DocumentHasDuet(_currentLyrics.Lines);
        }
    }

    private HorizontalAlignment ResolveInterludeHorizontalAlignment(bool isNextDuet) =>
        isNextDuet
            ? HorizontalAlignment.Right
            : GetDocumentHasDuet()
                ? HorizontalAlignment.Left
                : HorizontalAlignment.Center;

    private bool IsWordLyricsEnabled => _pluginSettings?.IsWordLyricsEnabled ?? true;

    private bool IsLyricsInterludeAnimationEnabled =>
        _pluginSettings?.IsLyricsInterludeAnimationEnabled ?? true;

    private bool IsLyricsTransitionEnabled =>
        _pluginSettings?.IsLyricsTransitionEnabled ?? true;

    private void ApplyWordLyricsAnimationSettings(WordLyricsPresenter presenter)
    {
        presenter.IsWordLiftEnabled = _pluginSettings?.IsWordLyricsLiftEnabled ?? true;
        presenter.IsWordEmphasisEnabled = _pluginSettings?.IsWordLyricsEmphasisEnabled ?? true;
        presenter.IsWordEmphasisGlowEnabled = _pluginSettings?.IsWordLyricsEmphasisGlowEnabled ?? true;
        presenter.IsWordEdgeFeatherEnabled = _pluginSettings?.IsWordLyricsEdgeFeatherEnabled ?? true;
    }

    private void UpdateRenderCadence()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(UpdateRenderCadence);
            return;
        }

        bool wordMode;
        bool hasLyrics;
        bool isInterludeAnimationActive;
        lock (_syncLock)
        {
            wordMode = _isWordMode && IsWordLyricsEnabled;
            hasLyrics = _currentLyrics is { Lines.Count: > 0 };
            isInterludeAnimationActive = _isInterludeAnimationActive;
        }

        var playing = _clock.IsPlaying;
        _lyricsTimer.Interval = (wordMode || isInterludeAnimationActive) && playing
            ? TimeSpan.FromSeconds(1d / Settings.RenderFrameRate)
            : LineRenderInterval;
        if (_isLoaded && hasLyrics && playing)
        {
            if (!_lyricsTimer.IsEnabled)
            {
                _lyricsTimer.Start();
            }
        }
        else
        {
            _lyricsTimer.Stop();
        }
    }

    private void ClearLyrics(string status)
    {
        Interlocked.Increment(ref _searchVersion);
        CancelCurrentSearch();
        _lastTitle = null;
        _lastArtist = null;
        _clock.Reset();

        lock (_syncLock)
        {
            _currentLyrics = null;
            _activeLineIndices = [];
            _isWordMode = false;
            _isInterludeAnimationActive = false;
        }
        UpdateRenderCadence();

        Dispatcher.UIThread.Post(() =>
        {
            if (!_isLoaded)
            {
                return;
            }

            ClearActiveLineVisuals();
            ClearFixedLyricsContentWidth();
        });

        SetStatus(status);
    }

    private void SetStatus(string text)
    {
        _lastStatusText = text;
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!_isLoaded || Settings == null)
            {
                return;
            }

            _isCurrentTextStatus = true;
            SetTextCore(GetVisibleText(text, isStatusText: true), isStatusText: true);
        });
    }

    private void ClearActiveLineVisuals(bool resetActiveLineIndices = true)
    {
        CompleteTransition();
        _front.Children.Clear();
        _back.Children.Clear();
        _activeLineVisuals.Clear();
        _backgroundFadeTargets.Clear();
        _lineMotions.Clear();
        _interludeDots = null;
        _isShowingInterlude = false;
        _isShowingActiveLines = false;
        _displayedStatusText = string.Empty;
        _displayedStatusOpacity = -1;
        if (resetActiveLineIndices)
        {
            lock (_syncLock)
            {
                _activeLineIndices = [];
            }
        }
    }

    private void ApplyCurrentDisplaySettings()
    {
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!_isLoaded || Settings == null)
            {
                return;
            }

            if (_isCurrentTextStatus)
            {
                SetTextCore(GetVisibleText(_lastStatusText, isStatusText: true), isStatusText: true);
                return;
            }

            UpdateEmptyVisibility();
        });
    }

    private string GetVisibleText(string text, bool isStatusText)
    {
        return isStatusText && !Settings.IsShowStatusText ? string.Empty : text;
    }

    private void SetTextCore(string text, bool isStatusText)
    {
        var targetOpacity = isStatusText ? 0.72 : 1.0;
        if (_isCurrentTextStatus &&
            !_isShowingActiveLines &&
            !_isShowingInterlude &&
            string.Equals(_displayedStatusText, text, StringComparison.Ordinal) &&
            Math.Abs(_displayedStatusOpacity - targetOpacity) < 0.001)
        {
            UpdateEmptyVisibility();
            return;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            // 空状态不应留下空白层；下一帧歌词会过渡进入。
            ClearActiveLineVisuals();
            UpdateEmptyVisibility();
            return;
        }

        CompleteTransition();
        _activeLineVisuals.Clear();
        _backgroundFadeTargets.Clear();
        _lineMotions.Clear();
        _interludeDots = null;
        _isShowingInterlude = false;
        _isShowingActiveLines = false;
        _displayedStatusText = text;
        _displayedStatusOpacity = targetOpacity;
        lock (_syncLock)
        {
            _activeLineIndices = [];
        }
        _back.Children.Clear();
        _back.Spacing = 1;
        _back.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = LyricsText.FontSize,
            Foreground = LyricsText.Foreground,
            Opacity = targetOpacity,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        });
        StartTransition();
        UpdateEmptyVisibility();
    }

    private void StartTransition()
    {
        var oldLayer = _front;
        var newLayer = _back;
        var oldTransform = (TranslateTransform)oldLayer.RenderTransform!;
        var newTransform = (TranslateTransform)newLayer.RenderTransform!;

        _front = newLayer;
        _back = oldLayer;
        _backgroundOnlyFade = false;
        _lineMotions.Clear();

        if (!IsLyricsTransitionEnabled)
        {
            SettleBackgroundFadeTargets();
            CompleteTransition();
            return;
        }

        var offset = Math.Max(20, LyricsText.FontSize * 1.5);
        oldLayer.Opacity = oldLayer.Children.Count == 0 ? 0 : 1;
        oldTransform.Y = 0;
        newLayer.Opacity = 0;
        newTransform.Y = offset;
        newLayer.IsVisible = true;
        oldLayer.IsVisible = true;

        _transition = new TransitionState(
            oldLayer,
            oldTransform,
            newLayer,
            newTransform,
            Environment.TickCount64,
            offset);
        _transitionTimer.Start();
    }

    private void TransitionTimer_OnTick(object? sender, EventArgs e)
    {
        if (_lineMotions.Count > 0)
        {
            TickLineMotions();
            if (_lineMotions.Count == 0 && _transition == null && !_backgroundOnlyFade)
            {
                _transitionTimer.Stop();
            }

            if (_transition == null && !_backgroundOnlyFade)
            {
                return;
            }
        }

        if (_backgroundOnlyFade)
        {
            var backgroundElapsed = Environment.TickCount64 - _backgroundOnlyFadeStartedAt;
            var backgroundProgress = Math.Clamp(
                (backgroundElapsed - BackgroundTransitionDelayMs) / BackgroundTransitionDurationMs,
                0,
                1);
            var backgroundEased = backgroundProgress <= 0
                ? 0
                : 1 - Math.Pow(1 - backgroundProgress, 4);
            foreach (var (control, targetOpacity) in _backgroundFadeTargets)
            {
                control.Opacity = targetOpacity * backgroundEased;
            }

            if (backgroundProgress >= 1)
            {
                CompleteTransition();
            }

            return;
        }

        var transition = _transition;
        if (transition == null)
        {
            return;
        }

        var elapsedMs = Environment.TickCount64 - transition.StartedAtTick;
        var progress = Math.Clamp((elapsedMs - TransitionDelayMs) / TransitionDurationMs, 0, 1);
        var eased = 1 - Math.Pow(1 - progress, 3);
        transition.OldLayer.Opacity = 1 - eased;
        transition.OldTransform.Y = -transition.Offset * eased;
        transition.NewLayer.Opacity = eased;
        transition.NewTransform.Y = transition.Offset * (1 - eased);

        var fullBackgroundProgress = Math.Clamp(
            (elapsedMs - BackgroundTransitionDelayMs) / BackgroundTransitionDurationMs,
            0,
            1);
        var fullBackgroundEased = fullBackgroundProgress <= 0
            ? 0
            : 1 - Math.Pow(1 - fullBackgroundProgress, 4);
        foreach (var (control, targetOpacity) in _backgroundFadeTargets)
        {
            control.Opacity = targetOpacity * fullBackgroundEased;
        }

        if (progress >= 1 && fullBackgroundProgress >= 1)
        {
            CompleteTransition();
        }
    }

    private void TickLineMotions()
    {
        var now = Environment.TickCount64;
        for (var i = _lineMotions.Count - 1; i >= 0; i--)
        {
            var motion = _lineMotions[i];
            var progress = Math.Clamp(
                (now - motion.StartedAtTick - motion.DelayMs) / motion.DurationMs,
                0,
                1);
            var eased = progress <= 0
                ? 0
                : 1 - Math.Pow(1 - progress, motion.IsBackgroundStyle ? 4 : 3);
            motion.Control.Opacity = motion.FromOpacity + ((motion.ToOpacity - motion.FromOpacity) * eased);
            motion.Transform.Y = motion.FromY + ((motion.ToY - motion.FromY) * eased);
            if (progress < 1)
            {
                continue;
            }

            motion.Control.Opacity = motion.ToOpacity;
            motion.Transform.Y = motion.ToY;
            if (motion.RemoveWhenDone)
            {
                if (motion.RemoveFromExitLayer)
                {
                    _exitLayer.Children.Remove(motion.Control);
                }
                else
                {
                    _front.Children.Remove(motion.Control);
                    _back.Children.Remove(motion.Control);
                }
            }

            _lineMotions.RemoveAt(i);
        }
    }

    private void FinishLineMotions(bool removeExiting, bool settleRemaining)
    {
        foreach (var motion in _lineMotions)
        {
            if (motion.RemoveWhenDone && removeExiting)
            {
                if (motion.RemoveFromExitLayer)
                {
                    _exitLayer.Children.Remove(motion.Control);
                }
                else
                {
                    _front.Children.Remove(motion.Control);
                    _back.Children.Remove(motion.Control);
                }

                continue;
            }

            if (settleRemaining)
            {
                motion.Control.Opacity = motion.ToOpacity;
                motion.Transform.Y = motion.ToY;
            }
        }

        _lineMotions.Clear();
    }

    private static TranslateTransform EnsureLineTransform(Control control)
    {
        if (control.RenderTransform is TranslateTransform existing)
        {
            return existing;
        }

        var transform = new TranslateTransform();
        control.RenderTransform = transform;
        return transform;
    }

    private void StartBackgroundOnlyFade()
    {
        _backgroundOnlyFade = true;
        _backgroundOnlyFadeStartedAt = Environment.TickCount64;
        _transition = null;
        _transitionTimer.Start();
    }

    private void CompleteFullFrameTransitionOnly()
    {
        _transitionTimer.Stop();
        _transition = null;
        _backgroundOnlyFade = false;
        _front.IsVisible = true;
        _front.Opacity = 1;
        ((TranslateTransform)_front.RenderTransform!).Y = 0;
        SettleBackgroundFadeTargets();
        _backgroundFadeTargets.Clear();
        _back.Children.Clear();
        _back.IsVisible = false;
        _back.Opacity = 0;
        ((TranslateTransform)_back.RenderTransform!).Y = 0;
    }

    private void CompleteTransition()
    {
        FinishLineMotions(removeExiting: true, settleRemaining: true);
        CompleteFullFrameTransitionOnly();
        ClearExitLayer();
    }

    private void SettleBackgroundFadeTargets()
    {
        foreach (var (control, targetOpacity) in _backgroundFadeTargets)
        {
            control.Opacity = targetOpacity;
        }
    }

    private void CancelCurrentSearch()
    {
        var searchCts = Interlocked.Exchange(ref _searchCts, null);
        CancelSearch(searchCts);
    }

    private static void CancelSearch(CancellationTokenSource? searchCts)
    {
        if (searchCts == null)
        {
            return;
        }

        try
        {
            searchCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void UpdateEmptyVisibility()
    {
        var hasText = _front.Children.Count > 0 ||
                      _exitLayer.Children.Count > 0 ||
                      (_transition != null && _back.Children.Count > 0);

        // 状态文本（等待媒体信息、未找到歌词、来源已禁用等）不算内容：
        // 开启「无内容时隐藏」后仅在存在歌词文档时显示，避免状态文本撑开组件。
        // 以歌词文档而非当前帧是否有可视行为准，防止歌词行间隙误隐藏。
        bool hasLyrics;
        lock (_syncLock)
        {
            hasLyrics = _currentLyrics is { Lines.Count: > 0 };
        }

        LyricsGrid.IsVisible = !Settings.IsHideWhenEmpty || (hasText && hasLyrics);
    }

    private void SetInterludeAnimationActive(bool isActive)
    {
        var changed = false;
        lock (_syncLock)
        {
            if (_isInterludeAnimationActive != isActive)
            {
                _isInterludeAnimationActive = isActive;
                changed = true;
            }
        }

        if (changed)
        {
            UpdateRenderCadence();
        }
    }

    private sealed class ActiveLineVisual
    {
        public ActiveLineVisual(
            int lineIndex,
            Control control,
            WordLyricsPresenter? wordPresenter,
            double targetOpacity,
            bool isBackground)
        {
            LineIndex = lineIndex;
            Control = control;
            WordPresenter = wordPresenter;
            TargetOpacity = targetOpacity;
            IsBackground = isBackground;
        }

        public int LineIndex { get; }
        public Control Control { get; }
        public WordLyricsPresenter? WordPresenter { get; }
        public double TargetOpacity { get; set; }
        public bool IsBackground { get; }
    }

    private sealed record LineFirstFrame(
        double Y,
        double Height,
        double Width,
        double Opacity,
        double TargetOpacity,
        double FontSize);

    private sealed record PlannedLineState(
        int LineIndex,
        int Order,
        LineLayoutItem Item,
        double TargetFontSize,
        double TargetOpacity,
        TextAlignment TextAlignment,
        bool IsMultiLine,
        bool IsBackground);

    /// <summary>
    /// 一条待渲染的活跃行及其经纵向适配后的最终字号。
    /// </summary>
    private sealed record LineLayoutItem(LyricsLineSelection Selection, double FontSize);

    private sealed record LineMotion(
        Control Control,
        double FromOpacity,
        double ToOpacity,
        double FromY,
        double ToY,
        double DelayMs,
        double DurationMs,
        bool RemoveWhenDone,
        long StartedAtTick,
        TranslateTransform Transform,
        bool IsBackgroundStyle,
        bool RemoveFromExitLayer = false);

    private sealed record TransitionState(
        StackPanel OldLayer,
        TranslateTransform OldTransform,
        StackPanel NewLayer,
        TranslateTransform NewTransform,
        long StartedAtTick,
        double Offset);
}

internal sealed class LyricsSearchSkipTracker
{
    private readonly object _syncRoot = new();
    private string? _sourceApp;
    private string? _reason;

    public bool TryRegister(string sourceApp, string reason)
    {
        lock (_syncRoot)
        {
            if (string.Equals(_sourceApp, sourceApp, StringComparison.Ordinal) &&
                string.Equals(_reason, reason, StringComparison.Ordinal))
            {
                return false;
            }

            _sourceApp = sourceApp;
            _reason = reason;
            return true;
        }
    }

    public void Reset()
    {
        lock (_syncRoot)
        {
            _sourceApp = null;
            _reason = null;
        }
    }
}
