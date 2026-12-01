using MediaIsland.Services.Media;
using MediaIsland.Services.Media.Platform;
using MediaIsland.Services.Media.Playback;
using MediaIsland.Tests.MediaLink;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MediaIsland.Tests.Media;

/// <summary>
/// 播放控制服务是行动与平台控制器之间的唯一接缝：解析控制器、按能力位拦截、归类结果。
/// 平台差异不在这里——换平台只改 <see cref="IMediaPlatformProvider.PlaybackController"/>。
/// </summary>
public sealed class MediaPlaybackControlTests
{
    [Fact]
    public async Task Execute_PassesCommandToController()
    {
        var controller = new StubController();
        var service = Create(controller, out _);

        var result = await service.ExecuteAsync(MediaPlaybackCommand.Next);

        Assert.Equal(MediaPlaybackCommandStatus.Succeeded, result.Status);
        Assert.Equal([MediaPlaybackCommand.Next], controller.Commands);
    }

    [Fact]
    public async Task Execute_WithoutController_ReportsNotSupported()
    {
        var service = Create(controller: null, out var controllerCalls);

        var result = await service.ExecuteAsync(MediaPlaybackCommand.Play);

        Assert.Equal(MediaPlaybackCommandStatus.NotSupported, result.Status);
        Assert.Equal(0, controllerCalls.Count);
    }

    [Fact]
    public async Task Execute_WithoutAnyProvider_ReportsNotSupportedWithoutThrowing()
    {
        // 宿主尚未选出平台提供程序时，Resolver 会抛 InvalidOperationException。
        var service = CreateWithoutProviders();

        var result = await service.ExecuteAsync(MediaPlaybackCommand.Play);

        Assert.Equal(MediaPlaybackCommandStatus.NotSupported, result.Status);
    }

    [Fact]
    public async Task Execute_WhenControllerThrows_ReportsFailed()
    {
        var controller = new StubController { ThrowOnExecute = new InvalidOperationException("SMTC 炸了") };
        var service = Create(controller, out _);

        var result = await service.ExecuteAsync(MediaPlaybackCommand.Play);

        Assert.Equal(MediaPlaybackCommandStatus.Failed, result.Status);
        Assert.Equal("SMTC 炸了", result.Message);
    }

    [Fact]
    public async Task Execute_WhenCapabilityMissing_SkipsController()
    {
        var controller = new StubController { Capabilities = MediaPlaybackCapabilities.Play };
        var service = Create(controller, out _);

        var result = await service.ExecuteAsync(MediaPlaybackCommand.Previous);

        Assert.Equal(MediaPlaybackCommandStatus.NotSupported, result.Status);
        Assert.Empty(controller.Commands);
    }

    [Fact]
    public async Task Execute_PropagatesCancellation()
    {
        var controller = new StubController();
        var service = Create(controller, out _);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => service.ExecuteAsync(MediaPlaybackCommand.Play, cts.Token));
    }

    [Theory]
    [InlineData(MediaPlaybackState.Playing, MediaPlaybackCommand.Pause)]
    [InlineData(MediaPlaybackState.Paused, MediaPlaybackCommand.Play)]
    [InlineData(MediaPlaybackState.Stopped, MediaPlaybackCommand.Play)]
    [InlineData(MediaPlaybackState.Opened, MediaPlaybackCommand.Play)]
    public async Task Toggle_ChoosesCommandFromCurrentState(MediaPlaybackState state, MediaPlaybackCommand expected)
    {
        var controller = new StubController();
        var media = new FakeMediaService { CurrentMediaInfo = Info(state) };
        var service = Create(controller, out _, media);

        var result = await service.TogglePlayPauseAsync();

        Assert.Equal(MediaPlaybackCommandStatus.Succeeded, result.Status);
        Assert.Equal([expected], controller.Commands);
    }

    [Fact]
    public async Task Toggle_WithoutSession_ReportsNoSession()
    {
        var controller = new StubController();
        var media = new FakeMediaService();
        var service = Create(controller, out _, media);

        var result = await service.TogglePlayPauseAsync();

        Assert.Equal(MediaPlaybackCommandStatus.NoSession, result.Status);
        Assert.Empty(controller.Commands);
    }

    [Fact]
    public void Capabilities_ReflectControllerSupport()
    {
        var service = Create(new StubController { Capabilities = MediaPlaybackCapabilities.Play }, out _);

        Assert.Equal(MediaPlaybackCapabilities.Play, service.Capabilities);
    }

    [Fact]
    public void Capabilities_AreNoneWithoutController()
    {
        var service = Create(controller: null, out _);

        Assert.Equal(MediaPlaybackCapabilities.None, service.Capabilities);
    }

    private static MediaPlaybackControl Create(
        StubController? controller,
        out List<MediaPlaybackCommand> controllerCalls,
        IMediaService? media = null)
    {
        controllerCalls = controller?.Commands ?? [];
        var provider = new StubProvider(controller);
        var resolver = new MediaPlatformProviderResolver(
            [provider],
            NullLogger<MediaPlatformProviderResolver>.Instance);
        return new MediaPlaybackControl(
            resolver,
            media ?? new FakeMediaService(),
            NullLogger<MediaPlaybackControl>.Instance);
    }

    private static MediaPlaybackControl CreateWithoutProviders()
    {
        var resolver = new MediaPlatformProviderResolver(
            [],
            NullLogger<MediaPlatformProviderResolver>.Instance);
        return new MediaPlaybackControl(
            resolver,
            new FakeMediaService(),
            NullLogger<MediaPlaybackControl>.Instance);
    }

    private static MediaInfo Info(MediaPlaybackState state) => new(
        "test-player",
        "标题",
        "歌手",
        "专辑",
        TimeSpan.Zero,
        TimeSpan.FromMinutes(3),
        new MediaPlaybackInfo(state),
        null,
        null);

    private sealed class StubController : IMediaPlaybackController
    {
        public MediaPlaybackCapabilities Capabilities { get; set; } =
            MediaPlaybackCapabilities.Play |
            MediaPlaybackCapabilities.Pause |
            MediaPlaybackCapabilities.Next |
            MediaPlaybackCapabilities.Previous;

        public Exception? ThrowOnExecute { get; set; }

        public List<MediaPlaybackCommand> Commands { get; } = [];

        public Task<MediaPlaybackCommandResult> ExecuteAsync(
            MediaPlaybackCommand command,
            CancellationToken cancellationToken = default)
        {
            if (ThrowOnExecute != null)
            {
                throw ThrowOnExecute;
            }

            Commands.Add(command);
            return Task.FromResult(new MediaPlaybackCommandResult(MediaPlaybackCommandStatus.Succeeded));
        }
    }

    private sealed class StubProvider(IMediaPlaybackController? controller) : IMediaPlatformProvider
    {
        public string Id => "test";

        public bool IsSupported => true;

        public int Priority => 0;

        public IMediaSessionProvider SessionProvider => throw new NotSupportedException();

        public IMediaSourceInfoProvider SourceInfoProvider => throw new NotSupportedException();

        public IMediaPlaybackController? PlaybackController => controller;
    }
}
