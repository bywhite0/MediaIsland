using MediaIsland.Services.Media;

namespace MediaIsland.Services.Lyrics;

public sealed class LyricsPlaybackClock
{
    private static readonly DateTimeOffset WinRtEpoch = new(1601, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private TimeSpan _basePosition;
    private long _baseTimestamp;
    private bool _isPlaying;
    private double _playbackRate = 1.0;

    private Track? _track;
    private DateTimeOffset? _lastPositionUpdatedAt;
    private TimeSpan? _lastReportedPosition;
    private bool _awaitingTrackTimeline;
    private TimeSpan _start;
    private TimeSpan _end;
    private bool _repeatTrack;

    public LyricsPlaybackClock() : this(TimeProvider.System) { }

    internal LyricsPlaybackClock(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        _baseTimestamp = timeProvider.GetTimestamp();
    }

    public void Update(MediaInfo info)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetTimestamp();
            var playing = info.PlaybackInfo.PlaybackState == MediaPlaybackState.Playing;
            var playbackRate = info.PlaybackInfo.PlaybackRate.GetValueOrDefault(1);

            if (info.TimelineTiming is not { } timeline)
            {
                // 外部媒体在进入组件前已补偿位置采样延迟，沿用原来的位置与外推方式。
                ResetTimeline();
                _basePosition = info.Position;
            }
            else
            {
                UpdateLocalTimeline(info, timeline, now);
            }

            _baseTimestamp = now;
            _isPlaying = playing;
            _playbackRate = double.IsFinite(playbackRate) && playbackRate > 0 ? playbackRate : 1;
        }
    }

    private void UpdateLocalTimeline(MediaInfo info, MediaTimelineTiming timeline, long now)
    {
        var track = new Track(timeline.SessionInstanceId, info.SourceApp, info.Title, info.Artist, info.AlbumTitle);
        var sameSession = _track is { } previous && previous.Session == track.Session && previous.Source == track.Source;
        var sameTrack = _track == track;
        if (!sameSession)
        {
            _lastPositionUpdatedAt = null;
        }

        var updatedAt = timeline.PositionUpdatedAt;
        var start = timeline.StartPosition > TimeSpan.Zero ? timeline.StartPosition : TimeSpan.Zero;
        var hasRange = info.Duration > start;
        var hasTimestamp = updatedAt > WinRtEpoch && updatedAt <= _timeProvider.GetUtcNow();
        // Windows 也会给空时间轴加时间戳。没有时长的零位置只有在已知这首曲目曾提供
        // 有效位置、且时长本来就未知时，才可能是有效 seek，而不是时间轴临时被清空。
        var usablePosition = info.Position > TimeSpan.Zero || info.Position == TimeSpan.Zero &&
            (hasRange || (sameTrack && _end == TimeSpan.Zero && _lastReportedPosition > TimeSpan.Zero));
        var newerTimestamp = hasTimestamp && usablePosition &&
            (_lastPositionUpdatedAt is null || updatedAt > _lastPositionUpdatedAt);
        // 没有可用时间戳的来源仍可用变化的非零位置，但重复或默认的零值不代表 seek。
        var changedUnstampedPosition = !hasTimestamp && _lastPositionUpdatedAt is null &&
            info.Position > TimeSpan.Zero && (!sameSession || info.Position != _lastReportedPosition);
        var hasNewPosition = newerTimestamp || changedUnstampedPosition;

        // 状态和位置是独立更新的。先用旧状态结算进度，再应用新状态，暂停期间不计入外推。
        // 用 UTC 时间戳识别位置样本，不用墙钟差补偿播放时间：样本可能来自暂停期间。
        _basePosition = hasNewPosition ? info.Position : sameTrack ? GetPositionAt(now) : TimeSpan.Zero;
        if (newerTimestamp)
        {
            _lastPositionUpdatedAt = updatedAt;
        }
        if (hasNewPosition || !sameSession)
        {
            _lastReportedPosition = info.Position;
        }

        // 换歌有时先于时间轴刷新，后续重复样本也不能把上一首的曲尾带过去。
        _awaitingTrackTimeline = sameSession && !hasNewPosition && (!sameTrack || _awaitingTrackTimeline);
        if (!sameTrack)
        {
            _start = _end = TimeSpan.Zero;
        }
        // 同一首曲目的瞬时空快照也不应抹掉已知边界。迟到的有效时长可以单独更新。
        if (!_awaitingTrackTimeline && hasRange &&
            (!hasTimestamp || _lastPositionUpdatedAt is null || updatedAt >= _lastPositionUpdatedAt))
        {
            _start = start;
            _end = info.Duration;
        }
        _repeatTrack = timeline.IsSingleTrackRepeat;
        _track = track;
    }

    public void Reset()
    {
        lock (_gate)
        {
            _basePosition = TimeSpan.Zero;
            _baseTimestamp = _timeProvider.GetTimestamp();
            _isPlaying = false;
            _playbackRate = 1;
            ResetTimeline();
        }
    }

    private void ResetTimeline()
    {
        _track = null;
        _lastPositionUpdatedAt = null;
        _lastReportedPosition = null;
        _awaitingTrackTimeline = false;
        _start = _end = TimeSpan.Zero;
        _repeatTrack = false;
    }

    public TimeSpan GetCurrentPosition()
    {
        lock (_gate)
        {
            return GetPositionAt(_timeProvider.GetTimestamp());
        }
    }

    private TimeSpan GetPositionAt(long now)
    {
        var elapsed = _isPlaying ? _timeProvider.GetElapsedTime(_baseTimestamp, now).Ticks : 0;
        var position = Math.Max(_basePosition.Ticks, _start.Ticks) + Math.Max(0, elapsed) * _playbackRate;
        if (!double.IsFinite(position))
        {
            return _end > _start ? _end : TimeSpan.MaxValue;
        }

        if (_end > _start && position >= _end.Ticks)
        {
            // 无显式单曲循环（或暂停、停止）只停在曲尾；缺时长则没有可推算的循环边界。
            if (!_isPlaying || !_repeatTrack)
            {
                return _end;
            }

            position = _start.Ticks + (position - _start.Ticks) % (_end - _start).Ticks;
        }

        return position >= long.MaxValue ? TimeSpan.MaxValue : TimeSpan.FromTicks((long)position);
    }

    public bool IsPlaying
    {
        get
        {
            lock (_gate)
            {
                return _isPlaying;
            }
        }
    }

    private readonly record struct Track(long Session, string Source, string? Title, string? Artist, string? Album);
}
