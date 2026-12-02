using Avalonia.Media.Imaging;
using MediaIsland.Services.Media.Platform;
using Microsoft.Extensions.Logging;

namespace MediaIsland.Services.Media;

public sealed class MediaService(
    MediaPlatformProviderResolver providerResolver,
    ILogger<MediaService> logger) : IMediaService, IDisposable
{
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private IMediaSessionProvider? _sessionProvider;
    private bool _isStarted;
    private bool _disposed;

    public event EventHandler<MediaInfoChangedEventArgs>? MediaInfoChanged;

    public MediaInfo? CurrentMediaInfo { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await EnsureStartedAsync(cancellationToken);
    }

    public async Task EnsureStartedAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            if (_isStarted)
            {
                return;
            }

            var platformProvider = providerResolver.Resolve();
            _sessionProvider = platformProvider.SessionProvider;
            _sessionProvider.FocusedSessionChanged += OnFocusedSessionChanged;
            _sessionProvider.MediaPropertiesChanged += OnMediaPropertiesChanged;
            _sessionProvider.PlaybackChanged += OnPlaybackChanged;
            _sessionProvider.TimelineChanged += OnTimelineChanged;

            await _sessionProvider.StartAsync(cancellationToken);
            _isStarted = true;

            var snapshot = await _sessionProvider.GetCurrentSnapshotAsync(cancellationToken);
            await RefreshCurrentMediaInfoAsync(snapshot, MediaInfoChangeKind.CurrentSession, cancellationToken);
        }
        catch
        {
            if (_sessionProvider != null)
            {
                Unsubscribe(_sessionProvider);
            }

            _sessionProvider = null;
            _isStarted = false;
            throw;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            if (!_isStarted || _sessionProvider == null)
            {
                return;
            }

            Unsubscribe(_sessionProvider);
            await _sessionProvider.StopAsync(cancellationToken);
            _sessionProvider = null;
            _isStarted = false;
            CurrentMediaInfo = null;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void OnFocusedSessionChanged(object? sender, MediaSessionSnapshotEventArgs e)
    {
        _ = RefreshCurrentMediaInfoAsync(e.Snapshot, MediaInfoChangeKind.CurrentSession, CancellationToken.None);
    }

    private void OnMediaPropertiesChanged(object? sender, MediaSessionSnapshotEventArgs e)
    {
        _ = RefreshCurrentMediaInfoAsync(e.Snapshot, MediaInfoChangeKind.MediaProperties, CancellationToken.None);
    }

    private void OnPlaybackChanged(object? sender, MediaSessionSnapshotEventArgs e)
    {
        _ = RefreshCurrentMediaInfoAsync(e.Snapshot, MediaInfoChangeKind.Playback, CancellationToken.None);
    }

    private void OnTimelineChanged(object? sender, MediaSessionSnapshotEventArgs e)
    {
        _ = RefreshCurrentMediaInfoAsync(e.Snapshot, MediaInfoChangeKind.Timeline, CancellationToken.None);
    }

    private async Task RefreshCurrentMediaInfoAsync(
        MediaSessionSnapshot? snapshot,
        MediaInfoChangeKind changeKind,
        CancellationToken cancellationToken)
    {
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            var previous = CurrentMediaInfo;
            var effectiveChangeKind = GetEffectiveChangeKind(previous, snapshot, changeKind);
            CurrentMediaInfo = snapshot == null
                ? null
                : await CreateMediaInfoAsync(snapshot, previous, effectiveChangeKind, cancellationToken);

            RaiseMediaInfoChanged(new MediaInfoChangedEventArgs(CurrentMediaInfo, effectiveChangeKind));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[媒体] 刷新媒体信息失败");
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static MediaInfoChangeKind GetEffectiveChangeKind(
        MediaInfo? previous,
        MediaSessionSnapshot? snapshot,
        MediaInfoChangeKind changeKind)
    {
        if (snapshot == null || changeKind is MediaInfoChangeKind.CurrentSession or MediaInfoChangeKind.MediaProperties)
        {
            return changeKind;
        }

        // Some SMTC sources lose MediaPropertiesChanged during a track switch. If the
        // next playback/timeline snapshot carries a different identity, consumers must
        // run their media-property refresh path as well.
        if (previous == null || !IsSameMediaIdentity(previous, snapshot))
        {
            return MediaInfoChangeKind.MediaProperties;
        }

        return changeKind;
    }

    private static async Task<MediaInfo> CreateMediaInfoAsync(
        MediaSessionSnapshot snapshot,
        MediaInfo? previous,
        MediaInfoChangeKind changeKind,
        CancellationToken cancellationToken)
    {
        var thumbnail = await ResolveThumbnailAsync(snapshot, previous, changeKind, cancellationToken);

        return new MediaInfo(
            snapshot.SourceApp,
            snapshot.Title,
            snapshot.Artist,
            snapshot.AlbumTitle,
            snapshot.Position,
            snapshot.Duration,
            snapshot.PlaybackInfo,
            thumbnail,
            snapshot.Thumbnail)
        {
            TimelineTiming = snapshot.TimelineTiming
        };
    }

    private static async Task<Bitmap?> ResolveThumbnailAsync(
        MediaSessionSnapshot snapshot,
        MediaInfo? previous,
        MediaInfoChangeKind changeKind,
        CancellationToken cancellationToken)
    {
        if (snapshot.Thumbnail == null)
        {
            return null;
        }

        // Timeline/playback ticks do not change artwork. Reuse the previous bitmap so SMTC
        // position updates do not re-open and re-decode the cover stream every time.
        if (changeKind is MediaInfoChangeKind.Timeline or MediaInfoChangeKind.Playback
            && previous?.Thumbnail != null
            && IsSameMediaIdentity(previous, snapshot))
        {
            return previous.Thumbnail;
        }

        return await snapshot.Thumbnail.LoadBitmapAsync(false, cancellationToken);
    }

    private static bool IsSameMediaIdentity(MediaInfo previous, MediaSessionSnapshot snapshot)
    {
        return string.Equals(previous.SourceApp, snapshot.SourceApp, StringComparison.Ordinal)
            && string.Equals(previous.Title, snapshot.Title, StringComparison.Ordinal)
            && string.Equals(previous.Artist, snapshot.Artist, StringComparison.Ordinal)
            && string.Equals(previous.AlbumTitle, snapshot.AlbumTitle, StringComparison.Ordinal);
    }

    private void RaiseMediaInfoChanged(MediaInfoChangedEventArgs args)
    {
        var handlers = MediaInfoChanged;
        if (handlers == null)
        {
            return;
        }

        // Isolate component failures so one subscriber cannot stop other UI consumers.
        foreach (EventHandler<MediaInfoChangedEventArgs> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[媒体] 媒体服务的订阅方处理失败");
            }
        }
    }

    private void Unsubscribe(IMediaSessionProvider sessionProvider)
    {
        sessionProvider.FocusedSessionChanged -= OnFocusedSessionChanged;
        sessionProvider.MediaPropertiesChanged -= OnMediaPropertiesChanged;
        sessionProvider.PlaybackChanged -= OnPlaybackChanged;
        sessionProvider.TimelineChanged -= OnTimelineChanged;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_sessionProvider != null)
        {
            Unsubscribe(_sessionProvider);
        }

        _lifecycleLock.Dispose();
        _refreshLock.Dispose();
    }
}
