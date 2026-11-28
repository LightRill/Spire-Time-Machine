using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;

public partial class Acceptance
{
    private sealed class EventTestTransport(INetHostHandler handler) : AbstractTestNetHost(handler)
    {
        private readonly NetMessageBus _codec = new(new PacketReader(), new PacketWriter());
        private bool _started;
        internal List<Type> Sent { get; } = [];
        public override ulong NetId => 1;
        public override IEnumerable<ulong> ConnectedPeerIds => [2UL];
        public override bool IsConnected => _started;
        public override Task<NetErrorInfo?> StartHost(int maxClients) { _started = true; return Task.FromResult<NetErrorInfo?>(null); }
        public override void StopHost(NetError reason, bool now = false) => _started = false;
        public override void Update() { }
        public override void SetHostIsClosed(bool isClosed) { }
        public override string? GetRawLobbyIdentifier() => null;
        public override void DisconnectClient(ulong peerId, NetError reason, bool now = false, string? debugReason = null) { }
        public override void SendMessageToAll(byte[] bytes, int length, NetTransferMode mode, int channel = 0) =>
            SendMessageToClient(2, bytes, length, mode, channel);
        public override void SendMessageToClient(ulong peerId, byte[] bytes, int length, NetTransferMode mode, int channel = 0)
        {
            if (_codec.TryDeserializeMessage(bytes[..length], out var message, out _) && message != null) Sent.Add(message.GetType());
        }
        internal void Receive<T>(T message) where T : INetMessage
        {
            byte[] bytes = _codec.SerializeMessage(2, message, out int length);
            _handler.OnPacketReceived(2, bytes[..length], message.Mode, 0);
        }
    }

    private static async Task<NetHostGameService> StartEventHost()
    {
        MessageTypes.Initialize();
        var version = PeerVersionInfo.LocalDefault();
        var host = new NetHostGameService(version);
        Check(await host.StartTestHost(new EventTestTransport(host), 2) == null, "Start in-memory event host");
        host.HandshakeSucceeded(2, version);
        host.SetPeerReadyForBroadcasting(2);
        return host;
    }

    private static async Task VerifyEventOptionBoundaries(RunState run, Player player, string lang)
    {
        static async Task<T> Begin<T>(Player owner) where T : EventModel
        {
            var ev = (T)ModelDb.Event<T>().ToMutable();
            await ev.BeginEvent(owner, null, false);
            return ev;
        }
        foreach (Player member in run.Players) member.Gold = 350;
        foreach (var (era, admission, quill, sponge) in new[] { ("latest",55,55,120), ("0.111.1",55,55,99), ("0.99.1",65,65,155) })
        {
            SelectHistoricalRule("EVENT.WATERLOGGED_SCRIPTORIUM", era);
            foreach (int gold in new[] {54,55,64,65,sponge-1,sponge})
            {
                player.Gold = gold;
                var ev = await Begin<WaterloggedScriptorium>(player);
                Check(ev.IsAllowed(run) == (gold >= admission) && !ev.CurrentOptions[0].IsLocked &&
                    ev.CurrentOptions[1].IsLocked == (gold < quill) && ev.CurrentOptions[2].IsLocked == (gold < sponge),
                    $"{lang} Scriptorium {era} admission, quill and sponge locks at {gold} Gold");
            }
        }
        foreach (var (era, price, copies) in new[] { ("latest",25,1), ("0.111.1",50,2) })
        {
            SelectHistoricalRule("EVENT.ZEN_WEAVER", era);
            foreach (int gold in new[] {124,125,249,250})
            {
                player.Gold = gold;
                var ev = await Begin<ZenWeaver>(player);
                Check(ev.IsAllowed(run) == (gold >= 125) && !ev.CurrentOptions[0].IsLocked &&
                    ev.CurrentOptions[1].IsLocked == (gold < 125) && ev.CurrentOptions[2].IsLocked == (gold < 250),
                    $"{lang} Zen Weaver {era} admission and locks at {gold} Gold");
                if (gold != 250) continue;
                int deckSize = player.Deck.Cards.Count;
                await ev.CurrentOptions[0].Chosen();
                Check(ev.IsFinished && player.Gold == gold - price && player.Deck.Cards.Count == deckSize + copies,
                    $"{lang} Zen Weaver {era} Breathing Techniques cost or reward");
            }
        }

        foreach (Player member in run.Players) member.Creature.SetCurrentHpInternal(member.Creature.MaxHp);
        foreach (string era in new[] { "0.99.1", "latest" })
        {
            SelectHistoricalRule("EVENT.ROUND_TEA_PARTY", era);
            var peer = run.Players.Last();
            foreach (int hp in new[] { 11, 12 })
            {
                peer.Creature.SetCurrentHpInternal(hp);
                Check(ModelDb.Event<RoundTeaParty>().IsAllowed(run) == (era == "0.99.1" || hp == 12), $"{lang} tea {era} party HP {hp}");
            }
            var tea = await Begin<RoundTeaParty>(player);
            var pick = tea.CurrentOptions.Single(o => o.TextKey.EndsWith(".PICK_FIGHT", StringComparison.Ordinal));
            int hpBefore = player.Creature.CurrentHp, relicsBefore = player.Relics.Count;
            await pick.Chosen();
            var next = tea.CurrentOptions.Single();
            Check(pick.WasChosen && tea.Description!.LocEntryKey == "ROUND_TEA_PARTY.pages.PICK_FIGHT.description" &&
                next.TextKey.EndsWith(".CONTINUE_FIGHT", StringComparison.Ordinal) && !next.IsLocked && player.Creature.CurrentHp == hpBefore,
                $"{lang} tea {era} initial choice did not reach the fight page");
            foreach (var text in new[] { tea.Description!, next.Title })
                Check(text.Exists() && !string.IsNullOrWhiteSpace(text.GetFormattedText()) && !text.GetFormattedText().Contains('{'), $"{lang}: {text.LocEntryKey}");
            Check(next.Description.Exists() && next.Description.GetFormattedText() == "", $"{lang}: Continue uses the archived empty option description");
            // The random reward itself can heal or change max HP. Choose a passive relic to measure the fight's cost.
            if (era == "latest") TestRngInjector.AddRelicOverride<Anchor>();
            else TestRngInjector.AddRelicOverride<Akabeko>();
            try { await next.Chosen(); }
            finally { TestRngInjector.Cleanup(); }
            Check(next.WasChosen && tea.IsFinished && hpBefore - player.Creature.CurrentHp == 11 && player.Relics.Count == relicsBefore + 1 &&
                player.Relics.Any(r => era == "latest" ? r is Anchor : r is Akabeko),
                $"{lang} tea {era}: HP {hpBefore}->{player.Creature.CurrentHp}, relics {relicsBefore}->{player.Relics.Count}, finished={tea.IsFinished}");
            foreach (Player member in run.Players) member.Creature.SetCurrentHpInternal(member.Creature.MaxHp);
        }
        SelectHistoricalRule("EVENT.WUPPY_IN_TROUBLE", "latest");
        var limiting = run.Players.Last();
        foreach (int hp in new[] {1,20,80})
        {
            limiting.Creature.SetCurrentHpInternal(hp);
            var wuppy = await Begin<WuppyInTrouble>(limiting);
            Check(wuppy.IsAllowed(run) && wuppy.CurrentOptions.All(o => !o.IsLocked) &&
                wuppy.DynamicVars.HpLoss.BaseValue == limiting.Creature.CurrentHp * 0.05m, $"{lang} Wuppy HP gate and cautious cost");
        }
        limiting.AddRelicInternal(ModelDb.Relic<Wuppy>().ToMutable(), silent: true);
        Check(!ModelDb.Event<WuppyInTrouble>().IsAllowed(run), $"{lang} Wuppy must exclude a party whose member already has an event pet");
        GD.Print($"PASS native {lang} {run.Players.Count}-player event eligibility, option locks, tea fight second page and Zen Weaver resources");
    }

