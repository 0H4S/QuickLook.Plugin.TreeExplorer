using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuickLook.Common.Plugin;
using QuickLook.Plugin.TreeExplorer.Model;
using QuickLook.Plugin.TreeExplorer.Services;

namespace QuickLook.Plugin.TreeExplorer.UI
{
    /// <summary>
    /// Painel de preview: hospeda DENTRO do plugin o visualizador que o proprio QuickLook usaria
    /// para o item selecionado (imagem, PDF, video, codigo, Office, ZIP...). Pastas e arquivos sem
    /// visualizador usam o painel de informacoes padrao do QuickLook.
    /// </summary>
    internal sealed class PreviewPane : Grid, IDisposable
    {
        private readonly Pal _pal;
        private readonly ContextObject _parentCtx;

        private readonly Image _icon;
        private readonly TextBlock _title;
        private readonly TextBlock _subtitle;
        private readonly Button _openButton;
        private readonly StackPanel _modeGroup;
        private readonly System.Windows.Controls.Primitives.ToggleButton _btnPreviewMode;
        private readonly System.Windows.Controls.Primitives.ToggleButton _btnRawMode;
        private readonly TextBlock _saveStatus;
        private readonly ContentPresenter _host;
        private readonly TextBlock _message;
        private readonly Border _busy;

        private IViewer _viewer;
        private ContextObject _childCtx;
        private MonacoPreviewControl _monaco;
        private ZipPreviewControl _zipControl;
        private string _path;
        private string _monacoDiskPath;
        private string _zipExtractedPath;
        private string _activeZipPath;
        private string _activeZipEntryPath;
        private FsNode _activeZipNode;
        private bool _currentIsDirectory;
        private bool _useMonaco;
        private bool _rawMode;
        private bool _showingMonaco;
        private CancellationTokenSource _cts;

        public event Action<string, string> OpenZipRequested;
        public event Action<string> FileSaved;

        public bool IsEditorFocused => _showingMonaco && _monaco != null && _monaco.IsEditorFocused;

        public PreviewPane(Pal pal, ContextObject parentCtx)
        {
            _pal = pal;
            _parentCtx = parentCtx;
            _useMonaco = Settings.Get("UseMonaco", true);
            _rawMode = Settings.Get("MonacoRawMode", false);
            Background = pal.Panel;
            ClipToBounds = true;

            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // ---- cabecalho
            var header = new Border
            {
                Background = pal.Toolbar,
                BorderBrush = pal.Border,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(12, 8, 8, 8),
                MinHeight = 56
            };
            var dock = new DockPanel();

            var rightBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };

            _saveStatus = new TextBlock
            {
                Foreground = pal.TextDim,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            rightBar.Children.Add(_saveStatus);

            _modeGroup = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Visibility = Visibility.Collapsed
            };
            _btnPreviewMode = CreateModeButton(Loc.T("Pré-visualização", "Preview"), !_rawMode, () => SetMonacoMode(false));
            _btnRawMode = CreateModeButton("Raw", _rawMode, () => SetMonacoMode(true));
            _modeGroup.Children.Add(_btnPreviewMode);
            _modeGroup.Children.Add(_btnRawMode);
            rightBar.Children.Add(_modeGroup);

            _openButton = Ui.IconButton(_pal, "\uE8A7", Loc.T("Abrir no programa padrão (Enter)", "Open with default app (Enter)"), OpenCurrent);
            _openButton.VerticalAlignment = VerticalAlignment.Center;
            rightBar.Children.Add(_openButton);

            DockPanel.SetDock(rightBar, Dock.Right);
            dock.Children.Add(rightBar);

