using System.Runtime.InteropServices;
using System.Text;

namespace NullSave.Pix
{

    /// <summary>Win32 and COM declarations used across the app.</summary>
    internal static class NativeMethods
    {

        #region Constants

        public const int SIIGBF_RESIZETOFIT = 0x0;
        public const int SIIGBF_THUMBNAILONLY = 0x8;

        public const uint FO_DELETE = 0x3;
        public const ushort FOF_SILENT = 0x4;
        public const ushort FOF_NOCONFIRMATION = 0x10;
        public const ushort FOF_ALLOWUNDO = 0x40;
        public const ushort FOF_NOERRORUI = 0x400;

        public const int OAIF_EXEC = 0x4;

        public const int SHCNE_ASSOCCHANGED = 0x08000000;
        public const uint SHCNF_IDLIST = 0x0;

        /// <summary>The file's data lives in the cloud and reading it would download it (OneDrive "online-only" files).</summary>
        public const int FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x400000;

        /// <summary>Like <see cref="FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS"/>, set by some sync providers on placeholders.</summary>
        public const int FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x40000;

        public static readonly Guid CLSID_WICImagingFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
        public const uint WICDecoder = 0x1;
        public const uint WICComponentEnumerateDefault = 0x0;

        public const uint SWP_NOZORDER = 0x4;
        public const uint SWP_NOACTIVATE = 0x10;

        public const uint MONITOR_DEFAULTTONULL = 0x0;
        public const uint MONITOR_DEFAULTTONEAREST = 0x2;

        #endregion

        #region Structures

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE
        {
            public int cx;
            public int cy;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAP
        {
            public int bmType;
            public int bmWidth;
            public int bmHeight;
            public int bmWidthBytes;
            public ushort bmPlanes;
            public ushort bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFO
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;

            // Room for the three colour masks GetDIBits writes for BI_BITFIELDS, so it can never write past the struct.
            public int mask0;
            public int mask1;
            public int mask2;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string? pTo;
            public ushort fFlags;
            public int fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string? lpszProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct OPENASINFO
        {
            public string pcszFile;
            public string? pcszClass;
            public int oaifInFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPLACEMENT
        {
            public int length;
            public int flags;
            public int showCmd;
            public POINT ptMinPosition;
            public POINT ptMaxPosition;
            public RECT rcNormalPosition;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        #endregion

        #region COM Interfaces

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        /// <summary>
        /// IWICImagingFactory, declared only as far as CreateComponentEnumerator. The placeholder methods hold the vtable
        /// slots of the methods before it and are never called.
        /// </summary>
        [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IWICImagingFactory
        {
            void CreateDecoderFromFilename();
            void CreateDecoderFromStream();
            void CreateDecoderFromFileHandle();
            void CreateComponentInfo();
            void CreateDecoder();
            void CreateEncoder();
            void CreatePalette();
            void CreateFormatConverter();
            void CreateBitmapScaler();
            void CreateBitmapClipper();
            void CreateBitmapFlipRotator();
            void CreateStream();
            void CreateColorContext();
            void CreateColorTransformer();
            void CreateBitmap();
            void CreateBitmapFromSource();
            void CreateBitmapFromSourceRect();
            void CreateBitmapFromMemory();
            void CreateBitmapFromHBITMAP();
            void CreateBitmapFromHICON();

            [PreserveSig]
            int CreateComponentEnumerator(uint componentTypes, uint options, out IEnumUnknown ppIEnumUnknown);
        }

        [ComImport, Guid("00000100-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IEnumUnknown
        {
            [PreserveSig]
            int Next(uint celt, [MarshalAs(UnmanagedType.IUnknown)] out object? rgelt, out uint pceltFetched);
        }

        /// <summary>IWICBitmapCodecInfo, declared as far as GetFileExtensions, with the IWICComponentInfo methods it inherits first.</summary>
        [ComImport, Guid("E87A44C4-B76E-4c47-8B09-298EB12A2714"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IWICBitmapCodecInfo
        {
            void GetComponentType();
            void GetCLSID();
            void GetSigningStatus();
            void GetAuthor();
            void GetVendorGUID();
            void GetVersion();
            void GetSpecVersion();

            [PreserveSig]
            int GetFriendlyName(uint cchFriendlyName, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder? wzFriendlyName, out uint pcchActual);

            void GetContainerFormat();
            void GetPixelFormats();
            void GetColorManagementVersion();
            void GetDeviceManufacturer();
            void GetDeviceModels();
            void GetMimeTypes();

            [PreserveSig]
            int GetFileExtensions(uint cchFileExtensions, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder? wzFileExtensions, out uint pcchActual);
        }

        #endregion

        #region Functions

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        public static extern void SHCreateItemFromParsingName(
            string pszPath, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            [MarshalAs(UnmanagedType.Interface, IidParameterIndex = 2)] out IShellItemImageFactory ppv);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHOpenWithDialog(IntPtr hwndParent, ref OPENASINFO poainfo);

        [DllImport("shell32.dll")]
        public static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        [DllImport("gdi32.dll")]
        public static extern int GetObject(IntPtr hgdiobj, int cbBuffer, out BITMAP lpvObject);

        [DllImport("gdi32.dll")]
        public static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbi, uint uUsage);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromRect(ref RECT lprc, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        #endregion

    }

}
