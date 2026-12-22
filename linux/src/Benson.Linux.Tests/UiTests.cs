using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Linux.Platform.Audio;
using Benson.Linux.Platform.Vision;
using Benson.Linux.UI;
using NUnit.Framework;

namespace Benson.Linux.Tests;

public sealed class HeadlessTestApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessTestApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Builds and drives Benson's windows on Avalonia's headless platform, so UI mistakes fail on any OS.</summary>
[TestFixture]
public sealed class UiTests
{
    private HeadlessUnitTestSession? _session;
    private string _dir = string.Empty;

    [OneTimeSetUp]
    public void Start()
    {
        _session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));
        _dir = Path.Combine(Path.GetTempPath(), $"benson-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    [OneTimeTearDown]
    public void Stop()
    {
        _session?.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private Task Ui(Action action) => _session!.Dispatch(action, CancellationToken.None);

    private (AppState State, GuideModeController Guide) NewState()
    {
        string sub = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sub);
        var state = new AppState(new InMemorySecretStore(), false, Path.Combine(sub, "settings.json"), Path.Combine(sub, "events.log"));
        var vision = new LinuxScreenVisionEngine(new FakeFrameSource(), _ => []);
        var guide = new GuideModeController(state, vision, new LinuxSoundCuePlayer(null), new Benson.Core.Headless.HeadlessOverlayHost());
        return (state, guide);
    }

    private static TopBarWindow NewBar(AppState state, GuideModeController guide, Func<bool>? running = null, List<string>? submitted = null) =>
        new(state, guide,
            hasRunningTask: running ?? (() => false),
            onStop: () => { },
            onUndo: () => { },
            onResolveConfirmation: (_, _) => { },
            onResume: () => { },
            onSubmit: cmd => submitted?.Add(cmd),
            onSteer: _ => { },
            onVoiceTap: () => { },
            onEndOpenSession: () => { },
            onTypingShown: () => { });

    // Every window is exercised inside one dispatch. Between dispatches the headless test harness resets
    // services, which leaves Avalonia's font cache stale once a window has rendered text; the real app runs
    // one application instance with no such reset.
    [Test]
    public async Task Windows_BuildShowAndFollowTheState()
    {
        var (state, guide) = NewState();
        var (quietState, quietGuide) = NewState();
        await Ui(() =>
        {
            // Top bar: resting bar, typing, a confirmation, an error.
            var bar = NewBar(state, guide);
            Assert.That(bar.IsVisible, Is.True, "the resting bar shows when idle");
            Assert.That(bar.Title, Is.EqualTo("Benson"));
            bar.EnterTypingMode();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsTypingMode, Is.True);
            bar.ExitTypingMode(restoreFocus: false);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsTypingMode, Is.False);
            state.Phase = JarvisPhase.Acting;
            state.LiveStatusText = "Typing";
            state.PendingConfirmation = new PendingConfirmation("Delete 3 files", "Deleting cannot be undone", "rm a b c");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            state.PendingConfirmation = null;
            state.Phase = JarvisPhase.Error;
            state.ErrorPillLabel = "Key rejected";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsVisible, Is.True);

            // With the idle bar turned off, nothing shows until there is something to show.
            quietState.AlwaysShowCommandBar = false;
            var quiet = NewBar(quietState, quietGuide);
            Assert.That(quiet.IsVisible, Is.False);

            // Reply card follows the reply.
            var card = new ReplyCardWindow(state, () => new RectD(500, 0, 300, 44), _ => { });
            state.ShowReply("The build finished with 2 warnings.", autoHideAfter: 30, speak: false);
            card.Sync();
            Assert.That(card.IsVisible, Is.True);
            state.HideReply();
            card.Sync();
            Assert.That(card.IsVisible, Is.False);

            // Overlay draws every kind of drawing, a guide step, a confirmation spotlight and the cursor.
            var screen = bar.Screens.Primary ?? bar.Screens.All.First();
            var overlay = new OverlayWindow(screen);
            var drawings = Enum.GetValues<HUDDrawingKind>()
                .Select((k, i) => new HUDDrawing(Guid.NewGuid(), k, 100 + i * 40, 100, 300, 200, 60, 40, "label", "blue"))
                .ToList();
            Assert.That(overlay.Render(drawings, new PointD(50, 50), new GuideStepItem(Guid.NewGuid(), new RectD(10, 10, 80, 30), "Click here"), "1/3",
                new PendingConfirmation("Send", "Sends an email", "", new RectD(200, 200, 90, 30))), Is.True);
            Assert.That(overlay.Render([], null, null, string.Empty, null), Is.False);
            overlay.Show();

            // Settings opens, rebuilds and switches tabs repeatedly; windows created afterwards still work.
            var host = new SettingsHost(
                State: state,
                Secrets: new InMemorySecretStore(),
                Memory: new JarvisMemoryStore(Path.Combine(_dir, "memory.md")),
                Devices: new PulseAudioDevices(),
                PlatformSummary: () => "Session: test",
                Capabilities: () => [("Clicking and typing", "test")],
                DiagnosticsText: () => "diag",
                CopyToClipboard: _ => { },
                OpenCommandBar: () => { },
                SetListening: _ => { },
                NewSession: () => { },
                DownloadParakeet: () => { },
                RemoveParakeet: () => { },
                RetryMicrophone: () => { },
                MicFailure: () => null,
                LaunchAtLogin: () => false,
                SetLaunchAtLogin: _ => true,
                UpdatesInstallWhenIdle: true,
                InstallGnomeShortcuts: () => Task.FromResult("ok"),
                RefusedShortcuts: () => string.Empty,
                PreviewVoice: () => { },
                Quit: () => { });
            var settings = new SettingsWindow(host);
            settings.Show();
            settings.Rebuild();
            settings.Rebuild();
            for (int tab = 0; tab < 5; tab++) settings.ShowTab(tab);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            state.ProviderChoice = LLMProviderChoice.Custom;
            settings.Rebuild();
            settings.RefreshMicStatus();
            settings.RefreshVoicePack();
            settings.RefreshShortcutStatus();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(settings.IsVisible, Is.True);

            var lateOverlay = new OverlayWindow(screen);
            lateOverlay.Show();
            var lateCard = new ReplyCardWindow(state, () => null, _ => { });
            lateCard.Show();
        });
    }
}
