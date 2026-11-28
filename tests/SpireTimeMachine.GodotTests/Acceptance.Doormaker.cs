using System;
using System.Collections.Generic;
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
using MegaCrit.Sts2.Core.Multiplayer.Replay;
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
    private async Task VerifyDoorEncounters()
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
        await VerifyDoorTweenLifetime();
        await VerifyReplayHydratesDeck();
        VerifyRecordedBossHistory();
    }

    private async Task VerifyDoorTweenLifetime()
    {
        var room = new Node2D();
        AddChild(room);
        try
        {
            foreach (string scenario in new[] { "finished", "freed", "wrongRoom", "killed" })
            {
                var owner = new Node2D();
                var other = new Node2D();
                room.AddChild(owner);
                room.AddChild(other);
                var tween = owner.CreateTween();
                tween.TweenProperty(owner, "position:x", 10f, scenario is "freed" or "killed" ? 60d : 0.03d);
                Task<bool> continuation = StmLegacyDoormakerV0991.FinishedInRoom(tween, owner,
                    scenario == "wrongRoom" ? other : room);
                if (scenario == "freed") owner.QueueFree();
                if (scenario == "killed") tween.Kill();
                for (int frame = 0; frame < 120 && !continuation.IsCompleted; frame++) await WaitUiFrames(1);
                Check(continuation.IsCompleted && await continuation == (scenario == "finished"),
                    $"Door animation continuation failed its owner and room check ({scenario})");
                if (GodotObject.IsInstanceValid(owner) && !owner.IsQueuedForDeletion()) owner.QueueFree();
                other.QueueFree();
            }
        }
        finally { room.QueueFree(); }
        GD.Print("PASS native Doormaker tween finished, freed owner, foreign room and killed tween");
    }

    private static async Task VerifyReplayHydratesDeck()
    {
        var orchestrator = PatchOrchestrator.Instance;
        var profiles = orchestrator.Profiles;
        var store = (RunBindingStore)AccessTools.Field(typeof(PatchOrchestrator), "_runBindings").GetValue(orchestrator)!;
        var manager = RunManager.Instance;
        var party = new[] { Player.CreateForNewRun<Ironclad>(UnlockState.all, 1), Player.CreateForNewRun<Silent>(UnlockState.all, 2) };
        var run = RunState.CreateForTest(players: party, seed: "STM-RECORDED-DECK");
        string? key = null;
        try
        {
            manager.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
            LocalContext.NetId = party[0].NetId;
            manager.GenerateRooms();
            var save = manager.ToSave(null);
            save.Players[0].Deck.Add(new() { Id = ModelDb.Card<Lullaby>().Id, CurrentUpgradeLevel = 1 });
            manager.CleanUp(false);
            key = RunBindingStore.Key(RunBindingStore.Group(run.Rng.StringSeed, true, (int)run.GameMode,
                run.AscensionLevel, party.Select(p => p.NetId)), save.StartTime);
            var recorded = new Dictionary<string, string> { ["CARD.LULLABY"] = "0.113.0" };
            Check(await store.Record(key, recorded), "Record the two-player replay binding");
            profiles.ResetAllToLatest();
            var restored = RunState.FromSerializable(save);
            var upgraded = restored.Players[0].Deck.Cards.OfType<Lullaby>().Single();
            Check(upgraded.Keywords.Contains(CardKeyword.Innate) && profiles.EffectiveFingerprint == "vanilla",
                "Replay hydration must apply historical Lullaby+ Innate and release its temporary override");
            manager.SetUpReplay(restored, new CombatReplay { serializableRun = save }, party[0].NetId);
            Check(profiles.GetActiveSnapshot("CARD.LULLABY")?.TargetVersion == "0.113.0" && profiles.IsLockedByActiveRun,
                "Native SetUpReplay must reactivate the recording's rules");
            manager.CleanUp(false);
            Check(!profiles.IsLockedByActiveRun && profiles.EffectiveFingerprint == "vanilla" && store.Find(key)?.Count == 1,
                "Native replay cleanup must restore the menu and retain the recording's binding");
        }
        finally
        {
            manager.CleanUp(false);
            if (key != null) store.RemoveCompleted(key);
            await store.WhenIdle;
            profiles.ResetAllToLatest();
        }
        GD.Print("PASS native multiplayer replay hydrates Lullaby+ under recorded rules and restores the menu");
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
