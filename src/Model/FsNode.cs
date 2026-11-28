using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using QuickLook.Plugin.TreeExplorer.Interop;
using QuickLook.Plugin.TreeExplorer.Services;

namespace QuickLook.Plugin.TreeExplorer.Model
{
    internal enum SortKey
    {
        Name = 0,
        Size = 1,
        Date = 2,
        Type = 3
    }

    internal static class Fmt
    {
        public static string Size(long bytes)
        {
            if (bytes < 0)
                return string.Empty;
            if (bytes < 1024)
                return bytes + " B";

            double v = bytes / 1024.0;
            string[] units = { "KB", "MB", "GB", "TB", "PB" };
            int u = 0;
            while (v >= 1024 && u < units.Length - 1)
            {
                v /= 1024.0;
                u++;
            }
            return (v < 10 ? v.ToString("0.0") : v.ToString("0")) + " " + units[u];
        }
    }

    /// <summary>Um item (pasta ou arquivo) da arvore. A arvore e "achatada": a profundidade vem de Depth.</summary>
    internal sealed class FsNode : INotifyPropertyChanged
    {
        private static readonly Transform Rot0 = Frozen(new RotateTransform(0));
        private static readonly Transform Rot90 = Frozen(new RotateTransform(90));

        private string _name;
        private bool _isExpanded;
        private bool _isCut;
        private bool _isDropTarget;
        private ImageSource _icon;
        private string _dateText;

        public event PropertyChangedEventHandler PropertyChanged;

        public string FullPath { get; set; }
        public bool IsDirectory { get; set; }
        public bool IsRoot { get; set; }
        public bool IsHidden { get; set; }
        public bool IsArchiveEntry { get; set; }
        public string ArchivePath { get; set; }
        public string EntryPath { get; set; }
        public long Size { get; set; }
        public DateTime Modified { get; set; }
        public int Depth { get; set; }
        public FsNode Parent { get; set; }
        public bool NoChevron { get; set; }
        public string SubText { get; set; }
        public bool IsLoading { get; set; }
        public int LoadVersion { get; set; }

        public FsNode()
        {
            Size = -1;
        }

        public string Name
        {
            get { return _name; }
            set
            {
                _name = value;
                Raise("Name");
            }
        }

        public bool IsExpanded
        {
            get { return _isExpanded; }
            set
            {
                if (_isExpanded == value)
                    return;
                _isExpanded = value;
                Raise("IsExpanded");
                Raise("ChevronTransform");
            }
        }

        public bool IsCut
        {
            get { return _isCut; }
            set
            {
                if (_isCut == value)
                    return;
                _isCut = value;
                Raise("IsCut");
                Raise("RowOpacity");
            }
        }

        public bool IsDropTarget
        {
            get { return _isDropTarget; }
            set
            {
                if (_isDropTarget == value)
                    return;
                _isDropTarget = value;
                Raise("IsDropTarget");
            }
        }

        // ---------------------------------------------------------------- propriedades de binding

        public double IndentWidth
        {
            get { return Depth * 16.0; }
        }

        public Visibility ChevronVisibility
        {
            get { return (IsDirectory && !NoChevron) ? Visibility.Visible : Visibility.Hidden; }
        }

        public Transform ChevronTransform
        {
            get { return _isExpanded ? Rot90 : Rot0; }
        }

        public ImageSource Icon
        {
            get
            {
                if (_icon == null)
                {
                    if (IsArchiveEntry)
                        _icon = IsRoot ? ShellIcons.Get(ArchivePath, false, false) : ShellIcons.GetVirtual(Name, IsDirectory);
                    else
                        _icon = ShellIcons.Get(FullPath, IsDirectory, IsRoot);
                }
                return _icon;
            }
        }

        public string SizeText
        {
            get { return IsDirectory ? string.Empty : Fmt.Size(Size); }
        }

        public string DateText
        {
            get
            {
                if (_dateText == null)
                    _dateText = Modified == DateTime.MinValue ? string.Empty : Modified.ToString("g");
                return _dateText;
            }
        }

        public double RowOpacity
        {
            get { return _isCut ? 0.45 : (IsHidden ? 0.65 : 1.0); }
        }

        public Visibility SubTextVisibility
        {
            get { return string.IsNullOrEmpty(SubText) ? Visibility.Collapsed : Visibility.Visible; }
        }

        // ---------------------------------------------------------------- fabricas

        public static FsNode CreateRoot(string path)
        {
            string full = path.Length > 3 ? path.TrimEnd('\\', '/') : path;
            string name = Path.GetFileName(full);
            if (string.IsNullOrEmpty(name))
                name = full; // raiz de unidade, ex.: C:\

            DateTime mod = DateTime.MinValue;
            try
            {
                mod = Directory.GetLastWriteTime(full);
            }
            catch
            {
            }

            return new FsNode
            {
                FullPath = full,
                Name = name,
                IsDirectory = true,
                IsRoot = true,
                Modified = mod,
                Depth = 0
            };
        }

        public static FsNode FromInfo(FileSystemInfo info, FileAttributes attrs)
        {
            bool isDir = (attrs & FileAttributes.Directory) != 0;
            bool hidden = (attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0;
            long size = -1;
            if (!isDir)
            {
                try
                {
                    size = ((FileInfo)info).Length;
                }
                catch
                {
                    size = 0;
                }
            }

            DateTime mod = DateTime.MinValue;
            try
            {
                mod = info.LastWriteTime;
            }
            catch
            {
            }

            return new FsNode
            {
                FullPath = info.FullName,
                Name = info.Name,
                IsDirectory = isDir,
                IsHidden = hidden,
                Size = size,
                Modified = mod
            };
        }

        public void Retitle(string newName)
        {
            Name = newName;
            _icon = null;
            Raise("Icon");
        }

        public void UpdateStats(long size, DateTime modified)
        {
            Size = size;
            Modified = modified;
            _dateText = null;
            Raise("Size");
            Raise("SizeText");
            Raise("Modified");
            Raise("DateText");
        }

        private void Raise(string prop)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null)
                h(this, new PropertyChangedEventArgs(prop));
        }

