using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine.Legacy;

/// <summary>
/// Built-in M5 Legacy Content Pack restoring genuinely removed/renamed cards with their original
/// official artwork, localization, targeting, keywords, hovertips, and gameplay behavior:
/// - <c>CARD.SIDESTEP</c> -> <c>Scare</c> (v0.107.1, Silent Uncommon Skill, 0-cost Exhaust, AoE 1 Weak, original 1000x760 portrait).
/// (Companion renamed card <c>Rapid Shot</c> -> <c>Twin Shot</c> also uses <see cref="LegacyAssetOverlay"/> for its original v0.113.1 artwork and title.)
/// </summary>
public sealed class ClassicRemovedContentModule : ILegacyContentModule
{
    public const string Id = "stm.builtin.classic_removed";
    public const string ScarePortraitResPath = "res://SpireTimeMachine/assets/legacy/cards/scare.png";
    public const string RapidShotPortraitResPath = "res://SpireTimeMachine/assets/legacy/cards/rapid_shot.png";

    private static Func<bool> _isScareActive = static () => false;

    public string ModuleId => Id;
    public string DisplayName => "Classic Removed Cards Pack";
    public string Version => "1.0.0";
    public string Description => "Restores removed/renamed historical cards (Scare v0.107.1 & Rapid Shot v0.113.1) with original artwork and mechanics.";
    public string RequiredGameVersionRange => ">=0.114.0 <0.116.0";
    public bool IsBuiltIn => true;

    public string GetLocalizedDisplayName(string lang)
        => string.Equals(lang, "eng", StringComparison.OrdinalIgnoreCase)
            ? DisplayName
            : "经典移除卡牌还原包";

    public string GetLocalizedDescription(string lang)
        => string.Equals(lang, "eng", StringComparison.OrdinalIgnoreCase)
            ? Description
            : "还原已移除/更名的经典卡牌（v0.107.1「恫吓」原版立绘与机制，配合 v0.113.1「迅捷射击」原版立绘与牌名）。";

    public IReadOnlyList<PatchFile> ProvideLegacyPatchFiles()
    {
        return new[]
        {
            new PatchFile
            {
                PatchVersion = "0.111.1",
                PreviousVersion = "0.107.1",
                ReleaseDate = "2026-11-13",
                Title = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["zhs"] = "v0.111.1（经典移除内容还原）",
                    ["eng"] = "v0.111.1 (Classic Removed Content)"
                },
                Entries = new List<PatchEntry>
                {
                    new()
                    {
                        EntityId = "CARD.SIDESTEP",
                        ClassName = "Sidestep",
                        EntityKind = EntityKind.Card,
                        Group = "Silent",
                        Tier = RollbackTier.LegacyRemoved,
                        Directions = new List<ChangeDirection> { ChangeDirection.MixedNeutral },
                        Summary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["zhs"] = "移除并更名重做（恫吓 → 侧步）：0 费（自身消耗），给予所有敌人 1 层虚弱（升级移除消耗） → 0 费，下回合获得 1(2) 点能量",
                            ["eng"] = "Removed & renamed (Scare → Sidestep): 0-cost (Exhaust), apply 1 Weak to ALL enemies (upgrade removes Exhaust) → 0-cost, gain 1(2) Energy next turn"
                        },
                        RollbackTo = new EntityRollbackPayload
                        {
                            Card = new CardOverride
                            {
                                AddKeywords = new List<string> { "Exhaust" },
                                ReplaceUpgrade = true,
                                UpgradeRemoveKeywords = new List<string> { "Exhaust" },
                                PortraitResPath = ScarePortraitResPath
                            },
                            LocOverrides = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["zhs"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                                {
                                    ["cards/SIDESTEP.title"] = "恫吓",
                                    ["cards/SIDESTEP.description"] = "给予所有敌人1层[gold]虚弱[/gold]。"
                                },
                                ["eng"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                                {
                                    ["cards/SIDESTEP.title"] = "Scare",
                                    ["cards/SIDESTEP.description"] = "Apply 1 [gold]Weak[/gold] to ALL enemies."
                                }
                            }
                        }
                    }
                }
            }
        };
    }

    public void RegisterContent(Harmony harmony, Func<string, bool> isEntityEnabled)
    {
        _isScareActive = () => isEntityEnabled("CARD.SIDESTEP");

        MethodInfo targetTypeGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.TargetType))
            ?? throw new MissingMethodException(nameof(CardModel), "get_TargetType");
        harmony.Patch(targetTypeGetter, postfix: new HarmonyMethod(typeof(ClassicRemovedContentModule), nameof(AfterGetTargetType)));

        MethodInfo hoverTipsGetter = AccessTools.PropertyGetter(typeof(Sidestep), "ExtraHoverTips")
            ?? throw new MissingMethodException(nameof(Sidestep), "get_ExtraHoverTips");
        harmony.Patch(hoverTipsGetter, prefix: new HarmonyMethod(typeof(ClassicRemovedContentModule), nameof(BeforeSidestepExtraHoverTips)));

        MethodInfo onPlay = AccessTools.Method(typeof(Sidestep), "OnPlay", new[] { typeof(PlayerChoiceContext), typeof(CardPlay) })
            ?? throw new MissingMethodException(nameof(Sidestep), "OnPlay");
        harmony.Patch(onPlay, prefix: new HarmonyMethod(typeof(ClassicRemovedContentModule), nameof(BeforeSidestepOnPlay)));
    }

    private static bool IsScareContext(CardModel instance)
        => instance is Sidestep && PreviewOverrideScope.IsVersionActiveFor(instance, _isScareActive, "0.107.1");

    private static void AfterGetTargetType(CardModel __instance, ref TargetType __result)
    {
        if (IsScareContext(__instance))
        {
            __result = TargetType.AllEnemies;
        }
    }

    private static bool BeforeSidestepExtraHoverTips(Sidestep __instance, ref IEnumerable<IHoverTip> __result)
    {
        if (!IsScareContext(__instance))
        {
            return true;
        }

        __result = new[] { HoverTipFactory.FromPower<WeakPower>() };
        return false;
    }

    private static bool BeforeSidestepOnPlay(Sidestep __instance, PlayerChoiceContext choiceContext, ref Task __result)
    {
        if (!IsScareContext(__instance))
        {
            return true;
        }

        __result = ExecuteScareV01071(__instance, choiceContext);
        return false;
    }

    /// <summary>Verbatim v0.107.1 Scare.OnPlay logic: Cast animation + 1 Weak to all hittable enemies.</summary>
    private static async Task ExecuteScareV01071(Sidestep card, PlayerChoiceContext choiceContext)
    {
        await CreatureCmd.TriggerAnim(card.Owner.Creature, "Cast", card.Owner.Character.CastAnimDelay);
        foreach (Creature hittableEnemy in card.CombatState!.HittableEnemies)
        {
            await PowerCmd.Apply<WeakPower>(choiceContext, hittableEnemy, 1m, card.Owner.Creature, card);
        }
    }
}
