namespace Turian.Tests;

/// <summary>Rejects malformed profile batches before any of their frames reach the profiler.</summary>
public sealed class PlayerProfileValidationTests
{
    static readonly PlayerProfileRequest Request = new(PlayerProfileProtocol.Version, "token", Guid.NewGuid(), 5);

    static PlayerProfileSession Session(Guid? id = null, long clock = 1000) =>
        new(id ?? Guid.NewGuid(), 1234, "win-x64", "1.0.0", clock, ["cpu"]);

    static PlayerProfileSample Sample(string name = "work", int parent = -1, long start = 0, long duration = 10) =>
        new(name, parent, start, duration);

    static PlayerProfileFrame Frame(long number, params PlayerProfileSample[] samples) =>
        new(number, 0, 100, 0, 0, 0, 0, 0, 0, 0, samples);

    static PlayerProfileResponse Batch(PlayerProfileSession? session, params PlayerProfileFrame?[] frames) =>
        new(PlayerProfileProtocol.Version, session, null, 0, frames!);

    /// <summary>Runs the validator and returns the rejection it raised, or null when the response is accepted.</summary>
    static Exception? Validate(PlayerProfileResponse response, PlayerProfileRequest? request = null)
    {
        var method = typeof(PlayerProfileClient).GetMethod("ValidateResponse", BindingFlags.NonPublic | BindingFlags.Static)!;
        try
        {
            _ = method.Invoke(null, [response, request ?? Request]);
            return null;
        }
        catch (TargetInvocationException ex)
        {
            return ex.InnerException;
        }
    }

    /// <summary>A well-formed batch continues the session after the requested frame.</summary>
    [Fact]
    public void AcceptsAContinuationBatch()
    {
        var id = Guid.NewGuid();
        var request = new PlayerProfileRequest(PlayerProfileProtocol.Version, "token", id, 5);

        Assert.Null(Validate(Batch(Session(id), Frame(6, Sample()), Frame(7, Sample(parent: -1, start: 5, duration: 5))), request));
    }

    /// <summary>An error with no session and no frames is a valid answer that carries no data.</summary>
    [Fact]
    public void AcceptsAnEmptyErrorResponse()
    {
        var response = new PlayerProfileResponse(PlayerProfileProtocol.Version, null, "busy", 0, []);

        Assert.Null(Validate(response));
    }

    /// <summary>An error that also carries a session or frames is malformed.</summary>
    [Fact]
    public void RejectsAnErrorThatCarriesData()
    {
        var response = new PlayerProfileResponse(PlayerProfileProtocol.Version, Session(), "busy", 0, []);

        Assert.Equal("Invalid player profile error response.", Validate(response)!.Message);
    }

    /// <summary>Negative drop counts, missing frame lists and oversized batches are rejected first.</summary>
    [Fact]
    public void RejectsMalformedBatchShape()
    {
        Assert.Equal("Invalid player profile batch.",
            Validate(new PlayerProfileResponse(PlayerProfileProtocol.Version, Session(), null, -1, [])!)!.Message);
        Assert.Equal("Invalid player profile batch.",
            Validate(new PlayerProfileResponse(PlayerProfileProtocol.Version, Session(), null, 0, null!))!.Message);

        var oversized = new PlayerProfileFrame?[PlayerProfileProtocol.BatchSize + 1];
        Assert.Equal("Invalid player profile batch.", Validate(Batch(Session(), oversized))!.Message);
    }

    /// <summary>A different protocol version, a clockless or anonymous session is not supported.</summary>
    [Theory]
    [InlineData("version")]
    [InlineData("clock")]
    [InlineData("id")]
    [InlineData("missing")]
    public void RejectsUnsupportedSessions(string kind)
    {
        var response = kind switch
        {
            "version" => new PlayerProfileResponse(PlayerProfileProtocol.Version + 1, Session(), null, 0, []),
            "clock" => Batch(Session(clock: 0)),
            "id" => Batch(Session(Guid.Empty)),
            _ => Batch(null),
        };

        Assert.Equal("Unsupported player profile session.", Validate(response)!.Message);
    }

    /// <summary>Frames must follow the requested cursor and have sane timing.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("stale")]
    [InlineData("negative start")]
    [InlineData("negative duration")]
    [InlineData("overflowing end")]
    [InlineData("too many samples")]
    public void RejectsInvalidFrames(string kind)
    {
        var id = Guid.NewGuid();
        var request = new PlayerProfileRequest(PlayerProfileProtocol.Version, "token", id, 5);
        var frame = kind switch
        {
            "null" => null,
            "stale" => Frame(5),
            "negative start" => new PlayerProfileFrame(6, -1, 100, 0, 0, 0, 0, 0, 0, 0, []),
            "negative duration" => new PlayerProfileFrame(6, 0, -1, 0, 0, 0, 0, 0, 0, 0, []),
            "overflowing end" => new PlayerProfileFrame(6, long.MaxValue, 1, 0, 0, 0, 0, 0, 0, 0, []),
            _ => new PlayerProfileFrame(6, 0, 100, 0, 0, 0, 0, 0, 0, 0, new PlayerProfileSample[65]),
        };

        Assert.Equal("Invalid player profile frame.", Validate(Batch(Session(id), frame), request)!.Message);
    }

    /// <summary>A new session starts counting frames from zero, so frame 1 is accepted after any cursor.</summary>
    [Fact]
    public void NewSessionAcceptsFrameOneAfterOldCursor()
    {
        Assert.Null(Validate(Batch(Session(), Frame(1))));
    }

    /// <summary>Samples need a name, a parent that precedes them and timing inside their frame.</summary>
    [Theory]
    [InlineData("empty name")]
    [InlineData("parent after")]
    [InlineData("parent below root")]
    [InlineData("negative start")]
    [InlineData("starts after frame")]
    [InlineData("negative duration")]
    [InlineData("ends after frame")]
    public void RejectsInvalidSamples(string kind)
    {
        var sample = kind switch
        {
            "empty name" => Sample(name: ""),
            "parent after" => Sample(parent: 0),
            "parent below root" => Sample(parent: -2),
            "negative start" => Sample(start: -1),
            "starts after frame" => Sample(start: 101),
            "negative duration" => Sample(duration: -1),
            _ => Sample(start: 95, duration: 10),
        };

        Assert.Equal("Invalid player profile sample.", Validate(Batch(Session(), Frame(1, sample)))!.Message);
    }
}