        private static Transform Frozen(Transform t)
        {
            t.Freeze();
            return t;
        }

        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>Lista plana observavel com insercao/remocao em bloco (usa Reset para blocos grandes).</summary>
    internal sealed class FlatTree : ObservableCollection<FsNode>
    {
        public const int BulkThreshold = 150;

        public bool WillReset(int count)
        {
            return count >= BulkThreshold;
        }

        public void InsertRangeAt(int index, IList<FsNode> items)
        {
            if (items.Count == 0)
                return;

            if (items.Count < BulkThreshold)
            {
                for (int i = 0; i < items.Count; i++)
                    Insert(index + i, items[i]);
                return;
            }

            for (int i = 0; i < items.Count; i++)
                Items.Insert(index + i, items[i]);
            RaiseReset();
        }

        public void RemoveRangeAt(int index, int count)
        {
            if (count <= 0)
                return;

            if (count < BulkThreshold)
            {
                for (int i = 0; i < count; i++)
                    RemoveAt(index);
                return;
            }

            ((List<FsNode>)Items).RemoveRange(index, count);
            RaiseReset();
        }

        public void ReplaceAll(IList<FsNode> items)
        {
            Items.Clear();
            foreach (FsNode n in items)
                Items.Add(n);
            RaiseReset();
        }

        private void RaiseReset()
        {
            OnPropertyChanged(new PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    internal sealed class ScanResult
    {
        public readonly List<FsNode> Items = new List<FsNode>();
        public string Error;
    }

    /// <summary>Enumeracao de pastas (roda fora da thread de UI).</summary>
    internal static class Scanner
    {
        public static ScanResult ScanDir(string dir, bool showHidden, SortKey key, bool desc)
        {
            var result = new ScanResult();
            try
            {
                var di = new DirectoryInfo(dir);
                foreach (FileSystemInfo info in di.EnumerateFileSystemInfos())
                {
                    try
                    {
                        FileAttributes attrs = info.Attributes;
                        bool hidden = (attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                        if (hidden && !showHidden)
                            continue;
                        result.Items.Add(FsNode.FromInfo(info, attrs));
                    }
                    catch
                    {
                        // item que sumiu durante a enumeracao
                    }
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }

            Sort(result.Items, key, desc);
            return result;
        }

        public static void Sort(List<FsNode> items, SortKey key, bool desc)
        {
            items.Sort((a, b) =>
            {
                if (a.IsDirectory != b.IsDirectory)
                    return a.IsDirectory ? -1 : 1;

                int r = 0;
                switch (key)
                {
                    case SortKey.Size:
                        r = a.Size.CompareTo(b.Size);
                        break;
                    case SortKey.Date:
                        r = a.Modified.CompareTo(b.Modified);
                        break;
                    case SortKey.Type:
                        r = string.Compare(Path.GetExtension(a.Name), Path.GetExtension(b.Name), StringComparison.OrdinalIgnoreCase);
                        break;
                }

                if (r == 0)
                    r = Native.StrCmpLogicalW(a.Name, b.Name);
                return desc ? -r : r;
            });
        }

        /// <summary>Busca recursiva por nome (em largura), com limite de resultados.</summary>
        public static List<FsNode> Search(string root, string text, bool showHidden, int max, CancellationToken ct)
        {
            var found = new List<FsNode>();
            var queue = new Queue<string>();
            queue.Enqueue(root);
            string rootPrefix = root.TrimEnd('\\') + "\\";

            while (queue.Count > 0 && found.Count < max)
            {
                ct.ThrowIfCancellationRequested();
                string dir = queue.Dequeue();
                IEnumerable<FileSystemInfo> entries;
                try
                {
                    entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList();
                }
                catch
                {
                    continue;
                }

                foreach (FileSystemInfo info in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    FileAttributes attrs;
                    try
                    {
                        attrs = info.Attributes;
                    }
                    catch
                    {
                        continue;
                    }

                    bool hidden = (attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                    if (hidden && !showHidden)
                        continue;

                    bool isDir = (attrs & FileAttributes.Directory) != 0;
                    bool isLink = (attrs & FileAttributes.ReparsePoint) != 0;

                    if (info.Name.IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0)
                    {
                        FsNode n = FsNode.FromInfo(info, attrs);
                        n.NoChevron = true;
                        string parent = Path.GetDirectoryName(info.FullName) ?? string.Empty;
                        n.SubText = parent.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
                            ? parent.Substring(rootPrefix.Length)
                            : string.Empty;
                        found.Add(n);
                        if (found.Count >= max)
                            break;
                    }

                    if (isDir && !isLink)
                        queue.Enqueue(info.FullName);
                }
            }

            return found;
        }

        /// <summary>Soma recursiva do tamanho de uma pasta (cancelavel).</summary>
        public static long FolderSize(string dir, CancellationToken ct, ref long files, ref long folders)
        {
            long total = 0;
            var stack = new Stack<string>();
            stack.Push(dir);

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string d = stack.Pop();
                try
                {
                    foreach (FileSystemInfo info in new DirectoryInfo(d).EnumerateFileSystemInfos())
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            if ((info.Attributes & FileAttributes.Directory) != 0)
                            {
                                folders++;
                                if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
                                    stack.Push(info.FullName);
                            }
                            else
                            {
                                files++;
                                total += ((FileInfo)info).Length;
                            }
                        }
                        catch
                        {
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                }
            }

            return total;
        }
    }
}
