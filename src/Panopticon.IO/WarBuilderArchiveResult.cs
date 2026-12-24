namespace Panopticon.IO;

public enum WarBuilderArchiveStatus
{
    Readable,
    Unsupported,
    Failed,
}

public sealed record WarBuilderArchiveResult(string ArchivePath, WarBuilderArchiveStatus Status, string Reason);
