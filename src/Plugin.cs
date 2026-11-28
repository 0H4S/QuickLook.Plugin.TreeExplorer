using System;
using System.IO;
using System.Reflection;
using System.Windows;
using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin;
using QuickLook.Plugin.TreeExplorer.Services;
using QuickLook.Plugin.TreeExplorer.UI;

namespace QuickLook.Plugin.TreeExplorer
{
    /// <summary>
    /// TreeExplorer - ao pressionar Espaco numa PASTA, o QuickLook mostra a arvore completa da pasta
    /// com um preview embutido (os mesmos visualizadores do QuickLook) e todas as operacoes de arquivo.
    /// </summary>
    public class Plugin : IViewer
    {
        private TreeExplorerView _view;

        // acima do painel de informacoes padrao (que e o fallback para pastas)
        public int Priority => 100;

        private static bool _resolveHooked;

        public void Init()
        {
            if (_resolveHooked)
                return;
            _resolveHooked = true;

            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                try
                {
                    string name = new AssemblyName(e.Name).Name;
                    if (!name.StartsWith("Microsoft.Web.WebView2", StringComparison.OrdinalIgnoreCase))
                        return null;

                    string dir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
                    if (string.IsNullOrEmpty(dir))
                        return null;

                    string dll = Path.Combine(dir, name + ".dll");
                    return File.Exists(dll) ? Assembly.LoadFrom(dll) : null;
                }
                catch
                {
                    return null;
                }
            };
        }

        public bool CanHandle(string path)
        {
            return !string.IsNullOrEmpty(path)
                && !path.StartsWith("::", StringComparison.Ordinal)
                && (Directory.Exists(path) || ZipArchiveService.IsZipFile(path));
        }


        public void Prepare(string path, ContextObject context)
        {
            context.SetPreferredSizeFit(new Size(1280, 800), 0.86);
            context.Title = Path.GetFileName(path.TrimEnd('\\', '/'));
            context.CanResize = true;
            context.TitlebarOverlap = false;
            context.FullWindowDragging = false;
        }

        public void View(string path, ContextObject context)
        {
            bool dark = ResolveDark(context);
            _view = new TreeExplorerView(path, context, dark);
            context.ViewerContent = _view;
            context.IsBusy = false;
        }

        public void Cleanup()
        {
            if (_view != null)
            {
                try
                {
                    _view.Dispose();
                }
                catch
                {
                    // ignorado
                }
                _view = null;
            }
        }

        private static bool ResolveDark(ContextObject context)
        {
            // 1) tema atual da janela do QuickLook (ja resolvido)
            Themes t = QuickLookBridge.GetWindowTheme(context.Source);
            if (t == Themes.Dark)
                return true;
            if (t == Themes.Light)
                return false;

            // 2) tema pedido pelo contexto ou do sistema
            if (context.Theme == Themes.Dark)
                return true;
            if (context.Theme == Themes.Light)
                return false;

            try
            {
                return OSThemeHelper.AppsUseDarkTheme();
            }
            catch
            {
                return false;
            }
        }
    }
}
