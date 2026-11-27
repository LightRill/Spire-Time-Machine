using System;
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
using MegaCrit.Sts2.Core.ValueProps;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.LegacyModels;

public partial class Acceptance
{
    private static async Task VerifyGrappleTuneShot()
    {
        var profiles = PatchOrchestrator.Instance.Profiles;
        profiles.ResetAllToLatest();
        profiles.SetEntityVersion("CARD.NOT_YET", "0.99.1");
        profiles.SetEntityVersion("CARD.TUNE", "0.113.0");
        profiles.SetEntityVersion("CARD.FLORESCENCE", "0.113.0");
        var first = Player.CreateForNewRun<Ironclad>(UnlockState.all, 1);
        var second = Player.CreateForNewRun<Silent>(UnlockState.all, 2);
        var run = RunState.CreateForTest(players: [first, second], seed: "STM-HISTORICAL-POWER");
        LocalContext.NetId = first.NetId;
        var fight = new CombatState(ModelDb.Encounter<AeonglassBoss>().ToMutable(), run);
        foreach (Player player in run.Players) fight.AddPlayer(player);
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService(), shouldSave: false);
        try
        {
            var target = fight.CreateCreature(ModelDb.Monster<DampCultist>().ToMutable(), CombatSide.Enemy, null);
            fight.AddCreature(target);
            var combat = CombatManager.Instance;
            combat.SetUpCombat(fight);
            // The headless fixture starts directly at the decision phase, without driving the combat-room scene.
            var turnState = AccessTools.Field(typeof(CombatManager), "_turnState").GetValue(combat)!;
            AccessTools.Property(turnState.GetType(), "IsInProgress").SetValue(turnState, true);
            target.SetMaxHpInternal(999);
            target.SetCurrentHpInternal(999);
            await VerifyNativeGrapple(fight, target, first, second);
            await VerifyNativeShot(fight, target, first, second);
            await VerifyNativeTune(fight, first, second);
        }
        finally
        {
            RunManager.Instance.CleanUp(graceful: false);
            profiles.ResetAllToLatest();
            LocalContext.NetId = null;
        }
        GD.Print("PASS native Grapple/Artifact and appliers, Florescence clone damage, Tune/Free Card combat lifetime");
    }

    private static T HistoricalHandCard<T>(CombatState fight, Player player) where T : CardModel
    {
        var card = fight.CreateCard<T>(player);
        PileType.Hand.GetPile(player).AddInternal(card, silent: true);
        return card;
    }

    private static CardPlay HistoricalCardPlay(CardModel card, Creature? target = null) => new()
    {
        Card = card, Player = card.Owner, Target = target, ResultPile = PileType.Discard,
        Resources = new ResourceInfo { EnergySpent = 1, EnergyValue = 1, StarsSpent = 0, StarValue = 0 },
        IsAutoPlay = false, PlayIndex = 0, PlayCount = 1
    };

    private static Task PlayHistoricalEffect(CardModel card, Creature? target = null)
        => (Task)AccessTools.Method(card.GetType(), "OnPlay").Invoke(card, [new ThrowingPlayerChoiceContext(), HistoricalCardPlay(card, target)])!;

    private static async Task VerifyNativeGrapple(CombatState fight, Creature target, Player first, Player second)
    {
        var choice = new ThrowingPlayerChoiceContext();
        await PowerCmd.Apply<ArtifactPower>(choice, target, 1, target, null);
        int appliedArtifact = target.GetPowerAmount<ArtifactPower>();
        var grapple = HistoricalHandCard<NotYet>(fight, first);
        await PlayHistoricalEffect(grapple, target);
        int hp = target.CurrentHp;
        await CreatureCmd.GainBlock(first.Creature, 1, ValueProp.Unpowered, null, fast: true);
        Check(appliedArtifact > 0 && target.GetPowerAmount<ArtifactPower>() == appliedArtifact - 1 &&
            !target.HasPower<StmLegacyGrapplePower>() && target.CurrentHp == hp, "Artifact did not absorb exactly one Grapple application");
        await PowerCmd.Remove<ArtifactPower>(target);
        await PlayHistoricalEffect(grapple, target);
        await PlayHistoricalEffect(grapple, target);
        var upgraded = HistoricalHandCard<NotYet>(fight, second);
        CardCmd.Upgrade(upgraded);
        await PlayHistoricalEffect(upgraded, target);
        var instances = target.Powers.OfType<StmLegacyGrapplePower>().ToArray();
        Check(instances.Length == 3 && instances.Count(p => p.Applier == first.Creature && p.Amount == 5) == 2 &&
            instances.Single(p => p.Applier == second.Creature).Amount == 7, "Grapple applications did not preserve separate source instances");
        hp = target.CurrentHp;
        await CreatureCmd.GainBlock(second.Creature, 1, ValueProp.Unpowered, null, fast: true);
        Check(hp - target.CurrentHp == 7, "Teammate block triggered the wrong Grapple applications");
        hp = target.CurrentHp;
        await CreatureCmd.GainBlock(first.Creature, 1, ValueProp.Unpowered, null, fast: true);
        Check(hp - target.CurrentHp == 10, "Two Grapples from one player must trigger twice");
        Check(instances[0].Icon.GetWidth() == 256 && instances[0].BigIcon.GetHeight() == 256 &&
            instances[0].HasRemoteDescription && instances[0].HasSmartDescription, "Missing archived Grapple presentation");
        await PowerCmd.Remove(instances[0]);
        foreach (var remaining in target.Powers.OfType<StmLegacyGrapplePower>().ToArray())
            await remaining.AfterSideTurnEnd(choice, CombatSide.Player, fight.PlayerCreatures);
        Check(!target.HasPower<StmLegacyGrapplePower>(), "Grapple survived dispel or end of turn");
    }

    private static async Task VerifyNativeShot(CombatState fight, Creature target, Player first, Player second)
    {
        HistoricalHandCard<FoolishShot>(fight, first);
        HistoricalHandCard<FoolishShot>(fight, first);
        var flowers = HistoricalHandCard<Florescence>(fight, first);
        CardCmd.Upgrade(flowers);
        await PlayHistoricalEffect(flowers);
        var shot = PileType.Hand.GetPile(first).Cards.OfType<TheShot>().Single();
        var copy = (TheShot)shot.CreateClone();
        await CardPileCmd.AddGeneratedCardToCombat(copy, PileType.Hand, first);
        var secondCopy = (TheShot)copy.CreateClone();
        await CardPileCmd.AddGeneratedCardToCombat(secondCopy, PileType.Hand, first);
        foreach (var card in new[] { shot, copy, secondCopy })
            Check(card.IsUpgraded && card.DynamicVars.CalculatedDamage.Calculate(target) == 26,
                $"The Shot clone={card.IsClone} upgraded={card.IsUpgraded} extra={card.DynamicVars.ExtraDamage.BaseValue} exhausted={card.DynamicVars["CardsExhaustedByFlorescence"].BaseValue} damage={card.DynamicVars.CalculatedDamage.Calculate(target)}");
        HistoricalHandCard<FoolishShot>(fight, second);
        await PlayHistoricalEffect(HistoricalHandCard<Florescence>(fight, second));
        var separate = PileType.Hand.GetPile(second).Cards.OfType<TheShot>().Single();
        Check(separate.DynamicVars.CalculatedDamage.Calculate(target) == 10 && copy.DynamicVars.CalculatedDamage.Calculate(target) == 26,
            $"Independent Shots should deal 10 and 26, got {separate.DynamicVars.CalculatedDamage.Calculate(target)} and {copy.DynamicVars.CalculatedDamage.Calculate(target)}");
    }

    private static async Task VerifyNativeTune(CombatState fight, Player first, Player second)
    {
        var choice = new ThrowingPlayerChoiceContext();
        var tune = await PowerCmd.Apply<TunePower>(choice, first.Creature, 2, first.Creature, null);
        CombatManager.Instance.History.CardPlayStarted(fight, HistoricalCardPlay(HistoricalHandCard<KiVerse>(fight, first)));
        await tune!.AfterSideTurnEnd(choice, CombatSide.Player, fight.PlayerCreatures);
        var free = first.Creature.GetPower<StmLegacyFreeCardPower>();
        Check(free?.Amount == 2 && free.Icon.GetWidth() > 0 && free.BigIcon.GetHeight() > 0 && free.HasSmartDescription,
            "Tune failed to create two visible Free Card charges");
        var mine = HistoricalHandCard<StrikeIronclad>(fight, first);
        var theirs = HistoricalHandCard<StrikeIronclad>(fight, second);
        await PowerCmd.Remove(tune);
        Check(free!.TryModifyEnergyCostInCombatLate(mine, 1, out decimal cost) && cost == 0 &&
            !free.TryModifyEnergyCostInCombatLate(theirs, 1, out cost) && cost == 1, "Free Card was coupled to Tune or modified a teammate's card");
        await free.BeforeCardPlayed(HistoricalCardPlay(theirs));
        await free.BeforeCardPlayed(HistoricalCardPlay(mine));
        Check(free.Amount == 1, "Free Card decremented for the wrong player");
        first.AfterCombatEnd();
        Check(!first.Creature.HasPower<StmLegacyFreeCardPower>(), "The same player's creature retained a charge after combat");
    }
}
