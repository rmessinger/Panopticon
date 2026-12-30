using System.Collections.Generic;
using System.Linq;

namespace Panopticon.FileFormats.W3d;

internal sealed class W3dParseContext
{
    private readonly Stack<ChunkStackEntry> _chunkParsingStack = new();

    public List<W3dParseDiagnostic> Diagnostics { get; } = [];

    public long CurrentEndPosition => _chunkParsingStack.Peek().EndPosition;

    public string CurrentChunkPath => string.Join("/", _chunkParsingStack.Reverse().Select(entry => entry.ChunkType));

    public void PushChunk(string chunkType, long endPosition)
    {
        _chunkParsingStack.Push(new ChunkStackEntry(chunkType, endPosition));
    }

    public void PopAsset()
    {
        _chunkParsingStack.Pop();
    }

    public void AddDiagnostic(W3dParseDiagnostic diagnostic)
    {
        Diagnostics.Add(diagnostic);
    }

    private readonly record struct ChunkStackEntry(string ChunkType, long EndPosition);
}
