using System.Collections.Generic;

namespace Panopticon.Tests.Guards;

/// <summary>Result of one repository scan: the number of files read and every hit, ordered by path and line.</summary>
public sealed record GeneralsScanResult(int FilesScanned, IReadOnlyList<GeneralsDependencyHit> Hits);
