using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace QuickLook.Plugin.TreeExplorer.Services
{
    /// <summary>
    /// Um FileSystemWatcher (nao recursivo) por pasta expandida. So observa criacao/exclusao/renomeacao
    /// (nao "Changed") para evitar atualizacoes constantes em arquivos que estao sendo gravados.
    /// O evento Changed e disparado em thread do pool: quem assina deve voltar para a UI.
    /// </summary>
    internal sealed class DirWatchers : IDisposable
    {
        private readonly object _lock = new object();
        private readonly Dictionary<string, FileSystemWatcher> _watchers =
            new Dictionary<string, FileSystemWatcher>(StringComparer.OrdinalIgnoreCase);

        public event Action<string> Changed;

        public void Watch(string dir)
        {
            if (string.IsNullOrEmpty(dir))
                return;

            lock (_lock)
            {
                if (_watchers.ContainsKey(dir))
                    return;

                try
                {
                    var w = new FileSystemWatcher(dir)
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                        IncludeSubdirectories = false,
                        InternalBufferSize = 32768
                    };
                    FileSystemEventHandler h = (s, e) => Raise(dir);
                    w.Created += h;
                    w.Deleted += h;
                    w.Renamed += (s, e) => Raise(dir);
                    w.Error += (s, e) => Raise(dir);
                    w.EnableRaisingEvents = true;
                    _watchers[dir] = w;
                }
                catch
                {
                    // pasta inacessivel / rede sem suporte: simplesmente sem auto-atualizacao
                }
            }
        }

        public void Unwatch(string dir)
        {
            lock (_lock)
            {
                FileSystemWatcher w;
                if (_watchers.TryGetValue(dir, out w))
                {
                    Dispose(w);
                    _watchers.Remove(dir);
                }
            }
        }

        public void UnwatchUnder(string dir)
        {
            string prefix = dir.TrimEnd('\\') + "\\";
            lock (_lock)
            {
                foreach (string key in _watchers.Keys.ToList())
                {
                    if (string.Equals(key, dir, StringComparison.OrdinalIgnoreCase) ||
                        key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        Dispose(_watchers[key]);
                        _watchers.Remove(key);
                    }
                }
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                foreach (var w in _watchers.Values)
                    Dispose(w);
                _watchers.Clear();
            }
        }

        private void Raise(string dir)
        {
            Action<string> h = Changed;
            if (h != null)
                h(dir);
        }

        private static void Dispose(FileSystemWatcher w)
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            catch
            {
                // ignorado
            }
        }

        public void Dispose()
        {
            Changed = null;
            Clear();
        }
    }
}
