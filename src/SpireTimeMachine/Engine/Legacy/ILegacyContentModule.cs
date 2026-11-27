using System;
using System.Collections.Generic;
using HarmonyLib;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Engine.Legacy;

/// <summary>
/// M5 extension protocol: allows optional standalone legacy content packs (containing unpacked
/// historical assets for removed bosses/cards such as The Doormaker or Rapid Shot) to register
/// into Spire Time Machine's unified UI, timeline, and co-op profile system.
/// </summary>
public interface ILegacyContentModule
{
    string ModuleId { get; }
    string DisplayName { get; }
    string RequiredGameVersionRange { get; }

    IReadOnlyList<PatchFile> ProvideLegacyPatchFiles();
    void RegisterContent(Harmony harmony, Func<string, bool> isEntityEnabled);
}
