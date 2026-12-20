namespace NullSave.Pix
{

    /// <summary>
    /// Orders names the way File Explorer does: case-insensitive, with runs of digits compared as numbers, so
    /// "IMG_2.jpg" comes before "IMG_10.jpg".
    /// </summary>
    internal sealed class NaturalComparer : IComparer<string>
    {

        #region Fields

        /// <summary>The shared instance.</summary>
        public static readonly NaturalComparer Instance = new();

        #endregion

        #region Public Methods

        /// <inheritdoc />
        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }
            if (x == null)
            {
                return -1;
            }
            if (y == null)
            {
                return 1;
            }

            int i = 0;
            int j = 0;
            while (i < x.Length && j < y.Length)
            {
                if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
                {
                    int result = CompareNumbers(x, ref i, y, ref j);
                    if (result != 0)
                    {
                        return result;
                    }
                    continue;
                }

                int chars = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                if (chars != 0)
                {
                    // Letters and punctuation follow the user's culture, as Explorer's do.
                    int culture = System.Globalization.CultureInfo.CurrentCulture.CompareInfo.Compare(x.AsSpan(i, 1), y.AsSpan(j, 1), System.Globalization.CompareOptions.IgnoreCase);
                    return culture != 0 ? culture : chars;
                }

                i++;
                j++;
            }

            return (x.Length - i).CompareTo(y.Length - j);
        }

        #endregion

        #region Private Methods

        /// <summary>Compares the digit runs starting at x[i] and y[j] by value, and moves past them.</summary>
        private static int CompareNumbers(string x, ref int i, string y, ref int j)
        {
            int startX = i;
            int startY = j;
            while (i < x.Length && char.IsAsciiDigit(x[i]))
            {
                i++;
            }
            while (j < y.Length && char.IsAsciiDigit(y[j]))
            {
                j++;
            }

            var a = x.AsSpan(startX, i - startX).TrimStart('0');
            var b = y.AsSpan(startY, j - startY).TrimStart('0');

            if (a.Length != b.Length)
            {
                return a.Length.CompareTo(b.Length);
            }

            int digits = a.SequenceCompareTo(b);
            if (digits != 0)
            {
                return digits;
            }

            // Same value: the one with fewer leading zeros first ("1" before "01").
            return (i - startX).CompareTo(j - startY);
        }

        #endregion

    }

}
