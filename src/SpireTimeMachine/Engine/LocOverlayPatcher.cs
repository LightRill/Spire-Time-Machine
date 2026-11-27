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

    // Conditional dynamic localization providers (e.g., AeonglassBoss title/loss overridden to Doormaker only in non-Dread runs).
    private static readonly List<Func<string, string, string, string?>> DynamicProviders = new();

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
        if (provider != null && !DynamicProviders.Contains(provider))
        {
            DynamicProviders.Add(provider);
        }
    }

    public static string? ResolveCustomOrDynamic(string table, string key, string lang)
    {
        for (int i = 0; i < DynamicProviders.Count; i++)
        {
            string? dyn = DynamicProviders[i](table, key, lang);
            if (dyn != null)
            {
                return dyn;
            }
        }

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

        guard.TryExecute("Engine.Loc.LocStringGetRawText", () =>
        {
            MethodInfo method = AccessTools.Method(typeof(LocString), nameof(LocString.GetRawText), Type.EmptyTypes)
                ?? throw new MissingMethodException(nameof(LocString), nameof(LocString.GetRawText));
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeLocStringGetRawText)));
        }, msg => Log.Error(msg));

        guard.TryExecute("Engine.Loc.LocTableGetRawText", () =>
        {
            MethodInfo method = AccessTools.Method(typeof(LocTable), nameof(LocTable.GetRawText), new[] { typeof(string) })
                ?? throw new MissingMethodException(nameof(LocTable), nameof(LocTable.GetRawText));
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeLocTableGetRawText)));

            MethodInfo hasEntry = AccessTools.Method(typeof(LocTable), nameof(LocTable.HasEntry), new[] { typeof(string) })
                ?? throw new MissingMethodException(nameof(LocTable), nameof(LocTable.HasEntry));
            harmony.Patch(hasEntry, prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeLocTableHasEntry)));
        }, msg => Log.Error(msg));

        guard.TryExecute("Engine.Loc.CardDescriptionBinding", () =>
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Description))
                ?? throw new MissingMethodException(nameof(CardModel), "get_Description");
            harmony.Patch(getter, postfix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(AfterModelLocStringCreated)));

            MethodInfo titleGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TitleLocString))
                ?? throw new MissingMethodException(nameof(CardModel), "get_TitleLocString");
            harmony.Patch(titleGetter, postfix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(AfterModelLocStringCreated)));
        }, msg => Log.Error(msg));

        guard.TryExecute("Engine.Loc.RelicDescriptionBinding", () =>
        {
            MethodInfo dynGetter = AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.DynamicDescription))
                ?? throw new MissingMethodException(nameof(RelicModel), "get_DynamicDescription");
            harmony.Patch(dynGetter, postfix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(AfterModelLocStringCreated)));

            MethodInfo evtGetter = AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.DynamicEventDescription))
                ?? throw new MissingMethodException(nameof(RelicModel), "get_DynamicEventDescription");
            harmony.Patch(evtGetter, postfix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(AfterModelLocStringCreated)));
        }, msg => Log.Error(msg));

        guard.TryExecute("Engine.Preview.HoverTipsIsolation", () =>
        {
            MethodInfo cardHoverTipsGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.HoverTips))
                ?? throw new MissingMethodException(nameof(CardModel), "get_HoverTips");
            harmony.Patch(
                cardHoverTipsGetter,
                prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeModelGetHoverTips)),
                finalizer: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(FinallyModelGetHoverTips)));

            MethodInfo relicHoverTipsGetter = AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.HoverTips))
                ?? throw new MissingMethodException(nameof(RelicModel), "get_HoverTips");
            harmony.Patch(
                relicHoverTipsGetter,
                prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeModelGetHoverTips)),
                finalizer: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(FinallyModelGetHoverTips)));

            MethodInfo fromCard = AccessTools.Method(typeof(HoverTipFactory), nameof(HoverTipFactory.FromCard), new[] { typeof(CardModel), typeof(bool) })
                ?? throw new MissingMethodException(nameof(HoverTipFactory), nameof(HoverTipFactory.FromCard));
            harmony.Patch(fromCard, prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeHoverTipFromCard)));

            MethodInfo fromEnchantment = AccessTools.Method(typeof(HoverTipFactory), nameof(HoverTipFactory.FromEnchantment), new[] { typeof(EnchantmentModel), typeof(int) })
                ?? throw new MissingMethodException(nameof(HoverTipFactory), nameof(HoverTipFactory.FromEnchantment));
            harmony.Patch(fromEnchantment, prefix: new HarmonyMethod(typeof(LocOverlayPatcher), nameof(BeforeHoverTipFromEnchantment)));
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
        string? tableName = TableNameField?.GetValue(__instance) as string;
        if (string.IsNullOrEmpty(tableName))
        {
            return true;
        }

        string lang = GetCurrentLanguage();

        // Thread-local preview context (e.g. evaluating hovertips for a preview card/relic) takes strict precedence
        // and NEVER leaks active global overrides into vanilla or other-version previews.
        if (PreviewOverrideScope.TryGetActiveThreadPreviewBinding(out bool forceVanilla, out VersionSnapshot? previewSnapshot))
        {
            if (forceVanilla || previewSnapshot == null)
            {
                return true;
            }

            string? previewOverride = ResolveSnapshotOverride(previewSnapshot, tableName, key, lang);
            if (previewOverride != null)
            {
                __result = previewOverride;
                return false;
            }

            return true;
        }

        if (_activeOverrides.Count > 0)
        {
            string? overrideText = ResolveActiveOverride(tableName, key, lang);
            if (overrideText != null)
            {
                __result = overrideText;
                return false;
            }
        }

        string? customOrDynamic = ResolveCustomOrDynamic(tableName, key, lang);
        if (customOrDynamic != null)
        {
            __result = customOrDynamic;
            return false;
        }

        return true;
    }

    private static bool BeforeLocTableHasEntry(LocTable __instance, string key, ref bool __result)
    {
        string? tableName = TableNameField?.GetValue(__instance) as string;
        if (string.IsNullOrEmpty(tableName))
        {
            return true;
        }

        if (CustomFallbackEntries.ContainsKey((tableName, key)))
        {
            __result = true;
            return false;
        }

        if (DynamicProviders.Count > 0)
        {
            string lang = GetCurrentLanguage();
            for (int i = 0; i < DynamicProviders.Count; i++)
            {
                if (DynamicProviders[i](tableName, key, lang) != null)
                {
                    __result = true;
                    return false;
                }
            }
        }

        return true;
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
        if (string.Equals(lang, "zht", StringComparison.OrdinalIgnoreCase))
        {
            yield return "zhs";
        }
        if (!string.Equals(lang, "eng", StringComparison.OrdinalIgnoreCase))
        {
            yield return "eng";
        }
        if (!string.Equals(lang, "zhs", StringComparison.OrdinalIgnoreCase))
        {
            yield return "zhs";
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
