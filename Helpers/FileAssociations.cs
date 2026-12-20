using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace NullSave.Pix
{

    /// <summary>
    /// Registers Pix as a program that opens picture files, per user (no admin rights needed).
    /// <para>
    /// Windows doesn't let a program make itself the default for a file type: since Windows 8 only the user can, in
    /// Settings or the "How do you want to open this file?" prompt. So this does what Windows allows: each chosen type
    /// gets a Pix ProgID, Pix is added to the type's Open with list, and Pix is listed under Default apps with the
    /// types it supports. <see cref="OpenDefaultAppsSettings"/> then takes the user straight to Pix's page there.
    /// </para>
    /// </summary>
    internal static class FileAssociations
    {

        #region Constants

        private const string APP_NAME = "Pix";
        private const string PROGID_PREFIX = "NullSave.Pix";
        private const string CLASSES = @"Software\Classes";
        private const string COMPANY_KEY = @"Software\NullSave";
        private const string APP_KEY = @"Software\NullSave\Pix";
        private const string CAPABILITIES_KEY = @"Software\NullSave\Pix\Capabilities";
        private const string APPLICATION_KEY = @"Software\Classes\Applications\Pix.exe";
        private const string REGISTERED_APPLICATIONS = @"Software\RegisteredApplications";

        #endregion

        #region Public Methods

        /// <summary>The extensions (lower case, with the dot) Pix is currently registered for.</summary>
        public static IReadOnlySet<string> Registered()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(CAPABILITIES_KEY + @"\FileAssociations");
                return (key?.GetValueNames() ?? []).Select(n => n.ToLowerInvariant()).ToHashSet();
            }
            catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException)
            {
                return new HashSet<string>();
            }
        }

        /// <summary>
        /// Registers Pix for exactly <paramref name="extensions"/>: adds the new ones and removes any registered before
        /// that aren't in the list. An empty list removes Pix's registration altogether.
        /// </summary>
        public static void Apply(IEnumerable<string> extensions, string exe)
        {
            var wanted = extensions.Select(x => x.ToLowerInvariant()).ToHashSet();
            var current = Registered();

            foreach (string extension in current.Where(x => !wanted.Contains(x)))
            {
                Unregister(extension);
            }

            if (wanted.Count == 0)
            {
                RemoveApplication();
            }
            else
            {
                WriteApplication(exe, wanted);
                foreach (string extension in wanted)
                {
                    Register(extension, exe);
                }
            }

            NativeMethods.SHChangeNotify(NativeMethods.SHCNE_ASSOCCHANGED, NativeMethods.SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
        }

        /// <summary>If Pix is registered but its commands point at another copy of Pix.exe, points them here.</summary>
        public static void UpdatePath(string exe)
        {
            var registered = Registered();
            if (registered.Count == 0)
            {
                return;
            }

            using (var command = Registry.CurrentUser.OpenSubKey(APPLICATION_KEY + @"\shell\open\command"))
            {
                if (string.Equals(command?.GetValue(null) as string, Command(exe), StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            Apply(registered, exe);
        }

        /// <summary>Opens Settings at Pix's page under Default apps, where the user can make Pix the default for each type.</summary>
        public static void OpenDefaultAppsSettings()
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=" + APP_NAME) { UseShellExecute = true });
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
            }
        }

        #endregion

        #region Private Methods

        private static string ProgId(string extension)
        {
            return PROGID_PREFIX + extension;
        }

        private static string Command(string exe)
        {
            return $"\"{exe}\" \"%1\"";
        }

        private static void Register(string extension, string exe)
        {
            string progId = ProgId(extension);

            using (var key = Registry.CurrentUser.CreateSubKey($@"{CLASSES}\{progId}"))
            {
                key.SetValue(null, TypeName(extension));
                using (var icon = key.CreateSubKey("DefaultIcon"))
                {
                    icon.SetValue(null, exe + ",0");
                }
                using (var command = key.CreateSubKey(@"shell\open\command"))
                {
                    command.SetValue(null, Command(exe));
                }
            }

            using (var openWith = Registry.CurrentUser.CreateSubKey($@"{CLASSES}\{extension}\OpenWithProgids"))
            {
                openWith.SetValue(progId, Array.Empty<byte>(), RegistryValueKind.None);
            }

            using (var associations = Registry.CurrentUser.CreateSubKey(CAPABILITIES_KEY + @"\FileAssociations"))
            {
                associations.SetValue(extension, progId);
            }

            using (var supported = Registry.CurrentUser.CreateSubKey(APPLICATION_KEY + @"\SupportedTypes"))
            {
                supported.SetValue(extension, "");
            }
        }

        private static void Unregister(string extension)
        {
            string progId = ProgId(extension);
            Registry.CurrentUser.DeleteSubKeyTree($@"{CLASSES}\{progId}", throwOnMissingSubKey: false);

            using (var openWith = Registry.CurrentUser.OpenSubKey($@"{CLASSES}\{extension}\OpenWithProgids", writable: true))
            {
                openWith?.DeleteValue(progId, throwOnMissingValue: false);
            }

            using (var associations = Registry.CurrentUser.OpenSubKey(CAPABILITIES_KEY + @"\FileAssociations", writable: true))
            {
                associations?.DeleteValue(extension, throwOnMissingValue: false);
            }

            using (var supported = Registry.CurrentUser.OpenSubKey(APPLICATION_KEY + @"\SupportedTypes", writable: true))
            {
                supported?.DeleteValue(extension, throwOnMissingValue: false);
            }
        }

        /// <summary>The entries that describe Pix itself: its Capabilities (for Default apps) and its Open with entry.</summary>
        private static void WriteApplication(string exe, IReadOnlySet<string> extensions)
        {
            using (var capabilities = Registry.CurrentUser.CreateSubKey(CAPABILITIES_KEY))
            {
                capabilities.SetValue("ApplicationName", APP_NAME);
                capabilities.SetValue("ApplicationDescription", "Photo album and viewer");
                capabilities.SetValue("ApplicationIcon", exe + ",0");
            }

            using (var registered = Registry.CurrentUser.CreateSubKey(REGISTERED_APPLICATIONS))
            {
                registered.SetValue(APP_NAME, CAPABILITIES_KEY);
            }

            using (var application = Registry.CurrentUser.CreateSubKey(APPLICATION_KEY))
            {
                application.SetValue("FriendlyAppName", APP_NAME);
                using (var icon = application.CreateSubKey("DefaultIcon"))
                {
                    icon.SetValue(null, exe + ",0");
                }
                using (var command = application.CreateSubKey(@"shell\open\command"))
                {
                    command.SetValue(null, Command(exe));
                }
            }
        }

        private static void RemoveApplication()
        {
            Registry.CurrentUser.DeleteSubKeyTree(APP_KEY, throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree(APPLICATION_KEY, throwOnMissingSubKey: false);

            using (var company = Registry.CurrentUser.OpenSubKey(COMPANY_KEY))
            {
                if (company != null && company.SubKeyCount == 0 && company.ValueCount == 0)
                {
                    company.Close();
                    Registry.CurrentUser.DeleteSubKey(COMPANY_KEY, throwOnMissingSubKey: false);
                }
            }

            using var registered = Registry.CurrentUser.OpenSubKey(REGISTERED_APPLICATIONS, writable: true);
            registered?.DeleteValue(APP_NAME, throwOnMissingValue: false);
        }

        /// <summary>What Explorer's Type column shows for a file Pix opens, such as "JPEG image".</summary>
        private static string TypeName(string extension)
        {
            return extension switch
            {
                ".jpg" or ".jpeg" or ".jpe" or ".jfif" or ".exif" => "JPEG image",
                ".png" => "PNG image",
                ".gif" => "GIF image",
                ".bmp" or ".dib" or ".rle" => "Bitmap image",
                ".tif" or ".tiff" => "TIFF image",
                ".ico" or ".icon" => "Icon",
                ".webp" => "WebP image",
                ".heic" or ".heif" or ".hif" => "HEIF image",
                ".avif" => "AVIF image",
                ".jxl" => "JPEG XL image",
                ".jxr" or ".wdp" => "JPEG XR image",
                ".dng" => "DNG image",
                _ => extension.TrimStart('.').ToUpperInvariant() + " image"
            };
        }

        #endregion

    }

}
