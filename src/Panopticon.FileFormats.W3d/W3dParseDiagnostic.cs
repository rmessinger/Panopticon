namespace Panopticon.FileFormats.W3d;

public sealed record W3dParseDiagnostic(string Code, string ChunkPath, long Offset, string Message)
{
    public bool IsPreserved { get; init; }
}
