using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// Parsed <c>animation_tables.txt</c>. Each <c>animation_table</c> block names a skeleton type, an ordered list of
/// fragments, and an optional mount table. Member order inside a block is free; a block must name exactly one
/// skeleton type. Tables never include or inherit from one another.
/// </summary>
public sealed class AnimationTableSet
{
    private AnimationTableSet(string path, IReadOnlyDictionary<string, AnimationTable> tables)
    {
        Path = path;
        Tables = tables;
    }

    /// <summary>Path used in error messages.</summary>
    public string Path { get; }

    /// <summary>Tables by name. Names compare case-insensitively.</summary>
    public IReadOnlyDictionary<string, AnimationTable> Tables { get; }

    /// <summary>Parses a SHOGUN 2 tables file. Equivalent to <see cref="Parse(string, string, AnimationTextDialect)"/> with <see cref="AnimationTextDialect.Shogun2"/>.</summary>
    public static AnimationTableSet Parse(string text, string path)
    {
        return Parse(text, path, AnimationTextDialect.Shogun2);
    }

    /// <summary>Parses a tables file in the given dialect. Any malformed or unknown content throws <see cref="InvalidDataException"/> naming the path and line.</summary>
    public static AnimationTableSet Parse(string text, string path, AnimationTextDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrEmpty(path);

        var cursor = AnimationTextSyntax.Tokenize(text, path);
        AnimationTextSyntax.ExpectVersion(cursor);
        var tables = new Dictionary<string, AnimationTable>(StringComparer.OrdinalIgnoreCase);
        while (!cursor.AtEnd)
        {
            var keyword = cursor.Next();
            if (!AnimationTextSyntax.IsWord(keyword, "animation_table"))
            {
                throw cursor.Error(keyword, $"unknown keyword {AnimationTextSyntax.Describe(keyword)}; expected animation_table");
            }

            var table = ParseTable(cursor, keyword, dialect);
            if (!tables.TryAdd(table.Name, table))
            {
                throw cursor.Error(keyword, $"duplicate animation_table '{table.Name}'");
            }
        }

        return new AnimationTableSet(path, tables);
    }

    private static AnimationTable ParseTable(AnimationTextSyntax.Cursor cursor, AnimationTextSyntax.Token keyword, AnimationTextDialect dialect)
    {
        var name = cursor.Identifier(cursor.Next(), "animation_table name");
        var open = cursor.ExpectSymbol("{");
        string? skeletonType = null;
        string? mountTable = null;
        var fragments = new List<AnimationTableFragment>();
        while (!cursor.TryTake("}"))
        {
            if (cursor.AtEnd)
            {
                throw cursor.Error(open, $"unterminated animation_table '{name}'");
            }

            var member = cursor.Next();
            if (member.Kind != AnimationTextSyntax.TokenKind.Word)
            {
                throw cursor.Error(member, $"unexpected {AnimationTextSyntax.Describe(member)} in animation_table '{name}'");
            }

            switch (member.Text)
            {
                case "skeleton_type":
                    if (skeletonType is not null)
                    {
                        throw cursor.Error(member, $"duplicate skeleton_type in animation_table '{name}'");
                    }

                    skeletonType = cursor.Identifier(cursor.Next(), "skeleton type");
                    break;
                case "mount_table":
                    if (mountTable is not null)
                    {
                        throw cursor.Error(member, $"duplicate mount_table in animation_table '{name}'");
                    }

                    mountTable = cursor.Identifier(cursor.Next(), "mount table name");
                    break;
                case "fragment":
                    fragments.Add(ParseFragment(cursor, dialect));
                    break;
                default:
                    throw cursor.Error(member, $"unknown keyword '{member.Text}' in animation_table '{name}'");
            }
        }

        if (skeletonType is null)
        {
            throw cursor.Error(keyword, $"animation_table '{name}' has no skeleton_type");
        }

        return new AnimationTable(name, skeletonType, fragments, mountTable);
    }

