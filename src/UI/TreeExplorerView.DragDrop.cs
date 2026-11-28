using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using QuickLook.Plugin.TreeExplorer.Model;

namespace QuickLook.Plugin.TreeExplorer.UI
{
    /// <summary>Arrastar e soltar: dentro da arvore, para o Explorer e do Explorer para a arvore.</summary>
    internal sealed partial class TreeExplorerView
    {
        private Point _dragOrigin;
        private FsNode _dragNode;
        private FsNode _pendingCollapse;
        private bool _dragging;
        private FsNode _dropHighlight;
        private FsNode _hoverNode;
        private DispatcherTimer _hoverTimer;

        private void HookDragDrop()
        {
            _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            _hoverTimer.Tick += (s, e) =>
            {
                _hoverTimer.Stop();
                FsNode n = _hoverNode;
                if (n != null && n.IsDirectory && !n.IsExpanded && !_searchMode)
                    Fire(() => ExpandCoreAsync(n, null));
            };

            _list.PreviewMouseLeftButtonDown += OnMouseDownForDrag;
            _list.PreviewMouseMove += OnMouseMoveForDrag;
            _list.PreviewMouseLeftButtonUp += OnMouseUpForDrag;
            _list.DragEnter += OnDragOver;
            _list.DragOver += OnDragOver;
            _list.DragLeave += (s, e) => EndHover();
            _list.Drop += OnDrop;
        }

        // ================================================================== origem

        private void OnMouseDownForDrag(object sender, MouseButtonEventArgs e)
        {
            _dragNode = null;
            _pendingCollapse = null;

            if (_renameBox != null)
            {
                var src = e.OriginalSource as DependencyObject;
                if (src != null && ReferenceEquals(Ui.FindAncestor<TextBox>(src), _renameBox))
                    return; // clique dentro do campo de renomear
                CommitRename();
            }

            FsNode node = NodeFrom(e.OriginalSource);
            _dragOrigin = e.GetPosition(_list);
            if (node == null)
            {
                // clique no espaco vazio limpa a selecao (exceto na barra de rolagem)
                var blank = e.OriginalSource as DependencyObject;
                if (Keyboard.Modifiers == ModifierKeys.None && blank != null &&
                    Ui.FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(blank) == null)
                    _list.SelectedItems.Clear();
                return;
            }

            // clique no chevron: expande/recolhe
            var fe = e.OriginalSource as FrameworkElement;
            if (fe != null && (fe.Tag as string) == "chevron" && node.IsDirectory && !_searchMode)
            {
                e.Handled = true;
                Fire(() => ToggleAsync(node));
                return;
            }

            // duplo clique: abre
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                Fire(() => OpenNodeAsync(node));
                return;
            }

            _dragNode = node;

            // clicar num item de uma multi-selecao nao deve desfazer a selecao antes de um possivel arrasto
            if (Keyboard.Modifiers == ModifierKeys.None && _list.SelectedItems.Count > 1 && _list.SelectedItems.Contains(node))
            {
                _pendingCollapse = node;
                e.Handled = true;
                FocusList();
            }
        }

        private void OnMouseMoveForDrag(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragNode == null || _dragging || _renameBox != null || _busy)
                return;

