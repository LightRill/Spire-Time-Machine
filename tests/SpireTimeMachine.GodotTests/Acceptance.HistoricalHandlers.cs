using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Afflictions;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using SpireTimeMachine.Engine;

public partial class Acceptance
{
    private static async Task VerifyHistoricalHandlers()
    {
        var profiles = PatchOrchestrator.Instance.Profiles;
        bool previousTestMode = TestMode.IsOn;
        try
        {
            TestMode.IsOn = true;
            profiles.ResetAllToLatest();
            var run = RunState.CreateForTest(seed: "STM-H2");
            var player = run.Players[0];
            player.AddRelicInternal(ModelDb.Relic<BowlerHat>().ToMutable(), silent: true);
            player.AddRelicInternal(ModelDb.Relic<DragonFruit>().ToMutable(), silent: true);
            profiles.SetEntityVersion("RELIC.BOWLER_HAT", "0.99.1");
            async Task CheckGold(int amount, int expectedGold, int expectedEvents)
            {
                int beforeGold = player.Gold, beforeHp = player.Creature.MaxHp;
                await PlayerCmd.GainGold(amount, player);
                Check(player.Gold - beforeGold == expectedGold && player.Creature.MaxHp - beforeHp == expectedEvents,
                    $"Bowler Hat on {amount} gold: expected {expectedGold} gold and {expectedEvents} Dragon Fruit triggers, " +
                    $"got {player.Gold - beforeGold} gold and {player.Creature.MaxHp - beforeHp} triggers");
            }
            await CheckGold(4, 4, 1);
            await CheckGold(5, 6, 2);
            await CheckGold(10, 12, 2);
            // A recursive application to the 5-gold bonus would yield 31 gold and three events.
            await CheckGold(25, 30, 2);
            profiles.ResetAllToLatest();
            await CheckGold(10, 12, 1);
            var combat = new CombatState(runState: run);
            combat.AddPlayer(player);
            player.ResetCombatState();
            foreach (bool crusher in new[] { false, true })
            foreach (bool rocket in new[] { false, true })
            {
                profiles.SetEntityVersion("MONSTER.CRUSHER", crusher ? "0.99.1" : "latest");
                profiles.SetEntityVersion("MONSTER.ROCKET", rocket ? "0.99.1" : "latest");
                int Apply(MonsterModel monster)
                {
                    var creature = combat.CreateCreature(monster.ToMutable(), CombatSide.Enemy, null);
                    var power = ModelDb.Power<CrabRagePower>().ToMutable();
                    power.ApplyInternal(creature, 1, silent: true);
                    return power.DynamicVars.Strength.IntValue;
                }
                Check(Apply(ModelDb.Monster<Crusher>()) == (crusher ? 5 : 6) && Apply(ModelDb.Monster<Rocket>()) == (rocket ? 5 : 6) &&
                    ModelDb.Power<CrabRagePower>().DynamicVars.Strength.IntValue == 6, "CrabRage canonical/owner isolation");
            }
            profiles.SetEntityVersion("CARD.NIGHTMARE", "0.103.2");
            var card = combat.CreateCard<StrikeIronclad>(player);
            card.AfflictInternal(ModelDb.Affliction<Bound>().ToMutable(), 1);
            var nightmare = (NightmarePower)ModelDb.Power<NightmarePower>().ToMutable();
            var data = AccessTools.Field(typeof(PowerModel), "_internalData");
            var storage = data.GetValue(nightmare)!;
            var cards = (List<CardModel>)AccessTools.Field(typeof(CombatState), "_allCards").GetValue(combat)!;
            int before = cards.Count;
            nightmare.SetSelectedCard(card);
            var selected = (CardModel)AccessTools.Field(storage.GetType(), "selectedCard").GetValue(storage)!;
            Check(cards.Count == before + 1 && !ReferenceEquals(card, selected) && combat.ContainsCard(selected) &&
                selected.Affliction is Bound, "Nightmare must register exactly one clone with its affliction");
            data.SetValue(nightmare, new object());
            try { nightmare.SetSelectedCard(card); throw new Exception("Invalid Nightmare data was accepted"); }
            catch (InvalidOperationException e) when (e.Message.Contains("NightmarePower selection data")) { }
            Check(cards.Count == before + 1, "Nightmare registered an orphan clone after invalid storage");
            GD.Print("PASS native Bowler Hat/Dragon Fruit events, four Crab Rage ownership combinations, Nightmare clone and preflight");
        }
        finally
        {
            profiles.ResetAllToLatest();
            TestMode.IsOn = previousTestMode;
        }
    }
}
