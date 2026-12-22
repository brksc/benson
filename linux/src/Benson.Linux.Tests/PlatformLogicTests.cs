using System.Text.Json.Nodes;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Linux.App;
using Benson.Linux.Platform;
using Benson.Linux.Platform.Apps;
using Benson.Linux.Platform.AtSpi;
using Benson.Linux.Platform.Audio;
using Benson.Linux.Platform.Input;
using Benson.Linux.Platform.Portal;
using Benson.Linux.Platform.Security;
using Benson.Linux.Platform.Tools;
using Benson.Linux.Platform.Vision;
using NUnit.Framework;

namespace Benson.Linux.Tests;

[TestFixture]
public sealed class DesktopEntryTests
{
    private const string Firefox = """
        [Desktop Entry]
        Version=1.0
        Name=Firefox Web Browser
        Name[de]=Firefox-Webbrowser
        GenericName=Web Browser
        Exec=firefox %u
        Icon=firefox
        Terminal=false
        Type=Application
        Categories=GNOME;GTK;Network;WebBrowser;
        Keywords=Internet;WWW;Browser;Web;
        StartupWMClass=firefox

        [Desktop Action new-window]
        Name=Open a New Window
        Exec=firefox --new-window
        """;

    [Test]
    public void ParsesTheMainGroupOnly_AndIgnoresLocalizedKeys()
    {
        var e = DesktopEntries.Parse("firefox.desktop", "/usr/share/applications/firefox.desktop", Firefox)!;
        Assert.That(e.Name, Is.EqualTo("Firefox Web Browser"));
        Assert.That(e.Exec, Is.EqualTo("firefox %u"));
        Assert.That(e.StartupWmClass, Is.EqualTo("firefox"));
        Assert.That(e.Categories, Does.Contain("WebBrowser"));
        Assert.That(e.ExecutableName, Is.EqualTo("firefox"));
    }

    [Test]
    public void SkipsHiddenEntriesAndNonApplications()
    {
        Assert.That(DesktopEntries.Parse("a.desktop", "/a", "[Desktop Entry]\nType=Link\nName=X\nURL=http://x"), Is.Null);
        Assert.That(DesktopEntries.Parse("b.desktop", "/b", "[Desktop Entry]\nType=Application\nName=X\nExec=x\nHidden=true"), Is.Null);
    }

    [TestCase("firefox %u", new[] { "firefox" })]
    [TestCase("/usr/bin/code --unity-launch %F", new[] { "/usr/bin/code", "--unity-launch" })]
    [TestCase("sh -c \"echo \\\"hi there\\\" && sleep 1\"", new[] { "sh", "-c", "echo \"hi there\" && sleep 1" })]
    [TestCase("app --percent=50%%", new[] { "app", "--percent=50%" })]
    [TestCase("env GDK_BACKEND=x11 slack %U", new[] { "env", "GDK_BACKEND=x11", "slack" })]
    public void ParsesExecLines(string exec, string[] expected) =>
        Assert.That(DesktopEntries.ParseExec(exec), Is.EqualTo(expected));

    [Test]
    public void ExecutableName_SeesThroughEnvAndFlatpak()
    {
        var slack = new DesktopEntry("slack.desktop", "/x", "Slack", null, "env GDK_BACKEND=x11 /usr/bin/slack %U", null, null, [], [], false, false);
        Assert.That(slack.ExecutableName, Is.EqualTo("slack"));
        var flatpak = new DesktopEntry("org.gimp.GIMP.desktop", "/x", "GIMP", null, "/usr/bin/flatpak run --branch=stable --arch=x86_64 org.gimp.GIMP @@ %F @@", null, null, [], [], false, false);
        Assert.That(flatpak.ExecutableName, Is.EqualTo("gimp"));
    }

    private static List<DesktopEntry> Catalog() =>
    [
        DesktopEntries.Parse("firefox.desktop", "/x", Firefox)!,
        new("org.gnome.Terminal.desktop", "/x", "Terminal", null, "gnome-terminal", null, null, ["GNOME", "System", "TerminalEmulator"], [], false, false),
        new("org.gnome.Nautilus.desktop", "/x", "Files", null, "nautilus --new-window %U", null, "org.gnome.Nautilus", ["GNOME", "Utility", "FileManager"], ["folder", "manager"], false, false),
        new("code.desktop", "/x", "Visual Studio Code", "Text Editor", "/usr/share/code/code --unity-launch %F", null, "Code", ["Development"], ["vscode"], false, false),
        new("org.gnome.Calculator.desktop", "/x", "Calculator", null, "gnome-calculator", null, null, ["Utility"], [], false, false)
    ];

