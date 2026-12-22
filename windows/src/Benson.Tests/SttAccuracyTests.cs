using System.Net;
using System.Net.Http;
using System.Text;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class SttAccuracyTests
{
    [Test]
    public void SttAudioHelpers_SoftClip_LinearBelowKneeAndBoundedAbove()
    {
        Assert.That(SttAudioHelpers.SoftClip(0.0f), Is.EqualTo(0.0f));
        Assert.That(SttAudioHelpers.SoftClip(0.5f), Is.EqualTo(0.5f));
        Assert.That(SttAudioHelpers.SoftClip(0.85f), Is.EqualTo(0.85f));
        Assert.That(SttAudioHelpers.SoftClip(-0.85f), Is.EqualTo(-0.85f));

        float pos = SttAudioHelpers.SoftClip(1.0f);
        float neg = SttAudioHelpers.SoftClip(-1.0f);
        float huge = SttAudioHelpers.SoftClip(100.0f);

        Assert.That(pos, Is.GreaterThan(0.85f).And.LessThan(1.0f));
        Assert.That(neg, Is.EqualTo(-pos).Within(1e-5f));
        Assert.That(huge, Is.GreaterThanOrEqualTo(pos).And.LessThanOrEqualTo(1.0f));
    }

    [Test]
    public void SttAudioHelpers_RobustAgc_IgnoresSingleSampleClickAndSkipsSilence()
    {
        var silence = new short[4_000];
        var silenceOut = SttAudioHelpers.NormalizePcm16k(silence);
        Assert.That(silenceOut, Is.SameAs(silence));

        var pcm = new short[4_000];
        for (int i = 0; i < pcm.Length; i++)
            pcm[i] = (short)((i & 1) == 0 ? 600 : -600);
        pcm[100] = short.MaxValue; // single-sample click spike

        var boosted = SttAudioHelpers.NormalizePcm16k(pcm);
        Assert.That(Math.Abs((int)boosted[500]), Is.GreaterThan(3_000));
        Assert.That(boosted[100], Is.InRange((short)27_800, short.MaxValue));

        var cloudBoosted = CloudSttClient.NormalizePcm16kForStt(pcm);
        Assert.That(Math.Abs((int)cloudBoosted[500]), Is.GreaterThan(3_000));

        var parakeet = SttAudioHelpers.PrepareParakeetAudio(pcm);
        Assert.That(parakeet.Length, Is.EqualTo(18_400));
        Assert.That(MathF.Abs(parakeet[500]), Is.GreaterThan(0.09f));
        Assert.That(MathF.Abs(parakeet[100]), Is.LessThanOrEqualTo(1.0f));
        Assert.That(parakeet[^1], Is.EqualTo(0.0f));

        var longPcm = new short[260_000];
        Array.Fill(longPcm, (short)1_000);
        var capped = SttAudioHelpers.PrepareParakeetAudio(longPcm, minSampleCount: 18_400, trailingSilenceSamples: 1_600, maxSampleCount: 240_000);
        Assert.That(capped.Length, Is.EqualTo(240_000));
        Assert.That(capped[^1], Is.EqualTo(0.0f));
        Assert.That(capped[^1_600], Is.EqualTo(0.0f));
    }

    [Test]
    public void SttAudioHelpers_SileroVad_ThresholdsAndChunkNormalization()
    {
        Assert.That(SttAudioHelpers.SileroDefaultThreshold, Is.EqualTo(0.32f).Within(1e-6f));
        Assert.That(SttAudioHelpers.SileroNegativeThresholdOffset, Is.EqualTo(0.15f).Within(1e-6f));
        Assert.That(SttAudioHelpers.SileroExitThreshold, Is.EqualTo(0.17f).Within(1e-6f));
        Assert.That(SttAudioHelpers.SileroSplitSilenceThreshold, Is.EqualTo(0.25f).Within(1e-6f));

        var quiet = new float[512];
        for (int i = 0; i < quiet.Length; i++)
            quiet[i] = (i & 1) == 0 ? 0.01f : -0.01f;
        var normQuiet = SttAudioHelpers.NormalizeChunkForVad(quiet);
        Assert.That(MathF.Abs(normQuiet[0]), Is.EqualTo(0.06f).Within(1e-5f));

        var silence = new float[512];
        Array.Fill(silence, 0.0005f);
        Assert.That(SttAudioHelpers.NormalizeChunkForVad(silence), Is.SameAs(silence));

        var loud = new float[512];
        Array.Fill(loud, 0.25f);
        Assert.That(SttAudioHelpers.NormalizeChunkForVad(loud), Is.SameAs(loud));
    }

    [Test]
    public void CloudSttClient_VocabularyExtraction_And_PrivacySafeContextPrompt()
    {
        const string memory =
            "IBM NASA API CPU Monday Redacted User sk-ant-api03-1234567890abcdef1234 " +
            "Kenvero Zephyr Quantum Solaris Meridian Cobalt Aurora Nimbus Horizon Vertex Overflow ExtraWord.";

        var terms = CloudSttClient.ExtractVocabularyStrings("benson", memory, "PowerPoint", maxTerms: 36);
        Assert.That(terms.Count, Is.LessThanOrEqualTo(36));
        Assert.That(terms, Does.Contain("Benson"));
        Assert.That(terms, Does.Contain("bensen"));
        Assert.That(terms, Does.Contain("PowerPoint"));
        Assert.That(terms, Does.Contain("Kenvero"));
        Assert.That(terms, Does.Contain("Vertex"));
        Assert.That(terms, Does.Contain("GitHub"));
        Assert.That(terms, Does.Not.Contain("Overflow"));
        Assert.That(terms, Does.Not.Contain("IBM"));
        Assert.That(terms, Does.Not.Contain("NASA"));
        Assert.That(terms, Does.Not.Contain("API"));
        Assert.That(terms, Does.Not.Contain("CPU"));
        Assert.That(terms, Does.Not.Contain("Monday"));
        Assert.That(terms, Does.Not.Contain("Redacted"));
        Assert.That(terms.Any(t => t.Contains("sk-ant", StringComparison.OrdinalIgnoreCase)), Is.False);

        var excluded = PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps);
        Assert.That(WakeAndSttController.ResolveSafeFrontmostApp("1Password", "1Password.exe", 99_999, true, excluded), Is.Null);
        Assert.That(WakeAndSttController.ResolveSafeFrontmostApp("Bitwarden", "Bitwarden.exe", 99_999, true, excluded), Is.Null);
        Assert.That(WakeAndSttController.ResolveSafeFrontmostApp("Windows Security", "SecHealthUI.exe", 99_999, true, excluded), Is.Null);
        Assert.That(WakeAndSttController.ResolveSafeFrontmostApp("Benson", "Benson.exe", 99_999, true, excluded), Is.Null);
        Assert.That(WakeAndSttController.ResolveSafeFrontmostApp("Host", "host.exe", Environment.ProcessId, true, excluded), Is.Null);
        Assert.That(WakeAndSttController.ResolveSafeFrontmostApp("PowerPoint", "POWERPNT.EXE", 99_999, true, excluded), Is.EqualTo("PowerPoint"));

        string safePrompt = CloudSttClient.BuildContextPrompt("benson", memory, "PowerPoint");
        Assert.That(safePrompt.Length, Is.LessThanOrEqualTo(460));
        Assert.That(safePrompt, Does.Contain("Windows assistant"));
        Assert.That(safePrompt, Does.Contain("Active app: PowerPoint."));
        Assert.That(safePrompt, Does.Not.Contain("sk-ant"));

        string? blockedApp = WakeAndSttController.ResolveSafeFrontmostApp("1Password", "1Password.exe", 99_999, true, excluded);
        string blockedPrompt = CloudSttClient.BuildContextPrompt("benson", memory, blockedApp);
        Assert.That(blockedPrompt.Length, Is.LessThanOrEqualTo(460));
        Assert.That(blockedPrompt, Does.Not.Contain("Active app:"));
        Assert.That(blockedPrompt, Does.Not.Contain("1Password"));
    }

    [Test]
    public async Task CloudSttClient_TranscribeAsync_RoutesGroqAndIncludesContextPrompt()
    {
        var handler = new CaptureHttpHandler("""{"text":"open notes"}""");
        using var http = new HttpClient(handler);
        var client = new CloudSttClient(http);
        var pcm = new short[3_200];
        Array.Fill(pcm, (short)2_000);

        var result = await client.TranscribeAsync(
            pcm,
            STTProviderMode.Groq,
            "gsk_test_key",
            wakeWord: "benson",
            contextPrompt: "Voice command for benson. Active app: Obsidian.");

        Assert.That(result, Is.Not.Null);
        Assert.That(result!.Value.Text, Is.EqualTo("open notes"));
        Assert.That(handler.LastUri?.AbsoluteUri, Is.EqualTo("https://api.groq.com/openai/v1/audio/transcriptions"));
        Assert.That(handler.LastAuthHeader, Is.EqualTo("Bearer gsk_test_key"));
        Assert.That(handler.LastBodyAscii, Does.Contain("whisper-large-v3-turbo"));
        Assert.That(handler.LastBodyAscii, Does.Contain("Active app: Obsidian."));
    }

    [Test]
    public void SttMode_GroqMetadata_And_AppStatePersistence()
    {
        Assert.That(STTProviderMode.Groq.ShortLabel(), Is.EqualTo("Groq"));
        Assert.That(STTProviderMode.Groq.IsCloud(), Is.True);
        Assert.That(STTProviderMode.OpenAI.IsCloud(), Is.True);
        Assert.That(STTProviderMode.Earlybird.IsCloud(), Is.False);
        Assert.That(STTProviderMode.Parakeet.IsCloud(), Is.False);
        Assert.That(STTProviderMode.WindowsLocal.IsCloud(), Is.False);
        Assert.That(STTProviderMode.Groq.CloudModelId(), Is.EqualTo("whisper-large-v3-turbo"));
        Assert.That(STTProviderMode.Groq.CloudEndpointUri()?.AbsoluteUri, Is.EqualTo("https://api.groq.com/openai/v1/audio/transcriptions"));
        Assert.That(STTProviderMode.OpenAI.CloudModelId(), Is.EqualTo("gpt-4o-mini-transcribe"));
        Assert.That(STTProviderMode.WindowsLocal.UsesEarlybirdTriggerWhenAvailable(), Is.False);
        Assert.That(STTProviderMode.Earlybird.UsesEarlybirdTriggerWhenAvailable(), Is.True);
        Assert.That(STTProviderMode.Parakeet.UsesEarlybirdTriggerWhenAvailable(), Is.True);
        Assert.That(STTProviderMode.OpenAI.UsesEarlybirdTriggerWhenAvailable(), Is.True);
        Assert.That(STTProviderMode.Groq.UsesEarlybirdTriggerWhenAvailable(), Is.True);
        Assert.That(SecretAccount.Groq.KeyName(), Is.EqualTo("groq_api_key"));

        string dir = Path.Combine(Path.GetTempPath(), $"benson-stt-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string settingsPath = Path.Combine(dir, "settings.json");
            string freshPath = Path.Combine(dir, "fresh.json");
            string logPath = Path.Combine(dir, "events.log");
            var secrets = new InMemorySecretStore();

            var s1 = new AppState(secrets, earlybirdAvailable: true, settingsPath: settingsPath, eventsLogPath: logPath);
            Assert.That(s1.SttMode, Is.EqualTo(STTProviderMode.Earlybird));
            Assert.That(s1.HasGroqKey, Is.False);

            s1.SttMode = STTProviderMode.Groq;
            secrets.Save("gsk_dummy", SecretAccount.Groq);
            s1.RefreshSecretStatus();
            Assert.That(s1.HasGroqKey, Is.True);

            var s2 = new AppState(secrets, earlybirdAvailable: true, settingsPath: settingsPath, eventsLogPath: logPath);
            Assert.That(s2.SttMode, Is.EqualTo(STTProviderMode.Groq));
            Assert.That(s2.HasGroqKey, Is.True);

            s2.SttMode = STTProviderMode.WindowsLocal;
            var s3 = new AppState(secrets, earlybirdAvailable: true, settingsPath: settingsPath, eventsLogPath: logPath);
            Assert.That(s3.SttMode, Is.EqualTo(STTProviderMode.WindowsLocal));

            var freshNoEb = new AppState(secrets, earlybirdAvailable: false, settingsPath: freshPath, eventsLogPath: logPath);
            Assert.That(freshNoEb.SttMode, Is.EqualTo(STTProviderMode.WindowsLocal));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Test]
    public void WakeWordMatcher_BensonVariantsAndPostWakeNearMisses()
    {
        string[] expectedVariants = ["benson's", "benson", "bensen", "bensin", "bentsen", "bentson"];
        string[] expectedNearMisses =
        [
            "penson", "vincent", "bensen", "bensin", "bentsen", "bentson", "bensons", "jensen", "hanson",
            "incent", "enson", "ensen", "inson", "venson", "vinson", "menson", "fenson"
        ];

        Assert.That(WakeWordMatcher.WakeWordVariantsFor("benson"), Is.EqualTo(expectedVariants));
        Assert.That(WakeWordMatcher.PhoneticWakeNearMissesFor("benson"), Is.EqualTo(expectedNearMisses));

        foreach (string v in expectedVariants)
            Assert.That(WakeWordMatcher.MatchesWakeToken(v, "benson", includeNearMisses: false), Is.True, $"Variant missed: {v}");

        foreach (string nm in new[] { "penson", "vincent", "jensen", "hanson" })
        {
            Assert.That(WakeWordMatcher.MatchesWakeToken(nm, "benson", includeNearMisses: false), Is.False, $"Should not open-air match: {nm}");
            Assert.That(WakeWordMatcher.MatchesWakeToken(nm, "benson", includeNearMisses: true), Is.True, $"Near-miss missed: {nm}");
        }

        Assert.That(CloudSttClient.CleanCloudTranscript("Bensin, open Chrome", "benson"), Is.EqualTo("open Chrome"));
    }

    [Test]
    public void V054_WakeRecallBiasAndCursorThisGuard()
    {
        Assert.That(WakeWordMatcher.MatchesWakeToken("pensen", "benson"), Is.True);
        Assert.That(WakeWordMatcher.ExtractAfterWakeWord("check my pension plan", "benson"), Is.Null);
        Assert.That(WakeWordMatcher.ExtractAfterWakeWord("hey incent", "benson"), Is.EqualTo(string.Empty));
        Assert.That(WakeWordMatcher.ExtractAfterWakeWord("hi enson, check flights", "benson"), Is.EqualTo("check flights"));
        Assert.That(WakeWordMatcher.ExtractAfterWakeWord("incent, can you annotate the page", "benson"), Is.EqualTo("can you annotate the page"));
        Assert.That(WakeWordMatcher.ExtractAfterWakeWord("venson, check my email", "benson"), Is.EqualTo("check my email"));
        Assert.That(WakeWordMatcher.ExtractAfterWakeWord("vincent open youtube", "benson"), Is.EqualTo("open youtube"));
        Assert.That(WakeWordMatcher.ExtractAfterWakeWord("incent", "benson"), Is.Null);
        Assert.That(WakeWordMatcher.ExtractAfterWakeWord("penson went home", "benson"), Is.Null);
        Assert.That(WakeWordMatcher.ExtractAfterWakeWord("vincent can drive", "benson"), Is.Null);
        Assert.That(WakeWordMatcher.ExtractAfterWakeWord("okay. vincent went home", "benson"), Is.Null);

        var tok = new EarlybirdTokenizer(["<unk>", "<s>", "</s>", "\u2581benson", "\u2581Ben", "son", "\u2581b", "s", "<0x42>", "\u2581open"]);
        var ids = tok.WakeBiasTokenIds("Benson");
        Assert.That(ids, Does.Contain(3));
        Assert.That(ids, Does.Contain(4));
        Assert.That(ids, Does.Contain(5));
        Assert.That(ids, Does.Not.Contain(6));
        Assert.That(ids, Does.Not.Contain(8));
        Assert.That(ids, Does.Not.Contain(9));
        Assert.That(EarlybirdStream.DormantWakeLogitBias, Is.EqualTo(1.65f).Within(1e-5f));

        Assert.That(OrchestratorHelpers.LooksLikeCursorThisCommand("Can you annotate the page to explain what's going on here?"), Is.False);
        Assert.That(OrchestratorHelpers.LooksLikeCursorThisCommand("annotate this page"), Is.False);
        Assert.That(OrchestratorHelpers.LooksLikeCursorThisCommand("explain this page"), Is.False);
        Assert.That(OrchestratorHelpers.LooksLikeCursorThisCommand("what's going on here?"), Is.False);
        Assert.That(OrchestratorHelpers.LooksLikeCursorThisCommand("what is this?"), Is.True);
        Assert.That(OrchestratorHelpers.LooksLikeCursorThisCommand("what\u2019s this"), Is.True);
        Assert.That(OrchestratorHelpers.LooksLikeCursorThisCommand("click here"), Is.True);
        Assert.That(OrchestratorHelpers.LooksLikeCursorThisCommand("what is under my cursor on this page"), Is.True);
    }

    [Test]
    public void WakeWordMatcher_And_CloudClean_PreserveEmbeddedOrTrailingWakeWord()
    {
        Assert.That(
            WakeWordMatcher.ExtractAfterWakeWord("Benson, write an email saying Hi, this is Benson.", "benson"),
            Is.EqualTo("write an email saying Hi, this is Benson"));
        Assert.That(
            WakeWordMatcher.ExtractAfterWakeWord("Benson, open Chrome, thanks Benson.", "benson"),
            Is.EqualTo("open Chrome, thanks Benson"));
        Assert.That(
            WakeWordMatcher.ExtractAfterWakeWord("Hey Benson, I'm Benson.", "benson"),
            Is.EqualTo("I'm Benson"));
        Assert.That(
            WakeWordMatcher.ExtractAfterWakeWord("Benson, open Chrome, wait Benson, open Edge", "benson"),
            Is.EqualTo("open Edge"));
        Assert.That(
            WakeWordMatcher.ExtractAfterWakeWord("Write an email signed Benson.", "benson", requireDirectAddress: true),
            Is.Null);
        Assert.That(
            WakeWordMatcher.ExtractAfterWakeWord("Hey Benson.", "benson"),
            Is.EqualTo(string.Empty));
        Assert.That(
            CloudSttClient.CleanCloudTranscript("Write an email saying Hi, this is Benson.", "benson"),
            Is.EqualTo("Write an email saying Hi, this is Benson."));
        Assert.That(
            CloudSttClient.CleanCloudTranscript("Write an email, thanks Benson.", "benson"),
            Is.EqualTo("Write an email, thanks Benson."));
        Assert.That(
            CloudSttClient.CleanCloudTranscript("Hey Benson.", "benson"),
            Is.EqualTo(string.Empty));
        Assert.That(
            CloudSttClient.CleanCloudTranscript("Wait a second, hey Benson, open Chrome", "benson"),
            Is.EqualTo("open Chrome"));
    }

    [Test]
    public void AppState_OnboardingVoicePackAndAutoPresentRules()
    {
        Assert.That(AppState.NeedsVoicePack(STTProviderMode.Earlybird, isParakeetInstalled: false, isSileroVadInstalled: true), Is.True);
        Assert.That(AppState.NeedsVoicePack(STTProviderMode.Earlybird, isParakeetInstalled: true, isSileroVadInstalled: false), Is.True);
        Assert.That(AppState.NeedsVoicePack(STTProviderMode.Earlybird, isParakeetInstalled: true, isSileroVadInstalled: true), Is.False);
        Assert.That(AppState.NeedsVoicePack(STTProviderMode.Earlybird, isParakeetInstalled: true, isSileroVadInstalled: false, useSileroVad: false), Is.False);
        Assert.That(AppState.NeedsVoicePack(STTProviderMode.Parakeet, isParakeetInstalled: false, isSileroVadInstalled: true), Is.True);
        Assert.That(AppState.NeedsVoicePack(STTProviderMode.WindowsLocal, isParakeetInstalled: false, isSileroVadInstalled: true), Is.False);
        Assert.That(AppState.NeedsVoicePack(STTProviderMode.WindowsLocal, isParakeetInstalled: false, isSileroVadInstalled: false), Is.True);
        Assert.That(AppState.NeedsVoicePack(STTProviderMode.WindowsLocal, isParakeetInstalled: false, isSileroVadInstalled: false, useSileroVad: false), Is.False);
        Assert.That(AppState.NeedsVoicePack(STTProviderMode.Groq, isParakeetInstalled: false, isSileroVadInstalled: true), Is.False);
        Assert.That(AppState.NeedsVoicePack(STTProviderMode.OpenAI, isParakeetInstalled: false, isSileroVadInstalled: false), Is.True);
        Assert.That(AppState.NeedsVoicePack(STTProviderMode.OpenAI, isParakeetInstalled: false, isSileroVadInstalled: false, useSileroVad: false), Is.False);

        Assert.That(AppState.AutoPresentOnboardingStep(false, needsProvider: true, needsVoicePack: true), Is.EqualTo(0));
        Assert.That(AppState.AutoPresentOnboardingStep(false, needsProvider: false, needsVoicePack: true), Is.EqualTo(3));
        Assert.That(AppState.AutoPresentOnboardingStep(false, needsProvider: false, needsVoicePack: false), Is.Null);
        Assert.That(AppState.AutoPresentOnboardingStep(true, needsProvider: true, needsVoicePack: true), Is.Null);
        Assert.That(AppState.AutoPresentOnboardingStep(true, needsProvider: false, needsVoicePack: true), Is.Null);
    }

    [Test]
    public void OpenAIClient_BuildRequestJson_EmitsServiceTierFastOnlyWhenEnabled()
    {
        var payload = new LLMRequestPayload("SYS", [new(ConversationRole.User, "hi")], "gpt-6-luna", "sk-test", ModelTier.Fast, ReasoningEffortLevel.Lowest);
        Assert.That(OpenAIClient.BuildRequestJson(payload), Does.Not.Contain("service_tier"));
        Assert.That(OpenAIClient.BuildRequestJson(payload, fastMode: true), Does.Contain("\"service_tier\":\"fast\""));
    }

    [Test]
    public void UpdateChecker_VersionComparisonAndParsing()
    {
        Assert.That(UpdateChecker.IsNewerVersion("v0.6", "0.5.0"), Is.True);
        Assert.That(UpdateChecker.IsNewerVersion("v0.10", "0.5"), Is.True);
        Assert.That(UpdateChecker.IsNewerVersion("v0.5.1", "0.5"), Is.True);
        Assert.That(UpdateChecker.IsNewerVersion("v0.5", "0.5.0"), Is.False);
        Assert.That(UpdateChecker.IsNewerVersion("v0.4", "0.5.0"), Is.False);
        Assert.That(UpdateChecker.IsNewerVersion("v0.6-beta.1", "0.5.0"), Is.False);
        Assert.That(UpdateChecker.IsNewerVersion("latest", "0.5.0"), Is.False);

        Assert.That(UpdateChecker.ExtractNewerTag(Encoding.UTF8.GetBytes("{\"tag_name\":\"V0.6\",\"draft\":false,\"prerelease\":false}"), "0.5.0"), Is.EqualTo("v0.6"));
        Assert.That(UpdateChecker.ExtractNewerTag(Encoding.UTF8.GetBytes("{\"tag_name\":\"v0.6\",\"draft\":false,\"prerelease\":true}"), "0.5.0"), Is.Null);
        Assert.That(UpdateChecker.ExtractNewerTag(Encoding.UTF8.GetBytes("{\"tag_name\":\"v0.6\",\"draft\":true,\"prerelease\":false}"), "0.5.0"), Is.Null);
        Assert.That(UpdateChecker.ExtractNewerTag(Encoding.UTF8.GetBytes("{\"tag_name\":\"v0.5\",\"draft\":false,\"prerelease\":false}"), "0.5.0"), Is.Null);
    }

    [Test]
    public void V051_DrawingAutoClear_PreOpen_LabelTrim_And_Clarification()
    {
        var tmpSettings = Path.Combine(Path.GetTempPath(), $"benson-v051-{Guid.NewGuid():N}.json");
        var tmpLog = Path.Combine(Path.GetTempPath(), $"benson-v051-{Guid.NewGuid():N}.log");
        try
        {
            var secrets = new InMemorySecretStore();
            var state = new AppState(secrets, settingsPath: tmpSettings, eventsLogPath: tmpLog);
            var box = new HUDDrawing(Guid.NewGuid(), HUDDrawingKind.Box, 10, 10, 60, 40, 50, 30, "Test", "#63B3FF", Persist: true);

            state.AddDrawings([box], ownerPid: 1001);
            state.HandleForegroundAppChanged(activePid: 9999, ownPid: 9999);
            Assert.That(state.Drawings.Count, Is.EqualTo(1));
            state.HandleForegroundAppChanged(activePid: 1001, ownPid: 9999);
            Assert.That(state.Drawings.Count, Is.EqualTo(1));
            state.HandleForegroundAppChanged(activePid: 2002, ownPid: 9999);
            Assert.That(state.Drawings.Count, Is.EqualTo(0));

            state.SetDrawings([box], ownerPid: 1001);
            state.HandleForegroundAppChanged(activePid: 1001, terminatedPid: 1001, ownPid: 9999);
            Assert.That(state.Drawings.Count, Is.EqualTo(0));

            Assert.That(VoiceCommandParsers.IsEarlybirdConfidentForSpeculativePreOpen(null), Is.True);
            var lowConf = new EarlybirdUpdate(0.5, "go to notes", [new EarlybirdWord("go", 0.9f), new EarlybirdWord("notes", 0.13f)], []);
            Assert.That(VoiceCommandParsers.IsEarlybirdConfidentForSpeculativePreOpen(lowConf), Is.False);
            var highConf = new EarlybirdUpdate(0.5, "open youtube", [new EarlybirdWord("open", 0.92f), new EarlybirdWord("youtube", 0.88f)], []);
            Assert.That(VoiceCommandParsers.IsEarlybirdConfidentForSpeculativePreOpen(highConf), Is.True);
            Assert.That(VoiceCommandParsers.ExtractSpeculativeTarget("go to google flights to london"), Is.Null);

            const string flightLabel = "Recommended: Kenya Airways is cheapest ZAR 14,797 but 2 stops; KLM 1-stop ZAR 14,945";
            Assert.That(OrchestratorHelpers.TrimDrawingLabel(flightLabel), Is.EqualTo(flightLabel));
            Assert.That(
                OrchestratorHelpers.TrimDrawingLabel("Recommended flight is KLM at ZAR 14,945 with one short stop", maxLength: 36),
                Is.EqualTo("Recommended flight is KLM at ZAR\u2026"));

            Assert.That(OrchestratorHelpers.LooksLikeClarificationOrWait("Which dates should I search?"), Is.True);
            Assert.That(OrchestratorHelpers.LooksLikeClarificationOrWait("I am waiting for your dates."), Is.True);
            Assert.That(OrchestratorHelpers.LooksLikeClarificationOrWait("Opened YouTube."), Is.False);
        }
        finally
        {
            try { File.Delete(tmpSettings); } catch { }
            try { File.Delete(tmpLog); } catch { }
        }
    }

    [Test]
    public void V051_EffectiveEffortAutoBoost()
    {
        Assert.That(OrchestratorHelpers.EffectiveEffortForTurn(ReasoningEffortLevel.Lowest, false), Is.EqualTo(ReasoningEffortLevel.Lowest));
        Assert.That(OrchestratorHelpers.EffectiveEffortForTurn(ReasoningEffortLevel.Lowest, false, unchangedStreak: 2), Is.EqualTo(ReasoningEffortLevel.Medium));
        Assert.That(OrchestratorHelpers.EffectiveEffortForTurn(ReasoningEffortLevel.Lowest, true, recoveryCount: 2), Is.EqualTo(ReasoningEffortLevel.High));
        Assert.That(OrchestratorHelpers.EffectiveEffortForTurn(ReasoningEffortLevel.Medium, false, unchangedStreak: 3), Is.EqualTo(ReasoningEffortLevel.High));
        Assert.That(OrchestratorHelpers.EffectiveEffortForTurn(ReasoningEffortLevel.Max, true, unchangedStreak: 4, recoveryCount: 3), Is.EqualTo(ReasoningEffortLevel.Max));
        Assert.That(OrchestratorHelpers.EffectiveEffortForTurn(ReasoningEffortLevel.Lowest, true, autoEffortBump: false, unchangedStreak: 4, recoveryCount: 3), Is.EqualTo(ReasoningEffortLevel.Lowest));
    }

    [Test]
    public void V052_ParakeetModelChoiceDefaultAndMetadata()
    {
        Assert.That(AppState.ResolveDefaultParakeetChoice(ParakeetModelChoice.MultilingualV3, hasV2Cached: true, hasV3Cached: false, "en-US"), Is.EqualTo(ParakeetModelChoice.MultilingualV3));
        Assert.That(AppState.ResolveDefaultParakeetChoice(null, hasV2Cached: false, hasV3Cached: true, "en-US"), Is.EqualTo(ParakeetModelChoice.MultilingualV3));
        Assert.That(AppState.ResolveDefaultParakeetChoice(null, hasV2Cached: true, hasV3Cached: true, "en-US"), Is.EqualTo(ParakeetModelChoice.EnglishV2));
        Assert.That(AppState.ResolveDefaultParakeetChoice(null, hasV2Cached: false, hasV3Cached: false, "en-US"), Is.EqualTo(ParakeetModelChoice.EnglishV2));
        Assert.That(AppState.ResolveDefaultParakeetChoice(null, hasV2Cached: false, hasV3Cached: false, "pt-BR"), Is.EqualTo(ParakeetModelChoice.MultilingualV3));

        Assert.That(ParakeetModelChoice.EnglishV2.ShortName(), Is.EqualTo("Parakeet v2"));
        Assert.That(ParakeetModelChoice.EnglishV2.ArchiveDirectoryName(), Is.EqualTo("sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8"));
        Assert.That(ParakeetModelChoice.MultilingualV3.ShortName(), Is.EqualTo("Parakeet v3"));
        Assert.That(ParakeetModelChoice.MultilingualV3.ArchiveDirectoryName(), Is.EqualTo("sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8"));
    }

    [Test]
    public void V053_UnanchoredReplyAvoidsFocusedArea()
    {
        const double w = 1512, h = 982, cardW = 350, cardH = 160;
        var (cx, _) = OrchestratorHelpers.UnanchoredReplyTopLeft(null, cardW, cardH, 0, 0, w, h, 120);
        Assert.That(cx, Is.EqualTo((w - cardW) * 0.5).Within(0.5));

        var composeModal = new RectD(455, 155, 600, 335);
        var (rx, _) = OrchestratorHelpers.UnanchoredReplyTopLeft(composeModal, cardW, cardH, 0, 0, w, h, 120);
        Assert.That(rx, Is.GreaterThan(composeModal.Right));

        var rightModal = new RectD(760, 155, 700, 360);
        var (lx, _) = OrchestratorHelpers.UnanchoredReplyTopLeft(rightModal, cardW, cardH, 0, 0, w, h, 120);
        Assert.That(lx + cardW, Is.LessThan(rightModal.Left));

        var fullPage = new RectD(0, 80, 1512, 880);
        var (fx, _) = OrchestratorHelpers.UnanchoredReplyTopLeft(fullPage, cardW, cardH, 0, 0, w, h, 120);
        Assert.That(fx, Is.EqualTo((w - cardW) * 0.5).Within(0.5));
    }

    [Test]
    public void Earlybird_ShouldRefineWithParakeet_AlwaysRefinesNonTrivialAndSkipsTrivialAt098()
    {
        const string nonTrivial = "draft an email to design about release";
        var highNonTrivial = new EarlybirdUpdate(1.0, nonTrivial,
        [
            new EarlybirdWord("draft", 0.99f),
            new EarlybirdWord("an", 0.99f),
            new EarlybirdWord("email", 0.99f),
            new EarlybirdWord("to", 0.99f),
            new EarlybirdWord("design", 0.99f),
            new EarlybirdWord("about", 0.99f),
            new EarlybirdWord("release", 0.99f)
        ], []);
        Assert.That(EarlybirdLocalStt.ShouldRefineWithParakeet(highNonTrivial, nonTrivial, "benson", capturedViaWakeWord: false), Is.True);
        Assert.That(EarlybirdLocalStt.ShouldRefineWithParakeet(highNonTrivial, nonTrivial, "benson", capturedViaWakeWord: false, alwaysRefineNonTrivial: false), Is.False);

        var lowNonTrivial = new EarlybirdUpdate(1.0, nonTrivial, [new EarlybirdWord("draft", 0.85f)], []);
        Assert.That(EarlybirdLocalStt.ShouldRefineWithParakeet(lowNonTrivial, nonTrivial, "benson", capturedViaWakeWord: false, alwaysRefineNonTrivial: false), Is.True);

        const string trivial = "go to sleep";
        Assert.That(VoiceCommandParsers.ShouldSkipCloudRefine(trivial), Is.True);
        var trivial97 = new EarlybirdUpdate(1.0, trivial,
        [
            new EarlybirdWord("go", 0.99f),
            new EarlybirdWord("to", 0.97f),
            new EarlybirdWord("sleep", 0.99f)
        ], []);
        var trivial98 = new EarlybirdUpdate(1.0, trivial,
        [
            new EarlybirdWord("go", 0.99f),
            new EarlybirdWord("to", 0.98f),
            new EarlybirdWord("sleep", 0.99f)
        ], []);
        Assert.That(EarlybirdLocalStt.ShouldRefineWithParakeet(trivial97, trivial, "benson", capturedViaWakeWord: false), Is.True);
        Assert.That(EarlybirdLocalStt.ShouldRefineWithParakeet(trivial98, trivial, "benson", capturedViaWakeWord: false), Is.False);
        Assert.That(EarlybirdLocalStt.ShouldRefineWithParakeet(null, trivial, "benson", capturedViaWakeWord: false), Is.True);
        Assert.That(EarlybirdLocalStt.ShouldRefineWithParakeet(new EarlybirdUpdate(0.5, trivial, [], []), trivial, "benson", capturedViaWakeWord: false), Is.True);
    }

    [Test]
    public void PowerOfTwoPcmRingBuffer_LastCommittedCursorClampsPriorCommandAudio()
    {
        var ring = new PowerOfTwoPcmRingBuffer(65_536);
        var cmd1 = new short[16_000];
        Array.Fill(cmd1, (short)111);
        ring.Append(cmd1);

        long committed = ring.MarkCommandCommitted();
        Assert.That(committed, Is.EqualTo(16_000));
        Assert.That(ring.LastCommittedCursor, Is.EqualTo(16_000));

        var cmd2 = new short[8_000];
        Array.Fill(cmd2, (short)222);
        ring.Append(cmd2);

        long start = ring.ComputeCommandStartCursor(preRollSeconds: 3.0, lastSpeechOnsetCursor: 4_000);
        Assert.That(start, Is.EqualTo(16_000));

        var slice = ring.ReadRange(start, ring.WriteCursor, ring.LastCommittedCursor);
        Assert.That(slice.Length, Is.EqualTo(8_000));
        Assert.That(slice[0], Is.EqualTo((short)222));
        Assert.That(slice[^1], Is.EqualTo((short)222));

        var cmd3 = new short[16_000];
        Array.Fill(cmd3, (short)333);
        ring.Append(cmd3);

        long manualAnchor = ring.MarkFreshManualStart(marginSeconds: 0.20);
        Assert.That(manualAnchor, Is.EqualTo(36_800));
        Assert.That(ring.MarkFreshManualStart(marginSeconds: 1.0), Is.EqualTo(36_800));

        ring.Clear();
        Assert.That(ring.LastCommittedCursor, Is.EqualTo(0));
    }

    [Test]
    public void V055_CoordinateSpaceAndMissedFinalClickGuard()
    {
        Assert.That(ModelCoordinateSpace.Auto.Resolve("Qwen/Qwen3.8-27B"), Is.EqualTo(ModelCoordinateSpace.Normalized1000));
        Assert.That(ModelCoordinateSpace.Auto.Resolve("qwen3.5:9b"), Is.EqualTo(ModelCoordinateSpace.Normalized1000));
        Assert.That(ModelCoordinateSpace.Auto.Resolve("Hcompany/Holo3.1-35B-A3B"), Is.EqualTo(ModelCoordinateSpace.Normalized1000));
        Assert.That(ModelCoordinateSpace.Auto.Resolve("GUI-Owl-1.5-4B"), Is.EqualTo(ModelCoordinateSpace.Normalized1000));
        Assert.That(ModelCoordinateSpace.Auto.Resolve("google/gemini-2.5-flash"), Is.EqualTo(ModelCoordinateSpace.Normalized1000));
        Assert.That(ModelCoordinateSpace.Auto.Resolve("moondream3"), Is.EqualTo(ModelCoordinateSpace.Normalized1));
        Assert.That(ModelCoordinateSpace.Auto.Resolve("qwen2.5vl:7b"), Is.EqualTo(ModelCoordinateSpace.Pixels));
        Assert.That(ModelCoordinateSpace.Auto.Resolve("anthropic/claude-haiku-5-5"), Is.EqualTo(ModelCoordinateSpace.Pixels));
        Assert.That(ModelCoordinateSpace.Pixels.Resolve("Qwen/Qwen3.8-27B"), Is.EqualTo(ModelCoordinateSpace.Pixels));

        var (ix, iy) = OrchestratorHelpers.ScaleModelToImage(500, 250, 1200, 800, ModelCoordinateSpace.Normalized1000);
        Assert.That(ix, Is.EqualTo(600).Within(0.5));
        Assert.That(iy, Is.EqualTo(200).Within(0.5));
        var (ix1, iy1) = OrchestratorHelpers.ScaleModelToImage(0.5, 0.25, 1200, 800, ModelCoordinateSpace.Normalized1);
        Assert.That(ix1, Is.EqualTo(600).Within(0.5));
        Assert.That(iy1, Is.EqualTo(200).Within(0.5));
        var (mx, my) = OrchestratorHelpers.ScaleImageToModel(600, 200, 1200, 800, ModelCoordinateSpace.Normalized1000);
        Assert.That(mx, Is.EqualTo(500).Within(0.5));
        Assert.That(my, Is.EqualTo(250).Within(0.5));

        var qwenPayload = new LLMRequestPayload("sys", [new(ConversationRole.User, "hi")], "Qwen/Qwen3.8-27B", "", ModelTier.Vision, ReasoningEffortLevel.Lowest, "http://localhost:8000/v1", true);
        var json = CustomOpenAIClient.BuildRequestJson(qwenPayload, isLocal: true);
        Assert.That(json, Does.Contain("\"enable_thinking\":false"));

        var click = new[] { new ActionStep { Op = "click", X = 100, Y = 200 } };
        Assert.That(OrchestratorHelpers.ShouldForceObserveNext(click, false, false, false, false, true, false, 1, 10, roiUnchanged: true, canRetryUnchangedClick: true), Is.True);
        Assert.That(OrchestratorHelpers.ShouldForceObserveNext(click, false, false, false, false, true, false, 1, 10, roiUnchanged: true, canRetryUnchangedClick: false), Is.False);
        var clickType = new[] { new ActionStep { Op = "click", X = 100, Y = 200 }, new ActionStep { Op = "type_text", Text = "hi" } };
        Assert.That(OrchestratorHelpers.ShouldForceObserveNext(clickType, false, false, false, false, true, false, 1, 10, roiUnchanged: true, canRetryUnchangedClick: true), Is.False);

        Assert.That(OrchestratorHelpers.RecommendedScreenshotMaxWidth("pick a date on the calendar", "Brave", false, false, false), Is.EqualTo(1280));
        Assert.That(OrchestratorHelpers.RecommendedScreenshotMaxWidth("scroll down", "Calendar", false, false, false), Is.EqualTo(1280));
    }

    private sealed class CaptureHttpHandler(string responseJson) : HttpMessageHandler
    {
        public Uri? LastUri { get; private set; }
        public string? LastAuthHeader { get; private set; }
        public string LastBodyAscii { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri;
            LastAuthHeader = request.Headers.Authorization?.ToString();
            if (request.Content is not null)
            {
                byte[] bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                LastBodyAscii = Encoding.Latin1.GetString(bytes);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        }
    }
}
