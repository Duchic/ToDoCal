using System;
using System.Globalization;
using System.Resources;
using System.Windows.Markup;

namespace ToDoCal;

internal enum AppLanguage { Czech, English }

internal static class Localization
{
    private static readonly ResourceManager Strings = new("ToDoCal.Strings", typeof(Localization).Assembly);
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("cs-CZ");
    public static XmlLanguage WindowLanguage => XmlLanguage.GetLanguage(Culture.IetfLanguageTag);

    public static void UseLanguage(AppLanguage language) => Culture =
        CultureInfo.GetCultureInfo(language == AppLanguage.English ? "en-GB" : "cs-CZ");

    public static string Translate(string key) => Strings.GetString(key, Culture) ?? key;

    public static string Translate(string key, params object?[] values) => string.Format(Culture, Translate(key), values);

    public static string CzechText(string key) => Strings.GetString(key, CultureInfo.GetCultureInfo("cs-CZ")) ?? key;
}
