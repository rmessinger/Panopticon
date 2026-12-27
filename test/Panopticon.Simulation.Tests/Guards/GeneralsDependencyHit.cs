namespace Panopticon.Tests.Guards;

/// <summary>One flagged occurrence in a shared source file. <c>RelativePath</c> uses forward slashes from the repository root.</summary>
public sealed record GeneralsDependencyHit(string RelativePath, int Line, GeneralsDependencyRule Rule, string Text);
