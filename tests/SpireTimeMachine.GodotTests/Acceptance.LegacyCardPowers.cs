using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.LegacyModels;

public partial class Acceptance
{
    private static async Task VerifyLegacyCardPowers(CombatState fight, Player player, Creature target)
    {
        var profiles = PatchOrchestrator.Instance.Profiles;
        var owner = player.Creature;
        var choice = new ThrowingPlayerChoiceContext();
        profiles.EnterRunOverride(new Dictionary<string, string> {
            ["CARD.BLADE_OF_INK"] = "0.99.1", ["CARD.DRUM_OF_BATTLE"] = "0.103.2", ["CARD.OUTBREAK"] = "0.107.1"
        });
        var language = LocManager.Instance.Language;
        var tree = (SceneTree)Godot.Engine.GetMainLoop();
        var hud = new NPowerContainer { Size = new Vector2(480, 80) };

        Task Play<T>(Creature? victim = null) where T : CardModel =>
            HistoricalHandCard<T>(fight, player).OnPlayWrapper(choice, victim, isAutoPlay: true, resources: default, skipCardPileVisuals: true);

        try
        {
            tree.Root.AddChild(hud);
            hud.SetCreature(owner);
            var second = fight.CreateCreature(ModelDb.Monster<DampCultist>().ToMutable(), CombatSide.Enemy, null);
            fight.AddCreature(second);
            foreach (var enemy in new[] { target, second })
            {
                enemy.SetMaxHpInternal(999);
                enemy.SetCurrentHpInternal(999);
            }
            await Play<BladeOfInk>();
            var blade = owner.Powers.OfType<StmLegacyBladeOfInkPower>().Single();
            int originalStrength = owner.GetPowerAmount<StrengthPower>();
            await Play<StrikeIronclad>(target);
            Check(owner.GetPowerAmount<StrengthPower>() == originalStrength + 2, "Blade of Ink did not trigger from the attack");

            var draw = PileType.Draw.GetPile(player);
            for (int i = 0; i < 3; i++) draw.AddInternal(fight.CreateCard<DefendIronclad>(player), i, silent: true);
            await Play<DrumOfBattle>();
            var drum = owner.Powers.OfType<StmLegacyDrumOfBattlePower>().Single();
            var top = draw.Cards.First();
            await Hook.BeforeHandDraw(fight, player, choice);
            Check(top.Pile?.Type == PileType.Exhaust, "Drum of Battle did not exhaust the top card before drawing");

            await Play<Outbreak>();
            var outbreak = owner.Powers.OfType<StmLegacyOutbreakPower>().Single();
            Check(outbreak.Amount == 11 && outbreak.DisplayAmount == 0, "Outbreak initial HUD count or damage is wrong");
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            var indicator = hud.GetChildren().OfType<NPower>().Single(node => node.Model == outbreak);
            var label = indicator.GetNode<Label>("%AmountLabel");
            Check(label.Text == "0", "Initial Outbreak count missing from the combat HUD");
            var notifications = new List<int>();
            outbreak.DisplayAmountChanged += () => notifications.Add(outbreak.DisplayAmount);
            await PowerCmd.Apply<PoisonPower>(choice, target, 1, owner, null);
            Check(outbreak.DisplayAmount == 1 && label.Text == "1", "Outbreak missed its first poison");
            await Play<Outbreak>();
            Check(ReferenceEquals(owner.Powers.OfType<StmLegacyOutbreakPower>().Single(), outbreak) &&
                outbreak.Amount == 22 && outbreak.DisplayAmount == 1, "Outbreak stacking reset progress or created a duplicate");
            await PowerCmd.Apply<PoisonPower>(choice, target, 1, owner, null);
            Check(outbreak.DisplayAmount == 2 && label.Text == "2", "Outbreak missed its second poison");
            var hp = (target.CurrentHp, second.CurrentHp);
            await PowerCmd.Apply<PoisonPower>(choice, target, 1, owner, null);
            Check(outbreak.DisplayAmount == 0 && label.Text == "0" && target.CurrentHp == hp.Item1 - 22 && second.CurrentHp == hp.Item2 - 22,
                "Outbreak third poison failed to deal the stacked damage to both enemies and reset its HUD count");
            Check(notifications.Contains(1) && notifications.Contains(2) && notifications.Last() == 0,
                "The Outbreak HUD did not receive display updates for its poison cycle");

            foreach (string lang in new[] { "eng", "zhs" })
            {
                LocManager.Instance.SetLanguage(lang);
                foreach (var (power, file) in new (PowerModel, string)[] {
                    (blade, "blade_of_ink_power"), (drum, "drum_of_battle_power"), (outbreak, "outbreak_power") })
                {
                    string path = $"res://SpireTimeMachine/assets/legacy/powers/{file}.png";
                    using var expected = new Image();
                    Check(expected.LoadPngFromBuffer(FileAccess.GetFileAsBytes(path)) == Error.Ok, $"Unreadable official icon {path}");
                    Check(ResourceLoader.Exists(power.PackedIconPath), $"Missing packed HUD fallback for {file}");
                    var widget = hud.GetChildren().OfType<NPower>().Single(node => node.Model == power);
                    Check(widget.GetNode<TextureRect>("%Icon").Texture == power.Icon, $"Combat HUD did not render {file}");
                    foreach (var icon in new[] { power.Icon, power.BigIcon })
                    {
                        using var actual = icon.GetImage();
                        Check(actual.GetData().SequenceEqual(expected.GetData()), $"Wrong historical texture for {file}");
                    }
                    var tip = power.HoverTips.OfType<HoverTip>().First();
                    Check(power.Title.Exists() && power.HasSmartDescription && !string.IsNullOrWhiteSpace(tip.Description) &&
                        !tip.Description.Contains('{') && !tip.Description.Contains('}'), $"{lang}/{file}: {tip.Description}");
                }
            }
            await Hook.AfterSideTurnEnd(fight, CombatSide.Player, [owner]);
            Check(!owner.HasPower<StmLegacyBladeOfInkPower>() && owner.GetPowerAmount<StrengthPower>() == originalStrength,
                "Blade of Ink left temporary Strength or its buff after the owner's turn");
            GD.Print("PASS native three historical card powers: combat HUD icons, bilingual hover tips, Exhaust/Strength and stacked Outbreak 0/1/2/0");
        }
        finally
        {
            hud.Free();
            LocManager.Instance.SetLanguage(language);
            profiles.ExitRunOverride();
        }
    }
}
