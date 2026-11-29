using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.Unlocks;
using SpireTimeMachine;
using SpireTimeMachine.Core;
using SpireTimeMachine.Core.Models;
using SpireTimeMachine.Engine;
using SpireTimeMachine.UI;

public partial class Acceptance
{
    private static RelicModel? _unavailableDescription;

    private static bool MissingPopup(ref Control? __result) { __result = null; return false; }

    private static void RejectDescription(RelicModel __instance)
    {
        if (ReferenceEquals(_unavailableDescription, __instance))
            throw new InvalidOperationException("native preview description unavailable");
    }

    private static void VerifyScriptoriumGoldThresholds()
    {
        const string id = "EVENT.WATERLOGGED_SCRIPTORIUM";
        var profiles = PatchOrchestrator.Instance.Profiles;
        string original = profiles.GetSelectedVersionOrLatest(id);
        try
        {
            foreach (int partySize in new[] { 1, 2 })
            {
                var players = new List<Player> { Player.CreateForNewRun<Ironclad>(UnlockState.all, 1) };
                if (partySize == 2) players.Add(Player.CreateForNewRun<Silent>(UnlockState.all, 2));
                var run = RunState.CreateForTest(players: players, seed: "STM-SCRIPTORIUM");
                foreach (var (era, minimum) in new[] { ("latest", 55), ("0.111.1", 55), ("0.99.1", 65) })
                {
                    Check(profiles.SetEntityVersion(id, era) == ProfileMutationStatus.Applied, "Select Scriptorium era");
                    var ev = ModelDb.Event<WaterloggedScriptorium>().ToMutable();
                    foreach (Player limitingPlayer in players)
                    foreach (int gold in new[] { 54, 55, 64, 65 })
                    {
                        foreach (var p in players) p.Gold = p == limitingPlayer ? gold : 100;
                        Check(ev.IsAllowed(run) == (gold >= minimum),
                            $"Scriptorium {era}, party {partySize}, player {limitingPlayer.NetId} at {gold} gold");
                    }
                }
            }
        }
        finally { profiles.SetEntityVersion(id, original); }
        GD.Print("PASS native Scriptorium IsAllowed at 54/55/64/65 gold for solo and both positions in a two-player party");
    }

