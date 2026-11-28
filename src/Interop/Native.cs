using System;
using System.Runtime.InteropServices;

namespace QuickLook.Plugin.TreeExplorer.Interop
{
    /// <summary>P/Invoke minimo usado pelo plugin (icones, operacoes de arquivo do shell, verbos).</summary>
    internal static class Native
    {
        // ------------------------------------------------------------------ icones / tipos
        public const uint SHGFI_ICON = 0x100;
        public const uint SHGFI_TYPENAME = 0x400;
        public const uint SHGFI_LARGEICON = 0x0;
        public const uint SHGFI_USEFILEATTRIBUTES = 0x10;
        public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        public const uint FILE_ATTRIBUTE_NORMAL = 0x80;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern int StrCmpLogicalW(string psz1, string psz2);

        // ------------------------------------------------------------------ cursor
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        // ------------------------------------------------------------------ SHFileOperation
        public const uint FO_MOVE = 0x1;
        public const uint FO_COPY = 0x2;
        public const uint FO_DELETE = 0x3;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT64
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        // No x86 a estrutura e empacotada com Pack=1
        [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT32
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        private static extern int SHFileOperation64(ref SHFILEOPSTRUCT64 lpFileOp);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        private static extern int SHFileOperation32(ref SHFILEOPSTRUCT32 lpFileOp);

        /// <summary>Executa copiar/mover/excluir usando o proprio shell (progresso, conflitos, lixeira).</summary>
        public static int FileOperation(IntPtr hwnd, uint func, string[] from, string to, ushort flags, out bool aborted)
        {
            string pFrom = string.Join("\0", from) + "\0\0";
            string pTo = to == null ? null : to + "\0\0";

            if (IntPtr.Size == 8)
            {
                var op = new SHFILEOPSTRUCT64
                {
                    hwnd = hwnd,
                    wFunc = func,
                    pFrom = pFrom,
                    pTo = pTo,
                    fFlags = flags
                };
                int r = SHFileOperation64(ref op);
                aborted = op.fAnyOperationsAborted;
                return r;
            }
            else
            {
                var op = new SHFILEOPSTRUCT32
                {
                    hwnd = hwnd,
                    wFunc = func,
                    pFrom = pFrom,
                    pTo = pTo,
                    fFlags = flags
                };
                int r = SHFileOperation32(ref op);
                aborted = op.fAnyOperationsAborted;
                return r;
            }
        }

        // ------------------------------------------------------------------ ShellExecuteEx (propriedades, abrir com...)
        public const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;
        public const uint SEE_MASK_NOASYNC = 0x00000100;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public string lpVerb;
            public string lpFile;
            public string lpParameters;
            public string lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            public string lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIconOrMonitor;
            public IntPtr hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "ShellExecuteExW")]
        private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

        public static bool ShellVerb(IntPtr hwnd, string verb, string file, uint mask)
        {
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFO)),
                fMask = mask,
                hwnd = hwnd,
                lpVerb = verb,
                lpFile = file,
                nShow = 5 // SW_SHOW
            };
            return ShellExecuteEx(ref info);
        }
    }
}
