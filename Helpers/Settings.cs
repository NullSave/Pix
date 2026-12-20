using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NullSave.Pix
{

    /// <summary>How the gallery orders photos.</summary>
    internal enum PhotoSort
    {
        NewestFirst,
        OldestFirst,
        Name
    }

    /// <summary>
    /// Saved settings. Several Pix processes can be open at once (the gallery plus viewers opened from Explorer), so every
    /// change goes through <see cref="Change"/>, which re-reads the file before writing it. That way one process never
    /// overwrites what another just saved.
    /// </summary>
    internal sealed class Settings
    {

        #region Fields

        /// <summary>
        /// Where settings are kept: %APPDATA%\Pix. The PIX_DATA environment variable points it (and the photo index)
        /// somewhere else, which keeps test runs away from real settings.
        /// </summary>
        internal static readonly string DataFolder = Environment.GetEnvironmentVariable("PIX_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pix");

        /// <summary>Where cached data is kept: %LOCALAPPDATA%\Pix, or PIX_DATA when set.</summary>
        internal static readonly string CacheFolder = Environment.GetEnvironmentVariable("PIX_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pix");

        internal static readonly string FilePath = Path.Combine(DataFolder, "settings.json");

        private static readonly JsonSerializerOptions m_json = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private static Settings? m_current;

        #endregion

        #region Properties

        /// <summary>This process's copy of the settings, loaded on first use.</summary>
        public static Settings Current => m_current ??= Load();

        /// <summary>Where the gallery window was, in screen pixels; null until it has been closed once.</summary>
        public WindowBounds? Gallery { get; set; }

        /// <summary>
        /// Where a viewer opened from File Explorer was as a normal window (not maximized or full screen), in screen pixels;
        /// null until one has been closed. It always reopens as a normal window. (A viewer opened from the gallery opens
        /// over the gallery instead.)
        /// </summary>
        public WindowBounds? Viewer { get; set; }

        /// <summary>The folders whose photos the gallery shows.</summary>
        public List<string> Folders { get; set; } = [];

        /// <summary>The folder the gallery was showing when it closed; null for All photos.</summary>
        public string? LastView { get; set; }

        /// <summary>Target height of a row of thumbnails in device-independent pixels.</summary>
        public double RowHeight { get; set; } = 190;

        /// <summary>How photos are ordered.</summary>
        public PhotoSort Sort { get; set; } = PhotoSort.NewestFirst;

        /// <summary>Whether photos opened from the gallery open full screen (ones opened from File Explorer open in a window).</summary>
        public bool ViewerFullScreen { get; set; } = true;

        /// <summary>Whether the mouse wheel zooms the photo (true) or moves to the next or previous one (false).</summary>
        public bool WheelZooms { get; set; } = true;

        /// <summary>Whether to ask before moving a photo to the Recycle Bin.</summary>
        public bool ConfirmDelete { get; set; } = true;

        /// <summary>How long each photo stays up in a slideshow.</summary>
        public double SlideshowSeconds { get; set; } = 4;

        /// <summary>Whether the viewer shows the strip of thumbnails.</summary>
        public bool ShowFilmstrip { get; set; }

        /// <summary>Whether the viewer shows the info panel.</summary>
        public bool ShowInfo { get; set; }

        #endregion

        #region Public Methods

        /// <summary>Applies <paramref name="change"/> to <see cref="Current"/> and to the saved file, re-reading the file first.</summary>
        public static void Change(Action<Settings> change)
        {
            change(Current);
            var fresh = Load();
            change(fresh);
            fresh.Save();
        }

        #endregion

        #region Private Methods

        private static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), m_json) ?? new Settings();
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            { }

            return new Settings();
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(DataFolder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, m_json));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { }
        }

        #endregion

    }

}
