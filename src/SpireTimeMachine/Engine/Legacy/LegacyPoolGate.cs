using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;

namespace SpireTimeMachine.Engine.Legacy;

/// <summary>
/// Dynamic pool-membership gating utility for M5 <see cref="ILegacyContentModule"/> addons that inject
/// standalone removed <see cref="CardModel"/> or <see cref="RelicModel"/> subclasses into <see cref="ModelDb"/>.
/// Unlike <c>ModHelper.AddModelToPool</c> (which freezes permanently at boot), <see cref="LegacyPoolGate"/>
/// toggles standalone legacy models in and out of pools dynamically per active Time Machine profile while
/// keeping <see cref="CardModel.Pool"/> valid for previewing even when a legacy card is turned off.
/// </summary>
public static class LegacyPoolGate
{
    private sealed class CardGateRule
    {
        public required Type PoolType { get; init; }
        public required ModelId CardId { get; init; }
        public required Func<bool> IsEnabled { get; init; }
    }

    private sealed class RelicGateRule
    {
        public required Type PoolType { get; init; }
        public required ModelId RelicId { get; init; }
        public required Func<bool> IsEnabled { get; init; }
    }

    private static readonly Dictionary<ModelId, CardGateRule> CardRulesById = new();
    private static readonly Dictionary<Type, List<CardGateRule>> CardRulesByPool = new();
    private static readonly Dictionary<ModelId, RelicGateRule> RelicRulesById = new();
    private static readonly Dictionary<Type, List<RelicGateRule>> RelicRulesByPool = new();

    private static bool _cardPatchesInstalled;
    private static bool _relicPatchesInstalled;

    public static void RegisterCardPoolGate<TPool>(Harmony harmony, ModelId cardId, Func<bool> isEnabled)
        where TPool : CardPoolModel
    {
        Type poolType = typeof(TPool);
        var rule = new CardGateRule
        {
            PoolType = poolType,
            CardId = cardId,
            IsEnabled = isEnabled
        };

        CardRulesById[cardId] = rule;
        if (!CardRulesByPool.TryGetValue(poolType, out List<CardGateRule>? list))
        {
            list = new List<CardGateRule>();
            CardRulesByPool[poolType] = list;
        }
        list.RemoveAll(r => r.CardId == cardId);
        list.Add(rule);

        EnsureCardPoolPatches(harmony);
    }

    public static void RegisterRelicPoolGate<TPool>(Harmony harmony, ModelId relicId, Func<bool> isEnabled)
        where TPool : RelicPoolModel
    {
        Type poolType = typeof(TPool);
        var rule = new RelicGateRule
        {
            PoolType = poolType,
            RelicId = relicId,
            IsEnabled = isEnabled
        };

        RelicRulesById[relicId] = rule;
        if (!RelicRulesByPool.TryGetValue(poolType, out List<RelicGateRule>? list))
        {
            list = new List<RelicGateRule>();
            RelicRulesByPool[poolType] = list;
        }
        list.RemoveAll(r => r.RelicId == relicId);
        list.Add(rule);

        EnsureRelicPoolPatches(harmony);
    }

    /// <summary>Resets registered gates (intended for standalone unit tests).</summary>
    internal static void ResetForTests()
    {
        CardRulesById.Clear();
        CardRulesByPool.Clear();
        RelicRulesById.Clear();
        RelicRulesByPool.Clear();
        _cardPatchesInstalled = false;
        _relicPatchesInstalled = false;
    }

    private static void EnsureCardPoolPatches(Harmony harmony)
    {
        if (_cardPatchesInstalled)
        {
            return;
        }

        MethodInfo? allCardsGetter = AccessTools.PropertyGetter(typeof(CardPoolModel), nameof(CardPoolModel.AllCards));
        if (allCardsGetter != null)
        {
            harmony.Patch(allCardsGetter, postfix: new HarmonyMethod(typeof(LegacyPoolGate), nameof(AfterCardPoolAllCards)));
        }

        MethodInfo? cardPoolGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Pool));
        if (cardPoolGetter != null)
        {
            harmony.Patch(cardPoolGetter, prefix: new HarmonyMethod(typeof(LegacyPoolGate), nameof(BeforeCardModelGetPool)));
        }

        _cardPatchesInstalled = true;
    }

    private static void EnsureRelicPoolPatches(Harmony harmony)
    {
        if (_relicPatchesInstalled)
        {
            return;
        }

        MethodInfo? allRelicsGetter = AccessTools.PropertyGetter(typeof(RelicPoolModel), nameof(RelicPoolModel.AllRelics));
        if (allRelicsGetter != null)
        {
            harmony.Patch(allRelicsGetter, postfix: new HarmonyMethod(typeof(LegacyPoolGate), nameof(AfterRelicPoolAllRelics)));
        }

        _relicPatchesInstalled = true;
    }

    private static bool BeforeCardModelGetPool(CardModel __instance, ref CardPoolModel __result)
    {
        if (__instance.Id == null || !CardRulesById.TryGetValue(__instance.Id, out CardGateRule? rule))
        {
            return true;
        }

        CardPoolModel? pool = ModelDb.GetByIdOrNull<CardPoolModel>(ModelDb.GetId(rule.PoolType));
        if (pool != null)
        {
            __result = pool;
            return false;
        }

        return true;
    }

    private static void AfterCardPoolAllCards(CardPoolModel __instance, ref IEnumerable<CardModel> __result)
    {
        if (!CardRulesByPool.TryGetValue(__instance.GetType(), out List<CardGateRule>? rules) || rules.Count == 0)
        {
            return;
        }

        List<CardModel>? list = null;
        foreach (CardGateRule rule in rules)
        {
            bool enabled = rule.IsEnabled();
            list ??= __result.ToList();

            if (enabled)
            {
                if (!list.Any(c => c.Id == rule.CardId))
                {
                    CardModel? model = ModelDb.GetByIdOrNull<CardModel>(rule.CardId);
                    if (model != null)
                    {
                        list.Add(model);
                    }
                }
            }
            else
            {
                list.RemoveAll(c => c.Id == rule.CardId);
            }
        }

        if (list != null)
        {
            __result = list;
        }
    }

    private static void AfterRelicPoolAllRelics(RelicPoolModel __instance, ref IEnumerable<RelicModel> __result)
    {
        if (!RelicRulesByPool.TryGetValue(__instance.GetType(), out List<RelicGateRule>? rules) || rules.Count == 0)
        {
            return;
        }

        List<RelicModel>? list = null;
        foreach (RelicGateRule rule in rules)
        {
            bool enabled = rule.IsEnabled();
            list ??= __result.ToList();

            if (enabled)
            {
                if (!list.Any(r => r.Id == rule.RelicId))
                {
                    RelicModel? model = ModelDb.GetByIdOrNull<RelicModel>(rule.RelicId);
                    if (model != null)
                    {
                        list.Add(model);
                    }
                }
            }
            else
            {
                list.RemoveAll(r => r.Id == rule.RelicId);
            }
        }

        if (list != null)
        {
            __result = list;
        }
    }
}
