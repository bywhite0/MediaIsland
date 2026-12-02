using MediaIsland.Services.Media;
using MediaIsland.Services.Media.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MediaIsland.Tests.Media;

public sealed class MediaServiceTests
{
    [Fact]
    public async Task PlaybackSnapshotWithNewIdentity_IsPublishedAsMediaProperties()
    {
        var session = new StubSessionProvider
        {
            CurrentSnapshot = Snapshot("Song A", positionSeconds: 1)
        };
        using var service = CreateService(session);
        await service.StartAsync(CancellationToken.None);

        var completion = new TaskCompletionSource<MediaInfoChangedEventArgs>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        service.MediaInfoChanged += (_, args) => completion.TrySetResult(args);
        session.RaisePlayback(Snapshot("Song B", positionSeconds: 2));

        var change = await completion.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(MediaInfoChangeKind.MediaProperties, change.ChangeKind);
        Assert.Equal("Song B", change.MediaInfo?.Title);
    }

    [Fact]
    public async Task TimelineSnapshotWithSameIdentity_RemainsTimelineChange()
    {
        var session = new StubSessionProvider
        {
            CurrentSnapshot = Snapshot("Song A", positionSeconds: 1)
        };
        using var service = CreateService(session);
        await service.StartAsync(CancellationToken.None);

        var completion = new TaskCompletionSource<MediaInfoChangedEventArgs>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        service.MediaInfoChanged += (_, args) => completion.TrySetResult(args);
        session.RaiseTimeline(Snapshot("Song A", positionSeconds: 3));

        var change = await completion.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(MediaInfoChangeKind.Timeline, change.ChangeKind);
        Assert.Equal(TimeSpan.FromSeconds(3), change.MediaInfo?.Position);
    }

    [Fact]
    public async Task TimelineTiming_IsPassedThroughToLocalMediaInfo()
    {
        var timing = new MediaTimelineTiming(DateTimeOffset.UnixEpoch, TimeSpan.Zero, true, 7);
        var session = new StubSessionProvider
        {
            CurrentSnapshot = Snapshot("Song A", positionSeconds: 1) with { TimelineTiming = timing }
        };
        using var service = CreateService(session);
        await service.StartAsync(CancellationToken.None);

        Assert.Equal(timing, service.CurrentMediaInfo?.TimelineTiming);
        var completion = new TaskCompletionSource<MediaInfoChangedEventArgs>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        service.MediaInfoChanged += (_, args) => completion.TrySetResult(args);
        var updated = timing with { PositionUpdatedAt = timing.PositionUpdatedAt.AddSeconds(2), IsSingleTrackRepeat = false };
        session.RaiseTimeline(Snapshot("Song A", positionSeconds: 3) with { TimelineTiming = updated });

        var change = await completion.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(updated, change.MediaInfo?.TimelineTiming);
        Assert.Equal(TimeSpan.FromSeconds(3), change.MediaInfo?.Position);
    }

    private static MediaService CreateService(StubSessionProvider session)
    {
        var platform = new StubPlatformProvider(session);
        var resolver = new MediaPlatformProviderResolver(
            [platform],
            NullLogger<MediaPlatformProviderResolver>.Instance);
        return new MediaService(resolver, NullLogger<MediaService>.Instance);
    }

    private static MediaSessionSnapshot Snapshot(string title, int positionSeconds) => new(
        "test-player",
        title,
        "Artist",
        "Album",
        TimeSpan.FromSeconds(positionSeconds),
        TimeSpan.FromMinutes(3),
        new MediaPlaybackInfo(MediaPlaybackState.Playing),
        null);

    private sealed class StubPlatformProvider(StubSessionProvider session) : IMediaPlatformProvider
    {
        public string Id => "test";

        public bool IsSupported => true;

        public int Priority => 0;

        public IMediaSessionProvider SessionProvider => session;

        public IMediaSourceInfoProvider SourceInfoProvider => throw new NotSupportedException();

        public IMediaPlaybackController? PlaybackController => null;
    }

    private sealed class StubSessionProvider : IMediaSessionProvider
    {
        public event EventHandler<MediaSessionSnapshotEventArgs>? FocusedSessionChanged;

        public event EventHandler<MediaSessionSnapshotEventArgs>? MediaPropertiesChanged;

        public event EventHandler<MediaSessionSnapshotEventArgs>? PlaybackChanged;

        public event EventHandler<MediaSessionSnapshotEventArgs>? TimelineChanged;

        public bool IsStarted { get; private set; }

        public MediaSessionSnapshot? CurrentSnapshot { get; set; }

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            IsStarted = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            IsStarted = false;
            return Task.CompletedTask;
        }

        public Task<MediaSessionSnapshot?> GetCurrentSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CurrentSnapshot);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public void RaisePlayback(MediaSessionSnapshot snapshot)
        {
            CurrentSnapshot = snapshot;
            PlaybackChanged?.Invoke(this, new MediaSessionSnapshotEventArgs(snapshot));
        }

        public void RaiseTimeline(MediaSessionSnapshot snapshot)
        {
            CurrentSnapshot = snapshot;
            TimelineChanged?.Invoke(this, new MediaSessionSnapshotEventArgs(snapshot));
        }

        public void RaiseMediaProperties(MediaSessionSnapshot snapshot)
        {
            CurrentSnapshot = snapshot;
            MediaPropertiesChanged?.Invoke(this, new MediaSessionSnapshotEventArgs(snapshot));
        }

        public void RaiseFocusedSession(MediaSessionSnapshot? snapshot)
        {
            CurrentSnapshot = snapshot;
            FocusedSessionChanged?.Invoke(this, new MediaSessionSnapshotEventArgs(snapshot));
        }
    }
}
