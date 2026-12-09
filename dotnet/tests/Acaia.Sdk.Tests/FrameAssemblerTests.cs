using Acaia.Sdk.Protocol;

namespace Acaia.Sdk.Tests;

/// <summary>One entry of <c>results</c> in <c>protocol/vectors/frames.json</c>: a frame or an error.</summary>
public sealed record FrameResultCase(string? Type, string? Payload, string? Error)
{
    /// <summary>The assembler output this entry describes.</summary>
    internal FrameOutput Output() => Error switch
    {
        "checksum" => new FrameOutput.Rejected(FrameFailure.ChecksumMismatch),
        "length" => new FrameOutput.Rejected(FrameFailure.InvalidLength),
        null => new FrameOutput.Found(new Frame(Vectors.Bytes(Type ?? "").Single(), Vectors.Bytes(Payload ?? ""))),
        _ => throw new InvalidDataException($"Unknown error '{Error}'."),
    };
}

/// <summary>One case of <c>protocol/vectors/frames.json</c>.</summary>
public sealed record FrameStreamCase(string Name, List<string> Chunks, List<FrameResultCase> Results);

public sealed class FrameAssemblerTests
{
    private const string File = "frames.json";

    public static TheoryData<string> Cases => Vectors.Names(File);

    /// <summary>Feeds chunks to a new assembler and collects everything it reports.</summary>
    private static List<FrameOutput> Outputs(IEnumerable<byte[]> chunks)
    {
        var assembler = new FrameAssembler();
        var outputs = new List<FrameOutput>();
        foreach (var chunk in chunks)
        {
            var (next, found) = assembler.Feeding(chunk);
            assembler = next;
            outputs.AddRange(found);
        }
        return outputs;
    }

    private static FrameStreamCase Load(string name) => Vectors.Case<FrameStreamCase>(File, name, c => c.Name);

    [Fact]
    public void VectorFileIsLoaded() => Assert.True(Vectors.Load<FrameStreamCase>(File).Count >= 13);

    /// <summary>Every vector produces the expected frames and errors, in order.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesTheSharedVectors(string name)
    {
        var vector = Load(name);
        Assert.Equal(vector.Results.Select(r => r.Output()), Outputs(vector.Chunks.Select(Vectors.Bytes)));
    }

    /// <summary>The same bytes produce the same result however they are split into chunks.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void ChunkBoundariesDoNotChangeTheResult(string name)
    {
        var vector = Load(name);
        var stream = vector.Chunks.SelectMany(Vectors.Bytes).ToArray();
        var expected = vector.Results.Select(r => r.Output()).ToList();
        Assert.Equal(expected, Outputs([stream]));
        Assert.Equal(expected, Outputs(stream.Select(value => new[] { value })));
    }

    /// <summary>Feeding returns a new assembler and leaves the original unchanged.</summary>
    [Fact]
    public void FeedingDoesNotChangeTheOriginalAssembler()
    {
        var empty = new FrameAssembler();
        var partial = empty.Feeding([0xEF, 0xDD, 0x0C, 0x01]).Assembler;
        Assert.Empty(empty.Feeding([0x01, 0x00]).Outputs);
        Assert.Equal([new FrameOutput.Found(new Frame(0x0C, [0x01]))], partial.Feeding([0x01, 0x00]).Outputs);
    }

    /// <summary>Bytes that never form a frame do not accumulate without bound.</summary>
    [Fact]
    public void BufferStaysBoundedOnNoise() =>
        Assert.Equal(0, new FrameAssembler().Feeding(Enumerable.Repeat((byte)0x55, 10_000).ToArray()).Assembler.BufferedByteCount);

    /// <summary>A header followed by the largest length byte makes the assembler wait, but never for more than one frame.</summary>
    [Fact]
    public void BufferStaysBoundedWhileWaitingForAFrame()
    {
        var largestFrame = Frame.Overhead + byte.MaxValue;
        byte[] stream = [0xEF, 0xDD, 0x0C, 0xFF, .. Enumerable.Repeat((byte)0x55, 10_000)];
        var assembler = new FrameAssembler();
        var largest = 0;
        foreach (var value in stream)
        {
            assembler = assembler.Feeding([value]).Assembler;
            largest = Math.Max(largest, assembler.BufferedByteCount);
        }
        Assert.True(largest < largestFrame);
        Assert.Equal(0, assembler.BufferedByteCount);
    }
}
