using System.Reflection;
using System.Reflection.Emit;
using System.Collections;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MegaCrit.Sts2.Core.Models;
using SpireTimeMachine.Core.Models;

namespace SpireTimeMachine.Tests;

internal static partial class Program
{
    private static void TestArchivedHistoricalTruth(string repoRoot, string patchesDir)
    {
        using var v99 = new ArchivedGameAssembly(repoRoot, "0.99.1", "B7A9895340F9ED5CD11EB5D45B18604ECE41C875F82F45F502B85F6B18D6D1CF");
        using var v103 = new ArchivedGameAssembly(repoRoot, "0.103.2", "554096F7790D340999A37E2239AFF81CED701B58E857EC628DF27C7798F5BF31");
        using var v107 = new ArchivedGameAssembly(repoRoot, "0.107.1", "A1F9E653F1E28E4076558FEE1E60D218619CB7E057B887C6417F62C62C6D7A52");
        using var v111 = new ArchivedGameAssembly(repoRoot, "0.111.1", "3FB1FA1BF0249087B706A5D0F062A60579E2F5B08DF4EE477DDD6F2607F654D5");
        // The player-facing 0.113.0 target is the archived 0.113.1 Steam build.
        using var v113 = new ArchivedGameAssembly(repoRoot, "0.113.1", "62ECBE91093E1FA862DE4329AAC865209DCB297804CAF0F0520D92D8C0B4A9C3");
        using var live = new ArchivedGameAssembly(typeof(CardModel).Assembly);
        var registry = LoadRealRegistry(patchesDir);

        void CheckEntries(ArchivedGameAssembly game, string target, params (string Id, string Model)[] entries)
        {
            foreach (var (id, model) in entries)
            {
                var entry = registry.GetTimeline(id)?.FindByTargetVersion(target)?.Entry;
                Assert(entry != null && game.Model(model).Name == entry.ClassName, $"v{game.Version} {id} must bind the archived {model}.");
                string? expected = id == "CARD.RIP_AND_TEAR" ? null : $"{id}@{target}";
                Assert(entry!.RollbackTo.HandlerId == expected, $"{id}@{target} handler binding");
            }
        }

        CheckEntries(v99, "0.99.1", ("CARD.DISCOVERY", "Cards.Discovery"), ("RELIC.CROSSBOW", "Relics.Crossbow"),
            ("POTION.LIQUID_MEMORIES", "Potions.LiquidMemories"), ("EVENT.ROUND_TEA_PARTY", "Events.RoundTeaParty"), ("CARD.RIP_AND_TEAR", "Cards.RipAndTear"));
        CheckEntries(v103, "0.103.2", ("RELIC.REGALITE", "Relics.Regalite"), ("RELIC.SEAL_OF_GOLD", "Relics.SealOfGold"),
            ("POWER.ARTIFACT_POWER", "Powers.ArtifactPower"), ("POWER.SLIPPERY_POWER", "Powers.SlipperyPower"), ("POWER.SKITTISH_POWER", "Powers.SkittishPower"));
        CheckEntries(v107, "0.107.1", ("CARD.FORGOTTEN_RITUAL", "Cards.ForgottenRitual"), ("RELIC.SAND_CASTLE", "Relics.SandCastle"),
            ("EVENT.DARV", "Events.Darv"), ("RELIC.JEWELED_MASK", "Relics.JeweledMask"), ("CARD.SCRAPE", "Cards.Scrape"), ("POWER.DOOM_POWER", "Powers.DoomPower"));
        CheckEntries(v111, "0.111.1", ("RELIC.POWER_CELL", "Relics.PowerCell"), ("RELIC.RINGING_TRIANGLE", "Relics.RingingTriangle"));
        CheckEntries(v113, "0.113.0", ("CARD.QUIETUS", "Cards.Quietus"), ("MONSTER.EXOSKELETON", "Monsters.Exoskeleton"));

        const string exo = "MONSTER.EXOSKELETON";
        foreach (var (game, era) in new[] { (v107, "0.107.1"), (v113, "0.113.0") })
        {
            var entry = registry.GetTimeline(exo)!.FindByTargetVersion(era)!.Entry;
            Assert(entry.Tier == RollbackTier.BehaviorPatch && entry.RollbackTo.HandlerId == exo + "@0.113.0", $"Exoskeleton {era} cap binding");
            foreach (string lang in new[] { "eng", "zhs" })
            {
                string path = Path.Combine(repoRoot, ".tools", "archive", "v" + game.Version, "localization", lang, "powers.json");
                using var powers = JsonDocument.Parse(File.ReadAllText(path));
                foreach (string key in new[] { "HARD_TO_KILL_POWER.description", "HARD_TO_KILL_POWER.smartDescription" })
                    Assert(entry.RollbackTo.LocOverrides![lang]["powers/" + key] == powers.RootElement.GetProperty(key).GetString(),
                        $"Exoskeleton {era}/{lang} must use the archived {key}");
            }
        }
        foreach (var (pin, era) in new[] { ("0.99.1", "0.107.1"), ("0.103.2", "0.107.1"), ("0.107.1", "0.107.1"), ("0.111.1", "0.113.0"), ("0.113.0", "0.113.0") })
            Assert(registry.BuildPresetPinToVersion(pin)[exo] == era, $"Exoskeleton pin {pin} must resolve to {era}");
        Assert(!registry.BuildPresetPinToVersion("0.114.0").ContainsKey(exo), "Live pin selected historical Exoskeleton");
        var earlyHp = registry.GetTimeline(exo)!.FindByTargetVersion("0.107.1")!.Entry.RollbackTo.Monster!;
        foreach (var (getter, hp) in new[] { ("get_MinInitialHp", earlyHp.MinInitialHp!), ("get_MaxInitialHp", earlyHp.MaxInitialHp!) })
            Assert(v107.Body("Monsters.Exoskeleton", getter).Integers.SequenceEqual([v107.EnumValue("Ascension.AscensionLevel", hp.AscensionLevel!), hp.Ascension!.Value, hp.Base]),
                $"Exoskeleton 0.107.1 {getter} must reproduce both archived HP bounds");

        // D11. The old grants only changed EnergyCost. The following build also resets StarCost.
        foreach (var (model, hook) in new[] { ("Cards.Discovery", "OnPlay"), ("Relics.Crossbow", "AfterSideTurnStart"), ("Potions.LiquidMemories", "OnUse") })
        {
            var oldGrant = v99.Body(model, hook);
            Assert(oldGrant.HasConstantArguments("SetThisTurnOrUntilPlayed", 0, 0) && !oldGrant.Has("SetToFreeThisTurn"), $"0.99.1 {model} energy-only grant");
            Assert(v103.Body(model, hook).Has("SetToFreeThisTurn"), $"0.103.2 {model} free grant");
        }
        var free = v103.Body("CardModel", "SetToFreeThisTurn");
        Assert(free.HasConstantArguments("SetThisTurnOrUntilPlayed", 0, 0) && free.HasConstantArguments("SetStarCostThisTurn", 0), "0.103.2 free grant must also clear star cost.");
        Assert(!v99.Declares("Events.RoundTeaParty", "IsAllowed") && v103.Body("Events.RoundTeaParty", "IsAllowed").Has("All") &&
            v103.Predicates("Events.RoundTeaParty", "IsAllowed").Any(p => p.Has("get_CurrentHp") && p.Integers.Contains(12)), "Tea Party acquired the all-players 12 HP gate.");

        // D10. Rarity is the third constructor argument. Membership of the event pool is independent.
        string rarity = registry.GetTimeline("CARD.RIP_AND_TEAR")!.FindByTargetVersion("0.99.1")!.Entry.RollbackTo.Card!.Rarity!;
        Assert(rarity == "Uncommon", "Rip and Tear 0.99.1 stored rarity");
        foreach (var (game, rarityName) in new[] { (v99, rarity), (v103, "Event") })
        {
            var ctor = game.Body("Cards.RipAndTear", ".ctor");
            Assert(ctor.Integers.ElementAt(2) == game.EnumValue("Cards.CardRarity", rarityName) &&
                game.Body("CardPools.EventCardPool", "GenerateAllCards").CallsGeneric("Card", "RipAndTear"),
                $"v{game.Version} Rip and Tear must have {rarityName} constructor rarity and event pool membership.");
        }

        // D05. Equal low/high values still carry a distinct ascension threshold in the old IL.
        var nibbit = registry.GetTimeline("MONSTER.NIBBIT")!.FindByTargetVersion("0.99.1")!.Entry.RollbackTo.Monster!.IntProperties!["SliceBlock"];
        var slice = v99.Body("Monsters.Nibbit", "get_SliceBlock");
        Assert(nibbit.AscensionLevel == "DeadlyEnemies" && nibbit.Base == 5 && nibbit.Ascension == 5 && slice.Has("GetValueIfAscension") &&
            slice.Integers.SequenceEqual([v99.EnumValue("Ascension.AscensionLevel", nibbit.AscensionLevel), nibbit.Ascension.Value, nibbit.Base]), "Nibbit historical SliceBlock threshold and both values");
        var waterfall = registry.GetTimeline("MONSTER.WATERFALL_GIANT")!.FindByTargetVersion("0.99.1")!.Entry.RollbackTo.Monster!.IntProperties!["SiphonHeal"];
        Assert(waterfall.Base == 15 && waterfall.Ascension == 15 && new[] { v99, v103 }.All(game =>
            game.Body("Monsters.WaterfallGiant", "get_SiphonHeal").Integers.SequenceEqual([15])), "Waterfall Giant healed a constant 15 on both sides of 0.103.2.");

        // D04. Removing the energy discount and improving the damage upgrade have opposite directions.
        var melodic = registry.GetTimeline("CARD.MELODIC_SHOT")!.FindByTargetVersion("0.113.0")!;
        var oldUpgrade = v113.Body("Cards.MelodicShot", "OnUpgrade");
        var newUpgrade = live.Body("Cards.MelodicShot", "OnUpgrade");
        Assert(oldUpgrade.Has("UpgradeBy") && oldUpgrade.Integers.Contains(-1) && oldUpgrade.Has("get_Damage") &&
            oldUpgrade.Has("One") && oldUpgrade.Has("UpgradeValueBy"), "0.113.1 Melodic Shot upgrade must give -1 energy and +1 damage.");
        Assert(!newUpgrade.Has("UpgradeBy") && newUpgrade.Has("get_Damage") && newUpgrade.Integers.Contains(2) && newUpgrade.Has("UpgradeValueBy") &&
            melodic.Entry.RollbackTo.Card!.UpgradeEnergyCostBy == -1 && melodic.Entry.RollbackTo.Card.UpgradeDeltas!["Damage"] == 1 &&
            melodic.Directions == ChangeDirection.MixedLeansNerf, "Live Melodic Shot gains +2 damage without the discount; its combined direction is MixedLeansNerf.");

        VerifyArchivedRelicTransitions(v99, v103, v107, v111, v113);
        VerifyArchivedCombatTransitions(v99, v103, v107, v111, v113, live);
        Console.WriteLine("  ARCHIVE_TRUTH_OK: 20 added entries, 5 SHA-256-verified historical Steam assemblies and the installed game");
    }

