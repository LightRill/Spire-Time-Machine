using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine;

/// <summary>
/// Dynamic localization overlay engine for M3 Tier 2/3 rollbacks.
/// Intercepts <see cref="LocTable.GetRawText(string)"/> for active global rollbacks
/// (combat, compendium, hovertips, rest sites, powers), <see cref="LocString.GetRawText()"/>
/// for per-instance <see cref="PreviewOverrideScope"/> bindings, AND derivative HoverTip creation
/// (<see cref="CardModel.HoverTips"/>, <see cref="RelicModel.HoverTips"/>, <see cref="HoverTipFactory.FromCard(CardModel, bool)"/>,
/// <see cref="HoverTipFactory.FromEnchantment(EnchantmentModel, int)"/>) so Left (Active) vs Right (Preview)
/// cards, child token cards, enchantments, and tooltips stay 100% isolated from global state.
/// </summary>
public sealed class LocOverlayPatcher
{
    private static readonly FieldInfo? TableNameField = AccessTools.Field(typeof(LocTable), "_name");
    private static readonly FieldInfo? EnchantmentDynamicVarsField = AccessTools.Field(typeof(EnchantmentModel), "_dynamicVars");

    private static ProfileManager? _profiles;
    private static RollbackRegistry? _registry;

    // Maps (table, key) -> (lang -> rawTemplate). Rebuilt whenever the active profile changes.
    private static Dictionary<(string Table, string Key), Dictionary<string, string>> _activeOverrides = new();

    // Permanent custom localization entries for mod-restored legacy models (e.g., Doormaker, Door, Hunger/Scrutiny/Grasp, Devoured/Weighted).
    private static readonly Dictionary<(string Table, string Key), Dictionary<string, string>> CustomFallbackEntries = new(TableKeyComparer.Instance);

    // Mod-owned main_menu_ui keys (zhs) used when the game runs under another Chinese locale (e.g. zht),
    // because STS2's LocManager falls back to eng whenever a mod omits a language-specific loc file.
    private static volatile Dictionary<string, string> _chineseUiFallbackEntries = new(StringComparer.Ordinal);

    // Conditional dynamic localization providers (e.g., AeonglassBoss title/loss overridden to Doormaker only in non-Dread runs).
    private static readonly object ProviderGate = new();
    private static volatile Func<string, string, string, string?>[] _dynamicProviders = [];

    public static void RegisterChineseUiFallback(IReadOnlyDictionary<string, string>? entries)
    {
        if (entries == null || entries.Count == 0)
        {
            _chineseUiFallbackEntries = new Dictionary<string, string>(StringComparer.Ordinal);
            return;
        }

        var copy = new Dictionary<string, string>(entries.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> kvp in entries)
        {
            if (!string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrEmpty(kvp.Value))
            {
                copy[kvp.Key] = kvp.Value;
            }
        }
        _chineseUiFallbackEntries = copy;
    }

