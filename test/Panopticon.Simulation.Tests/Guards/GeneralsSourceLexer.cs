using System;
using System.Collections.Generic;

namespace Panopticon.Tests.Guards;

/// <summary>
/// Token-level C# lexer for the Generals guard. Comments are dropped. String and char literals are kept whole,
/// so raw JSON and other literal content stays visible to the rules.
/// </summary>
public static class GeneralsSourceLexer
{
    private static readonly string[] MultiCharacterOperators =
    [
        "??=", "??", "?.", "?[", "=>", "==", "!=", "<=", ">=", "&&", "||", "::", "->",
        "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=",
    ];

    public static IReadOnlyList<GeneralsSourceToken> Tokenize(string source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var tokens = new List<GeneralsSourceToken>();
        var line = 1;
        var index = 0;
        while (index < source.Length)
        {
            var current = source[index];
            if (current == '\n')
            {
                line++;
                index++;
            }
            else if (char.IsWhiteSpace(current))
            {
                index++;
            }
            else if (At(source, index) == '/' && At(source, index + 1) == '/')
            {
                index = SkipLineComment(source, index);
            }
            else if (At(source, index) == '/' && At(source, index + 1) == '*')
            {
                var end = SkipBlockComment(source, index);
                line += CountNewlines(source, index, end);
                index = end;
            }
            else if (TryScanString(source, index, out var stringEnd))
            {
                tokens.Add(new GeneralsSourceToken(GeneralsSourceTokenKind.String, source[index..stringEnd], line));
                line += CountNewlines(source, index, stringEnd);
                index = stringEnd;
            }
            else if (current == '\'')
            {
                var end = ScanCharLiteral(source, index);
                tokens.Add(new GeneralsSourceToken(GeneralsSourceTokenKind.String, source[index..end], line));
                index = end;
            }
            else if (IsIdentifierStart(source, index))
            {
                var end = ScanIdentifier(source, index);
                tokens.Add(new GeneralsSourceToken(GeneralsSourceTokenKind.Identifier, source[index..end], line));
                index = end;
            }
            else if (char.IsDigit(current) || (current == '.' && char.IsDigit(At(source, index + 1))))
            {
                var end = ScanNumber(source, index);
                tokens.Add(new GeneralsSourceToken(GeneralsSourceTokenKind.Number, source[index..end], line));
                index = end;
            }
            else
            {
                var length = OperatorLength(source, index);
                tokens.Add(new GeneralsSourceToken(GeneralsSourceTokenKind.Punctuation, source.Substring(index, length), line));
                index += length;
            }
        }

        return tokens;
    }

    private static int OperatorLength(string source, int index)
    {
        foreach (var operatorText in MultiCharacterOperators)
        {
            if (index + operatorText.Length <= source.Length
                && string.CompareOrdinal(source, index, operatorText, 0, operatorText.Length) == 0)
            {
                return operatorText.Length;
            }
        }

        return 1;
    }

    private static bool IsIdentifierStart(string source, int index)
    {
        var current = At(source, index);
        if (current == '@')
        {
            current = At(source, index + 1);
        }

        return char.IsLetter(current) || current == '_';
    }

    private static int ScanIdentifier(string source, int index)
    {
        var position = At(source, index) == '@' ? index + 1 : index;
        while (position < source.Length && (char.IsLetterOrDigit(source[position]) || source[position] == '_'))
        {
            position++;
        }

        return position;
    }

    private static int ScanNumber(string source, int index)
    {
        var position = index;
        while (position < source.Length)
        {
            var current = source[position];
            if (char.IsLetterOrDigit(current) || current == '_')
            {
                position++;
            }
            else if (current == '.' && char.IsDigit(At(source, position + 1)))
            {
                position++;
            }
            else
            {
                break;
            }
        }

        return position;
    }

    private static bool TryScanString(string source, int start, out int end)
    {
        var position = start;
        var verbatim = false;
        while (position < source.Length && (source[position] == '$' || source[position] == '@'))
        {
            verbatim |= source[position] == '@';
            position++;
        }

        if (At(source, position) != '"')
        {
            end = start;
            return false;
        }

        if (At(source, position + 1) == '"' && At(source, position + 2) == '"')
        {
            end = ScanRawString(source, position);
        }
        else if (verbatim)
        {
            end = ScanVerbatimString(source, position);
        }
        else
        {
            end = ScanRegularString(source, position);
        }

        return true;
    }

    private static int ScanRawString(string source, int quoteStart)
    {
        var quotes = 0;
        while (At(source, quoteStart + quotes) == '"')
        {
            quotes++;
        }

        var position = quoteStart + quotes;
        while (position < source.Length)
        {
            if (source[position] != '"')
            {
                position++;
                continue;
            }

            var run = 0;
            while (At(source, position + run) == '"')
            {
                run++;
            }

            if (run >= quotes)
            {
                return position + quotes;
            }

            position += run;
        }

        return source.Length;
    }

    private static int ScanVerbatimString(string source, int quoteStart)
    {
        var position = quoteStart + 1;
        while (position < source.Length)
        {
            if (source[position] != '"')
            {
                position++;
            }
            else if (At(source, position + 1) == '"')
            {
                position += 2;
            }
            else
            {
                return position + 1;
            }
        }

        return source.Length;
    }

    private static int ScanRegularString(string source, int quoteStart)
    {
        var position = quoteStart + 1;
        while (position < source.Length)
        {
            var current = source[position];
            if (current == '\\')
            {
                position += 2;
            }
            else if (current == '"')
            {
                return position + 1;
            }
            else if (current == '\n')
            {
                return position;
            }
            else
            {
                position++;
            }
        }

        return Math.Min(position, source.Length);
    }

    private static int ScanCharLiteral(string source, int start)
    {
        var position = start + 1;
        while (position < source.Length)
        {
            var current = source[position];
            if (current == '\\')
            {
                position += 2;
            }
            else if (current == '\'')
            {
                return position + 1;
            }
            else if (current == '\n')
            {
                return position;
            }
            else
            {
                position++;
            }
        }

        return Math.Min(position, source.Length);
    }

    private static int SkipLineComment(string source, int index)
    {
        var position = index;
        while (position < source.Length && source[position] != '\n')
        {
            position++;
        }

        return position;
    }

    private static int SkipBlockComment(string source, int index)
    {
        var end = source.IndexOf("*/", index + 2, StringComparison.Ordinal);
        return end < 0 ? source.Length : end + 2;
    }

    private static int CountNewlines(string source, int start, int end)
    {
        var count = 0;
        for (var position = start; position < end && position < source.Length; position++)
        {
            if (source[position] == '\n')
            {
                count++;
            }
        }

        return count;
    }

    private static char At(string source, int index)
    {
        return index >= 0 && index < source.Length ? source[index] : '\0';
    }
}
