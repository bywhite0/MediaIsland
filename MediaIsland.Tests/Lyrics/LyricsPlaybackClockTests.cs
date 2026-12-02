using MediaIsland.Services.Lyrics;
using MediaIsland.Services.Lyrics.Models;
using MediaIsland.Services.Media;
using Xunit;

namespace MediaIsland.Tests.Lyrics;

public sealed class LyricsPlaybackClockTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 60)]
    [InlineData(8, 60)]
    public void StateOnlyPauseAndResume_KeepExtrapolatedPosition(int position, int end)
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        var initial = Snapshot(time, position, end);
        clock.Update(initial);
        time.Advance(3);

        clock.Update(WithState(initial, MediaPlaybackState.Paused));
        Assert.False(clock.IsPlaying);
        Assert.Equal(Sec(position + 3), clock.GetCurrentPosition());

        time.Advance(20);
        Assert.Equal(Sec(position + 3), clock.GetCurrentPosition());
        clock.Update(initial);
        Assert.True(clock.IsPlaying);
        time.Advance(.5);
        Assert.Equal(Sec(position + 3.5), clock.GetCurrentPosition());
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 60)]
    [InlineData(30, 60)]
    public void NewSeekSample_OverridesFrozenPositionIncludingZero(int destination, int end)
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        var initial = Snapshot(time, 40, end);
        clock.Update(initial);
        time.Advance(1);
        clock.Update(WithState(initial, MediaPlaybackState.Paused));
        Assert.Equal(Sec(41), clock.GetCurrentPosition());

        time.Advance(5);
        clock.Update(Snapshot(time, destination, end, state: MediaPlaybackState.Paused));
        Assert.Equal(Sec(destination), clock.GetCurrentPosition());
        time.Advance(30);
        clock.Update(initial); // 恢复事件先到，仍带 seek 前的旧位置。
        time.Advance(.5);
        Assert.Equal(Sec(destination + .5), clock.GetCurrentPosition());
    }

    [Fact]
    public void StampedEmptyTimeline_DoesNotResetWorkingClockOrDiscardDuration()
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        clock.Update(Snapshot(time, 8, 12));
        time.Advance(1);
        clock.Update(Snapshot(time, 0, 0));
        Assert.Equal(Sec(9), clock.GetCurrentPosition());
        time.Advance(1);
        clock.Update(Snapshot(time, 0, 0));
        Assert.Equal(Sec(10), clock.GetCurrentPosition());
        time.Advance(4);
        Assert.Equal(Sec(12), clock.GetCurrentPosition());
    }

    [Fact]
    public void MissingTimestamp_AllowsChangedNonzeroPositionButNotStaleZero()
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        var unstamped = Snapshot(time, 8, 60, stamp: default(DateTimeOffset));
        clock.Update(unstamped);
        time.Advance(3);
        clock.Update(unstamped);
        clock.Update(WithState(unstamped with { Position = TimeSpan.Zero }, MediaPlaybackState.Paused));
        Assert.Equal(Sec(11), clock.GetCurrentPosition());
        clock.Update(unstamped with { Position = Sec(4) });
        Assert.Equal(Sec(4), clock.GetCurrentPosition());
    }

    [Fact]
    public void OldPositionAndRange_DoNotOverwriteNewSample()
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        var old = Snapshot(time, 8, 19);
        clock.Update(old);
        time.Advance(3);
        clock.Update(Snapshot(time, 23, 60));
        time.Advance(1);
        clock.Update(WithState(old, MediaPlaybackState.Paused));
        Assert.Equal(Sec(24), clock.GetCurrentPosition());
    }

    [Fact]
    public void ChangingTracks_DoesNotReusePriorRangeOnDuplicateSample()
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        var old = Snapshot(time, 8, 9, repeat: true);
        clock.Update(old);
        var newTrack = old with { Title = "Next" };
        clock.Update(newTrack);
        Assert.Equal(TimeSpan.Zero, clock.GetCurrentPosition());
        time.Advance(10);
        clock.Update(newTrack);
        Assert.Equal(Sec(10), clock.GetCurrentPosition());
        clock.Update(Snapshot(time, 2, 60, title: "Next"));
        Assert.Equal(Sec(2), clock.GetCurrentPosition());
    }

    [Fact]
    public void RecreatedSessionWithSameTrack_UsesItsOwnTimeline()
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        clock.Update(Snapshot(time, 30, 60));
        time.Advance(1);
        clock.Update(Snapshot(time, 1, 60, session: 2, stamp: time.GetUtcNow().AddSeconds(-5)));
        Assert.Equal(Sec(1), clock.GetCurrentPosition());
    }

    [Fact]
    public void ExplicitTrackRepeat_WrapsAtBoundaryAndAcceptsNextRealSample()
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        clock.Update(Snapshot(time, 8, 9, repeat: true));
        time.Advance(.999);
        Assert.Equal(Sec(8.999), clock.GetCurrentPosition());
        time.Advance(.001);
        Assert.Equal(TimeSpan.Zero, clock.GetCurrentPosition());
        time.Advance(18.25);
        Assert.Equal(Sec(.25), clock.GetCurrentPosition());

        clock.Update(Snapshot(time, .45, 9, repeat: true));
        Assert.Equal(Sec(.45), clock.GetCurrentPosition());
        time.Advance(.5);
        Assert.Equal(Sec(.95), clock.GetCurrentPosition());
    }

    [Fact]
    public void RepeatHonorsNonzeroStartAndCanBeDisabledWithoutRebasingToOldPosition()
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        var initial = Snapshot(time, 9, 10, repeat: true, start: 2);
        clock.Update(initial);
        time.Advance(1.5);
        Assert.Equal(Sec(2.5), clock.GetCurrentPosition());
        var timing = initial.TimelineTiming!.Value with { IsSingleTrackRepeat = false };
        clock.Update(initial with { TimelineTiming = timing });
        Assert.Equal(Sec(2.5), clock.GetCurrentPosition());
        time.Advance(20);
        Assert.Equal(Sec(10), clock.GetCurrentPosition());
    }

    [Fact]
    public void LateDurationIsAppliedEvenIfThePositionTimestampIsUnchanged()
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        var initial = Snapshot(time, 6, 0, repeat: true);
        clock.Update(initial);
        time.Advance(2);
        clock.Update(initial with { Duration = Sec(9) });
        Assert.Equal(Sec(8), clock.GetCurrentPosition());
        time.Advance(1.5);
        Assert.Equal(Sec(.5), clock.GetCurrentPosition());
    }

    [Theory]
    [InlineData(true, 0, 11)]  // 无时长，不能推断循环点。
    [InlineData(false, 9, 9)]  // 非单曲循环，仅停在曲尾。
    public void RepeatRequiresBothModeAndValidDuration(bool repeat, int end, int expected)
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        clock.Update(Snapshot(time, 8, end, repeat));
        time.Advance(3);
        Assert.Equal(Sec(expected), clock.GetCurrentPosition());
    }

    [Fact]
    public void PausedRepeat_StaysAtReportedEndUntilPlaybackResumes()
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        clock.Update(Snapshot(time, 9, 9, repeat: true, state: MediaPlaybackState.Paused));
        time.Advance(2);
        Assert.Equal(Sec(9), clock.GetCurrentPosition());
    }

    [Fact]
    public void LoopReselectsLyricsAndStopsSelectingTheTailBeforeTheFirstLine()
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        var document = new LyricsDocument(new(null, null, null, Sec(9)),
            [new(Sec(.5), Sec(4), "first", []), new(Sec(7), Sec(9), "last", [])],
            LyricsSyncMode.Line, LyricsSourceId.LocalFile, "test", LyricsFormat.Lrc);
        clock.Update(Snapshot(time, 8, 9, repeat: true));
        Assert.Equal("last", Assert.Single(LyricsLineSelector.SelectActive(document, clock.GetCurrentPosition())).Line.Text);
        time.Advance(1.25);
        Assert.Empty(LyricsLineSelector.SelectActive(document, clock.GetCurrentPosition()));
        time.Advance(.5);
        Assert.Equal("first", Assert.Single(LyricsLineSelector.SelectActive(document, clock.GetCurrentPosition())).Line.Text);
    }

    [Fact]
    public void ExternalSnapshot_KeepsLegacyPositionAndClearsLocalRepeatState()
    {
        var time = new TestTimeProvider();
        var clock = new LyricsPlaybackClock(time);
        var local = Snapshot(time, 8, 9, repeat: true);
        clock.Update(local);
        time.Advance(1.5);
        Assert.Equal(Sec(.5), clock.GetCurrentPosition());
        clock.Update(local with { TimelineTiming = null, Position = Sec(8.5) });
        time.Advance(1);
        Assert.Equal(Sec(9.5), clock.GetCurrentPosition());
        clock.Update(local);
        Assert.Equal(Sec(8), clock.GetCurrentPosition());
    }

    private static MediaInfo Snapshot(TestTimeProvider time, double position, double end, bool repeat = false,
        int start = 0, MediaPlaybackState state = MediaPlaybackState.Playing, string title = "Track", long session = 1,
        DateTimeOffset? stamp = null) => new("Player", title, "Artist", "Album", Sec(position), Sec(end), new(state), null, null)
    {
        TimelineTiming = new MediaTimelineTiming(stamp ?? time.GetUtcNow(), Sec(start), repeat, session)
    };

    private static MediaInfo WithState(MediaInfo snapshot, MediaPlaybackState state) =>
        snapshot with { PlaybackInfo = snapshot.PlaybackInfo with { PlaybackState = state } };

    private static TimeSpan Sec(double seconds) => TimeSpan.FromSeconds(seconds);

    private sealed class TestTimeProvider : TimeProvider
    {
        private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public override DateTimeOffset GetUtcNow() => Epoch.AddTicks(_ticks);
        public void Advance(double seconds) => _ticks += Sec(seconds).Ticks;
    }
}