    private static void VerifyLocalizedShareCodeFailures(TimeMachineScreenController screen, string lang)
    {
        var profiles = PatchOrchestrator.Instance.Profiles;
        var registry = new RollbackRegistry();
        registry.LoadFromPatchFiles(PatchOrchestrator.Instance.Registry.PatchFiles.SkipLast(1));
        string mismatch = ProfileShareCode.Encode(new Dictionary<string, string>(), registry);
        string current = profiles.ExportShareCode();
        byte[] checksumPacket = System.Buffers.Text.Base64Url.DecodeFromChars(current.AsSpan(5));
        checksumPacket[4] ^= 1;
        string checksum = "STM2:" + System.Buffers.Text.Base64Url.EncodeToString(checksumPacket);
        using var bombStream = new System.IO.MemoryStream();
        using (var deflate = new System.IO.Compression.DeflateStream(bombStream, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(new byte[ProfileShareCode.MaxPayloadBytes + 1]);
        byte[] bombBody = bombStream.ToArray();
        byte[] bombPacket = new byte[9 + bombBody.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bombPacket.AsSpan(0, 4), PatchOrchestrator.Instance.Registry.ShareCodeTableHash);
        bombPacket[8] = 0x80;
        Buffer.BlockCopy(bombBody, 0, bombPacket, 9, bombBody.Length);
        string large = "STM2:" + System.Buffers.Text.Base64Url.EncodeToString(bombPacket);
        var toast = ScreenField<Label>(screen, "_toastLabel");
        bool en = lang == "eng";
        foreach (var (code, expected) in new[]
        {
            (string.Empty, en ? "clipboard is empty" : "剪贴板为空"),
            (new string('A', ProfileShareCode.MaxCodeLength + 1), en ? "text is too long" : "文字过长"),
            ("ordinary text", en ? "including its STM2:" : "包含开头的 STM2:"),
            ("STM1:00000000:AAAA", en ? "including its STM2:" : "包含开头的 STM2:"),
            (mismatch, en ? "different patch manifest" : "补丁清单与本地不同"),
            (checksum, en ? "failed its checksum" : "校验失败"),
            (large, en ? "supported data limits" : "数据超出支持的范围"),
            ("STM2:AA", en ? "incomplete or invalid data" : "数据不完整或无效")
        })
        {
            foreach (string action in new[] { "ApplyShareCode", "CompareShareCode" })
            {
                toast.Text = string.Empty;
                ScreenCall(screen, action, code);
                Check(toast.IsVisibleInTree() && toast.Text.Contains(expected, StringComparison.Ordinal),
                    $"{lang}: {action} did not show its localized diagnostic for '{expected}'");
            }
        }
        profiles.EnterRunOverride(profiles.SelectedVersions);
        try
        {
            ScreenCall(screen, "ApplyShareCode", current);
            Check(toast.Text.Contains(en ? "Return to the main menu" : "返回主菜单后再导入"),
                $"{lang}: an active run must explain how to unlock imports");
        }
        finally { profiles.ExitRunOverride(); }
        GD.Print($"PASS native {lang} share-code import and comparison diagnostics");
    }

    private async Task VerifyStageVisuals(TimeMachineScreenController screen, SubViewport viewport, string lang)
    {
        var body = ScreenField<Control>(screen, "_stageBody");
        async Task Show(string entity, string version = "latest")
        {
            SetScreenField(screen, "_selectedEntityId", entity);
            SetScreenField(screen, "_previewVersionToken", version);
            ScreenCall(screen, "RebuildPreviewStage");
            await WaitUiFrames();
        }
        string[] Texts() => body.FindChildren("*", "RichTextLabel", true, false).OfType<MegaRichTextLabel>()
            .Where(r => r.IsVisibleInTree()).Select(r => r.GetParsedText()).ToArray();
        bool en = lang == "eng";
        VerifyLocalizedShareCodeFailures(screen, lang);
        foreach (var (entity, label, value) in new[]
        {
            ("MONSTER.WATERFALL_GIANT", en ? "Siphon Heal" : "虹吸回复生命", "10  (A8: 15)"),
            ("MONSTER.VANTOM", en ? "Slippery Stacks" : "滑溜层数", "8  (A8: 9)"),
            ("MONSTER.ROCKET", en ? "Charge Up Strength" : "蓄力获得力量", "2  (A9: 3)")
        })
        {
            await Show(entity);
            var rows = body.FindChildren("*", "Label", true, false).OfType<Label>()
                .Where(node => node.IsVisibleInTree() && node.Text == label).ToArray();
            Check(rows.Length == 2 && rows.All(node => node.GetParent().GetChildren().OfType<Label>().Any(cell => cell.Text == value)),
                $"{lang} {entity}/{label}: expected both live dossier columns to display {value}");
        }
        await Show("EVENT.WUPPY_IN_TROUBLE");
        var hp = Texts().FirstOrDefault(t => t.Contains("5%"));
        Check(hp != null && hp.Contains("80") && hp.Contains("4") && !hp.Contains(en ? "Lose 0" : "失去0"),
            "Wuppy must show the current HP formula and a nonzero example");
        var rich = body.FindChildren("*", "RichTextLabel", true, false).OfType<MegaRichTextLabel>().First();
        var expectedFont = FontManager.GetSubstituteFont(lang, FontType.Regular) ??
            ScreenField<Control>(screen, "_root").GetThemeFont("normal_font", "RichTextLabel");
        Check(rich.IsNodeReady() && rich.GetThemeFont("normal_font").GetRid() == expectedFont.GetRid(), "Incorrect localized rich text font");
        await Show("EVENT.ZEN_WEAVER");
        Check(Texts().Any(t => t.Contains(en ? "Locked below 125" : "低于 125")) &&
            Texts().Any(t => t.Contains(en ? "Locked below 250" : "低于 250")), "Zen Weaver option thresholds");
        await Show("EVENT.WATERLOGGED_SCRIPTORIUM", "0.111.1");
        Check(Texts().Any(t => t.Contains(en ? "Locked below 99" : "低于 99")) &&
            Texts().Any(t => t.Contains(en ? "Locked below 120" : "低于 120")), "Scriptorium thresholds must follow each pane's historical variables");
        const string scriptorium = "EVENT.WATERLOGGED_SCRIPTORIUM";
        const string version = "0.111.1";
        string Availability(int gold) => en ? $"Each player needs at least {gold} Gold for this event to appear."
            : $"出现条件：每名玩家至少有 {gold} 金币。";
        foreach (var (era, gold) in new[] { ("0.99.1", 65), ("latest", 55), (version, 55) })
        {
            await Show(scriptorium, era);
            var captions = Texts().Where(t => t == Availability(55) || t == Availability(65)).ToArray();
            Check(captions.SequenceEqual(new[] { Availability(55), Availability(gold) }),
                $"{lang}: Scriptorium must show the gold threshold of each pane (latest vs {era})");
        }
        await Show("EVENT.ENDLESS_CONVEYOR", "0.99.1");
        Check(Texts().SequenceEqual(new[] { Availability(120), Availability(105) }) ||
              (Texts().Contains(Availability(120)) && Texts().Contains(Availability(105))),
            $"{lang}: EndlessConveyor must display 120 vs 105 Gold spawn thresholds");
        await Show("EVENT.WHISPERING_HOLLOW", "0.99.1");
        Check(Texts().Contains(Availability(44)) && Texts().Contains(Availability(50)),
            $"{lang}: WhisperingHollow must display 44 vs 50 Gold spawn thresholds");

        // Verify SkulkingColony Hardened Shell diff color: 20 (latest) -> 15 (0.103.2) is worse for player (red, not green!)
        await Show("MONSTER.SKULKING_COLONY", "0.103.2");
        Label? shell15 = body.FindChildren("*", "Label", true, false).OfType<Label>()
            .FirstOrDefault(l => l.IsVisibleInTree() && l.Text == (en ? "15 dmg / turn" : "每回合最多 15 伤"));
        Check(shell15 != null, $"{lang}: Missing SkulkingColony 15 dmg/turn label");
        Color shellColor = shell15!.GetThemeColor("font_color");
        Check(shellColor.R > shellColor.G + 0.3f,
            $"{lang}: SkulkingColony Hardened Shell cap 20 -> 15 must be colored red (worse for player), got {shellColor}");
        if (en) VerifyScriptoriumGoldThresholds();
        const string component = "test-missing-component";
        var apply = ScreenField<Button>(screen, "_stageApplyButton");
        var available = ((StyleBoxFlat)apply.GetThemeStylebox("normal")).BgColor;
        Check(!apply.Disabled, "Healthy historical selection should be available");
        var guard = PatchOrchestrator.Instance.Guard;
        guard.MarkPendingHandler(scriptorium, component, version);
        try
        {
            await Show(scriptorium, version);
            var disabledStyle = (StyleBoxFlat)apply.GetThemeStylebox("disabled");
            Check(apply.Disabled && apply.Text == (en ? "Unavailable on this build" : "此版本当前不兼容") &&
                apply.TooltipText.Contains(component) && disabledStyle.BgColor != available &&
                disabledStyle.BorderColor.R > disabledStyle.BorderColor.B,
                "Unavailable selection must show the reason and the disabled warning style");
        }
        finally { guard.ResolvePendingHandler(scriptorium, version, component); }
        await Show(scriptorium, version);
        Check(!apply.Disabled && apply.TooltipText.Length == 0 && ((StyleBoxFlat)apply.GetThemeStylebox("normal")).BgColor == available,
            "Resolving compatibility must restore the available action");
        await Show("EVENT.ROUND_TEA_PARTY", "0.99.1");
        Check(Texts().Any(t => t.Contains(en ? "at least 12 HP" : "至少有 12 点生命")) &&
            Texts().Any(t => t.Contains(en ? "no minimum HP" : "没有最低生命")), "Tea Party HP gate must follow its era");

        await VerifyExoskeletonDossiers(body, lang, targetVersion => Show("MONSTER.EXOSKELETON", targetVersion));
        await Show("MONSTER.AEONGLASS", "0.103.2");
        var first = ScreenField<PanelContainer>(screen, "_cachedDoormaker1032Panel");
        var firstRid = first.GetCanvasItem();
        Check(first.FindChildren("*", "TextureRect", true, false).Count == 4 && first.FindChildren("*", "Label", true, false).Count == 0,
            "Doormaker v0.103.2 showcase must render 4 portraits without stage captions");
        await Show("MONSTER.AEONGLASS", "0.99.1");
        var second = ScreenField<PanelContainer>(screen, "_cachedDoormaker0991Panel");
        Check(second.FindChildren("*", "TextureRect", true, false).Count == 4 && second.FindChildren("*", "Label", true, false).Count == 0,
            "Doormaker v0.99.1 showcase must render 4 portraits without stage captions");
        Check(GodotObject.IsInstanceValid(first) && first.GetParent() == null && second.GetCanvasItem() != firstRid, "Historical Door era caches must coexist");
        await Show("MONSTER.AEONGLASS", "0.103.2");
        Check(first.IsInsideTree() && first.GetCanvasItem() == firstRid, "Historical Door panel and canvas RID must be reused");
        try
        {
            LocManager.Instance.SetLanguage(en ? "zhs" : "eng");
            await Show("MONSTER.AEONGLASS", "0.103.2");
            var translated = ScreenField<PanelContainer>(screen, "_cachedDoormaker1032Panel");
            Check(!GodotObject.IsInstanceValid(first) && !GodotObject.IsInstanceValid(second) && translated.GetCanvasItem() != firstRid,
                "Changing language must release both cached Door panels");
            Check(body.FindChildren("*", "Label", true, false).OfType<Label>().Any(l => l.Text.Contains(en ? "门扉缔造者" : "Doormaker")),
                "Doormaker dossier did not change language");
        }
        finally { LocManager.Instance.SetLanguage(lang); }
        VerifyAncientEventDescriptions(lang);
        await VerifyMonsterShowcaseScenesAndKaiserCrab(screen, viewport, lang);
        VerifyDisconnectPopupFormatting(lang);
        await VerifyDisconnectPopupNodes(lang);
        await Show("RELIC.MEAT_CLEAVER");
        var popup = ScreenField<Control>(screen, "_cachedRelicPopupLeft");
        var popupRid = popup.GetCanvasItem();
        ScreenCall(screen, "DetachReusableStageControls");
        var relic = ModelDb.Relic<MeatCleaver>().ToMutable();
        var make = AccessTools.DeclaredMethod(typeof(TimeMachineScreenController), "CreateNativeRelicTablet");
        var owner = new Harmony("SpireTimeMachine.Tests.MissingRelicPreview");
        try
        {
            foreach (bool missing in new[] { true, false })
            {
                if (missing)
                    owner.Patch(AccessTools.DeclaredMethod(typeof(TimeMachineScreenController), "GetOrCreateReusableRelicPopup"),
                        prefix: new HarmonyMethod(typeof(Acceptance), nameof(MissingPopup)));
                else
                {
                    _unavailableDescription = relic;
                    owner.Patch(AccessTools.DeclaredPropertyGetter(typeof(RelicModel), nameof(RelicModel.DynamicDescription)),
                        prefix: new HarmonyMethod(typeof(Acceptance), nameof(RejectDescription)));
                }
                var before = Node.GetOrphanNodeIds().ToHashSet();
                for (int i = 0; i < 3; i++)
                {
                    var fallback = (Control)make.Invoke(screen, [relic, 0.43f, true])!;
                    Check(fallback is PanelContainer && fallback.GetCanvasItem().IsValid, "Relic error path did not produce a usable fallback");
                    viewport.AddChild(fallback);
                    fallback.Free();
                }
                Check(!Node.GetOrphanNodeIds().Except(before).Any(), "Relic preview leaked orphan nodes");
                Check(GodotObject.IsInstanceValid(popup) && popup.GetParent() == null && popup.GetCanvasItem() == popupRid,
                    "Relic failure lost the reusable native popup");
                owner.UnpatchAll(owner.Id);
            }
        }
        finally
        {
            _unavailableDescription = null;
            owner.UnpatchAll(owner.Id);
        }
        await Show("RELIC.MEAT_CLEAVER");
        Check(popup.IsInsideTree() && popup.GetCanvasItem() == popupRid, "Relic popup was not reusable after failure");
        await Show("EVENT.WUPPY_IN_TROUBLE");
        GD.Print($"PASS native {lang} event HP/lock conditions, rich text font, Door language/cache RIDs and repeated missing/throwing relic popups");
    }

    private static async Task VerifyExoskeletonDossiers(Control body, string lang, Func<string, Task> show)
    {
        const string entity = "MONSTER.EXOSKELETON";
        var profiles = PatchOrchestrator.Instance.Profiles;
        string original = profiles.GetSelectedVersionOrLatest(entity);
        bool en = lang == "eng";
        string capLabel = en ? "Hard to Kill" : "难以杀灭";
        string latest = en ? "HP loss capped at 9 after Block" : "格挡后生命损失上限 9";
        string legacy = en ? "Damage capped at 9 before Block" : "格挡前伤害上限 9";
        void CheckRow(string property, string active, string preview)
        {
            var labels = body.FindChildren("*", "Label", true, false).OfType<Label>()
                .Where(label => label.IsVisibleInTree() && label.Text == property).OrderBy(label => label.GlobalPosition.X).ToArray();
            Check(labels.Length == 2 && labels[0].GlobalPosition.X < labels[1].GlobalPosition.X,
                $"{lang}: expected a {property} row in both Exoskeleton dossiers");
            var values = labels.Select(label => label.GetParent().GetChild<Label>(1).Text).ToArray();
            Check(values.SequenceEqual(new[] { active, preview }), $"{lang}/{property}: expected {active} | {preview}, got {string.Join(" | ", values)}");
        }
        try
        {
            profiles.SetEntityVersion(entity, "latest");
            foreach (var (version, a8) in new[] { ("0.113.0", "26 – 30"), ("0.107.1", "25 – 29") })
            {
                await show(version);
                CheckRow(capLabel, latest, legacy);
                CheckRow(en ? "Ascension A8 HP" : "进阶 A8 生命", "26 – 30", a8);
            }
            profiles.SetEntityVersion(entity, "0.107.1");
            await show("0.113.0");
            CheckRow(capLabel, legacy, legacy);
            await show("latest");
            CheckRow(capLabel, legacy, latest);
            profiles.SetEntityVersion(entity, "latest");
            await show("latest");
            CheckRow(capLabel, latest, latest);
        }
        finally { profiles.SetEntityVersion(entity, original); }
        GD.Print($"PASS native {lang} Exoskeleton dossiers: 0.107.1/0.113.0 before Block, latest after Block and historical A8 HP");
    }

    private static void VerifyAncientEventDescriptions(string lang)
    {
        bool en = lang == "eng";
        var profiles = PatchOrchestrator.Instance.Profiles;
        var cases = new (string EntityId, string Version, Func<RelicModel> Create, string MustContain, string MustNotContain)[]
        {
            ("RELIC.DISTINGUISHED_CAPE", "0.107.1", () => ModelDb.Relic<DistinguishedCape>().ToMutable(),
                en ? "Lose [red]9[/red] Max HP" : "失去[red]9[/red]点最大生命值", en ? "Curse" : "诅咒"),
            ("RELIC.SERE_TALON", "0.107.1", () => ModelDb.Relic<SereTalon>().ToMutable(),
                en ? "2[/blue] random [red]Curses" : "2[/blue]张随机[red]诅咒", en ? "Max HP" : "最大生命"),
            ("RELIC.BEAUTIFUL_BRACELET", "0.107.1", () => ModelDb.Relic<BeautifulBracelet>().ToMutable(),
                en ? "Choose [blue]3[/blue]" : "选择[blue]3[/blue]张牌", en ? "random" : "随机"),
            ("RELIC.SCROLL_BOXES", "0.103.2", () => ModelDb.Relic<ScrollBoxes>().ToMutable(),
                en ? "Lose[/red] all Gold" : "失去[/red]所有金币", "___never___")
        };

        try
        {
            foreach (var (entityId, ver, create, mustContain, mustNotContain) in cases)
            {
                profiles.EnterRunOverride(new Dictionary<string, string> { [entityId] = ver });
                RelicModel relic = create();
                string formatted = relic.DynamicEventDescription.GetFormattedText();
                Check(!formatted.Contains('{') && !formatted.Contains('}'),
                    $"{lang} {entityId}@{ver} eventDescription has unresolved placeholder: {formatted}");
                Check(formatted.Contains(mustContain, StringComparison.Ordinal),
                    $"{lang} {entityId}@{ver} eventDescription missing '{mustContain}': {formatted}");
                Check(!formatted.Contains(mustNotContain, StringComparison.Ordinal),
                    $"{lang} {entityId}@{ver} eventDescription unexpectedly contains '{mustNotContain}': {formatted}");
            }
        }
        finally
        {
            profiles.ExitRunOverride();
        }
    }

    private async Task VerifyDisconnectPopupNodes(string lang)
    {
        bool en = lang == "eng";
        var orphans = Node.GetOrphanNodeIds().ToHashSet();
        var viewport = new SubViewport { Size = new Vector2I(1280, 720), Disable3D = true };
        var modal = new NModalContainer();
        var previousModal = NModalContainer.Instance;
        Check(previousModal == null, "Popup fixture expected an empty native modal slot");
        string path = NErrorPopup.AssetPaths.Single();
        if (!PreloadManager.Cache.ContainsKey(path))
            PreloadManager.Cache.SetAsset(path, ResourceLoader.Load<PackedScene>(path));
        string digest = PatchOrchestrator.Instance.Registry.ManifestDigest;
        string local = MultiplayerHandshakePatcher.BuildToken("3F9AF965", digest);
        string remote = MultiplayerHandshakePatcher.BuildToken("7DCF55E6", digest);
        string older = $"{ModEntry.ModId}-0.14.0+cfg:7DCF55E6:m{digest}";
        string[] otherMods = ["AlternativeCardArtwork-1.2", "ColorfulMapNodes-2.0", "RelicCompendium-3.1",
            "SharedShop-1.5", "ChallengeEvents-1.4", "DailyExpeditions-1.0"];
        try
        {
            AddChild(viewport);
            modal.AddChild(new ColorRect { Name = "Backstop", MouseFilter = Control.MouseFilterEnum.Ignore });
            viewport.AddChild(modal);
            modal.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            viewport.NotifyMouseEntered();
            foreach (var (remoteToken, mods) in new[] { (remote, Array.Empty<string>()), (older, Array.Empty<string>()), (remote, otherMods) })
            {
                var extra = new ConnectionFailureExtraInfo {
                    localIsHost = false,
                    localInfo = new PeerVersionInfo { version = "v0.114.0", gameplayAffectingMods = [local] },
                    remoteInfo = new PeerVersionInfo { version = "v0.114.0", gameplayAffectingMods = [remoteToken, ..mods] }
                };
                var info = new NetErrorInfo(ConnectionFailureReason.ModMismatch, extra);
                bool previousTestMode = TestMode.IsOn;
                NErrorPopup popup;
                try
                {
                    TestMode.IsOn = false;
                    popup = NErrorPopup.Create(info) ?? throw new InvalidOperationException("Native error popup factory returned null");
                    modal.Add(popup);
                    await WaitUiFrames(2);
                }
                finally { TestMode.IsOn = previousTestMode; }
                var panel = popup.GetNode<NVerticalPopup>("VerticalPopup");
                var title = panel.GetNode<Label>("Header");
                var body = panel.GetNode<RichTextLabel>("Description");
                var button = panel.YesButton;
                string rendered = body.GetParsedText();
                string expectedBody = NErrorPopup.LocStringFromNetError(info, out _).GetFormattedText();
                string expectedTitle = new LocString("main_menu_ui", "NETWORK_ERROR.header").GetFormattedText();
                string diagnosis = remoteToken == older ? (en ? "Version Incompatible" : "版本不兼容")
                    : (en ? "Co-op Code Mismatch" : "联机码不一致");
                var bounds = viewport.GetVisibleRect().Grow(1);
                Check(popup.IsNodeReady() && popup.IsVisibleInTree() && modal.OpenModal == popup && title.Text == expectedTitle &&
                    title.IsVisibleInTree() && bounds.Encloses(title.GetGlobalRect()) && body.IsVisibleInTree() &&
                    bounds.Encloses(body.GetGlobalRect()) && rendered.Contains(diagnosis),
                    $"{lang}: native modal header, body or diagnosis was not displayed at 1280×720");
                Check(remoteToken == older
                    ? rendered.Contains($"v{ModEntry.ModVersion}") && rendered.Contains("v0.14.0")
                    : rendered.Contains("#3F9AF965") && rendered.Contains("#7DCF55E6"),
                    $"{lang}: popup omitted the two peer versions or fingerprints");
                Check(mods.All(mod => rendered.Contains(mod, StringComparison.Ordinal)), $"{lang}: additional mod list was truncated");
                Check(rendered.ReplaceLineEndings().TrimEnd() == expectedBody.ReplaceLineEndings().TrimEnd() &&
                    body.GetContentWidth() <= body.Size.X + 1, $"{lang}: native popup lost text or clipped it horizontally");
                if (body.GetContentHeight() > body.Size.Y + 1)
                {
                    var scroll = body.GetVScrollBar();
                    Check(body.ScrollActive && scroll.MaxValue > scroll.Page, $"{lang}: overflowing popup text cannot scroll");
                    body.ScrollToLine(body.GetLineCount() - 1);
                    await WaitUiFrames(2);
                    Check(scroll.Value > 0 && scroll.Value + scroll.Page >= scroll.MaxValue - 2,
                        $"{lang}: the final popup line is unreachable");
                }
                Check(button.IsVisibleInTree() && button.IsEnabled && bounds.Encloses(button.GetGlobalRect()) &&
                    button.GetNode<Label>("%Label").Text == new LocString("main_menu_ui", "GENERIC_POPUP.ok").GetFormattedText(),
                    $"{lang}: native OK button is hidden, disabled or off screen");
                var center = button.GetGlobalRect().GetCenter();
                viewport.PushInput(new InputEventMouseMotion { Position = center, GlobalPosition = center }, true);
                await WaitUiFrames(1);
                foreach (bool pressed in new[] { true, false })
                    viewport.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed,
                        Position = center, GlobalPosition = center }, true);
                await WaitUiFrames(3);
                Check(!GodotObject.IsInstanceValid(popup) && modal.OpenModal == null,
                    $"{lang}: the native OK button did not dismiss and free its popup");
            }
        }
        finally
        {
            viewport.Free();
            AccessTools.PropertySetter(typeof(NModalContainer), nameof(NModalContainer.Instance)).Invoke(null, [previousModal]);
        }
        await WaitUiFrames(2);
        Check(!Node.GetOrphanNodeIds().Except(orphans).Any(), $"{lang}: native disconnect popup leaked orphan nodes");
        GD.Print($"PASS native {lang} disconnect popups at 1280x720: config, v0.14.0, six extra mods, readable body and clickable OK, no leaked nodes");
    }

