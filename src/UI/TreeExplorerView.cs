using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using QuickLook.Common.Plugin;
using QuickLook.Plugin.TreeExplorer.Model;
using QuickLook.Plugin.TreeExplorer.Services;

namespace QuickLook.Plugin.TreeExplorer.UI
{
    /// <summary>
    /// Tela principal do plugin: arvore (lista plana virtualizada) + preview embutido do QuickLook
    /// + barra de ferramentas com todas as operacoes de arquivo.
    /// </summary>
    internal sealed partial class TreeExplorerView : Grid, IDisposable
    {
        private readonly ContextObject _ctx;
        private readonly Window _window;
        private readonly Pal _pal;
        private string _rootPath;

        private readonly FlatTree _flat = new FlatTree();
        private readonly ListBox _list;
        private readonly PreviewPane _preview;
        private readonly Grid _treePane;
        private readonly GridSplitter _splitter;
        private readonly TextBox _search;
        private readonly TextBlock _searchHint;
        private readonly Button _searchClear;
        private readonly TextBlock _statusLeft;
        private readonly TextBlock _statusRight;
        private readonly Border _busyOverlay;
        private readonly TextBlock _busyText;
        private Button _btnCut, _btnCopy, _btnRename, _btnDelete, _btnPaste;

        private readonly DirWatchers _watch = new DirWatchers();
        private readonly HashSet<string> _dirty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _cutPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly DispatcherTimer _refreshTimer;
        private readonly DispatcherTimer _previewTimer;
        private readonly DispatcherTimer _searchTimer;

        private KeyGuard _guard;
        private ScrollViewer _scroll;

        private bool _isZip;
        private string _parentFolderBeforeZip;
        private string _zipTempDir;

        private bool _showHidden;
        private SortKey _sortKey;
        private bool _sortDesc;
        private bool _previewLeft;
        private double _previewRatio;

        private int _updateDepth;
        private bool _busy;
        private bool _opActive;
        private bool _disposed;

        private bool _searchMode;
        private bool _suppressSearchEvents;
        private CancellationTokenSource _searchCts;
        private HashSet<string> _preSearchExpanded;

        public TreeExplorerView(string rootPath, ContextObject ctx, bool dark)
        {
            _ctx = ctx;
            _window = ctx != null ? ctx.Source as Window : null;
            _rootPath = rootPath;
            _pal = Pal.Create(dark);
            Background = _pal.Bg;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            TextElement.SetForeground(this, _pal.Text);
            TextElement.SetFontSize(this, 13);

            _showHidden = Settings.Get("ShowHidden", false);
            _sortKey = (SortKey)Settings.Get("SortKey", 0);
            _sortDesc = Settings.Get("SortDesc", false);
            _previewLeft = Settings.Get("PreviewLeft", true);
            _previewRatio = Math.Max(0.2, Math.Min(0.8, Settings.Get("PreviewRatio", 0.5)));

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _refreshTimer.Tick += (s, e) => RefreshTick();
            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
            _previewTimer.Tick += (s, e) => PreviewTick();
            _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
            _searchTimer.Tick += (s, e) =>
            {
                _searchTimer.Stop();
                Fire(() => RunSearchAsync(_search.Text));
            };

            // ------------------------------------------------------------ preview
            _preview = new PreviewPane(_pal, ctx);
            _preview.OpenZipRequested += (zp, ep) => Fire(() => OpenZipAsRootAsync(zp, ep));
            _preview.FileSaved += OnPreviewFileSaved;

            // ------------------------------------------------------------ lista (arvore)
            _list = new ListBox
            {
                Style = null,
                Template = Ui.ListTemplate(),
                ItemsSource = _flat,
                ItemTemplate = Ui.RowTemplate(_pal),
                ItemContainerStyle = Ui.RowContainerStyle(_pal),
                SelectionMode = SelectionMode.Extended,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = _pal.Text,
                AllowDrop = true,
                FocusVisualStyle = null,
                IsTextSearchEnabled = true
            };
            TextSearch.SetTextPath(_list, "Name");
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Standard);
            ScrollViewer.SetCanContentScroll(_list, true);

            // ------------------------------------------------------------ busca
            _search = new TextBox
            {
                Style = null,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = _pal.Text,
                CaretBrush = _pal.Text,
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(2, 0, 2, 0)
            };
            _searchHint = new TextBlock
            {
                Text = Loc.T("Buscar nesta pasta (Ctrl+F)", "Search this folder (Ctrl+F)"),
                Foreground = _pal.TextDim,
                FontSize = 12.5,
                IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            };
            _searchClear = Ui.IconButton(_pal, "\uE711", Loc.T("Limpar busca (Esc)", "Clear search (Esc)"), () => _search.Text = string.Empty);
            _searchClear.Padding = new Thickness(6, 3, 6, 3);
            _searchClear.Visibility = Visibility.Collapsed;

