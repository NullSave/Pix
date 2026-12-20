using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace NullSave.Pix
{

    /// <summary>
    /// The gallery: All photos (every photo in every added folder, newest first, by month) and each added folder, which
    /// can be browsed into subfolder by subfolder. Clicking a photo opens it in the <see cref="ViewerWindow"/>.
    /// </summary>
    public partial class MainWindow : Window
    {

        #region Nested Types

        /// <summary>A row of the navigation list: All photos, the "Folders" heading, or an added folder.</summary>
        private sealed class NavItem
        {
            public string Glyph { get; init; } = "";
            public string Text { get; init; } = "";
            public string? Path { get; init; }
            public bool IsHeader { get; init; }
            public string? ToolTip { get; init; }
        }

        #endregion

        #region Fields

        private readonly PhotoLibrary m_library = new();
        private readonly DispatcherTimer m_searchTimer;
        private List<PhotoItem> m_viewPhotos = [];
        private int m_viewFolders;
        private string? m_root;
        private string? m_folder;
        private bool m_ready;
        private bool m_navigating;
        private NavItem? m_navContext;

        #endregion

        #region Constructors

        /// <summary>Builds the gallery and restores the last session's window, view, order and thumbnail size.</summary>
        public MainWindow()
        {
            InitializeComponent();
            RestorePlacement();

            var settings = Settings.Current;
            SortCombo.ItemsSource = new[] { "Newest first", "Oldest first", "Name" };
            SortCombo.SelectedIndex = (int)settings.Sort;
            Photos.RowHeight = settings.RowHeight;
            SizeSlider.Value = RowHeightToSlider(Photos.RowHeight);
            RestoreView(settings);
            BuildNav();

            m_searchTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
            m_searchTimer.Tick += (_, _) =>
            {
                m_searchTimer.Stop();
                RefreshView(keepPosition: false);
            };

            WireEvents();

            m_ready = true;
            RefreshView(keepPosition: false);
        }

        #endregion

        #region Private Methods

        #region Setup

        private void WireEvents()
        {
            m_library.Changed += (_, _) => RefreshView(keepPosition: true);
            m_library.StatusChanged += (_, _) =>
            {
                UpdateSubtitle();
                UpdateEmptyState();
            };

            NavList.SelectionChanged += (_, _) => OnNavSelected();
            NavList.PreviewMouseRightButtonDown += (_, e) => m_navContext = (e.OriginalSource as DependencyObject).FindAncestor<ListBoxItem>()?.DataContext as NavItem;
            NavMenu.Opened += (_, _) => BuildNavMenu();
            AddFolderButton.Click += (_, _) => AddFolder();
            EmptyAddButton.Click += (_, _) => AddFolder();
            SettingsButton.Click += (_, _) => new SettingsWindow { Owner = this }.ShowDialog();

            SearchBox.TextChanged += (_, _) =>
            {
                SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                m_searchTimer.Stop();
                m_searchTimer.Start();
            };
            SearchBox.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
                {
                    SearchBox.Clear();
                    e.Handled = true;
                }
                else if (e.Key is Key.Enter or Key.Down)
                {
                    m_searchTimer.Stop();
                    RefreshView(keepPosition: false);
                    Photos.Focus();
                    e.Handled = true;
                }
            };

            SortCombo.SelectionChanged += (_, _) =>
            {
                if (!m_ready || SortCombo.SelectedIndex < 0)
                {
                    return;
                }

                var sort = (PhotoSort)SortCombo.SelectedIndex;
                Settings.Change(s => s.Sort = sort);
                RefreshView(keepPosition: false);
            };
            SizeSlider.ValueChanged += (_, _) => Photos.RowHeight = SliderToRowHeight(SizeSlider.Value);

            Photos.EntryActivated += (_, entry) => Open(entry);
            Photos.ZoomRequested += (_, notches) => SizeSlider.Value = Math.Clamp(SizeSlider.Value + notches * 0.08, 0, 1);
            PhotoMenu.Opened += (_, _) => BuildPhotoMenu();
            Photos.ContextMenuOpening += (_, e) =>
            {
                if (Photos.ContextEntry == null)
                {
                    e.Handled = true;
                }
            };

            PreviewKeyDown += OnPreviewKeyDown;
            PreviewMouseDown += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.XButton1 && GoUp())
                {
                    e.Handled = true;
                }
            };
            DragOver += OnDragOver;
            Drop += OnDrop;

            Loaded += (_, _) =>
            {
                m_library.Start(Settings.Current.Folders);
                Photos.Focus();
            };
            Closing += (_, _) => SaveSettings();
            Closed += (_, _) => m_library.Dispose();
        }

        /// <summary>
        /// Puts the window back where it was, on the same monitor. That happens in screen pixels once the window has a
        /// handle; it is maximized only after that, so it maximizes on the right monitor.
        /// </summary>
        private void RestorePlacement()
        {
            if (Settings.Current.Gallery is not { IsUsable: true } saved)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                return;
            }

            WindowStartupLocation = WindowStartupLocation.Manual;
            SourceInitialized += (_, _) =>
            {
                WindowPlacement.Apply(this, saved);
                if (saved.Maximized)
                {
                    WindowState = WindowState.Maximized;
                }
            };
        }

        /// <summary>Goes back to the folder that was open last time, if it's still one of the gallery's folders.</summary>
        private void RestoreView(Settings settings)
        {
            if (settings.LastView is not string last || !Directory.Exists(last))
            {
                return;
            }

            m_root = settings.Folders
                .Where(f => f.Equals(last, StringComparison.OrdinalIgnoreCase) || IsUnder(last, f))
                .OrderByDescending(f => f.Length)
                .FirstOrDefault();
            m_folder = m_root == null ? null : last;
        }

        private void SaveSettings()
        {
            var bounds = WindowPlacement.Get(this);
            double rowHeight = Photos.RowHeight;
            string? view = m_folder;

            Settings.Change(s =>
            {
                if (bounds is { IsUsable: true })
                {
                    s.Gallery = bounds;
                }
                s.RowHeight = rowHeight;
                s.LastView = view;
            });
        }

        #endregion

        #region Navigation

        private void BuildNav()
        {
            m_navigating = true;
            try
            {
                var folders = Settings.Current.Folders;
                var items = new List<NavItem> { new() { Glyph = "\uE8B9", Text = "All photos" } };

                if (folders.Count > 0)
                {
                    items.Add(new NavItem { Text = "Folders", IsHeader = true });

                    // Two folders with the same name are told apart by where they are.
                    var names = folders.Select(DisplayName).ToList();
                    for (int i = 0; i < folders.Count; i++)
                    {
                        bool duplicate = names.Count(n => n.Equals(names[i], StringComparison.CurrentCultureIgnoreCase)) > 1;
                        string text = duplicate ? $"{names[i]} ({Path.GetDirectoryName(folders[i])})" : names[i];
                        items.Add(new NavItem { Glyph = "\uE8B7", Text = text, Path = folders[i], ToolTip = folders[i] });
                    }
                }

                NavList.ItemsSource = items;
                NavList.SelectedItem = items.FirstOrDefault(i => !i.IsHeader && string.Equals(i.Path, m_root, StringComparison.OrdinalIgnoreCase)) ?? items[0];
            }
            finally
            {
                m_navigating = false;
            }
        }

        private void OnNavSelected()
        {
            if (m_navigating || NavList.SelectedItem is not NavItem item)
            {
                return;
            }

            m_root = item.Path;
            m_folder = item.Path;
            RefreshView(keepPosition: false);
        }

        private void Open(GridEntry entry)
        {
            if (entry.FolderPath != null)
            {
                m_folder = entry.FolderPath;
                SearchBox.Clear();
                RefreshView(keepPosition: false);
            }
            else if (entry.Photo != null)
            {
                OpenViewer(entry.Photo);
            }
        }

        /// <summary>Goes up one folder when inside a folder below an added one; returns false if already at the top.</summary>
        private bool GoUp()
        {
            if (m_folder == null || m_root == null || m_folder.Equals(m_root, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string from = m_folder;
            m_folder = Path.GetDirectoryName(m_folder) ?? m_root;
            RefreshView(keepPosition: false);
            Photos.Reveal(from);
            return true;
        }

        private void OpenViewer(PhotoItem photo)
        {
            int index = m_viewPhotos.IndexOf(photo);
            if (index < 0)
            {
                return;
            }

            var viewer = new ViewerWindow(m_viewPhotos, index, this) { Owner = this };
            viewer.PhotoDeleted += (_, item) => m_library.Remove(item.FilePath);
            viewer.Closed += (_, _) =>
            {
                Activate();
                if (viewer.CurrentItem != null)
                {
                    Photos.Reveal(viewer.CurrentItem.FilePath);
                }
                Photos.Focus();
            };
            viewer.Show();
        }

        #endregion

        #region View

        /// <summary>Rebuilds the tiles for the current place, search and order.</summary>
        private void RefreshView(bool keepPosition)
        {
            if (!m_ready)
            {
                return;
            }

            var sort = Settings.Current.Sort;
            string search = SearchBox.Text.Trim();
            IEnumerable<PhotoItem> scope = m_library.Items;
            if (m_folder != null)
            {
                scope = scope.Where(p => IsUnder(p.FilePath, m_folder));
            }

            var sections = new List<GridSection>();
            m_viewFolders = 0;

            if (search.Length > 0)
            {
                m_viewPhotos = Sorted(scope.Where(p => p.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)), sort);
                sections.AddRange(ByMonth(m_viewPhotos, sort));
            }
            else if (m_folder == null)
            {
                m_viewPhotos = Sorted(scope, sort);
                sections.AddRange(ByMonth(m_viewPhotos, sort));
            }
            else
            {
                var (folders, photos) = Split(scope, m_folder);
                m_viewPhotos = Sorted(photos, sort);
                m_viewFolders = folders.Count;

                bool both = folders.Count > 0 && m_viewPhotos.Count > 0;
                if (folders.Count > 0)
                {
                    sections.Add(new GridSection(both ? "Folders" : null, null, folders));
                }
                if (m_viewPhotos.Count > 0)
                {
                    sections.Add(new GridSection(both ? "Photos" : null, null, m_viewPhotos.Select(GridEntry.ForPhoto).ToList()));
                }
            }

            Photos.SetContent(sections, keepPosition);
            UpdateHeader();
            UpdateSubtitle();
            UpdateEmptyState();
        }

        private static List<PhotoItem> Sorted(IEnumerable<PhotoItem> photos, PhotoSort sort)
        {
            return sort switch
            {
                PhotoSort.OldestFirst => photos.OrderBy(p => p.Date).ThenBy(p => p.Name, NaturalComparer.Instance).ToList(),
                PhotoSort.Name => photos.OrderBy(p => p.Name, NaturalComparer.Instance).ThenBy(p => p.FilePath, StringComparer.OrdinalIgnoreCase).ToList(),
                _ => photos.OrderByDescending(p => p.Date).ThenBy(p => p.Name, NaturalComparer.Instance).ToList()
            };
        }

        /// <summary>Splits sorted photos into a section per month ("December 2026"); sorted by name, one section without a heading.</summary>
        private static IEnumerable<GridSection> ByMonth(List<PhotoItem> photos, PhotoSort sort)
        {
            if (sort == PhotoSort.Name)
            {
                yield return new GridSection(null, null, photos.Select(GridEntry.ForPhoto).ToList());
                yield break;
            }

            int start = 0;
            for (int i = 1; i <= photos.Count; i++)
            {
                if (i < photos.Count && photos[i].Date.Year == photos[start].Date.Year && photos[i].Date.Month == photos[start].Date.Month)
                {
                    continue;
                }

                int count = i - start;
                string title = photos[start].Date.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
                yield return new GridSection(title, count == 1 ? "1 photo" : $"{count:N0} photos", photos.GetRange(start, count).Select(GridEntry.ForPhoto).ToList());
                start = i;
            }
        }

        /// <summary>
        /// Separates the photos directly in <paramref name="folder"/> from those in its subfolders, which become folder
        /// tiles showing their newest photo.
        /// </summary>
        private static (List<GridEntry> Folders, List<PhotoItem> Photos) Split(IEnumerable<PhotoItem> scope, string folder)
        {
            string prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
            var subfolders = new Dictionary<string, (int Count, PhotoItem Cover)>(StringComparer.OrdinalIgnoreCase);
            var photos = new List<PhotoItem>();

            foreach (var photo in scope)
            {
                string rest = photo.FilePath[prefix.Length..];
                int slash = rest.IndexOf(Path.DirectorySeparatorChar);
                if (slash < 0)
                {
                    photos.Add(photo);
                    continue;
                }

                string name = rest[..slash];
                if (subfolders.TryGetValue(name, out var sub))
                {
                    subfolders[name] = (sub.Count + 1, photo.Date > sub.Cover.Date ? photo : sub.Cover);
                }
                else
                {
                    subfolders[name] = (1, photo);
                }
            }

            var folders = subfolders
                .OrderBy(s => s.Key, NaturalComparer.Instance)
                .Select(s => GridEntry.ForFolder(prefix + s.Key, s.Key, s.Value.Cover, s.Value.Count))
                .ToList();
            return (folders, photos);
        }

        private void UpdateHeader()
        {
            TitleText.Text = m_folder == null ? "All photos" : m_folder.Equals(m_root, StringComparison.OrdinalIgnoreCase) ? DisplayName(m_folder) : Path.GetFileName(m_folder);

            // Below an added folder, show the way back up: Pictures › 2024 › (title)
            Crumbs.Children.Clear();
            if (m_folder == null || m_root == null || m_folder.Equals(m_root, StringComparison.OrdinalIgnoreCase))
            {
                Crumbs.Visibility = Visibility.Collapsed;
                return;
            }

            var chain = new List<string>();
            for (string? folder = Path.GetDirectoryName(m_folder); folder != null && (IsUnder(folder, m_root) || folder.Equals(m_root, StringComparison.OrdinalIgnoreCase)); folder = Path.GetDirectoryName(folder))
            {
                chain.Insert(0, folder);
            }

            foreach (string folder in chain)
            {
                var crumb = new Button
                {
                    Content = folder.Equals(m_root, StringComparison.OrdinalIgnoreCase) ? DisplayName(folder) : Path.GetFileName(folder),
                    Style = (Style)FindResource("BarTextButton"),
                    Focusable = true,
                    Foreground = (Brush)FindResource("DimTextBrush"),
                    Height = 28,
                    Margin = new Thickness(0)
                };
                string target = folder;
                crumb.Click += (_, _) =>
                {
                    string from = m_folder!;
                    m_folder = target;
                    RefreshView(keepPosition: false);
                    Photos.Reveal(from[..(from.IndexOf(Path.DirectorySeparatorChar, target.Length + 1) is int end and > 0 ? end : from.Length)]);
                };
                Crumbs.Children.Add(crumb);
                Crumbs.Children.Add(new TextBlock { Text = "\uE76C", Style = (Style)FindResource("Glyph"), FontSize = 10, Foreground = (Brush)FindResource("DimTextBrush"), Margin = new Thickness(2, 1, 2, 0) });
            }

            Crumbs.Visibility = Visibility.Visible;
        }

        private void UpdateSubtitle()
        {
            var parts = new List<string>();
            if (m_viewPhotos.Count > 0 || m_viewFolders == 0)
            {
                parts.Add(m_viewPhotos.Count == 1 ? "1 photo" : $"{m_viewPhotos.Count:N0} photos");
            }
            if (m_viewFolders > 0)
            {
                parts.Add(m_viewFolders == 1 ? "1 folder" : $"{m_viewFolders:N0} folders");
            }
            if (m_library.Status is string status)
            {
                parts.Add(status + "…");
            }

            SubtitleText.Text = string.Join("  ·  ", parts);
        }

        private void UpdateEmptyState()
        {
            bool empty = Photos.Entries.Count == 0;
            string search = SearchBox.Text.Trim();
            EmptyPanel.Visibility = empty && m_library.IsLoaded ? Visibility.Visible : Visibility.Collapsed;
            EmptyAddButton.Visibility = Visibility.Collapsed;
            EmptyGlyph.Text = "\uE8B9";

            if (Settings.Current.Folders.Count == 0)
            {
                EmptyTitle.Text = "Add the folders where your photos are";
                EmptyText.Text = "Pix shows the pictures in the folders you add, subfolders included. Nothing is copied or moved. You can also drop a folder onto this window.";
                EmptyAddButton.Visibility = Visibility.Visible;
            }
            else if (search.Length > 0)
            {
                EmptyGlyph.Text = "\uE721";
                EmptyTitle.Text = $"No photos named \u201C{search}\u201D";
                EmptyText.Text = m_folder == null ? "" : "Only this folder and its subfolders were searched.";
            }
            else if (m_library.IsScanning)
            {
                EmptyTitle.Text = "Looking for photos…";
                EmptyText.Text = "";
            }
            else
            {
                EmptyTitle.Text = m_folder == null ? "No photos yet" : "No photos here";
                EmptyText.Text = m_folder != null && !Directory.Exists(m_folder) ? "This folder isn't available. If it's on a removable drive or a network share, connect it and press F5." : "";
            }
        }

        #endregion

        #region Folders

        private void AddFolder()
        {
            var dialog = new OpenFolderDialog { Title = "Add folders to Pix", Multiselect = true };
            if (dialog.ShowDialog(this) == true)
            {
                AddFolders(dialog.FolderNames);
            }
        }

        private void AddFolders(IEnumerable<string> paths)
        {
            var folders = Settings.Current.Folders.ToList();
            string? added = null;

            foreach (string path in paths)
            {
                string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (Directory.Exists(folder) && !folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                {
                    folders.Add(folder);
                    added = folder;
                }
            }

            if (added == null)
            {
                return;
            }

            Settings.Change(s => s.Folders = folders.ToList());
            m_root = added;
            m_folder = added;
            BuildNav();
            m_library.SetRoots(folders);
            RefreshView(keepPosition: false);
        }

        private void RemoveFolder(string folder)
        {
            if (MessageBox.Show(this, $"Stop showing \u201C{DisplayName(folder)}\u201D in Pix?\n\nThe folder and its photos stay where they are.",
                    "Pix", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            var folders = Settings.Current.Folders.Where(f => !f.Equals(folder, StringComparison.OrdinalIgnoreCase)).ToList();
            Settings.Change(s => s.Folders = folders.ToList());

            if (string.Equals(m_root, folder, StringComparison.OrdinalIgnoreCase))
            {
                m_root = null;
                m_folder = null;
            }

            BuildNav();
            m_library.SetRoots(folders);
            RefreshView(keepPosition: false);
        }

        private void BuildNavMenu()
        {
            NavMenu.Items.Clear();
            var item = m_navContext;
            m_navContext = null;

            if (item?.Path is not string folder)
            {
                NavMenu.Items.Add(MenuItem("Add a folder…", "\uE8F4", AddFolder));
                NavMenu.Items.Add(MenuItem("Look for new photos", "\uE72C", m_library.Rescan, "F5"));
                return;
            }

            NavMenu.Items.Add(MenuItem("Open in File Explorer", "\uE838", () => FileActions.OpenFolder(folder)));
            NavMenu.Items.Add(MenuItem("Look for new photos", "\uE72C", m_library.Rescan, "F5"));
            NavMenu.Items.Add(new Separator());
            NavMenu.Items.Add(MenuItem("Remove from Pix", "\uE738", () => RemoveFolder(folder)));
        }

        private void BuildPhotoMenu()
        {
            PhotoMenu.Items.Clear();
            var entry = Photos.ContextEntry;

            if (entry?.FolderPath is string folder)
            {
                PhotoMenu.Items.Add(MenuItem("Open", "\uE8B7", () => Open(entry)));
                PhotoMenu.Items.Add(MenuItem("Open in File Explorer", "\uE838", () => FileActions.OpenFolder(folder)));
            }
            else if (entry?.Photo is PhotoItem photo)
            {
                PhotoMenu.Items.Add(MenuItem("Open", "\uE91B", () => OpenViewer(photo), "Enter"));
                PhotoMenu.Items.Add(MenuItem("Show in folder", "\uE838", () => FileActions.ShowInExplorer(photo.FilePath)));
                PhotoMenu.Items.Add(MenuItem("Open with…", "\uE7AC", () => FileActions.OpenWith(photo.FilePath, this)));
                PhotoMenu.Items.Add(new Separator());
                PhotoMenu.Items.Add(MenuItem("Copy", "\uE8C8", () => FileActions.Copy(photo.FilePath, null), "Ctrl+C"));
                PhotoMenu.Items.Add(MenuItem("Copy file path", "\uE71B", () => FileActions.CopyText(photo.FilePath)));
                PhotoMenu.Items.Add(new Separator());
                PhotoMenu.Items.Add(MenuItem("Move to the Recycle Bin", "\uE74D", () => Delete(photo), "Delete"));
            }
        }

        private MenuItem MenuItem(string header, string glyph, Action action, string gesture = "")
        {
            var item = new MenuItem
            {
                Header = header,
                InputGestureText = gesture,
                Icon = new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph") }
            };
            item.Click += (_, _) => action();
            return item;
        }

        private void Delete(PhotoItem photo)
        {
            if (Settings.Current.ConfirmDelete &&
                MessageBox.Show(this, $"Move \u201C{photo.Name}\u201D to the Recycle Bin?", "Pix", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            if (FileActions.MoveToRecycleBin(photo.FilePath, this))
            {
                m_library.Remove(photo.FilePath);
            }
            else
            {
                MessageBox.Show(this, $"Pix couldn't move \u201C{photo.Name}\u201D to the Recycle Bin.", "Pix", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        #endregion

        #region Input

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var modifiers = Keyboard.Modifiers;
            bool ctrl = modifiers == ModifierKeys.Control;
            bool inText = Keyboard.FocusedElement is TextBox;

            if (ctrl && key == Key.F)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }
            else if (ctrl && key == Key.O)
            {
                AddFolder();
            }
            else if (key == Key.F5)
            {
                m_library.Rescan();
            }
            else if (ctrl && key is Key.OemPlus or Key.Add)
            {
                SizeSlider.Value = Math.Min(1, SizeSlider.Value + 0.08);
            }
            else if (ctrl && key is Key.OemMinus or Key.Subtract)
            {
                SizeSlider.Value = Math.Max(0, SizeSlider.Value - 0.08);
            }
            else if ((key == Key.Back && !inText) || (key == Key.Left && modifiers == ModifierKeys.Alt) || key == Key.BrowserBack)
            {
                if (!GoUp())
                {
                    return;
                }
            }
            else if (key == Key.Delete && !inText && Photos.IsKeyboardFocusWithin && Photos.SelectedEntry?.Photo is PhotoItem photo)
            {
                Delete(photo);
            }
            else if (ctrl && key == Key.C && !inText && Photos.SelectedEntry?.Photo is PhotoItem selected)
            {
                FileActions.Copy(selected.FilePath, null);
            }
            else
            {
                return;
            }

            e.Handled = true;
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Any(Directory.Exists) ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            {
                AddFolders(paths.Where(Directory.Exists));
            }
        }

        #endregion

        #region Helpers

        private static bool IsUnder(string path, string folder)
        {
            string prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A folder's name, or for a drive's root its path ("D:\").</summary>
        private static string DisplayName(string folder)
        {
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            return name.Length > 0 ? name : folder;
        }

        private const double SIZE_RANGE = PhotoGrid.MAX_ROW_HEIGHT / PhotoGrid.MIN_ROW_HEIGHT;

        /// <summary>The size slider is logarithmic so each step changes the size by the same proportion.</summary>
        private static double SliderToRowHeight(double value)
        {
            return PhotoGrid.MIN_ROW_HEIGHT * Math.Pow(SIZE_RANGE, value);
        }

        private static double RowHeightToSlider(double height)
        {
            return Math.Clamp(Math.Log(height / PhotoGrid.MIN_ROW_HEIGHT) / Math.Log(SIZE_RANGE), 0, 1);
        }

        #endregion

        #endregion

    }

    /// <summary>Visual tree helpers.</summary>
    internal static class TreeExtensions
    {

        #region Public Methods

        /// <summary>The nearest ancestor (or the element itself) of type <typeparamref name="T"/>, or null.</summary>
        public static T? FindAncestor<T>(this DependencyObject? element) where T : DependencyObject
        {
            while (element != null && element is not T)
            {
                element = element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }

            return element as T;
        }

        #endregion

    }

}
