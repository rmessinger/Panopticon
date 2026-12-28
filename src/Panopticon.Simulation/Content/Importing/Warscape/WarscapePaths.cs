#nullable enable

using System;
using System.IO;
using System.Text;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>Path and text helpers shared by the Warscape binders.</summary>
internal static class WarscapePaths
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Forward-slash form of a data path. Case is kept as written.</summary>
    public static string Normalize(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Replace('\\', '/');
    }

    public static string Combine(string directory, string name)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentException.ThrowIfNullOrEmpty(name);
        return directory.Length == 0 ? name : directory + "/" + name;
    }

    public static bool Exists(FileSystem fileSystem, string path)
    {
        return fileSystem.GetFile(path) is not null;
    }

    public static string MissingReason(string path)
    {
        return $"file '{path}' is not in the packs";
    }

    /// <summary>Reads a UTF-8 text file. Throws <see cref="InvalidDataException"/> when it is absent or not valid UTF-8.</summary>
    public static string ReadText(FileSystem fileSystem, string path)
    {
        var entry = fileSystem.GetFile(path) ?? throw new InvalidDataException($"Text file '{path}' is not in the packs.");
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        try
        {
            return StrictUtf8.GetString(buffer.ToArray());
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"Text file '{path}' is not valid UTF-8.", exception);
        }
    }
}
