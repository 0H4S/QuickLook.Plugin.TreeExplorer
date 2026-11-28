using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using QuickLook.Plugin.TreeExplorer.Model;

namespace QuickLook.Plugin.TreeExplorer.Services
{
    /// <summary>Operacoes de leitura e edicao em arquivos .zip sem manter handles abertos.</summary>
    internal static class ZipArchiveService
    {
        public static bool IsZipFile(string path)
        {
            return !string.IsNullOrEmpty(path)
                && string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase)
                && File.Exists(path);
        }

        public static string NormalizeEntryPath(string entryPath)
        {
            if (string.IsNullOrEmpty(entryPath))
                return string.Empty;
            return entryPath.Replace('\\', '/').Trim('/');
        }

        public static string CombineEntry(string dir, string name)
        {
            string d = NormalizeEntryPath(dir);
            string n = NormalizeEntryPath(name);
            return string.IsNullOrEmpty(d) ? n : d + "/" + n;
        }

        public static string ParentEntryPath(string entryPath)
        {
            string norm = NormalizeEntryPath(entryPath);
            int idx = norm.LastIndexOf('/');
            return idx < 0 ? string.Empty : norm.Substring(0, idx);
        }

        public static string EntryFullPath(string zipPath, string entryPath)
        {
            string norm = NormalizeEntryPath(entryPath);
            if (string.IsNullOrEmpty(norm))
                return zipPath;
            return zipPath.TrimEnd('\\', '/') + "\\" + norm.Replace('/', '\\');
        }

        public static FsNode CreateRoot(string zipPath)
        {
            DateTime mod = DateTime.MinValue;
            long size = -1;
            try
            {
                var fi = new FileInfo(zipPath);
                mod = fi.LastWriteTime;
                size = fi.Length;
            }
            catch
            {
            }

            return new FsNode
            {
                FullPath = zipPath,
                ArchivePath = zipPath,
                EntryPath = string.Empty,
                Name = Path.GetFileName(zipPath),
                IsDirectory = true,
                IsRoot = true,
                IsArchiveEntry = true,
                Size = size,
                Modified = mod,
                Depth = 0
            };
        }

        public static ScanResult ScanDir(string zipPath, string dirEntryPath, SortKey key, bool desc)
        {
            var result = new ScanResult();
            string prefix = NormalizeEntryPath(dirEntryPath);
            string prefixSlash = string.IsNullOrEmpty(prefix) ? string.Empty : prefix + "/";
            var map = new Dictionary<string, FsNode>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using (var zip = ZipFile.OpenRead(zipPath))
                {
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        string raw = entry.FullName;
                        bool explicitDir = raw.EndsWith("/", StringComparison.Ordinal) || raw.EndsWith("\\", StringComparison.Ordinal);
                        string norm = NormalizeEntryPath(raw);
                        if (string.IsNullOrEmpty(norm))
                            continue;

                        if (!string.IsNullOrEmpty(prefixSlash))
                        {
                            if (!norm.StartsWith(prefixSlash, StringComparison.OrdinalIgnoreCase))
                                continue;
                            norm = norm.Substring(prefixSlash.Length);
                        }

                        if (string.IsNullOrEmpty(norm))
                            continue;

                        int slash = norm.IndexOf('/');
                        if (slash >= 0 || explicitDir)
                        {
                            string folderName = slash >= 0 ? norm.Substring(0, slash) : norm;
                            if (string.IsNullOrEmpty(folderName))
                                continue;

                            FsNode existing;
                            DateTime dt = entry.LastWriteTime.LocalDateTime;
                            if (!map.TryGetValue(folderName, out existing))
                            {
                                string ep = CombineEntry(prefix, folderName);
                                existing = new FsNode
                                {
                                    FullPath = EntryFullPath(zipPath, ep),
                                    ArchivePath = zipPath,
                                    EntryPath = ep,
                                    Name = folderName,
                                    IsDirectory = true,
                                    IsArchiveEntry = true,
                                    Modified = dt
                                };
                                map[folderName] = existing;
                            }
                            else if (dt > existing.Modified)
                            {
                                existing.Modified = dt;
                            }
                        }
                        else
                        {
                            string ep = CombineEntry(prefix, norm);
                            map[norm] = new FsNode
                            {
                                FullPath = EntryFullPath(zipPath, ep),
                                ArchivePath = zipPath,
                                EntryPath = ep,
                                Name = norm,
                                IsDirectory = false,
                                IsArchiveEntry = true,
                                Size = entry.Length,
                                Modified = entry.LastWriteTime.LocalDateTime
                            };
                        }
                    }
                }

