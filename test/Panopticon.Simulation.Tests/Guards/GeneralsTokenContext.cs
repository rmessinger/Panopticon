namespace Panopticon.Tests.Guards;

/// <summary>
/// Context of one token. <c>InDefault</c>: inside a parameter default, member initializer, <c>??</c> or ternary-else
/// value. <c>InCallArgument</c>: directly inside a call or constructor argument list. <c>Excluded</c>: inside <c>nameof</c>.
/// </summary>
public readonly record struct GeneralsTokenContext(bool InDefault, bool InCallArgument, bool Excluded);