            _icon = new Image
            {
                Width = 32,
                Height = 32,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
            DockPanel.SetDock(_icon, Dock.Left);
            dock.Children.Add(_icon);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _title = new TextBlock
            {
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = pal.Text,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _subtitle = new TextBlock
            {
                FontSize = 11.5,
                Foreground = pal.TextDim,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            };
            texts.Children.Add(_title);
            texts.Children.Add(_subtitle);
            dock.Children.Add(texts);
            header.Child = dock;
            SetRow(header, 0);
            Children.Add(header);

            // ---- corpo
            var body = new Grid();
            _host = new ContentPresenter
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            body.Children.Add(_host);

            _message = new TextBlock
            {
                Foreground = pal.TextDim,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24),
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(_message);

            _busy = new Border
            {
                Background = pal.Overlay,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = Loc.T("Carregando preview…", "Loading preview…"),
                    Foreground = pal.TextDim,
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            body.Children.Add(_busy);

            SetRow(body, 1);
            Children.Add(body);

            ShowEmpty();
        }

        // ------------------------------------------------------------------ API

        private System.Windows.Controls.Primitives.ToggleButton CreateModeButton(string label, bool isChecked, Action onClick)
        {
            var tb = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = new TextBlock { Text = label, FontSize = 11.5, Foreground = _pal.Text },
                IsChecked = isChecked,
                Focusable = false,
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(1, 0, 1, 0),
                Background = isChecked ? _pal.Selection : Brushes.Transparent,
                BorderBrush = _pal.Border,
                BorderThickness = new Thickness(1)
            };
            tb.Click += (s, e) => onClick();
            return tb;
        }

        private void UpdateModeButtons()
        {
            _btnPreviewMode.IsChecked = !_rawMode;
            _btnRawMode.IsChecked = _rawMode;
            _btnPreviewMode.Background = !_rawMode ? _pal.Selection : Brushes.Transparent;
            _btnRawMode.Background = _rawMode ? _pal.Selection : Brushes.Transparent;
        }

        private void SetMonacoMode(bool raw)
        {
            _rawMode = raw;
            Settings.Set("MonacoRawMode", raw);
            UpdateModeButtons();
            if (_showingMonaco && _monaco != null)
                _monaco.SetMode(raw);
        }

        public void SetUseMonaco(bool enabled)
        {
            if (_useMonaco == enabled)
                return;
            _useMonaco = enabled;
            Settings.Set("UseMonaco", enabled);

            if (!string.IsNullOrEmpty(_activeZipPath) && !string.IsNullOrEmpty(_activeZipEntryPath) && !string.IsNullOrEmpty(_zipExtractedPath) && _activeZipNode != null)
            {
                ShowZipEntry(_activeZipPath, _activeZipEntryPath, _zipExtractedPath, _activeZipNode, true);
            }
            else if (!string.IsNullOrEmpty(_path) && !_currentIsDirectory)
            {
                LoadViewer(_path, false);
            }
        }

        public void ShowSelection(IList<FsNode> nodes, bool force)
        {
            if (nodes == null || nodes.Count == 0)
            {
                CancelBackground();
                Release();
                ShowEmpty();
                return;
            }

            if (nodes.Count > 1)
            {
                ShowSummary(nodes);
                return;
            }

            FsNode n = nodes[0];
            if (!force && (_viewer != null || _showingMonaco || _zipControl != null) &&
                string.Equals(_path, n.FullPath, StringComparison.OrdinalIgnoreCase))
                return;

            CancelBackground();
            SetHeader(n);
            LoadViewer(n.FullPath, n.IsDirectory);
        }

        public void ShowZipEntry(string zipPath, string entryPath, string extractedPath, FsNode node, bool force)
        {
            if (node == null)
                return;

            if (!force && (_viewer != null || _showingMonaco) &&
                string.Equals(_path, node.FullPath, StringComparison.OrdinalIgnoreCase))
                return;

            CancelBackground();
            SetHeader(node);
            Teardown();

            _path = node.FullPath;
            _currentIsDirectory = node.IsDirectory;
            _zipExtractedPath = extractedPath;
            _activeZipPath = zipPath;
            _activeZipEntryPath = entryPath;
            _activeZipNode = node;
            _message.Visibility = Visibility.Collapsed;

            if (node.IsDirectory || string.IsNullOrEmpty(extractedPath) || !File.Exists(extractedPath))
            {
                StartDefaultOrExternal(null, true);
                return;
            }

            if (_useMonaco && MonacoPreviewControl.CanHandle(extractedPath))
            {
                ShowMonacoFile(extractedPath);
                return;
            }

            StartExternalViewer(extractedPath);
        }

        /// <summary>Libera o visualizador atual (solta handles de arquivo antes de renomear/excluir/mover).</summary>
        public void Release()
        {
            Teardown();
            _path = null;
        }

        public void Dispose()
        {
            CancelBackground();
            Teardown();
            if (_monaco != null)
            {
                _monaco.Dispose();
                _monaco = null;
            }
        }

        // ------------------------------------------------------------------ interno

        private void ShowEmpty()
        {
            _icon.Source = null;
            _title.Text = Loc.T("Preview", "Preview");
            _subtitle.Text = Loc.T("Selecione um item na árvore para visualizar", "Select an item in the tree to preview it");
            _openButton.Visibility = Visibility.Collapsed;
            _modeGroup.Visibility = Visibility.Collapsed;
            _saveStatus.Text = string.Empty;
            ShowMessage(Loc.T("Selecione um arquivo ou pasta na árvore.\nO preview usa os visualizadores do próprio QuickLook.",
                "Select a file or folder in the tree.\nThe preview uses QuickLook's own viewers."));
        }

        private void SetHeader(FsNode n)
        {
            _icon.Source = n.Icon;
            _title.Text = n.Name;

            var parts = new List<string>();
            string type = ShellIcons.GetTypeName(n.IsArchiveEntry ? n.Name : n.FullPath, n.IsDirectory);
            if (!string.IsNullOrEmpty(type))
                parts.Add(type);
            if (!n.IsDirectory && n.Size >= 0)
                parts.Add(Fmt.Size(n.Size));
            if (n.Modified != DateTime.MinValue)
                parts.Add(n.Modified.ToString("g"));
            _subtitle.Text = string.Join("  •  ", parts);
            _openButton.Visibility = Visibility.Visible;
        }

        private void ShowMessage(string text)
        {
            _message.Text = text;
            _message.Visibility = Visibility.Visible;
        }

        private void OpenCurrent()
        {
            string target = !string.IsNullOrEmpty(_monacoDiskPath) && File.Exists(_monacoDiskPath)
                ? _monacoDiskPath
                : _path;
            if (string.IsNullOrEmpty(target))
                return;
            if (!string.IsNullOrEmpty(_activeZipPath) && !File.Exists(target))
                return;
            try
            {
                ShellOps.Open(target);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "TreeExplorer", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void CancelBackground()
        {
            if (_cts != null)
            {
                _cts.Cancel();
                _cts = null;
            }
        }

        private void LoadViewer(string path, bool isDirectory)
        {
            Teardown();
            _path = path;
            _currentIsDirectory = isDirectory;
            _message.Visibility = Visibility.Collapsed;

            if (!isDirectory && ZipArchiveService.IsZipFile(path))
            {
                ShowZipControl(path);
                return;
            }

            if (!isDirectory && _useMonaco && MonacoPreviewControl.CanHandle(path))
            {
                ShowMonacoFile(path);
                return;
            }

            StartDefaultOrExternal(path, isDirectory);
        }

        private void ShowZipControl(string zipPath)
        {
            _zipControl = new ZipPreviewControl(_pal, zipPath);
            _zipControl.OpenZipRequested += (zp, ep) => OpenZipRequested?.Invoke(zp, ep);
            _zipControl.ArchiveChanged += () => FileSaved?.Invoke(zipPath);
            _host.HorizontalAlignment = HorizontalAlignment.Stretch;
            _host.VerticalAlignment = VerticalAlignment.Stretch;
            _host.Content = _zipControl;
        }

        private void ShowMonacoFile(string diskPath)
        {
            if (_monaco == null)
            {
                _monaco = new MonacoPreviewControl(_pal);
                _monaco.SaveStatusChanged += status =>
                {
                    if (!Dispatcher.CheckAccess())
                    {
                        Dispatcher.BeginInvoke(new Action(() => _saveStatus.Text = status ?? string.Empty));
                        return;
                    }
                    _saveStatus.Text = status ?? string.Empty;
                };
                _monaco.FileSaved += OnMonacoFileSaved;
            }

            _monacoDiskPath = diskPath;
            _showingMonaco = true;
            _modeGroup.Visibility = Visibility.Visible;
            UpdateModeButtons();

            _host.HorizontalAlignment = HorizontalAlignment.Stretch;
            _host.VerticalAlignment = VerticalAlignment.Stretch;
            _host.Content = _monaco;
            _monaco.LoadFile(diskPath, _rawMode);
        }

        private void OnMonacoFileSaved(string savedDiskPath)
        {
            if (!string.IsNullOrEmpty(_activeZipPath) && !string.IsNullOrEmpty(_activeZipEntryPath) &&
                string.Equals(savedDiskPath, _monacoDiskPath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    ZipArchiveService.UpdateEntryFromFile(_activeZipPath, _activeZipEntryPath, savedDiskPath);
                    if (_activeZipNode != null && File.Exists(savedDiskPath))
                    {
                        var fi = new FileInfo(savedDiskPath);
                        _activeZipNode.UpdateStats(fi.Length, fi.LastWriteTime);
                        SetHeader(_activeZipNode);
                    }
                }
                catch (Exception ex)
                {
                    _saveStatus.Text = Loc.T("Erro ZIP: ", "ZIP error: ") + ex.Message;
                }
                FileSaved?.Invoke(_activeZipPath);
                return;
            }

            if (File.Exists(savedDiskPath))
            {
                try
                {
                    var fi = new FileInfo(savedDiskPath);
                    string subtitle = _subtitle.Text;
                    if (!string.IsNullOrEmpty(subtitle))
                    {
                        var parts = new List<string>();
                        string type = ShellIcons.GetTypeName(savedDiskPath, false);
                        if (!string.IsNullOrEmpty(type))
                            parts.Add(type);
                        parts.Add(Fmt.Size(fi.Length));
                        parts.Add(fi.LastWriteTime.ToString("g"));
                        _subtitle.Text = string.Join("  •  ", parts);
                    }
                }
                catch
                {
                }
            }
            FileSaved?.Invoke(savedDiskPath);
        }

        private void StartDefaultOrExternal(string path, bool isDirectory)
        {
            if (!isDirectory && !string.IsNullOrEmpty(path))
            {
                StartExternalViewer(path);
                return;
            }

            IViewer def = QuickLookBridge.CreateDefaultViewer();
            if (def == null || string.IsNullOrEmpty(path) || !TryStart(def, path))
                ShowMessage(Loc.T("Não foi possível gerar o preview deste item.", "The preview could not be generated for this item."));
        }

        private void StartExternalViewer(string path)
        {
            IViewer viewer = QuickLookBridge.FindViewer(path) ?? QuickLookBridge.CreateDefaultViewer();
            if (viewer == null)
            {
                ShowMessage(Loc.T("Não foi possível acessar os visualizadores do QuickLook.", "Could not reach QuickLook's viewers."));
                return;
            }

            if (TryStart(viewer, path))
                return;

            IViewer fallback = QuickLookBridge.CreateDefaultViewer();
            if (fallback == null || !TryStart(fallback, path))
                ShowMessage(Loc.T("Não foi possível gerar o preview deste item.", "The preview could not be generated for this item."));
        }

        private bool TryStart(IViewer viewer, string path)
        {
            var ctx = new ContextObject
            {
                Source = _parentCtx.Source,
                ColorProfileName = _parentCtx.ColorProfileName
            };

            try
            {
                viewer.Prepare(path, ctx);

                if (ctx.IsBlocked)
                {
                    SafeCleanup(viewer);
                    ShowMessage(Loc.T("Este tipo de arquivo está bloqueado.", "This file type is blocked."));
                    return true;
                }

                _viewer = viewer;
                _childCtx = ctx;
                ctx.PropertyChanged += OnChildChanged;
                ctx.IsBusy = true;
                UpdateBusy();

                viewer.View(path, ctx);
                Present(ctx);
                return true;
            }
            catch (Exception)
            {
                if (ReferenceEquals(_viewer, viewer))
                {
                    ctx.PropertyChanged -= OnChildChanged;
                    _viewer = null;
                    _childCtx = null;
                    _host.Content = null;
                    _busy.Visibility = Visibility.Collapsed;
                }
                SafeCleanup(viewer);
                return false;
            }
        }

        private void OnChildChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnChildChanged(sender, e)));
                return;
            }

