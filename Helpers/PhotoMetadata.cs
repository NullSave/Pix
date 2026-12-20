using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NullSave.Pix
{

    /// <summary>Reads what Pix needs from a picture's header and metadata without decoding its pixels.</summary>
    internal static class PhotoMetadata
    {

        #region Public Methods

        /// <summary>
        /// Opens a picture file for reading without locking it: other apps can still rename, edit or delete it while Pix
        /// reads it.
        /// </summary>
        public static FileStream OpenRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        }

        /// <summary>
        /// Reads the displayed size (after EXIF rotation) and the date taken. Throws if the file can't be read or isn't
        /// a picture WIC understands.
        /// </summary>
        public static (int Width, int Height, DateTime? Taken) ReadBasics(string path)
        {
            using var stream = OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            int width = frame.PixelWidth;
            int height = frame.PixelHeight;
            var metadata = GetMetadata(frame);

            if (SwapsAxes(ReadOrientation(metadata)))
            {
                (width, height) = (height, width);
            }

            return (width, height, ReadTaken(metadata));
        }

        /// <summary>Reads the details the viewer's info panel shows. Returns what it can; never throws for a bad file.</summary>
        public static PhotoDetails ReadDetails(string path)
        {
            try
            {
                using var stream = OpenRead(path);
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                var frame = decoder.Frames[0];
                var metadata = GetMetadata(frame);
                int width = frame.PixelWidth;
                int height = frame.PixelHeight;

                if (SwapsAxes(ReadOrientation(metadata)))
                {
                    (width, height) = (height, width);
                }

                string? format = null;
                try
                {
                    format = decoder.CodecInfo?.FriendlyName?.Replace(" Decoder", "", StringComparison.OrdinalIgnoreCase).Replace("Microsoft ", "", StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
                { }

                return new PhotoDetails
                {
                    Format = format,
                    Width = width,
                    Height = height,
                    Taken = ReadTaken(metadata),
                    Camera = ReadCamera(metadata),
                    Lens = Query(metadata, "System.Photo.LensModel") as string,
                    Exposure = ReadExposure(metadata)
                };
            }
            catch (Exception e) when (IsReadFailure(e))
            {
                return new PhotoDetails();
            }
        }

        /// <summary>The frame's metadata, or null if the format has none or WIC can't read it.</summary>
        public static BitmapMetadata? GetMetadata(BitmapFrame frame)
        {
            try
            {
                return frame.Metadata as BitmapMetadata;
            }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or FileFormatException)
            {
                return null;
            }
        }

        /// <summary>The EXIF orientation (1 to 8), or 1 if there is none.</summary>
        public static int ReadOrientation(BitmapMetadata? metadata)
        {
            object? value = Query(metadata, "System.Photo.Orientation");
            int orientation = value is ushort u ? u : value is int i ? i : 1;
            return orientation is >= 1 and <= 8 ? orientation : 1;
        }

        /// <summary>Whether an EXIF orientation turns the picture on its side, so its width and height trade places.</summary>
        public static bool SwapsAxes(int orientation)
        {
            return orientation is >= 5 and <= 8;
        }

        /// <summary>Turns <paramref name="source"/> upright according to its EXIF <paramref name="orientation"/>.</summary>
        public static BitmapSource Orient(BitmapSource source, int orientation)
        {
            Transform? transform = orientation switch
            {
                2 => new ScaleTransform(-1, 1),
                3 => new RotateTransform(180),
                4 => new ScaleTransform(1, -1),
                5 => new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(270) } },
                6 => new RotateTransform(90),
                7 => new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(90) } },
                8 => new RotateTransform(270),
                _ => null
            };

            return transform == null ? source : new TransformedBitmap(source, transform);
        }

        /// <summary>Whether a file is a cloud placeholder whose contents would have to be downloaded to read it.</summary>
        public static bool IsCloudOnly(FileAttributes attributes)
        {
            int value = (int)attributes;
            return (value & (NativeMethods.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS | NativeMethods.FILE_ATTRIBUTE_RECALL_ON_OPEN)) != 0 ||
                   attributes.HasFlag(FileAttributes.Offline);
        }

        /// <summary>Whether an exception from opening or decoding a picture just means "can't read this one".</summary>
        public static bool IsReadFailure(Exception e)
        {
            return e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or
                   InvalidOperationException or OverflowException or System.Runtime.InteropServices.COMException;
        }

        #endregion

        #region Private Methods

        private static object? Query(BitmapMetadata? metadata, string query)
        {
            if (metadata == null)
            {
                return null;
            }

            try
            {
                return metadata.GetQuery(query);
            }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                return null;
            }
        }

        private static DateTime? ReadTaken(BitmapMetadata? metadata)
        {
            if (metadata == null)
            {
                return null;
            }

            try
            {
                // WPF formats the FILETIME it reads with the current culture, so parse it back the same way.
                string? text = metadata.DateTaken;
                if (text != null && DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out var taken) && taken.Year > 1900)
                {
                    return taken;
                }
            }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
            { }

            return null;
        }

        private static string? ReadCamera(BitmapMetadata? metadata)
        {
            string? make = (Query(metadata, "System.Photo.CameraManufacturer") as string)?.Trim();
            string? model = (Query(metadata, "System.Photo.CameraModel") as string)?.Trim();

            if (string.IsNullOrEmpty(model))
            {
                return string.IsNullOrEmpty(make) ? null : make;
            }

            // Many cameras already put the make in the model ("Canon EOS R6"); don't say it twice.
            string? firstWord = make?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.IsNullOrEmpty(make) || (firstWord != null && model.StartsWith(firstWord, StringComparison.OrdinalIgnoreCase)))
            {
                return model;
            }

            return make + " " + model;
        }

        private static string? ReadExposure(BitmapMetadata? metadata)
        {
            var parts = new List<string>();

            if (AsDouble(Query(metadata, "System.Photo.FNumber")) is double f and > 0)
            {
                parts.Add("f/" + f.ToString("0.#", CultureInfo.CurrentCulture));
            }

            if (AsDouble(Query(metadata, "System.Photo.ExposureTime")) is double t and > 0)
            {
                parts.Add(t >= 1 ? t.ToString("0.#", CultureInfo.CurrentCulture) + " s" : "1/" + Math.Round(1 / t).ToString(CultureInfo.CurrentCulture) + " s");
            }

            if (AsDouble(Query(metadata, "System.Photo.ISOSpeed")) is double iso and > 0)
            {
                parts.Add("ISO " + iso.ToString("0", CultureInfo.CurrentCulture));
            }

            if (AsDouble(Query(metadata, "System.Photo.FocalLength")) is double focal and > 0)
            {
                parts.Add(focal.ToString("0.#", CultureInfo.CurrentCulture) + " mm");
            }

            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }

        private static double? AsDouble(object? value)
        {
            return value switch
            {
                double d => d,
                float f => f,
                ushort u => u,
                uint u => u,
                int i => i,
                short s => s,
                _ => null
            };
        }

        #endregion

    }

}