    private static void VerifyDisconnectPopupFormatting(string lang)
    {
        bool en = lang == "eng";
        string digest = PatchOrchestrator.Instance.Registry.ManifestDigest;
        string tokLocal = MultiplayerHandshakePatcher.BuildToken("3F9AF965", digest);
        string tokHostDiffCfg = MultiplayerHandshakePatcher.BuildToken("7DCF55E6", digest);
        string tokHostOldVer = $"{ModEntry.ModId}-0.14.0+cfg:7DCF55E6:m{digest}";
        string tokHostDiffManifest = MultiplayerHandshakePatcher.BuildToken("3F9AF965", "DEADBEEF");

        static string Render(string[] localMods, string[] remoteMods, bool localIsHost)
        {
            var extra = new ConnectionFailureExtraInfo
            {
                localIsHost = localIsHost,
                localInfo = new PeerVersionInfo { version = "v0.114.0", gameplayAffectingMods = localMods.ToList() },
                remoteInfo = new PeerVersionInfo { version = "v0.114.0", gameplayAffectingMods = remoteMods.ToList() }
            };
            var info = new NetErrorInfo(ConnectionFailureReason.ModMismatch, extra);
            return NErrorPopup.LocStringFromNetError(info, out _).GetFormattedText();
        }

        string cfgBody = Render([tokLocal], [tokHostDiffCfg], localIsHost: false);
        Check(cfgBody.Contains(en ? "Co-op Code Mismatch" : "联机码不一致") &&
              cfgBody.Contains("#3F9AF965") && cfgBody.Contains("#7DCF55E6") &&
              !cfgBody.Contains(en ? "Version Incompatible" : "版本不兼容"),
            $"{lang} config mismatch popup unexpected: {cfgBody}");

        string verBody = Render([tokLocal], [tokHostOldVer], localIsHost: false);
        Check(verBody.Contains(en ? "Version Incompatible" : "版本不兼容") &&
              verBody.Contains("v0.14.0") && !verBody.Contains(en ? "Co-op Code Mismatch" : "联机码不一致"),
            $"{lang} version mismatch popup unexpected: {verBody}");

        string manifestBody = Render([tokLocal], [tokHostDiffManifest], localIsHost: true);
        Check(manifestBody.Contains(en ? "Patch Data Incompatible" : "版本数据不兼容") &&
              manifestBody.Contains("mDEADBEEF"),
            $"{lang} manifest mismatch popup unexpected: {manifestBody}");

        string vanillaBody = Render(["UnrelatedMod-1.0"], ["UnrelatedMod-2.0"], localIsHost: false);
        Check(vanillaBody.Contains(en ? "Mod mismatch" : "模组不匹配") &&
              vanillaBody.Contains("UnrelatedMod-1.0") && vanillaBody.Contains("UnrelatedMod-2.0"),
            $"{lang} unrelated mod mismatch must keep vanilla popup: {vanillaBody}");

        GD.Print($"PASS native {lang} NErrorPopup disconnect formatting (config vs version vs manifest vs vanilla)");
    }
}
