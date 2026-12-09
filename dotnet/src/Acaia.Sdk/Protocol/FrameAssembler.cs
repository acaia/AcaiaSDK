namespace Acaia.Sdk.Protocol;

/// <summary>Why a candidate frame was rejected.</summary>
internal enum FrameFailure
{
    /// <summary>The checksum bytes do not match the payload.</summary>
    ChecksumMismatch,

    /// <summary>The length byte is zero.</summary>
    InvalidLength,
}

/// <summary>One thing the frame assembler reports: a valid frame, or a rejected one.</summary>
internal abstract record FrameOutput
{
    private FrameOutput()
    {
    }

    /// <summary>A frame whose checksum is valid.</summary>
    /// <param name="Frame">The frame.</param>
    public sealed record Found(Frame Frame) : FrameOutput;

    /// <summary>A candidate frame that was rejected.</summary>
    /// <param name="Reason">Why it was rejected.</param>
    public sealed record Rejected(FrameFailure Reason) : FrameOutput;
}

/// <summary>
/// Finds frames in the stream of bytes a scale sends.
/// </summary>
/// <remarks>
/// A frame can span several notifications, and one notification can hold several frames, so the
/// assembler keeps the bytes that do not yet form a complete frame. It is immutable:
/// <see cref="Feeding"/> returns a new assembler and leaves the original unchanged. See section
/// 3.2 of the Acaia Open Protocol.
/// </remarks>
internal sealed class FrameAssembler
{
    /// <summary>Bytes received so far that do not yet form a complete frame.</summary>
    private readonly byte[] buffer;

    /// <summary>Creates an assembler with an empty buffer.</summary>
    public FrameAssembler()
        : this([])
    {
    }

    private FrameAssembler(byte[] buffer)
    {
        this.buffer = buffer;
    }

    /// <summary>The number of bytes held while waiting for the rest of a frame.</summary>
    public int BufferedByteCount => buffer.Length;

    /// <summary>Adds received bytes and reports every frame they complete.</summary>
    /// <param name="bytes">The value of one notification, or any other piece of the byte stream.</param>
    /// <returns>The assembler to use for the next bytes, and the frames and failures found, in order.</returns>
    public (FrameAssembler Assembler, IReadOnlyList<FrameOutput> Outputs) Feeding(ReadOnlySpan<byte> bytes)
    {
        byte[] data = [.. buffer, .. bytes];
        var outputs = new List<FrameOutput>();
        var start = 0;
        while (true)
        {
            var step = Step(data.AsSpan(start));
            if (step.Output is not null)
            {
                outputs.Add(step.Output);
            }
            if (step.Wait)
            {
                return (new FrameAssembler(data[(start + step.Offset)..]), outputs);
            }
            start += step.Offset;
        }
    }

    /// <summary>
    /// Examines the buffered bytes once, following the steps of section 3.2.
    /// </summary>
    /// <returns>
    /// Whether to wait for more bytes, the offset of the bytes to keep (when waiting) or to continue
    /// from (otherwise), and the output to report, if any.
    /// </returns>
    private static (bool Wait, int Offset, FrameOutput? Output) Step(ReadOnlySpan<byte> bytes)
    {
        var start = HeaderIndex(bytes);
        if (start < 0)
        {
            // Keep a final header byte: the second one can arrive in the next notification.
            var keepLast = bytes.Length > 0 && bytes[^1] == Frame.HeaderFirst;
            return (true, keepLast ? bytes.Length - 1 : bytes.Length, null);
        }
        var afterHeader = start + Frame.HeaderLength;
        if (afterHeader >= bytes.Length)
        {
            return (true, start, null);
        }
        var type = bytes[afterHeader];
        int length;
        if (MessageType.FixedPayloadLength(type) is { } fixedLength)
        {
            length = fixedLength;
        }
        else
        {
            if (!MessageType.HasLengthByte(type))
            {
                return (false, afterHeader, null);
            }
            if (afterHeader + 1 >= bytes.Length)
            {
                return (true, start, null);
            }
            length = bytes[afterHeader + 1];
            if (length == 0)
            {
                return (false, afterHeader, new FrameOutput.Rejected(FrameFailure.InvalidLength));
            }
        }
        return Complete(bytes, start, type, length);
    }

    /// <summary>Checks a candidate frame whose payload length is known.</summary>
    private static (bool Wait, int Offset, FrameOutput? Output) Complete(
        ReadOnlySpan<byte> bytes, int start, byte type, int length)
    {
        var total = Frame.Overhead + length;
        if (bytes.Length - start < total)
        {
            return (true, start, null);
        }
        var payload = bytes.Slice(start + Frame.PrefixLength, length);
        var checksum = bytes.Slice(start + Frame.PrefixLength + length, Checksum.ByteCount);
        var expected = Checksum.Of(payload);
        if (expected.First != checksum[0] || expected.Second != checksum[1])
        {
            return (false, start + Frame.HeaderLength, new FrameOutput.Rejected(FrameFailure.ChecksumMismatch));
        }
        return (false, start + total, new FrameOutput.Found(new Frame(type, payload)));
    }

    /// <summary>The index of the first frame header in <paramref name="bytes"/>, or -1.</summary>
    private static int HeaderIndex(ReadOnlySpan<byte> bytes)
    {
        for (var index = 0; index < bytes.Length - 1; index++)
        {
            if (bytes[index] == Frame.HeaderFirst && bytes[index + 1] == Frame.HeaderSecond)
            {
                return index;
            }
        }
        return -1;
    }
}
