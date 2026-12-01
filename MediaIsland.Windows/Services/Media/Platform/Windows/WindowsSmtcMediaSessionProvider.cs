using MediaIsland.Windows.Helpers;
using Microsoft.Extensions.Logging;
using Windows.Media.Control;
using WindowsMediaController;

namespace MediaIsland.Services.Media.Platform.Windows;

public sealed class WindowsSmtcMediaSessionProvider(
    ILogger<WindowsSmtcMediaSessionProvider> logger) : IMediaSessionProvider
{
    private readonly MediaManager _mediaManager = new();
    private CancellationTokenSource? _lifetimeCts;
    private CancellationTokenSource? _focusCts;

    public event EventHandler<MediaSessionSnapshotEventArgs>? FocusedSessionChanged;

    public event EventHandler<MediaSessionSnapshotEventArgs>? MediaPropertiesChanged;

    public event EventHandler<MediaSessionSnapshotEventArgs>? PlaybackChanged;

    public event EventHandler<MediaSessionSnapshotEventArgs>? TimelineChanged;

    public bool IsStarted => _mediaManager.IsStarted;

    public MediaSessionSnapshot? CurrentSnapshot { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_mediaManager.IsStarted)
        {
            return;
        }

        _mediaManager.Logger = logger;
        _mediaManager.OnAnySessionOpened += OnAnySessionOpened;
        _mediaManager.OnAnySessionClosed += OnAnySessionClosed;
        _mediaManager.OnFocusedSessionChanged += OnFocusedSessionChanged;
        _mediaManager.OnAnyPlaybackStateChanged += OnAnyPlaybackStateChanged;
        _mediaManager.OnAnyMediaPropertyChanged += OnAnyMediaPropertyChanged;
        _mediaManager.OnAnyTimelinePropertyChanged += OnAnyTimelinePropertyChanged;

        cancellationToken.ThrowIfCancellationRequested();
        _lifetimeCts = new CancellationTokenSource();
        _focusCts = new CancellationTokenSource();
        try
        {
            await _mediaManager.StartAsync();
            CurrentSnapshot = await GetCurrentSnapshotAsync(cancellationToken);
        }
        catch
        {
            _lifetimeCts.Cancel();
            _lifetimeCts.Dispose();
            _lifetimeCts = null;
            _focusCts.Cancel();
            _focusCts.Dispose();
            _focusCts = null;
            UnsubscribeFromMediaManager();
            if (_mediaManager.IsStarted)
            {
                _mediaManager.Dispose();
            }

            throw;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;
        _focusCts?.Cancel();
        _focusCts?.Dispose();
        _focusCts = null;

        UnsubscribeFromMediaManager();
        if (_mediaManager.IsStarted)
        {
            _mediaManager.Dispose();
        }

        CurrentSnapshot = null;
        return Task.CompletedTask;
    }

    private void UnsubscribeFromMediaManager()
    {
        _mediaManager.OnAnySessionOpened -= OnAnySessionOpened;
        _mediaManager.OnAnySessionClosed -= OnAnySessionClosed;
        _mediaManager.OnFocusedSessionChanged -= OnFocusedSessionChanged;
        _mediaManager.OnAnyPlaybackStateChanged -= OnAnyPlaybackStateChanged;
        _mediaManager.OnAnyMediaPropertyChanged -= OnAnyMediaPropertyChanged;
        _mediaManager.OnAnyTimelinePropertyChanged -= OnAnyTimelinePropertyChanged;
    }

    public async Task<MediaSessionSnapshot?> GetCurrentSnapshotAsync(CancellationToken cancellationToken = default)
    {
        if (!_mediaManager.IsStarted)
        {
            return null;
        }

        return await BuildSnapshotAsync(_mediaManager.GetFocusedSession(), cancellationToken);
    }

    /// <summary>
    /// Returns the focused SMTC control session for playback commands, or null when none.
    /// WinRT type stays inside the Windows assembly only.
    /// </summary>
    public GlobalSystemMediaTransportControlsSession? GetFocusedControlSession()
    {
        if (!_mediaManager.IsStarted)
        {
            return null;
        }

        try
        {
            return _mediaManager.GetFocusedSession()?.ControlSession;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "[媒体:SMTC] 解析焦点 SMTC 控制会话失败");
            return null;
        }
    }

    private async void OnAnySessionOpened(MediaManager.MediaSession session)
    {
        try
        {
            logger.LogDebug("[媒体:SMTC] SMTC 会话已打开：{SessionId}", session.Id);

            if (!IsFocusedSession(session))
            {
                return;
            }

            var snapshot = await BuildSnapshotAsync(session, CancellationToken.None);
            if (snapshot == null)
            {
                ClearUnavailableSnapshot(session, FocusedSessionChanged);
                return;
            }

            if (!IsFocusedSession(session))
            {
                return;
            }

            Publish(FocusedSessionChanged, snapshot);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[媒体:SMTC] 处理 SMTC 会话打开事件失败：{SessionId}", session.Id);
        }
    }

    private void OnAnySessionClosed(MediaManager.MediaSession session)
    {
        // Non-focused session close must not clear CurrentMediaInfo; wait for platform focus change.
        logger.LogDebug("[媒体:SMTC] SMTC 会话已关闭：{SessionId}", session.Id);
    }

    private async void OnFocusedSessionChanged(MediaManager.MediaSession session)
    {
        try
        {
            if (_lifetimeCts == null)
            {
                return;
            }

            ReplaceFocusCancellation();
            logger.LogDebug("[媒体:SMTC] SMTC 焦点会话已切换：{SessionId}", session?.Id);
            if (session == null)
            {
                CurrentSnapshot = null;
                Raise(FocusedSessionChanged, null);
                return;
            }

            if (_mediaManager.IsStarted && !IsFocusedSession(session))
            {
                return;
            }

            if (_mediaManager.IsStarted && CurrentSnapshot != null &&
                !string.Equals(CurrentSnapshot.SourceApp, session.Id, StringComparison.Ordinal))
            {
                // A failed read for a new focused session must not leave the previous song visible.
                CurrentSnapshot = null;
                Raise(FocusedSessionChanged, null);
            }

            var snapshot = await BuildSnapshotAsync(session, CancellationToken.None);
            if (snapshot == null)
            {
                ClearUnavailableSnapshot(session, FocusedSessionChanged);
                return;
            }

            if (!IsFocusedSession(session))
            {
                return;
            }

            Publish(FocusedSessionChanged, snapshot);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[媒体:SMTC] 处理 SMTC 焦点会话改变事件失败：{SessionId}", session?.Id);
        }
    }

    private void ReplaceFocusCancellation()
    {
        var replacement = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _focusCts, replacement);
        previous?.Cancel();
    }

    private void ClearUnavailableSnapshot(
        MediaManager.MediaSession session,
        EventHandler<MediaSessionSnapshotEventArgs>? handlers)
    {
        if (!IsFocusedSession(session) || CurrentSnapshot == null)
        {
            return;
        }

        // A failed read is different from a missing session, but keeping the old
        // snapshot would leave the previous song and lyrics visible indefinitely.
        CurrentSnapshot = null;
        _lastGoodSnapshot = null;
        Raise(handlers, null);
    }

    private async void OnAnyPlaybackStateChanged(
        MediaManager.MediaSession session,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo)
    {
        try
        {
            if (!IsFocusedSession(session))
            {
                return;
            }

            var snapshot = await BuildSnapshotAsync(session, CancellationToken.None, playbackInfo: playbackInfo);
            if (snapshot == null)
            {
                ClearUnavailableSnapshot(session, PlaybackChanged);
                return;
            }

            if (!IsFocusedSession(session))
            {
                return;
            }

            Publish(PlaybackChanged, snapshot);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[媒体:SMTC] 处理 SMTC 播放状态改变事件失败：{SessionId}", session.Id);
        }
    }

    private async void OnAnyMediaPropertyChanged(
        MediaManager.MediaSession session,
        GlobalSystemMediaTransportControlsSessionMediaProperties mediaProperties)
    {
        try
        {
            if (!IsFocusedSession(session))
            {
                return;
            }

            var snapshot = await BuildSnapshotAsync(session, CancellationToken.None, mediaProperties);
            if (snapshot == null)
            {
                ClearUnavailableSnapshot(session, MediaPropertiesChanged);
                return;
            }

            if (!IsFocusedSession(session))
            {
                return;
            }

            Publish(MediaPropertiesChanged, snapshot);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[媒体:SMTC] 处理 SMTC 媒体属性改变事件失败：{SessionId}", session.Id);
        }
    }

    private async void OnAnyTimelinePropertyChanged(
        MediaManager.MediaSession session,
        GlobalSystemMediaTransportControlsSessionTimelineProperties timelineProperties)
    {
        try
        {
            if (!IsFocusedSession(session))
            {
                return;
            }

            var snapshot = await BuildSnapshotAsync(session, CancellationToken.None, timelineProperties: timelineProperties);
            if (snapshot == null)
            {
                ClearUnavailableSnapshot(session, TimelineChanged);
                return;
            }

            if (!IsFocusedSession(session))
            {
                return;
            }

            Publish(TimelineChanged, snapshot);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[媒体:SMTC] 处理 SMTC 时间轴改变事件失败：{SessionId}", session.Id);
        }
    }

    private bool IsFocusedSession(MediaManager.MediaSession session)
    {
        // During MediaManager.StartAsync, open events can fire before IsStarted flips true.
        if (!_mediaManager.IsStarted)
        {
            return false;
        }

        try
        {
            return ReferenceEquals(session, _mediaManager.GetFocusedSession());
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "[媒体:SMTC] 检查焦点 SMTC 会话失败");
            return false;
        }
    }

    private async Task<MediaSessionSnapshot?> BuildSnapshotAsync(
        MediaManager.MediaSession? session,
        CancellationToken cancellationToken,
        GlobalSystemMediaTransportControlsSessionMediaProperties? mediaProperties = null,
        GlobalSystemMediaTransportControlsSessionTimelineProperties? timelineProperties = null,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo? playbackInfo = null)
    {
        if (session?.ControlSession == null)
        {
            return null;
        }

        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetimeCts?.Token ?? CancellationToken.None,
                _focusCts?.Token ?? CancellationToken.None);
            var readCancellationToken = linkedCts.Token;
            readCancellationToken.ThrowIfCancellationRequested();
            var controlSession = session.ControlSession;
            var sourceApp = controlSession.SourceAppUserModelId;
            mediaProperties ??= await TryGetMediaPropertiesAsync(
                controlSession,
                sourceApp,
                readCancellationToken,
                retryOnEmpty: HasGoodMetadataFor(sourceApp));
            var resolvedTimelineProperties = timelineProperties ?? controlSession.GetTimelineProperties();
            var resolvedPlaybackInfo = playbackInfo ?? controlSession.GetPlaybackInfo();
            var thumbnailReference = mediaProperties?.Thumbnail;
            MediaThumbnail? thumbnail = thumbnailReference == null
                ? null
                : new MediaThumbnail(async (isSourceAppSpotify, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    var bitmap = await WinRtThumbnailHelper.GetThumbnail(
                        thumbnailReference,
                        isSourceAppSpotify,
                        logger);
                    token.ThrowIfCancellationRequested();
                    return bitmap;
                });

            return new MediaSessionSnapshot(
                sourceApp,
                mediaProperties?.Title,
                mediaProperties?.Artist,
                mediaProperties?.AlbumTitle,
                resolvedTimelineProperties.Position,
                resolvedTimelineProperties.EndTime,
                new MediaPlaybackInfo(
                    MapPlaybackState(resolvedPlaybackInfo.PlaybackStatus),
                    resolvedPlaybackInfo.PlaybackRate),
                thumbnail);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[媒体:SMTC] 无法生成 SMTC 媒体会话快照：{SessionId}", session.Id);
            return null;
        }
    }

    private async Task<GlobalSystemMediaTransportControlsSessionMediaProperties> TryGetMediaPropertiesAsync(
        GlobalSystemMediaTransportControlsSession controlSession,
        string sourceApp,
        CancellationToken cancellationToken,
        bool retryOnEmpty = false)
    {
        const int maxAttempts = 3;
        Exception? lastException = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var mediaProperties = await controlSession.TryGetMediaPropertiesAsync();
                if (mediaProperties != null && (!retryOnEmpty || !IsEmptyMediaProperties(mediaProperties)))
                {
                    return mediaProperties;
                }

                lastException = mediaProperties is null
                    ? new InvalidOperationException("SMTC returned no media properties.")
                    : new InvalidOperationException("SMTC returned empty media properties.");
            }
            catch (Exception ex) when (IsIgnorableMediaPropertiesException(ex))
            {
                lastException = ex;
            }

            if (attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), cancellationToken);
            }
        }

        logger.LogWarning(lastException, "[媒体:SMTC] 重试后仍无法读取媒体属性：{SourceApp}", sourceApp);
        throw lastException ?? new InvalidOperationException("SMTC media properties could not be read.");
    }

    private bool HasGoodMetadataFor(string sourceApp)
    {
        return _lastGoodSnapshot is { } good
            && string.Equals(good.SourceApp, sourceApp, StringComparison.Ordinal)
            && !MediaSnapshotFilter.IsMetadataEmpty(good);
    }

    private static bool IsEmptyMediaProperties(
        GlobalSystemMediaTransportControlsSessionMediaProperties mediaProperties)
    {
        return string.IsNullOrWhiteSpace(mediaProperties.Title)
            && string.IsNullOrWhiteSpace(mediaProperties.Artist)
            && string.IsNullOrWhiteSpace(mediaProperties.AlbumTitle);
    }

    private static bool IsIgnorableMediaPropertiesException(Exception exception)
    {
        return exception.HResult is unchecked((int)0x800706BA) or unchecked((int)0x80070015);
    }

    private static MediaPlaybackState MapPlaybackState(GlobalSystemMediaTransportControlsSessionPlaybackStatus status)
    {
        return status switch
        {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => MediaPlaybackState.Closed,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened => MediaPlaybackState.Opened,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => MediaPlaybackState.Changing,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => MediaPlaybackState.Stopped,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => MediaPlaybackState.Playing,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => MediaPlaybackState.Paused,
            _ => MediaPlaybackState.Unknown
        };
    }

    private MediaSessionSnapshot? _lastGoodSnapshot;
    private DateTimeOffset _lastGoodAt;

    /// <summary>
    /// 发布快照。切歌/启动瞬间的 <c>Changing</c> 快照常带空曲名，在抑制窗口内拦下，
    /// 避免组件闪空白，也避免按空曲名触发一次无用的歌词搜索。
    /// 超出窗口或换了来源就照常发布。
    /// </summary>
    private void Publish(
        EventHandler<MediaSessionSnapshotEventArgs>? handlers,
        MediaSessionSnapshot snapshot)
    {
        var now = DateTimeOffset.UtcNow;
        if (MediaSnapshotFilter.ShouldSuppress(
                _lastGoodSnapshot,
                _lastGoodAt,
                snapshot,
                now,
                MediaSnapshotFilter.DefaultWindow))
        {
            logger.LogDebug("[媒体:SMTC] 忽略瞬时空元数据快照：{SourceApp}", snapshot.SourceApp);
            return;
        }

        CurrentSnapshot = snapshot;
        if (!MediaSnapshotFilter.IsMetadataEmpty(snapshot))
        {
            _lastGoodSnapshot = snapshot;
            _lastGoodAt = now;
        }

        Raise(handlers, snapshot);
    }
    private void Raise(
        EventHandler<MediaSessionSnapshotEventArgs>? handlers,
        MediaSessionSnapshot? snapshot)
    {
        handlers?.Invoke(this, new MediaSessionSnapshotEventArgs(snapshot));
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }
}