            // ------------------------------------------------------------ status
            _statusLeft = new TextBlock { Foreground = _pal.TextDim, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            _statusRight = new TextBlock
            {
                Foreground = _pal.TextDim,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Right
            };

            // ------------------------------------------------------------ painel da arvore
            _busyText = new TextBlock
            {
                Foreground = _pal.Text,
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _busyOverlay = new Border
            {
                Background = _pal.Overlay,
                Visibility = Visibility.Collapsed,
                Child = _busyText
            };

            _treePane = new Grid { Background = _pal.Panel, ClipToBounds = true };
            _treePane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _treePane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _treePane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _treePane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            UIElement bar1 = BuildOpsBar();
            Grid.SetRow(bar1, 0);
            _treePane.Children.Add(bar1);

            UIElement bar2 = BuildViewBar();
            Grid.SetRow(bar2, 1);
            _treePane.Children.Add(bar2);

            var listHost = new Grid();
            listHost.Children.Add(_list);
            listHost.Children.Add(_busyOverlay);
            Grid.SetRow(listHost, 2);
            _treePane.Children.Add(listHost);

            var status = new Border
            {
                Background = _pal.Toolbar,
                BorderBrush = _pal.Border,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(12, 4, 12, 4),
                MinHeight = 26
            };
            var sg = new Grid();
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sg.Children.Add(_statusLeft);
            Grid.SetColumn(_statusRight, 1);
            _statusRight.Margin = new Thickness(16, 0, 0, 0);
            sg.Children.Add(_statusRight);
            status.Child = sg;
            Grid.SetRow(status, 3);
            _treePane.Children.Add(status);

            // ------------------------------------------------------------ divisor
            _splitter = new GridSplitter
            {
                Width = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                ResizeDirection = GridResizeDirection.Columns,
                Background = _pal.Border,
                ShowsPreview = false,
                Cursor = Cursors.SizeWE
            };
            _splitter.DragCompleted += (s, e) => SaveRatio();

            Children.Add(_preview);
            Children.Add(_splitter);
            Children.Add(_treePane);
            ApplyLayout();

            HookListEvents();

            _search.TextChanged += OnSearchTextChanged;
            _search.PreviewKeyDown += OnSearchKeyDown;

            Loaded += OnLoaded;
            PreviewKeyDown += OnViewPreviewKeyDown;
            _watch.Changed += OnDirChangedThread;
        }

        // ================================================================== layout

        private void ApplyLayout()
        {
            ColumnDefinitions.Clear();
            double pr = _previewRatio;
            var cA = new ColumnDefinition { MinWidth = 240 };
            var cS = new ColumnDefinition { Width = new GridLength(6) };
            var cB = new ColumnDefinition { MinWidth = 280 };

            if (_previewLeft)
            {
                cA.Width = new GridLength(pr, GridUnitType.Star);
                cB.Width = new GridLength(1 - pr, GridUnitType.Star);
                SetColumn(_preview, 0);
                SetColumn(_treePane, 2);
            }
            else
            {
                cA.Width = new GridLength(1 - pr, GridUnitType.Star);
                cB.Width = new GridLength(pr, GridUnitType.Star);
                SetColumn(_treePane, 0);
                SetColumn(_preview, 2);
            }

            SetColumn(_splitter, 1);
            ColumnDefinitions.Add(cA);
            ColumnDefinitions.Add(cS);
            ColumnDefinitions.Add(cB);
        }

        private void SaveRatio()
        {
            double wp = _preview.ActualWidth;
            double wt = _treePane.ActualWidth;
            if (wp + wt < 100)
                return;
            _previewRatio = Math.Max(0.2, Math.Min(0.8, wp / (wp + wt)));
            Settings.Set("PreviewRatio", _previewRatio);
        }

        private UIElement BuildOpsBar()
        {
            var wrap = new WrapPanel { Margin = new Thickness(6, 4, 6, 0) };

            wrap.Children.Add(Ui.IconButton(_pal, "\uE74A", Loc.T("Subir um nível (Backspace seleciona a pasta pai)", "Go up one level"), () => Fire(GoUpAsync)));
            wrap.Children.Add(Ui.IconButton(_pal, "\uE72C", Loc.T("Atualizar (F5)", "Refresh (F5)"), () => Fire(ReloadAsync)));
            wrap.Children.Add(Ui.Separator(_pal));
            wrap.Children.Add(Ui.IconButton(_pal, "\uE8F4", Loc.T("Nova pasta (Ctrl+Shift+N)", "New folder (Ctrl+Shift+N)"), () => Fire(() => NewItemAsync(true))));
            wrap.Children.Add(Ui.IconButton(_pal, "\uE8A5", Loc.T("Novo arquivo", "New file"), () => Fire(() => NewItemAsync(false))));
            wrap.Children.Add(Ui.Separator(_pal));
            _btnCut = Ui.IconButton(_pal, "\uE8C6", Loc.T("Recortar (Ctrl+X)", "Cut (Ctrl+X)"), () => CopySelected(true));
            _btnCopy = Ui.IconButton(_pal, "\uE8C8", Loc.T("Copiar (Ctrl+C)", "Copy (Ctrl+C)"), () => CopySelected(false));
            _btnPaste = Ui.IconButton(_pal, "\uE77F", Loc.T("Colar (Ctrl+V)", "Paste (Ctrl+V)"), () => Fire(() => PasteAsync(null)));
            wrap.Children.Add(_btnCut);
            wrap.Children.Add(_btnCopy);
            wrap.Children.Add(_btnPaste);
            wrap.Children.Add(Ui.Separator(_pal));
            _btnRename = Ui.IconButton(_pal, "\uE8AC", Loc.T("Renomear (F2)", "Rename (F2)"), () => BeginRename(SingleSelected()));
            _btnDelete = Ui.IconButton(_pal, "\uE74D", Loc.T("Excluir (Del) — Shift+Del exclui permanentemente", "Delete (Del) — Shift+Del deletes permanently"), () => Fire(() => DeleteAsync(false)));
            wrap.Children.Add(_btnRename);
            wrap.Children.Add(_btnDelete);
            wrap.Children.Add(Ui.Separator(_pal));
            wrap.Children.Add(Ui.IconButton(_pal, "\uE712", Loc.T("Menu completo do Windows (Shift+F10)", "Full Windows menu (Shift+F10)"), () => ShowNativeMenu(true)));

            UpdateCommandStates();
            return wrap;
        }

        private UIElement BuildViewBar()
        {
            var dock = new DockPanel { Margin = new Thickness(6, 2, 6, 6) };

            var right = new StackPanel { Orientation = Orientation.Horizontal };
            var sortBtn = Ui.IconButton(_pal, "\uE8CB", Loc.T("Ordenar", "Sort"), null);
            sortBtn.Click += (s, e) => ShowSortMenu(sortBtn);
            right.Children.Add(sortBtn);
            right.Children.Add(Ui.IconToggle(_pal, "\uE7B3", Loc.T("Mostrar arquivos ocultos", "Show hidden files"), _showHidden, v =>
            {
                _showHidden = v;
                Settings.Set("ShowHidden", v);
                Fire(ReloadAsync);
            }));
            right.Children.Add(Ui.IconButton(_pal, "\uE70E", Loc.T("Recolher tudo", "Collapse all"), () => Fire(CollapseAllAsync)));
            right.Children.Add(Ui.IconButton(_pal, "\uE8AB", Loc.T("Inverter posição do preview (esquerda/direita)", "Swap preview side (left/right)"), () =>
            {
                _previewLeft = !_previewLeft;
                Settings.Set("PreviewLeft", _previewLeft);
                ApplyLayout();
            }));
            right.Children.Add(Ui.Separator(_pal));
            right.Children.Add(Ui.CheckToggle(_pal, "Monaco",
                Loc.T("Usar Monaco Editor para pré-visualizar e editar arquivos de texto", "Use Monaco Editor to preview and edit text files"),
                Settings.Get("UseMonaco", true),
                v => _preview.SetUseMonaco(v)));
            DockPanel.SetDock(right, Dock.Right);
            dock.Children.Add(right);

            var box = new Border
            {
                Background = _pal.Bg,
                BorderBrush = _pal.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Height = 30,
                Margin = new Thickness(2, 0, 6, 0)
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new TextBlock
            {
                Text = "\uE721",
                FontFamily = Ui.Icons,
                FontSize = 12,
                Foreground = _pal.TextDim,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(9, 0, 4, 0)
            };
            g.Children.Add(icon);
            var inner = new Grid();
            inner.Children.Add(_searchHint);
            inner.Children.Add(_search);
            Grid.SetColumn(inner, 1);
            g.Children.Add(inner);
            Grid.SetColumn(_searchClear, 2);
            g.Children.Add(_searchClear);
            box.Child = g;
            dock.Children.Add(box);

            return dock;
        }

        private void ShowSortMenu(FrameworkElement anchor)
        {
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };

            Action<string, SortKey> addKey = (title, key) =>
            {
                var mi = Ui.Item(title, null, null, () =>
                {
                    _sortKey = key;
                    Settings.Set("SortKey", (int)key);
                    Fire(ReloadAsync);
                });
                mi.IsChecked = _sortKey == key;
                menu.Items.Add(mi);
            };

            addKey(Loc.T("Nome", "Name"), SortKey.Name);
            addKey(Loc.T("Tamanho", "Size"), SortKey.Size);
            addKey(Loc.T("Data de modificação", "Date modified"), SortKey.Date);
            addKey(Loc.T("Tipo", "Type"), SortKey.Type);
            menu.Items.Add(new Separator());

            var asc = Ui.Item(Loc.T("Crescente", "Ascending"), null, null, () =>
            {
                _sortDesc = false;
                Settings.Set("SortDesc", false);
                Fire(ReloadAsync);
            });
            asc.IsChecked = !_sortDesc;
            menu.Items.Add(asc);

            var desc = Ui.Item(Loc.T("Decrescente", "Descending"), null, null, () =>
            {
                _sortDesc = true;
                Settings.Set("SortDesc", true);
                Fire(ReloadAsync);
            });
            desc.IsChecked = _sortDesc;
            menu.Items.Add(desc);

            menu.IsOpen = true;
        }

        // ================================================================== ciclo de vida

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoaded;
            _guard = new KeyGuard(GetWin());
            UpdateTitle();
            Fire(async () =>
            {
                await LoadRootAsync(_rootPath, null, null);
                if (!_disposed)
                    FocusList();
            });
        }