    private static AnimationTableFragment ParseFragment(AnimationTextSyntax.Cursor cursor, AnimationTextDialect dialect)
    {
        var name = cursor.Identifier(cursor.Next(), "fragment name");
        var equipment = new List<string>();
        if (cursor.NextIs("default_equipment_display", AnimationTextSyntax.TokenKind.Word))
        {
            cursor.Next();
            var equals = cursor.ExpectSymbol("=");
            if (dialect == AnimationTextDialect.Empire)
            {
                // The Empire data may leave the list empty, so values are read only while they stay on the '=' line.
                while (cursor.NextIsWordOnLine(equals.Line))
                {
                    equipment.Add(cursor.Identifier(cursor.Next(), "equipment display value"));
                    cursor.TryTake(",");
                }
            }
            else
            {
                equipment.Add(cursor.Identifier(cursor.Next(), "equipment display value"));
                while (cursor.TryTake(","))
                {
                    equipment.Add(cursor.Identifier(cursor.Next(), "equipment display value"));
                }
            }
        }

        return new AnimationTableFragment(name, equipment);
    }
}

/// <summary>One <c>animation_table</c> block. <see cref="Fragments"/> keeps file order, which is the override order.</summary>
public sealed record AnimationTable(
    string Name,
    string SkeletonType,
    IReadOnlyList<AnimationTableFragment> Fragments,
    string? MountTable);

/// <summary>One <c>fragment</c> member of a table, with its optional <c>default_equipment_display</c> list.</summary>
public sealed record AnimationTableFragment(string Name, IReadOnlyList<string> DefaultEquipmentDisplay);

/// <summary>
/// Lexing and token-cursor helpers shared by the animation text parsers. Comments run from <c>//</c> to the end of a
/// line outside quotes. Line numbers in errors are 1-based.
/// </summary>
internal static class AnimationTextSyntax
{
    internal const string SupportedVersion = "1";

    private const char ByteOrderMark = '\uFEFF';
    private const string Symbols = "=,{}";