            Point p = e.GetPosition(_list);
            if (Math.Abs(p.X - _dragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _dragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            StartDrag();
        }

        private void OnMouseUpForDrag(object sender, MouseButtonEventArgs e)
        {
            if (_pendingCollapse != null)
            {
                FsNode n = _pendingCollapse;
                _pendingCollapse = null;
                SelectOnly(n);
            }
            _dragNode = null;
        }

        private void StartDrag()
        {
            FsNode node = _dragNode;
            _dragNode = null;
            _pendingCollapse = null;
            if (node == null)
                return;

            if (!_list.SelectedItems.Contains(node))
                SelectOnly(node);

            if (_isZip)
            {
                var zipSel = SelectedNodes().Where(n => !n.IsRoot).ToList();
                if (zipSel.Count == 0)
                    return;

                string batchDir = Path.Combine(EnsureZipTempDir(), "drag_" + Guid.NewGuid().ToString("N"));
                System.Collections.Generic.List<string> extracted;
                try
                {
                    extracted = Services.ZipArchiveService.ExtractEntriesToFolder(
                        _rootPath,
                        zipSel.Select(n => n.EntryPath).ToList(),
                        zipSel.Select(n => n.IsDirectory).ToList(),
                        batchDir);
                }
                catch (Exception ex)
                {
                    ShowError(ex.Message);
                    return;
                }

                if (extracted.Count == 0)
                    return;

                var zipFiles = new StringCollection();
                foreach (string f in extracted)
                    zipFiles.Add(f);

                var zipData = new DataObject();
                zipData.SetFileDropList(zipFiles);
                _dragging = true;
                try
                {
                    DragDrop.DoDragDrop(_list, zipData, DragDropEffects.Copy);
                }
                catch (Exception ex)
                {
                    ShowError(ex.Message);
                }
                finally
                {
                    _dragging = false;
                    EndHover();
                }
                return;
            }

            var paths = Normalize(SelectedNodes().Select(n => n.FullPath));
            if (paths.Count == 0)
                return;

            var list = new StringCollection();
            foreach (string p in paths)
                list.Add(p);

            var data = new DataObject();
            data.SetFileDropList(list);

            _dragging = true;
            try
            {
                DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                _dragging = false;
                EndHover();
            }
        }

        // ================================================================== destino

        private void ResolveDropTarget(FsNode hit, out string target, out FsNode highlight)
        {
            if (_isZip)
            {
                if (hit == null || hit.IsRoot)
                {
                    target = string.Empty;
                    highlight = null;
                    return;
                }
                if (hit.IsDirectory)
                {
                    target = hit.EntryPath ?? string.Empty;
                    highlight = hit;
                    return;
                }
                target = Services.ZipArchiveService.ParentEntryPath(hit.EntryPath);
                highlight = hit.Parent;
                return;
            }

            if (hit == null)
            {
                target = _rootPath;
                highlight = null;
                return;
            }

            if (hit.IsDirectory)
            {
                target = hit.FullPath;
                highlight = hit;
                return;
            }

            target = Path.GetDirectoryName(hit.FullPath);
            highlight = hit.Parent;
        }

        private DragDropEffects ComputeEffect(string[] sources, string target, DragEventArgs e)
        {
            if (sources == null || sources.Length == 0)
                return DragDropEffects.None;

            if (_isZip)
            {
                if (sources.All(s => string.Equals(Path.GetFullPath(s), Path.GetFullPath(_rootPath), StringComparison.OrdinalIgnoreCase)))
                    return DragDropEffects.None;
                return (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
            }

            if (string.IsNullOrEmpty(target))
                return DragDropEffects.None;

            string tk = PathKey(target);
            foreach (string s in sources)
            {
                string sk = PathKey(s);
                if (string.Equals(sk, tk, StringComparison.OrdinalIgnoreCase) ||
                    tk.StartsWith(sk + "\\", StringComparison.OrdinalIgnoreCase))
                    return DragDropEffects.None; // soltar uma pasta dentro dela mesma
            }

            bool ctrl = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
            bool shift = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0;

            DragDropEffects eff;
            if (ctrl)
            {
                eff = DragDropEffects.Copy;
            }
            else if (shift)
            {
                eff = DragDropEffects.Move;
            }
            else
            {
                bool sameVolume = sources.All(s => string.Equals(Path.GetPathRoot(s), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase));
                eff = sameVolume ? DragDropEffects.Move : DragDropEffects.Copy;
            }

            if (eff == DragDropEffects.Move &&
                sources.All(s => string.Equals(PathKey(Path.GetDirectoryName(s) ?? string.Empty), tk, StringComparison.OrdinalIgnoreCase)))
                return DragDropEffects.None; // ja esta nesta pasta

            eff &= e.AllowedEffects;
            if (eff == DragDropEffects.None && (e.AllowedEffects & DragDropEffects.Copy) != 0)
                eff = DragDropEffects.Copy;
            return eff;
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;
            e.Effects = DragDropEffects.None;

            if (_busy || !e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                SetDropHighlight(null);
                return;
            }

            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            Point pos = e.GetPosition(_list);
            FsNode hit = NodeFrom(_list.InputHitTest(pos) as DependencyObject);

            string target;
            FsNode highlight;
            ResolveDropTarget(hit, out target, out highlight);

            e.Effects = ComputeEffect(paths, target, e);
            SetDropHighlight(e.Effects == DragDropEffects.None ? null : highlight);

            // expande pastas ao pairar
            if (hit != null && hit.IsDirectory && !hit.IsExpanded && e.Effects != DragDropEffects.None)
            {
                if (!ReferenceEquals(_hoverNode, hit))
                {
                    _hoverNode = hit;
                    _hoverTimer.Stop();
                    _hoverTimer.Start();
                }
            }
            else
            {
                _hoverNode = null;
                _hoverTimer.Stop();
            }

            // rolagem automatica nas bordas
            ScrollViewer sv = ListScroll();
            if (sv != null)
            {
                if (pos.Y < 26)
                    sv.LineUp();
                else if (pos.Y > _list.ActualHeight - 26)
                    sv.LineDown();
            }
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            EndHover();

            if (_busy || !e.Data.GetDataPresent(DataFormats.FileDrop))
                return;

            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            FsNode hit = NodeFrom(_list.InputHitTest(e.GetPosition(_list)) as DependencyObject);

            string target;
            FsNode highlight;
            ResolveDropTarget(hit, out target, out highlight);

            DragDropEffects eff = ComputeEffect(paths, target, e);
            e.Effects = eff;
            if (eff == DragDropEffects.None || paths == null)
                return;

            bool copy = (eff & DragDropEffects.Copy) != 0;
            string[] items = paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();

            if (_isZip)
            {
                Dispatcher.BeginInvoke(new Action(() => Fire(() => AddToZipAsync(items, target))));
                return;
            }

            // nao bloquear o OLE: executa depois que o Drop retornar
            Dispatcher.BeginInvoke(new Action(() => Fire(() => TransferAsync(items, target, copy))));
        }

        private void SetDropHighlight(FsNode node)
        {
            if (ReferenceEquals(_dropHighlight, node))
                return;
            if (_dropHighlight != null)
                _dropHighlight.IsDropTarget = false;
            _dropHighlight = node;
            if (_dropHighlight != null)
                _dropHighlight.IsDropTarget = true;
        }

        private void EndHover()
        {
            SetDropHighlight(null);
            _hoverNode = null;
            if (_hoverTimer != null)
                _hoverTimer.Stop();
        }
    }
}
