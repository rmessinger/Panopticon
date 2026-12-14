using System.IO;
using System.Text;
using Panopticon.IO;

namespace Panopticon.Data.Ani;

public sealed class CurFile
{
    public CursorImage Image { get; private set; }

    public static CurFile FromFileSystemEntry(FileSystemEntry entry, int targetPixelSize = 32)
    {
        using (var stream = entry.Open())
        using (var reader = new BinaryReader(stream, Encoding.ASCII, true))
        {
            var content = IconChunkContent.Parse(reader, stream.Length);

            return new CurFile
            {
                Image = content.GetBestImage(targetPixelSize)
            };
        }
    }
}