    [TestCase("firefox", "firefox.desktop")]
    [TestCase("Firefox Web Browser", "firefox.desktop")]
    [TestCase("vscode", "code.desktop")]
    [TestCase("visual studio", "code.desktop")]
    [TestCase("files", "org.gnome.Nautilus.desktop")]
    [TestCase("calculator", "org.gnome.Calculator.desktop")]
    public void FindsAppsBySpokenName(string query, string expectedId) =>
        Assert.That(DesktopEntries.FindBest(Catalog(), query)?.Id, Is.EqualTo(expectedId));

    [Test]
    public void DoesNotGuessForUnknownNames() =>
        Assert.That(DesktopEntries.FindBest(Catalog(), "photoshop"), Is.Null);

    [Test]
    public void TerminalAliasPicksTheDesktopsTerminal()
    {
        Assert.That(DesktopEntries.AliasCategory("Windows Terminal"), Is.EqualTo("terminal"));
        Assert.That(DesktopEntries.AliasCategory("command line"), Is.EqualTo("terminal"));
        Assert.That(DesktopEntries.AliasCategory("file explorer"), Is.EqualTo("files"));
        Assert.That(DesktopEntries.FindTerminal(Catalog(), "ubuntu:GNOME")?.Id, Is.EqualTo("org.gnome.Terminal.desktop"));
        var kde = Catalog().Append(new DesktopEntry("org.kde.konsole.desktop", "/x", "Konsole", null, "konsole", null, null, ["TerminalEmulator"], [], false, false)).ToList();
        Assert.That(DesktopEntries.FindTerminal(kde, "KDE")?.Id, Is.EqualTo("org.kde.konsole.desktop"));
    }

    [TestCase("gnome-terminal-server", "gnome-terminal-server", "Gnome-terminal-server", "Terminal")]
    [TestCase("chrome", "google-chrome", "Google-chrome", "Google Chrome")]
    [TestCase("firefox", "Navigator", "firefox", "Firefox")]
    [TestCase("keepassxc", "keepassxc", "KeePassXC", "KeePassXC")]
    public void FriendlyNamesMatchWhatThePoliciesExpect(string process, string instance, string cls, string expected) =>
        Assert.That(AppIdentity.FriendlyName(instance, cls, process, Catalog()), Is.EqualTo(expected));

    [Test]
    public void FriendlyNameFallsBackToTheDesktopEntryThenTheWindowClass()
    {
        Assert.That(AppIdentity.FriendlyName("code", "Code", "code-insiders", Catalog()), Is.EqualTo("Visual Studio Code"));
        Assert.That(AppIdentity.FriendlyName("org.gnome.Maps", "org.gnome.Maps", "gnome-maps", []), Is.EqualTo("Maps"));
    }
}

[TestFixture]
public sealed class AtspiTests
{
    [TestCase("push button", false, "Button", AtspiRoleKind.Interactive)]
    [TestCase("toggle button", false, "Button", AtspiRoleKind.Interactive)]
    [TestCase("check box", false, "CheckBox", AtspiRoleKind.Interactive)]
    [TestCase("entry", true, "Edit", AtspiRoleKind.Interactive)]
    [TestCase("password text", true, "Edit", AtspiRoleKind.Interactive)]
    [TestCase("link", false, "Hyperlink", AtspiRoleKind.Interactive)]
    [TestCase("page tab", false, "TabItem", AtspiRoleKind.Interactive)]
    [TestCase("menu item", false, "MenuItem", AtspiRoleKind.Interactive)]
    [TestCase("combo box", false, "ComboBox", AtspiRoleKind.Interactive)]
    [TestCase("label", false, "Text", AtspiRoleKind.ContentLeaf)]
    [TestCase("text", false, "Text", AtspiRoleKind.ContentLeaf)]
    [TestCase("text", true, "Edit", AtspiRoleKind.Interactive)]
    [TestCase("section", true, "Edit", AtspiRoleKind.Interactive)]
    [TestCase("panel", false, "", AtspiRoleKind.Container)]
    [TestCase("filler", false, "", AtspiRoleKind.Container)]
    [TestCase("scroll bar", false, "", AtspiRoleKind.Ignored)]
    public void ClassifiesRolesLikeUiAutomation(string role, bool editable, string expectedRole, AtspiRoleKind expectedKind)
    {
        var info = AtspiRoles.Classify(role, editable);
        Assert.That(info.Role, Is.EqualTo(expectedRole));
        Assert.That(info.Kind, Is.EqualTo(expectedKind));
    }

