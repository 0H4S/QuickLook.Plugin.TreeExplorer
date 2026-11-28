using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using QuickLook.Plugin.TreeExplorer.Services;

namespace QuickLook.Plugin.TreeExplorer.UI
{
    /// <summary>
    /// Visualizador e editor de texto/codigo usando Monaco Editor (via WebView2) com:
    /// - Alternancia entre Pre-visualizacao (leitura/renderizacao Markdown/HTML/SVG/CSV) e Raw (edicao)
    /// - Auto-save com debounce + Ctrl+S + Ctrl+Z / Ctrl+Y + Autocomplete
    /// - Fallback automatico para editor WPF nativo caso o WebView2 Runtime nao esteja disponivel.
    /// </summary>
    internal sealed class MonacoPreviewControl : Grid, IDisposable
    {
        private const long MaxEditableBytes = 5 * 1024 * 1024;

        private static readonly HashSet<string> TextExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".log", ".md", ".markdown", ".rst", ".csv", ".tsv",
            ".cs", ".csx", ".vb", ".fs", ".fsx",
            ".js", ".mjs", ".cjs", ".jsx", ".ts", ".tsx", ".mts", ".cts",
            ".json", ".jsonc", ".json5", ".geojson",
            ".xml", ".xaml", ".csproj", ".vbproj", ".fsproj", ".sln", ".props", ".targets", ".config", ".resx", ".nuspec", ".manifest",
            ".html", ".htm", ".xhtml", ".svg", ".css", ".scss", ".sass", ".less",
            ".py", ".pyw", ".pyi", ".rb", ".erb", ".php", ".phtml",
            ".java", ".kt", ".kts", ".scala", ".groovy", ".gradle",
            ".c", ".h", ".cpp", ".cc", ".cxx", ".hpp", ".hh", ".hxx", ".inl",
            ".go", ".rs", ".swift", ".dart", ".lua", ".r", ".pl", ".pm", ".tcl",
            ".sql", ".psql", ".sqlite",
            ".ps1", ".psm1", ".psd1", ".sh", ".bash", ".zsh", ".fish", ".bat", ".cmd",
            ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".env", ".properties", ".editorconfig",
            ".gitignore", ".gitattributes", ".gitmodules", ".dockerignore", ".htaccess",
            ".dockerfile", ".makefile", ".cmake", ".proto", ".graphql", ".gql", ".tex", ".bib", ".reg", ".inf", ".diff", ".patch"
        };

