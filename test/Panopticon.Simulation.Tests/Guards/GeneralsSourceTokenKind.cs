namespace Panopticon.Tests.Guards;

/// <summary>Token categories produced by <see cref="GeneralsSourceLexer"/>.</summary>
public enum GeneralsSourceTokenKind
{
    Identifier,
    Number,

    /// <summary>String or char literal, including its quotes and any prefix.</summary>
    String,
    Punctuation,
}
