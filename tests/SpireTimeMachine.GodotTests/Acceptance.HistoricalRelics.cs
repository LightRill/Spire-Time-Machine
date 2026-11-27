using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;
using SpireTimeMachine.Engine;

public partial class Acceptance
{
    private static async Task VerifyHistoricalRelics()
    {
        var profiles = PatchOrchestrator.Instance.Profiles;
        void Select(string id, string version) => profiles.EnterRunOverride(new Dictionary<string, string> { [id] = version });
        void Latest() => profiles.EnterRunOverride(new Dictionary<string, string>());
        var player = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var ally = Player.CreateForNewRun<Silent>(UnlockState.all, 2);
        var run = RunState.CreateForTest(players: [player, ally], seed: "STM-HISTORICAL-RELICS");
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
        try
        {
            var orobas = (Orobas)ModelDb.Event<Orobas>().ToMutable();
            var tez = (Tezcatara)ModelDb.Event<Tezcatara>().ToMutable();
            static List<EventOption> Options(AncientEventModel ancient, int pool) =>
                (List<EventOption>)AccessTools.DeclaredPropertyGetter(ancient.GetType(), "OptionPool" + pool).Invoke(ancient, null)!;
            Latest();
            Check(Options(orobas, 2).Any(o => o.Relic is SandCastle) && Options(tez, 3).Any(o => o.Relic is SealOfGold), "Latest ancient pools");
            Select("RELIC.SAND_CASTLE", "0.107.1");
            Check(Options(orobas, 1).Last().Relic is SandCastle && Options(orobas, 2).All(o => o.Relic is not SandCastle), "Historical Sand Castle pool/order");
            Select("RELIC.SEAL_OF_GOLD", "0.103.2");
            var secondPool = Options(tez, 2);
            int sealIndex = secondPool.FindIndex(o => o.Relic is SealOfGold);
            Check(sealIndex >= 0 && secondPool[sealIndex + 1].Relic is ToastyMittens && secondPool[sealIndex].Relic!.DynamicVars.Gold.IntValue == 5 &&
                Options(tez, 3).Any(o => o.Relic is PumpkinCandle) && Options(tez, 3).All(o => o.Relic is not SealOfGold), "Historical Seal of Gold pool/order/cost");
            var darv = (Darv)ModelDb.Event<Darv>().ToMutable();
            AccessTools.PropertySetter(typeof(EventModel), nameof(EventModel.Owner)).Invoke(darv, [player]);
            var generator = AccessTools.DeclaredMethod(typeof(Darv), "GenerateInitialOptions");
            var setRng = AccessTools.PropertySetter(typeof(EventModel), nameof(EventModel.Rng));
            (bool pair, bool late) SampleDarv(bool historical, int act)
            {
                if (historical) Select("EVENT.DARV", "0.107.1"); else Latest();
                run.CurrentActIndex = act;
                bool pair = false, late = false;
                for (ulong seed = 1; seed <= 100; seed++)
                {
                    setRng.Invoke(darv, [new Rng(seed)]);
                    var drawn = (IReadOnlyList<EventOption>)generator.Invoke(darv, null)!;
                    pair |= drawn.Count(o => o.Relic is Ectoplasm or Sozu) == 2 || drawn.Count(o => o.Relic is PhilosophersStone or VelvetChoker) == 2;
                    late |= drawn.Any(o => o.Relic is PhilosophersStone or VelvetChoker);
                }
                return (pair, late);
            }
            Check(SampleDarv(true, 1) == (false, false) && SampleDarv(true, 2) == (false, true), "Darv historical pairs and act gates");
            Check(SampleDarv(false, 1) == (true, true), "Darv latest splits pairs and permits both late relics in act 2");
            run.CurrentActIndex = 0;

            var fight = new CombatState(ModelDb.Encounter<AeonglassBoss>().ToMutable(), run);
            fight.AddPlayer(player);
            fight.AddPlayer(ally);
            fight.AddCreature(fight.CreateCreature(ModelDb.Monster<DampCultist>().ToMutable(), CombatSide.Enemy, null));
            CombatManager.Instance.SetUpCombat(fight);
            var turn = AccessTools.Field(typeof(CombatManager), "_turnState").GetValue(CombatManager.Instance)!;
            AccessTools.Property(turn.GetType(), "IsInProgress").SetValue(turn, true);
            var hand = PileType.Hand.GetPile(player);
            var draw = PileType.Draw.GetPile(player);
            var mask = (JeweledMask)ModelDb.Relic<JeweledMask>().ToMutable();
            mask.Owner = player;
            var cell = (PowerCell)ModelDb.Relic<PowerCell>().ToMutable();
            cell.Owner = player;
            var ctx = new ThrowingPlayerChoiceContext();
            foreach (bool historical in new[] { true, false })
            {
                bool maskDrewInnate = false, cellDrewInnate = false;
                for (int i = 0; i < 16; i++)
                {
                    if (historical) Select("RELIC.JEWELED_MASK", "0.107.1"); else Latest();
                    draw.Clear(true);
                    hand.Clear(true);
                    var innatePower = fight.CreateCard<Inflame>(player);
                    innatePower.AddKeyword(CardKeyword.Innate);
                    draw.AddInternal(innatePower, silent: true);
                    draw.AddInternal(fight.CreateCard<DemonForm>(player), silent: true);
                    await mask.BeforeHandDraw(player, ctx, fight);
                    Check(hand.Cards.Count == 1, "Jeweled Mask draw count");
                    maskDrewInnate |= hand.Cards.Contains(innatePower);
                    if (historical) Select("RELIC.POWER_CELL", "0.111.1"); else Latest();
                    draw.Clear(true);
                    hand.Clear(true);
                    var innateZero = fight.CreateCard<Anger>(player);
                    innateZero.AddKeyword(CardKeyword.Innate);
                    draw.AddInternal(innateZero, silent: true);
                    draw.AddInternal(fight.CreateCard<Anger>(player), silent: true);
                    draw.AddInternal(fight.CreateCard<Anger>(player), silent: true);
                    await cell.BeforeSideTurnStart(ctx, CombatSide.Player, [player.Creature], fight);
                    Check(hand.Cards.Count == 2, "Power Cell draw count");
                    cellDrewInnate |= hand.Cards.Contains(innateZero);
                }
                Check(maskDrewInnate == historical && cellDrewInnate == historical, "Mixed Innate/ordinary opening draws");
            }
            var triangle = (RingingTriangle)ModelDb.Relic<RingingTriangle>().ToMutable();
            triangle.Owner = player;
            Select("RELIC.RINGING_TRIANGLE", "0.111.1");
            await triangle.AfterRoomEntered(new CombatRoom(ModelDb.Encounter<AeonglassBoss>().ToMutable(), run));
            Check(!triangle.ShouldFlush(player) && triangle.ShouldFlush(ally) && !player.Creature.HasPower<RetainHandPower>(), "Triangle first turn/owner");
            player.PlayerCombatState!.IncrementTurnNumber();
            Check(triangle.ShouldFlush(player), "Triangle second turn");
            Latest();
            await triangle.AfterRoomEntered(new CombatRoom(ModelDb.Encounter<AeonglassBoss>().ToMutable(), run));
            Check(player.Creature.HasPower<RetainHandPower>(), "Latest Triangle must grant Retain Hand");

            var regal = (Regalite)ModelDb.Relic<Regalite>().ToMutable();
            regal.Owner = player;
            var owned = fight.CreateCard<StrikeIronclad>(player);
            var colorless = fight.CreateCard<Discovery>(player);
            var other = fight.CreateCard<StrikeIronclad>(ally);
            foreach (string version in new[] { "0.99.1", "0.103.2", "0.107.1" })
            {
                Select("RELIC.REGALITE", version);
                // Recreate after switching to resolve this era's canonical Block.
                regal = (Regalite)ModelDb.Relic<Regalite>().ToMutable();
                regal.Owner = player;
                int start = player.Creature.Block;
                await regal.AfterCardEnteredCombat(owned);
                await regal.AfterCardEnteredCombat(other);
                await regal.AfterCardEnteredCombat(colorless);
                int entryGain = player.Creature.Block - start;
                await regal.AfterCardGeneratedForCombat(owned, null);
                await regal.AfterCardGeneratedForCombat(owned, ally);
                await regal.AfterCardGeneratedForCombat(other, player);
                Check(entryGain == (version == "0.99.1" ? 2 : version == "0.103.2" ? 4 : 0) &&
                    player.Creature.Block - start - entryGain == (version == "0.107.1" ? 2 : 0), "Regalite card owner/creator/color era " + version);
            }
            GD.Print("PASS native Darv act/seed groups, ancient pool positions, Jeweled Mask/Power Cell draws, Ringing Triangle and three Regalite eras");
        }
        finally
        {
            profiles.ExitRunOverride();
            RunManager.Instance.CleanUp(graceful: false);
            profiles.ResetAllToLatest();
        }
    }
}
