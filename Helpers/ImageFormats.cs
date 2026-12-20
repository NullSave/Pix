using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NullSave.Pix
{

    /// <summary>
    /// The picture formats this PC can open. Pix decodes through Windows Imaging Component (WIC), so it reads whatever
    /// WIC can: the built-in formats plus any codec extensions installed from the Store (HEIF, WebP, AVIF, JPEG XL,
    /// camera raw). The list comes from asking WIC, so a newly installed codec shows up without changing Pix.
    /// </summary>
    internal static class ImageFormats
    {

        #region Fields

        private static readonly string[] m_preferredOrder = ["JPEG", "PNG", "GIF", "BMP", "TIFF", "HEIF", "WebP", "AVIF", "JPEG XL", "JPEG XR", "Camera Raw", "DNG"];

        /// <summary>Used when WIC can't be asked: the formats every supported Windows version decodes.</summary>
        private static readonly ImageCodec[] m_fallback =
        [
            new("JPEG", [".jpg", ".jpeg", ".jpe", ".jfif"]),
            new("PNG", [".png"]),
            new("GIF", [".gif"]),
            new("BMP", [".bmp", ".dib", ".rle"]),
            new("TIFF", [".tif", ".tiff"]),
            new("ICO", [".ico", ".icon"]),
            new("WMPhoto", [".wdp", ".jxr"])
        ];

        private static readonly Lazy<IReadOnlyList<ImageCodec>> m_codecs = new(LoadCodecs);
        private static readonly Lazy<HashSet<string>> m_extensions = new(() => new HashSet<string>(m_codecs.Value.SelectMany(c => c.Extensions), StringComparer.OrdinalIgnoreCase));

        #endregion

        #region Properties

        /// <summary>The installed decoders, common photo formats first.</summary>
        public static IReadOnlyList<ImageCodec> Codecs => m_codecs.Value;

        /// <summary>Every extension Pix can open, lower case with the dot.</summary>
        public static IReadOnlySet<string> Extensions => m_extensions.Value;

        #endregion

        #region Public Methods

        /// <summary>Whether <paramref name="path"/> has the extension of a format Pix can open.</summary>
        public static bool IsSupported(string path)
        {
            return m_extensions.Value.Contains(Path.GetExtension(path));
        }

        #endregion

        #region Private Methods

        private static IReadOnlyList<ImageCodec> LoadCodecs()
        {
            try
            {
                var codecs = EnumerateWic();
                if (codecs.Count > 0)
                {
                    return codecs;
                }
            }
            catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException)
            { }

            return m_fallback;
        }

        private static List<ImageCodec> EnumerateWic()
        {
            var type = Type.GetTypeFromCLSID(NativeMethods.CLSID_WICImagingFactory, throwOnError: true)!;
            var factory = (NativeMethods.IWICImagingFactory)Activator.CreateInstance(type)!;
            var codecs = new List<ImageCodec>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                Marshal.ThrowExceptionForHR(factory.CreateComponentEnumerator(NativeMethods.WICDecoder, NativeMethods.WICComponentEnumerateDefault, out var items));

                while (items.Next(1, out object? item, out uint fetched) == 0 && fetched == 1 && item != null)
                {
                    try
                    {
                        if (item is not NativeMethods.IWICBitmapCodecInfo info)
                        {
                            continue;
                        }

                        string name = CleanName(ReadString(info.GetFriendlyName));
                        var extensions = ReadString(info.GetFileExtensions)
                            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Select(x => x.StartsWith('.') ? x.ToLowerInvariant() : "." + x.ToLowerInvariant())
                            .Where(seen.Add)
                            .ToList();

                        if (extensions.Count > 0)
                        {
                            codecs.Add(new ImageCodec(name, extensions));
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(item);
                    }
                }

                Marshal.ReleaseComObject(items);
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }

            return codecs
                .OrderBy(c => Array.IndexOf(m_preferredOrder, c.Name) is int i and >= 0 ? i : int.MaxValue)
                .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private delegate int StringGetter(uint size, StringBuilder? buffer, out uint actual);

        /// <summary>Calls a WIC "size then fill" string getter: first for the length, then for the text.</summary>
        private static string ReadString(StringGetter getter)
        {
            if (getter(0, null, out uint length) != 0 || length == 0)
            {
                return "";
            }

            var buffer = new StringBuilder((int)length);
            return getter(length, buffer, out _) == 0 ? buffer.ToString() : "";
        }

        /// <summary>"Microsoft Camera Raw Decoder" becomes "Camera Raw"; "JPEG Decoder" becomes "JPEG".</summary>
        private static string CleanName(string name)
        {
            name = name.Trim();
            if (name.EndsWith(" Decoder", StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^" Decoder".Length];
            }
            if (name.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase))
            {
                name = name["Microsoft ".Length..];
            }

            return name switch
            {
                "Webp" or "WEBP" => "WebP",
                "Heif" => "HEIF",
                "Raw Image" => "Camera Raw",
                "WMPhoto" => "JPEG XR",
                _ => name.Length > 0 ? name : "Unnamed"
            };
        }

        #endregion

    }

}
