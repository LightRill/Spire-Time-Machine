using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.Unlocks;
using SpireTimeMachine.Engine;

public partial class Acceptance
{
    private static void SelectHistoricalRule(string entity, string version)
    {
        var rules = PatchOrchestrator.Instance.Profiles;
        rules.EnterRunOverride(version == "latest" ? new Dictionary<string, string>() : new Dictionary<string, string> { [entity] = version });
        Check(rules.GetSelectedVersionOrLatest(entity) == version, $"Unavailable rule {entity}@{version}");
    }

    private static async Task VerifyHistoricalCardRules()
    {
        var first = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var other = Player.CreateForNewRun<Silent>(UnlockState.all, 2);
        var run = RunState.CreateForTest(players: [first, other], seed: "STM-CARD-RULES");
        var combat = new CombatState(ModelDb.Encounter<AeonglassBoss>().ToMutable(), run);
        foreach (var player in run.Players) combat.AddPlayer(player);
        LocalContext.NetId = first.NetId;
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
        try
        {
            var target = combat.CreateCreature(ModelDb.Monster<DampCultist>().ToMutable(), CombatSide.Enemy, null);
            combat.AddCreature(target);
            target.SetMaxHpInternal(1000);
            target.SetCurrentHpInternal(1000);
            var loop = CombatManager.Instance;
            loop.SetUpCombat(combat);
            var turn = AccessTools.Field(typeof(CombatManager), "_turnState").GetValue(loop)!;
            AccessTools.Property(turn.GetType(), "IsInProgress").SetValue(turn, true);
            await VerifyWahChoKiThorns(combat, first, target);
            await VerifyRitualRules(combat, first, other);
            await VerifyScrapeDraw(combat, target, first);
            await VerifyGrantedCardCosts(combat, first);
            foreach (int hp in new[] { 11, 12 })
            foreach (string era in new[] { "latest", "0.99.1" })
            {
                SelectHistoricalRule("EVENT.ROUND_TEA_PARTY", era);
                first.Creature.SetCurrentHpInternal(12);
                other.Creature.SetCurrentHpInternal(hp);
                Check(ModelDb.Event<RoundTeaParty>().IsAllowed(run) == (era == "0.99.1" || hp == 12), $"Tea party multiplayer {hp}/{era}");
                var solo = RunState.CreateForTest(seed: "STM-TEA");
                solo.Players[0].Creature.SetCurrentHpInternal(hp);
                Check(ModelDb.Event<RoundTeaParty>().IsAllowed(solo) == (era == "0.99.1" || hp == 12), $"Tea party solo {hp}/{era}");
            }
        }
        finally
        {
            TestRngInjector.Cleanup();
            PatchOrchestrator.Instance.Profiles.ExitRunOverride();
            RunManager.Instance.CleanUp(graceful: false);
            LocalContext.NetId = null;
        }
        GD.Print("PASS native Forgotten Ritual epochs, Scrape local/global draw, three energy/star grants, solo/party tea threshold");
        await VerifySicEmOsty();
    }

    private static async Task VerifyRitualRules(CombatState combat, Player first, Player other)
    {
        var history = CombatManager.Instance.History;
        foreach (var era in new[] { "0.99.1", "0.107.1", "0.111.1", "latest" })
        foreach (bool upgraded in new[] { false, true })
        {
            SelectHistoricalRule("CARD.FORGOTTEN_RITUAL", era);
            var ritual = HistoricalHandCard<ForgottenRitual>(combat, first);
            if (upgraded) CardCmd.Upgrade(ritual);
            Check(ritual.Keywords.Contains(CardKeyword.Exhaust) == (era != "0.99.1"), $"Forgotten Ritual Exhaust {era}");
            history.Clear();
            history.CardExhausted(combat, combat.CreateCard<StrikeSilent>(other));
            await CheckEnergy(era == "0.111.1");
            history.CardExhausted(combat, combat.CreateCard<StrikeIronclad>(first));
            await CheckEnergy(true);
            combat.RoundNumber++;
            await CheckEnergy(era == "0.111.1");
            ritual.Pile!.RemoveInternal(ritual, silent: true);
            async Task CheckEnergy(bool expected)
            {
                int energy = first.PlayerCombatState!.Energy;
                await PlayHistoricalEffect(ritual);
                Check(first.PlayerCombatState.Energy - energy == (expected ? (upgraded ? 4 : 3) : 0), $"Forgotten Ritual energy {era}/upgraded={upgraded}/eligible={expected}");
            }
        }
    }

