using System.Text.Json.Serialization;

namespace NullSave.Pix
{

    /// <summary>
    /// A window's restored (not maximized) position and size in physical screen pixels, and whether it is maximized.
    /// </summary>
    internal sealed record WindowBounds(int Left, int Top, int Width, int Height, bool Maximized)
    {

        /// <summary>Whether the bounds are big enough to be a real window rather than damaged settings.</summary>
        [JsonIgnore]
        public bool IsUsable => Width >= 200 && Height >= 150;

    }

}
