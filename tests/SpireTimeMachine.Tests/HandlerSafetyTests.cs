using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using SpireTimeMachine.Engine.Handlers;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestHandlerSafety(string patchesDir)
    {
        var harmony = new Harmony("SpireTimeMachine.Tests.HistoricalHandlerSafety");
        bool crusherEnabled = false, rocketEnabled = false, bowlerEnabled = true;
        try
        {
            foreach (var (handler, active) in new (IBalanceRollbackHandler, Func<bool>)[]
            {
                (new CrusherV0991Handler(), () => crusherEnabled), (new RocketV0991Handler(), () => rocketEnabled),
                (new BowlerHatV0991Handler(), () => bowlerEnabled), (new NightmareV01032Handler(), () => true)
            })
            {
                Assert(handler.CheckCompatibility(out string? reason), reason ?? handler.HandlerId);
                handler.Install(harmony, active);
            }
            var crab = new CrabRagePower();
            foreach (bool crusher in new[] { false, true })
            foreach (bool rocket in new[] { false, true })
            {
                crusherEnabled = crusher;
                rocketEnabled = rocket;
                int Strength(MonsterModel monster)
                {
                    var creature = (Creature)RuntimeHelpers.GetUninitializedObject(typeof(Creature));
                    AccessTools.Field(typeof(Creature), "<Monster>k__BackingField")!.SetValue(creature, monster);
                    var power = crab.ToMutable();
                    AccessTools.PropertySetter(typeof(PowerModel), nameof(PowerModel.Owner))!.Invoke(power, [creature]);
                    return power.DynamicVars.Strength.IntValue;
                }
                Assert(Strength(new Crusher()) == (crusher ? 5 : 6) && Strength(new Rocket()) == (rocket ? 5 : 6),
                    $"CrabRage owner isolation failed with Crusher={crusher}, Rocket={rocket}");
                Assert(crab.DynamicVars.Strength.IntValue == 6 && crab.ToMutable().DynamicVars.Strength.IntValue == 6,
                    "Canonical or ownerless CrabRage changed.");
            }

            var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            var hat = new BowlerHat();
            AccessTools.PropertySetter(typeof(AbstractModel), nameof(AbstractModel.IsMutable))!.Invoke(hat, [true]);
            hat.Owner = player;
            Assert(hat.ModifyGoldGained(player, 10m) == 10m, "Old Bowler Hat must preserve the first gold event.");
            bowlerEnabled = false;
            Assert(hat.ModifyGoldGained(player, 10m) == 12.5m, "Latest Bowler Hat must preserve its multiplier.");

            var power = (NightmarePower)new NightmarePower().ToMutable();
            var wrongData = new object();
            var data = AccessTools.Field(typeof(PowerModel), "_internalData")!;
            data.SetValue(power, wrongData);
            try
            {
                power.SetSelectedCard(new StrikeIronclad());
                throw new Exception("Invalid Nightmare selection data was accepted.");
            }
            catch (InvalidOperationException e) when (e.Message.Contains("NightmarePower selection data")) { }
            Assert(ReferenceEquals(data.GetValue(power), wrongData), "Invalid Nightmare storage was modified.");
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }
}
