using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using QuickLook.Plugin.TreeExplorer.Interop;

namespace QuickLook.Plugin.TreeExplorer.Services
{
    /// <summary>Operacoes de arquivo do sistema (copiar, mover, excluir, abrir, propriedades...).</summary>
    internal static class ShellOps
    {
        private const ushort FOF_RENAMEONCOLLISION = 0x0008;
        private const ushort FOF_ALLOWUNDO = 0x0040;
        private const ushort FOF_NOCONFIRMMKDIR = 0x0200;
        private const ushort FOF_WANTNUKEWARNING = 0x4000;

        /// <summary>Executa um trabalho bloqueante numa thread STA (o shell mostra seu proprio dialogo de progresso).</summary>
        public static Task<bool> RunSta(Func<bool> work)
        {
            var tcs = new TaskCompletionSource<bool>();
            var t = new Thread(() =>
            {
                try
                {
                    tcs.SetResult(work());
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            return tcs.Task;
        }

        public static bool Copy(IntPtr hwnd, string[] sources, string destDir, bool renameOnCollision)
        {
            ushort flags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | (renameOnCollision ? FOF_RENAMEONCOLLISION : 0));
            bool aborted;
            int r = Native.FileOperation(hwnd, Native.FO_COPY, sources, destDir, flags, out aborted);
            return r == 0 && !aborted;
        }

        public static bool Move(IntPtr hwnd, string[] sources, string destDir)
        {
            ushort flags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR);
            bool aborted;
            int r = Native.FileOperation(hwnd, Native.FO_MOVE, sources, destDir, flags, out aborted);
            return r == 0 && !aborted;
        }

        public static bool Delete(IntPtr hwnd, string[] sources, bool toRecycleBin)
        {
            ushort flags = toRecycleBin ? (ushort)(FOF_ALLOWUNDO | FOF_WANTNUKEWARNING) : (ushort)0;
            bool aborted;
            int r = Native.FileOperation(hwnd, Native.FO_DELETE, sources, null, flags, out aborted);
            return r == 0 && !aborted;
        }

        // ------------------------------------------------------------------ abrir / propriedades

        public static void Open(string path)
        {
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
                return;
            }

            var psi = new ProcessStartInfo(path) { UseShellExecute = true };
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                psi.WorkingDirectory = dir;
            Process.Start(psi);
        }

        public static void OpenWith(IntPtr hwnd, string path)
        {
            Native.ShellVerb(hwnd, "openas", path, 0);
        }

        public static void RunAsAdmin(string path)
        {
            var psi = new ProcessStartInfo(path) { UseShellExecute = true, Verb = "runas" };
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                psi.WorkingDirectory = dir;
            Process.Start(psi);
        }

        public static void ShowProperties(IntPtr hwnd, string path)
        {
            Native.ShellVerb(hwnd, "properties", path, Native.SEE_MASK_INVOKEIDLIST | Native.SEE_MASK_NOASYNC);
        }

        public static void RevealInExplorer(string path)
        {
            string arg = (File.Exists(path) || Directory.Exists(path))
                ? "/select,\"" + path + "\""
                : "\"" + Path.GetDirectoryName(path) + "\"";
            Process.Start(new ProcessStartInfo("explorer.exe", arg) { UseShellExecute = true });
        }

        public static void OpenTerminal(string dir)
        {
            try
            {
                Process.Start(new ProcessStartInfo("wt.exe", "-d \"" + dir + "\"") { UseShellExecute = true });
            }
            catch
            {
                Process.Start(new ProcessStartInfo("cmd.exe", "/K cd /d \"" + dir + "\"")
                {
                    UseShellExecute = true,
                    WorkingDirectory = dir
                });
            }
        }

        // ------------------------------------------------------------------ criar / renomear

        public static string UniqueName(string dir, string baseName, bool isFile)
        {
            string ext = isFile ? Path.GetExtension(baseName) : string.Empty;
            string stem = isFile ? Path.GetFileNameWithoutExtension(baseName) : baseName;
            string name = baseName;
            int i = 2;
            while (File.Exists(Path.Combine(dir, name)) || Directory.Exists(Path.Combine(dir, name)))
            {
                name = stem + " (" + i + ")" + ext;
                i++;
            }
            return name;
        }

        public static string CreateFolder(string parentDir, string baseName)
        {
            string path = Path.Combine(parentDir, UniqueName(parentDir, baseName, false));
            Directory.CreateDirectory(path);
            return path;
        }

        public static string CreateFile(string parentDir, string baseName)
        {
            string path = Path.Combine(parentDir, UniqueName(parentDir, baseName, true));
            using (File.Create(path))
            {
            }
            return path;
        }

