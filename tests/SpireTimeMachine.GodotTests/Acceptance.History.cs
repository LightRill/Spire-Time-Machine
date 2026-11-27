using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using SpireTimeMachine.Core;
using SpireTimeMachine.Engine;
using SpireTimeMachine.Engine.LegacyModels;

public partial class Acceptance
{
    private static void VerifyRecordedBossHistory()
    {
        const string entity = "MONSTER.AEONGLASS";
        var profiles = PatchOrchestrator.Instance.Profiles;
        string previousVersion = profiles.GetSelectedVersionOrLatest(entity);
        string previousLanguage = LocManager.Instance.Language;
        var screen = new NRunHistory();
        var label = new MegaRichTextLabel();
        screen.AddChild(label);
        try
        {
            AccessTools.Field(typeof(NRunHistory), "_deathQuoteLabel").SetValue(screen, label);
            var loadQuote = AccessTools.Method(typeof(NRunHistory), "LoadDeathQuote", [typeof(RunHistory), typeof(ModelId)]);
            ModelId character = ModelDb.GetId<Ironclad>();
            ModelId aeonglass = ModelDb.GetId<Aeonglass>();
            ModelId encounter = ModelDb.GetId<AeonglassBoss>();
            int cases = 0;
            foreach (string lang in new[] { "eng", "zhs" })
            {
                LocManager.Instance.SetLanguage(lang);
                foreach (string version in new[] { "latest", "0.103.2", "0.99.1" })
                {
                    Check(profiles.SetEntityVersion(entity, version) == ProfileMutationStatus.Applied, "Cannot switch the current boss era");
                    foreach (GameMode mode in new[] { GameMode.Standard, GameMode.Dread })
                    foreach (ModelId monster in new[] { aeonglass, ModelDb.GetId<StmLegacyDoor>(),
                        ModelDb.GetId<StmLegacyDoormakerV0991>(), ModelDb.GetId<StmLegacyDoormakerV1032>() })
                    {
                        var history = new RunHistory
                        {
                            GameMode = mode, KilledByEncounter = encounter, Seed = "STM-HISTORY",
                            MapPointHistory = [[new MapPointHistoryEntry { Rooms = [new MapPointRoomHistoryEntry
                                { ModelId = encounter, MonsterIds = [monster] }] }]]
                        };
                        bool legacy = mode == GameMode.Standard && monster != aeonglass;
                        string expectedName = lang == "eng" ? (legacy ? "The Doormaker" : "Aeonglass") : (legacy ? "门扉缔造者" : "永世沙漏");
                        string quote = NRunHistory.GetDeathQuote(history, character, GameOverType.CombatDeath);
                        loadQuote.Invoke(screen, [history, character]);
                        Check(quote == label.Text && quote.Contains(expectedName, StringComparison.Ordinal) && !quote.Contains('{'),
                            $"Incorrect recorded boss quote for {lang}/{version}/{mode}/{monster}: {quote} / {label.Text}");
                        cases++;
                    }
                }
            }
            GD.Print($"PASS native {cases} recorded boss histories, {cases * 2} formatted quotes across both UI entry points");
        }
        finally
        {
            screen.Free();
            profiles.SetEntityVersion(entity, previousVersion);
            LocManager.Instance.SetLanguage(previousLanguage);
        }
    }
}
