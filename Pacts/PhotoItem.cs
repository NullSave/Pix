using System.IO;

namespace NullSave.Pix
{

    /// <summary>
    /// One picture file. Items are immutable: when a rescan finds a file changed it replaces the item, so a list handed to
    /// the UI never changes underneath it.
    /// </summary>
    internal sealed class PhotoItem
    {

        #region Constructors

        /// <summary>Creates an item; <paramref name="width"/> and <paramref name="height"/> are as displayed, after EXIF rotation, or 0 if unknown.</summary>
        public PhotoItem(string filePath, long size, DateTime modifiedUtc, DateTime? taken, int width, int height, bool hasMetadata)
        {
            FilePath = filePath;
            Name = Path.GetFileName(filePath);
            Size = size;
            ModifiedUtc = modifiedUtc;
            Taken = taken;
            Width = width;
            Height = height;
            HasMetadata = hasMetadata;
            Date = taken ?? modifiedUtc.ToLocalTime();
            CacheKey = filePath + "|" + modifiedUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        #endregion

        #region Properties

        /// <summary>Full path of the file.</summary>
        public string FilePath { get; }

        /// <summary>File name with extension.</summary>
        public string Name { get; }

        /// <summary>File size in bytes.</summary>
        public long Size { get; }

        /// <summary>Last write time of the file, in UTC.</summary>
        public DateTime ModifiedUtc { get; }

        /// <summary>When the photo was taken, from its EXIF data, in the camera's local time; null if it doesn't say.</summary>
        public DateTime? Taken { get; }

        /// <summary>Width as displayed (after EXIF rotation), or 0 if unknown.</summary>
        public int Width { get; }

        /// <summary>Height as displayed (after EXIF rotation), or 0 if unknown.</summary>
        public int Height { get; }

        /// <summary>
        /// Whether <see cref="Taken"/>, <see cref="Width"/> and <see cref="Height"/> have been read. False for cloud-only files,
        /// whose contents aren't read during a scan because that would download them.
        /// </summary>
        public bool HasMetadata { get; }

        /// <summary>The date the gallery sorts and groups by: when it was taken if known, otherwise when it was last modified (local time).</summary>
        public DateTime Date { get; }

        /// <summary>Width divided by height, or 0 if the size is unknown.</summary>
        public double Aspect => Width > 0 && Height > 0 ? (double)Width / Height : 0;

        /// <summary>Identifies this version of the file for the thumbnail cache: the path plus the modified time.</summary>
        public string CacheKey { get; }

        #endregion

        #region Public Methods

        /// <summary>Creates an item from directory-listing data without opening the file.</summary>
        public static PhotoItem FromFile(FileInfo file)
        {
            return new PhotoItem(file.FullName, file.Exists ? file.Length : 0, file.Exists ? file.LastWriteTimeUtc : DateTime.MinValue, null, 0, 0, false);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return FilePath;
        }

        #endregion

    }

}
