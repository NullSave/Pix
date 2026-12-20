namespace NullSave.Pix
{

    /// <summary>One tile in the <see cref="PhotoGrid"/>: either a photo or a subfolder.</summary>
    internal sealed class GridEntry
    {

        #region Constructors

        private GridEntry(PhotoItem? photo, string? folderPath, string name, PhotoItem? cover, int count)
        {
            Photo = photo;
            FolderPath = folderPath;
            Name = name;
            Cover = cover;
            Count = count;
        }

        #endregion

        #region Properties

        /// <summary>The photo, or null for a folder tile.</summary>
        public PhotoItem? Photo { get; }

        /// <summary>The folder's full path, or null for a photo tile.</summary>
        public string? FolderPath { get; }

        /// <summary>Display name: the file or folder name.</summary>
        public string Name { get; }

        /// <summary>For a folder, the photo shown on its tile.</summary>
        public PhotoItem? Cover { get; }

        /// <summary>For a folder, how many photos it holds, subfolders included.</summary>
        public int Count { get; }

        /// <summary>Whether this is a folder tile.</summary>
        public bool IsFolder => FolderPath != null;

        #endregion

        #region Public Methods

        /// <summary>A tile for <paramref name="photo"/>.</summary>
        public static GridEntry ForPhoto(PhotoItem photo)
        {
            return new GridEntry(photo, null, photo.Name, null, 1);
        }

        /// <summary>A tile for a subfolder, showing <paramref name="cover"/> as its picture.</summary>
        public static GridEntry ForFolder(string path, string name, PhotoItem? cover, int count)
        {
            return new GridEntry(null, path, name, cover, count);
        }

        #endregion

    }

    /// <summary>
    /// A run of tiles in the <see cref="PhotoGrid"/>, with an optional heading such as "December 2026" and a dim note
    /// after it such as "34 photos".
    /// </summary>
    internal sealed record GridSection(string? Title, string? Note, IReadOnlyList<GridEntry> Entries);

}