                public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            _refreshTimer.Stop();
            _previewTimer.Stop();
            _searchTimer.Stop();
            if (_searchCts != null)
                _searchCts.Cancel();

            EndRename(false);
            _watch.Dispose();
            if (_guard != null)
                _guard.Dispose();
            _preview.Dispose();
            CleanupZipTemp();
        }

        private string EnsureZipTempDir()
        {
            if (string.IsNullOrEmpty(_zipTempDir))
                _zipTempDir = Path.Combine(Path.GetTempPath(), "TreeExplorer_View_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_zipTempDir);
            return _zipTempDir;
        }

        private void CleanupZipTemp()
        {
            if (string.IsNullOrEmpty(_zipTempDir))
                return;
            try
            {
                if (Directory.Exists(_zipTempDir))
                    Directory.Delete(_zipTempDir, true);
            }
            catch
            {
            }
            _zipTempDir = null;
        }

        private void OnPreviewFileSaved(string savedPath)
        {
            if (_disposed || string.IsNullOrEmpty(savedPath))
                return;

            FsNode n = FindNode(savedPath);
            if (n != null && !n.IsDirectory && File.Exists(savedPath))
            {
                try
                {
                    var fi = new FileInfo(savedPath);
                    n.UpdateStats(fi.Length, fi.LastWriteTime);
                    UpdateStatus();
                }
                catch
                {
                }
            }
        }

        private Window GetWin()
        {
            return _window ?? Window.GetWindow(this);
        }

        private IntPtr Hwnd()
        {
            Window w = GetWin();
            return w == null ? IntPtr.Zero : new WindowInteropHelper(w).Handle;
        }

        private async void Fire(Func<Task> work)
        {
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        private void ShowError(string message)
        {
            if (_disposed)
                return;
            try
            {
                Window w = GetWin();
                if (w != null)
                    MessageBox.Show(w, message, "TreeExplorer", MessageBoxButton.OK, MessageBoxImage.Warning);
                else
                    MessageBox.Show(message, "TreeExplorer", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch
            {
                // ignorado
            }
        }

        private void SetBusy(bool busy, string text)
        {
            _busy = busy;
            _busyText.Text = text ?? string.Empty;
            _busyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            UpdateCommandStates();
        }

        private void FocusList()
        {
            if (_renameBox != null)
                return;
            ListBoxItem c = _list.SelectedItem == null ? null : _list.ItemContainerGenerator.ContainerFromItem(_list.SelectedItem) as ListBoxItem;
            if (c != null)
                c.Focus();
            else
                _list.Focus();
        }

        // ================================================================== utilidades

        internal static string PathKey(string p)
        {
            return string.IsNullOrEmpty(p) ? string.Empty : p.TrimEnd('\\', '/');
        }

        private FsNode FindNode(string path)
        {
            string k = PathKey(path);
            for (int i = 0; i < _flat.Count; i++)
            {
                if (string.Equals(PathKey(_flat[i].FullPath), k, StringComparison.OrdinalIgnoreCase))
                    return _flat[i];
            }
            return null;
        }

        private List<FsNode> SelectedNodes()
        {
            return _list.SelectedItems.Cast<FsNode>().ToList();
        }

        private FsNode SingleSelected()
        {
            return _list.SelectedItems.Count == 1 ? (FsNode)_list.SelectedItems[0] : null;
        }

        private List<string> SelectedPaths()
        {
            return _list.SelectedItems.Cast<FsNode>().Select(n => n.FullPath).ToList();
        }

        private HashSet<string> ExpandedPaths()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FsNode n in _flat)
            {
                if (n.IsDirectory && n.IsExpanded)
                    set.Add(n.FullPath);
            }
            return set;
        }

        private static bool IsDescendant(FsNode node, FsNode ancestor)
        {
            for (FsNode p = node.Parent; p != null; p = p.Parent)
            {
                if (ReferenceEquals(p, ancestor))
                    return true;
            }
            return false;
        }

        private ScrollViewer ListScroll()
        {
            if (_scroll == null)
                _scroll = Ui.FindChild<ScrollViewer>(_list);
            return _scroll;
        }

        private double ScrollOffset()
        {
            ScrollViewer sv = ListScroll();
            return sv == null ? 0 : sv.VerticalOffset;
        }

        private void RestoreScroll(double offset)
        {
            ScrollViewer sv = ListScroll();
            if (sv != null)
                sv.ScrollToVerticalOffset(offset);
        }

        private void ReselectPaths(IEnumerable<string> paths, FsNode fallback)
        {
            var set = new HashSet<string>(paths.Select(PathKey), StringComparer.OrdinalIgnoreCase);
            _list.SelectedItems.Clear();
            foreach (FsNode n in _flat)
            {
                if (set.Contains(PathKey(n.FullPath)))
                    _list.SelectedItems.Add(n);
            }
            if (_list.SelectedItems.Count == 0 && fallback != null && _flat.Contains(fallback))
                _list.SelectedItems.Add(fallback);
        }

        private void SelectOnly(FsNode node)
        {
            if (node == null)
                return;
            _list.SelectedItems.Clear();
            _list.SelectedItems.Add(node);
            _list.ScrollIntoView(node);
        }

        // ================================================================== carregar / expandir / recolher

        private async Task LoadRootAsync(string path, HashSet<string> reexpand, IList<string> selectPaths)
        {
            _rootPath = path;
            _isZip = ZipArchiveService.IsZipFile(path);
            EndRename(false);

            _updateDepth++;
            try
            {
                _watch.Clear();
                _flat.ReplaceAll(new FsNode[0]);
                FsNode root = _isZip ? ZipArchiveService.CreateRoot(path) : FsNode.CreateRoot(path);
                root.IsCut = _cutPaths.Contains(root.FullPath);
                _flat.Add(root);

                await ExpandCoreAsync(root, reexpand);
                if (_disposed)
                    return;

                if (selectPaths != null && selectPaths.Count > 0)
                    ReselectPaths(selectPaths, root);
                else
                    SelectOnly(root);
            }
            finally
            {
                _updateDepth--;
            }

            OnSelectionChanged();
            UpdateTitle();
        }

        private async Task ExpandCoreAsync(FsNode node, HashSet<string> reexpand)
        {
            if (!node.IsDirectory)
                return;

            int token = ++node.LoadVersion;
            node.IsExpanded = true;
            node.IsLoading = true;

            bool showHidden = _showHidden;
            SortKey key = _sortKey;
            bool desc = _sortDesc;
            bool isZip = _isZip;
            string zipPath = _rootPath;
            string entryDir = node.EntryPath ?? string.Empty;
            string dir = node.FullPath;

            ScanResult res = await Task.Run(() =>
                isZip ? ZipArchiveService.ScanDir(zipPath, entryDir, key, desc)
                      : Scanner.ScanDir(dir, showHidden, key, desc));
            if (_disposed || token != node.LoadVersion)
                return; // substituido por outra operacao (recolhido/atualizado)

            node.IsLoading = false;
            int idx = _flat.IndexOf(node);
            if (!node.IsExpanded || idx < 0)
                return;

            foreach (FsNode k in res.Items)
            {
                k.Parent = node;
                k.Depth = node.Depth + 1;
                if (_cutPaths.Count > 0 && _cutPaths.Contains(k.FullPath))
                    k.IsCut = true;
            }

            InsertNodes(idx + 1, res.Items);
            if (!isZip)
                _watch.Watch(dir);

            if (res.Error != null)
                SetStatusMessage(res.Error);

            if (reexpand != null && reexpand.Count > 0)
            {
                foreach (FsNode k in res.Items.Where(x => x.IsDirectory && reexpand.Contains(x.FullPath)).ToList())
                {
                    if (_disposed || token != node.LoadVersion)
                        return;
                    await ExpandCoreAsync(k, reexpand);
                }
            }
        }

        private void CollapseCore(FsNode node)
        {
            node.LoadVersion++;
            node.IsLoading = false;
            if (!node.IsExpanded)
                return;

            node.IsExpanded = false;
            int idx = _flat.IndexOf(node);
            if (idx < 0)
                return;

            int count = 0;
            while (idx + 1 + count < _flat.Count && _flat[idx + 1 + count].Depth > node.Depth)
                count++;

            bool selectionTouched = count > 0 && _list.SelectedItems.Cast<FsNode>().Any(s => IsDescendant(s, node));
            RemoveNodes(idx + 1, count);
            _watch.UnwatchUnder(node.FullPath);

            if (selectionTouched && _list.SelectedItems.Count == 0)
                _list.SelectedItems.Add(node);
        }

        private void InsertNodes(int index, List<FsNode> items)
        {
            if (!_flat.WillReset(items.Count))
            {
                _flat.InsertRangeAt(index, items);
                return;
            }

            List<FsNode> sel = SelectedNodes();
            double off = ScrollOffset();
            _updateDepth++;
            try
            {
                _flat.InsertRangeAt(index, items);
                RestoreSelection(sel);
                RestoreScroll(off);
            }
            finally
            {
                _updateDepth--;
            }
        }

        private void RemoveNodes(int index, int count)
        {
            if (!_flat.WillReset(count))
            {
                _flat.RemoveRangeAt(index, count);
                return;
            }

            List<FsNode> sel = SelectedNodes();
            double off = ScrollOffset();
            _updateDepth++;
            try
            {
                _flat.RemoveRangeAt(index, count);
                RestoreSelection(sel);
                RestoreScroll(off);
            }
            finally
            {
                _updateDepth--;
            }
        }

        private void RestoreSelection(List<FsNode> nodes)
        {
            var keep = new HashSet<FsNode>(nodes);
            _list.SelectedItems.Clear();
            foreach (FsNode n in _flat)
            {
                if (keep.Contains(n))
                    _list.SelectedItems.Add(n);
            }
        }

        private async Task ToggleAsync(FsNode node)
        {
            if (node == null || !node.IsDirectory || _searchMode)
                return;

            if (node.IsExpanded)
            {
                CollapseCore(node);
            }
            else
            {
                await ExpandCoreAsync(node, null);
            }
        }

        private async Task RefreshNodeAsync(FsNode node)
        {
            int idx = _flat.IndexOf(node);
            if (idx < 0 || !node.IsExpanded || _searchMode)
                return;

            var reexp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = idx + 1; i < _flat.Count && _flat[i].Depth > node.Depth; i++)
            {
                if (_flat[i].IsDirectory && _flat[i].IsExpanded)
                    reexp.Add(_flat[i].FullPath);
            }

            List<string> sel = SelectedPaths();
            double off = ScrollOffset();

            _updateDepth++;
            try
            {
                CollapseCore(node);
                await ExpandCoreAsync(node, reexp);
                if (_disposed)
                    return;
                ReselectPaths(sel, node);
                RestoreScroll(off);
            }
            finally
            {
                _updateDepth--;
            }

            OnSelectionChanged();
        }

        private async Task RefreshDirsAsync(IEnumerable<string> dirs)
        {
            if (_disposed)
                return;

            if (_searchMode)
            {
                await RunSearchAsync(_search.Text);
                return;
            }

            foreach (string d in dirs.Where(x => !string.IsNullOrEmpty(x)).Select(PathKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                FsNode n = FindNode(d);
                if (n != null && n.IsExpanded)
                    await RefreshNodeAsync(n);
            }
        }

        private async Task ReloadAsync()
        {
            if (_searchMode)
            {
                await RunSearchAsync(_search.Text);
                return;
            }

            HashSet<string> exp = ExpandedPaths();
            List<string> sel = SelectedPaths();
            await LoadRootAsync(_rootPath, exp, sel);
        }

        private async Task CollapseAllAsync()
        {
            if (_searchMode)
                return;
            await LoadRootAsync(_rootPath, null, null);
        }

        private async Task OpenZipAsRootAsync(string zipPath, string entryPath)
        {
            if (_disposed || !ZipArchiveService.IsZipFile(zipPath))
                return;
            if (!_isZip)
                _parentFolderBeforeZip = _rootPath;
            string selectTarget = string.IsNullOrEmpty(entryPath)
                ? null
                : ZipArchiveService.EntryFullPath(zipPath, entryPath);
            await SetRootAsync(zipPath, selectTarget);
        }

        private async Task GoUpAsync()
        {
            if (_isZip && !string.IsNullOrEmpty(_parentFolderBeforeZip) && Directory.Exists(_parentFolderBeforeZip))
            {
                string back = _parentFolderBeforeZip;
                string prevZip = _rootPath;
                _parentFolderBeforeZip = null;
                await SetRootAsync(back, prevZip);
                return;
            }

            DirectoryInfo parent = Directory.GetParent(PathKey(_rootPath) + "\\");
            if (parent == null)
                return;
            await SetRootAsync(parent.FullName, _rootPath);
        }

        private async Task SetRootAsync(string dir, string selectAfter)
        {
            if (_searchMode)
            {
                _suppressSearchEvents = true;
                _search.Text = string.Empty;
                _suppressSearchEvents = false;
                CancelSearch();
                _searchMode = false;
            }

            await LoadRootAsync(dir, null, selectAfter == null ? null : new[] { selectAfter });
            if (selectAfter != null)
                await RevealAsync(selectAfter);
        }

        /// <summary>Expande todas as pastas ate o item e o seleciona.</summary>
        private async Task RevealAsync(string path)
        {
            string full = PathKey(path);
            string root = PathKey(_rootPath);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return;

            var chain = new List<string>();
            string cur = Path.GetDirectoryName(full);
            while (!string.IsNullOrEmpty(cur) && PathKey(cur).Length >= root.Length)
            {
                chain.Insert(0, PathKey(cur));
                if (string.Equals(PathKey(cur), root, StringComparison.OrdinalIgnoreCase))
                    break;
                cur = Path.GetDirectoryName(cur);
            }

            foreach (string dir in chain)
            {
                FsNode n = FindNode(dir);
                if (n == null)
                    return;
                if (!n.IsExpanded)
                    await ExpandCoreAsync(n, null);
            }

            FsNode target = FindNode(full);
            if (target != null)
            {
                SelectOnly(target);
                FocusList();
            }
        }

        // ================================================================== selecao / preview / status

        private void OnSelectionChanged()
        {
            if (_disposed)
                return;
            UpdateStatus();
            UpdateCommandStates();
            _previewTimer.Stop();
            _previewTimer.Start();
        }

                private void PreviewTick()
        {
            _previewTimer.Stop();
            if (_disposed)
                return;

            List<FsNode> sel = SelectedNodes();
            if (_isZip && sel.Count == 1 && !sel[0].IsDirectory && !sel[0].IsRoot)
            {
                FsNode n = sel[0];
                Fire(async () =>
                {
                    string tmp = await Task.Run(() => ZipArchiveService.ExtractEntryToTemp(_rootPath, n.EntryPath, EnsureZipTempDir()));
                    if (_disposed)
                        return;
                    List<FsNode> now = SelectedNodes();
                    if (now.Count == 1 && ReferenceEquals(now[0], n))
                        _preview.ShowZipEntry(_rootPath, n.EntryPath, tmp, n, false);
                });
                UpdateTitle();
                return;
            }

            _preview.ShowSelection(sel, false);
            UpdateTitle();
        }

                private void UpdateTitle()
        {
            if (_ctx == null)
                return;
            try
            {
                string root = _isZip ? Path.GetFileName(_rootPath) : FsNode.CreateRoot(_rootPath).Name;
                FsNode one = SingleSelected();
                _ctx.Title = one == null || one.IsRoot ? root : root + "  ›  " + one.Name;
            }
            catch
            {
                // ignorado
            }
        }

        private void UpdateCommandStates()
        {
            bool any = _list != null && _list.SelectedItems.Count > 0;
            bool mutable = any && _list.SelectedItems.Cast<FsNode>().Any(n => !n.IsRoot);
            if (_btnCut != null) _btnCut.IsEnabled = mutable && !_busy;
            if (_btnCopy != null) _btnCopy.IsEnabled = any && !_busy;
            if (_btnDelete != null) _btnDelete.IsEnabled = mutable && !_busy;
            if (_btnRename != null) _btnRename.IsEnabled = _list != null && _list.SelectedItems.Count == 1 && !((FsNode)_list.SelectedItems[0]).IsRoot && !_busy;
            if (_btnPaste != null) _btnPaste.IsEnabled = !_busy;
        }

        private void UpdateStatus()
        {
            int total = _flat.Count;
            string left = _searchMode
                ? string.Format(Loc.T("{0} resultado(s)", "{0} result(s)"), total)
                : string.Format(Loc.T("{0} itens visíveis", "{0} visible items"), total);

            List<FsNode> sel = SelectedNodes();
            if (sel.Count > 0)
            {
                long size = sel.Where(n => !n.IsDirectory && n.Size > 0).Sum(n => n.Size);
                left += "   •   " + string.Format(Loc.T("{0} selecionado(s)", "{0} selected"), sel.Count);
                if (size > 0)
                    left += "  (" + Fmt.Size(size) + ")";
            }

            _statusLeft.Text = left;
            _statusRight.Text = sel.Count == 1 ? sel[0].FullPath : (sel.Count == 0 ? PathKey(_rootPath) : string.Empty);
        }

        private void SetStatusMessage(string text)
        {
            _statusRight.Text = text;
        }

        // ================================================================== monitoramento de pastas

        private void OnDirChangedThread(string dir)
        {
            if (_disposed)
                return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed || _opActive)
                    return;
                _dirty.Add(PathKey(dir));
                _refreshTimer.Stop();
                _refreshTimer.Start();
            }));
        }

        private void RefreshTick()
        {
            _refreshTimer.Stop();
            if (_disposed)
                return;

            if (_busy || _updateDepth > 0 || _renameBox != null || _dragging)
            {
                _refreshTimer.Start();
                return;
            }

            List<string> dirs = _dirty.ToList();
            _dirty.Clear();
            if (dirs.Count > 0)
                Fire(() => RefreshDirsAsync(dirs));
        }

        // ================================================================== busca

        private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
        {
            bool has = _search.Text.Length > 0;
            _searchHint.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            _searchClear.Visibility = has ? Visibility.Visible : Visibility.Collapsed;

            if (_suppressSearchEvents)
                return;
            _searchTimer.Stop();
            _searchTimer.Start();
        }

        private void OnSearchKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    if (_search.Text.Length > 0)
                        _search.Text = string.Empty;
                    else
                        FocusList();
                    e.Handled = true;
                    break;
                case Key.Enter:
                    _searchTimer.Stop();
                    Fire(() => RunSearchAsync(_search.Text));
                    e.Handled = true;
                    break;
                case Key.Down:
                    FocusList();
                    e.Handled = true;
                    break;
            }
        }

        private void CancelSearch()
        {
            if (_searchCts != null)
            {
                _searchCts.Cancel();
                _searchCts = null;
            }
        }

        private async Task RunSearchAsync(string text)
        {
            CancelSearch();
            text = (text ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                await ExitSearchAsync(null);
                return;
            }

            if (!_searchMode)
            {
                _preSearchExpanded = ExpandedPaths();
                _searchMode = true;
            }

            var cts = new CancellationTokenSource();
            _searchCts = cts;
            SetStatusMessage(Loc.T("Buscando…", "Searching…"));

            string root = _rootPath;
            bool hidden = _showHidden;
            bool isZip = _isZip;
            List<FsNode> results;
            try
            {
                results = await Task.Run(() =>
                    isZip ? ZipArchiveService.Search(root, text, 3000, cts.Token)
                          : Scanner.Search(root, text, hidden, 3000, cts.Token), cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_disposed || cts.IsCancellationRequested)
                return;

            _updateDepth++;
            try
            {
                foreach (FsNode n in results)
                {
                    if (_cutPaths.Contains(n.FullPath))
                        n.IsCut = true;
                }
                _flat.ReplaceAll(results);
                _watch.Clear();
            }
            finally
            {
                _updateDepth--;
            }

            OnSelectionChanged();
            if (results.Count >= 3000)
                SetStatusMessage(Loc.T("Mostrando os primeiros 3000 resultados — refine a busca.", "Showing the first 3000 results — refine your search."));
        }

        private async Task ExitSearchAsync(string selectPath)
        {
            if (!_searchMode)
                return;

            CancelSearch();
            _searchMode = false;
            HashSet<string> exp = _preSearchExpanded;
            _preSearchExpanded = null;

            await LoadRootAsync(_rootPath, exp, selectPath == null ? null : new[] { selectPath });
            if (selectPath != null)
                await RevealAsync(selectPath);
        }

        private async Task RevealFromSearchAsync(string path)
        {
            _suppressSearchEvents = true;
            _search.Text = string.Empty;
            _suppressSearchEvents = false;
            await ExitSearchAsync(path);
        }
    }
}
