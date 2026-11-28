using System.Globalization;
using QuickLook.Common.Helpers;

namespace QuickLook.Plugin.TreeExplorer.Services
{
    /// <summary>Localizacao minima: Portugues (pt-*) e Ingles (padrao).</summary>
    internal static class Loc
    {
        public static readonly bool IsPt =
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt";

        public static string T(string pt, string en)
        {
            return IsPt ? pt : en;
        }
    }

    /// <summary>Persistencia de preferencias usando o SettingHelper do proprio QuickLook.</summary>
    internal static class Settings
    {
        private const string Domain = "QuickLook.Plugin.TreeExplorer";

        public static T Get<T>(string key, T fallback)
        {
            try
            {
                return SettingHelper.Get(key, fallback, Domain);
            }
            catch
            {
                return fallback;
            }
        }

        public static void Set(string key, object value)
        {
            try
            {
                SettingHelper.Set(key, value, Domain);
            }
            catch
            {
                // preferencias sao opcionais
            }
        }
    }
}
