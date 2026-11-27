using System;
using System.Collections.Generic;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine.Legacy;

/// <summary>
/// Runtime visual asset overlay for M5 legacy/renamed cards (e.g. Scare v0.107.1 and Rapid Shot v0.113.1).
/// Intercepts <see cref="CardModel.Portrait"/> and <see cref="CardModel.BigPortrait"/> while respecting
/// <see cref="PreviewOverrideScope"/> so Left (Active) and Right (Preview) cards render distinct authentic
/// artwork side-by-side without mutating base game resources.
/// </summary>
public sealed class LegacyAssetOverlay
{
    private static ProfileManager? _profiles;
    private static readonly Dictionary<string, Texture2D?> TextureCache = new(StringComparer.OrdinalIgnoreCase);

    public void Install(Harmony harmony, ProfileManager profiles, CompatibilityGuard guard)
    {
        _profiles = profiles;

        guard.TryExecute("Engine.Legacy.CardPortrait", () =>
        {
            MethodInfo portraitGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Portrait))
                ?? throw new MissingMethodException(nameof(CardModel), "get_Portrait");
            harmony.Patch(portraitGetter, prefix: new HarmonyMethod(typeof(LegacyAssetOverlay), nameof(BeforeGetCardPortrait)));

            MethodInfo bigPortraitGetter = AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.BigPortrait))
                ?? throw new MissingMethodException(nameof(CardModel), "get_BigPortrait");
            harmony.Patch(bigPortraitGetter, prefix: new HarmonyMethod(typeof(LegacyAssetOverlay), nameof(BeforeGetCardPortrait)));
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

    private static Texture2D? TryLoadTexture(string resPath)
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
                        SafeLogWarn($"[{ModEntry.ModId}] Image decode failed for legacy portrait '{resPath}' (err={err}).");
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
            SafeLogWarn($"[{ModEntry.ModId}] Failed loading legacy portrait '{resPath}': {ex.Message}");
        }

        TextureCache[resPath] = loaded;
        return loaded;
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
