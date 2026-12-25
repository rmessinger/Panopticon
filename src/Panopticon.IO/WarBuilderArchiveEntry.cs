namespace Panopticon.IO;

public sealed record WarBuilderArchiveEntry(
    string FullName,
    uint Length,
    uint Offset,
    uint CompressedLength,
    string ArchivePath,
    string Tag,
    ushort EntryFlags);
