using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// Parsed marker sidecar: a <c>.txt</c> beside an <c>.anim</c> with <c>Marker name: X</c>, <c>Position: T</c>,
/// <c>Type: Generic</c> records. These are audio and event timings, not animation data. The first token accepts
/// <c>SMarker</c> and <c>MMarker</c> as well, because two data files typo it.
/// </summary>
public sealed class AnimationMarkerFile
{
    private static readonly string[] Keywords = { "Marker", "SMarker", "MMarker" };
    private static readonly Regex SecondsAndMilliseconds = new(@"^(?:(\d+)\s*s)?\s*(?:(\d+)\s*ms)?$", RegexOptions.CultureInvariant);
    private static readonly Regex MinutesSecondsFraction = new(@"^\d+:\d+\.\d+$", RegexOptions.CultureInvariant);
    private static readonly Regex MarkerName = new(@"^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant);

    private AnimationMarkerFile(string path, IReadOnlyList<AnimationMarker> markers)
    {
        Path = path;
        Markers = markers;
    }

    /// <summary>Path used in error messages.</summary>
    public string Path { get; }

    /// <summary>Records in file order.</summary>
    public IReadOnlyList<AnimationMarker> Markers { get; }

    /// <summary>Parses a marker sidecar. Malformed records throw <see cref="InvalidDataException"/> naming the path and line.</summary>
    public static AnimationMarkerFile Parse(string text, string path)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrEmpty(path);

        var cursor = AnimationTextSyntax.Tokenize(text, path);
        var markers = new List<AnimationMarker>();
        while (!cursor.AtEnd)
        {
            var keyword = cursor.Next();
            if (keyword.Kind != AnimationTextSyntax.TokenKind.Word || Array.IndexOf(Keywords, keyword.Text) < 0)
            {
                throw cursor.Error(keyword, $"unknown keyword {AnimationTextSyntax.Describe(keyword)}; expected Marker, SMarker or MMarker");
            }

            cursor.ExpectWord("name:");
            var nameToken = cursor.Next();
            if (nameToken.Kind != AnimationTextSyntax.TokenKind.Word || !MarkerName.IsMatch(nameToken.Text))
            {
                throw cursor.Error(nameToken, $"expected a marker name but found {AnimationTextSyntax.Describe(nameToken)}");
            }

            cursor.ExpectWord("Position:");
            var positionWords = new List<AnimationTextSyntax.Token>();
            while (!cursor.NextIs("Type:", AnimationTextSyntax.TokenKind.Word))
            {
                if (cursor.AtEnd)
                {
                    throw cursor.Error(keyword, $"marker '{nameToken.Text}' has no Type: line");
                }

                positionWords.Add(cursor.Next());
            }

            if (positionWords.Count == 0)
            {
                throw cursor.Error(keyword, $"marker '{nameToken.Text}' has an empty Position:");
            }

            var time = ParsePosition(cursor, positionWords, out var positionText);
            cursor.ExpectWord("Type:");
            var typeToken = cursor.Next();
            if (!AnimationTextSyntax.IsWord(typeToken, "Generic"))
            {
                throw cursor.Error(typeToken, $"expected Generic but found {AnimationTextSyntax.Describe(typeToken)}");
            }

            markers.Add(new AnimationMarker(keyword.Line, keyword.Text, nameToken.Text, positionText, time, typeToken.Text));
        }

        return new AnimationMarkerFile(path, markers);
    }

    /// <summary>
    /// Reads <c>Ns [Nms]</c>, <c>Nms</c>, or <c>M:S.F</c>. The colon form's time unit is not established by the data,
    /// so it yields no <see cref="TimeSpan"/> and only its text is kept.
    /// </summary>
    private static TimeSpan? ParsePosition(
        AnimationTextSyntax.Cursor cursor,
        List<AnimationTextSyntax.Token> words,
        out string positionText)
    {
        foreach (var word in words)
        {
            if (word.Kind != AnimationTextSyntax.TokenKind.Word)
            {
                throw cursor.Error(word, $"unexpected {AnimationTextSyntax.Describe(word)} in Position:");
            }
        }

        positionText = string.Join(' ', words.ConvertAll(word => word.Text));
        if (MinutesSecondsFraction.IsMatch(positionText))
        {
            return null;
        }

        var match = SecondsAndMilliseconds.Match(positionText);
        if (!match.Success || (!match.Groups[1].Success && !match.Groups[2].Success))
        {
            throw cursor.Error(words[0], $"unrecognised Position form '{positionText}'");
        }

        var seconds = match.Groups[1].Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        var milliseconds = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        return TimeSpan.FromMilliseconds((seconds * 1000L) + milliseconds);
    }
}

/// <summary>
/// One marker record. <see cref="Keyword"/> is the first token as written (<c>Marker</c>, <c>SMarker</c>, or <c>MMarker</c>).
/// <see cref="Time"/> is null for the <c>M:S.F</c> position form; <see cref="PositionText"/> keeps the source text.
/// </summary>
public sealed record AnimationMarker(
    int Line,
    string Keyword,
    string Name,
    string PositionText,
    TimeSpan? Time,
    string Type);
