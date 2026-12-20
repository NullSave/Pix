using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NullSave.Pix
{

    /// <summary>
    /// Shows photos one at a time, full screen by default, with zoom, pan, a filmstrip, an info panel and a slideshow.
    /// Opened from the gallery it steps through what the gallery was showing; opened on a file from Explorer it steps
    /// through the pictures in that file's folder.
    /// </summary>
    public partial class ViewerWindow : Window
    {

        #region Constants

        private const double WHEEL_ZOOM_STEP = 1.2;
        private const double BUTTON_ZOOM_STEP = 1.25;
        private const double PAN_STEP = 80;

        #endregion

        #region Events

        /// <summary>Raised after a photo has been moved to the Recycle Bin from the viewer.</summary>
        internal event EventHandler<PhotoItem>? PhotoDeleted;

        #endregion

        #region Fields

        private static readonly double[] m_zoomPresets = [0.25, 0.5, 1, 1.5, 2, 4, 8, 16];

        private readonly List<PhotoItem> m_items;
        private readonly bool m_fromGallery;
        private readonly Dictionary<string, Task<LoadedImage>> m_loads = [];
        private readonly Dictionary<string, int> m_rotations = new(StringComparer.OrdinalIgnoreCase);
        private readonly DispatcherTimer m_idleTimer;
        private readonly DispatcherTimer m_slideshowTimer;
        private readonly DispatcherTimer m_animationTimer;
        private readonly DispatcherTimer m_toastTimer;
        private int m_index;
        private LoadedImage? m_loaded;
        private int m_showVersion;
        private int m_detailsVersion;
        private bool m_placeholder;
        private bool m_fullScreen;
        private WindowState m_restoreState = WindowState.Normal;
        private bool m_slideshow;
        private bool m_slideshowWasFullScreen;
        private bool m_slideshowHadInfo;
        private bool m_updatingZoomUi;
        private bool m_chromeHidden;
        private IReadOnlyList<AnimationFrame>? m_frames;
        private int m_frame;
        private double m_wheel;
        private Point m_lastMouse = new(double.NaN, double.NaN);
        private bool m_closed;

        #endregion

        #region Constructors

        /// <summary>Opens on <paramref name="items"/>[<paramref name="index"/>]. Pass the gallery window to open over it.</summary>
        internal ViewerWindow(IEnumerable<PhotoItem> items, int index, Window? gallery)
        {
            InitializeComponent();

            m_items = items.ToList();
            m_index = Math.Clamp(index, 0, Math.Max(0, m_items.Count - 1));
            m_fromGallery = gallery != null;

            m_idleTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromSeconds(2.5) };
            m_idleTimer.Tick += (_, _) => OnIdle();
            m_slideshowTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
            m_slideshowTimer.Tick += (_, _) => Go(m_index + 1 < m_items.Count ? m_index + 1 : 0);
            m_animationTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher);
            m_animationTimer.Tick += (_, _) => NextFrame();
            m_toastTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromSeconds(1.4) };
            m_toastTimer.Tick += (_, _) =>
            {
                m_toastTimer.Stop();
                Fade(Toast, 0);
            };

            BackButton.ToolTip = m_fromGallery ? "Back to the gallery (Esc)" : "Close (Esc)";
            PlaceWindow(gallery);
            WireEvents();

            var settings = Settings.Current;
            StripToggle.IsChecked = settings.ShowFilmstrip;
            StripBar.Visibility = settings.ShowFilmstrip ? Visibility.Visible : Visibility.Collapsed;
            InfoToggle.IsChecked = settings.ShowInfo;
            InfoPanel.Visibility = settings.ShowInfo ? Visibility.Visible : Visibility.Collapsed;

            // A picture opened from File Explorer opens in a window instead, where it was left last time.
            if (settings.ViewerFullScreen && m_fromGallery)
            {
                SetFullScreen(true);
            }

            Loaded += (_, _) =>
            {
                Strip.SetItems(m_items, m_index);
                ShowCurrent();
                Focus();
            };
        }

        #endregion

        #region Properties

        /// <summary>The photo showing now, for the gallery to select when the viewer closes.</summary>
        internal PhotoItem? CurrentItem => m_index >= 0 && m_index < m_items.Count ? m_items[m_index] : null;

        /// <summary>Whether the window has been created; before that, PlaceWindow decides its state.</summary>
        private bool HasHandle => new WindowInteropHelper(this).Handle != IntPtr.Zero;

        #endregion

        #region Public Methods

        /// <summary>A viewer for a file opened from outside the gallery; it then steps through the pictures in the file's folder.</summary>
        internal static ViewerWindow ForFile(string path)
        {
            var viewer = new ViewerWindow([PhotoItem.FromFile(new FileInfo(path))], 0, null);
            viewer.LoadFolder(path);
            return viewer;
        }

        #endregion

        #region Protected Methods

        /// <inheritdoc />
        protected override void OnClosed(EventArgs e)
        {
            m_closed = true;
            m_idleTimer.Stop();
            m_slideshowTimer.Stop();
            m_animationTimer.Stop();
            ThumbnailCache.Updated -= OnThumbnailsUpdated;
            base.OnClosed(e);
        }

        #endregion

        #region Private Methods

        #region Setup

        private void WireEvents()
        {
            BackButton.Click += (_, _) => Close();
            PrevButton.Click += (_, _) => Go(m_index - 1);
            NextButton.Click += (_, _) => Go(m_index + 1);
            RotateLeftButton.Click += (_, _) => Rotate(-90);
            RotateRightButton.Click += (_, _) => Rotate(90);
            CopyButton.Click += (_, _) => Copy();
            DeleteButton.Click += (_, _) => DeleteCurrent();
            MoreButton.Click += (_, _) => ShowMoreMenu();

            StripToggle.Click += (_, _) => SetFilmstrip(StripToggle.IsChecked == true);
            SlideshowToggle.Click += (_, _) =>
            {
                if (SlideshowToggle.IsChecked == true)
                {
                    StartSlideshow();
                }
                else
                {
                    StopSlideshow();
                }
            };
            InfoToggle.Click += (_, _) => SetInfo(InfoToggle.IsChecked == true);
            CloseInfoButton.Click += (_, _) => SetInfo(false);
            InfoShowButton.Click += (_, _) => FileActions.ShowInExplorer(m_items[m_index].FilePath);

            FitButton.Click += (_, _) =>
            {
                if (View.IsFit)
                {
                    View.ZoomTo(1);
                }
                else
                {
                    View.FitToWindow();
                }
            };
            ZoomMenuButton.Click += (_, _) => ShowZoomMenu();
            ZoomOutButton.Click += (_, _) => View.ZoomBy(1 / BUTTON_ZOOM_STEP);
            ZoomInButton.Click += (_, _) => View.ZoomBy(BUTTON_ZOOM_STEP);
            ZoomSlider.ValueChanged += (_, _) =>
            {
                if (!m_updatingZoomUi)
                {
                    View.ZoomTo(FromSlider(ZoomSlider.Value), null, animate: false);
                }
            };
            FullScreenButton.Click += (_, _) => SetFullScreen(!m_fullScreen);

            View.ZoomChanged += (_, _) => UpdateZoomUi();
            Strip.ItemClicked += (_, index) => Go(index);
            Stage.PreviewMouseWheel += OnStageWheel;
            Stage.MouseLeftButtonDown += (_, _) =>
            {
                Focus();
                if (m_slideshow)
                {
                    StopSlideshow();
                }
            };

            PreviewKeyDown += OnPreviewKeyDown;
            PreviewMouseMove += OnPreviewMouseMove;
            PreviewMouseDown += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.XButton1)
                {
                    Go(m_index - 1);
                    e.Handled = true;
                }
                else if (e.ChangedButton == MouseButton.XButton2)
                {
                    Go(m_index + 1);
                    e.Handled = true;
                }
            };
            MouseLeave += (_, _) => m_lastMouse = new Point(double.NaN, double.NaN);
            Closing += (_, _) => SaveSettings();
            ThumbnailCache.Updated += OnThumbnailsUpdated;
        }

        /// <summary>
        /// From the gallery, the viewer opens exactly over it, on the same monitor, so leaving full screen lands where the
        /// user already was. On its own it opens as a normal window, never maximized or full screen, with the size and
        /// place that window had last time.
        /// <para>
        /// The window is placed in screen pixels once it has a handle, and only then maximized or made full screen, so it
        /// fills the monitor it belongs on (see <see cref="WindowPlacement"/> for why WPF's own units can't do this).
        /// </para>
        /// </summary>
        private void PlaceWindow(Window? gallery)
        {
            var bounds = gallery != null ? WindowPlacement.Get(gallery) : Settings.Current.Viewer;
            if (gallery != null)
            {
                ShowInTaskbar = false;
            }

            m_restoreState = gallery != null && bounds is { Maximized: true } ? WindowState.Maximized : WindowState.Normal;
            WindowStartupLocation = bounds is { IsUsable: true } ? WindowStartupLocation.Manual : WindowStartupLocation.CenterScreen;

            SourceInitialized += (_, _) =>
            {
                if (bounds is { IsUsable: true })
                {
                    WindowPlacement.Apply(this, bounds);
                }
                if (m_fullScreen || m_restoreState == WindowState.Maximized)
                {
                    WindowState = WindowState.Maximized;
                }
            };
        }

        /// <summary>Fills in the rest of the folder's pictures once the first one is on screen.</summary>
        private async void LoadFolder(string path)
        {
            string? folder = Path.GetDirectoryName(path);
            if (folder == null)
            {
                return;
            }

            var siblings = await Task.Run(() =>
            {
                try
                {
                    return new DirectoryInfo(folder).EnumerateFiles()
                        .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && ImageFormats.IsSupported(f.Name))
                        .Select(PhotoItem.FromFile)
                        .OrderBy(p => p.Name, NaturalComparer.Instance)
                        .ToList();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    return null;
                }
            });

            if (siblings == null || m_closed || m_items.Count == 0)
            {
                return;
            }

            var current = m_items[m_index];
            int index = siblings.FindIndex(p => p.FilePath.Equals(current.FilePath, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                // An extension Pix doesn't list (opened with "Open with"): keep it, at the start.
                siblings.Insert(0, current);
                index = 0;
            }

            m_items.Clear();
            m_items.AddRange(siblings);
            m_index = index;
            Strip.SetItems(m_items, m_index);
            UpdateChrome();
            Prefetch();
        }

        #endregion

        #region Showing Photos

        private void Go(int index)
        {
            if (m_items.Count == 0)
            {
                return;
            }

            index = Math.Clamp(index, 0, m_items.Count - 1);
            if (index == m_index)
            {
                return;
            }

            m_index = index;
            if (m_slideshow)
            {
                m_slideshowTimer.Stop();
                m_slideshowTimer.Start();
            }
            ShowCurrent();
        }

        private async void ShowCurrent()
        {
            if (m_items.Count == 0)
            {
                Close();
                return;
            }

            int version = ++m_showVersion;
            var item = m_items[m_index];

            StopPlayback();
            m_loaded = null;
            MessageText.Visibility = Visibility.Collapsed;
            UpdateChrome();
            Strip.SetCurrent(m_index);
            if (InfoPanel.Visibility == Visibility.Visible)
            {
                ShowDetails(item);
            }

            var task = Load(item);
            if (!task.IsCompleted)
            {
                ShowPlaceholder(item);
            }

            LoadedImage image;
            try
            {
                image = await task;
            }
            catch (Exception e)
            {
                // The loader turns every expected failure into a message; anything else still mustn't close the viewer.
                image = new LoadedImage { Error = "Pix couldn't open this picture. " + e.Message };
            }

            if (version != m_showVersion || m_closed)
            {
                return;
            }

            m_loaded = image;
            if (image.Error != null)
            {
                View.SetImage(null, 0, 0, 0, keepView: false);
                MessageText.Text = image.Error;
                MessageText.Visibility = Visibility.Visible;
            }
            else
            {
                bool keepView = m_placeholder && View.HasImage && image.PixelWidth == item.Width && image.PixelHeight == item.Height;
                View.SetImage(image.Bitmap, image.PixelWidth, image.PixelHeight, RotationOf(item), keepView);
                if (image.Frames != null)
                {
                    StartPlayback(image.Frames);
                }
            }

            m_placeholder = false;
            UpdateChrome();
            UpdateZoomUi();
            Prefetch();
        }

        /// <summary>Shows the thumbnail, stretched to the picture's size, until the full picture is decoded.</summary>
        private void ShowPlaceholder(PhotoItem item)
        {
            m_placeholder = true;
            var thumb = ThumbnailCache.Peek(item);
            if (thumb == null)
            {
                View.SetImage(null, 0, 0, 0, keepView: false);
                ThumbnailCache.Request(item, 512);
                return;
            }

            // Without the real size, the thumbnail's own proportions are the best guess; "fit" fills the view with it.
            int width = item.Width > 0 ? item.Width : thumb.PixelWidth;
            int height = item.Height > 0 ? item.Height : thumb.PixelHeight;
            View.SetImage(thumb, width, height, RotationOf(item), keepView: false);
        }

        private void OnThumbnailsUpdated(object? sender, EventArgs e)
        {
            if (m_placeholder && !View.HasImage && m_index < m_items.Count && ThumbnailCache.Peek(m_items[m_index]) != null)
            {
                ShowPlaceholder(m_items[m_index]);
            }
        }

        private Task<LoadedImage> Load(PhotoItem item)
        {
            if (!m_loads.TryGetValue(item.CacheKey, out var task))
            {
                string path = item.FilePath;
                task = Task.Run(() => ImageLoader.Load(path));
                m_loads[item.CacheKey] = task;
            }

            return task;
        }

        /// <summary>Decodes the neighbours so stepping through is instant, and lets go of anything further away.</summary>
        private void Prefetch()
        {
            var keep = new HashSet<string>();
            for (int i = Math.Max(0, m_index - 1); i <= Math.Min(m_items.Count - 1, m_index + 1); i++)
            {
                keep.Add(m_items[i].CacheKey);
            }

            foreach (string key in m_loads.Keys.Where(k => !keep.Contains(k)).ToList())
            {
                m_loads.Remove(key);
            }

            if (m_index + 1 < m_items.Count)
            {
                Load(m_items[m_index + 1]);
            }
            if (m_index > 0)
            {
                Load(m_items[m_index - 1]);
            }
        }

        private int RotationOf(PhotoItem item)
        {
            return m_rotations.TryGetValue(item.FilePath, out int rotation) ? rotation : 0;
        }

        private void Rotate(int degrees)
        {
            if (m_items.Count == 0 || !View.HasImage)
            {
                return;
            }

            var item = m_items[m_index];
            m_rotations[item.FilePath] = ((RotationOf(item) + degrees) % 360 + 360) % 360;
            View.Rotate(degrees);
        }

        private void StartPlayback(IReadOnlyList<AnimationFrame> frames)
        {
            m_frames = frames;
            m_frame = 0;
            m_animationTimer.Interval = frames[0].Delay;
            m_animationTimer.Start();
        }

        private void StopPlayback()
        {
            m_animationTimer.Stop();
            m_frames = null;
        }

        private void NextFrame()
        {
            if (m_frames == null)
            {
                m_animationTimer.Stop();
                return;
            }

            m_frame = (m_frame + 1) % m_frames.Count;
            View.SetFrame(m_frames[m_frame].Bitmap);
            m_animationTimer.Interval = m_frames[m_frame].Delay;
        }

        #endregion

        #region Chrome

        /// <summary>Updates the title, the bars and the arrows for the current photo.</summary>
        private void UpdateChrome()
        {
            if (m_items.Count == 0)
            {
                return;
            }

            var item = m_items[m_index];
            Title = item.Name + " - Pix";
            NameText.Text = item.Name;
            PositionText.Text = m_items.Count > 1 ? $"{m_index + 1:N0} of {m_items.Count:N0}" : "";
            FormatText.Text = Path.GetExtension(item.Name).TrimStart('.').ToUpperInvariant();

            int width = m_loaded?.Error == null && m_loaded != null ? m_loaded.PixelWidth : item.Width;
            int height = m_loaded?.Error == null && m_loaded != null ? m_loaded.PixelHeight : item.Height;
            DimensionsText.Text = width > 0 ? $"{width:N0} × {height:N0}" : "";
            DimensionsIcon.Visibility = width > 0 ? Visibility.Visible : Visibility.Collapsed;

            long size = item.Size;
            if (size <= 0)
            {
                try
                {
                    size = new FileInfo(item.FilePath).Length;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { }
            }
            SizeText.Text = FormatSize(size);

            UpdateArrows();
        }

        private void UpdateArrows()
        {
            bool show = !m_chromeHidden;
            SetArrow(PrevButton, show && m_index > 0);
            SetArrow(NextButton, show && m_index < m_items.Count - 1);
        }

        private static void SetArrow(Button button, bool visible)
        {
            button.IsHitTestVisible = visible;
            Fade(button, visible ? 1 : 0);
        }

        private void UpdateZoomUi()
        {
            m_updatingZoomUi = true;
            try
            {
                bool hasImage = View.HasImage && !m_placeholder;
                double min = View.MinZoom;

                ZoomText.Text = hasImage ? Math.Round(View.Zoom * 100).ToString(CultureInfo.CurrentCulture) + "%" : "–";
                ZoomMenuButton.IsEnabled = hasImage;
                ZoomOutButton.IsEnabled = hasImage && View.Zoom > min * 1.001;
                ZoomInButton.IsEnabled = hasImage && View.Zoom < ZoomView.MAX_ZOOM * 0.999;
                ZoomSlider.IsEnabled = hasImage && min < ZoomView.MAX_ZOOM;
                ZoomSlider.Value = hasImage ? ToSlider(View.Zoom) : 0;

                // In fit view the button offers 100%; zoomed, it offers fit. A picture that fits at exactly 100% is both.
                bool offerActual = View.IsFit;
                FitGlyph.Visibility = offerActual ? Visibility.Collapsed : Visibility.Visible;
                ActualText.Visibility = offerActual ? Visibility.Visible : Visibility.Collapsed;
                FitButton.ToolTip = offerActual ? "Actual size (Ctrl+1)" : "Fit to window (Ctrl+0)";
                FitButton.IsEnabled = hasImage && !(View.IsFit && Math.Abs(View.FitZoom - 1) < 0.001);
            }
            finally
            {
                m_updatingZoomUi = false;
            }
        }

        /// <summary>The slider is logarithmic, from fit at the left to the maximum zoom at the right.</summary>
        private double ToSlider(double zoom)
        {
            double min = Math.Log(View.MinZoom);
            double max = Math.Log(ZoomView.MAX_ZOOM);
            return max > min ? (Math.Log(zoom) - min) / (max - min) * 1000 : 0;
        }

        private double FromSlider(double value)
        {
            double min = Math.Log(View.MinZoom);
            double max = Math.Log(ZoomView.MAX_ZOOM);
            return Math.Exp(min + value / 1000 * (max - min));
        }

        private void ShowZoomMenu()
        {
            var menu = new ContextMenu { PlacementTarget = ZoomMenuButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            var fit = new MenuItem { Header = "Fit to window", InputGestureText = "Ctrl+0", IsChecked = View.IsFit };
            fit.Click += (_, _) => View.FitToWindow();
            menu.Items.Add(fit);
            menu.Items.Add(new Separator());

            foreach (double zoom in m_zoomPresets.Where(z => z >= View.MinZoom - 1e-6))
            {
                var item = new MenuItem
                {
                    Header = (zoom * 100).ToString(CultureInfo.CurrentCulture) + "%",
                    IsChecked = !View.IsFit && Math.Abs(View.Zoom - zoom) < 0.005,
                    InputGestureText = zoom == 1 ? "Ctrl+1" : ""
                };
                item.Click += (_, _) => View.ZoomTo(zoom);
                menu.Items.Add(item);
            }

            menu.IsOpen = true;
        }

        private void ShowMoreMenu()
        {
            var item = m_items.Count > 0 ? m_items[m_index] : null;
            var menu = new ContextMenu { PlacementTarget = MoreButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

            void Add(string header, string glyph, string gesture, Action action, bool enabled = true)
            {
                var menuItem = new MenuItem
                {
                    Header = header,
                    InputGestureText = gesture,
                    IsEnabled = enabled,
                    Icon = new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph") }
                };
                menuItem.Click += (_, _) => action();
                menu.Items.Add(menuItem);
            }

            Add("Show in folder", "\uE838", "Ctrl+E", () => FileActions.ShowInExplorer(item!.FilePath), item != null);
            Add("Open with…", "\uE7AC", "", () => FileActions.OpenWith(item!.FilePath, this), item != null);
            Add("Copy file path", "\uE71B", "Ctrl+Shift+C", CopyPath, item != null);
            menu.Items.Add(new Separator());
            if (!m_fromGallery)
            {
                Add("Open the Pix gallery", "\uE8B9", "", () => new MainWindow().Show());
            }
            Add("Settings", "\uE713", "", () => new SettingsWindow { Owner = this }.ShowDialog());

            menu.IsOpen = true;
        }

        private void SetFilmstrip(bool show)
        {
            StripToggle.IsChecked = show;
            StripBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SetInfo(bool show)
        {
            InfoToggle.IsChecked = show;
            InfoPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && m_items.Count > 0)
            {
                ShowDetails(m_items[m_index]);
            }
        }

        private async void ShowDetails(PhotoItem item)
        {
            int version = ++m_detailsVersion;
            InfoName.Text = item.Name;
            InfoFolder.Text = Path.GetDirectoryName(item.FilePath) ?? "";

            var file = new FileInfo(item.FilePath);
            InfoSize.Text = file.Exists ? $"{FormatSize(file.Length)} ({file.Length:N0} bytes)" : "";
            InfoModified.Text = file.Exists ? FormatDate(file.LastWriteTime) : "";

            var details = await Task.Run(() => PhotoMetadata.ReadDetails(item.FilePath));
            if (version != m_detailsVersion || m_closed)
            {
                return;
            }

            SetRow(InfoTakenRow, InfoTaken, details.Taken is DateTime taken ? FormatDate(taken) : null);
            SetRow(InfoDimensionsRow, InfoDimensions, details.Width > 0
                ? $"{details.Width:N0} × {details.Height:N0} · {details.Width * (double)details.Height / 1_000_000:0.0} megapixels"
                : null);
            SetRow(InfoFormatRow, InfoFormat, details.Format);
            SetRow(InfoCameraRow, InfoCamera, details.Camera);
            SetRow(InfoLensRow, InfoLens, details.Lens);
            SetRow(InfoExposureRow, InfoExposure, details.Exposure);
        }

        private static void SetRow(FrameworkElement row, TextBox value, string? text)
        {
            value.Text = text ?? "";
            row.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ShowToast(string text)
        {
            ToastText.Text = text;
            Fade(Toast, 1);
            m_toastTimer.Stop();
            m_toastTimer.Start();
        }

        private static void Fade(UIElement element, double to)
        {
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(150)));
        }

        #endregion

        #region Full Screen And Idle

        private void SetFullScreen(bool on)
        {
            if (on == m_fullScreen && IsLoaded)
            {
                return;
            }

            m_fullScreen = on;

            if (on)
            {
                if (IsLoaded)
                {
                    m_restoreState = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
                }

                // A maximized window keeps its size when its border goes, so un-maximize first or it won't cover the taskbar.
                // Before the window has a handle, PlaceWindow maximizes it once it is on the right monitor.
                WindowState = WindowState.Normal;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                if (HasHandle)
                {
                    WindowState = WindowState.Maximized;
                }
            }
            else
            {
                WindowState = WindowState.Normal;
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanResize;
                if (HasHandle)
                {
                    WindowState = m_restoreState;
                }
            }

            // In full screen the photo fills the whole screen and the bars float over it.
            Grid.SetRow(Stage, on ? 0 : 1);
            Grid.SetRowSpan(Stage, on ? 4 : 1);
            var bar = (Brush)FindResource(on ? "ViewerOverlayBarBrush" : "ViewerBarBrush");
            TopBar.Background = bar;
            BottomBar.Background = bar;
            StripBar.Background = bar;
            FullScreenButton.Content = on ? "\uE73F" : "\uE740";
            FullScreenButton.ToolTip = on ? "Leave full screen (F11)" : "Full screen (F11)";

            ShowChrome();
        }

        private void OnPreviewMouseMove(object sender, MouseEventArgs e)
        {
            // Windows sends a move when nothing moved (after a key press, or when the window appears); ignore those.
            var point = e.GetPosition(this);
            if (point == m_lastMouse)
            {
                return;
            }

            m_lastMouse = point;
            ShowChrome();
        }

        private void ShowChrome()
        {
            if (m_chromeHidden)
            {
                m_chromeHidden = false;
                Cursor = null;
                foreach (var bar in new UIElement[] { TopBar, BottomBar, StripBar })
                {
                    bar.IsHitTestVisible = true;
                    Fade(bar, 1);
                }
            }

            UpdateArrows();
            m_idleTimer.Stop();
            m_idleTimer.Start();
        }

        /// <summary>After a few still seconds, hides the arrows; in full screen also the bars and the pointer.</summary>
        private void OnIdle()
        {
            m_idleTimer.Stop();

            bool overControls = TopBar.IsMouseOver || BottomBar.IsMouseOver || StripBar.IsMouseOver || InfoPanel.IsMouseOver ||
                                PrevButton.IsMouseOver || NextButton.IsMouseOver;
            if (overControls)
            {
                m_idleTimer.Start();
                return;
            }

            if (m_fullScreen)
            {
                m_chromeHidden = true;
                Cursor = Cursors.None;
                foreach (var bar in new UIElement[] { TopBar, BottomBar, StripBar })
                {
                    bar.IsHitTestVisible = false;
                    Fade(bar, 0);
                }
            }

            SetArrow(PrevButton, false);
            SetArrow(NextButton, false);
        }

        private void StartSlideshow()
        {
            if (m_items.Count < 2)
            {
                SlideshowToggle.IsChecked = false;
                return;
            }

            m_slideshow = true;
            m_slideshowWasFullScreen = m_fullScreen;
            m_slideshowHadInfo = InfoToggle.IsChecked == true;
            SlideshowToggle.IsChecked = true;
            SetInfo(false);
            SetFullScreen(true);
            View.FitToWindow(animate: false);
            m_slideshowTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(Settings.Current.SlideshowSeconds, 1, 600));
            m_slideshowTimer.Start();
            ShowToast("Slideshow: press Esc to stop");
            OnIdle();
        }

        private void StopSlideshow()
        {
            if (!m_slideshow)
            {
                return;
            }

            m_slideshow = false;
            m_slideshowTimer.Stop();
            SlideshowToggle.IsChecked = false;
            if (!m_slideshowWasFullScreen)
            {
                SetFullScreen(false);
            }
            if (m_slideshowHadInfo)
            {
                SetInfo(true);
            }
            ShowChrome();
        }

        #endregion

        #region Input

        private void OnStageWheel(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true;

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Settings.Current.WheelZooms)
            {
                // A mouse wheel clicks in steps of 120 and gets a short animation; a touchpad sends many small steps.
                View.ZoomBy(Math.Pow(WHEEL_ZOOM_STEP, e.Delta / 120.0), e.GetPosition(View), animate: Math.Abs(e.Delta) >= 120);
                return;
            }

            m_wheel += e.Delta;
            if (m_wheel >= 120)
            {
                m_wheel = 0;
                Go(m_index - 1);
            }
            else if (m_wheel <= -120)
            {
                m_wheel = 0;
                Go(m_index + 1);
            }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var modifiers = Keyboard.Modifiers;
            bool ctrl = modifiers.HasFlag(ModifierKeys.Control);
            bool shift = modifiers.HasFlag(ModifierKeys.Shift);
            bool alt = modifiers.HasFlag(ModifierKeys.Alt);

            // Let a text box in the info panel have its own keys (selecting and copying text).
            if (Keyboard.FocusedElement is TextBox && key is not (Key.Escape or Key.F11 or Key.F5))
            {
                return;
            }

            if (m_slideshow && key is not (Key.Left or Key.Right or Key.PageUp or Key.PageDown))
            {
                StopSlideshow();
                if (key is Key.Escape or Key.Space or Key.F5)
                {
                    e.Handled = true;
                    return;
                }
            }

            bool handled = true;
            switch (key)
            {
                case Key.Escape or Key.Back:
                    Close();
                    break;
                case Key.Left when View.CanPan && !ctrl:
                    View.PanBy(PAN_STEP, 0);
                    break;
                case Key.Right when View.CanPan && !ctrl:
                    View.PanBy(-PAN_STEP, 0);
                    break;
                case Key.Up when View.CanPan:
                    View.PanBy(0, PAN_STEP);
                    break;
                case Key.Down when View.CanPan:
                    View.PanBy(0, -PAN_STEP);
                    break;
                case Key.Left or Key.PageUp:
                    Go(m_index - 1);
                    break;
                case Key.Right or Key.PageDown:
                    Go(m_index + 1);
                    break;
                case Key.Home:
                    Go(0);
                    break;
                case Key.End:
                    Go(m_items.Count - 1);
                    break;
                case Key.F11:
                case Key.F when modifiers == ModifierKeys.None:
                    SetFullScreen(!m_fullScreen);
                    break;
                case Key.F5:
                    StartSlideshow();
                    break;
                case Key.T when modifiers == ModifierKeys.None:
                    SetFilmstrip(StripToggle.IsChecked != true);
                    break;
                case Key.I when modifiers == ModifierKeys.None:
                case Key.Enter when alt:
                    SetInfo(InfoToggle.IsChecked != true);
                    break;
                case Key.OemPlus or Key.Add:
                    View.ZoomBy(BUTTON_ZOOM_STEP);
                    break;
                case Key.OemMinus or Key.Subtract:
                    View.ZoomBy(1 / BUTTON_ZOOM_STEP);
                    break;
                case Key.D0 or Key.NumPad0:
                    View.FitToWindow();
                    break;
                case Key.D1 or Key.NumPad1:
                    View.ZoomTo(1);
                    break;
                case Key.R when ctrl || modifiers == ModifierKeys.None:
                    Rotate(90);
                    break;
                case Key.R when shift:
                case Key.L when ctrl:
                    Rotate(-90);
                    break;
                case Key.Delete:
                    DeleteCurrent();
                    break;
                case Key.C when ctrl && shift:
                    CopyPath();
                    break;
                case Key.C when ctrl:
                    Copy();
                    break;
                case Key.E when ctrl:
                    if (m_items.Count > 0)
                    {
                        FileActions.ShowInExplorer(m_items[m_index].FilePath);
                    }
                    break;
                default:
                    handled = false;
                    break;
            }

            e.Handled = handled;
        }

        #endregion

        #region File Actions

        private void Copy()
        {
            if (m_items.Count == 0)
            {
                return;
            }

            var bitmap = m_loaded?.Error == null ? m_loaded?.Bitmap : null;
            ShowToast(FileActions.Copy(m_items[m_index].FilePath, bitmap) ? "Copied" : "Couldn't copy: the clipboard is busy");
        }

        private void CopyPath()
        {
            if (m_items.Count > 0)
            {
                ShowToast(FileActions.CopyText(m_items[m_index].FilePath) ? "Path copied" : "Couldn't copy: the clipboard is busy");
            }
        }

        private void DeleteCurrent()
        {
            if (m_items.Count == 0)
            {
                return;
            }

            var item = m_items[m_index];
            if (Settings.Current.ConfirmDelete &&
                MessageBox.Show(this, $"Move \"{item.Name}\" to the Recycle Bin?", "Pix", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            if (!FileActions.MoveToRecycleBin(item.FilePath, this))
            {
                MessageBox.Show(this, $"Pix couldn't move \"{item.Name}\" to the Recycle Bin.", "Pix", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            m_loads.Remove(item.CacheKey);
            m_items.RemoveAt(m_index);
            PhotoDeleted?.Invoke(this, item);

            if (m_items.Count == 0)
            {
                Close();
                return;
            }

            m_index = Math.Min(m_index, m_items.Count - 1);
            Strip.SetItems(m_items, m_index);
            ShowCurrent();
        }

        #endregion

        #region Formatting And Settings

        internal static string FormatSize(long bytes)
        {
            if (bytes <= 0)
            {
                return "";
            }
            if (bytes >= 1L << 30)
            {
                return (bytes / (double)(1L << 30)).ToString("0.##", CultureInfo.CurrentCulture) + " GB";
            }
            if (bytes >= 1L << 20)
            {
                return (bytes / (double)(1L << 20)).ToString("0.#", CultureInfo.CurrentCulture) + " MB";
            }
            if (bytes >= 1L << 10)
            {
                return (bytes / (double)(1L << 10)).ToString("0.#", CultureInfo.CurrentCulture) + " KB";
            }
            return bytes.ToString(CultureInfo.CurrentCulture) + " bytes";
        }

        private static string FormatDate(DateTime date)
        {
            return date.ToString("D", CultureInfo.CurrentCulture) + "  " + date.ToString("t", CultureInfo.CurrentCulture);
        }

        private void SaveSettings()
        {
            bool filmstrip = StripToggle.IsChecked == true;
            bool info = m_slideshow ? m_slideshowHadInfo : InfoToggle.IsChecked == true;
            // A viewer opened from the gallery always opens over the gallery, so only a standalone viewer remembers its place.
            // The bounds are the normal window's size and place even when maximized or full screen, and that is all it
            // reopens with.
            var bounds = m_fromGallery ? null : WindowPlacement.Get(this);

            Settings.Change(s =>
            {
                s.ShowFilmstrip = filmstrip;
                s.ShowInfo = info;
                if (bounds is { IsUsable: true })
                {
                    s.Viewer = bounds with { Maximized = false };
                }
            });
        }

        #endregion

        #endregion

    }

}
