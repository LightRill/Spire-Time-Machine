using System;
using System.Collections.Generic;
using HarmonyLib;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine.Legacy;

/// <summary>
/// M5 extension protocol: allows built-in or standalone external legacy content packs
/// (containing unpacked historical assets and code for removed/renamed cards, relics, or bosses
/// such as Scare, Rapid Shot, or The Doormaker) to plug seamlessly into Spire Time Machine's
/// unified UI, timeline, version-range guard, and co-op profile system.
/// </summary>
public interface ILegacyContentModule
{
    string ModuleId { get; }
    string DisplayName { get; }
    string RequiredGameVersionRange { get; }

    string Version => "1.0.0";
    string Description => string.Empty;
    bool IsBuiltIn => false;

    string GetLocalizedDisplayName(string lang) => DisplayName;
    string GetLocalizedDescription(string lang) => Description;

    IReadOnlyList<PatchFile> ProvideLegacyPatchFiles();
    void RegisterContent(Harmony harmony, Func<string, bool> isEntityEnabled);
}
