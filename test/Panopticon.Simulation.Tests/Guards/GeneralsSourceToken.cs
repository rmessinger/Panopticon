namespace Panopticon.Tests.Guards;

/// <summary>One lexical token with the 1-based line where it starts.</summary>
public sealed record GeneralsSourceToken(GeneralsSourceTokenKind Kind, string Text, int Line);
