using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using QuickLook.Plugin.TreeExplorer.Interop;

namespace QuickLook.Plugin.TreeExplorer.Services
{
    /// <summary>Icones e nomes de tipo reais do Windows (cache por extensao).</summary>
    internal static class ShellIcons
    {
        private static readonly Dictionary<string, ImageSource> Cache =
            new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, string> TypeCache =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // extensoes cujo icone depende do proprio arquivo
        private static readonly HashSet<string> Unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".lnk", ".ico", ".cur", ".ani", ".scr", ".msi", ".url",
            ".appref-ms", ".msix", ".appx", ".library-ms", ".theme", ".icl"
        };

        public static ImageSource GetVirtual(string name, bool isDirectory)
        {
            if (isDirectory)
                return Get("folder", true, false);

            string ext = Path.GetExtension(name) ?? string.Empty;
            string key = "ext:" + ext.ToLowerInvariant();
            ImageSource img;
            if (Cache.TryGetValue(key, out img))
                return img;

            img = Load("file" + ext, Native.FILE_ATTRIBUTE_NORMAL,
                Native.SHGFI_ICON | Native.SHGFI_LARGEICON | Native.SHGFI_USEFILEATTRIBUTES);
            Cache[key] = img;
            return img;
        }

        public static ImageSource Get(string path, bool isDirectory, bool exact)
        {
            string key;
            string query = path;
            uint attrs = 0;
            uint flags = Native.SHGFI_ICON | Native.SHGFI_LARGEICON;

            if (isDirectory)
            {
                if (exact)
                {
                    key = "dir:" + path;
                }
                else
                {
                    key = "dir";
                    query = "folder";
                    attrs = Native.FILE_ATTRIBUTE_DIRECTORY;
                    flags |= Native.SHGFI_USEFILEATTRIBUTES;
                }
            }
            else
            {
                string ext = Path.GetExtension(path) ?? string.Empty;
                if (Unique.Contains(ext))
                {
                    key = "file:" + path;
                }
                else
                {
                    key = "ext:" + ext.ToLowerInvariant();
                    query = "file" + ext;
                    attrs = Native.FILE_ATTRIBUTE_NORMAL;
                    flags |= Native.SHGFI_USEFILEATTRIBUTES;
                }
            }

            ImageSource img;
            if (Cache.TryGetValue(key, out img))
                return img;

            img = Load(query, attrs, flags);
            Cache[key] = img;
            return img;
        }

        private static ImageSource Load(string query, uint attrs, uint flags)
        {
            try
            {
                var info = new Native.SHFILEINFO();
                Native.SHGetFileInfo(query, attrs, ref info, (uint)Marshal.SizeOf(typeof(Native.SHFILEINFO)), flags);
                if (info.hIcon == IntPtr.Zero)
                    return null;

                try
                {
                    BitmapSourceHolder h = new BitmapSourceHolder(info.hIcon);
                    return h.Image;
                }
                finally
                {
                    Native.DestroyIcon(info.hIcon);
                }
            }
            catch
            {
                return null;
            }
        }

        private sealed class BitmapSourceHolder
        {
            public readonly ImageSource Image;

            public BitmapSourceHolder(IntPtr hIcon)
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                Image = src;
            }
        }

        /// <summary>Nome do tipo exibido pelo Explorer ("Documento de Texto", "Pasta de arquivos"...).</summary>
        public static string GetTypeName(string path, bool isDirectory)
        {
            string key = isDirectory ? "<dir>" : (Path.GetExtension(path) ?? string.Empty);
            string name;
            if (TypeCache.TryGetValue(key, out name))
                return name;

            name = string.Empty;
            try
            {
                var info = new Native.SHFILEINFO();
                string query = isDirectory ? "folder" : "file" + key;
                uint attrs = isDirectory ? Native.FILE_ATTRIBUTE_DIRECTORY : Native.FILE_ATTRIBUTE_NORMAL;
                Native.SHGetFileInfo(query, attrs, ref info, (uint)Marshal.SizeOf(typeof(Native.SHFILEINFO)),
                    Native.SHGFI_TYPENAME | Native.SHGFI_USEFILEATTRIBUTES);
                name = info.szTypeName ?? string.Empty;
            }
            catch
            {
                // ignorado
            }

            TypeCache[key] = name;
            return name;
        }
    }
}