    [Test]
    public void SharedTargetResolverTreatsTheseRolesAsInteractive()
    {
        foreach (var role in new[] { "push button", "check box", "entry", "link", "page tab", "menu item", "combo box", "list item", "slider" })
            Assert.That(Benson.Core.Brain.TargetResolver.IsInteractive(AtspiRoles.Classify(role, false).Role), Is.True, role);
    }

    [Test]
    public void PicksThePressAction()
    {
        Assert.That(AtspiRoles.PickPressAction(["activate", "click"]), Is.EqualTo(1));
        Assert.That(AtspiRoles.PickPressAction(["jump"]), Is.EqualTo(0));
        Assert.That(AtspiRoles.PickPressAction(["customize"]), Is.EqualTo(0));
        Assert.That(AtspiRoles.PickPressAction([]), Is.EqualTo(-1));
    }

    [Test]
    public void StateBitsSpanBothWords()
    {
        ulong s = AtspiState.FromWords([(1u << AtspiState.Showing) | (1u << AtspiState.Focused), 1u << (AtspiState.ReadOnly - 32)]);
        Assert.That(AtspiState.Has(s, AtspiState.Showing), Is.True);
        Assert.That(AtspiState.Has(s, AtspiState.Focused), Is.True);
        Assert.That(AtspiState.Has(s, AtspiState.ReadOnly), Is.True);
        Assert.That(AtspiState.Has(s, AtspiState.Editable), Is.False);
    }

    [Test]
    public void RefsKnowTheNullObject()
    {
        Assert.That(new AtspiRef(":1.4", AtspiRef.NullPath).IsNull, Is.True);
        Assert.That(new AtspiRef(":1.4", "/org/a11y/atspi/accessible/12").IsNull, Is.False);
    }

    [Test]
    public void CdpTextExtraction()
    {
        Assert.That(LinuxWindowTextReader.ExtractCdpString("{\"id\":1,\"result\":{\"result\":{\"type\":\"string\",\"value\":\"Hello\"}}}"), Is.EqualTo("Hello"));
        Assert.That(LinuxWindowTextReader.ExtractCdpString("\"plain\""), Is.EqualTo("plain"));
        Assert.That(LinuxWindowTextReader.ExtractCdpString("not json"), Is.Null);
    }
}

[TestFixture]
public sealed class SessionTests
{
    private static Func<string, string?> Env(params (string K, string V)[] kv) =>
        k => kv.FirstOrDefault(p => p.K == k).V;

