using System;
using System.Collections.Generic;

namespace Panopticon.Tests.Guards;

/// <summary>
/// Assigns each token its <see cref="GeneralsTokenContext"/> with a stack of bracket and header frames. Headers
/// decide whether a brace opens a type body, a method body, or an initializer. Token-level only: no semantic model.
/// </summary>
public static class GeneralsSourceAnalyzer
{
    private static readonly HashSet<string> TypeKeywords = new(StringComparer.Ordinal)
    {
        "class", "struct", "record", "interface", "enum", "namespace",
    };

    private static readonly HashSet<string> ControlKeywords = new(StringComparer.Ordinal)
    {
        "if", "else", "for", "foreach", "while", "do", "try", "catch", "finally", "using", "lock", "fixed", "switch",
        "checked", "unchecked",
    };

    private static readonly HashSet<string> ExpressionKeywords = new(StringComparer.Ordinal)
    {
        "return", "new", "await", "throw", "in", "is", "as", "when", "case", "yield", "not", "and", "or", "nameof",
        "typeof", "default", "sizeof", "base", "this", "out", "ref", "goto", "null", "true", "false", "operator",
    };

    private static readonly HashSet<string> AccessorOrBlockFollowers = new(StringComparer.Ordinal)
    {
        "=>", "else", "try", "do", "finally", "get", "set", "init", "add", "remove", "unchecked", "checked",
    };

    private static readonly HashSet<string> ComparisonBefore = new(StringComparer.Ordinal)
    {
        "==", "!=", "<", ">", "<=", ">=", "is", "not", "and", "or", "case",
    };

    private static readonly HashSet<string> ComparisonAfter = new(StringComparer.Ordinal)
    {
        "==", "!=", "<", ">", "<=", ">=", "=>", "and", "or",
    };

    public static IReadOnlyList<GeneralsTokenContext> Analyze(IReadOnlyList<GeneralsSourceToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        var matches = GeneralsBracketMatcher.Match(tokens);
        var stack = new List<Frame> { new(GeneralsFrameKind.Root) };
        var contexts = new GeneralsTokenContext[tokens.Count];
        for (var index = 0; index < tokens.Count; index++)
        {
            contexts[index] = Snapshot(stack);
            Apply(tokens, matches, index, stack);
        }

        return contexts;
    }

