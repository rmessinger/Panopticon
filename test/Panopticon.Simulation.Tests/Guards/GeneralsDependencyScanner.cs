using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Panopticon.Tests.Guards;

/// <summary>
/// Applies the five Generals dependency rules to shared source text. Matching is token-level: comments are ignored,
/// and a value is "in a default" when it sits in a parameter default, member initializer, <c>??</c> fallback, or
/// ternary else-branch. Version comparisons, <c>is</c> and <c>case</c> patterns, and switch arms are never flagged.
/// </summary>
public static class GeneralsDependencyScanner
{
    /// <summary>Files that implement installation discovery. They may read the discovery variables.</summary>
    private static readonly HashSet<string> SharedDiscoveryFiles = new(StringComparer.Ordinal)
    {
        "src/Panopticon.Simulation/Data/InstallationLocator.cs",
        "src/Panopticon.Simulation/Data/SteamInstallationLocator.cs",
    };

    private static readonly Regex StockContentName = new(
        @"\b(?:GrassType1|FactionAmerica|FactionGLA|FactionChina)\b",
        RegexOptions.CultureInvariant);

    private const int MaxExcerptLength = 200;

    public static GeneralsScanResult ScanRepository(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        var files = GeneralsSourceFiles.EnumerateSharedSources(root);
        var hits = new List<GeneralsDependencyHit>();
        foreach (var relative in files)
        {
            hits.AddRange(ScanSource(relative, File.ReadAllText(Path.Combine(root, relative))));
        }

        return new GeneralsScanResult(files.Count, hits);
    }

    public static IReadOnlyList<GeneralsDependencyHit> ScanSource(string relativePath, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(source);

        var tokens = GeneralsSourceLexer.Tokenize(source);
        var contexts = GeneralsSourceAnalyzer.Analyze(tokens);
        var matches = GeneralsBracketMatcher.Match(tokens);
        var lines = source.Split('\n');
        var isDiscoveryFile = SharedDiscoveryFiles.Contains(relativePath);
        var hits = new List<GeneralsDependencyHit>();

        for (var index = 0; index < tokens.Count; index++)
        {
            var context = contexts[index];
            if (context.Excluded)
            {
                continue;
            }

            var token = tokens[index];
            if (IsFirstMatchSelection(tokens, matches, index))
            {
                Add(hits, relativePath, lines, token.Line, GeneralsDependencyRule.FirstMatchDiscovery);
            }

            if (!isDiscoveryFile && IsEnvironmentPathLiteral(tokens, index))
            {
                Add(hits, relativePath, lines, token.Line, GeneralsDependencyRule.EnvironmentPathRead);
            }

            if (Text(tokens, index) == "GeneralsDefinition"
                && Text(tokens, index + 1) == "."
                && Text(tokens, index + 2) == "Instance"
                && context.InDefault)
            {
                Add(hits, relativePath, lines, token.Line, GeneralsDependencyRule.DefinitionInstanceDefault);
            }

            if (Text(tokens, index) == "SageGame"
                && Text(tokens, index + 1) == "."
                && Text(tokens, index + 2) == "CncGenerals"
                && (context.InDefault || context.InCallArgument)
                && !GeneralsSourceAnalyzer.IsComparisonOrPattern(tokens, index, index + 2))
            {
                Add(hits, relativePath, lines, token.Line, GeneralsDependencyRule.SageGameDefault);
            }

            if (token.Kind == GeneralsSourceTokenKind.String && context.InDefault && StockContentName.IsMatch(token.Text))
            {
                Add(hits, relativePath, lines, token.Line, GeneralsDependencyRule.StockContentNameDefault);
            }
        }

        return hits;
    }

    /// <summary>
    /// <c>FindAllInstallations(...)</c>, <c>FindInstallations(...)</c>, or <c>GameInstallation.FindAll(...)</c> followed directly by <c>First</c>,
    /// <c>FirstOrDefault</c>, or an index. Only the chained form is matched; a result stored in a variable is not.
    /// </summary>
    private static bool IsFirstMatchSelection(IReadOnlyList<GeneralsSourceToken> tokens, int[] matches, int index)
    {
        int open;
        if (Text(tokens, index) is "FindAllInstallations" or "FindInstallations" && Text(tokens, index + 1) == "(")
        {
            open = index + 1;
        }
        else if (Text(tokens, index) == "FindAll"
                 && Text(tokens, index - 1) == "."
                 && Text(tokens, index - 2) == "GameInstallation"
                 && Text(tokens, index + 1) == "(")
        {
            open = index + 1;
        }
        else
        {
            return false;
        }

        var close = matches[open];
        if (close < 0)
        {
            return false;
        }

        var next = close + 1;
        while (Text(tokens, next) == "."
               && Text(tokens, next + 1) is "ToList" or "ToArray"
               && Text(tokens, next + 2) == "("
               && Text(tokens, next + 3) == ")")
        {
            next += 4;
        }

        if (Text(tokens, next) == "[")
        {
            return true;
        }

        return Text(tokens, next) == "."
               && Text(tokens, next + 1) is "First" or "FirstOrDefault"
               && Text(tokens, next + 2) == "(";
    }

    private static bool IsEnvironmentPathLiteral(IReadOnlyList<GeneralsSourceToken> tokens, int index)
    {
        var token = tokens[index];
        if (token.Kind != GeneralsSourceTokenKind.String || token.Text is not ("\"CNC_GENERALS_PATH\"" or "\"CNC_GENERALS_ZH_PATH\""))
        {
            return false;
        }

        // `env["CNC_GENERALS_PATH"] = value` writes a child process environment; it does not read the install path.
        return !(Text(tokens, index + 1) == "]" && Text(tokens, index + 2) == "=");
    }

    private static void Add(List<GeneralsDependencyHit> hits, string relativePath, string[] lines, int line, GeneralsDependencyRule rule)
    {
        hits.Add(new GeneralsDependencyHit(relativePath, line, rule, Excerpt(lines, line)));
    }

    private static string Excerpt(string[] lines, int line)
    {
        var text = line - 1 < lines.Length ? lines[line - 1].Trim() : string.Empty;
        return text.Length > MaxExcerptLength ? text[..MaxExcerptLength] + "..." : text;
    }

    private static string Text(IReadOnlyList<GeneralsSourceToken> tokens, int index)
    {
        return index >= 0 && index < tokens.Count ? tokens[index].Text : string.Empty;
    }
}
