namespace NullSave.Pix
{

    /// <summary>What the info panel shows about a photo, read from its metadata. Any of it may be missing.</summary>
    internal sealed class PhotoDetails
    {

        #region Properties

        /// <summary>The decoder's name for the format, such as "JPEG".</summary>
        public string? Format { get; init; }

        /// <summary>Width in pixels as displayed.</summary>
        public int Width { get; init; }

        /// <summary>Height in pixels as displayed.</summary>
        public int Height { get; init; }

        /// <summary>When the photo was taken.</summary>
        public DateTime? Taken { get; init; }

        /// <summary>Camera make and model, such as "Canon EOS R6".</summary>
        public string? Camera { get; init; }

        /// <summary>Lens model.</summary>
        public string? Lens { get; init; }

        /// <summary>Exposure settings on one line, such as "f/2.8 · 1/250 s · ISO 100 · 50 mm".</summary>
        public string? Exposure { get; init; }

        #endregion

    }

}
