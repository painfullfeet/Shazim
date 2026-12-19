using Shazim.Core.Interfaces;
using Shazim.Core.Models;
using Shazim.Core.Recognition;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class PendingShazamTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"shazim_pending_{Guid.NewGuid():N}.json");
    public void Dispose() { try { File.Delete(_file); } catch (IOException) { } }

    private sealed class FakeRecognizer : ISignatureRecognizer
    {
        private readonly Func<string, RecognitionResult> _answer;
        public FakeRecognizer(Func<string, RecognitionResult> answer) => _answer = answer;
        public List<string> Sent { get; } = new();
        public Task<RecognitionResult> IdentifySignatureAsync(string dataUri, int sampleMilliseconds, CancellationToken ct = default)
        {
            Sent.Add(dataUri);
            return Task.FromResult(_answer(dataUri));
        }
    }

    private static Track T(string id) => new() { Id = id, Title = "Song " + id, Artist = "Band" };
    private static PendingShazam P(string sig, DateTime at, bool auto = false) =>
        new() { Signature = sig, SampleMs = 8000, TakenUtc = at, SourceName = "Haut-parleurs", SourceKind = "pc", IsAuto = auto };

    [Fact]
    public async Task Retry_SavesMatchesAtTheTimeHeard_DropsNoMatches_KeepsNothing()
    {
        var (library, _, _) = TestDb.Create();
        var pending = new PendingShazamService(library, new NullLogger<PendingShazamService>(), _file);
        var heard = DateTime.UtcNow.AddHours(-3);
        pending.Add(P("a", heard));
        pending.Add(P("b", heard.AddMinutes(20)));
        var recognizer = new FakeRecognizer(sig => sig == "a" ? RecognitionResult.Matched("Shazam", T("1"), 1) : RecognitionResult.NoMatch("Shazam"));

        var found = await pending.RetryAsync(recognizer);

        Assert.Equal("1", Assert.Single(found).Track.Id);
        var detection = Assert.Single(await library.GetTrackHistoryAsync("1"));
        Assert.Equal(heard, detection.DetectedAt.ToUniversalTime(), TimeSpan.FromSeconds(1));
        Assert.Equal(0, pending.Count);
        Assert.False(File.Exists(_file));
    }

    [Fact]
    public async Task Retry_StopsWhileStillOffline_AndKeepsTheRest()
    {
        var (library, _, _) = TestDb.Create();
        var pending = new PendingShazamService(library, new NullLogger<PendingShazamService>(), _file);
        pending.Add(P("a", DateTime.UtcNow.AddMinutes(-30)));
        pending.Add(P("b", DateTime.UtcNow.AddMinutes(-10)));
        var recognizer = new FakeRecognizer(_ => RecognitionResult.Unreachable("Shazam", "offline"));

        Assert.Empty(await pending.RetryAsync(recognizer));
        Assert.Single(recognizer.Sent);
        Assert.Equal(2, new PendingShazamService(library, new NullLogger<PendingShazamService>(), _file).Count); // kept on disk
    }

    [Fact]
    public async Task SameSongHeardTwiceInAFewMinutes_IsOneListen()
    {
        var (library, _, _) = TestDb.Create();
        var pending = new PendingShazamService(library, new NullLogger<PendingShazamService>(), _file);
        var at = DateTime.UtcNow.AddHours(-1);
        pending.Add(P("a", at));
        pending.Add(P("b", at.AddMinutes(3)));
        var found = await pending.RetryAsync(new FakeRecognizer(_ => RecognitionResult.Matched("Shazam", T("1"), 1)));
        Assert.Single(found);
        Assert.Single(await library.GetTrackHistoryAsync("1"));
    }

    [Fact]
    public void AutoShazim_KeepsOneEntryPerMinute_AndTheListIsCapped()
    {
        var (library, _, _) = TestDb.Create();
        var pending = new PendingShazamService(library, new NullLogger<PendingShazamService>(), _file);
        var at = DateTime.UtcNow;
        Assert.True(pending.Add(P("a", at, auto: true)));
        Assert.False(pending.Add(P("b", at.AddSeconds(20), auto: true)));
        Assert.True(pending.Add(P("c", at.AddSeconds(20))));       // a manual Shazam is always kept
        Assert.False(pending.Add(new PendingShazam { Signature = "" }));
        for (int i = 0; i < 60; i++) pending.Add(P("x" + i, at.AddMinutes(5 + i)));
        Assert.Equal(PendingShazamService.MaxEntries, pending.Count);
    }

    [Fact]
    public async Task Offline_Identification_KeepsTheSignature()
    {
        var (library, _, _) = TestDb.Create();
        var pending = new PendingShazamService(library, new NullLogger<PendingShazamService>(), _file);
        var provider = new FakeProvider("Shazam", (_, _) => RecognitionResult.Unreachable("Shazam", "Pas de connexion Internet."));
        var capture = new FakeCapture(Signals.Melody(16000, 20), 16000);
        var svc = new IdentificationService(capture, provider, library, new DeduplicationService(new NullLogger<DeduplicationService>()),
            new NullLogger<IdentificationService>(), pending);

        var outcome = await svc.IdentifyAsync(new IdentifyRequest(AudioDevice.DefaultId, IsAuto: false));

        Assert.Equal(IdentifyOutcomeKind.Error, outcome.Kind);
        Assert.True(outcome.Queued);
        Assert.Equal(1, pending.Count);
        Assert.Contains("vnd.shazam.sig", File.ReadAllText(_file));
    }
}
