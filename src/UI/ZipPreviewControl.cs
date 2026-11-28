using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using QuickLook.Plugin.TreeExplorer.Model;
using QuickLook.Plugin.TreeExplorer.Services;

namespace QuickLook.Plugin.TreeExplorer.UI
{
    /// <summary>
    /// Explorador interativo de arquivos .zip dentro do painel de preview:
    /// arvore identica a de pastas, com suporte a arrastar de/para fora, copiar, colar, renomear, excluir e extrair.
    /// </summary>
    internal sealed class ZipPreviewControl : Grid, IDisposable
    {
        private readonly Pal _pal;
        private readonly string _zipPath;
        private readonly string _tempDir;
        private readonly FlatTree _flat = new FlatTree();
        private readonly ListBox _list;
        private readonly TextBox _search;
        private readonly TextBlock _searchHint;
        private readonly Button _searchClear;
        private readonly TextBlock _status;
        private readonly DispatcherTimer _searchTimer;

        private TextBox _renameBox;
        private FsNode _renameNode;
        private FrameworkElement _renameText;

        private Point _dragOrigin;
        private FsNode _dragNode;
        private FsNode _pendingCollapse;
        private bool _dragging;
        private FsNode _dropHighlight;
        private FsNode _hoverNode;
        private DispatcherTimer _hoverTimer;

        private bool _searchMode;
        private bool _suppressSearch;
        private CancellationTokenSource _searchCts;
        private bool _busy;
        private bool _disposed;

        public event Action<string, string> OpenZipRequested;
        public event Action ArchiveChanged;

        public ZipPreviewControl(Pal pal, string zipPath)
        {
            _pal = pal;
            _zipPath = zipPath;
            _tempDir = Path.Combine(Path.GetTempPath(), "TreeExplorer_Zip_" + Guid.NewGuid().ToString("N"));
            Background = pal.Panel;
            SnapsToDevicePixels = true;

            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ---- barra superior
            var top = new Border
            {
                Background = pal.Toolbar,
                BorderBrush = pal.Border,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(6, 4, 6, 4)
            };
            var topGrid = new Grid();
            topGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            topGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var bar = new WrapPanel();
            bar.Children.Add(Ui.IconButton(pal, "\uE8A7", Loc.T("Explorar ZIP em tela dividida (com preview de arquivos)", "Explore ZIP in split view (with file preview)"),
                () => OpenZipRequested?.Invoke(_zipPath, SelectedEntryPath()), Loc.T("Explorar ZIP", "Explore ZIP")));
            bar.Children.Add(Ui.Separator(pal));
            bar.Children.Add(Ui.IconButton(pal, "\uE8F4", Loc.T("Nova pasta no ZIP", "New folder in ZIP"), () => Fire(() => NewItemAsync(true))));
            bar.Children.Add(Ui.IconButton(pal, "\uE8A5", Loc.T("Novo arquivo no ZIP", "New file in ZIP"), () => Fire(() => NewItemAsync(false))));
            bar.Children.Add(Ui.IconButton(pal, "\uE8C8", Loc.T("Copiar do ZIP (Ctrl+C)", "Copy from ZIP (Ctrl+C)"), CopySelected));
            bar.Children.Add(Ui.IconButton(pal, "\uE77F", Loc.T("Colar dentro do ZIP (Ctrl+V)", "Paste into ZIP (Ctrl+V)"), () => Fire(() => PasteAsync(null))));
            bar.Children.Add(Ui.IconButton(pal, "\uE8AC", Loc.T("Renomear (F2)", "Rename (F2)"), () => BeginRename(SingleSelected())));
            bar.Children.Add(Ui.IconButton(pal, "\uE74D", Loc.T("Excluir do ZIP (Del)", "Delete from ZIP (Del)"), () => Fire(DeleteAsync)));
            bar.Children.Add(Ui.Separator(pal));
            bar.Children.Add(Ui.IconButton(pal, "\uE896", Loc.T("Extrair tudo aqui", "Extract all here"), () => Fire(ExtractAllAsync), Loc.T("Extrair", "Extract")));
            bar.Children.Add(Ui.IconButton(pal, "\uE72C", Loc.T("Atualizar", "Refresh"), () => Fire(ReloadAsync)));
            topGrid.Children.Add(bar);

            _search = new TextBox
            {
                Style = null,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = pal.Text,
                CaretBrush = pal.Text,
                FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(2, 0, 2, 0)
            };
            _searchHint = new TextBlock
            {
                Text = Loc.T("Filtrar arquivos no ZIP…", "Filter files in ZIP…"),
                Foreground = pal.TextDim,
                FontSize = 12,
                IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            };
            _searchClear = Ui.IconButton(pal, "\uE711", Loc.T("Limpar", "Clear"), () => _search.Text = string.Empty);
            _searchClear.Padding = new Thickness(5, 2, 5, 2);
            _searchClear.Visibility = Visibility.Collapsed;

            var sbox = new Border
            {
                Background = pal.Bg,
                BorderBrush = pal.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Height = 26,
                Margin = new Thickness(2, 4, 2, 0)
            };
            var sg = new Grid();
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sg.Children.Add(new TextBlock
            {
                Text = "\uE721",
                FontFamily = Ui.Icons,
                FontSize = 11,
                Foreground = pal.TextDim,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 4, 0)
            });
            var sinner = new Grid();
            sinner.Children.Add(_searchHint);
            sinner.Children.Add(_search);
            Grid.SetColumn(sinner, 1);
            sg.Children.Add(sinner);
            Grid.SetColumn(_searchClear, 2);
            sg.Children.Add(_searchClear);
            sbox.Child = sg;
            Grid.SetRow(sbox, 1);
            topGrid.Children.Add(sbox);
            top.Child = topGrid;
            Children.Add(top);