    internal static string? ResolveChineseUiFallback(string table, string key, string lang)
    {
        if (!string.Equals(table, "main_menu_ui", StringComparison.OrdinalIgnoreCase) ||
            !LocaleHelper.IsChineseLocale(lang) ||
            string.Equals(lang, "zhs", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return _chineseUiFallbackEntries.TryGetValue(key, out string? value) ? value : null;
    }

    public static void RegisterCustomEntry(string table, string key, string zhs, string eng)
    {
        if (string.IsNullOrWhiteSpace(table) || string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        CustomFallbackEntries[(table, key)] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["zhs"] = zhs,
            ["eng"] = eng
        };
    }

    public static void RegisterDynamicProvider(Func<string, string, string, string?> provider)
    {
        if (provider == null) return;
        lock (ProviderGate)
        {
            if (!_dynamicProviders.Contains(provider)) _dynamicProviders = [.. _dynamicProviders, provider];
        }
    }

    internal static void UnregisterDynamicProvider(Func<string, string, string, string?> provider)
    {
        lock (ProviderGate)
            _dynamicProviders = _dynamicProviders.Where(p => p != provider).ToArray();
    }

    public static string? ResolveCustomOrDynamic(string table, string key, string lang)
    {
        foreach (var provider in _dynamicProviders)
        {
            string? dyn = provider(table, key, lang);
            if (dyn != null)
            {
                return dyn;
            }
        }

        return ResolveCustomFallback(table, key, lang) ?? ResolveChineseUiFallback(table, key, lang);
    }

    internal static string? ResolveCustomFallback(string table, string key, string lang)
    {
        if (CustomFallbackEntries.TryGetValue((table, key), out Dictionary<string, string>? langMap))
        {
            return PickLocalizedText(langMap, lang);
        }

        return null;
    }

    public void Install(Harmony harmony, RollbackRegistry registry, ProfileManager profiles, CompatibilityGuard guard)
    {
        _registry = registry;
        _profiles = profiles;
        RebuildActiveOverrides();

        profiles.ProfileChanged += RebuildActiveOverrides;

        guard.TryInstall(harmony, "Engine.Loc.LocStringGetRawText", scoped =>
        {
            MethodInfo method = AccessTools.Method(typeof(LocString), nameof(LocString.GetRawText), Type.EmptyTypes)
                ?? throw new MissingMethodException(nameof(LocString), nameof(LocString.GetRawText));
            scoped.Patch(method, prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeLocStringGetRawText)));
        }, msg => Log.Error(msg));

        guard.TryInstall(harmony, "Engine.Loc.LocTableGetRawText", scoped =>
        {
            MethodInfo method = AccessTools.Method(typeof(LocTable), nameof(LocTable.GetRawText), new[] { typeof(string) })
                ?? throw new MissingMethodException(nameof(LocTable), nameof(LocTable.GetRawText));
            scoped.Patch(method, prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeLocTableGetRawText)));

            MethodInfo hasEntry = AccessTools.Method(typeof(LocTable), nameof(LocTable.HasEntry), new[] { typeof(string) })
                ?? throw new MissingMethodException(nameof(LocTable), nameof(LocTable.HasEntry));
            scoped.Patch(hasEntry, prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeLocTableHasEntry)));
        }, msg => Log.Error(msg));

        guard.TryInstall(harmony, "Engine.Loc.CardDescriptionBinding", scoped =>
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Description))
                ?? throw new MissingMethodException(nameof(CardModel), "get_Description");
            scoped.Patch(getter, postfix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(AfterModelLocStringCreated)));

            MethodInfo titleGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TitleLocString))
                ?? throw new MissingMethodException(nameof(CardModel), "get_TitleLocString");
            scoped.Patch(titleGetter, postfix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(AfterModelLocStringCreated)));
        }, msg => Log.Error(msg));

        guard.TryInstall(harmony, "Engine.Loc.RelicDescriptionBinding", scoped =>
        {
            MethodInfo dynGetter = AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.DynamicDescription))
                ?? throw new MissingMethodException(nameof(RelicModel), "get_DynamicDescription");
            scoped.Patch(dynGetter, postfix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(AfterModelLocStringCreated)));

            MethodInfo evtGetter = AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.DynamicEventDescription))
                ?? throw new MissingMethodException(nameof(RelicModel), "get_DynamicEventDescription");
            scoped.Patch(evtGetter, postfix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(AfterModelLocStringCreated)));
        }, msg => Log.Error(msg));

        guard.TryInstall(harmony, "Engine.Preview.HoverTipsIsolation", scoped =>
        {
            MethodInfo cardHoverTipsGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.HoverTips))
                ?? throw new MissingMethodException(nameof(CardModel), "get_HoverTips");
            scoped.Patch(
                cardHoverTipsGetter,
                prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeModelGetHoverTips)),
                finalizer: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(FinallyModelGetHoverTips)));

            MethodInfo relicHoverTipsGetter = AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.HoverTips))
                ?? throw new MissingMethodException(nameof(RelicModel), "get_HoverTips");
            scoped.Patch(
                relicHoverTipsGetter,
                prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeModelGetHoverTips)),
                finalizer: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(FinallyModelGetHoverTips)));

            MethodInfo fromCard = AccessTools.Method(typeof(HoverTipFactory), nameof(HoverTipFactory.FromCard), new[] { typeof(CardModel), typeof(bool) })
                ?? throw new MissingMethodException(nameof(HoverTipFactory), nameof(HoverTipFactory.FromCard));
            scoped.Patch(fromCard, prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeHoverTipFromCard)));

            MethodInfo fromEnchantment = AccessTools.Method(typeof(HoverTipFactory), nameof(HoverTipFactory.FromEnchantment), new[] { typeof(EnchantmentModel), typeof(int) })
                ?? throw new MissingMethodException(nameof(HoverTipFactory), nameof(HoverTipFactory.FromEnchantment));
            scoped.Patch(fromEnchantment, prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeHoverTipFromEnchantment)));
        }, msg => Log.Error(msg));
    }

    public static void RebuildActiveOverrides()
    {
        var next = new Dictionary<(string Table, string Key), Dictionary<string, string>>(TableKeyComparer.Instance);
        if (_profiles == null || _registry == null)
        {
            _activeOverrides = next;
            return;
        }

        foreach (VersionSnapshot snap in _profiles.ActiveSnapshots.Values)
        {
            Dictionary<string, Dictionary<string, string>>? locOverrides = snap.Entry.RollbackTo.LocOverrides;
            if (locOverrides == null || locOverrides.Count == 0)
            {
                continue;
            }

            string defaultTable = InferDefaultTable(snap.EntityId, snap.EntityKind);
            foreach (KeyValuePair<string, Dictionary<string, string>> langPair in locOverrides)
            {
                string lang = langPair.Key;
                foreach (KeyValuePair<string, string> entryPair in langPair.Value)
                {
                    (string table, string key) = ParseTableAndKey(entryPair.Key, defaultTable);
                    if (string.IsNullOrEmpty(table) || string.IsNullOrEmpty(key))
                    {
                        continue;
                    }

                    var composite = (table, key);
                    if (!next.TryGetValue(composite, out Dictionary<string, string>? langMap))
                    {
                        langMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        next[composite] = langMap;
                    }
                    langMap[lang] = entryPair.Value;
                }
            }
        }

        _activeOverrides = next;
    }

    public static string? ResolveActiveOverride(string table, string key, string lang)
    {
        if (!_activeOverrides.TryGetValue((table, key), out Dictionary<string, string>? langMap))
        {
            return null;
        }

        return PickLocalizedText(langMap, lang);
    }

    internal static string? ResolveSnapshotOverride(VersionSnapshot snapshot, string table, string key, string lang)
    {
        Dictionary<string, Dictionary<string, string>>? locOverrides = snapshot.Entry.RollbackTo.LocOverrides;
        if (locOverrides == null || locOverrides.Count == 0)
        {
            return null;
        }

        string defaultTable = InferDefaultTable(snapshot.EntityId, snapshot.EntityKind);
        string qualifiedKey = $"{table}/{key}";

        foreach (string candidateLang in EnumerateLanguageFallbacks(lang))
        {
            if (!locOverrides.TryGetValue(candidateLang, out Dictionary<string, string>? tableMap))
            {
                continue;
            }

            if (tableMap.TryGetValue(qualifiedKey, out string? qualifiedVal))
            {
                return qualifiedVal;
            }

            if (string.Equals(table, defaultTable, StringComparison.OrdinalIgnoreCase) &&
                tableMap.TryGetValue(key, out string? bareVal))
            {
                return bareVal;
            }
        }

        return null;
    }

    private static void AfterModelLocStringCreated(AbstractModel __instance, LocString __result)
    {
        if (__result != null)
        {
            PreviewOverrideScope.PropagateBinding(__instance, __result);
        }
    }

    private static bool BeforeLocStringGetRawText(LocString __instance, ref string __result)
    {
        string lang = GetCurrentLanguage();
        if (!PreviewOverrideScope.TryGetBoundLocOverride(__instance, lang, out bool isPreviewBound, out string? previewText))
        {
            return true;
        }

        if (!isPreviewBound)
        {
            return true;
        }

        if (previewText != null)
        {
            __result = previewText;
            return false;
        }

        // Bound to vanilla or to a snapshot without an override for this key:
        // fetch vanilla raw text while bypassing active global overrides so active rollbacks don't leak into previews.
        if (LocManager.Instance != null)
        {
            using (PreviewOverrideScope.EnterVanillaBypass())
            {
                __result = LocManager.Instance.GetTable(__instance.LocTable).GetRawText(__instance.LocEntryKey);
            }
            return false;
        }

        return true;
    }

    private static void BeforeModelGetHoverTips(AbstractModel __instance, out IDisposable? __state)
    {
        __state = PreviewOverrideScope.EnterPreviewContextFor(__instance);
    }

    private static void FinallyModelGetHoverTips(IDisposable? __state)
    {
        __state?.Dispose();
    }

    private static bool BeforeHoverTipFromCard(CardModel card, bool upgrade, ref IHoverTip __result)
    {
        if (!PreviewOverrideScope.HasActiveThreadPreviewContext)
        {
            return true;
        }

        // Clone the derivative card, bind it to the hovered parent card's preview context,
        // and reset its caches BEFORE upgrading so base and upgraded child previews match the hovered version.
        var clone = (CardModel)card.MutableClone();
        PreviewOverrideScope.PropagateActiveThreadContext(clone);
        DataCardPatcher.ResetModelCaches(clone);
        if (upgrade && clone.IsUpgradable)
        {
            clone.UpgradeInternal();
            clone.FinalizeUpgradeInternal();
        }

        __result = new CardHoverTip(clone);
        return false;
    }

    private static bool BeforeHoverTipFromEnchantment(EnchantmentModel enchantment, int amount, ref IEnumerable<IHoverTip> __result)
    {
        if (!PreviewOverrideScope.HasActiveThreadPreviewContext)
        {
            return true;
        }

        enchantment.AssertCanonical();
        EnchantmentModel clone = enchantment.ToMutable();
        PreviewOverrideScope.PropagateActiveThreadContext(clone);
        // Clear cloned canonical DynamicVars so the enchantment recomputes CanonicalVars under the active preview context.
        EnchantmentDynamicVarsField?.SetValue(clone, null);
        clone.Amount = amount;
        clone.RecalculateValues();
        __result = clone.HoverTips;
        return false;
    }

    private static bool BeforeLocTableGetRawText(LocTable __instance, string key, ref string __result)
    {
        string? text = ResolveTableOverride(__instance, key);
        if (text == null) return true;
        __result = text;
        return false;
    }

    private static bool BeforeLocTableHasEntry(LocTable __instance, string key, ref bool __result)
    {
        if (ResolveTableOverride(__instance, key) == null) return true;
        __result = true;
        return false;
    }

    private static string? ResolveTableOverride(LocTable table, string key)
    {
        if (TableNameField?.GetValue(table) is not string name || name.Length == 0) return null;
        string lang = GetCurrentLanguage();
        if (PreviewOverrideScope.TryGetActiveThreadPreviewBinding(out bool vanilla, out VersionSnapshot? snapshot))
        {
            if (vanilla || snapshot == null) return null;
            return ResolveSnapshotOverride(snapshot, name, key, lang) ?? ResolveCustomFallback(name, key, lang);
        }
        return ResolveActiveOverride(name, key, lang) ?? ResolveCustomOrDynamic(name, key, lang);
    }

    private static string GetCurrentLanguage()
    {
        try
        {
            return LocManager.Instance?.Language ?? "zhs";
        }
        catch
        {
            return "zhs";
        }
    }

    private static string? PickLocalizedText(Dictionary<string, string> langMap, string lang)
    {
        foreach (string candidate in EnumerateLanguageFallbacks(lang))
        {
            if (langMap.TryGetValue(candidate, out string? value))
            {
                return value;
            }
        }
        return null;
    }

    private static IEnumerable<string> EnumerateLanguageFallbacks(string lang)
    {
        if (!string.IsNullOrWhiteSpace(lang))
        {
            yield return lang;
        }
        string primary = LocaleHelper.NormalizeToSupportedLocale(lang);
        if (!string.Equals(lang, primary, StringComparison.OrdinalIgnoreCase))
        {
            yield return primary;
        }
        string secondary = primary == "eng" ? "zhs" : "eng";
        if (!string.Equals(lang, secondary, StringComparison.OrdinalIgnoreCase))
        {
            yield return secondary;
        }
    }

    private static string InferDefaultTable(string entityId, EntityKind entityKind)
    {
        int dot = entityId.IndexOf('.');
        string prefix = dot > 0 ? entityId[..dot].ToUpperInvariant() : string.Empty;
        return prefix switch
        {
            "CARD" => "cards",
            "RELIC" => "relics",
            "MONSTER" => "monsters",
            "POWER" => "powers",
            "POTION" => "potions",
            "EVENT" => entityKind == EntityKind.Ancient ? "ancients" : "events",
            _ => string.Empty
        };
    }

    private static (string Table, string Key) ParseTableAndKey(string rawKey, string defaultTable)
    {
        int slash = rawKey.IndexOf('/');
        if (slash > 0 && slash < rawKey.Length - 1)
        {
            return (rawKey[..slash], rawKey[(slash + 1)..]);
        }
        return (defaultTable, rawKey);
    }

    private sealed class TableKeyComparer : IEqualityComparer<(string Table, string Key)>
    {
        public static readonly TableKeyComparer Instance = new();

        public bool Equals((string Table, string Key) x, (string Table, string Key) y)
        {
            return string.Equals(x.Table, y.Table, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(x.Key, y.Key, StringComparison.Ordinal);
        }

        public int GetHashCode((string Table, string Key) obj)
        {
            return HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Table),
                StringComparer.Ordinal.GetHashCode(obj.Key));
        }
    }
}
