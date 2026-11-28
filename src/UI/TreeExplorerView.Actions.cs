using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using QuickLook.Plugin.TreeExplorer.Interop;
using QuickLook.Plugin.TreeExplorer.Model;
using QuickLook.Plugin.TreeExplorer.Services;

namespace QuickLook.Plugin.TreeExplorer.UI
{
    internal sealed partial class TreeExplorerView
    {
        private TextBox _renameBox;
        private FsNode _renameNode;
        private FrameworkElement _renameText;

        private void HookListEvents()
        {
            _list.SelectionChanged += (s, e) =>
            {
                if (_updateDepth == 0)
                    OnSelectionChanged();
            };
            _list.PreviewKeyDown += OnListKeyDown;
            _list.ContextMenuOpening += (s, e) =>
            {
                e.Handled = true;
                ShowContextMenu();
            };
            _list.PreviewMouseRightButtonDown += OnListRightClick;
            HookDragDrop();
        }

        private FsNode NodeFrom(object source)
        {
            var d = source as DependencyObject;
            if (d == null)
                return null;
            ListBoxItem item = Ui.FindAncestor<ListBoxItem>(d);
            return item == null ? null : _list.ItemContainerGenerator.ItemFromContainer(item) as FsNode;
        }

        // ================================================================== teclado

