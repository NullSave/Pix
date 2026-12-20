using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace NullSave.Pix
{

    /// <summary>Things the user can do to a photo file from the gallery or the viewer.</summary>
    internal static class FileActions
    {

        #region Public Methods

        /// <summary>Moves <paramref name="path"/> to the Recycle Bin; returns false if it couldn't be.</summary>
        public static bool MoveToRecycleBin(string path, Window owner)
        {
            var operation = new NativeMethods.SHFILEOPSTRUCT
            {
                hwnd = new WindowInteropHelper(owner).Handle,
                wFunc = NativeMethods.FO_DELETE,
                pFrom = path + "\0\0",
                fFlags = NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION | NativeMethods.FOF_SILENT
            };

            return NativeMethods.SHFileOperation(ref operation) == 0 && operation.fAnyOperationsAborted == 0 && !File.Exists(path);
        }

        /// <summary>Opens a File Explorer window on the photo's folder with the photo selected.</summary>
        public static void ShowInExplorer(string path)
        {
            Start("explorer.exe", $"/select,\"{path}\"");
        }

        /// <summary>Opens a File Explorer window on <paramref name="folder"/>.</summary>
        public static void OpenFolder(string folder)
        {
            Start("explorer.exe", $"\"{folder}\"");
        }

        /// <summary>Shows Windows' "Open with" dialog for the photo and opens it in whatever the user picks.</summary>
        public static void OpenWith(string path, Window owner)
        {
            var info = new NativeMethods.OPENASINFO { pcszFile = path, oaifInFlags = NativeMethods.OAIF_EXEC };
            NativeMethods.SHOpenWithDialog(new WindowInteropHelper(owner).Handle, ref info);
        }

        /// <summary>
        /// Puts the photo on the clipboard both as a picture (for pasting into an editor or a chat) and as a file (for
        /// pasting into a folder). <paramref name="bitmap"/> may be null if the picture isn't loaded yet.
        /// </summary>
        public static bool Copy(string path, BitmapSource? bitmap)
        {
            var data = new DataObject();
            data.SetFileDropList(new StringCollection { path });
            if (bitmap != null)
            {
                data.SetImage(bitmap);
            }

            return SetClipboard(data);
        }

        /// <summary>Puts <paramref name="text"/> on the clipboard.</summary>
        public static bool CopyText(string text)
        {
            var data = new DataObject();
            data.SetText(text);
            return SetClipboard(data);
        }

        #endregion

        #region Private Methods

        private static bool SetClipboard(DataObject data)
        {
            // Another app can hold the clipboard open for a moment; try a few times before giving up.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    Clipboard.SetDataObject(data, copy: true);
                    return true;
                }
                catch (COMException)
                {
                    Thread.Sleep(50);
                }
            }

            return false;
        }

        private static void Start(string file, string arguments)
        {
            try
            {
                Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true });
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            { }
        }

        #endregion

    }

}