            var ctx = sender as ContextObject;
            if (ctx == null || !ReferenceEquals(ctx, _childCtx))
                return; // evento de um visualizador antigo

            if (e.PropertyName == "ViewerContent")
                Present(ctx);
            else if (e.PropertyName == "IsBusy")
                UpdateBusy();
        }

        private void Present(ContextObject ctx)
        {
            bool centered = QuickLookBridge.IsDefaultViewer(_viewer);
            _host.HorizontalAlignment = centered ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            _host.VerticalAlignment = centered ? VerticalAlignment.Center : VerticalAlignment.Stretch;
            _host.Content = ctx.ViewerContent;
        }

        private void UpdateBusy()
        {
            _busy.Visibility = (_childCtx != null && _childCtx.IsBusy) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Teardown()
        {
            if (_showingMonaco && _monaco != null)
            {
                _monaco.Clear();
                _showingMonaco = false;
            }
            _modeGroup.Visibility = Visibility.Collapsed;
            _saveStatus.Text = string.Empty;
            _monacoDiskPath = null;
            _zipExtractedPath = null;
            _activeZipPath = null;
            _activeZipEntryPath = null;
            _activeZipNode = null;

            if (_zipControl != null)
            {
                _zipControl.Dispose();
                _zipControl = null;
            }

            IViewer v = _viewer;
            ContextObject ctx = _childCtx;
            _viewer = null;
            _childCtx = null;

            if (ctx != null)
                ctx.PropertyChanged -= OnChildChanged;

            _host.Content = null;
            _busy.Visibility = Visibility.Collapsed;
            _message.Visibility = Visibility.Collapsed;

            if (v != null)
                SafeCleanup(v);
        }

        private static void SafeCleanup(IViewer v)
        {
            try
            {
                v.Cleanup();
            }
            catch
            {
                // ignorado
            }
        }

        // ------------------------------------------------------------------ varios itens

        private void ShowSummary(IList<FsNode> nodes)
        {
            CancelBackground();
            Teardown();
            _path = null;

            _icon.Source = nodes[0].Icon;
            _title.Text = string.Format(Loc.T("{0} itens selecionados", "{0} items selected"), nodes.Count);
            _subtitle.Text = string.Empty;
            _openButton.Visibility = Visibility.Collapsed;

            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

            var icons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 360, Margin = new Thickness(0, 0, 0, 14) };
            foreach (FsNode n in nodes.Take(12))
            {
                var img = new Image { Width = 40, Height = 40, Margin = new Thickness(4), Source = n.Icon };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                icons.Children.Add(img);
            }
            panel.Children.Add(icons);

            panel.Children.Add(new TextBlock
            {
                Text = _title.Text,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = _pal.Text,
                HorizontalAlignment = HorizontalAlignment.Center
            });

            var details = new TextBlock
            {
                Text = Loc.T("Calculando tamanho…", "Calculating size…"),
                FontSize = 13,
                Foreground = _pal.TextDim,
                Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };
            panel.Children.Add(details);

            _host.HorizontalAlignment = HorizontalAlignment.Center;
            _host.VerticalAlignment = VerticalAlignment.Center;
            _host.Content = panel;

            var cts = new CancellationTokenSource();
            _cts = cts;
            string[] paths = nodes.Select(n => n.FullPath).ToArray();
            bool[] isDir = nodes.Select(n => n.IsDirectory).ToArray();
            long[] sizes = nodes.Select(n => n.Size).ToArray();

            Task.Run(() =>
            {
                long files = 0, folders = 0, total = 0;
                for (int i = 0; i < paths.Length; i++)
                {
                    if (isDir[i])
                    {
                        folders++;
                        total += Scanner.FolderSize(paths[i], cts.Token, ref files, ref folders);
                    }
                    else
                    {
                        files++;
                        total += Math.Max(0, sizes[i]);
                    }
                }
                return new[] { files, folders, total };
            }, cts.Token).ContinueWith(t =>
            {
                if (t.IsCanceled || t.IsFaulted || cts.IsCancellationRequested)
                    return;

                long[] r = t.Result;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (cts.IsCancellationRequested)
                        return;
                    details.Text = string.Format(
                        Loc.T("{0} arquivo(s), {1} pasta(s)\nTamanho total: {2}", "{0} file(s), {1} folder(s)\nTotal size: {2}"),
                        r[0], r[1], Fmt.Size(r[2]));
                }));
            });
        }
    }
}