    [Test]
    public void DetectsX11()
    {
        var s = LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "x11"), ("DISPLAY", ":0"), ("XDG_CURRENT_DESKTOP", "ubuntu:GNOME")));
        Assert.That(s.Server, Is.EqualTo(DisplayServer.X11));
        Assert.That(s.Backend, Is.EqualTo(BackendKind.X11));
        Assert.That(s.IsGnome, Is.True);
        Assert.That(s.Describe(), Is.EqualTo("ubuntu:GNOME on X11"));
    }

    [Test]
    public void DetectsWaylandWithXWayland()
    {
        var s = LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "wayland"), ("WAYLAND_DISPLAY", "wayland-0"), ("DISPLAY", ":0"), ("XDG_CURRENT_DESKTOP", "KDE")));
        Assert.That(s.Server, Is.EqualTo(DisplayServer.Wayland));
        Assert.That(s.Backend, Is.EqualTo(BackendKind.Portal));
        Assert.That(s.HasXDisplay, Is.True);
        Assert.That(s.IsKde, Is.True);
    }

    [Test]
    public void BackendOverrideAndHeadless()
    {
        var forced = LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "wayland"), ("WAYLAND_DISPLAY", "wayland-0"), ("DISPLAY", ":0"), ("BENSON_BACKEND", "x11")));
        Assert.That(forced.Backend, Is.EqualTo(BackendKind.X11));
        var xvfb = LinuxSession.Detect(Env(("DISPLAY", ":99")));
        Assert.That(xvfb.Server, Is.EqualTo(DisplayServer.X11));
        var ssh = LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "tty")));
        Assert.That(ssh.Backend, Is.EqualTo(BackendKind.None));
    }

    [Test]
    public void InstanceCommandsFromFlags()
    {
        Assert.That(InstanceChannel.CommandForArgs(["--command-bar"]), Is.EqualTo("command-bar"));
        Assert.That(InstanceChannel.CommandForArgs(["--stop"]), Is.EqualTo("stop"));
        Assert.That(InstanceChannel.CommandForArgs(["--mcp"]), Is.Null);
        Assert.That(InstanceChannel.CommandForArgs([]), Is.Null);
    }

    [TestCase(null, ":0", "_0")]
    [TestCase(null, ":0.0", "_0")]
    [TestCase(null, "host.example:10.0", "host.example_10")]
    [TestCase(null, null, "0")]
    [TestCase("wayland-0", ":0", "wayland-0")]
    public void OneDisplayHasOneName(string? wayland, string? x11, string name) =>
        Assert.That(InstanceChannel.DisplayName(wayland, x11), Is.EqualTo(name));

    [Test]
    public void AutostartEntryQuotesThePath()
    {
        Assert.That(Autostart.QuoteExec("/home/a b/Benson"), Is.EqualTo("\"/home/a b/Benson\""));
        Assert.That(Autostart.QuoteExec("/x/$HOME`y\""), Is.EqualTo("\"/x/\\$HOME\\`y\\\"\""));
        string entry = Autostart.DesktopEntry("/opt/benson/Benson", "/opt/benson/Resources/benson.png");
        Assert.That(entry, Does.Contain("Exec=\"/opt/benson/Benson\""));
        Assert.That(entry, Does.Contain("Type=Application"));
        var parsed = DesktopEntries.Parse("benson.desktop", "/x", entry);
        Assert.That(parsed, Is.Not.Null);
        Assert.That(DesktopEntries.ParseExec(parsed!.Exec), Is.EqualTo(new[] { "/opt/benson/Benson" }));
    }

    [Test]
    public void FirstRunDefaultsAvoidDesktopShortcutsAndAddKeyringApps()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"benson-linux-defaults-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var state = new AppState(new Benson.Core.Security.InMemorySecretStore(), false, Path.Combine(dir, "s.json"), Path.Combine(dir, "e.log"));
            LinuxDefaults.ApplyFirstRun(state);
            Assert.That(state.CommandBarHotkey, Is.EqualTo(CommandBarHotkey.CtrlShiftSpace));
            Assert.That(state.ExcludedPrivacyApps, Does.Contain("Passwords and Keys"));
            Assert.That(state.ExcludedPrivacyApps, Does.Contain("KeePassXC"));
            Assert.That(state.ExcludedPrivacyApps, Does.Not.Contain("Windows Security"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Test]
    public void EnvironmentKeyIsOnlyForTheChosenProvider()
    {
        Func<string, string?> env = k => k switch { "BENSON_API_KEY" => "sk-test", "BENSON_PROVIDER" => "openai", _ => null };
        Assert.That(LinuxSecretStore.EnvironmentKey(SecretAccount.OpenAI, env), Is.EqualTo("sk-test"));
        Assert.That(LinuxSecretStore.EnvironmentKey(SecretAccount.Anthropic, env), Is.Null);
        Assert.That(LinuxSecretStore.EnvironmentKey(SecretAccount.Anthropic, _ => null), Is.Null);
    }

    [Test]
    public void SecretServiceItemsAreTaggedForBenson()
    {
        var attrs = SecretServiceStore.Attributes(SecretAccount.Anthropic);
        Assert.That(attrs["service"], Is.EqualTo(Benson.Core.BensonInfo.ServiceId));
        Assert.That(attrs["account"], Is.EqualTo("Anthropic"));
        Assert.That(SecretServiceStore.Attributes(SecretAccount.Jev, "test.service")["service"], Is.EqualTo("test.service"));
    }
}

[TestFixture]
public sealed class ToolsTests
{
    [Test]
    public void ShellEnvironmentNeverCarriesKeys()
    {
        Func<string, string?> env = k => k switch
        {
            "HOME" => "/home/u",
            "DISPLAY" => ":0",
            "BENSON_API_KEY" => "sk-secret",
            "ANTHROPIC_API_KEY" => "sk-ant",
            "DBUS_SESSION_BUS_ADDRESS" => "unix:path=/run/user/1000/bus",
            _ => null
        };
        var e = LinuxSystemToolsEngine.SanitizedShellEnvironment(env);
        Assert.That(e.Values, Has.None.Contains("sk-"));
        Assert.That(e["HOME"], Is.EqualTo("/home/u"));
        Assert.That(e["DISPLAY"], Is.EqualTo(":0"));
        Assert.That(e.ContainsKey("DBUS_SESSION_BUS_ADDRESS"), Is.True);
        Assert.That(ProcessRunner.PrivateVariables, Does.Contain("BENSON_API_KEY"));
    }