    private static async Task VerifyScrapeDraw(CombatState combat, Creature target, Player player)
    {
        var choice = new ThrowingPlayerChoiceContext();
        await PowerCmd.Apply<CorruptionPower>(choice, player.Creature, 1, player.Creature, null);
        try
        {
            foreach (string era in new[] { "latest", "0.107.1" })
            {
                SelectHistoricalRule("CARD.SCRAPE", era);
                foreach (var type in new[] { PileType.Draw, PileType.Hand, PileType.Discard }) type.GetPile(player).Clear(silent: true);
                var globalFree = combat.CreateCard<DefendIronclad>(player);
                var localFree = combat.CreateCard<DefendIronclad>(player);
                localFree.EnergyCost.SetThisTurnOrUntilPlayed(0);
                var xCost = combat.CreateCard<Whirlwind>(player);
                var attack = combat.CreateCard<StrikeIronclad>(player);
                foreach (var card in new CardModel[] { globalFree, localFree, xCost, attack }) PileType.Draw.GetPile(player).AddInternal(card, silent: true);
                Check(globalFree.EnergyCost.GetWithModifiers(CostModifiers.All) == 0 && globalFree.EnergyCost.GetWithModifiers(CostModifiers.Local) > 0, "Scrape fixture lacks a global cost change");
                await PlayHistoricalEffect(HistoricalHandCard<Scrape>(combat, player), target);
                Check(globalFree.Pile?.Type == (era == "latest" ? PileType.Hand : PileType.Discard) &&
                    localFree.Pile?.Type == PileType.Hand && xCost.Pile?.Type == PileType.Discard && attack.Pile?.Type == PileType.Discard,
                    $"Scrape discard membership {era}");
            }
        }
        finally { await PowerCmd.Remove<CorruptionPower>(player.Creature); }
    }

    private static async Task VerifyGrantedCardCosts(CombatState combat, Player player)
    {
        var crossbow = ModelDb.Relic<Crossbow>().ToMutable();
        player.AddRelicInternal(crossbow, silent: true);
        var potion = ModelDb.Potion<LiquidMemories>().ToMutable();
        player.AddPotionInternal(potion, silent: true);
        using var selection = CardSelectorStack.SetTestSelector(new TestCardSelector());
        foreach (string entity in new[] { "CARD.DISCOVERY", "RELIC.CROSSBOW", "POTION.LIQUID_MEMORIES" })
        foreach (string era in new[] { "0.99.1", "latest" })
        foreach (bool starCost in new[] { true, false })
        {
            SelectHistoricalRule(entity, era);
            PileType.Hand.GetPile(player).Clear(silent: true);
            PileType.Discard.GetPile(player).Clear(silent: true);
            CardModel card = starCost ? combat.CreateCard<CrescentSpear>(player) : combat.CreateCard<StrikeIronclad>(player);
            int stars = card.CurrentStarCost;
            switch (entity)
            {
                case "CARD.DISCOVERY":
                    var discovery = combat.CreateCard<Discovery>(player);
                    discovery.MockSelectedCard(card);
                    await PlayHistoricalEffect(discovery);
                    break;
                case "RELIC.CROSSBOW":
                    TestRngInjector.SetCombatCardGenerationOverride([card]);
                    await crossbow.AfterSideTurnStart(CombatSide.Player, [player.Creature], combat);
                    break;
                default:
                    PileType.Discard.GetPile(player).AddInternal(card, silent: true);
                    await (Task)AccessTools.Method(typeof(LiquidMemories), "OnUse").Invoke(potion, [new ThrowingPlayerChoiceContext(), player.Creature])!;
                    break;
            }
            int expectedStars = starCost && era == "latest" ? 0 : stars;
            Check(card.Pile?.Type == PileType.Hand && card.EnergyCost.GetWithModifiers(CostModifiers.All) == 0 && card.CurrentStarCost == expectedStars,
                $"{entity}@{era}: expected hand/0 energy/{expectedStars} stars, got {card.Pile?.Type}/{card.EnergyCost.GetWithModifiers(CostModifiers.All)}/{card.CurrentStarCost}");
        }
    }
}
