using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Models;
using SpireTimeMachine.Engine;

public partial class Acceptance
{
    private static async Task VerifyHistoricalPowerDescriptions(CombatState fight, Player player, string language)
    {
        var previousId = LocalContext.NetId;
        LocalContext.NetId = player.NetId;
        try
        {
            CombatManager.Instance.SetUpCombat(fight);
            var turn = AccessTools.Field(typeof(CombatManager), "_turnState").GetValue(CombatManager.Instance)!;
            AccessTools.Property(turn.GetType(), "IsInProgress").SetValue(turn, true);
            foreach (var (entry, version, generic, amount) in new (string, string, int, int)[] {
                ("HONING", "0.113.0", 50, 50), ("KI_VERSE", "0.113.0", 1, 1),
                ("VIOLENT_CHORD", "0.113.0", 9, 9), ("SONG_PATH", "0.113.0", 5, 5),
                ("ARCHERY", "0.113.0", 4, 4), ("EXPLOSIVE_ARROWS", "0.113.0", 6, 6),
                ("PHANTOM_BLADES", "0.111.1", 9, 9),
                // Both archives use a fixed 1 in the generic text; the original unupgraded card actually applies 2.
                ("SPEEDSTER", "0.111.1", 1, 2), ("SPEEDSTER", "0.99.1", 1, 2),
                ("DEMON_FORM", "0.107.1", 2, 2), ("TRACKING", "0.107.1", 100, 100),
                ("JUGGERNAUT", "0.103.2", 5, 5)
            })
            {
                string cardId = "CARD." + entry;
                SelectHistoricalRule(cardId, version);
                var card = fight.CreateCard(ModelDb.GetById<CardModel>(ModelId.Deserialize(cardId)), player);
                var canonical = ModelDb.GetById<PowerModel>(ModelId.Deserialize("POWER." + entry + "_POWER"));
                var preview = canonical.DumbHoverTip;
                await PlayHistoricalEffect(card);
                var applied = player.Creature.Powers.Single(p => p.Id == canonical.Id);
                var combat = applied.HoverTips.OfType<HoverTip>().First();
                Check(!preview.IsSmart && combat.IsSmart && applied.Amount == amount, $"{language}/{cardId}@{version}: incorrect instance or stack count");
                foreach (var (description, expected) in new[] { (preview.Description, generic), (combat.Description, amount) })
                {
                    if (entry == "KI_VERSE")
                    {
                        foreach (string melody in language == "eng" ? new[] { "“Wah”", "“Cho”", "“Ki”" } : new[] { "“哇”", "“啾”", "“叽”" })
                            Check(description.Contains(melody), $"{language}/{cardId}@{version}: {description}");
                    }
                    else
                    {
                        string value = entry is "HONING" or "TRACKING" ? $"{expected}%" : expected.ToString();
                        Check(description.Contains($"[blue]{value}[/blue]") && !description.Contains('{') && !description.Contains('}'),
                            $"{language}/{cardId}@{version} requires {value}: {description}");
                        if (entry == "HONING")
                            Check(!description.Contains("double", System.StringComparison.OrdinalIgnoreCase) && !description.Contains("双倍"),
                                $"{language}/{cardId}@{version}: {description}");
                    }
                }
                await PowerCmd.Remove(applied);
            }
            GD.Print($"PASS historical power descriptions {language}: 12 snapshots, generic preview and card-applied combat tips");
        }
        finally
        {
            PatchOrchestrator.Instance.Profiles.ExitRunOverride();
            LocalContext.NetId = previousId;
        }
    }
}
