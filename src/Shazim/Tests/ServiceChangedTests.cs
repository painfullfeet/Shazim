using System.Net;
using Shazim.Core.Audio;
using Shazim.Core.Models;
using Shazim.Core.Recognition;
using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

/// <summary>When Shazam changes its service, the user is told plainly that an update is needed (not "not found").</summary>
public class ServiceChangedTests
{
    [Theory]
    [InlineData("""{ "error": "unsupported client" }""")]
    [InlineData("""{ "errors": [ { "code": 1 } ] }""")]
    [InlineData("""{ "matches": null }""")]
    [InlineData("[]")]
    [InlineData("<html>Moved</html>")]
    [InlineData("")]
    public void Parse_UnknownFormat_IsAServiceChange(string json)
    {
        var r = ShazamRecognitionService.Parse(json);
        Assert.Equal(RecognitionStatus.Error, r.Status);
        Assert.True(r.ServiceChanged);
        Assert.True(r.IsFatal);
    }

    [Fact]
    public void Parse_RetryOnly_IsANoMatchWithRetry()
    {
        var r = ShazamRecognitionService.Parse("""{ "retryms": 2000 }""");
        Assert.Equal(RecognitionStatus.NoMatch, r.Status);
        Assert.Equal(2000, r.RetryAfterMs);
    }

    [Fact]
    public async Task Identify_OneOddAnswerIsNotYetAServiceChange_ANormalAnswerResetsTheCount()
    {
        int call = 0;
        var handler = new FakeHandler(_ => ++call == 3 ? (HttpStatusCode.OK, """{ "matches": [] }""") : (HttpStatusCode.NotFound, ""));
        var svc = new ShazamRecognitionService(new FakeHttpFactory(handler), new NullLogger<ShazamRecognitionService>());
        var clip = new AudioClip(Signals.Melody(16000, 6), 16000, 1);

        var results = new List<RecognitionResult>();
        for (int i = 0; i < 6; i++) results.Add(await svc.IdentifyAsync(clip));

        // 404, 404, ok (reset), 404, 404, 404 → only the 6th is the service change.
        Assert.Equal(new[] { false, false, false, false, false, true }, results.Select(r => r.ServiceChanged));
        Assert.False(results[0].IsFatal);
    }

    [Fact]
    public void Parse_EmptyMatches_IsStillAPlainNoMatch()
    {
        var r = ShazamRecognitionService.Parse("""{ "matches": [], "tagid": "x" }""");
        Assert.Equal(RecognitionStatus.NoMatch, r.Status);
        Assert.False(r.ServiceChanged);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.Gone, true)]
    [InlineData(HttpStatusCode.BadRequest, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    public async Task Identify_HttpStatus_TellsAServiceChangeFromAPassingProblem(HttpStatusCode code, bool changed)
    {
        var svc = new ShazamRecognitionService(new FakeHttpFactory(new FakeHandler(_ => (code, ""))), new NullLogger<ShazamRecognitionService>());
        RecognitionResult r = null!;
        for (int i = 0; i < ShazamRecognitionService.AnomaliesBeforeChange; i++)
            r = await svc.IdentifyAsync(new AudioClip(Signals.Melody(16000, 6), 16000, 1));
        Assert.Equal(RecognitionStatus.Error, r.Status);
        Assert.Equal(changed, r.ServiceChanged);
    }

    [Fact]
    public async Task Identification_StopsAtOnceAndRaisesServiceChanged()
    {
        var (library, _, _) = TestDb.Create();
        var provider = new FakeProvider("Shazam", (_, _) => RecognitionResult.ChangedService("Shazam"));
        var svc = new IdentificationService(new FakeCapture(Signals.Melody(16000, 20), 16000), provider, library,
            new DeduplicationService(new NullLogger<DeduplicationService>()), new NullLogger<IdentificationService>());
        int raised = 0;
        svc.ServiceChanged += (_, _) => raised++;

        var outcome = await svc.IdentifyAsync(new IdentifyRequest("default", false, MaxDurationMs: 12000));

        Assert.Equal(IdentifyOutcomeKind.Error, outcome.Kind);
        Assert.True(outcome.ServiceChanged);
        Assert.Equal(1, provider.Calls); // no pointless retries
        Assert.Equal(1, raised);
    }
}
