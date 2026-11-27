using System;
using System.Collections.Generic;
using System.Reflection;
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
    private static readonly Dictionary<string, Texture2D?> TextureCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<(string ResPath, Image? Decoded, TextureRect Target)> PendingGpuUploads = new();
    private static bool _gpuUploadDrainScheduled;

    public void Install(Harmony harmony, ProfileManager profiles, CompatibilityGuard guard)
    {
        _profiles = profiles;

        guard.TryExecute("Engine.Card.PortraitOverlay", () =>
        {
            MethodInfo portraitGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Portrait))
                ?? throw new MissingMethodException(nameof(CardModel), "get_Portrait");
            harmony.Patch(portraitGetter, prefix: new HarmonyMethod(typeof(CardPortraitOverlay), nameof(BeforeGetCardPortrait)));

            MethodInfo bigPortraitGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.BigPortrait))
                ?? throw new MissingMethodException(nameof(CardModel), "get_BigPortrait");
            harmony.Patch(bigPortraitGetter, prefix: new HarmonyMethod(typeof(CardPortraitOverlay), nameof(BeforeGetCardPortrait)));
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

        Texture2D? tex = TryLoadTexture(resPath);
        if (tex != null)
        {
            __result = tex;
            return false;
        }

        return true;
    }

    internal static Texture2D? TryLoadTexture(string resPath)
    {
        if (TextureCache.TryGetValue(resPath, out Texture2D? cached))
        {
            return cached;
        }

        Texture2D? loaded = null;
        try
        {
            if (Godot.FileAccess.FileExists(resPath))
            {
                byte[] bytes = Godot.FileAccess.GetFileAsBytes(resPath);
                if (bytes != null && bytes.Length > 0)
                {
                    var img = new Image();
                    Error err = resPath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                                resPath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                        ? img.LoadJpgFromBuffer(bytes)
                        : resPath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
                            ? img.LoadWebpFromBuffer(bytes)
                            : img.LoadPngFromBuffer(bytes);

                    if (err == Error.Ok)
                    {
                        loaded = ImageTexture.CreateFromImage(img);
                    }
                    else
                    {
                        SafeLogWarn($"[{ModEntry.ModId}] Image decode failed for portrait '{resPath}' (err={err}).");
                    }
                }
            }

            if (loaded == null && ResourceLoader.Exists(resPath))
            {
                loaded = ResourceLoader.Load<Texture2D>(resPath, null, ResourceLoader.CacheMode.Reuse);
            }
        }
        catch (Exception ex)
        {
            SafeLogWarn($"[{ModEntry.ModId}] Failed loading portrait '{resPath}': {ex.Message}");
        }

        TextureCache[resPath] = loaded;
        return loaded;
    }

    /// <summary>
    /// Assigns a cached texture immediately on the main thread, or decodes the PNG/JPG/WebP bytes
    /// on a background worker thread and uploads <see cref="ImageTexture"/> on a deferred main-thread
    /// tick so large legacy showcase artwork never stalls Godot's main loop or FMOD BGM playback.
    /// </summary>
    internal static void AssignTextureAsync(TextureRect target, string resPath)
    {
        if (string.IsNullOrEmpty(resPath) || !GodotObject.IsInstanceValid(target))
        {
            return;
        }

        if (TextureCache.TryGetValue(resPath, out Texture2D? cached))
        {
            target.Texture = cached;
            return;
        }

        byte[]? bytes = null;
        try
        {
            if (Godot.FileAccess.FileExists(resPath))
            {
                bytes = Godot.FileAccess.GetFileAsBytes(resPath);
            }
        }
        catch (Exception ex)
        {
            SafeLogWarn($"[{ModEntry.ModId}] Failed reading image bytes for '{resPath}': {ex.Message}");
        }

        if (bytes == null || bytes.Length == 0)
        {
            Texture2D? fallback = TryLoadTexture(resPath);
            if (GodotObject.IsInstanceValid(target))
            {
                target.Texture = fallback;
            }
            return;
        }

        bool isJpg = resPath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                     resPath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);
        bool isWebp = resPath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);

        _ = Task.Run(() =>
        {
            Image? decoded = null;
            try
            {
                var img = new Image();
                Error err = isJpg
                    ? img.LoadJpgFromBuffer(bytes)
                    : isWebp
                        ? img.LoadWebpFromBuffer(bytes)
                        : img.LoadPngFromBuffer(bytes);
                if (err == Error.Ok)
                {
                    decoded = img;
                }
            }
            catch
            {
                decoded = null;
            }

            Callable.From(() =>
            {
                PendingGpuUploads.Enqueue((resPath, decoded, target));
                ScheduleNextGpuUpload();
            }).CallDeferred();
        });
    }

    private static void ScheduleNextGpuUpload()
    {
        if (_gpuUploadDrainScheduled)
        {
            return;
        }
        _gpuUploadDrainScheduled = true;
        Callable.From(DrainOneGpuUpload).CallDeferred();
    }

    private static void DrainOneGpuUpload()
    {
        _gpuUploadDrainScheduled = false;
        if (PendingGpuUploads.Count == 0)
        {
            return;
        }

        // Upload at most ONE decoded Image to GPU per frame so multi-panel Doormaker showcases
        // never trigger a multi-megabyte synchronous D3D12/Vulkan texture upload spike in one frame.
        (string resPath, Image? decoded, TextureRect target) = PendingGpuUploads.Dequeue();
        Texture2D? tex;
        if (TextureCache.TryGetValue(resPath, out Texture2D? existing) && existing != null)
        {
            tex = existing;
        }
        else if (decoded != null)
        {
            tex = ImageTexture.CreateFromImage(decoded);
            TextureCache[resPath] = tex;
        }
        else
        {
            tex = TryLoadTexture(resPath);
        }

        if (GodotObject.IsInstanceValid(target))
        {
            target.Texture = tex;
        }

        if (PendingGpuUploads.Count > 0)
        {
            ScheduleNextGpuUpload();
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