            // ---- lista
            _list = new ListBox
            {
                Style = null,
                Template = Ui.ListTemplate(),
                ItemsSource = _flat,
                ItemTemplate = Ui.RowTemplate(pal),
                ItemContainerStyle = Ui.RowContainerStyle(pal),
                SelectionMode = SelectionMode.Extended,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = pal.Text,
                AllowDrop = true,
                FocusVisualStyle = null
            };
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Standard);
            ScrollViewer.SetCanContentScroll(_list, true);
            SetRow(_list, 1);
            Children.Add(_list);

            // ---- rodape
            _status = new TextBlock
            {
                Foreground = pal.TextDim,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var footer = new Border
            {
                Background = pal.Toolbar,
                BorderBrush = pal.Border,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(10, 4, 10, 4),
                Child = _status
            };
            SetRow(footer, 2);
            Children.Add(footer);

            _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            _searchTimer.Tick += (s, e) =>
            {
                _searchTimer.Stop();
                Fire(() => RunSearchAsync(_search.Text));
            };
            _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
            _hoverTimer.Tick += (s, e) =>
            {
                _hoverTimer.Stop();
                FsNode n = _hoverNode;
                if (n != null && n.IsDirectory && !n.IsExpanded && !_searchMode)
                    Fire(() => ExpandAsync(n, null));
            };

            _search.TextChanged += (s, e) =>
            {
                bool has = _search.Text.Length > 0;
                _searchHint.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
                _searchClear.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
                if (!_suppressSearch)
                {
                    _searchTimer.Stop();
                    _searchTimer.Start();
                }
            };
            _search.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && _search.Text.Length > 0)
                {
                    _search.Text = string.Empty;
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter)
                {
                    _searchTimer.Stop();
                    Fire(() => RunSearchAsync(_search.Text));
                    e.Handled = true;
                }
            };

            HookEvents();
            Loaded += (s, e) => Fire(ReloadAsync);
        }

        private void HookEvents()
        {
            _list.SelectionChanged += (s, e) => UpdateStatus();
            _list.PreviewKeyDown += OnKeyDown;
            _list.PreviewMouseLeftButtonDown += OnMouseDown;
            _list.PreviewMouseMove += OnMouseMove;
            _list.PreviewMouseLeftButtonUp += OnMouseUp;
            _list.PreviewMouseRightButtonDown += (s, e) =>
            {
                FsNode n = NodeFrom(e.OriginalSource);
                if (n == null)
                    _list.SelectedItems.Clear();
                else if (!_list.SelectedItems.Contains(n))
                {
                    _list.SelectedItems.Clear();
                    _list.SelectedItems.Add(n);
                }
            };
            _list.ContextMenuOpening += (s, e) =>
            {
                e.Handled = true;
                ShowMenu();
            };
            _list.DragEnter += OnDragOver;
            _list.DragOver += OnDragOver;
            _list.DragLeave += (s, e) => EndHover();
            _list.Drop += OnDrop;
        }

        private FsNode NodeFrom(object src)
        {
            var d = src as DependencyObject;
            if (d == null)
                return null;
            ListBoxItem item = Ui.FindAncestor<ListBoxItem>(d);
            return item == null ? null : _list.ItemContainerGenerator.ItemFromContainer(item) as FsNode;
        }

        private List<FsNode> SelectedNodes()
        {
            return _list.SelectedItems.Cast<FsNode>().ToList();
        }

        private FsNode SingleSelected()
        {
            return _list.SelectedItems.Count == 1 ? (FsNode)_list.SelectedItems[0] : null;
        }

        private string SelectedEntryPath()
        {
            FsNode one = SingleSelected();
            return one != null && !one.IsRoot ? one.EntryPath : null;
        }

        private async void Fire(Func<Task> work)
        {
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                if (!_disposed)
                    MessageBox.Show(ex.Message, "TreeExplorer", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ------------------------------------------------------------------ carregar / expandir

        private async Task ReloadAsync()
        {
            if (_disposed)
                return;

            var expanded = new HashSet<string>(_flat.Where(n => n.IsDirectory && n.IsExpanded).Select(n => n.EntryPath ?? string.Empty), StringComparer.OrdinalIgnoreCase);
            var selected = new HashSet<string>(_list.SelectedItems.Cast<FsNode>().Select(n => n.EntryPath ?? string.Empty), StringComparer.OrdinalIgnoreCase);

            _flat.ReplaceAll(new FsNode[0]);
            FsNode root = ZipArchiveService.CreateRoot(_zipPath);
            _flat.Add(root);

            await ExpandAsync(root, expanded);
            if (_disposed)
                return;

            _list.SelectedItems.Clear();
            foreach (FsNode n in _flat)
            {
                if (selected.Contains(n.EntryPath ?? string.Empty))
                    _list.SelectedItems.Add(n);
            }
            if (_list.SelectedItems.Count == 0)
                _list.SelectedItems.Add(root);

            UpdateStatus();
        }

        private async Task ExpandAsync(FsNode node, HashSet<string> reexpand)
        {
            if (!node.IsDirectory)
                return;

            int token = ++node.LoadVersion;
            node.IsExpanded = true;
            string zip = _zipPath;
            string ep = node.EntryPath ?? string.Empty;

            ScanResult res = await Task.Run(() => ZipArchiveService.ScanDir(zip, ep, SortKey.Name, false));
            if (_disposed || token != node.LoadVersion)
                return;

            int idx = _flat.IndexOf(node);
            if (!node.IsExpanded || idx < 0)
                return;

            foreach (FsNode k in res.Items)
            {
                k.Parent = node;
                k.Depth = node.Depth + 1;
            }
            _flat.InsertRangeAt(idx + 1, res.Items);

            if (reexpand != null && reexpand.Count > 0)
            {
                foreach (FsNode k in res.Items.Where(x => x.IsDirectory && reexpand.Contains(x.EntryPath ?? string.Empty)).ToList())
                {
                    if (_disposed || token != node.LoadVersion)
                        return;
                    await ExpandAsync(k, reexpand);
                }
            }

            if (res.Error != null)
                _status.Text = res.Error;
            else
                UpdateStatus();
        }

        private void Collapse(FsNode node)
        {
            node.LoadVersion++;
            if (!node.IsExpanded)
                return;
            node.IsExpanded = false;
            int idx = _flat.IndexOf(node);
            if (idx < 0)
                return;

            int count = 0;
            while (idx + 1 + count < _flat.Count && _flat[idx + 1 + count].Depth > node.Depth)
                count++;
            _flat.RemoveRangeAt(idx + 1, count);
            UpdateStatus();
        }

        private async Task ToggleAsync(FsNode node)
        {
            if (node == null || !node.IsDirectory || _searchMode)
                return;
            if (node.IsExpanded)
                Collapse(node);
            else
                await ExpandAsync(node, null);
        }

        private async Task RunSearchAsync(string text)
        {
            if (_searchCts != null)
                _searchCts.Cancel();

            text = (text ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                _searchMode = false;
                await ReloadAsync();
                return;
            }

            _searchMode = true;
            var cts = new CancellationTokenSource();
            _searchCts = cts;
            string zip = _zipPath;
            List<FsNode> found = await Task.Run(() => ZipArchiveService.Search(zip, text, 2000, cts.Token), cts.Token);
            if (_disposed || cts.IsCancellationRequested)
                return;

            _flat.ReplaceAll(found);
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            List<FsNode> sel = SelectedNodes();
            string s = string.Format(Loc.T("{0} itens", "{0} items"), _flat.Count);
            if (sel.Count > 0)
            {
                long sz = sel.Where(x => !x.IsDirectory && x.Size > 0).Sum(x => x.Size);
                s += "  •  " + string.Format(Loc.T("{0} selecionado(s)", "{0} selected"), sel.Count);
                if (sz > 0)
                    s += " (" + Fmt.Size(sz) + ")";
            }
            s += "  —  " + Loc.T("Arraste arquivos para dentro ou fora do ZIP", "Drag files into or out of the ZIP");
            _status.Text = s;
        }

        // ------------------------------------------------------------------ teclado & mouse

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (_renameBox != null || _busy)
                return;

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            FsNode one = SingleSelected();
            switch (e.Key)
            {
                case Key.F2:
                    BeginRename(one);
                    break;
                case Key.Delete:
                    Fire(DeleteAsync);
                    break;
                case Key.C when ctrl:
                    CopySelected();
                    break;
                case Key.V when ctrl:
                    Fire(() => PasteAsync(null));
                    break;
                case Key.Enter:
                    if (one != null)
                    {
                        if (one.IsDirectory && !_searchMode)
                            Fire(() => ToggleAsync(one));
                        else
                            OpenZipRequested?.Invoke(_zipPath, one.EntryPath);
                    }
                    break;
                case Key.Right:
                    if (one != null && one.IsDirectory && !one.IsExpanded && !_searchMode)
                        Fire(() => ExpandAsync(one, null));
                    break;
                case Key.Left:
                    if (one != null && one.IsDirectory && one.IsExpanded && !one.IsRoot && !_searchMode)
                        Collapse(one);
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            _dragNode = null;
            _pendingCollapse = null;

            if (_renameBox != null)
            {
                var src = e.OriginalSource as DependencyObject;
                if (src != null && ReferenceEquals(Ui.FindAncestor<TextBox>(src), _renameBox))
                    return;
                CommitRename();
            }

            FsNode node = NodeFrom(e.OriginalSource);
            _dragOrigin = e.GetPosition(_list);
            if (node == null)
            {
                var blank = e.OriginalSource as DependencyObject;
                if (Keyboard.Modifiers == ModifierKeys.None && blank != null &&
                    Ui.FindAncestor<ScrollBar>(blank) == null)
                    _list.SelectedItems.Clear();
                return;
            }

            var fe = e.OriginalSource as FrameworkElement;
            if (fe != null && (fe.Tag as string) == "chevron" && node.IsDirectory && !_searchMode)
            {
                e.Handled = true;
                Fire(() => ToggleAsync(node));
                return;
            }

            if (e.ClickCount == 2)
            {
                e.Handled = true;
                if (node.IsDirectory && !_searchMode)
                    Fire(() => ToggleAsync(node));
                else
                    OpenZipRequested?.Invoke(_zipPath, node.EntryPath);
                return;
            }

            _dragNode = node;
            if (Keyboard.Modifiers == ModifierKeys.None && _list.SelectedItems.Count > 1 && _list.SelectedItems.Contains(node))
            {
                _pendingCollapse = node;
                e.Handled = true;
            }
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragNode == null || _dragging || _renameBox != null || _busy)
                return;

            Point p = e.GetPosition(_list);
            if (Math.Abs(p.X - _dragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _dragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            StartDragOut();
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_pendingCollapse != null)
            {
                FsNode n = _pendingCollapse;
                _pendingCollapse = null;
                _list.SelectedItems.Clear();
                _list.SelectedItems.Add(n);
            }
            _dragNode = null;
        }

        // ------------------------------------------------------------------ Drag & Drop

        private void StartDragOut()
        {
            FsNode node = _dragNode;
            _dragNode = null;
            _pendingCollapse = null;
            if (node == null)
                return;

            if (!_list.SelectedItems.Contains(node))
            {
                _list.SelectedItems.Clear();
                _list.SelectedItems.Add(node);
            }

            List<FsNode> sel = SelectedNodes().Where(n => !n.IsRoot).ToList();
            if (sel.Count == 0)
                return;

            string batchDir = Path.Combine(_tempDir, "drag_" + Guid.NewGuid().ToString("N"));
            List<string> extracted;
            try
            {
                extracted = ZipArchiveService.ExtractEntriesToFolder(
                    _zipPath,
                    sel.Select(x => x.EntryPath).ToList(),
                    sel.Select(x => x.IsDirectory).ToList(),
                    batchDir);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "TreeExplorer", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (extracted.Count == 0)
                return;

            var files = new StringCollection();
            foreach (string f in extracted)
                files.Add(f);

            var data = new DataObject();
            data.SetFileDropList(files);
            _dragging = true;
            try
            {
                DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy);
            }
            finally
            {
                _dragging = false;
                EndHover();
            }
        }

        private string ResolveDropEntryDir(FsNode hit, out FsNode highlight)
        {
            if (hit == null || hit.IsRoot)
            {
                highlight = null;
                return string.Empty;
            }
            if (hit.IsDirectory)
            {
                highlight = hit;
                return hit.EntryPath ?? string.Empty;
            }
            highlight = hit.Parent;
            return ZipArchiveService.ParentEntryPath(hit.EntryPath);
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
            if (paths == null || paths.Length == 0 ||
                paths.All(p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(_zipPath), StringComparison.OrdinalIgnoreCase)))
            {
                SetDropHighlight(null);
                return;
            }

            Point pos = e.GetPosition(_list);
            FsNode hit = NodeFrom(_list.InputHitTest(pos) as DependencyObject);
            FsNode highlight;
            ResolveDropEntryDir(hit, out highlight);
            SetDropHighlight(highlight);
            e.Effects = DragDropEffects.Copy;

            if (hit != null && hit.IsDirectory && !hit.IsExpanded && !_searchMode)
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
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            EndHover();

            if (_busy || !e.Data.GetDataPresent(DataFormats.FileDrop))
                return;

            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0)
                return;

            FsNode hit = NodeFrom(_list.InputHitTest(e.GetPosition(_list)) as DependencyObject);
            FsNode unused;
            string targetDir = ResolveDropEntryDir(hit, out unused);
            string[] valid = paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
            if (valid.Length == 0)
                return;

            e.Effects = DragDropEffects.Copy;
            Dispatcher.BeginInvoke(new Action(() => Fire(() => AddFilesAsync(targetDir, valid))));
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
            _hoverTimer?.Stop();
        }

        // ------------------------------------------------------------------ operacoes no ZIP

        private string TargetEntryDir()
        {
            FsNode one = SelectedNodes().FirstOrDefault();
            if (one == null || one.IsRoot)
                return string.Empty;
            return one.IsDirectory ? (one.EntryPath ?? string.Empty) : ZipArchiveService.ParentEntryPath(one.EntryPath);
        }

        private async Task AddFilesAsync(string targetDir, string[] paths)
        {
            if (_busy)
                return;
            _busy = true;
            _status.Text = Loc.T("Adicionando ao ZIP…", "Adding to ZIP…");
            try
            {
                await Task.Run(() => ZipArchiveService.AddPaths(_zipPath, targetDir, paths));
            }
            finally
            {
                _busy = false;
            }
            ArchiveChanged?.Invoke();
            await ReloadAsync();
        }

        private void CopySelected()
        {
            List<FsNode> sel = SelectedNodes().Where(n => !n.IsRoot).ToList();
            if (sel.Count == 0)
                return;

            string batch = Path.Combine(_tempDir, "clip_" + Guid.NewGuid().ToString("N"));
            List<string> files = ZipArchiveService.ExtractEntriesToFolder(
                _zipPath,
                sel.Select(x => x.EntryPath).ToList(),
                sel.Select(x => x.IsDirectory).ToList(),
                batch);
            if (files.Count > 0)
            {
                ClipboardFiles.SetFiles(files, false);
                _status.Text = string.Format(Loc.T("{0} item(ns) copiado(s) do ZIP", "{0} item(s) copied from ZIP"), files.Count);
            }
        }

        private async Task PasteAsync(string explicitDir)
        {
            List<string> files;
            bool unused;
            if (!ClipboardFiles.TryGetFiles(out files, out unused))
                return;

            string[] existing = files.Where(f => File.Exists(f) || Directory.Exists(f)).ToArray();
            if (existing.Length == 0)
                return;

            await AddFilesAsync(explicitDir ?? TargetEntryDir(), existing);
        }

        private async Task NewItemAsync(bool folder)
        {
            string parent = TargetEntryDir();
            await Task.Run(() =>
            {
                if (folder)
                    ZipArchiveService.CreateFolder(_zipPath, parent, Loc.T("Nova pasta", "New folder"));
                else
                    ZipArchiveService.CreateFile(_zipPath, parent, Loc.T("Novo arquivo.txt", "New file.txt"));
            });
            ArchiveChanged?.Invoke();
            await ReloadAsync();
        }

        private async Task DeleteAsync()
        {
            List<FsNode> sel = SelectedNodes().Where(n => !n.IsRoot).ToList();
            if (sel.Count == 0)
                return;

            string msg = string.Format(Loc.T("Excluir {0} item(ns) permanentemente do ZIP?", "Permanently delete {0} item(s) from ZIP?"), sel.Count);
            if (MessageBox.Show(msg, "TreeExplorer", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            _busy = true;
            try
            {
                await Task.Run(() => ZipArchiveService.DeleteEntries(
                    _zipPath,
                    sel.Select(x => x.EntryPath).ToList(),
                    sel.Select(x => x.IsDirectory).ToList()));
            }
            finally
            {
                _busy = false;
            }
            ArchiveChanged?.Invoke();
            await ReloadAsync();
        }

        private async Task ExtractAllAsync()
        {
            _status.Text = Loc.T("Extraindo ZIP…", "Extracting ZIP…");
            await Task.Run(() => ShellOps.ExtractZip(_zipPath));
            _status.Text = Loc.T("ZIP extraído na pasta.", "ZIP extracted to folder.");
        }

        private async Task ExtractSelectedAsync()
        {
            List<FsNode> sel = SelectedNodes().Where(n => !n.IsRoot).ToList();
            if (sel.Count == 0)
                return;
            string dest = Path.GetDirectoryName(_zipPath);
            await Task.Run(() => ZipArchiveService.ExtractEntriesToFolder(
                _zipPath,
                sel.Select(x => x.EntryPath).ToList(),
                sel.Select(x => x.IsDirectory).ToList(),
                dest));
            _status.Text = Loc.T("Extraído para a pasta do ZIP.", "Extracted next to ZIP.");
        }

        // ------------------------------------------------------------------ renomear

        private void BeginRename(FsNode node)
        {
            if (node == null || node.IsRoot || _busy || _disposed)
                return;

            EndRename();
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
                VerticalAlignment = VerticalAlignment.Center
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
                    EndRename();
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

        private void EndRename()
        {
            if (_renameBox == null)
                return;
            var host = _renameBox.Parent as Panel;
            host?.Children.Remove(_renameBox);
            if (_renameText != null)
                _renameText.Visibility = Visibility.Visible;
            _renameBox = null;
            _renameNode = null;
            _renameText = null;
        }

        private void CommitRename()
        {
            TextBox tb = _renameBox;
            FsNode node = _renameNode;
            if (tb == null || node == null)
                return;

            string newName = tb.Text.Trim();
            EndRename();
            if (string.Equals(newName, node.Name, StringComparison.Ordinal))
                return;

            string err = ShellOps.ValidateName(newName);
            if (err != null)
            {
                MessageBox.Show(err, "TreeExplorer", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Fire(async () =>
            {
                await Task.Run(() => ZipArchiveService.RenameEntry(_zipPath, node.EntryPath, node.IsDirectory, newName));
                ArchiveChanged?.Invoke();
                await ReloadAsync();
            });
        }

        // ------------------------------------------------------------------ menu

        private void ShowMenu()
        {
            List<FsNode> sel = SelectedNodes();
            FsNode one = sel.Count == 1 ? sel[0] : null;
            var m = new ContextMenu();
            bool clip = false;
            try { clip = Clipboard.ContainsFileDropList(); } catch { }

            if (one != null && !one.IsRoot)
            {
                m.Items.Add(Ui.Item(one.IsDirectory ? (one.IsExpanded ? Loc.T("Recolher", "Collapse") : Loc.T("Expandir", "Expand")) : Loc.T("Visualizar arquivo", "Preview file"),
                    "Enter", null, () =>
                    {
                        if (one.IsDirectory && !_searchMode)
                            Fire(() => ToggleAsync(one));
                        else
                            OpenZipRequested?.Invoke(_zipPath, one.EntryPath);
                    }));
                m.Items.Add(new Separator());
            }

            m.Items.Add(Ui.Item(Loc.T("Explorar ZIP em tela dividida", "Explore ZIP in split view"), null, "\uE8A7",
                () => OpenZipRequested?.Invoke(_zipPath, SelectedEntryPath())));
            m.Items.Add(new Separator());
            m.Items.Add(Ui.Item(Loc.T("Copiar", "Copy"), "Ctrl+C", "\uE8C8", CopySelected, sel.Any(n => !n.IsRoot)));
            m.Items.Add(Ui.Item(Loc.T("Colar aqui", "Paste here"), "Ctrl+V", "\uE77F", () => Fire(() => PasteAsync(null)), clip));
            m.Items.Add(Ui.Item(Loc.T("Nova pasta", "New folder"), null, "\uE8F4", () => Fire(() => NewItemAsync(true))));
            m.Items.Add(Ui.Item(Loc.T("Novo arquivo", "New file"), null, null, () => Fire(() => NewItemAsync(false))));
            m.Items.Add(Ui.Item(Loc.T("Renomear", "Rename"), "F2", "\uE8AC", () => BeginRename(one), one != null && !one.IsRoot));
            m.Items.Add(Ui.Item(Loc.T("Excluir do ZIP", "Delete from ZIP"), "Del", "\uE74D", () => Fire(DeleteAsync), sel.Any(n => !n.IsRoot)));
            m.Items.Add(new Separator());
            m.Items.Add(Ui.Item(Loc.T("Extrair selecionado(s) aqui", "Extract selected here"), null, "\uE896", () => Fire(ExtractSelectedAsync), sel.Any(n => !n.IsRoot)));
            m.Items.Add(Ui.Item(Loc.T("Extrair tudo aqui", "Extract all here"), null, null, () => Fire(ExtractAllAsync)));

            m.PlacementTarget = _list;
            m.Placement = PlacementMode.MousePoint;
            m.IsOpen = true;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _searchTimer.Stop();
            _hoverTimer.Stop();
            if (_searchCts != null)
                _searchCts.Cancel();
            try
            {
                if (Directory.Exists(_tempDir))
                    Directory.Delete(_tempDir, true);
            }
            catch
            {
            }
        }
    }
}