using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security;
using System.Windows;

namespace NullSave.Pix
{

    /// <summary>Viewer preferences, and which picture types Pix opens when they're double-clicked.</summary>
    public partial class SettingsWindow : Window
    {

        #region Nested Types

        /// <summary>One checkbox in the file type list: a decoder and the extensions it reads.</summary>
        private sealed class TypeOption : INotifyPropertyChanged
        {
            private bool m_isChecked;

            public event PropertyChangedEventHandler? PropertyChanged;

            public required ImageCodec Codec { get; init; }

            public string Name => Codec.Name;

            public string Extensions => Codec.Extensions.Count <= 6
                ? string.Join(" ", Codec.Extensions)
                : string.Join(" ", Codec.Extensions.Take(5)) + $" and {Codec.Extensions.Count - 5} more";

            public string AllExtensions => string.Join(" ", Codec.Extensions);

            public bool IsChecked
            {
                get => m_isChecked;
                set
                {
                    m_isChecked = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
                }
            }
        }

        #endregion

        #region Fields

        private static readonly double[] m_slideshowSeconds = [2, 3, 4, 5, 8, 10, 15, 30, 60];

        private readonly List<TypeOption> m_types;

        #endregion

        #region Constructors

        /// <summary>Shows the current settings; changes to viewer settings apply at once.</summary>
        public SettingsWindow()
        {
            InitializeComponent();

            var settings = Settings.Current;
            FullScreenCheck.IsChecked = settings.ViewerFullScreen;
            WheelZoomRadio.IsChecked = settings.WheelZooms;
            WheelNavigateRadio.IsChecked = !settings.WheelZooms;
            ConfirmDeleteCheck.IsChecked = settings.ConfirmDelete;
            SlideshowCombo.ItemsSource = m_slideshowSeconds.Select(s => s.ToString(CultureInfo.CurrentCulture)).ToList();
            SlideshowCombo.SelectedIndex = Array.IndexOf(m_slideshowSeconds, m_slideshowSeconds.MinBy(s => Math.Abs(s - settings.SlideshowSeconds)));

            FullScreenCheck.Click += (_, _) => Settings.Change(s => s.ViewerFullScreen = FullScreenCheck.IsChecked == true);
            WheelZoomRadio.Checked += (_, _) => Settings.Change(s => s.WheelZooms = true);
            WheelNavigateRadio.Checked += (_, _) => Settings.Change(s => s.WheelZooms = false);
            ConfirmDeleteCheck.Click += (_, _) => Settings.Change(s => s.ConfirmDelete = ConfirmDeleteCheck.IsChecked == true);
            SlideshowCombo.SelectionChanged += (_, _) =>
            {
                if (SlideshowCombo.SelectedIndex >= 0)
                {
                    double seconds = m_slideshowSeconds[SlideshowCombo.SelectedIndex];
                    Settings.Change(s => s.SlideshowSeconds = seconds);
                }
            };

            var registered = FileAssociations.Registered();
            m_types = ImageFormats.Codecs
                .Select(c => new TypeOption { Codec = c, IsChecked = c.Extensions.Any(registered.Contains) })
                .ToList();
            TypeList.ItemsSource = m_types;
            ShowTypesStatus(registered.Count);

            SelectAllButton.Click += (_, _) => m_types.ForEach(t => t.IsChecked = true);
            SelectNoneButton.Click += (_, _) => m_types.ForEach(t => t.IsChecked = false);
            ApplyTypesButton.Click += (_, _) => ApplyTypes();
            DefaultAppsButton.Click += (_, _) => FileAssociations.OpenDefaultAppsSettings();
            CloseButton.Click += (_, _) => Close();
        }

        #endregion

        #region Private Methods

        private void ApplyTypes()
        {
            string? exe = Environment.ProcessPath;
            if (exe == null)
            {
                return;
            }

            var extensions = m_types.Where(t => t.IsChecked).SelectMany(t => t.Codec.Extensions).ToList();

            try
            {
                FileAssociations.Apply(extensions, exe);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
            {
                TypesStatus.Text = "Windows didn't let Pix change its registration: " + e.Message;
                return;
            }

            ShowTypesStatus(extensions.Count);

            if (extensions.Count > 0)
            {
                // Only the user can pick the default app; take them to the page where they do.
                FileAssociations.OpenDefaultAppsSettings();
            }
        }

        private void ShowTypesStatus(int count)
        {
            string? exe = Environment.ProcessPath;
            string note = exe != null && AppRegistration.IsBuildOutput(exe)
                ? " This copy of Pix is running from a build folder; register from the installed copy so double-clicks don't open a development build."
                : "";

            TypesStatus.Text = count == 0
                ? "Pix isn't registered for any picture types." + note
                : $"Pix is registered for {count:N0} file extensions. In Default apps, choose Pix for each type you want it to open." + note;
        }

        #endregion

    }

}
