using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards;
using SpireTimeMachine.Engine;
using SpireTimeMachine.UI;

public partial class Acceptance
{
    private static readonly ConcurrentQueue<(string Path, int Thread)> PortraitDecodes = new();
    private static readonly List<(string Path, ulong Frame, int Thread)> PortraitUploads = new();

    private static void ObserveDecode(string resPath) =>
        PortraitDecodes.Enqueue((resPath, System.Environment.CurrentManagedThreadId));

    private static void ObserveTextureCreation(string resPath, Image? decoded)
    {
        if (decoded != null)
            PortraitUploads.Add((resPath, Godot.Engine.GetProcessFrames(), System.Environment.CurrentManagedThreadId));
    }

    private async Task WaitForAsset(Func<bool> finished, string description)
    {
        for (int frame = 0; !finished() && frame < 360; frame++) await WaitUiFrames(1);
        Check(finished(), "Timed out waiting for " + description);
    }

    private static bool PortraitQueueIdle() =>
        AccessTools.Field(typeof(CardPortraitOverlay), "_frameSource").GetValue(null) == null;

    private async Task VerifyFrameUploads()
    {
        string prefix = "user://stm-portraits-" + Guid.NewGuid().ToString("N") + "/";
        string directory = ProjectSettings.GlobalizePath(prefix);
        Directory.CreateDirectory(directory);
        var host = new Control();
        AddChild(host);
        var probe = new Harmony("stm.native.portrait-observation");
        PortraitDecodes.Clear();
        PortraitUploads.Clear();
        try
        {
            probe.Patch(AccessTools.Method(typeof(CardPortraitOverlay), "ReadAndDecodeImage"),
                postfix: new HarmonyMethod(typeof(Acceptance), nameof(ObserveDecode)));
            probe.Patch(AccessTools.Method(typeof(CardPortraitOverlay), "CreateTexture"),
                prefix: new HarmonyMethod(typeof(Acceptance), nameof(ObserveTextureCreation)));

            using var image = Image.CreateEmpty(4, 3, false, Image.Format.Rgba8);
            image.Fill(Colors.Green);
            string[] paths = Enumerable.Range(0, 4).Select(i => prefix + i + ".png").ToArray();
            foreach (string path in paths) Check(image.SavePng(path) == Error.Ok, path);
            TextureRect Mount()
            {
                var rect = new TextureRect();
                host.AddChild(rect);
                return rect;
            }

            int mainThread = System.Environment.CurrentManagedThreadId;
            var targets = paths.Select(_ => Mount()).ToArray();
            for (int i = 0; i < paths.Length; i++) CardPortraitOverlay.AssignTextureAsync(targets[i], paths[i]);
            var twin = Mount();
            var switched = Mount();
            var detached = Mount();
            CardPortraitOverlay.AssignTextureAsync(twin, paths[0]);
            CardPortraitOverlay.AssignTextureAsync(switched, paths[1]);
            CardPortraitOverlay.AssignTextureAsync(switched, paths[2]);
            CardPortraitOverlay.AssignTextureAsync(detached, paths[0]);
            host.RemoveChild(detached);
            var freed = Mount();
            int freedCalls = 0;
            CardPortraitOverlay.RequestTextureAsync(freed, paths[1], () => true, _ => freedCalls++);
            freed.Free();

            // Deliberately queue all completed decodes before the tree advances. A recursive
            // CallDeferred drain can therefore never pass the distinct-frame assertion by accident.
            Check(SpinWait.SpinUntil(() => paths.All(path => PortraitDecodes.Any(d => d.Path == path)),
                TimeSpan.FromSeconds(5)), "Four portrait workers failed to finish before the next frame");
            Check(targets.All(x => x.Texture == null), "Cold texture was synchronously assigned");
            await WaitForAsset(PortraitQueueIdle, "portrait uploads");
            var uploads = PortraitUploads.Where(u => paths.Contains(u.Path)).ToArray();
            Check(uploads.Length == 4 && uploads.Select(u => u.Frame).Distinct().Count() == 4 &&
                uploads.All(u => u.Thread == mainThread), "Expected four main-thread uploads in four distinct frames");
            Check(paths.All(path => PortraitDecodes.Count(x => x.Path == path && x.Thread != mainThread) == 1),
                "A shared path was decoded twice or decoded synchronously");
            Check(targets.All(x => x.Texture is ImageTexture) && twin.Texture == targets[0].Texture &&
                switched.Texture == targets[2].Texture && freedCalls == 0 && detached.Texture == null,
                "Wrong fan-out, stale assignment, or write after scene exit");
            host.AddChild(detached);
            Check(detached.Texture == twin.Texture, "Cached Doormaker texture was lost on re-entry");
            CardPortraitOverlay.AssignTextureAsync(switched, paths[0]);
            Check(switched.Texture == twin.Texture && PortraitQueueIdle(), "Warm texture was not assigned immediately");

            string retry = prefix + "retry.png";
            var retryTarget = Mount();
            CardPortraitOverlay.AssignTextureAsync(retryTarget, retry);
            await WaitForAsset(PortraitQueueIdle, "missing texture");
            Check(retryTarget.Texture == null && image.SavePng(retry) == Error.Ok, "Missing texture retry fixture");
            CardPortraitOverlay.AssignTextureAsync(retryTarget, retry);
            await WaitForAsset(() => retryTarget.Texture != null, "previously missing image");
            Check(PortraitDecodes.Count(d => d.Path == retry) == 2, "Failed decode was permanently cached");
            await VerifyLegacyCardStagePortrait(host, mainThread);
            await VerifyResourceSubscribers(host, prefix);
            GD.Print($"PASS native portrait uploads at frames {string.Join(", ", uploads.Select(u => u.Frame))}; shared decode, cache, scene exit, retry and resource subscriber delivery");
        }
        finally
        {
            probe.UnpatchAll(probe.Id);
            host.Free();
            foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
    }

    private async Task VerifyLegacyCardStagePortrait(Control host, int mainThread)
    {
        var timeline = PatchOrchestrator.Instance.Registry.GetTimeline("CARD.SIDESTEP")!;
        var snapshot = timeline.FindByTargetVersion("0.107.1")!;
        var preview = PreviewOverrideScope.CreatePreviewCard(timeline.EntityId, snapshot, false, false)!;
        string path = CardPortraitOverlay.ResolvePortraitResPath(preview)!;
        var cache = (Dictionary<string, Texture2D>)AccessTools.Field(typeof(CardPortraitOverlay), "TextureCache").GetValue(null)!;
        cache.Remove(path);
        var screen = (TimeMachineScreenController)RuntimeHelpers.GetUninitializedObject(typeof(TimeMachineScreenController));
        AccessTools.Method(typeof(TimeMachineScreenController), "AddLiveCardToParent")
            .Invoke(screen, [host, preview, new Vector2(240, 340), 1f, false]);
        var card = host.FindChildren("*", "Control", true, false).OfType<NCard>().Single();
        var portrait = card.GetNode<TextureRect>("%Portrait");
        Check(!cache.ContainsKey(path), "NCard._Ready/UpdateVisuals synchronously uploaded historical preview art");
        await WaitForAsset(() => cache.ContainsKey(path), "legacy NCard portrait");
        Check(portrait.Texture == cache[path] && preview.Portrait == cache[path] &&
            PortraitDecodes.Count(x => x.Path == path && x.Thread != mainThread) == 1,
            "CardStage did not mount the asynchronously decoded legacy portrait");

        cache.Remove(path);
        AccessTools.Method(typeof(TimeMachineScreenController), "RefreshNCardVisualsNowAndDeferred")
            .Invoke(screen, [card, preview, false]);
        var placeholder = portrait.Texture;
        AccessTools.Field(typeof(TimeMachineScreenController), "_stageRevision").SetValue(screen, 1);
        await WaitForAsset(PortraitQueueIdle, "obsolete NCard stage");
        Check(!cache.ContainsKey(path) && portrait.Texture == placeholder,
            "A previous card stage uploaded or mounted a stale portrait");

        var profiles = PatchOrchestrator.Instance.Profiles;
        var previous = profiles.SwapRunOverride(new Dictionary<string, string> { [timeline.EntityId] = snapshot.TargetVersion });
        try
        {
            var normal = ModelDb.Card<Sidestep>().Portrait;
            Check(cache.TryGetValue(path, out var historical) && normal == historical &&
                PortraitDecodes.Count(x => x.Path == path && x.Thread == mainThread) == 1,
                "The regular gameplay portrait getter no longer resolves a cold historical texture synchronously");

            cache.Remove(path);
            int previousDecodes = PortraitDecodes.Count(x => x.Path == path);
            int previousUploads = PortraitUploads.Count(x => x.Path == path);
            Texture2D? shared = null;
            CardPortraitOverlay.RequestTextureAsync(card, path, () => true, result => shared = result);
            normal = ModelDb.Card<Sidestep>().Portrait;
            await WaitForAsset(PortraitQueueIdle, "shared gameplay and preview decode");
            Check(normal == shared && PortraitDecodes.Count(x => x.Path == path) == previousDecodes + 1 &&
                PortraitUploads.Count(x => x.Path == path) == previousUploads + 1,
                "Concurrent gameplay and preview access duplicated decoding or texture creation");
        }
        finally { profiles.SwapRunOverride(previous); }
    }

    private async Task VerifyResourceSubscribers(Control parent, string prefix)
    {
        var host = new Node();
        parent.AddChild(host);
        var loader = new UiAsyncAssetLoader(host);
        string resourcePath = prefix + "gradient.tres";
        var gradient = new Gradient();
        Check(ResourceSaver.Save(gradient, resourcePath) == Error.Ok && !ResourceLoader.HasCached(resourcePath), "Cold gradient fixture");
        int valid = 0;
        int stale = 0;
        int failed = 0;
        bool current = true;
        loader.RequestResource<Gradient>(resourcePath, () => current, _ => stale++);
        loader.RequestResource<Gradient>(resourcePath, () => true, _ => { failed++; throw new InvalidOperationException("intentional subscriber failure"); });
        loader.RequestResource<Gradient>(resourcePath, () => true, result => { if (result != null) valid++; });
        current = false;
        Check(valid == 0, "Expected a threaded cold gradient request");
        await WaitForAsset(() => valid == 1, "threaded resource fan-out");
        Check(stale == 0 && failed == 1, "Stale or duplicate threaded delivery");
        int missing = 0;
        foreach (string path in new[] { string.Empty, prefix + "missing.tres", resourcePath })
            loader.RequestResource<Gradient>(path, () => false, _ => stale++);
        loader.RequestResource<Gradient>(string.Empty, () => true, res => { if (res == null) missing++; });
        loader.RequestResource<Gradient>(prefix + "missing.tres", () => true, res => { if (res == null) missing++; });
        loader.RequestResource<Texture2D>(resourcePath, () => true, res => { if (res == null) missing++; });
        try
        {
            loader.RequestResource<Gradient>(resourcePath, () => true, _ => { failed++; throw new InvalidOperationException("cached subscriber"); });
        }
        catch (InvalidOperationException ex) when (ex.Message == "cached subscriber") { }
        Check(stale == 0 && missing == 3 && failed == 2, "Cached, empty, wrong type, or missing resource delivered incorrectly");

        string godotCached = prefix + "godot-cached.tres";
        Check(ResourceSaver.Save(gradient, godotCached) == Error.Ok, "Godot cache fixture");
        var warm = ResourceLoader.Load<Gradient>(godotCached);
        loader.RequestResource<Gradient>(godotCached, () => false, _ => stale++);
        loader.RequestResource<Gradient>(godotCached, () => true, res => { if (res == warm) valid++; });
        Check(valid == 2 && stale == 0, "Godot cache delivery failed");

        string duringExit = prefix + "on-exit.tres";
        Check(ResourceSaver.Save(gradient, duringExit) == Error.Ok, "Scene exit fixture");
        loader.RequestResource<Gradient>(duringExit, () => true, _ => stale++);
        parent.RemoveChild(host);
        parent.AddChild(host);
        loader.RequestResource<Gradient>(duringExit, () => true, res => { if (res != null) valid++; });
        await WaitForAsset(() => valid == 3, "new host generation");
        Check(stale == 0, "Previous scene received a result after exit and re-entry");
    }
}