    private static void VerifyArchivedRelicTransitions(ArchivedGameAssembly v99, ArchivedGameAssembly v103,
        ArchivedGameAssembly v107, ArchivedGameAssembly v111, ArchivedGameAssembly v113)
    {
        // D09. Preserve the older color restriction, then card ownership, then creator ownership.
        var color = v99.Body("Relics.Regalite", "AfterCardEnteredCombat");
        var owner = v103.Body("Relics.Regalite", "AfterCardEnteredCombat");
        var creator = v107.Body("Relics.Regalite", "AfterCardGeneratedForCombat");
        Assert(color.Has("get_IsColorless") && color.Has("get_Owner") && owner.Has("get_Owner") && !owner.Has("get_IsColorless") &&
            creator.Has("creator") && creator.Has("GainBlock") && !v107.Declares("Relics.Regalite", "AfterCardEnteredCombat"), "Regalite colorless, owner and creator eras");

        // D03. Pool membership is read from the concrete generic relic factory calls.
        Assert(v107.Body("Events.Orobas", "get_OptionPool1").CallsGeneric("RelicOption", "SandCastle") &&
            v111.Body("Events.Orobas", "get_OptionPool2").CallsGeneric("RelicOption", "SandCastle"), "Orobas moved Sand Castle from pool one to two.");
        static string[] DarvGroups(ArchivedGameAssembly game)
        {
            var group = new List<string>();
            var groups = new List<string>();
            foreach (var instruction in game.Body("Events.Darv", ".cctor").Code)
            {
                if (instruction.operand is MethodInfo { IsGenericMethod: true, Name: "Relic" } relic)
                    group.Add(relic.GetGenericArguments().Single().Name);
                if (instruction.operand is ConstructorInfo { DeclaringType.Name: "ValidRelicSet" })
                {
                    groups.Add(string.Join("+", group));
                    group.Clear();
                }
            }
            return groups.ToArray();
        }
        var oldGroups = DarvGroups(v107);
        var newGroups = DarvGroups(v111);
        Assert(oldGroups.Contains("Ectoplasm+Sozu") && oldGroups.Contains("PhilosophersStone+VelvetChoker") &&
            new[] { "Ectoplasm", "Sozu", "PhilosophersStone", "VelvetChoker" }.All(newGroups.Contains), "Darv split both pairs into individual relic sets.");
        var oldActs = v107.Predicates("Events.Darv", ".cctor").Where(p => p.Has("get_CurrentActIndex") && p.Code.Any(i => i.opcode == OpCodes.Ceq));
        Assert(oldActs.Any(p => p.Integers.Contains(1)) && oldActs.Any(p => p.Integers.Contains(2)), "Darv historically required exact act indices one and two.");
        Assert(!v107.Predicates("Relics.JeweledMask", "BeforeHandDraw").Any(p => p.Has("get_Keywords")) &&
            v111.Predicates("Relics.JeweledMask", "BeforeHandDraw").Any(p => p.Has("get_Keywords") &&
                p.Integers.Contains(v111.EnumValue("Cards.CardKeyword", "Innate"))), "Jeweled Mask acquired the Innate preference.");

        // D07d. Pool positions and the independent change to the gold cost come from different transitions.
        Assert(v103.Body("Events.Tezcatara", "get_OptionPool2").CallsGeneric("RelicOption", "SealOfGold") &&
            v107.Body("Events.Tezcatara", "get_OptionPool3").CallsGeneric("RelicOption", "SealOfGold") &&
            new[] { v103, v107 }.All(a => a.Body("Events.Tezcatara", "get_OptionPool3").CallsGeneric("RelicOption", "PumpkinCandle")),
            "Seal of Gold used to be in a different pool from Pumpkin Candle.");
        foreach (var (version, cost) in new[] { (v103, 5), (v107, 5), (v111, 3) })
            Assert(version.Body("Relics.SealOfGold", "get_CanonicalVars").Integers.Contains(cost), $"Seal of Gold v{version.Version} gold cost {cost}");

        // D07b. First-turn draw selection and flush cancellation use different mutable game state.
        var oldDraw = v111.Body("Relics.PowerCell", "BeforeSideTurnStart");
        var newDraw = v113.Body("Relics.PowerCell", "BeforeSideTurnStart");
        Assert(oldDraw.Count("StableShuffle") == 1 && !oldDraw.Has("Concat") && newDraw.Count("StableShuffle") == 2 && newDraw.Has("Concat"),
            "Power Cell changed from one shuffle to two ordered shuffles.");
        var flush = v111.Body("Relics.RingingTriangle", "ShouldFlush");
        Assert(flush.Has("get_TurnNumber") && flush.Integers.Contains(1) && flush.Code.Any(i => i.opcode == OpCodes.Cgt) &&
            !v113.Declares("Relics.RingingTriangle", "ShouldFlush") &&
            v113.Body("Relics.RingingTriangle", "AfterRoomEntered").CallsGeneric("Apply", "RetainHandPower"), "Ringing Triangle changed first-turn flush cancellation into a power.");
    }