    private static async Task VerifyHostEventChoices(RunState run, NetHostGameService host, string lang)
    {
        var transport = (EventTestTransport)host.NetHost!;
        var manager = RunManager.Instance;
        var sync = manager.EventSynchronizer;
        var location = new RunLocation(1, null, 0);
        manager.RunLocationTargetedBuffer.OnLocationChanged(location);
        var first = run.Players[0];
        var second = run.Players[1];
        foreach (string era in new[] { "latest", "0.99.1" })
        {
            SelectHistoricalRule("EVENT.MORPHIC_GROVE", era);
            sync.BeginEvent(ModelDb.Event<MorphicGrove>());
            Check(host.Type == NetGameType.Host && sync.Events.Count == 2 && sync.IsShared == (era == "latest"), $"{lang} Morphic host setup {era}");
            Check(sync.Events.All(e => e.CurrentOptions[1].TextKey.EndsWith(".LONER", StringComparison.Ordinal) && !e.CurrentOptions[1].IsLocked), "Both players can choose Loner");
            int a = first.Creature.MaxHp, b = second.Creature.MaxHp;
            transport.Sent.Clear();
            sync.ChooseLocalOption(1);
            await sync.AwaitPendingOptionTasks();
            if (sync.IsShared)
            {
                Check(sync.GetPlayerVote(first) == 1 && sync.GetPlayerVote(second) == null && sync.Events.All(e => !e.IsFinished) &&
                    transport.Sent.Contains(typeof(VotedForSharedEventOptionMessage)) && !transport.Sent.Contains(typeof(SharedEventOptionChosenMessage)),
                    "The host must wait for the second shared vote");
                transport.Receive(new VotedForSharedEventOptionMessage { optionIndex = 1, pageIndex = 0, location = location });
                Check(transport.Sent.Contains(typeof(SharedEventOptionChosenMessage)), "Host did not broadcast the shared result");
            }
            else
            {
                Check(sync.GetEventForPlayer(first).IsFinished && !sync.GetEventForPlayer(second).IsFinished && second.Creature.MaxHp == b &&
                    transport.Sent.Contains(typeof(OptionIndexChosenMessage)) && !transport.Sent.Contains(typeof(VotedForSharedEventOptionMessage)),
                    "Individual event choices must apply to the selecting player immediately");
                transport.Receive(new OptionIndexChosenMessage { type = OptionIndexType.Event, optionIndex = 1, location = location });
            }
            await sync.AwaitPendingOptionTasks();
            Check(sync.Events.All(e => e.IsFinished && e.Description!.LocEntryKey.EndsWith(".LONER.description", StringComparison.Ordinal)) &&
                first.Creature.MaxHp == a + 5 && second.Creature.MaxHp == b + 5, $"{lang} Morphic {era}: both players must receive their own final result once");
        }
        GD.Print($"PASS native {lang} real NetHostGameService received peer votes/choices and broadcast Morphic Grove shared/individual outcomes");
    }
}