        private void OnViewPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11)
            {
                QuickLookBridge.ToggleFullscreen();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (_renameBox != null || Keyboard.FocusedElement is TextBox || _preview.IsEditorFocused)
                    return; // o proprio campo de texto/editor trata

                if (_searchMode)
                {
                    _search.Text = string.Empty;
                    e.Handled = true;
                    return;
                }

                Window w = GetWin();
                if (w != null)
                    w.Close();
                e.Handled = true;
            }
        }

        private void OnListKeyDown(object sender, KeyEventArgs e)
        {
            if (_renameBox != null || _busy)
                return;

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            FsNode one = SingleSelected();

            switch (key)
            {
                case Key.F2:
                    BeginRename(one);
                    break;
                case Key.Delete:
                    Fire(() => DeleteAsync(shift));
                    break;
                case Key.C when ctrl && shift:
                    CopyPathToClipboard(true);
                    break;
                case Key.C when ctrl:
                    CopySelected(false);
                    break;
                case Key.X when ctrl:
                    CopySelected(true);
                    break;
                case Key.V when ctrl:
                    Fire(() => PasteAsync(null));
                    break;
                case Key.D when ctrl:
                    Fire(DuplicateAsync);
                    break;
                case Key.N when ctrl && shift:
                    Fire(() => NewItemAsync(true));
                    break;
                case Key.F when ctrl:
                    _search.Focus();
                    _search.SelectAll();
                    break;
                case Key.F5:
                    Fire(ReloadAsync);
                    break;
                case Key.Enter:
                    if (alt)
                        ShowProperties();
                    else
                        Fire(OpenSelectedAsync);
                    break;
                case Key.Right:
                    if (one != null && one.IsDirectory && !_searchMode)
                    {
                        if (!one.IsExpanded)
                        {
                            FsNode n = one;
                            Fire(() => ToggleAsync(n));
                        }
                        else
                        {
                            int i = _flat.IndexOf(one);
                            if (i >= 0 && i + 1 < _flat.Count && _flat[i + 1].Depth > one.Depth)
                                SelectOnly(_flat[i + 1]);
                        }
                    }
                    break;
                case Key.Left:
                    if (one != null && !_searchMode)
                    {
                        if (one.IsDirectory && one.IsExpanded && !one.IsRoot)
                            CollapseCore(one);
                        else if (one.Parent != null)
                            SelectOnly(one.Parent);
                    }
                    break;
                case Key.Back:
                    if (one != null && one.Parent != null)
                        SelectOnly(one.Parent);
                    break;
                default:
                    return; // teclas nao tratadas seguem o fluxo normal da lista
            }

            e.Handled = true;
        }

        // ================================================================== abrir

        private async Task OpenSelectedAsync()
        {
            List<FsNode> nodes = SelectedNodes();
            if (nodes.Count == 0)
                return;

            if (nodes.Count == 1)
            {
                await OpenNodeAsync(nodes[0]);
                return;
            }

            foreach (FsNode n in nodes.Where(x => !x.IsDirectory).Take(10))
                OpenPath(n.FullPath);
        }

                private async Task OpenNodeAsync(FsNode node)
        {
            if (node == null)
                return;

            if (node.IsDirectory)
            {
                if (_searchMode)
                    await RevealFromSearchAsync(node.FullPath);
                else
                    await ToggleAsync(node);
                return;
            }

            if (_isZip)
            {
                try
                {
                    string tmp = await Task.Run(() => ZipArchiveService.ExtractEntryToTemp(_rootPath, node.EntryPath, EnsureZipTempDir()));
                    if (!string.IsNullOrEmpty(tmp))
                        OpenPath(tmp);
                }
                catch (Exception ex)
                {
                    ShowError(ex.Message);
                }
                return;
            }

            if (ZipArchiveService.IsZipFile(node.FullPath))
            {
                await OpenZipAsRootAsync(node.FullPath, null);
                return;
            }

            OpenPath(node.FullPath);
        }

        private void OpenPath(string path)
        {
            try
            {
                ShellOps.Open(path);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        private void ShowProperties()
        {
            FsNode n = SelectedNodes().FirstOrDefault();
            if (n != null)
                ShellOps.ShowProperties(Hwnd(), n.FullPath);
        }

        // ================================================================== copiar / recortar / colar

        internal static List<string> Normalize(IEnumerable<string> paths)
        {
            List<string> items = paths
                .GroupBy(PathKey, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(p => PathKey(p).Length)
                .ToList();

            var result = new List<string>();
            foreach (string p in items)
            {
                string kp = PathKey(p);
                if (!result.Any(r => kp.StartsWith(PathKey(r) + "\\", StringComparison.OrdinalIgnoreCase)))
                    result.Add(p);
            }
            return result;
        }

                private void CopySelected(bool cut)
        {
            if (_busy)
                return;

            if (_isZip)
            {
                List<FsNode> zipNodes = SelectedNodes().Where(n => !n.IsRoot).ToList();
                if (zipNodes.Count == 0)
                    return;

                try
                {
                    string batch = Path.Combine(EnsureZipTempDir(), "clip_" + Guid.NewGuid().ToString("N"));
                    List<string> extracted = ZipArchiveService.ExtractEntriesToFolder(
                        _rootPath,
                        zipNodes.Select(n => n.EntryPath).ToList(),
                        zipNodes.Select(n => n.IsDirectory).ToList(),
                        batch);
                    if (extracted.Count > 0)
                    {
                        ClipboardFiles.SetFiles(extracted, false);
                        SetStatusMessage(string.Format(Loc.T("{0} item(ns) copiado(s) do ZIP — use Ctrl+V para colar", "{0} item(s) copied from ZIP — press Ctrl+V to paste"), extracted.Count));
                    }
                }
                catch (Exception ex)
                {
                    ShowError(ex.Message);
                }
                return;
            }

            List<FsNode> nodes = SelectedNodes();
            if (cut)
                nodes = nodes.Where(n => !n.IsRoot).ToList();
            if (nodes.Count == 0)
                return;

            List<string> paths = Normalize(nodes.Select(n => n.FullPath));
            try
            {
                ClipboardFiles.SetFiles(paths, cut);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
                return;
            }

            ClearCutMarks();
            if (cut)
            {
                foreach (string p in paths)
                    _cutPaths.Add(p);
                foreach (FsNode n in _flat)
                    n.IsCut = _cutPaths.Contains(n.FullPath);
            }

            SetStatusMessage(string.Format(
                cut ? Loc.T("{0} item(ns) recortado(s) — use Ctrl+V para mover", "{0} item(s) cut — press Ctrl+V to move")
                    : Loc.T("{0} item(ns) copiado(s) — use Ctrl+V para colar", "{0} item(s) copied — press Ctrl+V to paste"),
                paths.Count));
        }

        private void ClearCutMarks()
        {
            if (_cutPaths.Count == 0)
                return;
            _cutPaths.Clear();
            foreach (FsNode n in _flat)
                n.IsCut = false;
        }

        private string PasteTargetDir()
        {
            if (_searchMode)
                return PathKey(_rootPath) + "\\";

            List<FsNode> sel = SelectedNodes();
            if (sel.Count == 0)
                return _rootPath;

            FsNode n = sel[0];
            return n.IsDirectory ? n.FullPath : Path.GetDirectoryName(n.FullPath);
        }

                private async Task PasteAsync(string targetDir)
        {
            if (_busy)
                return;

            List<string> files;
            bool cut;
            if (!ClipboardFiles.TryGetFiles(out files, out cut))
            {
                SetStatusMessage(Loc.T("A área de transferência não contém arquivos.", "The clipboard does not contain files."));
                return;
            }

            string[] existing = files.Where(f => File.Exists(f) || Directory.Exists(f)).ToArray();
            if (existing.Length == 0)
                return;

            if (_isZip)
            {
                string targetEntry = targetDir ?? ZipTargetEntryDir();
                await AddToZipAsync(existing, targetEntry);
                return;
            }

            string dest = targetDir ?? PasteTargetDir();
            if (string.IsNullOrEmpty(dest))
                return;

            await TransferAsync(existing, dest, !cut);

            if (cut)
            {
                ClipboardFiles.Clear();
                ClearCutMarks();
            }
        }

        private string ZipTargetEntryDir()
        {
            if (_searchMode)
                return string.Empty;
            FsNode sel = SelectedNodes().FirstOrDefault();
            if (sel == null || sel.IsRoot)
                return string.Empty;
            return sel.IsDirectory ? (sel.EntryPath ?? string.Empty) : ZipArchiveService.ParentEntryPath(sel.EntryPath);
        }

        private async Task AddToZipAsync(string[] items, string targetEntryDir)
        {
            if (_busy || items == null || items.Length == 0)
                return;

            SetBusy(true, Loc.T("Adicionando ao ZIP…", "Adding to ZIP…"));
            _preview.Release();
            string addedEntry = null;
            try
            {
                addedEntry = await Task.Run(() => ZipArchiveService.AddPaths(_rootPath, targetEntryDir, items));
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false, null);
            }

            await ReloadAsync();
            if (!string.IsNullOrEmpty(addedEntry) && !_searchMode)
                await RevealAsync(ZipArchiveService.EntryFullPath(_rootPath, addedEntry));
        }

        private async Task TransferAsync(string[] paths, string destDir, bool copy)
        {
            if (_busy || paths.Length == 0)
                return;

            string destKey = PathKey(destDir);
            bool sameFolder = paths.All(p => string.Equals(PathKey(Path.GetDirectoryName(p) ?? string.Empty), destKey, StringComparison.OrdinalIgnoreCase));
            if (!copy && sameFolder)
                return; // mover para a mesma pasta: nada a fazer

            var dirs = paths.Select(p => Path.GetDirectoryName(p)).Where(d => d != null).ToList();
            dirs.Add(destDir);

            string label = copy ? Loc.T("Copiando…", "Copying…") : Loc.T("Movendo…", "Moving…");
            await RunOpAsync(label, h => copy ? ShellOps.Copy(h, paths, destDir, sameFolder) : ShellOps.Move(h, paths, destDir), dirs);

            // mostra o resultado na arvore
            string firstResult = paths
                .Select(p => Path.Combine(destDir, Path.GetFileName(PathKey(p))))
                .FirstOrDefault(p => File.Exists(p) || Directory.Exists(p));
            if (firstResult != null)
            {
                if (_searchMode)
                    return;
                await RevealAsync(firstResult);
            }
        }

        /// <summary>
        /// Executa uma operacao do shell (com progresso/conflitos nativos) fora da UI,
        /// liberando antes o preview (para soltar handles de arquivo) e atualizando as pastas depois.
        /// </summary>
        private async Task RunOpAsync(string label, Func<IntPtr, bool> work, IEnumerable<string> refreshDirs)
        {
            if (_busy)
                return;

            SetBusy(true, label);
            _preview.Release();
            _opActive = true;
            IntPtr hwnd = Hwnd();
            List<string> dirs = refreshDirs.ToList();

            try
            {
                await ShellOps.RunSta(() => work(hwnd));
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                _opActive = false;
            }

            try
            {
                await RefreshDirsAsync(dirs);
            }
            finally
            {
                _dirty.Clear();
                SetBusy(false, null);
            }

            if (!_disposed)
                _preview.ShowSelection(SelectedNodes(), true);
        }

        // ================================================================== excluir

        private async Task DeleteAsync(bool permanent)
        {
            if (_busy)
                return;

            List<FsNode> nodes = SelectedNodes().Where(n => !n.IsRoot).ToList();
            if (nodes.Count == 0)
                return;

            if (_isZip)
            {
                string msg = string.Format(Loc.T("Excluir {0} item(ns) permanentemente do ZIP?", "Permanently delete {0} item(s) from ZIP?"), nodes.Count);
                Window w = GetWin();
                MessageBoxResult r = w != null
                    ? MessageBox.Show(w, msg, "TreeExplorer", MessageBoxButton.YesNo, MessageBoxImage.Question)
                    : MessageBox.Show(msg, "TreeExplorer", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r != MessageBoxResult.Yes)
                    return;

                SetBusy(true, Loc.T("Excluindo do ZIP…", "Deleting from ZIP…"));
                _preview.Release();
                try
                {
                    await Task.Run(() => ZipArchiveService.DeleteEntries(
                        _rootPath,
                        nodes.Select(n => n.EntryPath).ToList(),
                        nodes.Select(n => n.IsDirectory).ToList()));
                }
                catch (Exception ex)
                {
                    ShowError(ex.Message);
                }
                finally
                {
                    SetBusy(false, null);
                }
                await ReloadAsync();
                FocusList();
                return;
            }

            string[] paths = Normalize(nodes.Select(n => n.FullPath)).ToArray();

            // escolhe um vizinho para manter a selecao depois da exclusao
            string neighbor = null;
            var selSet = new HashSet<FsNode>(nodes);
            Func<FsNode, bool> removed = x => selSet.Contains(x) || nodes.Any(s => IsDescendant(x, s));
            int first = nodes.Min(n => _flat.IndexOf(n));
            int last = nodes.Max(n => _flat.IndexOf(n));
            for (int i = last + 1; i < _flat.Count && neighbor == null; i++)
            {
                if (!removed(_flat[i]))
                    neighbor = _flat[i].FullPath;
            }
            for (int i = first - 1; i >= 0 && neighbor == null; i--)
            {
                if (!removed(_flat[i]))
                    neighbor = _flat[i].FullPath;
            }

            var dirs = paths.Select(p => Path.GetDirectoryName(p)).Where(d => d != null).ToList();
            string label = permanent ? Loc.T("Excluindo permanentemente…", "Deleting permanently…") : Loc.T("Movendo para a Lixeira…", "Moving to Recycle Bin…");
            await RunOpAsync(label, h => ShellOps.Delete(h, paths, !permanent), dirs);

            if (neighbor != null && !_searchMode)
            {
                FsNode n = FindNode(neighbor);
                if (n != null)
                    SelectOnly(n);
            }
            FocusList();
        }

        // ================================================================== renomear (inline)

        private void BeginRename(FsNode node)
        {
            if (node == null || node.IsRoot || _busy || _disposed)
                return;

            EndRename(false);
            _list.ScrollIntoView(node);
            _list.UpdateLayout();

            var container = _list.ItemContainerGenerator.ContainerFromItem(node) as ListBoxItem;
            if (container == null)
                return;

            Grid host = Ui.FindChild<Grid>(container, g => (g.Tag as string) == "namehost");
            if (host == null)
                return;

            FrameworkElement text = Ui.FindChild<TextBlock>(host);

            var tb = new TextBox
            {
                Style = null,
                Text = node.Name,
                Background = _pal.Panel,
                Foreground = _pal.Text,
                CaretBrush = _pal.Text,
                BorderBrush = _pal.Accent,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(3, 1, 3, 1),
                FontSize = 13,
                MinWidth = 120,
                VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            _renameBox = tb;
            _renameNode = node;
            _renameText = text;
            if (text != null)
                text.Visibility = Visibility.Hidden;
            host.Children.Add(tb);

            tb.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    CommitRename();
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    EndRename(false);
                    FocusList();
                }
            };
            tb.LostKeyboardFocus += (s, e) =>
            {
                if (ReferenceEquals(_renameBox, tb) && !tb.IsKeyboardFocusWithin)
                    CommitRename();
            };

            tb.Loaded += (s, e) =>
            {
                tb.Focus();
                Keyboard.Focus(tb);
                int len = node.Name.Length;
                if (!node.IsDirectory)
                {
                    int dot = node.Name.LastIndexOf('.');
                    if (dot > 0)
                        len = dot;
                }
                tb.Select(0, len);
            };
        }

        private void BeginRenameDeferred(FsNode node)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => BeginRename(node)));
        }

        /// <summary>Remove o campo de edicao (sem renomear).</summary>
        private void EndRename(bool unused)
        {
            TextBox tb = _renameBox;
            if (tb == null)
                return;

            _renameBox = null;
            FsNode node = _renameNode;
            _renameNode = null;

            var host = tb.Parent as Panel;
            if (host != null)
                host.Children.Remove(tb);
            if (_renameText != null)
                _renameText.Visibility = Visibility.Visible;
            _renameText = null;
        }

        private void CommitRename()
        {
            TextBox tb = _renameBox;
            FsNode node = _renameNode;
            if (tb == null || node == null)
                return;

            string newName = tb.Text.Trim();
            EndRename(false);
            FocusList();

            if (string.Equals(newName, node.Name, StringComparison.Ordinal))
                return;

            string error = ShellOps.ValidateName(newName);
            if (error != null)
            {
                ShowError(error);
                BeginRenameDeferred(node);
                return;
            }

            Fire(() => DoRenameAsync(node, newName));
        }

                private async Task DoRenameAsync(FsNode node, string newName)
        {
            _preview.Release();
            if (_isZip)
            {
                string newEp = null;
                try
                {
                    newEp = await Task.Run(() => ZipArchiveService.RenameEntry(_rootPath, node.EntryPath, node.IsDirectory, newName));
                }
                catch (Exception ex)
                {
                    ShowError(ex.Message);
                }

                await ReloadAsync();
                if (newEp != null && !_searchMode)
                    await RevealAsync(ZipArchiveService.EntryFullPath(_rootPath, newEp));
                return;
            }

            string newPath = null;
            try
            {
                newPath = ShellOps.Rename(node.FullPath, newName);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }

            string parentDir = Path.GetDirectoryName(node.FullPath);
            await RefreshDirsAsync(new[] { parentDir });
            if (newPath != null && !_searchMode)
                await RevealAsync(newPath);
            else
                _preview.ShowSelection(SelectedNodes(), true);
        }

        // ================================================================== novo / duplicar / zip

        private async Task NewItemAsync(bool folder)
        {
            if (_busy)
                return;

            if (_isZip)
            {
                string entryDir = ZipTargetEntryDir();
                string createdEp = null;
                try
                {
                    createdEp = await Task.Run(() => folder
                        ? ZipArchiveService.CreateFolder(_rootPath, entryDir, Loc.T("Nova pasta", "New folder"))
                        : ZipArchiveService.CreateFile(_rootPath, entryDir, Loc.T("Novo arquivo.txt", "New file.txt")));
                }
                catch (Exception ex)
                {
                    ShowError(ex.Message);
                    return;
                }

                string createdFull = ZipArchiveService.EntryFullPath(_rootPath, createdEp);
                if (_searchMode)
                    await RevealFromSearchAsync(createdFull);
                else
                {
                    await ReloadAsync();
                    await RevealAsync(createdFull);
                }

                FsNode createdNode = FindNode(createdFull);
                if (createdNode != null)
                    BeginRenameDeferred(createdNode);
                return;
            }

            string parentDir = PasteTargetDir();
            if (string.IsNullOrEmpty(parentDir))
                return;

            string created;
            try
            {
                created = folder
                    ? ShellOps.CreateFolder(parentDir, Loc.T("Nova pasta", "New folder"))
                    : ShellOps.CreateFile(parentDir, Loc.T("Novo arquivo.txt", "New file.txt"));
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
                return;
            }

            if (_searchMode)
            {
                await RevealFromSearchAsync(created);
            }
            else
            {
                FsNode dirNode = FindNode(parentDir);
                if (dirNode != null && dirNode.IsExpanded)
                    await RefreshNodeAsync(dirNode);
                await RevealAsync(created);
            }

            FsNode n = FindNode(created);
            if (n != null)
                BeginRenameDeferred(n);
        }

        private async Task DuplicateAsync()
        {
            if (_busy)
                return;

            if (_isZip)
            {
                List<FsNode> sel = SelectedNodes().Where(n => !n.IsRoot).ToList();
                if (sel.Count == 0)
                    return;
                SetBusy(true, Loc.T("Duplicando no ZIP…", "Duplicating in ZIP…"));
                string firstEp = null;
                try
                {
                    firstEp = await Task.Run(() => ZipArchiveService.DuplicateEntries(
                        _rootPath,
                        sel.Select(n => n.EntryPath).ToList(),
                        sel.Select(n => n.IsDirectory).ToList()));
                }
                catch (Exception ex)
                {
                    ShowError(ex.Message);
                }
                finally
                {
                    SetBusy(false, null);
                }

                await ReloadAsync();
                if (!string.IsNullOrEmpty(firstEp) && !_searchMode)
                    await RevealAsync(ZipArchiveService.EntryFullPath(_rootPath, firstEp));
                return;
            }

            List<string> paths = Normalize(SelectedNodes().Where(n => !n.IsRoot).Select(n => n.FullPath));
            if (paths.Count == 0)
                return;

            foreach (var group in paths.GroupBy(p => Path.GetDirectoryName(p), StringComparer.OrdinalIgnoreCase).ToList())
            {
                string dir = group.Key;
                string[] arr = group.ToArray();
                await RunOpAsync(Loc.T("Duplicando…", "Duplicating…"), h => ShellOps.Copy(h, arr, dir, true), new[] { dir });
            }
        }

        private async Task ExtractZipSelectionAsync()
        {
            if (_busy || !_isZip)
                return;

            List<FsNode> sel = SelectedNodes().Where(n => !n.IsRoot).ToList();
            string dest = Path.GetDirectoryName(_rootPath);
            if (string.IsNullOrEmpty(dest))
                return;

            SetBusy(true, Loc.T("Extraindo…", "Extracting…"));
            try
            {
                if (sel.Count == 0)
                    await Task.Run(() => ShellOps.ExtractZip(_rootPath));
                else
                    await Task.Run(() => ZipArchiveService.ExtractEntriesToFolder(
                        _rootPath,
                        sel.Select(x => x.EntryPath).ToList(),
                        sel.Select(x => x.IsDirectory).ToList(),
                        dest));
                SetStatusMessage(Loc.T("Extraído para a pasta do ZIP.", "Extracted next to ZIP."));
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        private async Task CompressAsync()
        {
            if (_busy)
                return;

            List<string> paths = Normalize(SelectedNodes().Where(n => !n.IsRoot).Select(n => n.FullPath));
            if (paths.Count == 0)
                return;

            string destDir = Path.GetDirectoryName(paths[0]);
            string zip = null;
            SetBusy(true, Loc.T("Compactando…", "Compressing…"));
            _preview.Release();
            try
            {
                zip = await Task.Run(() => ShellOps.CompressToZip(paths, destDir));
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false, null);
            }

            await RefreshDirsAsync(new[] { destDir });
            if (zip != null && !_searchMode)
                await RevealAsync(zip);
        }

        private async Task ExtractAsync()
        {
            if (_busy)
                return;

            FsNode n = SingleSelected();
            if (n == null || n.IsDirectory)
                return;

            string folder = null;
            string parent = Path.GetDirectoryName(n.FullPath);
            SetBusy(true, Loc.T("Extraindo…", "Extracting…"));
            _preview.Release();
            try
            {
                folder = await Task.Run(() => ShellOps.ExtractZip(n.FullPath));
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false, null);
            }

            await RefreshDirsAsync(new[] { parent });
            if (folder != null && !_searchMode)
                await RevealAsync(folder);
        }

        // ================================================================== copiar caminho / explorer / terminal

        private void CopyPathToClipboard(bool quoted)
        {
            List<FsNode> nodes = SelectedNodes();
            if (nodes.Count == 0)
                return;

            string text = string.Join("\r\n", nodes.Select(n => quoted ? "\"" + n.FullPath + "\"" : n.FullPath));
            try
            {
                ClipboardFiles.SetText(text);
                SetStatusMessage(Loc.T("Caminho copiado.", "Path copied."));
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        private void CopyNameToClipboard()
        {
            List<FsNode> nodes = SelectedNodes();
            if (nodes.Count == 0)
                return;
            try
            {
                ClipboardFiles.SetText(string.Join("\r\n", nodes.Select(n => n.Name)));
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        private void Safe(Action a)
        {
            try
            {
                a();
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        // ================================================================== menus de contexto

        private void OnListRightClick(object sender, MouseButtonEventArgs e)
        {
            if (_renameBox != null)
                return;

            FsNode n = NodeFrom(e.OriginalSource);
            if (n == null)
            {
                _list.SelectedItems.Clear();
                return;
            }

            if (!_list.SelectedItems.Contains(n))
                SelectOnly(n);
        }

        private void ShowContextMenu()
        {
            if (_busy || _renameBox != null)
                return;

            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (shift && _list.SelectedItems.Count > 0)
            {
                ShowNativeMenu(true);
                return;
            }

            ContextMenu menu = BuildContextMenu();
            menu.PlacementTarget = _list;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        private static bool ClipboardHasFiles()
        {
            try
            {
                return Clipboard.ContainsFileDropList();
            }
            catch
            {
                return false;
            }
        }

                private ContextMenu BuildContextMenu()
        {
            List<FsNode> sel = SelectedNodes();
            var m = new ContextMenu();
            FsNode one = sel.Count == 1 ? sel[0] : null;
            bool hasClip = ClipboardHasFiles();

            if (_isZip)
            {
                bool zipMutable = sel.Any(n => !n.IsRoot);
                if (one != null && !one.IsRoot)
                {
                    m.Items.Add(Ui.Item(one.IsDirectory ? (one.IsExpanded ? Loc.T("Recolher", "Collapse") : Loc.T("Expandir", "Expand")) : Loc.T("Abrir", "Open"),
                        "Enter", null, () => Fire(OpenSelectedAsync)));
                    if (_searchMode)
                        m.Items.Add(Ui.Item(Loc.T("Mostrar na árvore", "Reveal in tree"), null, null, () => Fire(() => RevealFromSearchAsync(one.FullPath))));
                    m.Items.Add(new Separator());
                }

                m.Items.Add(Ui.Item(Loc.T("Copiar", "Copy"), "Ctrl+C", "\uE8C8", () => CopySelected(false), zipMutable));
                string pasteEntryDir = one != null && one.IsDirectory ? (one.EntryPath ?? string.Empty) : ZipTargetEntryDir();
                m.Items.Add(Ui.Item(one != null && one.IsDirectory ? Loc.T("Colar dentro da pasta", "Paste into folder") : Loc.T("Colar", "Paste"),
                    "Ctrl+V", "\uE77F", () => Fire(() => PasteAsync(pasteEntryDir)), hasClip));
                m.Items.Add(new Separator());
                m.Items.Add(Ui.Item(Loc.T("Renomear", "Rename"), "F2", "\uE8AC", () => BeginRenameDeferred(one), one != null && !one.IsRoot));
                m.Items.Add(Ui.Item(Loc.T("Duplicar", "Duplicate"), "Ctrl+D", null, () => Fire(DuplicateAsync), zipMutable));
                m.Items.Add(Ui.Item(Loc.T("Excluir do ZIP", "Delete from ZIP"), "Del", "\uE74D", () => Fire(() => DeleteAsync(true)), zipMutable));
                m.Items.Add(new Separator());
                var zipNewMenu = new MenuItem { Header = Loc.T("Novo", "New") };
                zipNewMenu.Items.Add(Ui.Item(Loc.T("Pasta", "Folder"), "Ctrl+Shift+N", "\uE8F4", () => Fire(() => NewItemAsync(true))));
                zipNewMenu.Items.Add(Ui.Item(Loc.T("Arquivo de texto", "Text file"), null, null, () => Fire(() => NewItemAsync(false))));
                m.Items.Add(zipNewMenu);
                m.Items.Add(new Separator());
                m.Items.Add(Ui.Item(zipMutable ? Loc.T("Extrair selecionado(s) aqui", "Extract selected here") : Loc.T("Extrair tudo aqui", "Extract all here"),
                    null, "\uE896", () => Fire(ExtractZipSelectionAsync)));
                m.Items.Add(Ui.Item(Loc.T("Mostrar ZIP no Explorer", "Show ZIP in Explorer"), null, null, () => Safe(() => ShellOps.RevealInExplorer(_rootPath))));
                return m;
            }

            if (sel.Count == 0)
            {
                m.Items.Add(Ui.Item(Loc.T("Nova pasta", "New folder"), "Ctrl+Shift+N", "\uE8F4", () => Fire(() => NewItemAsync(true))));
                m.Items.Add(Ui.Item(Loc.T("Novo arquivo", "New file"), null, null, () => Fire(() => NewItemAsync(false))));
                m.Items.Add(new Separator());
                m.Items.Add(Ui.Item(Loc.T("Colar", "Paste"), "Ctrl+V", "\uE77F", () => Fire(() => PasteAsync(null)), hasClip));
                m.Items.Add(new Separator());
                m.Items.Add(Ui.Item(Loc.T("Atualizar", "Refresh"), "F5", "\uE72C", () => Fire(ReloadAsync)));
                m.Items.Add(Ui.Item(Loc.T("Abrir terminal aqui", "Open terminal here"), null, "\uE756", () => Safe(() => ShellOps.OpenTerminal(_rootPath))));
                m.Items.Add(Ui.Item(Loc.T("Abrir pasta no Explorer", "Open folder in Explorer"), null, null, () => Safe(() => ShellOps.Open(_rootPath))));
                return m;
            }

            bool mutable = sel.Any(n => !n.IsRoot);

            // ---- abrir
            m.Items.Add(Ui.Item(one != null && one.IsDirectory ? (one.IsExpanded ? Loc.T("Recolher", "Collapse") : Loc.T("Expandir", "Expand")) : Loc.T("Abrir", "Open"),
                "Enter", null, () => Fire(OpenSelectedAsync)));

            if (one != null && !one.IsDirectory)
            {
                m.Items.Add(Ui.Item(Loc.T("Abrir com…", "Open with…"), null, null, () => Safe(() => ShellOps.OpenWith(Hwnd(), one.FullPath))));
                string ext = (Path.GetExtension(one.Name) ?? string.Empty).ToLowerInvariant();
                if (ext == ".exe" || ext == ".bat" || ext == ".cmd" || ext == ".msi")
                    m.Items.Add(Ui.Item(Loc.T("Executar como administrador", "Run as administrator"), null, null, () => Safe(() => ShellOps.RunAsAdmin(one.FullPath))));
            }

            if (one != null && one.IsDirectory && !one.IsRoot && !_searchMode)
                m.Items.Add(Ui.Item(Loc.T("Usar como pasta raiz da árvore", "Use as tree root"), null, null, () => Fire(() => SetRootAsync(one.FullPath, null))));

            if (_searchMode && one != null)
                m.Items.Add(Ui.Item(Loc.T("Mostrar na árvore", "Reveal in tree"), null, null, () => Fire(() => RevealFromSearchAsync(one.FullPath))));

            m.Items.Add(new Separator());

            // ---- area de transferencia
            m.Items.Add(Ui.Item(Loc.T("Recortar", "Cut"), "Ctrl+X", "\uE8C6", () => CopySelected(true), mutable));
            m.Items.Add(Ui.Item(Loc.T("Copiar", "Copy"), "Ctrl+C", "\uE8C8", () => CopySelected(false)));
            string pasteDir = null;
            if (one != null && one.IsDirectory)
                pasteDir = one.FullPath;
            m.Items.Add(Ui.Item(one != null && one.IsDirectory ? Loc.T("Colar dentro da pasta", "Paste into folder") : Loc.T("Colar", "Paste"),
                "Ctrl+V", "\uE77F", () => Fire(() => PasteAsync(pasteDir)), hasClip));

            var copyMenu = new MenuItem { Header = Loc.T("Copiar como…", "Copy as…") };
            copyMenu.Items.Add(Ui.Item(Loc.T("Caminho completo (entre aspas)", "Full path (quoted)"), "Ctrl+Shift+C", null, () => CopyPathToClipboard(true)));
            copyMenu.Items.Add(Ui.Item(Loc.T("Caminho completo", "Full path"), null, null, () => CopyPathToClipboard(false)));
            copyMenu.Items.Add(Ui.Item(Loc.T("Nome", "Name"), null, null, CopyNameToClipboard));
            m.Items.Add(copyMenu);

            m.Items.Add(new Separator());

            // ---- editar
            m.Items.Add(Ui.Item(Loc.T("Renomear", "Rename"), "F2", "\uE8AC", () => BeginRenameDeferred(one), one != null && !one.IsRoot));
            m.Items.Add(Ui.Item(Loc.T("Excluir (Lixeira)", "Delete (Recycle Bin)"), "Del", "\uE74D", () => Fire(() => DeleteAsync(false)), mutable));
            m.Items.Add(Ui.Item(Loc.T("Excluir permanentemente", "Delete permanently"), "Shift+Del", null, () => Fire(() => DeleteAsync(true)), mutable));

            m.Items.Add(new Separator());

            // ---- criar
            var newMenu = new MenuItem { Header = Loc.T("Novo", "New") };
            newMenu.Items.Add(Ui.Item(Loc.T("Pasta", "Folder"), "Ctrl+Shift+N", "\uE8F4", () => Fire(() => NewItemAsync(true))));
            newMenu.Items.Add(Ui.Item(Loc.T("Arquivo de texto", "Text file"), null, null, () => Fire(() => NewItemAsync(false))));
            m.Items.Add(newMenu);

            m.Items.Add(Ui.Item(Loc.T("Duplicar", "Duplicate"), "Ctrl+D", null, () => Fire(DuplicateAsync), mutable));
            m.Items.Add(Ui.Item(Loc.T("Compactar em ZIP", "Compress to ZIP"), null, null, () => Fire(CompressAsync), mutable));
                        if (one != null && !one.IsDirectory && string.Equals(Path.GetExtension(one.Name), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                m.Items.Add(Ui.Item(Loc.T("Explorar conteúdo do ZIP", "Explore ZIP contents"), null, "\uE8F4", () => Fire(() => OpenZipAsRootAsync(one.FullPath, null))));
                m.Items.Add(Ui.Item(Loc.T("Abrir ZIP no aplicativo padrão", "Open ZIP in default app"), null, null, () => OpenPath(one.FullPath)));
                m.Items.Add(Ui.Item(Loc.T("Extrair aqui", "Extract here"), null, null, () => Fire(ExtractAsync)));
            }

            m.Items.Add(new Separator());

            // ---- sistema
            if (one != null)
            {
                m.Items.Add(Ui.Item(Loc.T("Mostrar no Explorer", "Show in Explorer"), null, null, () => Safe(() => ShellOps.RevealInExplorer(one.FullPath))));
                string termDir = one.IsDirectory ? one.FullPath : Path.GetDirectoryName(one.FullPath);
                m.Items.Add(Ui.Item(Loc.T("Abrir terminal aqui", "Open terminal here"), null, "\uE756", () => Safe(() => ShellOps.OpenTerminal(termDir))));
            }
            m.Items.Add(Ui.Item(Loc.T("Propriedades", "Properties"), "Alt+Enter", "\uE946", ShowProperties));
            m.Items.Add(new Separator());
            m.Items.Add(Ui.Item(Loc.T("Mais opções do Windows…", "More Windows options…"), "Shift+F10", "\uE712", () => ShowNativeMenu(true)));

            return m;
        }

        /// <summary>Menu de contexto nativo do Windows (Enviar para, 7-Zip, Git, Compartilhar...).</summary>
        private void ShowNativeMenu(bool extended)
        {
            if (_busy || _renameBox != null)
                return;

            List<FsNode> nodes = SelectedNodes();
            Window win = GetWin();
            if (win == null)
                return;

            string dirForBackground = _rootPath;
            if (nodes.Count == 0)
            {
                var root = FindNode(_rootPath);
                if (root == null)
                    return;
                nodes = new List<FsNode> { root };
            }

            FsNode first = nodes[0];
            string parent = Path.GetDirectoryName(first.FullPath);
            List<string> group = nodes
                .Where(n => string.Equals(Path.GetDirectoryName(n.FullPath), parent, StringComparison.OrdinalIgnoreCase))
                .Select(n => n.FullPath)
                .ToList();

            Native.POINT pt;
            Native.GetCursorPos(out pt);

            // as dicas de teclado nao devem fechar o QuickLook enquanto o menu nativo esta aberto
            try
            {
                ShellContextMenu.Show(win, group, pt.X, pt.Y, extended, verb => InterceptVerb(verb, first));
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        /// <summary>Verbos do menu nativo que o plugin executa por conta propria (mantem a arvore sincronizada).</summary>
        private bool InterceptVerb(string verb, FsNode first)
        {
            switch (verb.ToLowerInvariant())
            {
                case "cut":
                    CopySelected(true);
                    return true;
                case "copy":
                    CopySelected(false);
                    return true;
                case "paste":
                    {
                        string dir = first.IsDirectory ? first.FullPath : Path.GetDirectoryName(first.FullPath);
                        Fire(() => PasteAsync(dir));
                        return true;
                    }
                case "delete":
                    Fire(() => DeleteAsync(false));
                    return true;
                case "rename":
                    BeginRenameDeferred(first);
                    return true;
                default:
                    return false;
            }
        }
    }
}