        public static string ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return Loc.T("O nome não pode ficar vazio.", "The name cannot be empty.");
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return Loc.T("O nome não pode conter: \\ / : * ? \" < > |", "The name cannot contain: \\ / : * ? \" < > |");
            if (name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal))
                return Loc.T("O nome não pode terminar com ponto ou espaço.", "The name cannot end with a dot or a space.");
            return null;
        }

        /// <summary>Renomeia (inclusive troca apenas de maiusculas/minusculas) e retorna o novo caminho.</summary>
        public static string Rename(string path, string newName)
        {
            string parent = Path.GetDirectoryName(path);
            string target = Path.Combine(parent, newName);
            bool isDir = Directory.Exists(path);

            if (string.Equals(path, target, StringComparison.Ordinal))
                return path;

            if (string.Equals(path, target, StringComparison.OrdinalIgnoreCase))
            {
                string tmp = Path.Combine(parent, Guid.NewGuid().ToString("N"));
                MovePath(path, tmp, isDir);
                MovePath(tmp, target, isDir);
                return target;
            }

            if (File.Exists(target) || Directory.Exists(target))
                throw new IOException(Loc.T("Já existe um item com esse nome nesta pasta.", "An item with that name already exists in this folder."));

            MovePath(path, target, isDir);
            return target;
        }

        private static void MovePath(string from, string to, bool isDir)
        {
            if (isDir)
                Directory.Move(from, to);
            else
                File.Move(from, to);
        }

        // ------------------------------------------------------------------ zip

        public static string CompressToZip(IList<string> paths, string destDir)
        {
            string baseName = paths.Count == 1
                ? Path.GetFileNameWithoutExtension(paths[0].TrimEnd('\\', '/')) + ".zip"
                : Loc.T("Arquivos.zip", "Archive.zip");
            if (paths.Count == 1 && Directory.Exists(paths[0]))
                baseName = Path.GetFileName(paths[0].TrimEnd('\\', '/')) + ".zip";

            string zipPath = Path.Combine(destDir, UniqueName(destDir, baseName, true));

            using (var fs = new FileStream(zipPath, FileMode.CreateNew))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (string p in paths)
                {
                    string name = Path.GetFileName(p.TrimEnd('\\', '/'));
                    if (Directory.Exists(p))
                        AddDirectory(zip, p, name);
                    else if (File.Exists(p))
                        TryAddFile(zip, p, name);
                }
            }

            return zipPath;
        }

        private static void AddDirectory(ZipArchive zip, string dir, string entryPrefix)
        {
            zip.CreateEntry(entryPrefix + "/");
            try
            {
                foreach (string f in Directory.GetFiles(dir))
                    TryAddFile(zip, f, entryPrefix + "/" + Path.GetFileName(f));
                foreach (string d in Directory.GetDirectories(dir))
                    AddDirectory(zip, d, entryPrefix + "/" + Path.GetFileName(d));
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static void TryAddFile(ZipArchive zip, string file, string entryName)
        {
            try
            {
                zip.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        public static string ExtractZip(string zipPath)
        {
            string parent = Path.GetDirectoryName(zipPath);
            string folderName = UniqueName(parent, Path.GetFileNameWithoutExtension(zipPath), false);
            string dest = Path.Combine(parent, folderName);
            Directory.CreateDirectory(dest);
            string destFull = Path.GetFullPath(dest).TrimEnd('\\') + "\\";

            using (var zip = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in zip.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(dest, entry.FullName));
                    if (!target.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                        continue; // protecao contra zip-slip

                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    entry.ExtractToFile(target, true);
                }
            }

            return dest;
        }
    }

    /// <summary>Area de transferencia compativel com o Explorer (FileDrop + Preferred DropEffect).</summary>
    internal static class ClipboardFiles
    {
        public static void SetFiles(IEnumerable<string> paths, bool cut)
        {
            var list = new StringCollection();
            foreach (string p in paths)
                list.Add(p);

            var data = new DataObject();
            data.SetFileDropList(list);
            data.SetData("Preferred DropEffect", new MemoryStream(new byte[] { (byte)(cut ? 2 : 5), 0, 0, 0 }));
            Retry(() => Clipboard.SetDataObject(data, true));
        }

        public static void SetText(string text)
        {
            Retry(() => Clipboard.SetDataObject(text, true));
        }

        public static bool TryGetFiles(out List<string> paths, out bool cut)
        {
            paths = new List<string>();
            cut = false;
            try
            {
                if (!Clipboard.ContainsFileDropList())
                    return false;

                foreach (string s in Clipboard.GetFileDropList())
                    paths.Add(s);

                var ms = Clipboard.GetData("Preferred DropEffect") as MemoryStream;
                if (ms != null && ms.Length >= 4)
                {
                    var b = new byte[4];
                    ms.Position = 0;
                    ms.Read(b, 0, 4);
                    int effect = BitConverter.ToInt32(b, 0);
                    cut = (effect & 2) != 0 && (effect & 1) == 0;
                }
                return paths.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        public static void Clear()
        {
            try
            {
                Clipboard.Clear();
            }
            catch
            {
            }
        }

        private static void Retry(Action a)
        {
            for (int i = 0; i < 6; i++)
            {
                try
                {
                    a();
                    return;
                }
                catch (COMException)
                {
                    Thread.Sleep(40);
                }
            }
            a();
        }
    }
}
