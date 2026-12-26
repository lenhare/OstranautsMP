using BepInEx.Configuration;

namespace OstranautsMultiplayer.UI
{
    public enum ModLanguage
    {
        EN,
        PT
    }

    /// <summary>
    /// Lightweight localization helper. Defaults to English (EN) with optional Portuguese (PT) toggle.
    /// </summary>
    public static class ModText
    {
        public static ModLanguage Current { get; private set; } = ModLanguage.EN;
        private static ConfigEntry<string> _configEntry;

        public static void Init(ConfigFile config)
        {
            if (config == null) return;
            _configEntry = config.Bind("General", "Language", "EN", "UI language: EN (English) or PT (Portuguese)");
            SetLanguage(_configEntry.Value == "PT" ? ModLanguage.PT : ModLanguage.EN, save: false);
        }

        public static void SetLanguage(ModLanguage lang, bool save = true)
        {
            Current = lang;
            if (save && _configEntry != null)
            {
                _configEntry.Value = lang == ModLanguage.PT ? "PT" : "EN";
            }
        }

        public static string T(string en, string pt)
        {
            return Current == ModLanguage.PT ? pt : en;
        }
    }
}
