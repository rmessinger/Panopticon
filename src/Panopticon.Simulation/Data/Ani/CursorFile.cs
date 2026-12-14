using System;
using Panopticon.IO;

namespace Panopticon.Data.Ani;

/// <summary>
/// An abstraction on top of <see cref="AniFile"/> and <see cref="CurFile"/>.
/// </summary>
public sealed class CursorFile
{
    /// <param name="targetPixelSize">Preferred nominal size (in pixels) of each image. Must be positive.</param>
    public static CursorFile FromFileSystemEntry(FileSystemEntry entry, int targetPixelSize = 32)
    {
        if (entry.FilePath.EndsWith(".ani"))
        {
            var aniFile = AniFile.FromFileSystemEntry(entry, targetPixelSize);

            var jiffy = TimeSpan.FromSeconds(1 / 60.0);

            CursorAnimationFrame[] animationFrames;
            if (aniFile.Sequence != null)
            {
                animationFrames = new CursorAnimationFrame[aniFile.Sequence.FrameIndices.Length];

                for (var i = 0; i < animationFrames.Length; i++)
                {
                    animationFrames[i] = new CursorAnimationFrame(
                        aniFile.Sequence.FrameIndices[i],
                        GetFrameDisplayRate(aniFile, i) * jiffy);
                }
            }
            else if (aniFile.Images is { Length: > 1 })
            {
                // Without a seq chunk, the frames play once each in file order.
                animationFrames = new CursorAnimationFrame[aniFile.Images.Length];

                for (var i = 0; i < animationFrames.Length; i++)
                {
                    animationFrames[i] = new CursorAnimationFrame(
                        (uint)i,
                        GetFrameDisplayRate(aniFile, i) * jiffy);
                }
            }
            else
            {
                animationFrames = Array.Empty<CursorAnimationFrame>();
            }

            return new CursorFile(
                aniFile.Images,
                animationFrames);
        }
        else if (entry.FilePath.EndsWith(".cur"))
        {
            var curFile = CurFile.FromFileSystemEntry(entry, targetPixelSize);

            return new CursorFile(
                new[] { curFile.Image },
                Array.Empty<CursorAnimationFrame>());
        }
        else
        {
            throw new InvalidOperationException();
        }
    }

    public readonly CursorImage[] Images;

    public readonly CursorAnimationFrame[] AnimationFrames;

    private CursorFile(CursorImage[] images, CursorAnimationFrame[] animationFrames)
    {
        Images = images;
        AnimationFrames = animationFrames;
    }

    private static uint GetFrameDisplayRate(AniFile aniFile, int index)
    {
        return aniFile.Rates != null && index < aniFile.Rates.Durations.Length
            ? aniFile.Rates.Durations[index]
            : aniFile.DefaultFrameDisplayRate;
    }
}
