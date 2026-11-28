using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;
using MegaCrit.Sts2.Core.ValueProps;
using SpireTimeMachine.Core;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.Handlers;

public partial class Acceptance
{
    private static async Task VerifyHistoricalPowers()
    {
        var profiles = PatchOrchestrator.Instance.Profiles;
        profiles.ResetAllToLatest();
        foreach (var handler in HistoricalPowerHandlers.Create())
            Check(profiles.SetEntityVersion(handler.EntityId, handler.TargetVersion) == ProfileMutationStatus.Applied, handler.HandlerId);
        try
        {
            foreach (var (count, act, boss) in new[] { (1, 0, false), (2, 0, false), (4, 1, false), (4, 2, false), (4, 2, true) })
            {
                var players = Enumerable.Range(1, count).Select(id => Player.CreateForNewRun<Fool>(UnlockState.all, (ulong)id)).ToArray();
                var run = RunState.CreateForTest(players: players, seed: $"STM-POWERS-{count}-{act}-{boss}");
                run.CurrentActIndex = act;
                LocalContext.NetId = players[0].NetId;
                var encounter = boss ? (EncounterModel)ModelDb.Encounter<AeonglassBoss>() : ModelDb.Encounter<TunnelerNormal>();
                var fight = new CombatRoom(encounter.ToMutable(), run).CombatState;
                foreach (var player in players) fight.AddPlayer(player);
                RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
                try
                {
                    var enemy = fight.CreateCreature(ModelDb.Monster<DampCultist>().ToMutable(), CombatSide.Enemy, null);
                    fight.AddCreature(enemy);
                    CombatManager.Instance.SetUpCombat(fight);
                    var turn = AccessTools.Field(typeof(CombatManager), "_turnState").GetValue(CombatManager.Instance)!;
                    AccessTools.Property(turn.GetType(), "IsInProgress").SetValue(turn, true);
                    int linear = count == 1 ? 10 : 10 * (2 * count - 1);
                    int skittish = count == 1 ? 10 : count * (act == 0 ? 11 : act == 2 && boss ? 13 : 12);
                    await VerifyPowerScaling<ArtifactPower>(players[0].Creature, enemy, linear);
                    await VerifyPowerScaling<SlipperyPower>(players[0].Creature, enemy, linear);
                    await VerifyPowerScaling<SkittishPower>(players[0].Creature, enemy, skittish);
                    if (count == 1)
                        await VerifyLegacyCardPowers(fight, players[0], enemy);
                    if (count == 2)
                    {
                        await VerifyQuietusArrowLifetime(fight, enemy, players[0], players[1]);
                        await VerifyHistoricalDamageCap(fight, players[0]);
                        await VerifyDoomTurnBoundary(fight, players[0], players[1]);
                    }
                }
                finally { RunManager.Instance.CleanUp(graceful: false); }
            }
        }
        finally { LocalContext.NetId = null; profiles.ResetAllToLatest(); }
        GD.Print("PASS native Quietus arrow lifecycle, Doom player turn boundary, Exoskeleton before block, historical enemy/player scaling (1/2/4 players, acts 1/2/3 and boss)");
    }

    private static async Task VerifyPowerScaling<T>(Creature player, Creature enemy, int expected) where T : PowerModel
    {
        var choice = new ThrowingPlayerChoiceContext();
        var power = await PowerCmd.Apply<T>(choice, enemy, 10, enemy, null);
        Check(power?.Amount == expected, $"{typeof(T).Name} initial expected {expected}, got {power?.Amount}");
        await PowerCmd.Apply<T>(choice, enemy, 10, enemy, null);
        Check(power!.Amount == expected * 2, $"{typeof(T).Name} reapplication expected {expected * 2}, got {power.Amount}");
        await PowerCmd.Decrement(power);
        Check(power.Amount == expected * 2 - 1, "Local decrement scaled with party size");
        await PowerCmd.Remove(power);
        power = await PowerCmd.Apply<T>(choice, player, 10, player, null);
        Check(power?.Amount == 10, $"{typeof(T).Name} modified a player");
        await PowerCmd.Remove(power);
        power = await PowerCmd.Apply<T>(choice, enemy, 10, null, null);
        Check(power?.Amount == 10, $"{typeof(T).Name} scaled without a giver");
        await PowerCmd.Remove(power);
    }