    [TestCase("youtube.com", "https://youtube.com/")]
    [TestCase("http://example.org/a?b=1", "http://example.org/a?b=1")]
    public void NormalizesWebUrls(string raw, string expected)
    {
        Assert.That(LinuxSystemToolsEngine.TryNormalizeHttpUrl(raw, out var n), Is.True);
        Assert.That(n, Is.EqualTo(expected));
    }

    [TestCase("file:///etc/passwd")]
    [TestCase("https://user:pw@example.com")]
    [TestCase("javascript:alert(1)")]
    [TestCase("")]
    public void RejectsUnsafeUrls(string raw) =>
        Assert.That(LinuxSystemToolsEngine.TryNormalizeHttpUrl(raw, out _), Is.False);

    [TestCase("google-chrome.desktop", "Google Chrome")]
    [TestCase("firefox_firefox.desktop", "Firefox")]
    [TestCase("chromium_chromium.desktop", "Chromium")]
    [TestCase("brave-browser.desktop", "Brave Browser")]
    public void DefaultBrowserNames(string id, string expected) =>
        Assert.That(LinuxSystemToolsEngine.BrowserNameForDesktopId(id, []), Is.EqualTo(expected));

    [Test]
    public void RecorderUsesX11GrabWithEvenSizes()
    {
        var args = LinuxScreenRecorder.FfmpegArguments(":0", new RectD(0, 0, 1366, 767), "/tmp/out.mp4");
        Assert.That(args, Does.Contain("x11grab"));
        Assert.That(args, Does.Contain("1366x766"));
        Assert.That(args, Does.Contain(":0+0,0"));
        Assert.That(args[^1], Is.EqualTo("/tmp/out.mp4"));
        Assert.That(LinuxScreenRecorder.DefaultOutputPath(new DateTime(2026, 1, 2, 3, 4, 5)), Does.EndWith("Benson Recording 2026-01-02 03.04.05.mp4"));
    }
}

[TestFixture]
public sealed class AudioAndOcrTests
{
    private const string Sources = """
        Source #52
        	State: SUSPENDED
        	Name: alsa_output.pci-0000_00_1f.3.analog-stereo.monitor
        	Description: Monitor of Built-in Audio Analog Stereo
        	Monitor of Sink: alsa_output.pci-0000_00_1f.3.analog-stereo
        	Properties:
        		device.class = "monitor"
        Source #53
        	State: RUNNING
        	Name: alsa_input.pci-0000_00_1f.3.analog-stereo
        	Description: Built-in Audio Analog Stereo
        	Monitor of Sink: n/a
        	Properties:
        		device.bus = "pci"
        		device.form_factor = "internal"
        		device.class = "sound"
        Source #60
        	State: SUSPENDED
        	Name: bluez_input.AA_BB_CC_DD_EE_FF.0
        	Description: Headset Microphone
        	Monitor of Sink: n/a
        	Properties:
        		device.bus = "bluetooth"
        		device.form_factor = "headset"
        """;

    [Test]
    public void ParsesPactlSources_SkippingMonitors()
    {
        var list = PulseAudioDevices.ParseSources(Sources, "bluez_input.AA_BB_CC_DD_EE_FF.0");
        Assert.That(list.Select(d => d.Name), Is.EqualTo(new[] { "Built-in Audio Analog Stereo", "Headset Microphone" }));
        Assert.That(list[0].IsBuiltIn, Is.True);
        Assert.That(list[0].IsBluetooth, Is.False);
        Assert.That(list[1].IsBluetooth, Is.True);
        Assert.That(list[1].IsDefault, Is.True);
        Assert.That(PulseAudioDevices.ParseDefaultSourceFromInfo("Server Name: PulseAudio (on PipeWire 1.0.5)\nDefault Source: alsa_input.x\n"), Is.EqualTo("alsa_input.x"));
    }

