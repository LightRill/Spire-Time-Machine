using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Unlocks;
using SpireTimeMachine.Core;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.Handlers;
using SpireTimeMachine.Engine.LegacyModels;

public partial class Acceptance
{
    private static async Task VerifyDoorEncounters()
    {
        var profile = PatchOrchestrator.Instance.Profiles;
        foreach (string era in new[] { "0.99.1", "0.103.2" })
        {
            var party = new[]
            {
                Player.CreateForNewRun<Ironclad>(UnlockState.all, 1),
                Player.CreateForNewRun<Silent>(UnlockState.all, 2)
            };
            var run = RunState.CreateForTest(players: party, seed: "STM-DOOR-ROUND");
            var manager = RunManager.Instance;
            try
            {
                Check(profile.SetEntityVersion("MONSTER.AEONGLASS", era) == ProfileMutationStatus.Applied, "Unable to select boss era");
                manager.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
                LocalContext.NetId = party[0].NetId;
                var encounter = ModelDb.Encounter<AeonglassBoss>().ToMutable();
                var combat = new CombatState(encounter, run);
                foreach (var player in party) combat.AddPlayer(player);
                encounter.GenerateMonstersWithSlots(run);
                var monster = encounter.MonstersWithSlots[0].Item1;
                var creature = combat.CreateCreature(monster, CombatSide.Enemy, era == "0.99.1" ? "door" : null);
                combat.AddCreature(creature);
                var loop = CombatManager.Instance;
                loop.SetUpCombat(combat);
                var turn = AccessTools.Field(typeof(CombatManager), "_turnState").GetValue(loop)!;
                AccessTools.Property(turn.GetType(), "IsInProgress").SetValue(turn, true);
                await loop.AfterCreatureAdded(creature);
                if (monster is StmLegacyDoor door)
                {
                    int originalHp = creature.CurrentHp;
                    await CreatureCmd.Kill(creature);
                    var maker = (StmLegacyDoormakerV0991)door.Doormaker.Monster!;
                    Check(creature.GetPower<StmDoorRevivalPower>()!.IsHalfDead && !loop.IsEnding, "Door break ended combat");
                    await (Task)AccessTools.Method(maker.GetType(), "GetBackInMove").Invoke(maker, new object[] { combat.PlayerCreatures })!;
                    Check(creature.CurrentHp == originalHp + 20, "Door revival did not gain 20 HP");
                    await CreatureCmd.Kill(creature);
                    Check(maker.NextMove.Id == "WHAT_IS_IT_MOVE" && !loop.IsEnding, "Second door break did not reset the opening move");
                    AssertDoorSave(combat, run, typeof(StmLegacyDoor));
                    await CreatureCmd.Kill(door.Doormaker);
                    Check(loop.IsEnding, "The maker's death did not end combat");
                }
                else
                {
                    var maker = (StmLegacyDoormakerV1032)monster;
                    var primary = combat.CreateCard<StrikeIronclad>(party[0]);
                    var permanent = combat.CreateCard<DefendIronclad>(party[0]);
                    var teammate = combat.CreateCard<StrikeSilent>(party[1]);
                    foreach (var card in new CardModel[] { primary, permanent, teammate })
                        PileType.Hand.GetPile(card.Owner).AddInternal(card, silent: true);
                    CardCmd.ApplyKeyword(permanent, CardKeyword.Exhaust);
                    foreach (var player in party)
                    {
                        player.Creature.SetMaxHpInternal(9999);
                        player.Creature.SetCurrentHpInternal(9999);
                    }
                    foreach (string expected in new[] { "HUNGER_MOVE", "SCRUTINY_MOVE", "GRASP_MOVE", "HUNGER_MOVE" })
                    {
                        await maker.PerformMove();
                        maker.RollMove(combat.PlayerCreatures);
                        Check(maker.NextMove.Id == expected, $"Unexpected phase {maker.NextMove.Id}");
                        Check(permanent.Keywords.Contains(CardKeyword.Exhaust), "Phase transition removed permanent Exhaust");
                        foreach (CardModel card in new CardModel[] { primary, teammate })
                        {
                            Check(card.Keywords.Contains(CardKeyword.Exhaust) == (expected == "HUNGER_MOVE"), $"Wrong temporary Exhaust in {expected}");
                            Check((card.Affliction is StmWeightedAffliction) == (expected == "GRASP_MOVE"), $"Wrong Weighted in {expected}");
                        }
                    }
                    AssertDoorSave(combat, run, typeof(StmLegacyDoormakerV1032));
                }
                DoormakerRollbackCoordinator.SetDreadOverrideForTests(() => true);
                var dread = ModelDb.Encounter<AeonglassBoss>().ToMutable();
                dread.GenerateMonstersWithSlots(run);
                Check(dread.MonstersWithSlots[0].Item1 is Aeonglass, "Dread must retain Aeonglass");
            }
            finally
            {
                DoormakerRollbackCoordinator.SetDreadOverrideForTests(null);
                manager.CleanUp(false);
                profile.ResetAllToLatest();
            }
        }
        GD.Print("PASS native two-player boss cycles, second door break, permanent Exhaust, room/run round trips and Dread");
        VerifyRecordedBossHistory();
    }

    private static void AssertDoorSave(CombatState combat, RunState run, Type expectedMonster)
    {
        var packet = new PacketWriter();
        new CombatRoom(combat).ToSerializable().Serialize(packet);
        var reader = new PacketReader();
        reader.Reset(packet.Buffer);
        var saved = new SerializableRoom();
        saved.Deserialize(reader);
        var restored = CombatRoom.FromSerializable(saved, run);
        restored.Encounter.GenerateMonstersWithSlots(run);
        Check(restored.Encounter.MonstersWithSlots[0].Item1.GetType() == expectedMonster, "Room model ID round trip failed");
        var state = RunState.FromSerializable(RunManager.Instance.ToSave(null));
        Check(state.Players.Count == 2 && state.Rng.Seed == run.Rng.Seed, "Run round trip lost a player or seed");
    }
}
