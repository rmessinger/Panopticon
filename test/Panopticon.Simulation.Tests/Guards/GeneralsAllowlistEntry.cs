namespace Panopticon.Tests.Guards;

/// <summary>A justified exception: the number of hits a rule may report in one file, with the reason.</summary>
public sealed record GeneralsAllowlistEntry(string RelativePath, GeneralsDependencyRule Rule, int Count, string Reason);