    /// <summary>True when the token span <paramref name="first"/> to <paramref name="last"/> is next to a comparison, an <c>is</c> or <c>case</c> pattern, or a switch arm.</summary>
    public static bool IsComparisonOrPattern(IReadOnlyList<GeneralsSourceToken> tokens, int first, int last)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        return ComparisonBefore.Contains(Text(tokens, first - 1)) || ComparisonAfter.Contains(Text(tokens, last + 1));
    }

    private static GeneralsTokenContext Snapshot(List<Frame> stack)
    {
        var inDefault = false;
        var excluded = false;
        foreach (var frame in stack)
        {
            inDefault |= frame.Region;
            excluded |= frame.Kind == GeneralsFrameKind.Excluded;
        }

        var inCall = false;
        for (var level = stack.Count - 1; level >= 0; level--)
        {
            var kind = stack[level].Kind;
            if (kind == GeneralsFrameKind.ParenCall)
            {
                inCall = true;
                break;
            }

            if (kind is not (GeneralsFrameKind.Collection or GeneralsFrameKind.Index or GeneralsFrameKind.Init))
            {
                break;
            }
        }

        return new GeneralsTokenContext(inDefault, inCall, excluded);
    }

    private static void Apply(IReadOnlyList<GeneralsSourceToken> tokens, int[] matches, int index, List<Frame> stack)
    {
        var token = tokens[index];
        if (token.Kind != GeneralsSourceTokenKind.Punctuation)
        {
            return;
        }

        var top = stack[^1];
        switch (token.Text)
        {
            case "{":
                stack.Add(new Frame(ClassifyBrace(tokens, index)));
                break;
            case "}":
                PopTo(stack, IsBraceKind);
                break;
            case "(":
                stack.Add(new Frame(ClassifyParen(tokens, index, top.Kind)));
                break;
            case ")":
                PopTo(stack, IsParenKind);
                break;
            case "[":
                stack.Add(new Frame(ClassifyBracket(tokens, matches, index, top.Kind)));
                break;
            case "]":
                PopTo(stack, IsBracketKind);
                break;
            case ";":
            case ",":
                top.Region = false;
                top.PendingTernary = 0;
                break;
            case "=":
                if (top.Kind is GeneralsFrameKind.Root or GeneralsFrameKind.Type or GeneralsFrameKind.Init or GeneralsFrameKind.ParenParam)
                {
                    top.Region = true;
                }

                break;
            case "=>":
                if (top.Kind is GeneralsFrameKind.Root or GeneralsFrameKind.Type && Text(tokens, index - 1) != ")")
                {
                    top.Region = true;
                }

                break;
            case "??":
            case "??=":
                top.Region = true;
                break;
            case "?":
                if (!IsNullableMarker(tokens, index))
                {
                    top.PendingTernary++;
                }

                break;
            case ":":
                if (top.PendingTernary > 0)
                {
                    top.PendingTernary--;
                    top.Region = true;
                }

                break;
        }
    }

    private static void PopTo(List<Frame> stack, Func<GeneralsFrameKind, bool> closes)
    {
        while (stack.Count > 1 && !closes(stack[^1].Kind))
        {
            stack.RemoveAt(stack.Count - 1);
        }

        if (stack.Count > 1)
        {
            stack.RemoveAt(stack.Count - 1);
        }
    }

    private static bool IsBraceKind(GeneralsFrameKind kind)
    {
        return kind is GeneralsFrameKind.Type or GeneralsFrameKind.Body or GeneralsFrameKind.Init or GeneralsFrameKind.Switch;
    }

    private static bool IsParenKind(GeneralsFrameKind kind)
    {
        return kind is GeneralsFrameKind.ParenCall or GeneralsFrameKind.ParenParam or GeneralsFrameKind.ParenAttr or GeneralsFrameKind.Excluded;
    }

    private static bool IsBracketKind(GeneralsFrameKind kind)
    {
        return kind is GeneralsFrameKind.Index or GeneralsFrameKind.Collection or GeneralsFrameKind.BracketAttr;
    }

    private static GeneralsFrameKind ClassifyBrace(IReadOnlyList<GeneralsSourceToken> tokens, int brace)
    {
        var start = HeaderStart(tokens, brace);
        var previous = Text(tokens, brace - 1);
        if (previous == "switch")
        {
            return GeneralsFrameKind.Switch;
        }

        if (start < brace && ControlKeywords.Contains(tokens[start].Text))
        {
            return GeneralsFrameKind.Body;
        }

        if (HasTypeDeclaration(tokens, start, brace))
        {
            return GeneralsFrameKind.Type;
        }

        if (HeaderHasIdentifier(tokens, start, brace, "where"))
        {
            return GeneralsFrameKind.Body;
        }

        if (previous == "=" || HeaderHasIdentifier(tokens, start, brace, "new"))
        {
            return GeneralsFrameKind.Init;
        }

        if (previous == ")" || AccessorOrBlockFollowers.Contains(previous))
        {
            return GeneralsFrameKind.Body;
        }

        return GeneralsFrameKind.Type;
    }

    private static GeneralsFrameKind ClassifyParen(IReadOnlyList<GeneralsSourceToken> tokens, int paren, GeneralsFrameKind top)
    {
        if (Text(tokens, paren - 1) == "nameof" || top == GeneralsFrameKind.Excluded)
        {
            return GeneralsFrameKind.Excluded;
        }

        if (top is GeneralsFrameKind.ParenAttr or GeneralsFrameKind.BracketAttr)
        {
            return GeneralsFrameKind.ParenAttr;
        }

        return IsParameterListOpen(tokens, paren) ? GeneralsFrameKind.ParenParam : GeneralsFrameKind.ParenCall;
    }

    private static GeneralsFrameKind ClassifyBracket(IReadOnlyList<GeneralsSourceToken> tokens, int[] matches, int bracket, GeneralsFrameKind top)
    {
        if (top == GeneralsFrameKind.ParenAttr)
        {
            return GeneralsFrameKind.Collection;
        }

        if (IsIndexerPrefix(tokens, bracket - 1))
        {
            return GeneralsFrameKind.Index;
        }

        return IsAttributePosition(tokens, matches, bracket, top) ? GeneralsFrameKind.BracketAttr : GeneralsFrameKind.Collection;
    }

    private static bool IsAttributePosition(IReadOnlyList<GeneralsSourceToken> tokens, int[] matches, int bracket, GeneralsFrameKind top)
    {
        var previous = Text(tokens, bracket - 1);
        var startsDeclaration = previous is "" or "{" or "}" or ";" or "]";
        var inParameterOrAttribute = previous is "(" or "," && top is GeneralsFrameKind.ParenParam or GeneralsFrameKind.BracketAttr;
        if (!startsDeclaration && !inParameterOrAttribute)
        {
            return false;
        }

        if (bracket + 1 >= tokens.Count || tokens[bracket + 1].Kind != GeneralsSourceTokenKind.Identifier)
        {
            return false;
        }

        var close = matches[bracket];
        return close >= 0 && Text(tokens, close + 1) != "=";
    }

    private static bool IsIndexerPrefix(IReadOnlyList<GeneralsSourceToken> tokens, int index)
    {
        if (index < 0)
        {
            return false;
        }

        var token = tokens[index];
        if (token.Kind == GeneralsSourceTokenKind.Identifier)
        {
            return token.Text == "this" || !ExpressionKeywords.Contains(token.Text) && !ControlKeywords.Contains(token.Text);
        }

        return token.Kind == GeneralsSourceTokenKind.Punctuation && token.Text == ")";
    }

    private static bool IsParameterListOpen(IReadOnlyList<GeneralsSourceToken> tokens, int paren)
    {
        var previous = At(tokens, paren - 1);
        var beforePrevious = At(tokens, paren - 2);
        if (previous is null || previous.Kind != GeneralsSourceTokenKind.Identifier || IsKeyword(previous.Text))
        {
            return false;
        }

        if (beforePrevious is null)
        {
            return false;
        }

        if (beforePrevious.Kind == GeneralsSourceTokenKind.Identifier)
        {
            return !IsKeyword(beforePrevious.Text);
        }

        return beforePrevious.Text is ">" or "]";
    }

    private static bool IsKeyword(string text)
    {
        return ControlKeywords.Contains(text) || ExpressionKeywords.Contains(text);
    }

    private static bool IsNullableMarker(IReadOnlyList<GeneralsSourceToken> tokens, int question)
    {
        var next = At(tokens, question + 1);
        var after = At(tokens, question + 2);
        if (next is null || next.Kind != GeneralsSourceTokenKind.Identifier || after is null)
        {
            return false;
        }

        return after.Text is ";" or "," or ")" or "=" or "}" or "{" or "=>";
    }

    private static bool HasTypeDeclaration(IReadOnlyList<GeneralsSourceToken> tokens, int start, int brace)
    {
        for (var index = start; index < brace; index++)
        {
            var token = tokens[index];
            if (token.Kind != GeneralsSourceTokenKind.Identifier || !TypeKeywords.Contains(token.Text))
            {
                continue;
            }

            if (index > start && tokens[index - 1].Text == ":")
            {
                continue;
            }

            if (token.Text == "record" && !(index + 1 < brace && tokens[index + 1].Kind == GeneralsSourceTokenKind.Identifier))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static bool HeaderHasIdentifier(IReadOnlyList<GeneralsSourceToken> tokens, int start, int brace, string text)
    {
        for (var index = start; index < brace; index++)
        {
            if (tokens[index].Kind == GeneralsSourceTokenKind.Identifier && tokens[index].Text == text)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>First token of the header that ends at the brace: the token after the nearest unmatched boundary.</summary>
    private static int HeaderStart(IReadOnlyList<GeneralsSourceToken> tokens, int brace)
    {
        var depth = 0;
        for (var index = brace - 1; index >= 0; index--)
        {
            var token = tokens[index];
            if (token.Kind != GeneralsSourceTokenKind.Punctuation)
            {
                continue;
            }

            switch (token.Text)
            {
                case ")":
                case "]":
                    depth++;
                    break;
                case "(":
                case "[":
                    if (depth == 0)
                    {
                        return index + 1;
                    }

                    depth--;
                    break;
                case ";":
                case "{":
                case "}":
                    if (depth == 0)
                    {
                        return index + 1;
                    }

                    break;
            }
        }

        return 0;
    }

    private static string Text(IReadOnlyList<GeneralsSourceToken> tokens, int index)
    {
        return At(tokens, index)?.Text ?? "";
    }

    private static GeneralsSourceToken? At(IReadOnlyList<GeneralsSourceToken> tokens, int index)
    {
        return index >= 0 && index < tokens.Count ? tokens[index] : null;
    }

    private sealed class Frame
    {
        public Frame(GeneralsFrameKind kind)
        {
            Kind = kind;
        }

        public GeneralsFrameKind Kind { get; }

        public bool Region { get; set; }

        public int PendingTernary { get; set; }
    }
}
