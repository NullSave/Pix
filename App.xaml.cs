using System.IO;
using System.Windows;

namespace NullSave.Pix
{

    public partial class App : Application
    {

        #region Protected Methods

        /// <inheritdoc />
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // WPF's Fluent theme, dark. Set here rather than in App.xaml so it's applied after the app's own resources load.
            ThemeMode = ThemeMode.Dark;

            DispatcherUnhandledException += (_, args) =>
            {
                MessageBox.Show(args.Exception.Message, "Pix", MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };

            // This line automatically registers the application path so you can run "pix" from the Run prompt, and
            // keeps file associations pointing at this copy if it has moved. Comment out if you don't want it.
            AppRegistration.Register();

            // Opened with a picture (double-clicked in Explorer, or "Open with"): go straight to it.
            string? file = e.Args.Select(a => a.Trim('"')).FirstOrDefault(File.Exists);
            Window window = file != null ? ViewerWindow.ForFile(Path.GetFullPath(file)) : new MainWindow();
            MainWindow = window;
            window.Show();
        }

        #endregion

    }

}