    private static async Task VerifyQuietusArrowLifetime(CombatState fight, Creature target, Player shooter, Player ally)
    {
        var choice = new ThrowingPlayerChoiceContext();
        var card = HistoricalHandCard<FoolishShot>(fight, shooter);
        await PowerCmd.Apply<QuietusPower>(choice, shooter.Creature, 2, shooter.Creature, card);
        async Task<ArrowSlot> Shoot(Player player, CardModel? source)
        {
            ArrowCmd.GainArrowSlot(player);
            var arrow = await ArrowCmd.TryShootArrow(player, choice, source);
            await ArrowCmd.ImpaleTarget(target, arrow!, null, choice, source);
            return arrow!;
        }
        var ordinary = await Shoot(shooter, null);
        var special = await Shoot(shooter, card);
        var other = await Shoot(ally, HistoricalHandCard<FoolishShot>(fight, ally));
        var impale = target.GetPowerInstances<ImpaledPower>().Single(p => p.Applier == shooter.Creature);
        Check((int)special.Status == 2 && !special.IsAvailable && impale.Arrows.SequenceEqual([ordinary]),
            "Quietus did not destroy only the named card shot after the impale hook");
        Check(other.Status == ArrowStatus.Away && target.GetPowerInstances<ImpaledPower>().Any(p => p.Arrows.Contains(other)),
            "Quietus destroyed a teammate's arrow");
        await ArrowCmd.DislodgeArrow(target, shooter, choice, card);
        Check(ordinary.IsAvailable && !special.IsAvailable, "Dislodging a normal arrow revived a destroyed arrow");

        // Other post-impale listeners may dislodge the shot before the outer impale call completes.
        var early = await ArrowCmd.TryShootArrow(shooter, choice, card);
        var activeImpale = await PowerCmd.Apply<ImpaledPower>(choice, target, 1, shooter.Creature, card);
        activeImpale!.AddArrow(early!);
        await ArrowCmd.DislodgeArrow(fight, activeImpale, choice, card);
        await activeImpale.RemoveIfNoArrows();
        var writer = new PacketWriter();
        writer.Write(NetFullCombatState.ArrowSlotState.From(early!));
        var reader = new PacketReader();
        reader.Reset(writer.Buffer);
        Check(reader.Read<NetFullCombatState.ArrowSlotState>().arrowStatus == 2, "An early dislodge revived the shot or lost the destroyed state on the wire");

        ArrowCmd.GainArrowSlot(shooter);
        var last = shooter.PlayerCombatState!.Arrows.Last();
        var attack = DamageCmd.Attack(1).FromCard(card, HistoricalCardPlay(card, target)).FromArrow().Targeting(target);
        await ArrowCmd.ShootArrowAtTarget(target, shooter, attack, choice);
        Check((int)last.Status == 2 && !shooter.Creature.HasPower<QuietusPower>(),
            "Consuming Quietus during the attack canceled destruction of the in-flight arrow");
    }

    private static async Task VerifyHistoricalDamageCap(CombatState fight, Player player)
    {
        var choice = new ThrowingPlayerChoiceContext();
        var exo = fight.CreateCreature(ModelDb.Monster<Exoskeleton>().ToMutable(), CombatSide.Enemy, null);
        fight.AddCreature(exo);
        await PowerCmd.Apply<HardToKillPower>(choice, exo, 9, exo, null);
        try
        {
            foreach (var (era, loss) in new[] { ("0.113.0", 2), ("latest", 9), ("0.107.1", 2) })
            {
                SelectHistoricalRule("MONSTER.EXOSKELETON", era);
                await CreatureCmd.GainBlock(exo, 7, ValueProp.Unpowered, null, fast: true);
                int hp = exo.CurrentHp;
                await CreatureCmd.Damage(choice, exo, 20, ValueProp.Move, player.Creature);
                Check(hp - exo.CurrentHp == loss && exo.Block == 0, $"Exoskeleton {era}: expected {loss} HP lost, got {hp - exo.CurrentHp}");
                foreach (string lang in new[] { "eng", "zhs" })
                foreach (string key in new[] { "HARD_TO_KILL_POWER.description", "HARD_TO_KILL_POWER.smartDescription" })
                {
                    string? text = LocOverlayPatcher.ResolveActiveOverride("powers", key, lang);
                    Check(era == "latest" ? text == null : text?.Contains(lang == "eng" ? "damage taken" : "所有伤害") == true,
                        $"Exoskeleton {era}: unexpected {lang} {key}: {text}");
                }
            }
        }
        finally { PatchOrchestrator.Instance.Profiles.ExitRunOverride(); }
    }

    private static async Task VerifyDoomTurnBoundary(CombatState fight, Player player, Player ally)
    {
        var choice = new ThrowingPlayerChoiceContext();
        var doom = await PowerCmd.Apply<DoomPower>(choice, player.Creature, player.Creature.CurrentHp, ally.Creature, null);
        await doom!.AfterSideTurnEnd(choice, CombatSide.Player, fight.PlayerCreatures);
        Check(player.Creature.IsAlive, "Historical Doom still killed the player in the late phase");
        await doom.BeforeSideTurnEnd(choice, CombatSide.Player, [ally.Creature]);
        Check(player.Creature.IsAlive, "Doom fired for a nonparticipant");
        await doom.BeforeSideTurnEnd(choice, CombatSide.Player, fight.PlayerCreatures);
        Check(player.Creature.IsDead && ally.Creature.IsAlive, "Historical Doom did not kill just the doomed player in the early phase");
    }
}