    private static void VerifyArchivedCombatTransitions(ArchivedGameAssembly v99, ArchivedGameAssembly v103,
        ArchivedGameAssembly v107, ArchivedGameAssembly v111, ArchivedGameAssembly v113, ArchivedGameAssembly live)
    {
        // D08. The historical predicate inspected the card owner; later the actor replaced it.
        const string ritual = "Cards.ForgottenRitual";
        foreach (var game in new[] { v99, v103, v107 })
            Assert(game.Body(ritual, "OnPlay").Has("get_WasCardExhaustedThisTurn") &&
                game.Predicates(ritual, "get_WasCardExhaustedThisTurn").Any(p => p.Has("get_Card") && p.Has("get_Owner")),
                $"Forgotten Ritual v{game.Version} needs an exhausted card owned by this player.");
        Assert(!v111.Declares(ritual, "get_WasCardExhaustedThisTurn") && v111.Body(ritual, "OnPlay").Has("GainEnergy") &&
            v113.Predicates(ritual, "get_WasCardExhaustedThisTurn").Any(p => p.Has("get_Actor")), "Forgotten Ritual unconditional and actor-based eras");

        // D07c. Extract the actual argument to GetWithModifiers in the discard predicate.
        foreach (var (game, flag) in new[] { (v107, "Local"), (v111, "All") })
        {
            var predicate = game.Predicates("Cards.Scrape", "OnPlay").Single(p => p.Has("GetWithModifiers"));
            Assert(predicate.HasConstantArguments("GetWithModifiers", game.EnumValue("Cards.CostModifiers", flag)), $"Scrape v{game.Version} checks {flag} cost modifiers.");
        }
        // D06. The old kill hook ran before either side ended its turn.
        const string doom = "Powers.DoomPower";
        Assert(v107.Body(doom, "BeforeSideTurnEnd").Has("DoomKill") && !v107.Declares(doom, "AfterSideTurnEnd") &&
            v111.Body(doom, "BeforeSideTurnEnd").Has("DoomKill") && v111.Body(doom, "AfterSideTurnEnd").Has("DoomKill"), "Doom split before/after end-of-turn killing in 0.111.1.");

        // D07e. The shared historical power scaler used a special branch for two of these three powers.
        const string scaler = "Singleton.MultiplayerScalingModel";
        var scaling = v103.Body(scaler, "ModifyPowerAmountGiven");
        Assert(scaling.Has("get_IsPrimaryEnemy") && scaling.Has("get_IsSecondaryEnemy") && scaling.Has("get_ShouldScaleInMultiplayer") &&
            scaling.Has("ArtifactPower") && scaling.Has("SlipperyPower") && !scaling.Has("SkittishPower") && scaling.Has("GetMultiplayerScaling"),
            "The historical enemy scaling branch separated Artifact/Slippery from Skittish.");
        VerifyArchivedPowerAmounts(v103);
        foreach (string power in new[] { "ArtifactPower", "SlipperyPower", "SkittishPower" })
            Assert(v103.Body("Powers." + power, "get_ShouldScaleInMultiplayer").Integers.SequenceEqual([1]) &&
                v107.Declares("Powers." + power, "GetScaledAmountForMultiplayer"), $"0.107.1 gave {power} its own scaling formula.");

        // D02 and D07a. Both old hooks disappeared from the current game.
        var shot = v113.Body("Powers.QuietusPower", "AfterArrowShot");
        Assert(shot.Has("get_Creature") && shot.Has("get_Owner") && shot.Has("set_DestroyAfterImpaled") && !live.Declares("Powers.QuietusPower", "AfterArrowShot"),
            "Quietus marked the shooter's arrow for destruction after impaling.");
        const string cap = "Powers.HardToKillPower";
        foreach (var game in new[] { v107, v113 })
        {
            var applied = game.Body("Monsters.Exoskeleton", "AfterAddedToRoom");
            Assert(applied.CallsGeneric("Apply", "HardToKillPower") && applied.Integers.Contains(9) &&
                game.Body(cap, "ModifyDamageCap").Has("get_Amount"), $"v{game.Version} Exoskeleton capped damage before Block.");
        }
        Assert(!live.Declares(cap, "ModifyDamageCap") && live.Body(cap, "ModifyHpLostBeforeOstyLate").Has("get_Amount"),
            "Live Exoskeleton caps HP loss after Block.");
    }

