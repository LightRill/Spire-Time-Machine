using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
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
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;
using SpireTimeMachine.Engine;

public partial class Acceptance
{
    private static Task PlayCombatCard(CardModel card, Creature target)
    {
        int energy = card.EnergyCost.GetWithModifiers(CostModifiers.All);
        var resources = new ResourceInfo { EnergySpent = energy, EnergyValue = energy, StarsSpent = 0, StarValue = 0 };
        return card.OnPlayWrapper(new ThrowingPlayerChoiceContext(), target, false, resources, skipCardPileVisuals: true);
    }

    private static async Task VerifyWahChoKiThorns(CombatState combat, Player player, Creature target)
    {
        var choice = new ThrowingPlayerChoiceContext();
        await PowerCmd.Apply<ThornsPower>(choice, target, 3, target, null);
        try
        {
            foreach (string era in new[] { "0.113.0", "latest" })
            {
                SelectHistoricalRule("CARD.WAH_CHO_KI", era);
                await CreatureCmd.LoseBlock(choice, player.Creature, player.Creature.Block, null);
                foreach (var pile in new[] { PileType.Hand, PileType.Draw }) pile.GetPile(player).Clear(silent: true);
                var draw = combat.CreateCard<DefendIronclad>(player);
                PileType.Draw.GetPile(player).AddInternal(draw, silent: true);
                var attack = HistoricalHandCard<WahChoKi>(combat, player);
                int playerHp = player.Creature.CurrentHp, targetHp = target.CurrentHp;
                await PlayCombatCard(attack, target);
                bool historical = era == "0.113.0";
                Check(playerHp - player.Creature.CurrentHp == (historical ? 0 : 3) &&
                    player.Creature.Block == (historical ? 6 : 8) && targetHp - target.CurrentHp == (historical ? 9 : 8) &&
                    target.IsAlive && draw.Pile?.Type == PileType.Hand && attack.Pile?.Type == PileType.Discard,
                    $"Wah Cho Ki {era}: HP loss {playerHp - player.Creature.CurrentHp}, Block {player.Creature.Block}, " +
                    $"damage {targetHp - target.CurrentHp}, drawn card in {draw.Pile?.Type}, attack in {attack.Pile?.Type}");
            }
        }
        finally { await PowerCmd.Remove<ThornsPower>(target); }
        GD.Print("PASS native Wah Cho Ki versus Thorns 3: 0.113.0 loses 0 HP and keeps 6 Block; latest loses 3 HP and keeps 8 Block; both draw");
    }

    private static async Task VerifySicEmOsty()
    {
        var first = Player.CreateForNewRun<Necrobinder>(UnlockState.all, 1);
        var second = Player.CreateForNewRun<Necrobinder>(UnlockState.all, 2);
        var run = RunState.CreateForTest(players: [first, second], seed: "STM-SIC-EM");
        var combat = new CombatState(ModelDb.Encounter<AeonglassBoss>().ToMutable(), run);
        foreach (var player in run.Players) combat.AddPlayer(player);
        LocalContext.NetId = first.NetId;
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
        try
        {
            var target = combat.CreateCreature(ModelDb.Monster<DampCultist>().ToMutable(), CombatSide.Enemy, null);
            combat.AddCreature(target);
            target.SetMaxHpInternal(4000);
            target.SetCurrentHpInternal(4000);
            CombatManager.Instance.SetUpCombat(combat);
            var turn = AccessTools.Field(typeof(CombatManager), "_turnState").GetValue(CombatManager.Instance)!;
            AccessTools.Property(turn.GetType(), "IsInProgress").SetValue(turn, true);
            foreach (var player in run.Players) await OstyCmd.Summon(new ThrowingPlayerChoiceContext(), player, 5, null);

            foreach (string era in new[] { "0.103.2", "0.111.1", "latest" })
            {
                SelectHistoricalRule("CARD.SIC_EM", era);
                int printed = era == "0.103.2" ? 2 : 3;
                foreach (int amount in new[] { printed, 2 }.Distinct())
                {
                    foreach (var player in run.Players)
                    {
                        var card = HistoricalHandCard<SicEm>(combat, player);
                        var powerVar = card.DynamicVars["SicEmPower"];
                        Check(!card.IsUpgraded && powerVar.IntValue == printed, $"Unexpected unupgraded Sic 'Em amount in {era}");
                        // Also compare the attribution rule at a controlled two stacks per player.
                        if (amount != printed) powerVar.BaseValue = amount;
                        await PlayCombatCard(card, target);
                    }
                    bool shared = era != "latest";
                    var powers = target.Powers.OfType<SicEmPower>().ToArray();
                    Check(powers.Length == (shared ? 1 : 2) && powers.Single(p => p.Applier == first.Creature).Amount == (shared ? 2 * amount : amount) &&
                        (shared || powers.Single(p => p.Applier == second.Creature).Amount == amount), $"Sic 'Em ownership {era}, {amount} per card");
                    int a = first.Osty!.MaxHp, b = second.Osty!.MaxHp, targetHp = target.CurrentHp;
                    await PlayCombatCard(HistoricalHandCard<Unleash>(combat, first), target);
                    await PlayCombatCard(HistoricalHandCard<Unleash>(combat, second), target);
                    Check(target.CurrentHp < targetHp && target.IsAlive && first.Osty.MaxHp - a == (shared ? amount * 2 : amount) &&
                        second.Osty.MaxHp - b == (shared ? 0 : amount), $"Sic 'Em {era}, {amount} per card: A+{first.Osty.MaxHp - a}, B+{second.Osty.MaxHp - b}");
                    foreach (var power in powers) await PowerCmd.Remove(power);
                }
            }
        }
        finally
        {
            PatchOrchestrator.Instance.Profiles.ExitRunOverride();
            RunManager.Instance.CleanUp(graceful: false);
            LocalContext.NetId = null;
        }
        GD.Print("PASS native two Necrobinders playing Sic 'Em and Unleash: 0.103.2 A+4/B+0, 0.111.1 A+6/B+0, latest A+3/B+3; controlled two-stack cases verified");
    }
}
