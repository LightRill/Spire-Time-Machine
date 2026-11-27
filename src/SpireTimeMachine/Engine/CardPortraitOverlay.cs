using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine;

/// <summary>
/// Runtime visual asset overlay for renamed/removed historical cards (e.g. Scare v0.107.1 and Rapid Shot v0.113.1).
/// Intercepts <see cref="CardModel.Portrait"/> and <see cref="CardModel.BigPortrait"/> while respecting
/// <see cref="PreviewOverrideScope"/> so Left (Active) and Right (Preview) cards render distinct authentic
/// artwork side-by-side without mutating base game resources.
/// </summary>
public sealed class CardPortraitOverlay
{
    private static ProfileManager? _profiles;
    private static readonly Dictionary<string, Texture2D> TextureCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, PortraitRequest> Pending = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<TextureRect, TextureBinding> Bindings = new();
    private static SceneTree? _frameSource;

    private sealed class PortraitRequest(string path)
    {
        public Task<Image?> Decode { get; } = Task.Run(() => ReadAndDecodeImage(path));
        public Dictionary<Node, PortraitDelivery> Targets { get; } = new();
    }

    private sealed record PortraitDelivery(Func<bool> IsCurrent, Action<Texture2D> Assign);

    // The two cached Doormaker panels can leave and re-enter the tree while decoding.
    private sealed class TextureBinding
    {
        private readonly TextureRect _target;
        public string Path { get; set; } = string.Empty;

        public TextureBinding(TextureRect target)
        {
            _target = target;
            target.TreeEntered += Request;
        }

        public void Request()
        {
            string path = Path;
            RequestTextureAsync(_target, path, () => Path == path, texture => _target.Texture = texture);
        }
    }