        private static readonly HashSet<string> BinaryExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".dll", ".sys", ".ocx", ".pdb", ".lib", ".obj", ".msi", ".msix", ".appx",
            ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".cab", ".iso", ".img",
            ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".cur", ".webp", ".tiff", ".tif", ".psd", ".heic", ".avif",
            ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp",
            ".mp3", ".wav", ".flac", ".ogg", ".aac", ".m4a", ".wma",
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".flv",
            ".ttf", ".otf", ".woff", ".woff2", ".eot", ".db", ".mdb", ".accdb", ".bin", ".dat", ".lnk"
        };

        private static readonly HashSet<string> SpecialFilenames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Dockerfile", "Makefile", "CMakeLists.txt", "README", "LICENSE", "CHANGELOG",
            ".gitignore", ".gitattributes", ".editorconfig", ".env", ".npmrc", ".prettierrc", ".eslintrc"
        };

        private readonly Pal _pal;
        private readonly DispatcherTimer _saveTimer;

        private WebView2 _webView;
        private TextBox _fallbackBox;
        private bool _usingFallback;
        private bool _initStarted;
        private bool _hostReady;
        private bool _disposed;

        private HostMessage _pendingLoad;
        private string _currentPath;
        private string _currentText;
        private string _lastSavedText;
        private Encoding _currentEncoding = new UTF8Encoding(false);
        private bool _isRawMode;
        private bool _dirty;
        private bool _isFocused;
        private bool _suppressFallbackEvent;

        public event Action<string> SaveStatusChanged;
        public event Action<string> FileSaved;

        public bool IsRawMode => _isRawMode;
        public bool IsEditorFocused => _isFocused || (_fallbackBox != null && _fallbackBox.IsKeyboardFocusWithin);

        public MonacoPreviewControl(Pal pal)
        {
            _pal = pal;
            Background = pal.Panel;

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _saveTimer.Tick += (s, e) =>
            {
                _saveTimer.Stop();
                FlushSave();
            };

            EnsureControl();
        }

        public static bool CanHandle(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return false;

            string name = Path.GetFileName(path);
            string ext = Path.GetExtension(path) ?? string.Empty;

            if (BinaryExtensions.Contains(ext))
                return false;

            try
            {
                var fi = new FileInfo(path);
                if (fi.Length > MaxEditableBytes)
                    return false;

                if (TextExtensions.Contains(ext) || SpecialFilenames.Contains(name))
                    return true;

                if (fi.Length == 0)
                    return true;

                byte[] buf = new byte[Math.Min(4096, (int)fi.Length)];
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int read = fs.Read(buf, 0, buf.Length);
                    for (int i = 0; i < read; i++)
                    {
                        if (buf[i] == 0)
                            return false;
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private void EnsureControl()
        {
            if (_initStarted || _disposed)
                return;
            _initStarted = true;

            bool hasRuntime = false;
            try
            {
                string ver = CoreWebView2Environment.GetAvailableBrowserVersionString();
                hasRuntime = !string.IsNullOrEmpty(ver);
            }
            catch
            {
                hasRuntime = false;
            }

            if (!hasRuntime)
            {
                SwitchToFallback();
                return;
            }

            try
            {
                _webView = new WebView2
                {
                    DefaultBackgroundColor = _pal.Dark
                        ? System.Drawing.Color.FromArgb(0x27, 0x27, 0x27)
                        : System.Drawing.Color.FromArgb(0xFF, 0xFF, 0xFF)
                };
                _webView.GotKeyboardFocus += (s, e) => _isFocused = true;
                _webView.LostKeyboardFocus += (s, e) =>
                {
                    _isFocused = false;
                    FlushSave();
                };
                _webView.CoreWebView2InitializationCompleted += OnCoreWebView2InitCompleted;
                Children.Add(_webView);
                InitWebViewAsync();
            }
            catch
            {
                SwitchToFallback();
            }
        }

        private async void InitWebViewAsync()
        {
            try
            {
                string udf = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuickLook",
                    "TreeExplorer_WebView2");
                Directory.CreateDirectory(udf);
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, udf);
                if (_disposed || _webView == null)
                    return;
                await _webView.EnsureCoreWebView2Async(env);
            }
            catch
            {
                if (!_disposed)
                    Dispatcher.BeginInvoke(new Action(SwitchToFallback));
            }
        }

        private void OnCoreWebView2InitCompleted(object sender, CoreWebView2InitializationCompletedEventArgs e)
        {
            if (_disposed)
                return;

            if (!e.IsSuccess || _webView == null || _webView.CoreWebView2 == null)
            {
                SwitchToFallback();
                return;
            }

            CoreWebView2 core = _webView.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsZoomControlEnabled = true;

            core.WebMessageReceived += OnWebMessageReceived;
            core.NewWindowRequested += (s, args) =>
            {
                args.Handled = true;
                try
                {
                    if (!string.IsNullOrEmpty(args.Uri) &&
                        (args.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                         args.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
                    {
                        Process.Start(new ProcessStartInfo(args.Uri) { UseShellExecute = true });
                    }
                }
                catch
                {
                }
            };

            string pluginDir = Path.GetDirectoryName(typeof(MonacoPreviewControl).Assembly.Location) ?? string.Empty;
            string localMonacoDir = Path.Combine(pluginDir, "monaco");
            bool hasLocalMonaco = File.Exists(Path.Combine(localMonacoDir, "vs", "loader.js"));

            if (hasLocalMonaco)
            {
                core.SetVirtualHostNameToFolderMapping(
                    "monaco.local",
                    localMonacoDir,
                    CoreWebView2HostResourceAccessKind.Allow);
                core.AddWebResourceRequestedFilter("https://monaco.local/host.html", CoreWebView2WebResourceContext.Document);
                core.WebResourceRequested += (s, args) =>
                {
                    if (string.Equals(args.Request.Uri, "https://monaco.local/host.html", StringComparison.OrdinalIgnoreCase))
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(BuildHostHtml(true));
                        args.Response = core.Environment.CreateWebResourceResponse(
                            new MemoryStream(bytes),
                            200,
                            "OK",
                            "Content-Type: text/html; charset=utf-8");
                    }
                };
                core.Navigate("https://monaco.local/host.html");
            }
            else
            {
                _webView.NavigateToString(BuildHostHtml(false));
            }
        }

        private void SwitchToFallback()
        {
            if (_usingFallback || _disposed)
                return;
            _usingFallback = true;
            _hostReady = false;

            if (_webView != null)
            {
                Children.Remove(_webView);
                try { _webView.Dispose(); } catch { }
                _webView = null;
            }

            _fallbackBox = new TextBox
            {
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, Courier New"),
                FontSize = 13,
                Padding = new Thickness(10),
                BorderThickness = new Thickness(0),
                Background = _pal.Panel,
                Foreground = _pal.Text,
                CaretBrush = _pal.Text,
                UndoLimit = 200,
                IsReadOnly = !_isRawMode
            };
            _fallbackBox.TextChanged += (s, e) =>
            {
                if (_suppressFallbackEvent || !_isRawMode)
                    return;
                _currentText = _fallbackBox.Text;
                _dirty = !string.Equals(_currentText, _lastSavedText, StringComparison.Ordinal);
                if (_dirty)
                {
                    SaveStatusChanged?.Invoke(Loc.T("Editando…", "Editing…"));
                    _saveTimer.Stop();
                    _saveTimer.Start();
                }
            };
            _fallbackBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    e.Handled = true;
                    FlushSave();
                }
            };
            _fallbackBox.LostKeyboardFocus += (s, e) => FlushSave();
            Children.Add(_fallbackBox);

            if (_currentPath != null)
                ApplyFallbackText(_currentText ?? string.Empty, _isRawMode);
        }

        private void ApplyFallbackText(string text, bool rawMode)
        {
            if (_fallbackBox == null)
                return;
            _suppressFallbackEvent = true;
            try
            {
                _fallbackBox.IsReadOnly = !rawMode;
                _fallbackBox.Text = text;
            }
            finally
            {
                _suppressFallbackEvent = false;
            }
        }

        // ------------------------------------------------------------------ API publica

        public void LoadFile(string path, bool rawMode)
        {
            FlushSave();

            Encoding enc;
            string text = ReadTextSmart(path, out enc);

            _currentPath = path;
            _currentEncoding = enc;
            _currentText = text;
            _lastSavedText = text;
            _dirty = false;
            _isRawMode = rawMode;
            SaveStatusChanged?.Invoke(string.Empty);

            if (_usingFallback)
            {
                ApplyFallbackText(text, rawMode);
                return;
            }

            var msg = new HostMessage
            {
                Type = "load",
                Content = text,
                Language = DetectLanguage(path),
                Ext = (Path.GetExtension(path) ?? string.Empty).ToLowerInvariant(),
                Mode = rawMode ? "raw" : "preview",
                Dark = _pal.Dark,
                FileKey = path
            };

            if (_hostReady && _webView != null && _webView.CoreWebView2 != null)
                PostJson(msg);
            else
                _pendingLoad = msg;
        }

        public void SetMode(bool rawMode)
        {
            if (_isRawMode == rawMode)
                return;
            if (!rawMode)
                FlushSave();

            _isRawMode = rawMode;

            if (_usingFallback)
            {
                if (_fallbackBox != null)
                    _fallbackBox.IsReadOnly = !rawMode;
                return;
            }

            if (_pendingLoad != null)
                _pendingLoad.Mode = rawMode ? "raw" : "preview";

            if (_hostReady && _webView != null && _webView.CoreWebView2 != null)
            {
                PostJson(new HostMessage
                {
                    Type = "setMode",
                    Mode = rawMode ? "raw" : "preview"
                });
            }
        }

        public void FlushSave()
        {
            _saveTimer.Stop();
            if (!_dirty || string.IsNullOrEmpty(_currentPath))
                return;

            string textToSave = _currentText ?? string.Empty;
            if (string.Equals(textToSave, _lastSavedText, StringComparison.Ordinal))
            {
                _dirty = false;
                return;
            }

            try
            {
                File.WriteAllText(_currentPath, textToSave, _currentEncoding ?? new UTF8Encoding(false));
                _lastSavedText = textToSave;
                _dirty = false;
                SaveStatusChanged?.Invoke(Loc.T("✓ Salvo", "✓ Saved"));
                FileSaved?.Invoke(_currentPath);
            }
            catch (Exception ex)
            {
                SaveStatusChanged?.Invoke(Loc.T("Erro ao salvar: ", "Save error: ") + ex.Message);
            }
        }

        public void Clear()
        {
            FlushSave();
            _currentPath = null;
            _currentText = null;
            _lastSavedText = null;
            _dirty = false;
            _pendingLoad = null;
            _isFocused = false;
            SaveStatusChanged?.Invoke(string.Empty);

            if (_usingFallback)
            {
                ApplyFallbackText(string.Empty, false);
                return;
            }

            if (_hostReady && _webView != null && _webView.CoreWebView2 != null)
                PostJson(new HostMessage { Type = "clear" });
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            FlushSave();
            _disposed = true;
            _saveTimer.Stop();

            if (_webView != null)
            {
                try { _webView.Dispose(); } catch { }
                _webView = null;
            }
        }

        // ------------------------------------------------------------------ WebMessage / JSON

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (_disposed)
                return;

            ClientMessage msg = Deserialize(e.WebMessageAsJson);
            if (msg == null)
                return;

            switch (msg.Type)
            {
                case "ready":
                    _hostReady = true;
                    if (_pendingLoad != null)
                    {
                        HostMessage m = _pendingLoad;
                        _pendingLoad = null;
                        PostJson(m);
                    }
                    break;

                case "dirty":
                    if (string.Equals(msg.FileKey, _currentPath, StringComparison.OrdinalIgnoreCase))
                    {
                        _currentText = msg.Text ?? string.Empty;
                        _dirty = !string.Equals(_currentText, _lastSavedText, StringComparison.Ordinal);
                        if (_dirty)
                        {
                            SaveStatusChanged?.Invoke(Loc.T("Editando…", "Editing…"));
                            _saveTimer.Stop();
                            _saveTimer.Start();
                        }
                    }
                    break;

                case "save":
                    if (string.Equals(msg.FileKey, _currentPath, StringComparison.OrdinalIgnoreCase))
                    {
                        _currentText = msg.Text ?? string.Empty;
                        _dirty = !string.Equals(_currentText, _lastSavedText, StringComparison.Ordinal);
                        FlushSave();
                    }
                    break;

                case "focus":
                    _isFocused = msg.Focused;
                    if (!msg.Focused)
                        FlushSave();
                    break;
            }
        }

        private void PostJson(HostMessage msg)
        {
            try
            {
                var ser = new DataContractJsonSerializer(typeof(HostMessage));
                using (var ms = new MemoryStream())
                {
                    ser.WriteObject(ms, msg);
                    string json = Encoding.UTF8.GetString(ms.ToArray());
                    _webView?.CoreWebView2?.PostWebMessageAsJson(json);
                }
            }
            catch
            {
            }
        }

        private static ClientMessage Deserialize(string json)
        {
            if (string.IsNullOrEmpty(json))
                return null;
            try
            {
                var ser = new DataContractJsonSerializer(typeof(ClientMessage));
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                    return ser.ReadObject(ms) as ClientMessage;
            }
            catch
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ leitura / linguagem

        private static string ReadTextSmart(string path, out Encoding encoding)
        {
            byte[] bytes;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                bytes = new byte[fs.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int n = fs.Read(bytes, offset, bytes.Length - offset);
                    if (n == 0)
                        break;
                    offset += n;
                }
            }

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encoding = new UTF8Encoding(true);
                return encoding.GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = Encoding.Unicode;
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                encoding = Encoding.BigEndianUnicode;
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }

            try
            {
                var strictUtf8 = new UTF8Encoding(false, true);
                string s = strictUtf8.GetString(bytes);
                encoding = new UTF8Encoding(false);
                return s;
            }
            catch
            {
                encoding = Encoding.Default;
                return encoding.GetString(bytes);
            }
        }

        private static string DetectLanguage(string path)
        {
            string name = Path.GetFileName(path);
            if (string.Equals(name, "Dockerfile", StringComparison.OrdinalIgnoreCase)) return "dockerfile";
            if (string.Equals(name, "Makefile", StringComparison.OrdinalIgnoreCase)) return "makefile";

            string ext = (Path.GetExtension(path) ?? string.Empty).ToLowerInvariant();
            switch (ext)
            {
                case ".cs":
                case ".csx": return "csharp";
                case ".vb": return "vb";
                case ".fs":
                case ".fsx": return "fsharp";
                case ".js":
                case ".mjs":
                case ".cjs":
                case ".jsx": return "javascript";
                case ".ts":
                case ".tsx":
                case ".mts":
                case ".cts": return "typescript";
                case ".json":
                case ".jsonc":
                case ".json5":
                case ".geojson": return "json";
                case ".xml":
                case ".xaml":
                case ".csproj":
                case ".vbproj":
                case ".fsproj":
                case ".config":
                case ".props":
                case ".targets":
                case ".resx":
                case ".svg":
                case ".nuspec":
                case ".manifest": return "xml";
                case ".html":
                case ".htm":
                case ".xhtml": return "html";
                case ".css": return "css";
                case ".scss":
                case ".sass": return "scss";
                case ".less": return "less";
                case ".md":
                case ".markdown": return "markdown";
                case ".py":
                case ".pyw":
                case ".pyi": return "python";
                case ".rb": return "ruby";
                case ".php": return "php";
                case ".java": return "java";
                case ".kt":
                case ".kts": return "kotlin";
                case ".c": return "c";
                case ".cpp":
                case ".cc":
                case ".cxx":
                case ".h":
                case ".hpp":
                case ".hh": return "cpp";
                case ".go": return "go";
                case ".rs": return "rust";
                case ".swift": return "swift";
                case ".dart": return "dart";
                case ".lua": return "lua";
                case ".r": return "r";
                case ".sql":
                case ".psql": return "sql";
                case ".ps1":
                case ".psm1":
                case ".psd1": return "powershell";
                case ".sh":
                case ".bash":
                case ".zsh": return "shell";
                case ".bat":
                case ".cmd": return "bat";
                case ".yaml":
                case ".yml": return "yaml";
                case ".ini":
                case ".cfg":
                case ".conf":
                case ".toml":
                case ".env":
                case ".properties": return "ini";
                default: return "plaintext";
            }
        }

        [DataContract]
        private sealed class HostMessage
        {
            [DataMember(Name = "type")] public string Type { get; set; }
            [DataMember(Name = "content")] public string Content { get; set; }
            [DataMember(Name = "language")] public string Language { get; set; }
            [DataMember(Name = "ext")] public string Ext { get; set; }
            [DataMember(Name = "mode")] public string Mode { get; set; }
            [DataMember(Name = "dark")] public bool Dark { get; set; }
            [DataMember(Name = "fileKey")] public string FileKey { get; set; }
        }

        [DataContract]
        private sealed class ClientMessage
        {
            [DataMember(Name = "type")] public string Type { get; set; }
            [DataMember(Name = "fileKey")] public string FileKey { get; set; }
            [DataMember(Name = "text")] public string Text { get; set; }
            [DataMember(Name = "focused")] public bool Focused { get; set; }
        }

        // ------------------------------------------------------------------ Host HTML + Monaco

        private static string BuildHostHtml(bool isOffline)
        {
            string minBase = isOffline ? "https://monaco.local/" : "https://cdn.jsdelivr.net/npm/monaco-editor@0.52.2/min/";
            string vsBase = isOffline ? "https://monaco.local/vs" : "https://cdn.jsdelivr.net/npm/monaco-editor@0.52.2/min/vs";
            string loaderUrl = isOffline ? "https://monaco.local/vs/loader.js" : "https://cdn.jsdelivr.net/npm/monaco-editor@0.52.2/min/vs/loader.js";

            string html = @"<!DOCTYPE html>
<html>
<head>
<meta charset=""utf-8"">
<style>
  html, body { margin: 0; padding: 0; width: 100%; height: 100%; overflow: hidden; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif; }
  body.dark { background: #1e1e1e; color: #e6edf3; }
  body.light { background: #ffffff; color: #1f2328; }
  #editor-wrap, #preview-wrap, #fallback-wrap { width: 100%; height: 100%; display: none; box-sizing: border-box; }
  #preview-wrap { overflow: auto; padding: 20px 26px; line-height: 1.6; font-size: 14px; }
  #fallback-area { width: 100%; height: 100%; border: none; outline: none; resize: none; padding: 14px; box-sizing: border-box; font-family: Consolas, 'Cascadia Mono', monospace; font-size: 13px; background: transparent; color: inherit; tab-size: 4; }
  .md h1, .md h2, .md h3 { border-bottom: 1px solid rgba(128,128,128,.25); padding-bottom: .25em; }
  .md code { font-family: Consolas, monospace; padding: 2px 5px; border-radius: 4px; background: rgba(128,128,128,.18); font-size: 90%; }
  .md pre { padding: 12px 14px; border-radius: 6px; overflow: auto; background: rgba(128,128,128,.14); }
  .md pre code { background: transparent; padding: 0; }
  .md blockquote { margin: 8px 0; padding: 4px 12px; border-left: 4px solid #3b82f6; opacity: .88; }
  .md table, .csv-table { border-collapse: collapse; width: 100%; margin: 10px 0; font-size: 13px; }
  .md th, .md td, .csv-table th, .csv-table td { border: 1px solid rgba(128,128,128,.3); padding: 6px 10px; text-align: left; }
  .md th, .csv-table th { background: rgba(128,128,128,.14); position: sticky; top: 0; }
  .md a { color: #3b82f6; }
  iframe.html-frame { width: 100%; height: 100%; border: none; background: #fff; }
  .svg-box { display: flex; align-items: center; justify-content: center; min-height: 100%; }
  .svg-box svg { max-width: 100%; max-height: 90vh; }
</style>
</head>
<body class=""dark"">
<div id=""editor-wrap""></div>
<div id=""preview-wrap""></div>
<div id=""fallback-wrap""><textarea id=""fallback-area"" spellcheck=""false""></textarea></div>

<script>
(function() {
  const post = (obj) => window.chrome && window.chrome.webview && window.chrome.webview.postMessage(obj);
  const editorWrap = document.getElementById('editor-wrap');
  const previewWrap = document.getElementById('preview-wrap');
  const fallbackWrap = document.getElementById('fallback-wrap');
  const fallbackArea = document.getElementById('fallback-area');

  let monacoReady = false;
  let useTextarea = false;
  let editor = null;
  let currentModel = null;
  let currentKey = '';
  let currentExt = '';
  let currentLang = 'plaintext';
  let currentMode = 'preview';
  let currentDark = true;
  let suppressChange = false;
  let pendingMsg = null;

  function setTheme(dark) {
    currentDark = !!dark;
    document.body.className = currentDark ? 'dark' : 'light';
    if (monacoReady && window.monaco) {
      monaco.editor.setTheme(currentDark ? 'vs-dark' : 'vs');
    }
  }

  function isRenderablePreview(ext) {
    return ext === '.md' || ext === '.markdown' || ext === '.html' || ext === '.htm' || ext === '.svg' || ext === '.csv' || ext === '.tsv';
  }

  function escHtml(s) {
    return s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/""/g, '&quot;');
  }

  function renderMarkdown(md) {
    const blocks = [];
    md = md.replace(/```([\w-]*)\r?\n([\s\S]*?)```/g, (_, lang, code) => {
      blocks.push('<pre><code>' + escHtml(code) + '</code></pre>');
      return '\x00BLOCK' + (blocks.length - 1) + '\x00';
    });
    const lines = md.split(/\r?\n/);
    let out = [];
    let inList = false;
    for (let i = 0; i < lines.length; i++) {
      let l = lines[i];
      if (/^\x00BLOCK\d+\x00$/.test(l.trim())) {
        if (inList) { out.push('</ul>'); inList = false; }
        out.push(l.trim());
        continue;
      }
      const hm = /^(#{1,6})\s+(.*)$/.exec(l);
      if (hm) {
        if (inList) { out.push('</ul>'); inList = false; }
        out.push('<h' + hm[1].length + '>' + inlineMd(hm[2]) + '</h' + hm[1].length + '>');
        continue;
      }
      if (/^---+$|^\*\*\*+$/.test(l.trim())) {
        if (inList) { out.push('</ul>'); inList = false; }
        out.push('<hr>');
        continue;
      }
      if (/^>\s?/.test(l)) {
        if (inList) { out.push('</ul>'); inList = false; }
        out.push('<blockquote>' + inlineMd(l.replace(/^>\s?/, '')) + '</blockquote>');
        continue;
      }
      const lm = /^\s*[-*+]\s+(.*)$/.exec(l);
      if (lm) {
        if (!inList) { out.push('<ul>'); inList = true; }
        let item = lm[1].replace(/^\[x\]\s+/i, '<input type=""checkbox"" checked disabled> ').replace(/^\[ \]\s+/, '<input type=""checkbox"" disabled> ');
        out.push('<li>' + inlineMd(item) + '</li>');
        continue;
      }
      if (inList) { out.push('</ul>'); inList = false; }
      if (l.trim() === '') out.push('');
      else out.push('<p>' + inlineMd(l) + '</p>');
    }
    if (inList) out.push('</ul>');
    let html = out.join('\n').replace(/\x00BLOCK(\d+)\x00/g, (_, idx) => blocks[+idx]);
    return '<div class=""md"">' + html + '</div>';
  }

  function inlineMd(s) {
    s = escHtml(s);
    s = s.replace(/`([^`]+)`/g, '<code>$1</code>');
    s = s.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
    s = s.replace(/\*([^*]+)\*/g, '<em>$1</em>');
    s = s.replace(/~~([^~]+)~~/g, '<del>$1</del>');
    s = s.replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, '<a href=""$2"" target=""_blank"">$1</a>');
    return s;
  }

  function renderCsv(text, isTsv) {
    const firstLine = (text.split(/\r?\n/)[0] || '');
    const sep = isTsv ? '\t' : ((firstLine.split(';').length > firstLine.split(',').length) ? ';' : ',');
    const rows = [];
    let row = [], cell = '', inQ = false;
    for (let i = 0; i < text.length; i++) {
      const c = text[i];
      if (c === '""') {
        if (inQ && text[i + 1] === '""') { cell += '""'; i++; }
        else inQ = !inQ;
      } else if (c === sep && !inQ) {
        row.push(cell); cell = '';
      } else if ((c === '\n' || c === '\r') && !inQ) {
        if (c === '\r' && text[i + 1] === '\n') i++;
        row.push(cell); rows.push(row); row = []; cell = '';
        if (rows.length >= 1000) break;
      } else {
        cell += c;
      }
    }
    if (cell.length > 0 || row.length > 0) { row.push(cell); rows.push(row); }
    if (rows.length === 0) return '<p>(vazio)</p>';
    let html = '<table class=""csv-table""><thead><tr>' + rows[0].map(c => '<th>' + escHtml(c) + '</th>').join('') + '</tr></thead><tbody>';
    for (let r = 1; r < rows.length; r++) {
      html += '<tr>' + rows[r].map(c => '<td>' + escHtml(c) + '</td>').join('') + '</tr>';
    }
    return html + '</tbody></table>';
  }

  function getEditorValue() {
    if (monacoReady && editor) return editor.getValue();
    return fallbackArea.value;
  }

  function applyModeView() {
    const isRaw = currentMode === 'raw';
    if (!isRaw && isRenderablePreview(currentExt)) {
      editorWrap.style.display = 'none';
      fallbackWrap.style.display = 'none';
      previewWrap.style.display = 'block';
      const txt = getEditorValue();
      if (currentExt === '.md' || currentExt === '.markdown') {
        previewWrap.style.padding = '20px 26px';
        previewWrap.innerHTML = renderMarkdown(txt);
      } else if (currentExt === '.csv' || currentExt === '.tsv') {
        previewWrap.style.padding = '12px';
        previewWrap.innerHTML = renderCsv(txt, currentExt === '.tsv');
      } else if (currentExt === '.svg') {
        previewWrap.style.padding = '16px';
        previewWrap.innerHTML = '<div class=""svg-box"">' + txt + '</div>';
      } else {
        previewWrap.style.padding = '0';
        const frame = document.createElement('iframe');
        frame.className = 'html-frame';
        frame.setAttribute('sandbox', 'allow-scripts');
        frame.srcdoc = txt;
        previewWrap.innerHTML = '';
        previewWrap.appendChild(frame);
      }
      return;
    }

    previewWrap.style.display = 'none';
    if (monacoReady && editor) {
      fallbackWrap.style.display = 'none';
      editorWrap.style.display = 'block';
      editor.updateOptions({ readOnly: !isRaw });
      editor.layout();
    } else {
      editorWrap.style.display = 'none';
      fallbackWrap.style.display = 'block';
      fallbackArea.readOnly = !isRaw;
    }
  }

  function loadDocument(msg) {
    currentKey = msg.fileKey || '';
    currentExt = msg.ext || '';
    currentLang = msg.language || 'plaintext';
    currentMode = msg.mode || 'preview';
    setTheme(msg.dark);

    const text = msg.content || '';
    suppressChange = true;
    try {
      if (monacoReady && editor) {
        if (currentModel) currentModel.dispose();
        currentModel = monaco.editor.createModel(text, currentLang);
        currentModel.onDidChangeContent(() => {
          if (suppressChange) return;
          post({ type: 'dirty', fileKey: currentKey, text: editor.getValue() });
        });
        editor.setModel(currentModel);
      } else {
        fallbackArea.value = text;
      }
    } finally {
      suppressChange = false;
    }
    applyModeView();
  }

  function handleMessage(msg) {
    if (!msg) return;
    if (msg.type === 'load') {
      if (!monacoReady && !useTextarea) { pendingMsg = msg; return; }
      loadDocument(msg);
    } else if (msg.type === 'setMode') {
      currentMode = msg.mode || 'preview';
      if (pendingMsg) pendingMsg.mode = currentMode;
      else applyModeView();
    } else if (msg.type === 'clear') {
      pendingMsg = null;
      currentKey = '';
      suppressChange = true;
      if (currentModel) { currentModel.dispose(); currentModel = null; }
      if (editor) editor.setValue('');
      fallbackArea.value = '';
      previewWrap.innerHTML = '';
      suppressChange = false;
    } else if (msg.type === 'theme') {
      setTheme(msg.dark);
    }
  }

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', (e) => handleMessage(e.data));
  }

  fallbackArea.addEventListener('input', () => {
    if (suppressChange) return;
    post({ type: 'dirty', fileKey: currentKey, text: fallbackArea.value });
  });
  fallbackArea.addEventListener('keydown', (e) => {
    if (e.ctrlKey && e.key.toLowerCase() === 's') {
      e.preventDefault();
      post({ type: 'save', fileKey: currentKey, text: fallbackArea.value });
    } else if (e.key === 'Tab' && !fallbackArea.readOnly) {
      e.preventDefault();
      const s = fallbackArea.selectionStart, end = fallbackArea.selectionEnd;
      fallbackArea.setRangeText('    ', s, end, 'end');
      post({ type: 'dirty', fileKey: currentKey, text: fallbackArea.value });
    }
  });
  window.addEventListener('focusin', () => post({ type: 'focus', focused: true }));
  window.addEventListener('focusout', () => post({ type: 'focus', focused: false }));

  function activateTextareaFallback() {
    if (monacoReady || useTextarea) return;
    useTextarea = true;
    if (pendingMsg) { const m = pendingMsg; pendingMsg = null; loadDocument(m); }
  }

  function registerSnippets() {
    const kw = {
      csharp: ['namespace', 'class', 'interface', 'struct', 'record', 'public', 'private', 'protected', 'internal', 'static', 'readonly', 'async', 'await', 'return', 'using', 'var', 'foreach', 'for', 'while', 'switch', 'case', 'try', 'catch', 'finally', 'throw', 'Task', 'string', 'int', 'bool', 'void', 'List', 'Dictionary'],
      python: ['def', 'class', 'import', 'from', 'return', 'async', 'await', 'if', 'elif', 'else', 'for', 'while', 'try', 'except', 'finally', 'with', 'as', 'lambda', 'yield', 'True', 'False', 'None', 'print', 'len', 'range'],
      sql: ['SELECT', 'FROM', 'WHERE', 'INNER JOIN', 'LEFT JOIN', 'GROUP BY', 'ORDER BY', 'HAVING', 'INSERT INTO', 'VALUES', 'UPDATE', 'SET', 'DELETE FROM', 'CREATE TABLE', 'ALTER TABLE', 'DISTINCT', 'LIMIT', 'COUNT', 'SUM', 'AVG'],
      powershell: ['function', 'param', 'foreach', 'if', 'else', 'elseif', 'switch', 'try', 'catch', 'Write-Host', 'Get-ChildItem', 'Get-Content', 'Set-Content', 'Where-Object', 'ForEach-Object', 'Select-Object'],
      shell: ['if', 'then', 'else', 'fi', 'for', 'do', 'done', 'while', 'case', 'esac', 'function', 'echo', 'export', 'local', 'return']
    };
    Object.keys(kw).forEach((lang) => {
      monaco.languages.registerCompletionItemProvider(lang, {
        provideCompletionItems: (model, position) => {
          const word = model.getWordUntilPosition(position);
          const range = { startLineNumber: position.lineNumber, endLineNumber: position.lineNumber, startColumn: word.startColumn, endColumn: word.endColumn };
          return {
            suggestions: kw[lang].map((k) => ({
              label: k,
              kind: monaco.languages.CompletionItemKind.Keyword,
              insertText: k,
              range: range
            }))
          };
        }
      });
    });
  }

  const isOffline = __IS_OFFLINE__;
  const minBase = '__MIN_BASE__';
  const vsBase = '__VS_BASE__';
  window.MonacoEnvironment = {
    getWorkerUrl: function() {
      const code = 'self.MonacoEnvironment = { baseUrl: ""' + minBase + '"" }; importScripts(""' + vsBase + '/base/worker/workerMain.js"");';
      if (isOffline && window.Blob && window.URL) {
        return URL.createObjectURL(new Blob([code], { type: 'text/javascript' }));
      }
      return 'data:text/javascript;charset=utf-8,' + encodeURIComponent(code);
    }
  };

  const fallbackTimer = setTimeout(activateTextareaFallback, isOffline ? 8000 : 6000);
  const s = document.createElement('script');
  s.src = '__LOADER_URL__';
  s.onerror = () => { clearTimeout(fallbackTimer); activateTextareaFallback(); };
  s.onload = () => {
    if (!window.require) { clearTimeout(fallbackTimer); activateTextareaFallback(); return; }
    window.require.config({ paths: { vs: vsBase } });
    window.require(['vs/editor/editor.main'], () => {
      clearTimeout(fallbackTimer);
      registerSnippets();
      editor = monaco.editor.create(editorWrap, {
        value: '',
        language: 'plaintext',
        theme: currentDark ? 'vs-dark' : 'vs',
        automaticLayout: true,
        readOnly: true,
        fontSize: 13,
        tabSize: 4,
        wordWrap: 'off',
        smoothScrolling: true,
        mouseWheelZoom: true,
        minimap: { enabled: true },
        quickSuggestions: { other: true, comments: false, strings: true },
        suggestOnTriggerCharacters: true,
        acceptSuggestionOnEnter: 'on',
        tabCompletion: 'on',
        wordBasedSuggestions: 'allDocuments',
        parameterHints: { enabled: true },
        snippetSuggestions: 'inline',
        autoClosingBrackets: 'always',
        autoClosingQuotes: 'always',
        formatOnPaste: true
      });
      editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, () => {
        post({ type: 'save', fileKey: currentKey, text: editor.getValue() });
      });
      editor.onDidFocusEditorWidget(() => post({ type: 'focus', focused: true }));
      editor.onDidBlurEditorWidget(() => post({ type: 'focus', focused: false }));
      monacoReady = true;
      if (pendingMsg) { const m = pendingMsg; pendingMsg = null; loadDocument(m); }
    }, () => {
      clearTimeout(fallbackTimer);
      activateTextareaFallback();
    });
  };
  document.head.appendChild(s);
  post({ type: 'ready' });
})();
</script>
</body>
</html>";

            return html
                .Replace("__IS_OFFLINE__", isOffline ? "true" : "false")
                .Replace("__MIN_BASE__", minBase)
                .Replace("__VS_BASE__", vsBase)
                .Replace("__LOADER_URL__", loaderUrl);
        }
    }
}