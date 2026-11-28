using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using SpireTimeMachine.Core;

namespace SpireTimeMachine.Engine;

public readonly record struct ParsedHandshakeToken(
    string Raw,
    string ModVersion,
    string? ConfigFingerprint,
    string? ManifestDigest);

public enum HandshakeMismatchKind
{
    None,
    ConfigMismatch,
    VersionMismatch,
    ManifestMismatch,
    MetadataMissing,
    MissingOnRemote,
    MissingOnLocal
}

public readonly record struct HandshakeMismatchDiagnosis(
    HandshakeMismatchKind Kind,
    ParsedHandshakeToken? LocalToken,
    ParsedHandshakeToken? RemoteToken,
    IReadOnlyList<string> OtherMissingOnRemote,
    IReadOnlyList<string> OtherMissingOnLocal);

public static class MultiplayerHandshakePatcher
{
    private const string NetErrorBodyLocKey = "STM_NET_ERROR.BODY";
    private static Func<string>? _token;

    public static string BuildToken(string effectiveFingerprint, string manifestDigest) =>
        $"{ModEntry.ModId}-{ModEntry.ModVersion}+cfg:{effectiveFingerprint}:m{manifestDigest}";

    public static void Install(Harmony harmony, RollbackRegistry registry, ProfileManager profiles)
    {
        _token = () => BuildToken(RunBindingPatcher.HostingFingerprint ?? profiles.EffectiveFingerprint, registry.ManifestDigest);
        harmony.Patch(AccessTools.Method(typeof(PeerVersionInfo), nameof(PeerVersionInfo.LocalDefault)),
            postfix: new HarmonyMethod(typeof(MultiplayerHandshakePatcher), nameof(AfterLocalDefault)));

        // Register passthrough localization key so custom disconnect diagnostics work cleanly in both zhs and eng.
        LocOverlayPatcher.RegisterCustomEntry("main_menu_ui", NetErrorBodyLocKey, "{body}", "{body}");

        // Enhance the disconnect error popup to distinguish SpireTimeMachine version/manifest incompatibility
        // from configuration/share-code mismatches. Best-effort so handshake stays functional if UI changes.
        try
        {
            MethodInfo? locFromNetError = AccessTools.Method(
                typeof(NErrorPopup),
                nameof(NErrorPopup.LocStringFromNetError),
                new[] { typeof(NetErrorInfo), typeof(bool).MakeByRefType() });
            if (locFromNetError != null)
            {
                harmony.Patch(locFromNetError,
                    postfix: new HarmonyMethod(typeof(MultiplayerHandshakePatcher), nameof(AfterLocStringFromNetError)));
            }
            else if (ModEntry.IsLiveGodotRuntime)
                Log.Warn($"[{ModEntry.ModId}] Missing NErrorPopup.LocStringFromNetError hook for co-op diagnostics.");
        }
        catch (Exception ex)
        {
            if (ModEntry.IsLiveGodotRuntime)
                Log.Warn($"[{ModEntry.ModId}] Skipped NErrorPopup mismatch detail hook: {ex.Message}");
        }
    }

    private static void AfterLocalDefault(ref PeerVersionInfo __result)
    {
        if (_token == null) return;
        ReplaceGameplayToken(ref __result, _token(), ModManager.IsRunningModded());
    }

