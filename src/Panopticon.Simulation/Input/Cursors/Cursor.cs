using System;
using System.Runtime.InteropServices;
using Panopticon.Data.Ani;
using Panopticon.IO;
using Panopticon.Utilities;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Panopticon.Input.Cursors;

/// <summary>
/// A cursor image ready for SDL: BGRA pixels at the target size plus the matching hotspot.
/// <see cref="WasResized"/> is false when the source already matched the target and was used unchanged.
/// </summary>
internal readonly record struct PreparedCursorFrame(int Width, int Height, int HotspotX, int HotspotY, byte[] Pixels, bool WasResized);

internal sealed class Cursor : DisposableBase
{
    /// <summary>Nominal cursor size at a window scale of 1.0.</summary>
    internal const int BaseCursorSize = 32;

    public readonly string Name;

    private readonly CursorAnimationFrame[] _animationFrames;

    private readonly Sdl2Interop.SDL_Surface[] _surfaces;
    private readonly Sdl2Interop.SDL_Cursor[] _cursors;

    private int _currentFrame;
    private TimeSpan _nextFrameTime;

    public unsafe Cursor(string name, FileSystemEntry entry, float windowScale)
    {
        Name = name;

        var targetPixelSize = GetTargetPixelSize(windowScale);
        var cursorFile = CursorFile.FromFileSystemEntry(entry, targetPixelSize);

        _animationFrames = cursorFile.AnimationFrames;

        _surfaces = new Sdl2Interop.SDL_Surface[cursorFile.Images.Length];
        _cursors = new Sdl2Interop.SDL_Cursor[cursorFile.Images.Length];

        try
        {
            for (var i = 0; i < cursorFile.Images.Length; i++)
            {
                var frame = PrepareFrame(cursorFile.Images[i], targetPixelSize);

                // Dispose actions run in reverse registration order: the cursor is freed first,
                // then the surface, and the pinned pixel buffer last.
                var pin = GCHandle.Alloc(frame.Pixels, GCHandleType.Pinned);
                AddDisposeAction(() =>
                {
                    if (pin.IsAllocated)
                    {
                        pin.Free();
                    }
                });

                var surface = Sdl2Interop.SDL_CreateRGBSurfaceWithFormatFrom(
                    (byte*)pin.AddrOfPinnedObject(),
                    frame.Width,
                    frame.Height,
                    32,
                    frame.Width * 4,
                    Sdl2Interop.SDL_PixelFormat.SDL_PIXELFORMAT_ABGR8888);
                AddDisposeAction(() => Sdl2Interop.SDL_FreeSurface(surface));

                _surfaces[i] = surface;

                var cursor = Sdl2Interop.SDL_CreateColorCursor(surface, frame.HotspotX, frame.HotspotY);
                AddDisposeAction(() => Sdl2Interop.SDL_FreeCursor(cursor));

                _cursors[i] = cursor;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Native-size target for a window scale: 32 px times the scale, rounded, at least 1.</summary>
    internal static int GetTargetPixelSize(float windowScale)
    {
        return Math.Max(1, (int)MathF.Round(BaseCursorSize * windowScale));
    }

    /// <summary>
    /// Returns the frame at <paramref name="targetPixelSize"/>. Only a width mismatch triggers a resample,
    /// and the residual scale is applied to the hotspot.
    /// </summary>
    internal static PreparedCursorFrame PrepareFrame(CursorImage image, int targetPixelSize)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetPixelSize);

        var width = (int)image.Width;
        var height = (int)image.Height;

        if (width == targetPixelSize)
        {
            return new PreparedCursorFrame(width, height, (int)image.HotspotX, (int)image.HotspotY, image.PixelsBgra, WasResized: false);
        }

        var residualScale = targetPixelSize / (float)image.Width;
        // The width is the target by definition; truncating the float product could yield target - 1.
        var scaledWidth = targetPixelSize;
        var scaledHeight = Math.Max(1, (int)MathF.Round(residualScale * image.Height));

        using var scaledImage = Image.LoadPixelData<Bgra32>(image.PixelsBgra, width, height);
        scaledImage.Mutate(x => x.Resize(scaledWidth, scaledHeight));

        var scaledPixels = new byte[scaledWidth * scaledHeight * 4];
        scaledImage.CopyPixelDataTo(scaledPixels);

        return new PreparedCursorFrame(
            scaledWidth,
            scaledHeight,
            (int)(image.HotspotX * residualScale),
            (int)(image.HotspotY * residualScale),
            scaledPixels,
            WasResized: true);
    }

    public void Apply(in TimeInterval time)
    {
        if (_animationFrames.Length > 0)
        {
            _currentFrame = -1;
            _nextFrameTime = time.TotalTime;
            DisplayNextFrame(time);
        }
        else
        {
            Sdl2Interop.SDL_SetCursor(_cursors[0]);
        }
    }

    private void DisplayNextFrame(in TimeInterval time)
    {
        _currentFrame++;

        if (_currentFrame >= _animationFrames.Length)
        {
            _currentFrame = 0;
        }

        var nextFrame = _animationFrames[_currentFrame];
        _nextFrameTime += nextFrame.Duration;

        // Only update the cursor if this is the last frame this tick
        if (_nextFrameTime > time.TotalTime)
        {
            var frameIndex = nextFrame.FrameIndex;
            Sdl2Interop.SDL_SetCursor(_cursors[frameIndex]);
        }
    }

    public void Update(in TimeInterval time)
    {
        if (_animationFrames.Length == 0)
        {
            return;
        }

        while (time.TotalTime > _nextFrameTime)
        {
            DisplayNextFrame(time);
        }
    }
}
