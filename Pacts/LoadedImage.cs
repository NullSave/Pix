using System.Windows.Media.Imaging;

namespace NullSave.Pix
{

    /// <summary>A fully decoded picture, ready to draw, or the reason it couldn't be decoded.</summary>
    internal sealed class LoadedImage
    {

        #region Properties

        /// <summary>The picture, rotated upright per its EXIF orientation, frozen; for an animation, its first frame.</summary>
        public BitmapSource? Bitmap { get; init; }

        /// <summary>For an animated GIF, every frame composited to full size, with its display time; otherwise null.</summary>
        public IReadOnlyList<AnimationFrame>? Frames { get; init; }

        /// <summary>Width in pixels as displayed.</summary>
        public int PixelWidth { get; init; }

        /// <summary>Height in pixels as displayed.</summary>
        public int PixelHeight { get; init; }

        /// <summary>Why the file couldn't be shown, or null if it loaded.</summary>
        public string? Error { get; init; }

        /// <summary>Approximate memory held by the decoded pixels.</summary>
        public long Bytes => (long)PixelWidth * PixelHeight * 4 * Math.Max(1, Frames?.Count ?? 1);

        #endregion

    }

    /// <summary>One frame of an animation and how long it stays on screen.</summary>
    internal sealed record AnimationFrame(BitmapSource Bitmap, TimeSpan Delay);

}
