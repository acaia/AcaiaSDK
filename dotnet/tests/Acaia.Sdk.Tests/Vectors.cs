using System.Globalization;
using System.Text.Json;

namespace Acaia.Sdk.Tests;

/// <summary>Loads the shared test vectors in <c>protocol/vectors</c>, described in its README.</summary>
internal static class Vectors
{
    /// <summary>The schema version this loader understands.</summary>
    private const int SupportedSchema = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly Lazy<string> Directory = new(FindDirectory);

    /// <summary>Loads the cases of one vector file.</summary>
    /// <typeparam name="T">The type each case decodes to.</typeparam>
    /// <param name="name">The file name, for example <c>checksum.json</c>.</param>
    /// <returns>The cases in file order.</returns>
    public static IReadOnlyList<T> Load<T>(string name)
    {
        var path = Path.Combine(Directory.Value, name);
        var file = JsonSerializer.Deserialize<VectorFile<T>>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException($"{path} is empty.");
        if (file.Schema != SupportedSchema)
        {
            throw new InvalidDataException($"{path} has the unsupported schema {file.Schema}.");
        }
        return file.Cases;
    }

    /// <summary>The names of the cases of one vector file, as theory data.</summary>
    /// <param name="file">The file name.</param>
    /// <returns>The names.</returns>
    public static TheoryData<string> Names(string file)
    {
        var data = new TheoryData<string>();
        foreach (var vector in Load<NamedCase>(file))
        {
            data.Add(vector.Name);
        }
        return data;
    }

    /// <summary>Finds one case of a vector file by its name.</summary>
    /// <typeparam name="T">The type each case decodes to.</typeparam>
    /// <param name="file">The file name.</param>
    /// <param name="name">The name of the case.</param>
    /// <param name="nameOf">Reads the name of a case.</param>
    /// <returns>The case.</returns>
    public static T Case<T>(string file, string name, Func<T, string> nameOf) =>
        Load<T>(file).Single(vector => nameOf(vector) == name);

    /// <summary>Parses a byte string such as <c>EF DD 00</c>.</summary>
    /// <param name="hex">Two-digit hexadecimal bytes separated by single spaces. May be empty.</param>
    /// <returns>The bytes.</returns>
    public static byte[] Bytes(string hex) =>
        [.. hex.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ParseByte)];

    private static byte ParseByte(string token)
    {
        if (token.Length != 2 || !byte.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            throw new FormatException($"'{token}' is not a two-digit hexadecimal byte.");
        }
        return value;
    }

    /// <summary>Walks up from the test binaries to the repository's <c>protocol/vectors</c> directory.</summary>
    private static string FindDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "protocol", "vectors");
            if (System.IO.Directory.Exists(candidate))
            {
                return candidate;
            }
        }
        throw new DirectoryNotFoundException("protocol/vectors was not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The top-level object of a vector file.</summary>
    private sealed record VectorFile<T>(int Schema, List<T> Cases);

    /// <summary>Any case, read for its name only.</summary>
    private sealed record NamedCase(string Name);
}
