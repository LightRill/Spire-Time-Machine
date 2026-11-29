using System;

namespace SpireTimeMachine.Core;

/// <summary>
/// Centralizes locale classification so Chinese variants (zhs/zht/zh-*) map to Simplified Chinese
/// and all other game languages (eng, jpn, kor, fra, deu, ...) consistently fall back to English.
/// </summary>
public static class LocaleHelper
{
    public static bool IsChineseLocale(string? lang)
        => !string.IsNullOrWhiteSpace(lang) &&
           lang.Trim().StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    public static string NormalizeToSupportedLocale(string? lang)
        => IsChineseLocale(lang) ? "zhs" : "eng";
}
