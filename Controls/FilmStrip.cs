using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NullSave.Pix
{

    /// <summary>
    /// A row of small square thumbnails along the bottom of the viewer, with the current photo highlighted and kept in
    /// the middle. Click one to go to it; the mouse wheel scrolls the strip.
    /// </summary>
    internal sealed class FilmStrip : FrameworkElement
    {

        #region Constants

        private const double THUMB = 60;
        private const double GAP = 4;
        private const double PAD = 8;
        private const double CORNER = 4;
        private const double SCROLL_SMOOTHING = 0.08;

        #endregion

        #region Events

        /// <summary>Raised with the index of a clicked thumbnail.</summary>
        public event EventHandler<int>? ItemClicked;

        #endregion

        #region Fields

        private static readonly Brush m_placeholder = Frozen(new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x2E)));
        private static readonly Brush m_dim = Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)));
        private static readonly Brush m_hoverBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)));

        private readonly Pen m_currentPen;
        private IReadOnlyList<PhotoItem> m_items = [];
        private int m_current = -1;
        private int m_hover = -1;
        private double m_offset;
        private double m_target;
        private bool m_animating;
        private TimeSpan m_lastFrame;

        #endregion

        #region Constructors

        /// <summary>Creates an empty strip.</summary>
        public FilmStrip()
        {
            Height = THUMB + 2 * PAD;
            ClipToBounds = true;
            m_currentPen = new Pen(new SolidColorBrush(SystemColors.AccentColorLight2), 2.5);
            m_currentPen.Freeze();

            Loaded += (_, _) => ThumbnailCache.Updated += OnThumbnailsUpdated;
            Unloaded += (_, _) =>
            {
                ThumbnailCache.Updated -= OnThumbnailsUpdated;
                StopAnimation();
            };
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    m_offset = m_target = CentreOffset(m_current);
                    InvalidateVisual();
                }
            };
        }

        #endregion

        #region Public Methods

        /// <summary>Shows <paramref name="items"/> with <paramref name="current"/> highlighted and centred.</summary>
        public void SetItems(IReadOnlyList<PhotoItem> items, int current)
        {
            m_items = items;
            m_current = current;
            m_hover = -1;
            m_offset = m_target = CentreOffset(current);
            InvalidateVisual();
        }

        /// <summary>Highlights <paramref name="index"/> and slides the strip to centre it.</summary>
        public void SetCurrent(int index)
        {
            m_current = index;
            m_target = CentreOffset(index);
            if (IsVisible)
            {
                StartAnimation();
            }
            else
            {
                m_offset = m_target;
            }
            InvalidateVisual();
        }

        #endregion

        #region Protected Methods

        /// <inheritdoc />
        protected override void OnRender(DrawingContext drawingContext)
        {
            drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (m_items.Count == 0 || ActualWidth <= 0)
            {
                return;
            }

            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int pixels = (int)Math.Ceiling(THUMB * dpi * 1.4);
            int first = Math.Max(0, (int)Math.Floor((m_offset - PAD) / (THUMB + GAP)));
            int last = Math.Min(m_items.Count - 1, (int)Math.Ceiling((m_offset + ActualWidth) / (THUMB + GAP)));
            var wanted = new List<(PhotoItem Item, int Distance)>();

            for (int i = first; i <= last; i++)
            {
                var rect = ItemRect(i);
                var item = m_items[i];
                var thumb = ThumbnailCache.TryGet(item, pixels, out bool request);
                if (request)
                {
                    wanted.Add((item, Math.Abs(i - m_current)));
                }

                drawingContext.PushClip(new RectangleGeometry(rect, CORNER, CORNER));
                if (thumb != null)
                {
                    drawingContext.DrawImage(thumb, Square(rect, thumb));
                }
                else
                {
                    drawingContext.DrawRectangle(m_placeholder, null, rect);
                }

                if (i != m_current)
                {
                    drawingContext.DrawRectangle(i == m_hover ? m_hoverBrush : m_dim, null, rect);
                }
                drawingContext.Pop();

                if (i == m_current)
                {
                    var ring = rect;
                    ring.Inflate(1, 1);
                    drawingContext.DrawRoundedRectangle(null, m_currentPen, ring, CORNER + 1, CORNER + 1);
                }
            }

            foreach (var request in wanted.OrderByDescending(w => w.Distance))
            {
                ThumbnailCache.Request(request.Item, pixels);
            }
        }

        /// <inheritdoc />
        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            m_offset = m_target = CentreOffset(m_current);
        }

        /// <inheritdoc />
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            m_target = Math.Clamp(m_target - e.Delta / 120.0 * (THUMB + GAP) * 2, MinOffset, MaxOffset);
            StartAnimation();
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnMouseMove(MouseEventArgs e)
        {
            int hover = HitTest(e.GetPosition(this));
            if (hover != m_hover)
            {
                m_hover = hover;
                Cursor = hover >= 0 ? Cursors.Hand : null;
                InvalidateVisual();
            }
        }

        /// <inheritdoc />
        protected override void OnMouseLeave(MouseEventArgs e)
        {
            m_hover = -1;
            InvalidateVisual();
        }

        /// <inheritdoc />
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            int index = HitTest(e.GetPosition(this));
            if (index >= 0)
            {
                ItemClicked?.Invoke(this, index);
                e.Handled = true;
            }
        }

        #endregion

        #region Private Methods

        private static T Frozen<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }

        private double ContentWidth => m_items.Count * (THUMB + GAP) - GAP + 2 * PAD;

        /// <summary>When the strip is narrower than the view, a negative offset centres it.</summary>
        private double MinOffset => ContentWidth <= ActualWidth ? -(ActualWidth - ContentWidth) / 2 : 0;

        private double MaxOffset => ContentWidth <= ActualWidth ? MinOffset : ContentWidth - ActualWidth;

        private double CentreOffset(int index)
        {
            if (index < 0)
            {
                return MinOffset;
            }

            return Math.Clamp(PAD + index * (THUMB + GAP) + THUMB / 2 - ActualWidth / 2, MinOffset, MaxOffset);
        }

        private Rect ItemRect(int index)
        {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double left = Math.Round((PAD + index * (THUMB + GAP) - m_offset) * dpi) / dpi;
            return new Rect(left, PAD, THUMB, THUMB);
        }

        private int HitTest(Point point)
        {
            double x = point.X + m_offset - PAD;
            if (x < 0 || point.Y < PAD || point.Y > PAD + THUMB)
            {
                return -1;
            }

            int index = (int)(x / (THUMB + GAP));
            return index < m_items.Count && x - index * (THUMB + GAP) <= THUMB ? index : -1;
        }

        private static Rect Square(Rect rect, BitmapSource image)
        {
            double aspect = (double)image.PixelWidth / image.PixelHeight;
            return aspect > 1
                ? new Rect(rect.Left - (rect.Height * aspect - rect.Width) / 2, rect.Top, rect.Height * aspect, rect.Height)
                : new Rect(rect.Left, rect.Top - (rect.Width / aspect - rect.Height) / 2, rect.Width, rect.Width / aspect);
        }

        private void OnThumbnailsUpdated(object? sender, EventArgs e)
        {
            if (IsVisible)
            {
                InvalidateVisual();
            }
        }

        private void StartAnimation()
        {
            if (!m_animating)
            {
                m_animating = true;
                m_lastFrame = TimeSpan.Zero;
                CompositionTarget.Rendering += OnRendering;
            }
        }

        private void StopAnimation()
        {
            if (m_animating)
            {
                m_animating = false;
                CompositionTarget.Rendering -= OnRendering;
            }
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
            m_offset += (m_target - m_offset) * (1 - Math.Exp(-seconds / SCROLL_SMOOTHING));
            if (Math.Abs(m_target - m_offset) < 0.5)
            {
                m_offset = m_target;
                StopAnimation();
            }

            InvalidateVisual();
        }

        #endregion

    }

}
