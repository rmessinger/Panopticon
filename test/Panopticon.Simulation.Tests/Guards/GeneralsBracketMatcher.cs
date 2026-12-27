using System;
using System.Collections.Generic;

namespace Panopticon.Tests.Guards;

/// <summary>Pairs each opening bracket token with its closing token.</summary>
public static class GeneralsBracketMatcher
{
    /// <summary>Returns the closing token index for each opening bracket index, and -1 for every other index.</summary>
    public static int[] Match(IReadOnlyList<GeneralsSourceToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        var matches = new int[tokens.Count];
        Array.Fill(matches, -1);
        var open = new Stack<int>();
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind != GeneralsSourceTokenKind.Punctuation)
            {
                continue;
            }

            switch (token.Text)
            {
                case "(":
                case "[":
                case "{":
                    open.Push(index);
                    break;
                case ")":
                case "]":
                case "}":
                    if (open.Count > 0)
                    {
                        matches[open.Pop()] = index;
                    }

                    break;
            }
        }

        return matches;
    }
}
