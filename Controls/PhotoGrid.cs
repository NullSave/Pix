using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NullSave.Pix
{

    /// <summary>
    /// The thumbnail wall. Photos are laid out in justified rows: every photo in a row has the same height and keeps its
    /// shape, and each full row is scaled to fill the width exactly. Folders get square tiles.
    /// <para>
    /// Only the rows around the viewport are drawn, into a layer that scrolling just slides up or down. The layer is
    /// redrawn when the viewport nears its edge or new thumbnails arrive, so scrolling stays smooth with tens of
    /// thousands of photos.
    /// </para>
    /// </summary>
    internal sealed class PhotoGrid : FrameworkElement
    {

        #region Constants

        public const double MIN_ROW_HEIGHT = 90;
        public const double MAX_ROW_HEIGHT = 440;
        private const double GAP = 4;
        private const double HEADER_HEIGHT = 54;
        private const double SECTION_GAP = 10;
        private const double BOTTOM_PAD = 24;
        private const double CORNER = 6;
        private const double MIN_ASPECT = 0.5;
        private const double MAX_ASPECT = 3;
        private const double SCROLL_SMOOTHING = 0.07;
        private const string ICON_FONT = "Segoe Fluent Icons, Segoe MDL2 Assets";

        #endregion

        #region Nested Types

        /// <summary>A row of tiles, or a section heading when <see cref="Count"/> is 0.</summary>
        private readonly record struct Row(double Top, double Height, int First, int Count, int Section);

        #endregion

        #region Events

        /// <summary>Raised when a tile is clicked or Enter is pressed on it.</summary>
        public event EventHandler<GridEntry>? EntryActivated;

        /// <summary>Raised on Ctrl+mouse wheel with the number of wheel notches: positive for bigger thumbnails.</summary>
        public event EventHandler<double>? ZoomRequested;

        #endregion

        #region Fields

        private static readonly Brush m_placeholder = Frozen(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A)));
        private static readonly Brush m_hoverBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush m_dimText = Frozen(new SolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA0)));
        private static readonly Brush m_labelShade = Frozen(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0xC0, 0, 0, 0), 90));
        private static readonly Typeface m_textFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface m_labelFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Typeface m_headerFace = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Typeface m_iconFace = new(new FontFamily(ICON_FONT), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        private readonly ScrollBar m_bar = new() { Orientation = Orientation.Vertical };
        private readonly DrawingVisual m_content = new();
        private readonly DrawingVisual m_overlay = new();
        private readonly TranslateTransform m_scroll = new();
        private readonly List<Row> m_rows = [];
        private readonly Pen m_focusPen;
        private IReadOnlyList<GridSection> m_sections = [];
        private GridEntry[] m_entries = [];
        private Rect[] m_rects = [];
        private double m_rowHeight = 190;
        private double m_layoutWidth = double.NaN;
        private double m_contentHeight;
        private double m_offset;
        private double m_target;
        private double m_drawnTop = double.NaN;
        private double m_drawnBottom = double.NaN;
        private bool m_animating;
        private TimeSpan m_lastFrame;
        private int m_hover = -1;
        private int m_selected = -1;
        private bool m_showFocus;
        private int m_pressed = -1;
        private Point m_pressPoint;
        private int m_contextIndex = -1;
        private double m_dpi = 1;

        #endregion

        #region Constructors

        /// <summary>Creates an empty grid.</summary>
        public PhotoGrid()
        {
            Focusable = true;
            FocusVisualStyle = null;
            ClipToBounds = true;

            m_focusPen = new Pen(new SolidColorBrush(SystemColors.AccentColorLight2), 3);
            m_focusPen.Freeze();

            m_content.Transform = m_scroll;
            m_overlay.Transform = m_scroll;
            AddVisualChild(m_content);
            AddVisualChild(m_overlay);
            AddVisualChild(m_bar);

            m_bar.Scroll += (_, _) =>
            {
                StopAnimation();
                m_offset = m_target = m_bar.Value;
                ApplyOffset();
            };

            Loaded += (_, _) =>
            {
                m_dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
                ThumbnailCache.Updated += OnThumbnailsUpdated;
            };
            Unloaded += (_, _) =>
            {
                ThumbnailCache.Updated -= OnThumbnailsUpdated;
                StopAnimation();
            };
        }

        #endregion

        #region Properties

        /// <summary>The height rows aim for, in device-independent pixels; full rows end up a little shorter or taller.</summary>
        public double RowHeight
        {
            get => m_rowHeight;
            set
            {
                value = Math.Clamp(value, MIN_ROW_HEIGHT, MAX_ROW_HEIGHT);
                if (Math.Abs(value - m_rowHeight) < 0.5)
                {
                    return;
                }

                var anchor = CaptureAnchor();
                m_rowHeight = value;
                if (!double.IsNaN(m_layoutWidth))
                {
                    Layout();
                    RestoreAnchor(anchor);
                    Refresh();
                }
            }
        }

        /// <summary>Every tile, in order.</summary>
        public IReadOnlyList<GridEntry> Entries => m_entries;

        /// <summary>The selected tile (the last one clicked or moved to with the keyboard), or null.</summary>
        public GridEntry? SelectedEntry => m_selected >= 0 && m_selected < m_entries.Length ? m_entries[m_selected] : null;

        /// <summary>The tile that was right-clicked, for the context menu; null if the click wasn't on a tile.</summary>
        public GridEntry? ContextEntry => m_contextIndex >= 0 && m_contextIndex < m_entries.Length ? m_entries[m_contextIndex] : null;

        /// <inheritdoc />
        protected override int VisualChildrenCount => 3;

        #endregion

        #region Public Methods

        /// <summary>
        /// Replaces the tiles. With <paramref name="keepPosition"/> the tile at the top of the view stays where it is (used
        /// while a scan adds photos); otherwise the view goes back to the top.
        /// </summary>
        public void SetContent(IReadOnlyList<GridSection> sections, bool keepPosition)
        {
            string? anchorKey = null;
            double anchorDelta = 0;
            if (keepPosition && FirstVisibleIndex() is int top and >= 0)
            {
                anchorKey = KeyOf(m_entries[top]);
                anchorDelta = m_rects[top].Top - m_offset;
            }

            string? selectedKey = m_selected >= 0 && m_selected < m_entries.Length ? KeyOf(m_entries[m_selected]) : null;

            m_sections = sections;
            m_entries = sections.SelectMany(s => s.Entries).ToArray();
            m_hover = -1;
            m_pressed = -1;
            m_contextIndex = -1;
            m_selected = selectedKey != null ? IndexOfKey(selectedKey) : -1;

            if (!keepPosition)
            {
                m_showFocus = false;
                StopAnimation();
                m_offset = m_target = 0;
            }

            if (!double.IsNaN(m_layoutWidth))
            {
                Layout();
                if (anchorKey != null && IndexOfKey(anchorKey) is int anchor and >= 0)
                {
                    m_offset = m_target = m_rects[anchor].Top - anchorDelta;
                }
                Refresh();
            }
        }

        /// <summary>Selects the tile for <paramref name="path"/> and scrolls it into the middle of the view if it's off screen.</summary>
        public void Reveal(string path)
        {
            int index = IndexOfKey(path);
            if (index < 0)
            {
                return;
            }

            m_selected = index;
            m_showFocus = true;
            var rect = m_rects[index];
            if (rect.Top < m_offset || rect.Bottom > m_offset + ActualHeight)
            {
                ScrollTo(rect.Top + rect.Height / 2 - ActualHeight / 2, animate: false);
            }
            DrawOverlay();
        }

        /// <summary>Scrolls so <paramref name="offset"/> device-independent pixels of content are above the view.</summary>
        public void ScrollTo(double offset, bool animate)
        {
            m_target = Math.Clamp(offset, 0, MaxOffset);
            if (animate)
            {
                StartAnimation();
            }
            else
            {
                StopAnimation();
                m_offset = m_target;
                ApplyOffset();
            }
        }

        #endregion

        #region Protected Methods

        /// <inheritdoc />
        protected override Visual GetVisualChild(int index)
        {
            return index switch
            {
                0 => m_content,
                1 => m_overlay,
                _ => m_bar
            };
        }

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            m_bar.Measure(availableSize);
            return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            double barWidth = m_bar.DesiredSize.Width;
            m_bar.Arrange(new Rect(Math.Max(0, finalSize.Width - barWidth), 0, barWidth, finalSize.Height));

            double width = Math.Max(0, finalSize.Width - barWidth - 6);
            if (width != m_layoutWidth)
            {
                var anchor = CaptureAnchor();
                m_layoutWidth = width;
                Layout();
                RestoreAnchor(anchor);
            }

            Refresh(finalSize.Height);
            return finalSize;
        }

        /// <inheritdoc />
        protected override void OnRender(DrawingContext drawingContext)
        {
            // A transparent background so clicks and the wheel register between tiles too.
            drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        }

        /// <inheritdoc />
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            m_dpi = newDpi.DpiScaleX;
            m_layoutWidth = double.NaN;
            InvalidateArrange();
        }

        /// <inheritdoc />
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                ZoomRequested?.Invoke(this, e.Delta / 120.0);
            }
            else
            {
                int lines = SystemParameters.WheelScrollLines;
                double step = lines < 0 ? ActualHeight * 0.9 : Math.Max(48, lines * 45.0);
                ScrollTo(m_target - e.Delta / 120.0 * step, animate: true);
            }

            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var point = e.GetPosition(this);

            if (m_pressed >= 0 && e.LeftButton == MouseButtonState.Pressed &&
                (Math.Abs(point.X - m_pressPoint.X) > SystemParameters.MinimumHorizontalDragDistance * 2 ||
                 Math.Abs(point.Y - m_pressPoint.Y) > SystemParameters.MinimumVerticalDragDistance * 2))
            {
                StartDrag(m_pressed);
                return;
            }

            SetHover(HitTest(point));
        }

        /// <inheritdoc />
        protected override void OnMouseLeave(MouseEventArgs e)
        {
            SetHover(-1);
        }

        /// <inheritdoc />
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            m_pressPoint = e.GetPosition(this);
            m_pressed = HitTest(m_pressPoint);
            if (m_pressed >= 0)
            {
                CaptureMouse();
            }
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            int index = m_pressed;
            m_pressed = -1;
            ReleaseMouseCapture();

            if (index >= 0 && HitTest(e.GetPosition(this)) == index)
            {
                m_selected = index;
                m_showFocus = false;
                DrawOverlay();
                EntryActivated?.Invoke(this, m_entries[index]);
            }
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            m_contextIndex = HitTest(e.GetPosition(this));
            if (m_contextIndex >= 0)
            {
                m_selected = m_contextIndex;
                DrawOverlay();
            }
        }

        /// <inheritdoc />
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (m_entries.Length == 0)
            {
                return;
            }

            if (e.Key is Key.Enter or Key.Space)
            {
                if (m_selected >= 0)
                {
                    EntryActivated?.Invoke(this, m_entries[m_selected]);
                    e.Handled = true;
                }
                return;
            }

            int current = m_selected >= 0 && m_selected < m_entries.Length ? m_selected : Math.Max(0, FirstVisibleIndex());
            int next = e.Key switch
            {
                Key.Left => current - 1,
                Key.Right => current + 1,
                Key.Up => Vertical(current, m_rects[current].Top + m_rects[current].Height / 2, -1),
                Key.Down => Vertical(current, m_rects[current].Top + m_rects[current].Height / 2, +1),
                Key.PageUp => AtY(current, m_rects[current].Top - ActualHeight * 0.9),
                Key.PageDown => AtY(current, m_rects[current].Bottom + ActualHeight * 0.9),
                Key.Home => 0,
                Key.End => m_entries.Length - 1,
                _ => int.MinValue
            };

            if (next == int.MinValue)
            {
                return;
            }

            // The first key press only shows where the selection is.
            Select(m_selected < 0 || !m_showFocus ? current : Math.Clamp(next, 0, m_entries.Length - 1));
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            DrawOverlay();
        }

        #endregion

        #region Private Methods

        private static T Frozen<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }

        private double MaxOffset => Math.Max(0, m_contentHeight - ActualHeight);

        private static string? KeyOf(GridEntry entry)
        {
            return entry.Photo?.FilePath ?? entry.FolderPath;
        }

        private int IndexOfKey(string key)
        {
            for (int i = 0; i < m_entries.Length; i++)
            {
                if (string.Equals(KeyOf(m_entries[i]), key, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        private static double AspectOf(GridEntry entry)
        {
            if (entry.IsFolder)
            {
                return 1;
            }

            double aspect = entry.Photo!.Aspect;
            return aspect > 0 ? Math.Clamp(aspect, MIN_ASPECT, MAX_ASPECT) : 1;
        }

        private double Snap(double value)
        {
            return Math.Round(value * m_dpi) / m_dpi;
        }

        #region Layout

        /// <summary>
        /// Packs the tiles into rows. A row takes photos until it's as wide as the view at the target height, then keeps or
        /// drops the last photo, whichever leaves the row closer to the target height, and scales the row to fill the width.
        /// </summary>
        private void Layout()
        {
            m_rows.Clear();
            m_rects = new Rect[m_entries.Length];
            double available = Math.Max(60, m_layoutWidth);
            double y = 0;
            int index = 0;

            for (int s = 0; s < m_sections.Count; s++)
            {
                var section = m_sections[s];
                if (s > 0)
                {
                    y += SECTION_GAP;
                }

                if (section.Title != null)
                {
                    m_rows.Add(new Row(y, HEADER_HEIGHT, index, 0, s));
                    y += HEADER_HEIGHT;
                }

                int end = index + section.Entries.Count;
                int rowStart = index;
                double sum = 0;

                for (int i = index; i < end; i++)
                {
                    double aspect = AspectOf(m_entries[i]);
                    int count = i - rowStart + 1;
                    double total = sum + aspect;

                    if (total * m_rowHeight + GAP * (count - 1) < available)
                    {
                        sum = total;
                        continue;
                    }

                    if (count == 1)
                    {
                        // A single photo wider than the view at the target height fills the row on its own.
                        y = PlaceRow(rowStart, 1, available / aspect, y, s, available, justify: true);
                        rowStart = i + 1;
                        sum = 0;
                        continue;
                    }

                    double withIt = (available - GAP * (count - 1)) / total;
                    double without = (available - GAP * (count - 2)) / sum;
                    if (Math.Abs(withIt - m_rowHeight) <= Math.Abs(without - m_rowHeight))
                    {
                        y = PlaceRow(rowStart, count, withIt, y, s, available, justify: true);
                        rowStart = i + 1;
                        sum = 0;
                    }
                    else
                    {
                        y = PlaceRow(rowStart, count - 1, without, y, s, available, justify: true);
                        rowStart = i;
                        sum = aspect;
                        if (aspect * m_rowHeight >= available)
                        {
                            y = PlaceRow(i, 1, available / aspect, y, s, available, justify: true);
                            rowStart = i + 1;
                            sum = 0;
                        }
                    }
                }

                if (rowStart < end)
                {
                    y = PlaceRow(rowStart, end - rowStart, m_rowHeight, y, s, available, justify: false);
                }

                index = end;
            }

            m_contentHeight = y + BOTTOM_PAD;
        }

        private double PlaceRow(int first, int count, double height, double y, int section, double available, bool justify)
        {
            double h = Snap(height);
            double x = 0;

            for (int k = 0; k < count; k++)
            {
                double width = AspectOf(m_entries[first + k]) * height;
                double left = Snap(x);
                double right = justify && k == count - 1 ? Snap(available) : Snap(x + width);
                m_rects[first + k] = new Rect(left, y, Math.Max(1, right - left), h);
                x += width + GAP;
            }

            m_rows.Add(new Row(y, h, first, count, section));
            return y + h + GAP;
        }

        /// <summary>Index of the last row starting at or above <paramref name="y"/>, or 0; -1 when there are no rows.</summary>
        private int FindRow(double y)
        {
            if (m_rows.Count == 0)
            {
                return -1;
            }

            int low = 0;
            int high = m_rows.Count - 1;
            while (low < high)
            {
                int mid = (low + high + 1) / 2;
                if (m_rows[mid].Top <= y)
                {
                    low = mid;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return low;
        }

        private int FirstVisibleIndex()
        {
            for (int r = Math.Max(0, FindRow(m_offset)); r < m_rows.Count; r++)
            {
                var row = m_rows[r];
                if (row.Count > 0 && row.Top + row.Height > m_offset)
                {
                    return row.First;
                }
            }

            return m_entries.Length > 0 ? 0 : -1;
        }

        private (int Index, double Delta)? CaptureAnchor()
        {
            int index = FirstVisibleIndex();
            return index >= 0 && index < m_rects.Length ? (index, m_rects[index].Top - m_offset) : null;
        }

        private void RestoreAnchor((int Index, double Delta)? anchor)
        {
            if (anchor is { } a && a.Index < m_rects.Length)
            {
                m_offset = m_target = Math.Max(0, m_rects[a.Index].Top - a.Delta);
            }
        }

        private int HitTest(Point point)
        {
            if (point.X >= ActualWidth - m_bar.ActualWidth)
            {
                return -1;
            }

            double y = point.Y + m_offset;
            int r = FindRow(y);
            if (r < 0)
            {
                return -1;
            }

            var row = m_rows[r];
            if (row.Count == 0 || y >= row.Top + row.Height)
            {
                return -1;
            }

            for (int i = row.First; i < row.First + row.Count; i++)
            {
                if (m_rects[i].Contains(point.X, y))
                {
                    return i;
                }
            }

            return -1;
        }

        #endregion

        #region Drawing

        /// <summary>Updates the scroll range and redraws everything; call after the layout or the size changes.</summary>
        private void Refresh(double? height = null)
        {
            double viewHeight = height ?? ActualHeight;
            double max = Math.Max(0, m_contentHeight - viewHeight);
            m_bar.Minimum = 0;
            m_bar.Maximum = max;
            m_bar.ViewportSize = viewHeight;
            m_bar.LargeChange = viewHeight * 0.9;
            m_bar.SmallChange = 48;
            m_bar.Visibility = max > 0 ? Visibility.Visible : Visibility.Hidden;

            m_offset = Math.Clamp(m_offset, 0, max);
            m_target = Math.Clamp(m_target, 0, max);
            m_drawnTop = double.NaN;
            ApplyOffset();
        }

        private void ApplyOffset()
        {
            m_scroll.Y = -Snap(m_offset);
            m_bar.Value = m_offset;

            if (double.IsNaN(m_drawnTop) || m_offset < m_drawnTop || m_offset + ActualHeight > m_drawnBottom)
            {
                DrawContent();
            }

            if (IsMouseOver && m_pressed < 0)
            {
                SetHover(HitTest(Mouse.GetPosition(this)), force: true);
            }
            else
            {
                DrawOverlay();
            }
        }

        private void DrawContent()
        {
            double viewHeight = ActualHeight;
            double top = Math.Max(0, m_offset - viewHeight * 0.6);
            double bottom = m_offset + viewHeight * 1.6;
            m_drawnTop = top;
            m_drawnBottom = bottom;

            var wanted = new List<(PhotoItem Item, int Pixels, double Distance)>();

            using (var dc = m_content.RenderOpen())
            {
                for (int r = Math.Max(0, FindRow(top)); r < m_rows.Count && m_rows[r].Top < bottom; r++)
                {
                    var row = m_rows[r];
                    if (row.Count == 0)
                    {
                        DrawHeader(dc, row);
                        continue;
                    }

                    for (int i = row.First; i < row.First + row.Count; i++)
                    {
                        DrawTile(dc, i, wanted);
                    }
                }
            }

            // Ask for the thumbnails nearest the view last: the cache makes the most recent requests first.
            foreach (var request in wanted.OrderByDescending(w => w.Distance))
            {
                ThumbnailCache.Request(request.Item, request.Pixels);
            }
        }

        private void DrawHeader(DrawingContext dc, Row row)
        {
            var section = m_sections[row.Section];
            var title = Text(section.Title ?? "", m_headerFace, 20, Brushes.White);
            dc.DrawText(title, new Point(2, row.Top + 16));

            if (!string.IsNullOrEmpty(section.Note))
            {
                var note = Text(section.Note, m_textFace, 13, m_dimText);
                dc.DrawText(note, new Point(2 + title.Width + 12, row.Top + 16 + title.Baseline - note.Baseline));
            }
        }

        private void DrawTile(DrawingContext dc, int index, List<(PhotoItem, int, double)> wanted)
        {
            var rect = m_rects[index];
            var entry = m_entries[index];
            var photo = entry.Photo ?? entry.Cover;
            BitmapSource? thumb = null;

            if (photo != null)
            {
                int pixels = (int)Math.Ceiling(Math.Max(rect.Width, rect.Height) * m_dpi);
                thumb = ThumbnailCache.TryGet(photo, pixels, out bool request);
                if (request)
                {
                    double distance = rect.Bottom < m_offset ? m_offset - rect.Bottom : rect.Top > m_offset + ActualHeight ? rect.Top - m_offset - ActualHeight : 0;
                    wanted.Add((photo, pixels, distance));
                }
            }

            dc.PushClip(new RectangleGeometry(rect, CORNER, CORNER));

            if (thumb != null)
            {
                dc.DrawImage(thumb, Cover(rect, thumb));
            }
            else
            {
                dc.DrawRectangle(m_placeholder, null, rect);

                if (entry.IsFolder)
                {
                    DrawCentered(dc, Text("\uE8B7", m_iconFace, Math.Min(56, rect.Height / 3), m_dimText), rect, -10);
                }
                else if (photo != null && ThumbnailCache.HasFailed(photo))
                {
                    // No thumbnail is possible: say what kind of file it is instead.
                    DrawCentered(dc, Text(Path.GetExtension(photo.Name).TrimStart('.').ToUpperInvariant(), m_labelFace, 13, m_dimText), rect, 0);
                }
            }

            if (entry.IsFolder)
            {
                DrawLabel(dc, rect, entry.Name, $"{entry.Count:N0}", "\uE8B7");
            }

            dc.Pop();
        }

        /// <summary>The name strip along the bottom of a tile: a fade to dark, an icon, the name and a dim note.</summary>
        private void DrawLabel(DrawingContext dc, Rect rect, string name, string? note, string? glyph)
        {
            double band = Math.Min(64, rect.Height * 0.6);
            dc.DrawRectangle(m_labelShade, null, new Rect(rect.Left, rect.Bottom - band, rect.Width, band));

            double x = rect.Left + 10;
            double maxWidth = rect.Width - 20;

            if (glyph != null)
            {
                var icon = Text(glyph, m_iconFace, 15, Brushes.White);
                dc.DrawText(icon, new Point(x, rect.Bottom - 10 - icon.Height));
                x += icon.Width + 7;
                maxWidth -= icon.Width + 7;
            }

            FormattedText? noteText = note == null ? null : Text(note, m_textFace, 12, m_dimText);
            if (noteText != null)
            {
                maxWidth -= noteText.Width + 8;
                dc.DrawText(noteText, new Point(rect.Right - 10 - noteText.Width, rect.Bottom - 10 - noteText.Height));
            }

            if (maxWidth > 12)
            {
                var label = Text(name, m_labelFace, 13, Brushes.White);
                label.MaxTextWidth = maxWidth;
                label.MaxLineCount = 1;
                label.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(label, new Point(x, rect.Bottom - 10 - label.Height));
            }
        }

        private static void DrawCentered(DrawingContext dc, FormattedText text, Rect rect, double dy)
        {
            dc.DrawText(text, new Point(rect.Left + (rect.Width - text.Width) / 2, rect.Top + (rect.Height - text.Height) / 2 + dy));
        }

        /// <summary>The rectangle to draw <paramref name="image"/> in so it fills <paramref name="rect"/>, cropping the overflow evenly.</summary>
        private static Rect Cover(Rect rect, BitmapSource image)
        {
            double imageAspect = (double)image.PixelWidth / image.PixelHeight;
            double rectAspect = rect.Width / rect.Height;

            if (imageAspect > rectAspect)
            {
                double width = rect.Height * imageAspect;
                return new Rect(rect.Left - (width - rect.Width) / 2, rect.Top, width, rect.Height);
            }

            double height = rect.Width / imageAspect;
            return new Rect(rect.Left, rect.Top - (height - rect.Height) / 2, rect.Width, height);
        }

        private void DrawOverlay()
        {
            using var dc = m_overlay.RenderOpen();

            if (m_hover >= 0 && m_hover < m_entries.Length)
            {
                var rect = m_rects[m_hover];
                var entry = m_entries[m_hover];
                dc.PushClip(new RectangleGeometry(rect, CORNER, CORNER));
                dc.DrawRectangle(m_hoverBrush, null, rect);
                if (!entry.IsFolder && rect.Height >= 60)
                {
                    DrawLabel(dc, rect, entry.Name, null, null);
                }
                dc.Pop();
            }

            if (m_showFocus && m_selected >= 0 && m_selected < m_entries.Length)
            {
                var rect = m_rects[m_selected];
                rect.Inflate(1, 1);
                dc.DrawRoundedRectangle(null, m_focusPen, rect, CORNER + 1, CORNER + 1);
            }
        }

        private FormattedText Text(string text, Typeface face, double size, Brush brush)
        {
            return new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, m_dpi);
        }

        private void OnThumbnailsUpdated(object? sender, EventArgs e)
        {
            if (IsVisible && !double.IsNaN(m_layoutWidth))
            {
                DrawContent();
                DrawOverlay();
            }
        }

        #endregion

        #region Interaction

        private void SetHover(int index, bool force = false)
        {
            if (index == m_hover && !force)
            {
                return;
            }

            m_hover = index;
            Cursor = index >= 0 ? Cursors.Hand : null;
            DrawOverlay();
        }

        private void Select(int index)
        {
            m_selected = index;
            m_showFocus = true;

            var rect = m_rects[index];
            double viewHeight = ActualHeight;
            if (rect.Top - 8 < m_target)
            {
                ScrollTo(rect.Top - (index == 0 ? rect.Top : 8 + (IsFirstInSection(index) ? HEADER_HEIGHT : 0)), animate: true);
            }
            else if (rect.Bottom + 8 > m_target + viewHeight)
            {
                ScrollTo(rect.Bottom + 8 - viewHeight, animate: true);
            }

            DrawOverlay();
        }

        private bool IsFirstInSection(int index)
        {
            int r = FindRow(m_rects[index].Top);
            return r > 0 && m_rows[r - 1].Count == 0 && m_rows[r].First == index;
        }

        /// <summary>The tile in the row above or below whose centre is nearest horizontally.</summary>
        private int Vertical(int current, double y, int direction)
        {
            int r = FindRow(y);
            do
            {
                r += direction;
            }
            while (r >= 0 && r < m_rows.Count && m_rows[r].Count == 0);

            return r < 0 || r >= m_rows.Count ? current : Nearest(m_rows[r], m_rects[current]);
        }

        /// <summary>The tile at height <paramref name="y"/> (in content coordinates) nearest the current one horizontally.</summary>
        private int AtY(int current, double y)
        {
            y = Math.Clamp(y, 0, m_contentHeight);
            int r = Math.Max(0, FindRow(y));
            while (r < m_rows.Count && m_rows[r].Count == 0)
            {
                r++;
            }

            return r >= m_rows.Count ? m_entries.Length - 1 : Nearest(m_rows[r], m_rects[current]);
        }

        private int Nearest(Row row, Rect from)
        {
            double centre = from.Left + from.Width / 2;
            int best = row.First;
            double bestDistance = double.MaxValue;

            for (int i = row.First; i < row.First + row.Count; i++)
            {
                double distance = Math.Abs(m_rects[i].Left + m_rects[i].Width / 2 - centre);
                if (distance < bestDistance)
                {
                    best = i;
                    bestDistance = distance;
                }
            }

            return best;
        }

        private void StartDrag(int index)
        {
            m_pressed = -1;
            ReleaseMouseCapture();

            string? path = KeyOf(m_entries[index]);
            if (path == null)
            {
                return;
            }

            // Copy or link only: letting Explorer move the file out of the folder by accident would be unkind.
            var data = new DataObject(DataFormats.FileDrop, new[] { path });
            DragDrop.DoDragDrop(this, data, DragDropEffects.Copy | DragDropEffects.Link);
        }

        #endregion

        #region Smooth Scrolling

        private void StartAnimation()
        {
            if (m_animating)
            {
                return;
            }

            m_animating = true;
            m_lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnRendering;
        }

        private void StopAnimation()
        {
            if (!m_animating)
            {
                return;
            }

            m_animating = false;
            CompositionTarget.Rendering -= OnRendering;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == m_lastFrame)
            {
                return;
            }

            double seconds = m_lastFrame == TimeSpan.Zero ? 1.0 / 60 : Math.Min(0.05, (now - m_lastFrame).TotalSeconds);
            m_lastFrame = now;

            // Close a fixed fraction of the remaining distance per unit of time: fast at first, easing to a stop.
            m_offset += (m_target - m_offset) * (1 - Math.Exp(-seconds / SCROLL_SMOOTHING));
            if (Math.Abs(m_target - m_offset) < 0.5)
            {
                m_offset = m_target;
                StopAnimation();
            }

            ApplyOffset();
        }

        #endregion

        #endregion

    }

}
