using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NullSave.Pix
{

    /// <summary>
    /// Shows one picture with zoom and pan.
    /// <para>
    /// Zoom is in screen pixels: at 100% one pixel of the picture covers one pixel of the display, whatever the Windows
    /// scaling setting. "Fit" shows the whole picture as large as the view allows, enlarging a picture smaller than the
    /// view. The picture can't be zoomed out further than fit or 100%, whichever is smaller, or dragged off screen.
    /// </para>
    /// </summary>
    internal sealed class ZoomView : FrameworkElement
    {

        #region Constants

        public const double MAX_ZOOM = 32;
        private const double ANIMATION_SECONDS = 0.16;

        #endregion

        #region Events

        /// <summary>Raised when the zoom level or fit state changes.</summary>
        public event EventHandler? ZoomChanged;

        #endregion

        #region Fields

        private readonly Stopwatch m_clock = new();
        private BitmapSource? m_bitmap;
        private int m_pixelWidth;
        private int m_pixelHeight;
        private int m_rotation;
        private double m_zoom = 1;
        private double m_left;
        private double m_top;
        private bool m_fit = true;
        private double m_dpi = 1;
        private BitmapScalingMode m_scaling = BitmapScalingMode.HighQuality;

        private bool m_animating;
        private double m_fromZoom;
        private double m_toZoom;
        private Point m_anchor;

        private bool m_dragging;
        private Point m_dragStart;
        private double m_dragLeft;
        private double m_dragTop;

        #endregion

        #region Constructors

        /// <summary>Creates an empty view.</summary>
        public ZoomView()
        {
            ClipToBounds = true;
            Focusable = false;
            RenderOptions.SetBitmapScalingMode(this, m_scaling);
            Loaded += (_, _) => m_dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            Unloaded += (_, _) => StopAnimation();
        }

        #endregion

        #region Properties

        /// <summary>The zoom level: 1 is 100%, one picture pixel per screen pixel.</summary>
        public double Zoom => m_zoom;

        /// <summary>Whether the picture is fitted to the view (and stays fitted as the view is resized).</summary>
        public bool IsFit => m_fit;

        /// <summary>The zoom level that fits the whole picture in the view: above 1 for a picture smaller than the view.</summary>
        public double FitZoom
        {
            get
            {
                if (m_pixelWidth <= 0 || m_pixelHeight <= 0 || ActualWidth <= 0 || ActualHeight <= 0)
                {
                    return 1;
                }

                return Math.Min(ActualWidth * m_dpi / RotatedWidth, ActualHeight * m_dpi / RotatedHeight);
            }
        }

        /// <summary>The smallest zoom allowed: the fit level, or 100% for a picture that fitting enlarges.</summary>
        public double MinZoom => Math.Min(FitZoom, 1);

        /// <summary>Whether part of the picture is outside the view, so dragging moves it.</summary>
        public bool CanPan => DisplayWidth > ActualWidth + 0.5 || DisplayHeight > ActualHeight + 0.5;

        /// <summary>Whether a picture (or its placeholder) is showing.</summary>
        public bool HasImage => m_bitmap != null;

        /// <summary>The bitmap being drawn.</summary>
        public BitmapSource? Bitmap => m_bitmap;

        private double RotatedWidth => m_rotation % 180 == 0 ? m_pixelWidth : m_pixelHeight;

        private double RotatedHeight => m_rotation % 180 == 0 ? m_pixelHeight : m_pixelWidth;

        private double DisplayWidth => RotatedWidth * m_zoom / m_dpi;

        private double DisplayHeight => RotatedHeight * m_zoom / m_dpi;

        #endregion

        #region Public Methods

        /// <summary>
        /// Shows <paramref name="bitmap"/> as a picture of <paramref name="pixelWidth"/> × <paramref name="pixelHeight"/>
        /// pixels (the bitmap may be smaller, such as a thumbnail standing in until the full picture is decoded), turned by
        /// <paramref name="rotation"/> degrees. With <paramref name="keepView"/> the zoom and position are kept, which is
        /// used when the full picture replaces its placeholder.
        /// </summary>
        public void SetImage(BitmapSource? bitmap, int pixelWidth, int pixelHeight, int rotation, bool keepView)
        {
            bool sameSize = pixelWidth == m_pixelWidth && pixelHeight == m_pixelHeight && rotation == m_rotation;
            m_bitmap = bitmap;
            m_pixelWidth = pixelWidth;
            m_pixelHeight = pixelHeight;
            m_rotation = rotation;

            if (!keepView || !sameSize)
            {
                StopAnimation();
                m_fit = true;
            }

            if (m_fit)
            {
                m_zoom = FitZoom;
            }

            Clamp();
            Changed();
        }

        /// <summary>Replaces the bitmap without touching the view: for the next frame of an animation.</summary>
        public void SetFrame(BitmapSource bitmap)
        {
            m_bitmap = bitmap;
            InvalidateVisual();
        }

        /// <summary>Zooms to <paramref name="zoom"/>, keeping the picture point under <paramref name="anchor"/> (view coordinates) still.</summary>
        public void ZoomTo(double zoom, Point? anchor = null, bool animate = true)
        {
            if (m_bitmap == null)
            {
                return;
            }

            zoom = Math.Clamp(zoom, MinZoom, MAX_ZOOM);
            m_anchor = anchor ?? new Point(ActualWidth / 2, ActualHeight / 2);
            m_fit = Math.Abs(zoom - FitZoom) < 1e-6;

            if (!animate || !IsLoaded)
            {
                StopAnimation();
                ApplyZoom(zoom, m_anchor);
                return;
            }

            m_fromZoom = m_zoom;
            m_toZoom = zoom;
            m_clock.Restart();
            if (!m_animating)
            {
                m_animating = true;
                CompositionTarget.Rendering += OnRendering;
            }
        }

        /// <summary>Multiplies the zoom (towards the animation's end point if one is running).</summary>
        public void ZoomBy(double factor, Point? anchor = null, bool animate = true)
        {
            ZoomTo((m_animating ? m_toZoom : m_zoom) * factor, anchor, animate);
        }

        /// <summary>Fits the whole picture in the view.</summary>
        public void FitToWindow(bool animate = true)
        {
            ZoomTo(FitZoom, null, animate);
            m_fit = true;
            Changed();
        }

        /// <summary>Turns the picture by <paramref name="degrees"/> (a multiple of 90).</summary>
        public void Rotate(int degrees)
        {
            m_rotation = ((m_rotation + degrees) % 360 + 360) % 360;
            StopAnimation();
            if (m_fit || m_zoom < MinZoom)
            {
                m_fit = true;
                m_zoom = FitZoom;
            }
            Clamp();
            Changed();
        }

        /// <summary>Moves the picture by the given distance in device-independent pixels, where it extends past the view.</summary>
        public void PanBy(double dx, double dy)
        {
            m_left += dx;
            m_top += dy;
            Clamp();
            InvalidateVisual();
        }

        #endregion

        #region Protected Methods

        /// <inheritdoc />
        protected override void OnRender(DrawingContext drawingContext)
        {
            // A transparent background so the mouse registers everywhere, not only over the picture.
            drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

            if (m_bitmap == null)
            {
                return;
            }

            double width = DisplayWidth;
            double height = DisplayHeight;
            double left = Snap(m_left);
            double top = Snap(m_top);

            if (m_rotation == 0)
            {
                drawingContext.DrawImage(m_bitmap, new Rect(left, top, width, height));
                return;
            }

            // Draw unrotated around the same centre, then turn it into place.
            var centre = new Point(left + width / 2, top + height / 2);
            double drawWidth = m_rotation % 180 == 0 ? width : height;
            double drawHeight = m_rotation % 180 == 0 ? height : width;
            drawingContext.PushTransform(new RotateTransform(m_rotation, centre.X, centre.Y));
            drawingContext.DrawImage(m_bitmap, new Rect(centre.X - drawWidth / 2, centre.Y - drawHeight / 2, drawWidth, drawHeight));
            drawingContext.Pop();
        }

        /// <inheritdoc />
        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);

            if (m_fit || m_zoom < MinZoom)
            {
                StopAnimation();
                m_fit = true;
                m_zoom = FitZoom;
            }
            else
            {
                // Keep the same part of the picture in the middle of the view.
                m_left += (sizeInfo.NewSize.Width - sizeInfo.PreviousSize.Width) / 2;
                m_top += (sizeInfo.NewSize.Height - sizeInfo.PreviousSize.Height) / 2;
            }

            Clamp();
            Changed();
        }

        /// <inheritdoc />
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            m_dpi = newDpi.DpiScaleX;
            if (m_fit)
            {
                m_zoom = FitZoom;
            }
            Clamp();
            Changed();
        }

        /// <inheritdoc />
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                // Double-click flips between fitting the view and 100% at the clicked spot. A picture that already
                // fits at 100% goes to 200% instead.
                if (m_fit)
                {
                    ZoomTo(Math.Abs(FitZoom - 1) < 0.001 ? 2 : 1, e.GetPosition(this));
                }
                else
                {
                    FitToWindow();
                }
                e.Handled = true;
                return;
            }

            if (CanPan)
            {
                m_dragging = true;
                m_dragStart = e.GetPosition(this);
                m_dragLeft = m_left;
                m_dragTop = m_top;
                StopAnimation();
                CaptureMouse();
                Cursor = Cursors.SizeAll;
                e.Handled = true;
            }
        }

        /// <inheritdoc />
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!m_dragging)
            {
                return;
            }

            var point = e.GetPosition(this);
            m_left = m_dragLeft + point.X - m_dragStart.X;
            m_top = m_dragTop + point.Y - m_dragStart.Y;
            Clamp();
            InvalidateVisual();
        }

        /// <inheritdoc />
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (m_dragging)
            {
                m_dragging = false;
                ReleaseMouseCapture();
                Cursor = null;
                e.Handled = true;
            }
        }

        #endregion

        #region Private Methods

        private double Snap(double value)
        {
            return Math.Round(value * m_dpi) / m_dpi;
        }

        /// <summary>Sets the zoom so the picture point under <paramref name="anchor"/> stays under it.</summary>
        private void ApplyZoom(double zoom, Point anchor)
        {
            double width = DisplayWidth;
            double height = DisplayHeight;
            double fx = width > 0 ? (anchor.X - m_left) / width : 0.5;
            double fy = height > 0 ? (anchor.Y - m_top) / height : 0.5;

            m_zoom = zoom;
            m_left = anchor.X - fx * DisplayWidth;
            m_top = anchor.Y - fy * DisplayHeight;
            Clamp();
            Changed();
        }

        /// <summary>Centres the picture along any axis where it's smaller than the view, and stops it leaving gaps along the others.</summary>
        private void Clamp()
        {
            double width = DisplayWidth;
            double height = DisplayHeight;

            m_left = width <= ActualWidth ? (ActualWidth - width) / 2 : Math.Clamp(m_left, ActualWidth - width, 0);
            m_top = height <= ActualHeight ? (ActualHeight - height) / 2 : Math.Clamp(m_top, ActualHeight - height, 0);
        }

        private void Changed()
        {
            // Smooth scaling when shrinking; plain bilinear up to 300% and for a small picture enlarged to fit; zoomed in
            // further than that, show the pixels as pixels.
            var scaling = m_zoom < 0.999 ? BitmapScalingMode.HighQuality
                : m_zoom < 3 || m_fit ? BitmapScalingMode.Linear
                : BitmapScalingMode.NearestNeighbor;
            if (scaling != m_scaling)
            {
                m_scaling = scaling;
                RenderOptions.SetBitmapScalingMode(this, scaling);
            }

            InvalidateVisual();
            ZoomChanged?.Invoke(this, EventArgs.Empty);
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
            double t = Math.Min(1, m_clock.Elapsed.TotalSeconds / ANIMATION_SECONDS);
            double eased = 1 - Math.Pow(1 - t, 3);

            // Interpolate in log space so each step looks like the same amount of zoom.
            double zoom = Math.Exp(Math.Log(m_fromZoom) + (Math.Log(m_toZoom) - Math.Log(m_fromZoom)) * eased);
            ApplyZoom(zoom, m_anchor);

            if (t >= 1)
            {
                StopAnimation();
            }
        }

        #endregion

    }

}