    private static void VerifyArchivedPowerAmounts(ArchivedGameAssembly game)
    {
        // Only the state actually read by the 0.103.2 method is supplied, avoiding game singletons and saves.
        const string model = "Singleton.MultiplayerScalingModel";
        var scaling = game.Method(model, "ModifyPowerAmountGiven");
        var initialize = game.Method(model, "Initialize");
        var combatEntered = game.Method(model, "OnCombatEntered");
        object scaler = RuntimeHelpers.GetUninitializedObject(game.Model(model));
        object run = RuntimeHelpers.GetUninitializedObject(initialize.GetParameters()[0].ParameterType);
        object combat = RuntimeHelpers.GetUninitializedObject(combatEntered.GetParameters()[0].ParameterType);
        initialize.Invoke(scaler, [run]);
        combatEntered.Invoke(scaler, [combat]);
        static FieldInfo Field(object item, string name) =>
            item.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance) ?? throw new MissingFieldException(item.GetType().FullName, name);
        static IList CreateList(object item, string name)
        {
            var field = Field(item, name);
            var list = (IList)Activator.CreateInstance(field.FieldType)!;
            field.SetValue(item, list);
            return list;
        }
        var players = CreateList(run, "_players");
        object creature = RuntimeHelpers.GetUninitializedObject(scaling.GetParameters()[3].ParameterType);
        CreateList(creature, "_powers");
        var side = Field(creature, "<Side>k__BackingField");
        var boss = RuntimeHelpers.GetUninitializedObject(game.Model("Encounters.DoormakerBoss"));
        foreach (string powerName in new[] { "ArtifactPower", "SlipperyPower", "SkittishPower" })
        {
            var power = RuntimeHelpers.GetUninitializedObject(game.Model("Powers." + powerName));
            foreach (var (act, encounter, coefficient) in new[] { (0, (object?)null, 1.1m), (1, null, 1.2m), (2, null, 1.2m), (2, boss, 1.3m) })
            {
                Field(run, "_currentActIndex").SetValue(run, act);
                Field(combat, "_encounter").SetValue(combat, encounter);
                foreach (int count in new[] { 1, 2, 4 })
                {
                    players.Clear();
                    for (int i = 0; i < count; i++) players.Add(null);
                    side.SetValue(creature, Enum.Parse(side.FieldType, "Enemy"));
                    decimal expected = count == 1 ? 2m : powerName == "SkittishPower" ? 2m * count * coefficient : 2m * (2 * count - 1);
                    decimal ReadAmount() => (decimal)scaling.Invoke(scaler, [power, creature, 2m, creature, null])!;
                    Assert(ReadAmount() == expected, $"Archived {powerName}, {count} players, act {act + 1}, boss {encounter != null}: expected {expected}");
                    side.SetValue(creature, Enum.Parse(side.FieldType, "Player"));
                    Assert(ReadAmount() == 2m, $"Archived {powerName} must leave player-side applications unchanged.");
                }
            }
        }
    }
}
