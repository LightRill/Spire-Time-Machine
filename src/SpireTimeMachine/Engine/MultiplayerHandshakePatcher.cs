using System;
using System.Collections.Generic;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer;
using SpireTimeMachine.Core;

namespace SpireTimeMachine.Engine;

public static class MultiplayerHandshakePatcher
{
    private static Func<string>? _token;

    public static string BuildToken(string effectiveFingerprint, string manifestDigest) =>
        $"{ModEntry.ModId}-{ModEntry.ModVersion}+cfg:{effectiveFingerprint}:m{manifestDigest}";

    public static void Install(Harmony harmony, RollbackRegistry registry, ProfileManager profiles)
    {
        _token = () => BuildToken(RunBindingPatcher.HostingFingerprint ?? profiles.EffectiveFingerprint, registry.ManifestDigest);
        harmony.Patch(AccessTools.Method(typeof(PeerVersionInfo), nameof(PeerVersionInfo.LocalDefault)),
            postfix: new HarmonyMethod(typeof(MultiplayerHandshakePatcher), nameof(AfterLocalDefault)));
    }

    private static void AfterLocalDefault(ref PeerVersionInfo __result)
    {
        if (_token == null) return;
        ReplaceGameplayToken(ref __result, _token(), ModManager.IsRunningModded());
    }

    public static void ReplaceGameplayToken(ref PeerVersionInfo info, string token, bool runningModded)
    {
        List<string>? original = info.gameplayAffectingMods;
        int index = original?.FindIndex(s => s.StartsWith(ModEntry.ModId + "-", StringComparison.Ordinal)) ?? -1;
        if (index < 0 && !runningModded) return;

        // A version advertisement belongs to the handshake, never to ModManager or SerializableRun.Mods.
        var advertised = original == null ? new List<string>() : new List<string>(original);
        if (index < 0) advertised.Add(token);
        else advertised[index] = token;
        info.gameplayAffectingMods = advertised;
    }
}
