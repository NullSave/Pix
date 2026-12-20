using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NullSave.Pix
{

    /// <summary>
    /// Gets thumbnails from Windows' own thumbnail cache, the one File Explorer fills. A cached thumbnail comes back
    /// without decoding the photo at all, it's already turned upright per its EXIF orientation, and it covers every
    /// format Explorer can show, including cloud-only OneDrive files, which have a thumbnail but no local data.
    /// Call from an STA thread: some thumbnail providers require one.
    /// </summary>
    internal static class ShellThumbnail
    {

        #region Fields

        private static readonly Guid m_imageFactoryId = typeof(NativeMethods.IShellItemImageFactory).GUID;

        #endregion

        #region Public Methods

        /// <summary>A frozen thumbnail no bigger than <paramref name="size"/> pixels on its long side, or null if Windows has none.</summary>
        public static BitmapSource? Get(string path, int size)
        {
            NativeMethods.IShellItemImageFactory? factory = null;
            IntPtr bitmap = IntPtr.Zero;

            try
            {
                NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, m_imageFactoryId, out factory);
                var request = new NativeMethods.SIZE { cx = size, cy = size };
                if (factory.GetImage(request, NativeMethods.SIIGBF_RESIZETOFIT | NativeMethods.SIIGBF_THUMBNAILONLY, out bitmap) != 0 || bitmap == IntPtr.Zero)
                {
                    return null;
                }

                return ToBitmapSource(bitmap);
            }
            catch (Exception e) when (e is COMException or FileNotFoundException or ArgumentException or InvalidCastException or UnauthorizedAccessException)
            {
                return null;
            }
            finally
            {
                if (bitmap != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(bitmap);
                }
                if (factory != null)
                {
                    Marshal.ReleaseComObject(factory);
                }
            }
        }

        #endregion

        #region Private Methods

        /// <summary>
        /// Copies an HBITMAP's pixels out top-down. Imaging.CreateBitmapSourceFromHBitmap would drop the alpha channel
        /// and turn transparent areas black.
        /// </summary>
        private static BitmapSource? ToBitmapSource(IntPtr hbitmap)
        {
            if (NativeMethods.GetObject(hbitmap, Marshal.SizeOf<NativeMethods.BITMAP>(), out var info) == 0)
            {
                return null;
            }

            int width = info.bmWidth;
            int height = Math.Abs(info.bmHeight);
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            var header = new NativeMethods.BITMAPINFO
            {
                biSize = 40,
                biWidth = width,
                biHeight = -height,   // negative asks for top-down rows
                biPlanes = 1,
                biBitCount = 32
            };

            byte[] pixels = new byte[width * height * 4];
            IntPtr dc = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
            try
            {
                if (NativeMethods.GetDIBits(dc, hbitmap, 0, (uint)height, pixels, ref header, 0) == 0)
                {
                    return null;
                }
            }
            finally
            {
                NativeMethods.DeleteDC(dc);
            }

            // Thumbnails of opaque pictures leave the alpha bytes at zero; only treat it as alpha if something uses it.
            bool hasAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0)
                {
                    hasAlpha = true;
                    break;
                }
            }

            var source = BitmapSource.Create(width, height, 96, 96, hasAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, pixels, width * 4);
            source.Freeze();
            return source;
        }

        #endregion

    }

}
