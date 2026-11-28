using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using QuickLook.Common.Plugin;

namespace QuickLook.Plugin.TreeExplorer.Services
{
    /// <summary>
    /// Ponte com o QuickLook.exe (via reflexao, para nao depender de tipos internos em tempo de compilacao).
    /// Permite reutilizar TODOS os visualizadores instalados (imagens, PDF, video, codigo, Office, ZIP...)
    /// dentro do painel de preview do plugin.
    /// </summary>
    internal static class QuickLookBridge
    {
        private static bool _resolved;
        private static object _pluginManager;
        private static MethodInfo _findMatch;
        private static PropertyInfo _defaultPlugin;

        private static Assembly HostAssembly()
        {
            return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "QuickLook")
                   ?? Assembly.GetEntryAssembly();
        }

        private static void Resolve()
        {
            if (_resolved)
                return;
            _resolved = true;

            try
            {
                const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
                Type pm = HostAssembly()?.GetType("QuickLook.PluginManager");
                if (pm == null)
                    return;

                MethodInfo getInstance = pm.GetMethod("GetInstance", all);
                _pluginManager = getInstance?.Invoke(null, null);
                _findMatch = pm.GetMethod("FindMatch", all);
                _defaultPlugin = pm.GetProperty("DefaultPlugin", all);
            }
            catch
            {
                _pluginManager = null;
            }
        }

        public static bool IsAvailable
        {
            get
            {
                Resolve();
                return _pluginManager != null && _findMatch != null;
            }
        }

        /// <summary>Retorna uma NOVA instancia do visualizador que o QuickLook usaria para o arquivo.</summary>
        public static IViewer FindViewer(string path)
        {
            Resolve();
            if (_pluginManager == null || _findMatch == null)
                return null;

            try
            {
                var viewer = _findMatch.Invoke(_pluginManager, new object[] { path }) as IViewer;
                // nunca devolver o proprio TreeExplorer (ele so trata pastas)
                if (viewer != null && viewer.GetType() == typeof(Plugin))
                    return CreateDefaultViewer();
                return viewer;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>O painel de informacoes padrao do QuickLook (icone/miniatura, nome, tamanho, data).</summary>
        public static IViewer CreateDefaultViewer()
        {
            Resolve();
            try
            {
                object def = _defaultPlugin?.GetValue(_pluginManager, null);
                if (def != null)
                    return (IViewer)Activator.CreateInstance(def.GetType());
            }
            catch
            {
                // ignorado
            }
            return null;
        }

        public static bool IsDefaultViewer(IViewer viewer)
        {
            return viewer != null && viewer.GetType().FullName == "QuickLook.Plugin.InfoPanel.Plugin";
        }

        public static Themes GetWindowTheme(object window)
        {
            try
            {
                PropertyInfo p = window?.GetType().GetProperty("CurrentTheme");
                if (p != null)
                    return (Themes)p.GetValue(window, null);
            }
            catch
            {
                // ignorado
            }
            return Themes.None;
        }

        public static void ToggleFullscreen()
        {
            try
            {
                Type t = HostAssembly()?.GetType("QuickLook.ViewWindowManager");
                object inst = t?.GetMethod("GetInstance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.Invoke(null, null);
                t?.GetMethod("ToggleFullscreen", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(inst, null);
            }
            catch
            {
                // ignorado
            }
        }
    }

    /// <summary>
    /// O QuickLook intercepta Espaco / Esc / Enter / setas globalmente (teclado de baixo nivel).
    /// Enquanto a janela do plugin esta ativa precisamos digitar nomes, usar Enter, Esc, setas...
    /// O proprio QuickLook ignora essas teclas por 1s apos qualquer outra tecla "invalida" ser pressionada;
    /// renovamos esse carimbo enquanto a janela esta ativa. Se a reflexao falhar, o plugin continua
    /// funcionando (apenas sem esta protecao).
    /// </summary>
    internal sealed class KeyGuard : IDisposable
    {
        private readonly Window _window;
        private readonly object _dispatcher;
        private readonly FieldInfo _tickField;
        private Timer _timer;
        private volatile bool _active;

        public KeyGuard(Window window)
        {
            _window = window;
            try
            {
                const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
                Assembly asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "QuickLook");
                Type t = asm?.GetType("QuickLook.KeystrokeDispatcher");
                _dispatcher = t?.GetField("_instance", all)?.GetValue(null);
                _tickField = t?.GetField("_lastInvalidKeyPressTick", all);
                if (_tickField != null && _tickField.FieldType != typeof(long))
                    _tickField = null;
            }
            catch
            {
                _tickField = null;
            }

            if (_window == null || _dispatcher == null || _tickField == null)
                return;

            _active = _window.IsActive;
            _window.Activated += OnActivated;
            _window.Deactivated += OnDeactivated;
            _timer = new Timer(_ => Touch(), null, 0, 200);
        }

        private void OnActivated(object sender, EventArgs e)
        {
            _active = true;
            Touch();
        }

        private void OnDeactivated(object sender, EventArgs e)
        {
            _active = false;
        }

        private void Touch()
        {
            if (!_active)
                return;
            try
            {
                _tickField.SetValue(_dispatcher, DateTime.Now.Ticks);
            }
            catch
            {
                // ignorado
            }
        }

        public void Dispose()
        {
            _active = false;
            _timer?.Dispose();
            _timer = null;
            if (_window != null)
            {
                _window.Activated -= OnActivated;
                _window.Deactivated -= OnDeactivated;
            }
        }
    }
}
