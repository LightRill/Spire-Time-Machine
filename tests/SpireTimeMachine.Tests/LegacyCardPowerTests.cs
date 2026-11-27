using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models.Cards;
using SpireTimeMachine.Core;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.Handlers;
using SpireTimeMachine.Engine.LegacyModels;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestGrappleTuneShotContracts()
    {
        var harmony = new Harmony("yu.SpireTimeMachine.Tests.LegacyCardPowers");
        try
        {
            new NotYetGrappleV0991Handler().Install(harmony, () => true);
            new TuneV01130Handler().Install(harmony, () => true);
            new FlorescenceV01130Handler().Install(harmony, () => true);
            var grapple = new StmLegacyGrapplePower();
            var free = new StmLegacyFreeCardPower();
            Assert(grapple.Type == PowerType.Debuff && grapple.StackType == PowerStackType.Counter &&
                grapple.InstanceType == PowerInstanceType.Instanced, "The historical Grapple creates a counter debuff per application");
            Assert(free.Type == PowerType.Buff && free.StackType == PowerStackType.Counter, "Free Card is an independently removable buff");
            foreach (string language in new[] { "zhs", "eng" })
            {
                foreach (var power in new[] { grapple.Id, free.Id })
                    foreach (string field in new[] { "title", "description", "smartDescription" })
                        Assert(!string.IsNullOrWhiteSpace(LocOverlayPatcher.ResolveCustomOrDynamic("powers", power.Entry + "." + field, language)),
                            $"{power} is missing {language} {field}");
                Assert(!string.IsNullOrWhiteSpace(LocOverlayPatcher.ResolveCustomOrDynamic("powers", grapple.Id.Entry + ".remoteDescription", language)),
                    "Missing the named applier in a teammate's Grapple tooltip");
            }
            var shot = new TheShot();
            var counter = shot.DynamicVars[FlorescenceV01130Handler.ExhaustedCountVar];
            counter.BaseValue = 3;
            var clonedVars = shot.DynamicVars.Clone(shot);
            clonedVars[FlorescenceV01130Handler.ExhaustedCountVar].BaseValue++;
            Assert(counter.BaseValue == 3 && clonedVars[FlorescenceV01130Handler.ExhaustedCountVar].BaseValue == 4,
                "Shot counter storage should be copied by value with its native variables");
        }
        finally
        {
            CompatibilityGuard.UninstallOwnerTree(harmony);
        }
    }
}
