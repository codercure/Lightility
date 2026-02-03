using System.Collections.Generic;
using System.Globalization;

namespace Lightility;

internal static class Strings
{
    private static readonly Dictionary<string, string> En = new()
    {
        ["NoMonitors"] = "No compatible monitors found",
        ["Exit"] = "Exit",
        ["MenuError"] = "Menu error. See log.",
        ["ExternalMonitor"] = "External Monitor",
        ["InternalDisplay"] = "Internal Display",
        ["InternalPrefix"] = "Internal",
    };

    private static readonly Dictionary<string, string> Ru = new()
    {
        ["NoMonitors"] = "Совместимые мониторы не найдены",
        ["Exit"] = "Выход",
        ["MenuError"] = "Ошибка меню. См. лог.",
        ["ExternalMonitor"] = "Внешний монитор",
        ["InternalDisplay"] = "Встроенный дисплей",
        ["InternalPrefix"] = "Встроенный",
    };

    private static Dictionary<string, string> CurrentMap
    {
        get
        {
#if FORCE_RU
            return Ru;
#elif FORCE_EN
            return En;
#else
            var lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return lang == "ru" ? Ru : En;
#endif
        }
    }

    public static string NoMonitors => Get("NoMonitors");
    public static string Exit => Get("Exit");
    public static string MenuError => Get("MenuError");
    public static string ExternalMonitor => Get("ExternalMonitor");
    public static string InternalDisplay => Get("InternalDisplay");
    public static string InternalPrefix => Get("InternalPrefix");

    private static string Get(string key)
    {
        var map = CurrentMap;
        if (map.TryGetValue(key, out var value))
        {
            return value;
        }

        if (En.TryGetValue(key, out value))
        {
            return value;
        }

        return key;
    }
}
