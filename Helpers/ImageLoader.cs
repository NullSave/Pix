using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NullSave.Pix
{

    /// <summary>Decodes pictures at full size for the viewer. Everything here runs on a background thread.</summary>
    internal static class ImageLoader
    {

        #region Constants

        /// <summary>An animation whose decoded frames would need more memory than this plays only as far as it fits.</summary>
        private const long ANIMATION_BUDGET = 512L * 1024 * 1024;

        #endregion

        #region Public Methods

        /// <summary>Decodes <paramref name="path"/> completely, so drawing it later costs the UI thread nothing.</summary>
        public static LoadedImage Load(string path)
        {
            try
            {
                return Decode(path, ignoreColorProfile: false);
            }
            catch (Exception e) when (e is ArgumentException or FileFormatException or System.Runtime.InteropServices.COMException)
            {
                // A damaged or unusual embedded colour profile makes the colour conversion throw; the pixels are usually fine.
                try
                {
                    return Decode(path, ignoreColorProfile: true);
                }
                catch (Exception again) when (PhotoMetadata.IsReadFailure(again) || again is FileFormatException)
                {
                    return new LoadedImage { Error = Describe(again) };
                }
            }
            catch (Exception e) when (PhotoMetadata.IsReadFailure(e) || e is FileFormatException)
            {
                return new LoadedImage { Error = Describe(e) };
            }
            catch (OutOfMemoryException)
            {
                return new LoadedImage { Error = "This picture is too large to open." };
            }
        }

        #endregion

        #region Private Methods

        private static LoadedImage Decode(string path, bool ignoreColorProfile)
        {
            using var stream = PhotoMetadata.OpenRead(path);
            var options = ignoreColorProfile ? BitmapCreateOptions.IgnoreColorProfile : BitmapCreateOptions.None;
            var decoder = BitmapDecoder.Create(stream, options, BitmapCacheOption.None);

            if (decoder is GifBitmapDecoder && decoder.Frames.Count > 1)
            {
                var animation = DecodeAnimation(decoder);
                if (animation != null)
                {
                    return animation;
                }
            }

            var frame = decoder.Frames[0];
            int orientation = PhotoMetadata.ReadOrientation(PhotoMetadata.GetMetadata(frame));
            var bitmap = Materialize(PhotoMetadata.Orient(frame, orientation));
            return new LoadedImage { Bitmap = bitmap, PixelWidth = bitmap.PixelWidth, PixelHeight = bitmap.PixelHeight };
        }

        /// <summary>
        /// Pulls every pixel through the decode, rotate and convert chain now, into a frozen bitmap in a format WPF draws
        /// directly. Without this the work would happen on the UI thread the first time the picture is drawn.
        /// </summary>
        private static BitmapSource Materialize(BitmapSource source)
        {
            var target = HasAlpha(source.Format) ? PixelFormats.Pbgra32 : PixelFormats.Bgr32;
            BitmapSource converted = source.Format == target ? source : new FormatConvertedBitmap(source, target, null, 0);
            var cached = new CachedBitmap(converted, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            cached.Freeze();
            return cached;
        }

        private static bool HasAlpha(PixelFormat format)
        {
            return format == PixelFormats.Bgra32 || format == PixelFormats.Pbgra32 || format == PixelFormats.Rgba64 ||
                   format == PixelFormats.Prgba64 || format == PixelFormats.Rgba128Float || format == PixelFormats.Prgba128Float ||
                   format == PixelFormats.Indexed1 || format == PixelFormats.Indexed2 || format == PixelFormats.Indexed4 ||
                   format == PixelFormats.Indexed8;
        }

        /// <summary>
        /// Builds every frame of an animated GIF at full size. GIF frames are patches drawn over what came before, with a
        /// per-frame rule for what to clear afterwards, so each one has to be composited onto the previous result.
        /// </summary>
        private static LoadedImage? DecodeAnimation(BitmapDecoder decoder)
        {
            var first = decoder.Frames[0];
            var header = GetMetadata(decoder);
            int width = QueryInt(header, "/logscrdesc/Width") is int w and > 0 ? w : first.PixelWidth;
            int height = QueryInt(header, "/logscrdesc/Height") is int h and > 0 ? h : first.PixelHeight;
            long frameBytes = (long)width * height * 4;
            if (width <= 0 || height <= 0 || frameBytes * 2 > ANIMATION_BUDGET)
            {
                return null;
            }

            var canvas = new int[width * height];
            var frames = new List<AnimationFrame>();

            foreach (var frame in decoder.Frames)
            {
                var metadata = PhotoMetadata.GetMetadata(frame);
                int left = QueryInt(metadata, "/imgdesc/Left") ?? 0;
                int top = QueryInt(metadata, "/imgdesc/Top") ?? 0;
                int delay = (QueryInt(metadata, "/grctlext/Delay") ?? 10) * 10;
                int disposal = QueryInt(metadata, "/grctlext/Disposal") ?? 0;

                // Browsers treat a delay under 20 ms as "unspecified" and use 100 ms; do the same so old GIFs don't race.
                if (delay < 20)
                {
                    delay = 100;
                }

                int[]? restore = disposal == 3 ? (int[])canvas.Clone() : null;

                var patch = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
                int pw = patch.PixelWidth;
                int ph = patch.PixelHeight;
                var pixels = new int[pw * ph];
                patch.CopyPixels(pixels, pw * 4, 0);

                for (int y = 0; y < ph; y++)
                {
                    int cy = top + y;
                    if (cy < 0 || cy >= height)
                    {
                        continue;
                    }

                    for (int x = 0; x < pw; x++)
                    {
                        int cx = left + x;
                        int pixel = pixels[y * pw + x];
                        if (cx >= 0 && cx < width && (pixel >>> 24) != 0)
                        {
                            canvas[cy * width + cx] = pixel;
                        }
                    }
                }

                var snapshot = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, canvas, width * 4);
                snapshot.Freeze();
                frames.Add(new AnimationFrame(snapshot, TimeSpan.FromMilliseconds(delay)));

                if (frameBytes * (frames.Count + 1) > ANIMATION_BUDGET)
                {
                    break;
                }

                if (disposal == 2)
                {
                    // Restore to background: clear the patch's area to transparent.
                    for (int y = Math.Max(0, top); y < Math.Min(height, top + ph); y++)
                    {
                        Array.Clear(canvas, y * width + Math.Max(0, left), Math.Max(0, Math.Min(width, left + pw) - Math.Max(0, left)));
                    }
                }
                else if (restore != null)
                {
                    canvas = restore;
                }
            }

            if (frames.Count < 2)
            {
                return null;
            }

            return new LoadedImage { Bitmap = frames[0].Bitmap, Frames = frames, PixelWidth = width, PixelHeight = height };
        }

        private static BitmapMetadata? GetMetadata(BitmapDecoder decoder)
        {
            try
            {
                return decoder.Metadata;
            }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
            {
                return null;
            }
        }

        private static int? QueryInt(BitmapMetadata? metadata, string query)
        {
            try
            {
                return metadata?.GetQuery(query) switch
                {
                    ushort u => u,
                    byte b => b,
                    short s => s,
                    int i => i,
                    uint u => (int)u,
                    _ => null
                };
            }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                return null;
            }
        }

        private static string Describe(Exception e)
        {
            return e switch
            {
                FileNotFoundException or DirectoryNotFoundException => "This file isn't there any more.",
                UnauthorizedAccessException => "Pix isn't allowed to read this file.",
                NotSupportedException or FileFormatException => "Pix can't read this kind of file, or the file is damaged.",
                IOException io => io.Message,
                _ => "Pix couldn't open this picture. " + e.Message
            };
        }

        #endregion

    }

}