    private static void AfterLocStringFromNetError(NetErrorInfo info, ref LocString __result)
    {
        if (info.GetReason() != NetError.ModMismatch || info.ConnectionExtraInfo == null)
        {
            return;
        }

        string lang = LocManager.Instance?.Language ?? "eng";
        if (!TryFormatMismatchMessage(info.ConnectionExtraInfo, lang, out string message))
        {
            return;
        }

        var custom = new LocString("main_menu_ui", NetErrorBodyLocKey);
        custom.Add("body", message);
        __result = custom;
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

    public static bool TryParseToken(string? raw, out ParsedHandshakeToken parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string prefix = ModEntry.ModId + "-";
        if (!raw.StartsWith(prefix, StringComparison.Ordinal)) return false;

        string rest = raw[prefix.Length..];
        if (rest.Length == 0) return false;

        int plusIdx = rest.IndexOf('+');
        if (plusIdx < 0)
        {
            parsed = new ParsedHandshakeToken(raw, rest, null, null);
            return true;
        }

        string modVersion = rest[..plusIdx];
        string meta = rest[(plusIdx + 1)..];
        string? cfg = null;
        string? manifest = null;

        // Expected metadata format: "cfg:<fingerprint>:m<manifestDigest>"
        if (meta.StartsWith("cfg:", StringComparison.Ordinal))
        {
            string afterCfg = meta["cfg:".Length..];
            int mIdx = afterCfg.IndexOf(":m", StringComparison.Ordinal);
            if (mIdx >= 0)
            {
                cfg = afterCfg[..mIdx];
                manifest = afterCfg[(mIdx + 2)..];
            }
            else
            {
                cfg = afterCfg;
            }
        }

        parsed = new ParsedHandshakeToken(raw, modVersion, cfg, manifest);
        return true;
    }

    public static HandshakeMismatchDiagnosis DiagnoseMismatch(
        IReadOnlyList<string>? missingOnRemote,
        IReadOnlyList<string>? missingOnLocal)
    {
        ParsedHandshakeToken? localToken = null;
        ParsedHandshakeToken? remoteToken = null;
        var otherMissingOnRemote = new List<string>();
        var otherMissingOnLocal = new List<string>();

        if (missingOnRemote != null)
        {
            foreach (string mod in missingOnRemote)
            {
                if (localToken == null && TryParseToken(mod, out ParsedHandshakeToken parsed))
                    localToken = parsed;
                else
                    otherMissingOnRemote.Add(mod);
            }
        }

        if (missingOnLocal != null)
        {
            foreach (string mod in missingOnLocal)
            {
                if (remoteToken == null && TryParseToken(mod, out ParsedHandshakeToken parsed))
                    remoteToken = parsed;
                else
                    otherMissingOnLocal.Add(mod);
            }
        }

        if (localToken == null && remoteToken == null)
        {
            return new HandshakeMismatchDiagnosis(
                HandshakeMismatchKind.None, null, null, otherMissingOnRemote, otherMissingOnLocal);
        }

        if (localToken != null && remoteToken == null)
        {
            return new HandshakeMismatchDiagnosis(
                HandshakeMismatchKind.MissingOnRemote, localToken, null, otherMissingOnRemote, otherMissingOnLocal);
        }

        if (localToken == null && remoteToken != null)
        {
            return new HandshakeMismatchDiagnosis(
                HandshakeMismatchKind.MissingOnLocal, null, remoteToken, otherMissingOnRemote, otherMissingOnLocal);
        }

        ParsedHandshakeToken local = localToken!.Value;
        ParsedHandshakeToken remote = remoteToken!.Value;

        if (!string.Equals(local.ModVersion, remote.ModVersion, StringComparison.OrdinalIgnoreCase))
        {
            return new HandshakeMismatchDiagnosis(
                HandshakeMismatchKind.VersionMismatch, local, remote, otherMissingOnRemote, otherMissingOnLocal);
        }

        if (string.IsNullOrWhiteSpace(local.ManifestDigest) || string.IsNullOrWhiteSpace(remote.ManifestDigest) ||
            string.IsNullOrWhiteSpace(local.ConfigFingerprint) || string.IsNullOrWhiteSpace(remote.ConfigFingerprint))
            return new HandshakeMismatchDiagnosis(
                HandshakeMismatchKind.MetadataMissing, local, remote, otherMissingOnRemote, otherMissingOnLocal);

        if (!string.Equals(local.ManifestDigest, remote.ManifestDigest, StringComparison.OrdinalIgnoreCase))
        {
            return new HandshakeMismatchDiagnosis(
                HandshakeMismatchKind.ManifestMismatch, local, remote, otherMissingOnRemote, otherMissingOnLocal);
        }

        return new HandshakeMismatchDiagnosis(
            HandshakeMismatchKind.ConfigMismatch, local, remote, otherMissingOnRemote, otherMissingOnLocal);
    }

    public static bool TryFormatMismatchMessage(ConnectionFailureExtraInfo? extraInfo, string language, out string message)
    {
        message = string.Empty;
        if (extraInfo == null) return false;

        List<string> missingOnRemote = extraInfo.GetMissingModsOnRemote(nonGameplay: false);
        List<string> missingOnLocal = extraInfo.GetMissingModsOnLocal(nonGameplay: false);
        return TryFormatMismatchMessage(missingOnRemote, missingOnLocal, extraInfo.localIsHost, language, out message);
    }

    public static bool TryFormatMismatchMessage(
        IReadOnlyList<string>? missingOnRemote,
        IReadOnlyList<string>? missingOnLocal,
        bool localIsHost,
        string language,
        out string message)
    {
        HandshakeMismatchDiagnosis diag = DiagnoseMismatch(missingOnRemote, missingOnLocal);
        if (diag.Kind == HandshakeMismatchKind.None)
        {
            message = string.Empty;
            return false;
        }

        bool en = !language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        string peerZhs = localIsHost ? "对方" : "房主";
        string peerEng = localIsHost ? "Peer" : "Host";

        static string FormatFp(string? fp, bool isEn)
        {
            if (string.IsNullOrWhiteSpace(fp)) return isEn ? "Unknown" : "未知";
            if (string.Equals(fp, "vanilla", StringComparison.OrdinalIgnoreCase))
                return isEn ? "#vanilla (Default)" : "#vanilla（原版默认）";
            return "#" + fp;
        }

        var sb = new StringBuilder();
        switch (diag.Kind)
        {
            case HandshakeMismatchKind.ConfigMismatch:
            {
                ParsedHandshakeToken local = diag.LocalToken!.Value;
                ParsedHandshakeToken remote = diag.RemoteToken!.Value;
                if (en)
                {
                    sb.AppendLine("Spire Time Machine Co-op Code Mismatch!");
                    sb.AppendLine();
                    sb.AppendLine($"Both players have v{local.ModVersion}, but your rollback configurations differ.");
                    sb.AppendLine($"Local fingerprint: {FormatFp(local.ConfigFingerprint, true)}");
                    sb.AppendLine($"{peerEng} fingerprint: {FormatFp(remote.ConfigFingerprint, true)}");
                    sb.AppendLine();
                    sb.Append(localIsHost
                        ? "Copy your Co-op Code in Time Machine -> Co-op and share it with your teammate."
                        : "Copy the host's Co-op Code and import it in Time Machine -> Co-op before joining.");
                }
                else
                {
                    sb.AppendLine("尖塔时光机联机码不一致！");
                    sb.AppendLine();
                    sb.AppendLine($"双方模组版本相同（v{local.ModVersion}），但当前回调配置不同。");
                    sb.AppendLine($"本地握手指纹：{FormatFp(local.ConfigFingerprint, false)}");
                    sb.AppendLine($"{peerZhs}握手指纹：{FormatFp(remote.ConfigFingerprint, false)}");
                    sb.AppendLine();
                    sb.Append(localIsHost
                        ? "请在「时光回溯 → 联机码」复制配置码发给队友导入后再加入。"
                        : "请让房主在「时光回溯 → 联机码」复制配置码，在本地导入后再加入。");
                }
                break;
            }
            case HandshakeMismatchKind.VersionMismatch:
            {
                ParsedHandshakeToken local = diag.LocalToken!.Value;
                ParsedHandshakeToken remote = diag.RemoteToken!.Value;
                if (en)
                {
                    sb.AppendLine("Spire Time Machine Version Incompatible!");
                    sb.AppendLine();
                    sb.AppendLine($"Local version: v{local.ModVersion}");
                    sb.AppendLine($"{peerEng} version: v{remote.ModVersion}");
                    sb.AppendLine();
                    sb.Append("Please update both players to the exact same Spire Time Machine version.");
                }
                else
                {
                    sb.AppendLine("尖塔时光机版本不兼容！");
                    sb.AppendLine();
                    sb.AppendLine($"本地版本：v{local.ModVersion}");
                    sb.AppendLine($"{peerZhs}版本：v{remote.ModVersion}");
                    sb.AppendLine();
                    sb.Append("请确保双方安装相同版本的尖塔时光机后再联机。");
                }
                break;
            }
            case HandshakeMismatchKind.MetadataMissing:
            {
                string version = diag.LocalToken!.Value.ModVersion;
                sb.Append(en
                    ? $"Incomplete Spire Time Machine handshake. Both players report v{version}, but one installation omitted the configuration or patch manifest fingerprint. Install the same release package on both sides."
                    : $"尖塔时光机握手信息不完整！双方版本号均为 v{version}，但有一方未广播配置或补丁清单指纹。请双方安装同一份最新发布包后再联机。");
                break;
            }
            case HandshakeMismatchKind.ManifestMismatch:
            {
                ParsedHandshakeToken local = diag.LocalToken!.Value;
                ParsedHandshakeToken remote = diag.RemoteToken!.Value;
                string localManifest = "m" + local.ManifestDigest;
                string remoteManifest = "m" + remote.ManifestDigest;
                if (en)
                {
                    sb.AppendLine("Spire Time Machine Patch Data Incompatible!");
                    sb.AppendLine();
                    sb.AppendLine($"Both players report v{local.ModVersion}, but built-in patch manifests differ.");
                    sb.AppendLine($"Local manifest: {localManifest} · {peerEng} manifest: {remoteManifest}");
                    sb.AppendLine();
                    sb.Append("Please reinstall the exact same Spire Time Machine release package on both sides.");
                }
                else
                {
                    sb.AppendLine("尖塔时光机版本数据不兼容！");
                    sb.AppendLine();
                    sb.AppendLine($"双方版本号均为 v{local.ModVersion}，但内置补丁清单不一致。");
                    sb.AppendLine($"本地清单：{localManifest} · {peerZhs}清单：{remoteManifest}");
                    sb.AppendLine();
                    sb.Append("请双方重新安装同一份尖塔时光机发布包后再联机。");
                }
                break;
            }
            case HandshakeMismatchKind.MissingOnRemote:
            {
                ParsedHandshakeToken local = diag.LocalToken!.Value;
                if (en)
                {
                    sb.AppendLine("Spire Time Machine Missing on Remote!");
                    sb.AppendLine();
                    sb.AppendLine($"{peerEng} does not have Spire Time Machine installed (local: v{local.ModVersion}).");
                    sb.Append("Both players must install the same version, or disable the mod.");
                }
                else
                {
                    sb.AppendLine("尖塔时光机模组缺失！");
                    sb.AppendLine();
                    sb.AppendLine($"{peerZhs}未安装尖塔时光机（本地版本：v{local.ModVersion}）。");
                    sb.Append("联机需要双方同时安装相同版本，或暂时禁用该模组。");
                }
                break;
            }
            case HandshakeMismatchKind.MissingOnLocal:
            {
                ParsedHandshakeToken remote = diag.RemoteToken!.Value;
                if (en)
                {
                    sb.AppendLine("Spire Time Machine Missing Locally!");
                    sb.AppendLine();
                    sb.AppendLine($"Local client is missing Spire Time Machine ({peerEng}: v{remote.ModVersion}).");
                    sb.Append("Install the matching version before joining.");
                }
                else
                {
                    sb.AppendLine("尖塔时光机模组缺失！");
                    sb.AppendLine();
                    sb.AppendLine($"本地未安装尖塔时光机（{peerZhs}版本：v{remote.ModVersion}）。");
                    sb.Append("请安装对应版本后再加入房间。");
                }
                break;
            }
        }

        if (diag.OtherMissingOnRemote.Count > 0 || diag.OtherMissingOnLocal.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine(en ? "Other mismatched mods:" : "其他不匹配的模组：");
            if (diag.OtherMissingOnRemote.Count > 0)
            {
                string joined = string.Join(", ", diag.OtherMissingOnRemote);
                sb.AppendLine(en
                    ? $"Local only: {joined}"
                    : $"仅本地拥有：{joined}");
            }
            if (diag.OtherMissingOnLocal.Count > 0)
            {
                string joined = string.Join(", ", diag.OtherMissingOnLocal);
                sb.AppendLine(en
                    ? $"{peerEng} only: {joined}"
                    : $"仅{peerZhs}拥有：{joined}");
            }
        }

        message = sb.ToString().TrimEnd();
        return true;
    }
}