                result.Items.AddRange(map.Values);
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }

            Scanner.Sort(result.Items, key, desc);
            return result;
        }

        public static List<FsNode> Search(string zipPath, string text, int max, CancellationToken ct)
        {
            var found = new List<FsNode>();
            var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (var zip = ZipFile.OpenRead(zipPath))
            {
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string raw = entry.FullName;
                    bool explicitDir = raw.EndsWith("/", StringComparison.Ordinal) || raw.EndsWith("\\", StringComparison.Ordinal);
                    string norm = NormalizeEntryPath(raw);
                    if (string.IsNullOrEmpty(norm))
                        continue;

                    string[] parts = norm.Split('/');
                    string acc = string.Empty;
                    for (int i = 0; i < parts.Length - 1; i++)
                    {
                        acc = string.IsNullOrEmpty(acc) ? parts[i] : acc + "/" + parts[i];
                        if (seenDirs.Add(acc) && parts[i].IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0)
                        {
                            found.Add(new FsNode
                            {
                                FullPath = EntryFullPath(zipPath, acc),
                                ArchivePath = zipPath,
                                EntryPath = acc,
                                Name = parts[i],
                                IsDirectory = true,
                                IsArchiveEntry = true,
                                NoChevron = true,
                                SubText = ParentEntryPath(acc).Replace('/', '\\'),
                                Modified = entry.LastWriteTime.LocalDateTime
                            });
                            if (found.Count >= max)
                                return found;
                        }
                    }

                    string leaf = parts[parts.Length - 1];
                    if (explicitDir)
                    {
                        if (seenDirs.Add(norm) && leaf.IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0)
                        {
                            found.Add(new FsNode
                            {
                                FullPath = EntryFullPath(zipPath, norm),
                                ArchivePath = zipPath,
                                EntryPath = norm,
                                Name = leaf,
                                IsDirectory = true,
                                IsArchiveEntry = true,
                                NoChevron = true,
                                SubText = ParentEntryPath(norm).Replace('/', '\\'),
                                Modified = entry.LastWriteTime.LocalDateTime
                            });
                        }
                    }
                    else if (leaf.IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0)
                    {
                        found.Add(new FsNode
                        {
                            FullPath = EntryFullPath(zipPath, norm),
                            ArchivePath = zipPath,
                            EntryPath = norm,
                            Name = leaf,
                            IsDirectory = false,
                            IsArchiveEntry = true,
                            NoChevron = true,
                            SubText = ParentEntryPath(norm).Replace('/', '\\'),
                            Size = entry.Length,
                            Modified = entry.LastWriteTime.LocalDateTime
                        });
                    }

                    if (found.Count >= max)
                        break;
                }
            }

            return found;
        }

        public static string ExtractEntryToTemp(string zipPath, string entryPath, string tempSessionDir)
        {
            string norm = NormalizeEntryPath(entryPath);
            if (string.IsNullOrEmpty(norm))
                return null;

            Directory.CreateDirectory(tempSessionDir);
            string baseFull = Path.GetFullPath(tempSessionDir).TrimEnd('\\') + "\\";
            string target = Path.GetFullPath(Path.Combine(tempSessionDir, norm.Replace('/', '\\')));
            if (!target.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Invalid archive entry path.");

            using (var zip = ZipFile.OpenRead(zipPath))
            {
                ZipArchiveEntry entry = zip.Entries.FirstOrDefault(e =>
                    string.Equals(NormalizeEntryPath(e.FullName), norm, StringComparison.OrdinalIgnoreCase) &&
                    !e.FullName.EndsWith("/", StringComparison.Ordinal) &&
                    !e.FullName.EndsWith("\\", StringComparison.Ordinal));

                if (entry == null)
                    return null;

                Directory.CreateDirectory(Path.GetDirectoryName(target));
                entry.ExtractToFile(target, true);
                return target;
            }
        }

        public static List<string> ExtractEntriesToFolder(string zipPath, IList<string> entryPaths, IList<bool> isDirs, string destDir)
        {
            Directory.CreateDirectory(destDir);
            string destFull = Path.GetFullPath(destDir).TrimEnd('\\') + "\\";
            var topOutputs = new List<string>();
            var seenTop = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (var zip = ZipFile.OpenRead(zipPath))
            {
                for (int i = 0; i < entryPaths.Count; i++)
                {
                    string ep = NormalizeEntryPath(entryPaths[i]);
                    bool isDir = isDirs[i];
                    if (string.IsNullOrEmpty(ep))
                    {
                        foreach (ZipArchiveEntry entry in zip.Entries)
                            ExtractSafe(entry, entry.FullName, destDir, destFull);
                        continue;
                    }

                    string parent = ParentEntryPath(ep);
                    string prefixStrip = string.IsNullOrEmpty(parent) ? string.Empty : parent + "/";
                    string topName = ep.Substring(prefixStrip.Length);
                    string topPath = Path.GetFullPath(Path.Combine(destDir, topName.Replace('/', '\\')));

                    if (isDir)
                    {
                        if (topPath.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                        {
                            Directory.CreateDirectory(topPath);
                            if (seenTop.Add(topPath))
                                topOutputs.Add(topPath);
                        }

                        string matchPrefix = ep + "/";
                        foreach (ZipArchiveEntry entry in zip.Entries)
                        {
                            string norm = NormalizeEntryPath(entry.FullName);
                            if (norm.StartsWith(matchPrefix, StringComparison.OrdinalIgnoreCase))
                            {
                                string rel = norm.Substring(prefixStrip.Length);
                                bool entryIsDir = entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                                                  entry.FullName.EndsWith("\\", StringComparison.Ordinal);
                                ExtractSafe(entry, entryIsDir ? rel + "/" : rel, destDir, destFull);
                            }
                        }
                    }
                    else
                    {
                        ZipArchiveEntry entry = zip.Entries.FirstOrDefault(e =>
                            string.Equals(NormalizeEntryPath(e.FullName), ep, StringComparison.OrdinalIgnoreCase) &&
                            !e.FullName.EndsWith("/", StringComparison.Ordinal) &&
                            !e.FullName.EndsWith("\\", StringComparison.Ordinal));
                        if (entry != null)
                        {
                            string rel = ep.Substring(prefixStrip.Length);
                            string outFile = ExtractSafe(entry, rel, destDir, destFull);
                            if (outFile != null && seenTop.Add(outFile))
                                topOutputs.Add(outFile);
                        }
                    }
                }
            }

            return topOutputs;
        }

        private static string ExtractSafe(ZipArchiveEntry entry, string relPath, string destDir, string destFull)
        {
            bool isDir = relPath.EndsWith("/", StringComparison.Ordinal) || relPath.EndsWith("\\", StringComparison.Ordinal);
            string cleanRel = relPath.Replace('/', '\\').Trim('\\');
            if (string.IsNullOrEmpty(cleanRel))
                return null;

            string target = Path.GetFullPath(Path.Combine(destDir, cleanRel));
            if (!target.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                return null;

            if (isDir)
            {
                Directory.CreateDirectory(target);
                return target;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target));
            entry.ExtractToFile(target, true);
            return target;
        }

        public static void UpdateEntryFromFile(string zipPath, string entryPath, string sourceFilePath)
        {
            string norm = NormalizeEntryPath(entryPath);
            if (string.IsNullOrEmpty(norm) || !File.Exists(sourceFilePath))
                return;

            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update))
            {
                foreach (ZipArchiveEntry old in zip.Entries.Where(e =>
                    string.Equals(NormalizeEntryPath(e.FullName), norm, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    old.Delete();
                }

                zip.CreateEntryFromFile(sourceFilePath, norm, CompressionLevel.Optimal);
            }
        }

        public static string AddPaths(string zipPath, string targetEntryDir, string[] sourcePaths)
        {
            string targetDir = NormalizeEntryPath(targetEntryDir);
            string firstAdded = null;

            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update))
            {
                var existing = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    string k = NormalizeEntryPath(e.FullName);
                    if (!string.IsNullOrEmpty(k) && !existing.ContainsKey(k))
                        existing[k] = e;
                }

                foreach (string src in sourcePaths)
                {
                    if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(zipPath), StringComparison.OrdinalIgnoreCase))
                        continue;

                    string name = Path.GetFileName(src.TrimEnd('\\', '/'));
                    if (string.IsNullOrEmpty(name))
                        continue;

                    string entryBase = CombineEntry(targetDir, name);
                    if (firstAdded == null)
                        firstAdded = entryBase;

                    if (Directory.Exists(src))
                    {
                        AddDirectoryRecursive(zip, existing, src, entryBase);
                    }
                    else if (File.Exists(src))
                    {
                        ReplaceOrAddFile(zip, existing, src, entryBase);
                    }
                }
            }

            return firstAdded;
        }

        private static void AddDirectoryRecursive(ZipArchive zip, Dictionary<string, ZipArchiveEntry> existing, string dir, string entryBase)
        {
            ZipArchiveEntry oldDir;
            if (!existing.TryGetValue(entryBase, out oldDir))
            {
                var created = zip.CreateEntry(entryBase + "/");
                existing[entryBase] = created;
            }

            try
            {
                foreach (string file in Directory.GetFiles(dir))
                    ReplaceOrAddFile(zip, existing, file, entryBase + "/" + Path.GetFileName(file));

                foreach (string sub in Directory.GetDirectories(dir))
                    AddDirectoryRecursive(zip, existing, sub, entryBase + "/" + Path.GetFileName(sub));
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static void ReplaceOrAddFile(ZipArchive zip, Dictionary<string, ZipArchiveEntry> existing, string file, string entryPath)
        {
            ZipArchiveEntry old;
            if (existing.TryGetValue(entryPath, out old))
            {
                old.Delete();
                existing.Remove(entryPath);
            }

            try
            {
                ZipArchiveEntry added = zip.CreateEntryFromFile(file, entryPath, CompressionLevel.Optimal);
                existing[entryPath] = added;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        public static string UniqueEntryName(ZipArchive zip, string parentDir, string baseName, bool isFile)
        {
            string prefix = NormalizeEntryPath(parentDir);
            string prefixSlash = string.IsNullOrEmpty(prefix) ? string.Empty : prefix + "/";
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (ZipArchiveEntry e in zip.Entries)
            {
                string norm = NormalizeEntryPath(e.FullName);
                if (!string.IsNullOrEmpty(prefixSlash))
                {
                    if (!norm.StartsWith(prefixSlash, StringComparison.OrdinalIgnoreCase))
                        continue;
                    norm = norm.Substring(prefixSlash.Length);
                }
                if (string.IsNullOrEmpty(norm))
                    continue;
                int slash = norm.IndexOf('/');
                names.Add(slash >= 0 ? norm.Substring(0, slash) : norm);
            }

            string ext = isFile ? Path.GetExtension(baseName) : string.Empty;
            string stem = isFile ? Path.GetFileNameWithoutExtension(baseName) : baseName;
            string candidate = baseName;
            int i = 2;
            while (names.Contains(candidate))
            {
                candidate = stem + " (" + i + ")" + ext;
                i++;
            }
            return candidate;
        }

        public static string CreateFolder(string zipPath, string parentDir, string baseName)
        {
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update))
            {
                string name = UniqueEntryName(zip, parentDir, baseName, false);
                string ep = CombineEntry(parentDir, name);
                zip.CreateEntry(ep + "/");
                return ep;
            }
        }

        public static string CreateFile(string zipPath, string parentDir, string baseName)
        {
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update))
            {
                string name = UniqueEntryName(zip, parentDir, baseName, true);
                string ep = CombineEntry(parentDir, name);
                ZipArchiveEntry entry = zip.CreateEntry(ep, CompressionLevel.Optimal);
                using (entry.Open())
                {
                }
                return ep;
            }
        }

        public static void DeleteEntries(string zipPath, IList<string> entryPaths, IList<bool> isDirs)
        {
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update))
            {
                var toDelete = new HashSet<ZipArchiveEntry>();
                for (int i = 0; i < entryPaths.Count; i++)
                {
                    string ep = NormalizeEntryPath(entryPaths[i]);
                    if (string.IsNullOrEmpty(ep))
                        continue;

                    string dirPrefix = ep + "/";
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        string norm = NormalizeEntryPath(e.FullName);
                        if (string.Equals(norm, ep, StringComparison.OrdinalIgnoreCase) ||
                            (isDirs[i] && norm.StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase)))
                        {
                            toDelete.Add(e);
                        }
                    }
                }

                foreach (ZipArchiveEntry e in toDelete.ToList())
                    e.Delete();
            }
        }

        public static string RenameEntry(string zipPath, string entryPath, bool isDir, string newName)
        {
            string oldEp = NormalizeEntryPath(entryPath);
            string parent = ParentEntryPath(oldEp);
            string newEp = CombineEntry(parent, newName);

            if (string.Equals(oldEp, newEp, StringComparison.Ordinal))
                return oldEp;

            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update))
            {
                bool caseOnly = string.Equals(oldEp, newEp, StringComparison.OrdinalIgnoreCase);
                if (!caseOnly)
                {
                    string checkPrefix = newEp + "/";
                    bool collision = zip.Entries.Any(e =>
                    {
                        string n = NormalizeEntryPath(e.FullName);
                        return string.Equals(n, newEp, StringComparison.OrdinalIgnoreCase) ||
                               n.StartsWith(checkPrefix, StringComparison.OrdinalIgnoreCase);
                    });
                    if (collision)
                        throw new IOException(Loc.T("Já existe um item com esse nome nesta pasta.", "An item with that name already exists in this folder."));
                }

                string oldPrefix = oldEp + "/";
                var affected = zip.Entries.Where(e =>
                {
                    string n = NormalizeEntryPath(e.FullName);
                    return string.Equals(n, oldEp, StringComparison.OrdinalIgnoreCase) ||
                           (isDir && n.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase));
                }).ToList();

                var cloned = new List<Tuple<string, byte[], DateTimeOffset, bool>>();
                foreach (ZipArchiveEntry e in affected)
                {
                    bool entryDir = e.FullName.EndsWith("/", StringComparison.Ordinal) || e.FullName.EndsWith("\\", StringComparison.Ordinal);
                    string n = NormalizeEntryPath(e.FullName);
                    string suffix = n.Length > oldEp.Length ? n.Substring(oldEp.Length) : string.Empty;
                    string targetName = newEp + suffix + (entryDir ? "/" : string.Empty);

                    byte[] bytes = null;
                    if (!entryDir)
                    {
                        using (var ms = new MemoryStream())
                        using (var es = e.Open())
                        {
                            es.CopyTo(ms);
                            bytes = ms.ToArray();
                        }
                    }

                    cloned.Add(Tuple.Create(targetName, bytes, e.LastWriteTime, entryDir));
                }

                foreach (ZipArchiveEntry e in affected)
                    e.Delete();

                foreach (var item in cloned)
                {
                    ZipArchiveEntry ne = zip.CreateEntry(item.Item1, CompressionLevel.Optimal);
                    ne.LastWriteTime = item.Item3;
                    if (!item.Item4 && item.Item2 != null)
                    {
                        using (Stream s = ne.Open())
                            s.Write(item.Item2, 0, item.Item2.Length);
                    }
                }
            }

            return newEp;
        }

        public static string DuplicateEntries(string zipPath, IList<string> entryPaths, IList<bool> isDirs)
        {
            string first = null;
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update))
            {
                for (int i = 0; i < entryPaths.Count; i++)
                {
                    string ep = NormalizeEntryPath(entryPaths[i]);
                    if (string.IsNullOrEmpty(ep))
                        continue;

                    string parent = ParentEntryPath(ep);
                    string oldName = Path.GetFileName(ep);
                    string newName = UniqueEntryName(zip, parent, oldName, !isDirs[i]);
                    string newEp = CombineEntry(parent, newName);
                    if (first == null)
                        first = newEp;

                    string oldPrefix = ep + "/";
                    var matching = zip.Entries.Where(e =>
                    {
                        string n = NormalizeEntryPath(e.FullName);
                        return string.Equals(n, ep, StringComparison.OrdinalIgnoreCase) ||
                               (isDirs[i] && n.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase));
                    }).ToList();

                    foreach (ZipArchiveEntry e in matching)
                    {
                        bool entryDir = e.FullName.EndsWith("/", StringComparison.Ordinal) || e.FullName.EndsWith("\\", StringComparison.Ordinal);
                        string n = NormalizeEntryPath(e.FullName);
                        string suffix = n.Length > ep.Length ? n.Substring(ep.Length) : string.Empty;
                        string targetName = newEp + suffix + (entryDir ? "/" : string.Empty);

                        byte[] data = null;
                        if (!entryDir)
                        {
                            using (var ms = new MemoryStream())
                            using (var es = e.Open())
                            {
                                es.CopyTo(ms);
                                data = ms.ToArray();
                            }
                        }

                        ZipArchiveEntry ne = zip.CreateEntry(targetName, CompressionLevel.Optimal);
                        ne.LastWriteTime = e.LastWriteTime;
                        if (!entryDir && data != null)
                        {
                            using (Stream s = ne.Open())
                                s.Write(data, 0, data.Length);
                        }
                    }
                }
            }

            return first;
        }
    }
}