    private static readonly Regex IdentifierPattern = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);
    private static readonly Regex NumberPattern = new(@"^\d+(\.\d+)?$", RegexOptions.CultureInvariant);

    public enum TokenKind
    {
        Word,
        Quoted,
        Symbol,
    }

    public readonly record struct Token(string Text, TokenKind Kind, int Line);

    /// <summary>Splits a file into tokens. A leading UTF-8 byte order mark is ignored.</summary>
    public static Cursor Tokenize(string text, string path)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrEmpty(path);

        var source = text.Length > 0 && text[0] == ByteOrderMark ? text.Substring(1) : text;
        var tokens = new List<Token>();
        var lines = source.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            TokenizeLine(lines[i].TrimEnd('\r'), i + 1, path, tokens);
        }

        return new Cursor(path, tokens);
    }

    public static void ExpectVersion(Cursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);

        cursor.ExpectWord("version");
        var value = cursor.Next();
        if (value.Kind != TokenKind.Word || value.Text != SupportedVersion)
        {
            throw cursor.Error(value, $"unsupported version {Describe(value)}; expected {SupportedVersion}");
        }
    }

    public static bool IsWord(Token token, string text)
    {
        return token.Kind == TokenKind.Word && token.Text == text;
    }

    /// <summary>Quoted token text as written, or the bare word or symbol, for error messages.</summary>
    public static string Describe(Token token)
    {
        return token.Kind == TokenKind.Quoted ? $"\"{token.Text}\"" : $"'{token.Text}'";
    }

    /// <summary>Parses an unsigned decimal number such as <c>0.25</c> or <c>3</c>.</summary>
    public static float ParseNumber(Cursor cursor, Token token)
    {
        ArgumentNullException.ThrowIfNull(cursor);

        if (token.Kind != TokenKind.Word || !NumberPattern.IsMatch(token.Text)
            || !float.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            throw cursor.Error(token, $"expected a number but found {Describe(token)}");
        }

        return value;
    }

    /// <summary>Validates a quoted clip path and returns its text as written. Clip paths end with <c>.anim</c>.</summary>
    public static string ParseClipPath(Cursor cursor, Token token)
    {
        ArgumentNullException.ThrowIfNull(cursor);

        if (token.Kind != TokenKind.Quoted)
        {
            throw cursor.Error(token, $"expected a quoted path but found {Describe(token)}");
        }

        if (!token.Text.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
        {
            throw cursor.Error(token, $"clip path {Describe(token)} does not end with .anim");
        }

        return token.Text;
    }

    /// <summary>Lowercase, forward-slash pack path with no leading slash, as the file system keys entries.</summary>
    public static string NormalizePackPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
    }

    public static bool IsIdentifier(string text)
    {
        return IdentifierPattern.IsMatch(text);
    }

    private static void TokenizeLine(string line, int number, string path, List<Token> tokens)
    {
        var end = CommentStart(line);
        var i = 0;
        while (i < end)
        {
            var c = line[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '"')
            {
                var close = line.IndexOf('"', i + 1, end - i - 1);
                if (close < 0)
                {
                    throw Failure(path, number, "unterminated quoted string");
                }

                tokens.Add(new Token(line.Substring(i + 1, close - i - 1), TokenKind.Quoted, number));
                i = close + 1;
                continue;
            }

            if (Symbols.IndexOf(c) >= 0)
            {
                tokens.Add(new Token(c.ToString(), TokenKind.Symbol, number));
                i++;
                continue;
            }

            var start = i;
            while (i < end && !char.IsWhiteSpace(line[i]) && line[i] != '"' && Symbols.IndexOf(line[i]) < 0)
            {
                i++;
            }

            tokens.Add(new Token(line.Substring(start, i - start), TokenKind.Word, number));
        }
    }

    private static int CommentStart(string line)
    {
        var inQuote = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                inQuote = !inQuote;
            }
            else if (!inQuote && line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/')
            {
                return i;
            }
        }

        return line.Length;
    }

    private static InvalidDataException Failure(string path, int line, string message)
    {
        return new InvalidDataException($"{path}:{line}: {message}");
    }

    /// <summary>Forward cursor over the tokens of one file. Every error names the path and the token's line.</summary>
    public sealed class Cursor
    {
        private readonly List<Token> _tokens;
        private int _index;

        internal Cursor(string path, List<Token> tokens)
        {
            Path = path;
            _tokens = tokens;
        }

        public string Path { get; }

        public bool AtEnd => _index >= _tokens.Count;

        public Token Next()
        {
            if (AtEnd)
            {
                throw ErrorAtEnd("unexpected end of file");
            }

            return _tokens[_index++];
        }

        public bool NextIs(string text, TokenKind kind)
        {
            return !AtEnd && _tokens[_index].Kind == kind && _tokens[_index].Text == text;
        }

        /// <summary>Line of the most recently consumed token.</summary>
        public int LastConsumedLine => _tokens[_index - 1].Line;

        public bool NextIsWordOnLine(int line)
        {
            return !AtEnd && _tokens[_index].Kind == TokenKind.Word && _tokens[_index].Line == line;
        }

        public bool TryTake(string symbol)
        {
            if (!NextIs(symbol, TokenKind.Symbol))
            {
                return false;
            }

            _index++;
            return true;
        }

        public void ExpectWord(string text)
        {
            var token = Next();
            if (!IsWord(token, text))
            {
                throw Error(token, $"expected '{text}' but found {Describe(token)}");
            }
        }

        public Token ExpectSymbol(string symbol)
        {
            var token = Next();
            if (token.Kind != TokenKind.Symbol || token.Text != symbol)
            {
                throw Error(token, $"expected '{symbol}' but found {Describe(token)}");
            }

            return token;
        }

        public string Identifier(Token token, string what)
        {
            if (token.Kind != TokenKind.Word || !IsIdentifier(token.Text))
            {
                throw Error(token, $"expected {what} but found {Describe(token)}");
            }

            return token.Text;
        }

        public InvalidDataException Error(Token token, string message)
        {
            return Failure(Path, token.Line, message);
        }

        public InvalidDataException ErrorAtEnd(string message)
        {
            var line = _tokens.Count == 0 ? 1 : _tokens[^1].Line;
            return Failure(Path, line, message);
        }
    }
}
