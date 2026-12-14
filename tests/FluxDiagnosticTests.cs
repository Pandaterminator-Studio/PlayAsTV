using System.Text.Json;
using Xunit;

namespace PlayAsTV.Tests;

public sealed class FluxDiagnosticTests
{
    private const string Stream = "https://example.invalid/stream/game";
    private const string Refusal = """{"code":"DeviceTypeNotAllowed","statusCode":400}""";
    private static readonly EtatVideo Active = new(3, false, false, false, false);

    [Theory]
    [InlineData(2, false, false, false, false)]
    [InlineData(4, true, false, false, false)]
    [InlineData(4, false, true, false, false)]
    [InlineData(4, false, false, true, false)]
    [InlineData(4, false, false, false, true)]
    public void InactiveVideoDoesNotConfirmPlayback(int readyState, bool paused, bool ended, bool seeking, bool error)
    {
        var video = new EtatVideo(readyState, paused, ended, seeking, error);
        Assert.False(new ReleveVideos(Stream, [video]).EnLecture);
    }

    [Fact]
    public void StreamRequiresAnActiveVideoAndAnActualStreamPath()
    {
        Assert.False(new ReleveVideos(Stream, []).EnLecture);
        Assert.False(new ReleveVideos("https://example.invalid/library?next=/stream/game", [Active]).EnLecture);
        var snapshot = JsonSerializer.Deserialize<ReleveVideos>("""
            {"Url":"https://example.invalid/stream/game","Videos":[
              {"ReadyState":4,"Paused":true,"Ended":false,"Seeking":false,"Error":false},
              {"ReadyState":3,"Paused":false,"Ended":false,"Seeking":false,"Error":false}
            ]}
            """);
        Assert.True(snapshot!.EnLecture);
    }

    [Theory]
    [InlineData(200, Refusal)]
    [InlineData(400, """{"message":"DeviceTypeNotAllowed"}""")]
    [InlineData(403, """{"code":"OtherError"}""")]
    [InlineData(400, """{"code":""")]
    [InlineData(400, "null")]
    public void UnrelatedResponsesDoNotTriggerDeviceRefusal(int status, string body)
    {
        using var probe = new FluxDiagnostic();
        probe.NoterReponseSession(status, body);
        Assert.Equal(EtatFlux.Inactif, probe.Etat);
    }

    [Fact]
    public void RecordedSessionRefusalReachesTheStatusBar()
    {
        using var probe = new FluxDiagnostic();
        var collector = new CollecteDiagnostic(ConfigurationClient.Charger([]), probe);
        string? statusText = null;
        probe.Verdict += message => statusText = message;
        collector.Recevoir(JsonSerializer.Serialize(new
        {
            type = "gssv-resp", url = "https://example.invalid/v5/sessions/test",
            status = 400, body = Refusal
        }));
        Assert.Equal(EtatFlux.AppareilRefuse, probe.Etat);
        Assert.Contains("DeviceTypeNotAllowed", statusText);
    }

    [Fact]
    public void ExplicitRefusalOverridesVideoUntilNextLaunch()
    {
        using var probe = new FluxDiagnostic();
        var snapshot = new ReleveVideos(Stream, [Active]);
        var messages = new List<string>();
        probe.Verdict += messages.Add;
        probe.NoterReponseSession(400, Refusal);
        probe.NoterReponseSession(400, Refusal);
        Assert.Equal(EtatFlux.AppareilRefuse, probe.Etat);
        Assert.Contains("DeviceTypeNotAllowed", Assert.Single(messages));
        Assert.False(probe.LectureConfirmee(snapshot));
        probe.Demarrer();
        Assert.Equal(EtatFlux.Attente, probe.Etat);
        Assert.False(probe.LectureConfirmee(null));
        Assert.True(probe.LectureConfirmee(snapshot));
    }
}
