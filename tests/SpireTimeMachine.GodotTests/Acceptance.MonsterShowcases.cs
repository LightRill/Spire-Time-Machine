using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Vfx.Backgrounds;
using MegaCrit.Sts2.Core.TestSupport;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;
using SpireTimeMachine.UI;

public partial class Acceptance
{
    private async Task VerifyMonsterShowcaseScenesAndKaiserCrab(TimeMachineScreenController screen, SubViewport viewport, string lang)
    {
        void Show(string entity, string version = "latest")
        {
            SetScreenField(screen, "_selectedEntityId", entity);
            SetScreenField(screen, "_previewVersionToken", version);
            ScreenCall(screen, "RebuildPreviewStage");
        }
        Control? Panel() => ScreenField<Control?>(screen, "_cachedMonsterShowcasePanel");
        static bool Loading(Control panel) => panel.FindChildren("*", "Label", true, false).OfType<Label>()
            .Any(label => label.Text is "Loading visual..." or "加载模型中...");
        bool spine = ClassDB.ClassExists("SpineSkeletonDataResource");
        bool priorMode = TestMode.IsOn;
        Vector2I priorSize = viewport.Size, priorOverride = viewport.Size2DOverride;
        try
        {
            if (spine) TestMode.IsOn = false;
            if (spine && lang == "eng")
            {
                const string entity = "MONSTER.AEONGLASS", path = "res://scenes/creature_visuals/aeonglass.tscn";
                Check(!PreloadManager.Cache.ContainsKey(path) && !ResourceLoader.HasCached(path), "Aeonglass cold-load fixture was already warm");
                Show(entity);
                var original = Panel();
                Check(original != null && Loading(original), "Cold Aeonglass did not start an asynchronous scene request");
                Show(entity, "0.99.1");
                Check(!original!.IsInsideTree(), "Legacy Door did not detach the current Aeonglass panel");
                await WaitForAsset(() => PreloadManager.Cache.ContainsKey(path), "Aeonglass scene while its panel is detached");
                Show(entity);
                await WaitUiFrames();
                Check(Panel() == original && !Loading(original) && original.FindChildren("*", "Control", true, false).OfType<NCreature>().Single().IsNodeReady(),
                    "Reattached Aeonglass must reuse the original panel and finish mounting its live creature");
                GD.Print("PASS native Aeonglass cold scene completed during detached legacy Door preview");
            }

            int opened = 0, creatures = 0, backgrounds = 0;
            foreach (var tl in PatchOrchestrator.Instance.Registry.AllTimelines.Where(t => t.EntityKind == EntityKind.Monster))
            {
                var monster = ModelDb.GetByIdOrNull<MonsterModel>(ModelId.Deserialize(tl.EntityId));
                string? path = TimeMachineScreenController.ResolveMonsterShowcaseScenePath(monster!, tl.ClassName);
                Check(!string.IsNullOrWhiteSpace(path) && ResourceLoader.Exists(path), $"Missing {tl.EntityId} showcase scene {path}");
                Show(tl.EntityId);
                opened++;
                var panel = Panel();
                if (!spine)
                {
                    Check(panel == null && ScreenField<Control>(screen, "_stageBody").IsVisibleInTree(), $"{tl.EntityId} did not degrade to its dossier without Spine");
                    continue;
                }
                Check(panel != null, $"{tl.EntityId} has no live showcase panel");
                await WaitForAsset(() => !Loading(panel!), tl.EntityId + " visual");
                await WaitUiFrames(2);
                if (tl.EntityId is "MONSTER.ROCKET" or "MONSTER.CRUSHER")
                {
                    Check(path == "res://scenes/creature_visuals/kaiser_crab_boss_setup.tscn", $"{tl.EntityId} routed to {path}");
                    CheckKaiserClaw(panel!, tl.EntityId);
                    backgrounds++;
                }
                else
                {
                    var creature = panel!.FindChildren("*", "Control", true, false).OfType<NCreature>().Single();
                    Check(creature.IsNodeReady() && creature.IsVisibleInTree() && creature.Entity?.ModelId.ToString() == tl.EntityId,
                        $"Expected a live visible {tl.EntityId} creature");
                    creatures++;
                }
            }
            Check(opened == 38 && (!spine || (creatures == 36 && backgrounds == 2)), $"Showcases opened {opened}, creatures {creatures}, crab backgrounds {backgrounds}");
            if (spine)
            {
                foreach (var size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080), new Vector2I(2560, 1440), new Vector2I(3440, 1440) })
                {
                    viewport.Size = size;
                    viewport.Size2DOverride = new Vector2I((int)Math.Round(1080d * size.X / size.Y), 1080);
                    foreach (string id in new[] { "MONSTER.ROCKET", "MONSTER.CRUSHER" })
                    {
                        Show(id, "0.99.1");
                        await WaitUiFrames();
                        CheckKaiserClaw(Panel()!, id);
                        Check(viewport.GetVisibleRect().Encloses(Panel()!.GetGlobalRect()), $"{id} panel was clipped at {size}");
                    }
                }
            }
            GD.Print($"PASS native {lang} opened {opened} latest monster stages, Spine={spine}, {creatures} live creatures, {backgrounds} crab backgrounds");
        }
        finally
        {
            TestMode.IsOn = priorMode;
            viewport.Size = priorSize;
            viewport.Size2DOverride = priorOverride;
        }
    }

    private static void CheckKaiserClaw(Control panel, string entity)
    {
        var crab = panel.FindChildren("*", "Node2D", true, false).OfType<NKaiserCrabBossBackground>().Single();
        string arm = entity == "MONSTER.ROCKET" ? "%ArmBoneR" : "%ArmBoneL";
        string? track = new MegaSprite(crab.Visuals).TryGetAnimationState()?.GetCurrentAnimationName(0);
        Check(crab.IsNodeReady() && crab.IsVisibleInTree() && track == "body/idle_loop" &&
            panel.GetGlobalRect().HasPoint(crab.GetNode<Node2D>(arm).GlobalPosition), $"{entity}: visible claw {arm} and body/idle_loop expected, got {track}");
    }
}