    public void Install(Harmony harmony, ProfileManager profiles, CompatibilityGuard guard)
    {
        _profiles = profiles;

        guard.TryInstall(harmony, "Engine.Card.PortraitOverlay", scoped =>
        {
            MethodInfo portraitGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Portrait))
                ?? throw new MissingMethodException(nameof(CardModel), "get_Portrait");
            scoped.Patch(portraitGetter, prefix: new HarmonyMethod(typeof(CardPortraitOverlay), nameof(BeforeGetCardPortrait)));

            MethodInfo bigPortraitGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.BigPortrait))
                ?? throw new MissingMethodException(nameof(CardModel), "get_BigPortrait");
            scoped.Patch(bigPortraitGetter, prefix: new HarmonyMethod(typeof(CardPortraitOverlay), nameof(BeforeGetCardPortrait)));
        }, msg => SafeLogError(msg));
    }

    /// <summary>
    /// Resolves the custom portrait resource path for <paramref name="card"/> under the current
    /// preview binding or active profile. Pure logic — safe to invoke in standalone unit tests without Godot.
    /// </summary>
    public static string? ResolvePortraitResPath(CardModel card)
    {
        if (PreviewOverrideScope.TryGetCardOverride(card, out CardOverride? previewOverride))
        {
            return string.IsNullOrWhiteSpace(previewOverride?.PortraitResPath)
                ? null
                : previewOverride.PortraitResPath;
        }

        if (_profiles == null || card.Id == null)
        {
            return null;
        }

        string? activePath = _profiles.GetActiveSnapshot(card.Id.ToString())?.Entry.RollbackTo.Card?.PortraitResPath;
        return string.IsNullOrWhiteSpace(activePath) ? null : activePath;
    }

    private static bool BeforeGetCardPortrait(CardModel __instance, ref Texture2D __result)
    {
        string? resPath = ResolvePortraitResPath(__instance);
        if (string.IsNullOrEmpty(resPath))
        {
            return true;
        }

        // NCard.UpdateVisuals asks for Portrait before the comparison stage can assign the big art.
        // Its isolated preview clone can show vanilla art until the next async upload.
        Texture2D? tex = PreviewOverrideScope.HasPreviewBinding(__instance)
            ? TextureCache.GetValueOrDefault(resPath)
            : TryLoadTexture(resPath);
        if (tex != null)
        {
            __result = tex;
            return false;
        }

        return true;
    }

    internal static Texture2D? TryLoadTexture(string resPath)
    {
        if (TextureCache.TryGetValue(resPath, out var cached)) return cached;
        // A normal in-game getter is synchronous. Reuse an in-flight preview decode, if present.
        if (Pending.TryGetValue(resPath, out var request))
            return CreateTexture(resPath, request.Decode.GetAwaiter().GetResult());

        using Image? decoded = ReadAndDecodeImage(resPath);
        return CreateTexture(resPath, decoded);
    }

    private static Image? ReadAndDecodeImage(string resPath)
    {
        Image? image = null;
        try
        {
            if (!Godot.FileAccess.FileExists(resPath)) return null;
            byte[] bytes = Godot.FileAccess.GetFileAsBytes(resPath);
            if (bytes.Length == 0) return null;
            image = new Image();
            Error result = System.IO.Path.GetExtension(resPath).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => image.LoadJpgFromBuffer(bytes),
                ".webp" => image.LoadWebpFromBuffer(bytes),
                _ => image.LoadPngFromBuffer(bytes)
            };
            if (result == Error.Ok) return image;
            SafeLogWarn($"[{ModEntry.ModId}] Failed decoding '{resPath}': {result}");
        }
        catch (Exception ex)
        {
            SafeLogWarn($"[{ModEntry.ModId}] Failed reading '{resPath}': {ex.Message}");
        }
        image?.Dispose();
        return null;
    }

    private static Texture2D? CreateTexture(string resPath, Image? decoded)
    {
        try
        {
            Texture2D? texture = decoded != null
                ? ImageTexture.CreateFromImage(decoded)
                : ResourceLoader.Exists(resPath) ? ResourceLoader.Load<Texture2D>(resPath) : null;
            if (texture != null) TextureCache.Add(resPath, texture);
            return texture;
        }
        catch (Exception ex)
        {
            SafeLogWarn($"[{ModEntry.ModId}] Failed loading texture '{resPath}': {ex.Message}");
            return null;
        }
    }

    internal static void AssignTextureAsync(TextureRect target, string resPath)
    {
        if (!GodotObject.IsInstanceValid(target)) return;
        var binding = Bindings.GetValue(target, rect => new TextureBinding(rect));
        binding.Path = resPath;
        if (target.IsInsideTree()) binding.Request();
    }

    internal static void RequestTextureAsync(Node target, string resPath, Func<bool> isCurrent, Action<Texture2D> assign)
    {
        if (string.IsNullOrWhiteSpace(resPath) || !IsLiveTarget(target) || !isCurrent()) return;
        if (TextureCache.TryGetValue(resPath, out var cached))
        {
            assign(cached);
            return;
        }

        if (!Pending.TryGetValue(resPath, out var request))
        {
            request = new PortraitRequest(resPath);
            Pending.Add(resPath, request);
        }
        request.Targets[target] = new PortraitDelivery(isCurrent, assign);
        if (_frameSource == null)
        {
            _frameSource = target.GetTree();
            _frameSource.ProcessFrame += DrainOneGpuUpload;
        }
    }

    private static bool IsLiveTarget(Node target)
    {
        if (!GodotObject.IsInstanceValid(target) || !target.IsInsideTree()) return false;
        for (Node? ancestor = target; ancestor != null; ancestor = ancestor.GetParent())
            if (ancestor.IsQueuedForDeletion()) return false;
        return true;
    }

    private static void DrainOneGpuUpload()
    {
        // One signal invocation per actual process frame. Workers never call RenderingServer.
        foreach (var (resPath, request) in Pending)
        {
            if (!request.Decode.IsCompleted) continue;
            Pending.Remove(resPath);
            using Image? decoded = request.Decode.GetAwaiter().GetResult();
            TextureCache.TryGetValue(resPath, out var texture);
            bool triedUpload = texture != null;
            foreach (var (target, delivery) in request.Targets)
            {
                try
                {
                    if (!IsLiveTarget(target) || !delivery.IsCurrent()) continue;
                    if (!triedUpload)
                    {
                        triedUpload = true;
                        texture = CreateTexture(resPath, decoded);
                    }
                    if (texture != null) delivery.Assign(texture);
                }
                catch (Exception ex)
                {
                    SafeLogWarn($"[{ModEntry.ModId}] Failed assigning '{resPath}': {ex.Message}");
                }
            }
            break;
        }

        if (Pending.Count == 0 && _frameSource != null)
        {
            _frameSource.ProcessFrame -= DrainOneGpuUpload;
            _frameSource = null;
        }
    }

    private static void SafeLogWarn(string msg)
    {
        if (ModEntry.IsLiveGodotRuntime)
        {
            try { Log.Warn(msg); } catch { }
        }
    }

    private static void SafeLogError(string msg)
    {
        if (ModEntry.IsLiveGodotRuntime)
        {
            try { Log.Error(msg); } catch { }
        }
    }
}
