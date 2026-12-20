namespace NullSave.Pix
{

    /// <summary>An installed image decoder and the file extensions it reads (lower case, with the dot).</summary>
    internal sealed record ImageCodec(string Name, IReadOnlyList<string> Extensions)
    {

        #region Public Methods

        /// <inheritdoc />
        public override string ToString()
        {
            return Name;
        }

        #endregion

    }

}