    [Test]
    public void ParsesTesseractTsvIntoNormalizedLines()
    {
        const string tsv = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n" +
                           "1\t1\t0\t0\t0\t0\t0\t0\t200\t100\t-1\t\n" +
                           "5\t1\t1\t1\t1\t1\t10\t20\t40\t10\t95.5\tSave\n" +
                           "5\t1\t1\t1\t1\t2\t60\t20\t40\t10\t90\tfile\n" +
                           "5\t1\t2\t1\t1\t1\t10\t60\t50\t12\t10\tnoise\n" +
                           "5\t1\t3\t1\t1\t1\t100\t80\t50\t10\t88\tOK\n";
        var lines = TesseractOcr.ParseTsv(tsv, 200, 100);
        Assert.That(lines.Select(l => l.Text), Is.EqualTo(new[] { "Save file", "OK" }));
        Assert.That(lines[0].NormalizedBounds.X, Is.EqualTo(0.05).Within(1e-9));
        Assert.That(lines[0].NormalizedBounds.Width, Is.EqualTo(0.45).Within(1e-9));
        Assert.That(lines[0].Words, Has.Count.EqualTo(2));
        Assert.That(lines[0].Confidence, Is.InRange(0.9f, 0.95f));
    }

    [Test]
    public void ChimesAreShortQuietAndNonEmpty()
    {
        foreach (var cue in Enum.GetValues<SoundCue>())
        {
            var pcm = LinuxSoundCuePlayer.Synthesize(cue);
            Assert.That(pcm.Length, Is.InRange(2_000, 24_000));
            Assert.That(pcm.Max(s => Math.Abs((int)s)), Is.InRange(1_000, 8_000));
        }
    }
}

[TestFixture]
public sealed class PortalAndShortcutTests
{
    [Test]
    public void RequestPathFollowsThePortalRule() =>
        Assert.That(PortalRequests.RequestPath(":1.42", "benson7"), Is.EqualTo("/org/freedesktop/portal/desktop/request/1_42/benson7"));

    [Test]
    public void PortalTriggerSyntax()
    {
        Assert.That(PortalShortcutsMonitor.PortalTrigger(new HotkeyBinding(HotkeyId.CommandBar, KeySyms.Space, true, false, true, false)), Is.EqualTo("CTRL+SHIFT+space"));
        Assert.That(PortalShortcutsMonitor.PortalTrigger(new HotkeyBinding(HotkeyId.Abort, KeySyms.Escape, false, true, false, false)), Is.EqualTo("ALT+Escape"));
    }

    [Test]
    public void GnomeShortcutListKeepsExistingEntriesAndAddsBensonOnce()
    {
        Assert.That(GnomeShortcuts.ParseList("@as []"), Is.Empty);
        var existing = GnomeShortcuts.ParseList("['/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/custom0/']");
        var list = GnomeShortcuts.WithBensonEntries(existing);
        Assert.That(list[0], Does.EndWith("custom0/"));
        Assert.That(list, Has.Count.EqualTo(3));
        Assert.That(GnomeShortcuts.WithBensonEntries(list), Has.Count.EqualTo(3));
        string formatted = GnomeShortcuts.FormatList(list);
        Assert.That(GnomeShortcuts.ParseList(formatted), Is.EqualTo(list));
        Assert.That(formatted, Does.StartWith("['/org/gnome"));
    }
}

[TestFixture]
public sealed class LinuxPromptTests
{
    [Test]
    public void LinuxPromptNamesLinuxKeysAndStaysLean()
    {
        string p = Benson.Core.Networking.JarvisPrompts.SystemPrompt;
        Assert.That(p, Does.Contain("Linux desktop agent"));
        Assert.That(p, Does.Contain("Super"));
        Assert.That(p, Does.Contain("Ctrl+Shift+V"));
        Assert.That(p, Does.Contain("AT-SPI"));
        Assert.That(p, Does.Not.Contain("Windows"));
        Assert.That(p, Does.Not.Contain("\u2014"));
        Assert.That(p, Does.Not.Contain("\u2013"));
        Assert.That(p, Does.Contain("check its current state"));
        Assert.That(p.Length, Is.LessThanOrEqualTo(2500));
        Assert.That(Benson.Core.Networking.JarvisPrompts.ExecuteBatchToolDescription, Does.Contain("Linux"));
        Assert.That(Benson.Core.Networking.JarvisPrompts.GetExecuteBatchSchemaNode().ToJsonString(), Does.Not.Contain("UIA"));
    }

    [Test]
    public void McpServerIdentifiesAsLinux()
    {
        Assert.That(Benson.Core.MCP.JarvisMcpServer.ServerName, Is.EqualTo("benson-linux"));
        string snippet = Benson.Core.MCP.JarvisMcpServer.McpConfigSnippet("/opt/benson/Benson");
        var node = JsonNode.Parse(snippet)!;
        Assert.That(node["mcpServers"]!["benson"]!["command"]!.GetValue<string>(), Is.EqualTo("/opt/benson/Benson"));
    }
}
