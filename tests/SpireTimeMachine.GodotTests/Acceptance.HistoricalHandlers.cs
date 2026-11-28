using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Afflictions;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.Unlocks;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Core.Models;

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
            VerifyCombatGeneration();
            await VerifyMorphicGrove();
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

    private static void VerifyCombatGeneration()
    {
        var runtime = PatchOrchestrator.Instance;
        foreach (string pin in new[] { "0.99.1", "0.103.2", "0.107.1", "0.111.1", "0.113.0", "latest" })
        {
            if (pin == "latest") runtime.Profiles.ResetAllToLatest();
            else runtime.Profiles.ApplySelection(runtime.Registry.BuildPresetPinToVersion(pin));
            CardModel nightmare = ModelDb.Card<Nightmare>(), mythic = ModelDb.Card<MythicForm>(), control = ModelDb.Card<Inflame>();
            var candidates = CardFactory.FilterForCombat([nightmare, mythic, control]).ToArray();
            Check(candidates.Contains(nightmare) == (pin is "0.99.1" or "0.103.2" or "0.107.1"),
                $"Nightmare combat generation mismatch at {pin}");
            Check(candidates.Contains(mythic) == (pin == "latest") && candidates.Contains(control),
                $"MythicForm or unrelated combat generation mismatch at {pin}");
        }
        Check(runtime.Registry.GetTimeline("CARD.PUNCH_OF_JOY")!.Snapshots.Single().Directions == ChangeDirection.MixedLeansBuff,
            "Punch of Joy must use the mixed, beneficial direction");
        GD.Print("PASS native CardFactory.FilterForCombat Nightmare/Mythic Form across six epochs and Punch of Joy direction");
    }

    private static async Task VerifyMorphicGrove()
    {
        foreach (bool historical in new[] { true, false })
        {
            var profiles = PatchOrchestrator.Instance.Profiles;
            profiles.SetEntityVersion("EVENT.MORPHIC_GROVE", historical ? "0.99.1" : "latest");
            var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
            var run = RunState.CreateForTest(players: [player], seed: "STM-MORPHIC");
            RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
            try
            {
                var ev = (MorphicGrove)ModelDb.Event<MorphicGrove>().ToMutable();
                var deck = PileType.Deck.GetPile(player);
                deck.Clear(silent: true);
                player.Gold = 150;
                for (int n = 0; n <= 2; n++)
                {
                    Check(ev.IsShared != historical && ev.IsAllowed(run) == (historical || n == 2),
                        $"Morphic Grove historical={historical}, transformable cards={n}");
                    if (n < 2) deck.AddInternal(run.CreateCard<StrikeIronclad>(player), silent: true);
                }
                player.Gold = 99;
                Check(!ev.IsAllowed(run), "Morphic Grove admitted a player with only 99 gold");
                player.Gold = 150;
                await ev.BeginEvent(player, null, isPreFinished: false);
                var originals = deck.Cards.ToArray();
                int niche = run.Rng.Niche.ToSerializable().counter, eventRng = ev.Rng.ToSerializable().counter;
                await ev.CurrentOptions.Single(o => o.TextKey.EndsWith(".GROUP", StringComparison.Ordinal)).Chosen();
                Check(ev.IsFinished && player.Gold == (historical ? 50 : 0) && deck.Cards.Count == 2 &&
                    !originals.Intersect(deck.Cards).Any(), "Morphic Grove failed to transform both selected cards or charge the proper price");
                Check((run.Rng.Niche.ToSerializable().counter > niche) == historical &&
                    (ev.Rng.ToSerializable().counter > eventRng) != historical, "Morphic Grove used the wrong epoch's RNG");
            }
            finally { RunManager.Instance.CleanUp(graceful: false); }
        }
        GD.Print("PASS native Morphic Grove 0/1/2 cards, 99/150 Gold, voting, group transformations and epoch-specific RNG");
    }
}
