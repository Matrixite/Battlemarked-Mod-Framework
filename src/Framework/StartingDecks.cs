using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace Battlemarked.ModFramework;

// The native fresh character-sheet and recorded hero paths create a Piece
// before publishing its inventory. Only replace that new piece's hand, never an existing board piece,
// resume, transform record, or global card definition.
internal static class StartingDecks
{
    private const int MaxCatalog = 8192, MaxBackpack = 512;
    private static ModuleContext ctx;
    private static StartingDeckStore store;
    private static int mainThread;
    private static Type spawnIteratorType, appType, stateType, roomType, registryType, cardType, cardIdType, cardStateType, inventoryType, handType, pieceType;
    private static ConstructorInfo inventoryCtor, cardIdCtor;
    private static MethodInfo inventorySetter, addToHand, addExisting, nextCardId, lookup;
    private static MethodInfo loadedAssetsGetter, startupCardRegistryGetter;
    private static Il2CppObjectBase freshApp, freshRoom, freshState, recordingSpawner, firstBoard;
    private sealed class SpawnTicket
    {
        internal Il2CppObjectBase Iterator, Spawner;
    }
    private static readonly Dictionary<IntPtr, SpawnTicket> spawnTickets = new();
    private static bool initialClosed;
    private static string freshSession, firstStage;
    private static readonly Dictionary<string, StartingDeckAssignment> choices = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, StartingDeckAssignment> applied = new(StringComparer.Ordinal);
    private static readonly HashSet<string> scopeDiagnostics = new(StringComparer.Ordinal);
    private static readonly List<StartingDeckCard> catalog = new();
    private static readonly List<HeroStartingForms.Choice> heroes = new();
    private static readonly List<StartingDeckCard> draft = new();
    private static string selected, filter = "";
    private static int catalogPage, deckPage;
    private static bool refreshed, lastMenuActive, refreshPending, startupRegistryObserved;
    private static long lastMenuGeneration;
    private static DateTime nextRefresh;
    internal static string Status { get; private set; } = "Starting Decks unavailable.";
    private static bool Bound => ctx != null && Plugin.Instance?.VerifiedGame == true &&
        Environment.CurrentManagedThreadId == mainThread;
    private static bool Enabled => Bound && Plugin.Instance?.StartingDecksEnabled == true;

    private static Type Load(string asm, string type) => Assembly.Load(new AssemblyName(asm)).GetType(type, true);
    private static Type Model(string name) => Load("Jade.GameModel", "Jade.GameModel." + name);
    private static Type Logic(string name) => Load("GameLogic", "Jade.GameLogic." + name);
    private static Type Definition(string name) => Load("GameDefinitions", "Jade.GameDefinitions." + name);
    private static object Get(object target, string name) => DebugWorkspace.ReadMember(target, name);
    private static object Call(object target, string name) => DebugWorkspace.Call(target, name);
    private static bool SameNative(object a, object b) => a is Il2CppObjectBase x && b is Il2CppObjectBase y &&
        x.Pointer != IntPtr.Zero && x.Pointer == y.Pointer;
    private static Il2CppObjectBase Cast(object value, Type type)
    {
        if (value is not Il2CppObjectBase native || native.Pointer == IntPtr.Zero) return null;
        if (type.IsInstanceOfType(native)) return native;
        var cast = LevelEditor.FindCast(type).Invoke(native, null) as Il2CppObjectBase;
        return cast != null && cast.Pointer == native.Pointer && type.IsInstanceOfType(cast) ? cast : null;
    }
    private static MethodInfo Exact(Type type, string name, Type result, params Type[] args)
    {
        var m = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, args, null);
        if (m == null || m.IsAbstract || m.ContainsGenericParameters || m.ReturnType != result)
            throw new InvalidOperationException("Starting Decks binding missing: " + type.Name + "." + name);
        return m;
    }
    private static HarmonyMethod Hook(string name) => new(typeof(StartingDecks).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));

    internal static void Attach(ModuleContext context)
    {
        Stop();
        try
        {
            mainThread = Environment.CurrentManagedThreadId;
            stateType = Model("GameState");
            roomType = Load("Jade.Networking", "Jade.Networking.LocalNetworkRoom");
            var roomInterface = Load("Jade.Networking", "Jade.Networking.INetworkRoom");
            var app = appType = Load("Jade.Application", "Jade.Application.AppStatePlaying");
            var spawner = Logic("PieceSpawner");
            pieceType = Model("Piece");
            registryType = Definition("CardRegistry"); cardType = Definition("CardDefinition");
            cardIdType = Model("CardTypeId"); cardStateType = Model("CardState");
            inventoryType = Model("Inventory"); handType = Model("CardInventory");
            cardIdCtor = cardIdType.GetConstructor(new[] { typeof(string), typeof(string) });
            inventoryCtor = inventoryType.GetConstructor(new[] { Model("Stat") });
            inventorySetter = pieceType.GetProperty("inventory")?.GetSetMethod(true);
            if (cardIdCtor == null || inventoryCtor == null || inventorySetter == null ||
                inventorySetter.ReturnType != typeof(void) || inventorySetter.GetParameters().Length != 1 ||
                inventorySetter.GetParameters()[0].ParameterType != inventoryType)
                throw new InvalidOperationException("Native card/inventory constructors unavailable.");
            addToHand = Exact(handType, "TryAdd", typeof(bool), cardIdType, typeof(int), typeof(bool), cardStateType.MakeByRefType());
            addExisting = Exact(handType, "TryAdd", typeof(bool), cardStateType);
            nextCardId = Exact(stateType, "GenerateNewCardInstanceId", typeof(int));
            lookup = Exact(registryType, "GetCardDefinition", cardType, cardIdType);
            Exact(app, "get_NetworkRoom", roomInterface);
            Exact(roomType, "get_NumPlayers", typeof(int));
            Exact(roomType, "IsConnected", typeof(bool)); Exact(roomType, "IsHost", typeof(bool));
            var exit = Exact(app, "Exit", typeof(Il2CppSystem.Collections.IEnumerator));
            MethodInfo start = null, resume = null, recorded = null;
            foreach (var method in app.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (method.IsAbstract || method.ContainsGenericParameters || method.ReturnType != app) continue;
                var p = method.GetParameters();
                // GameMode keeps the Jade.GameModel namespace but is defined in
                // SharedTypes.dll. Bind from the actual native method instead of
                // guessing its assembly from the namespace.
                if (method.Name == "StartNewCampaign" && p.Length == 2 && p[0].ParameterType.IsEnum &&
                    p[0].ParameterType.FullName == "Jade.GameModel.GameMode" && p[1].ParameterType == typeof(int))
                {
                    if (start != null) throw new InvalidOperationException("Ambiguous fresh campaign binding.");
                    start = method;
                }
                if (method.Name != "JoinExistingCampaign") continue;
                if (p.Length != 4 || p[0].ParameterType != stateType || !p[1].ParameterType.IsEnum) continue;
                if (resume != null) throw new InvalidOperationException("Ambiguous campaign resume binding.");
                resume = method;
            }
            var spawnData = Model("SpawnData");
            foreach (var method in spawner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (method.Name != "SpawnRecordedPlayerPieces" || method.ReturnType != typeof(void)) continue;
                var p = method.GetParameters();
                if (p.Length != 1 || !p[0].ParameterType.IsGenericType ||
                    p[0].ParameterType.GetGenericArguments().Length != 1 || p[0].ParameterType.GetGenericArguments()[0] != spawnData) continue;
                if (recorded != null) throw new InvalidOperationException("Ambiguous recorded hero spawn binding.");
                recorded = method;
            }
            if (start == null || resume == null || recorded == null) throw new InvalidOperationException("Fresh hero record path unavailable.");
            // Native fresh-campaign init delegate creates the GameState and
            // calls this ordinary method before RequestToParticipate. Unlike
            // the RequestHandlerSelectHero constructor, it has a native body
            // that can be detoured by the IL2CPP Harmony backend.
            var setup = Exact(app, "SetupDependendencies", typeof(void), stateType);
            var spawn = Exact(spawner, "SpawnPieceInternal", pieceType, spawnData, typeof(int));
            // Normal heroes do not use SpawnRecordedPlayerPieces: the native
            // character-sheet processor returns a Result containing the actual
            // SpawnPieces iterator. Bind that precise coroutine, not all board
            // spawn work or an unrelated recorded-/respawn path.
            var processor = Logic("SpawnHeroPieceForPlayers");
            var resultType = Logic("IStateProcessor").GetNestedType("Result", BindingFlags.Public | BindingFlags.NonPublic);
            if (resultType == null || !typeof(Il2CppObjectBase).IsAssignableFrom(resultType))
                throw new InvalidOperationException("Native character spawn result unavailable.");
            var freshSpawn = Exact(processor, "TrySpawnCharacterSheets", resultType, Model("Player"));
            Exact(resultType, "get_IsStateChanged", typeof(bool));
            Exact(resultType, "get_Enumerator", typeof(Il2CppSystem.Collections.IEnumerator));
            Type machine = null;
            foreach (var nested in spawner.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!nested.Name.Contains("SpawnPieces", StringComparison.Ordinal) ||
                    !nested.Name.EndsWith("d__28", StringComparison.Ordinal)) continue;
                if (machine != null) throw new InvalidOperationException("Ambiguous native SpawnPieces coroutine.");
                machine = nested;
            }
            if (machine == null || !typeof(Il2CppObjectBase).IsAssignableFrom(machine))
                throw new InvalidOperationException("Native SpawnPieces coroutine unavailable.");
            spawnIteratorType = machine;
            var move = Exact(machine, "MoveNext", typeof(bool));
            var turnStart = Exact(Logic("AutoStartTurnQueueWhenPlayerPieceExists"), "StartGame", typeof(Il2CppSystem.Collections.IEnumerator));
            Exact(Model("TurnQueue"), "get_TurnsHaveStarted", typeof(bool));
            store = new StartingDeckStore(Path.Combine(context.DataDirectory, "starting-decks.json"));
            // Fail closed until every required hook has been installed.
            context.Patches.Patch(resume, prefix: Hook(nameof(ClearCampaign)));
            context.Patches.Patch(exit, prefix: Hook(nameof(ClearCampaign)));
            context.Patches.Patch(start, postfix: Hook(nameof(CaptureNewCampaign)));
            context.Patches.Patch(setup, prefix: Hook(nameof(CaptureSetupState)));
            context.Patches.Patch(recorded, prefix: Hook(nameof(BeginRecordedSpawn)), finalizer: Hook(nameof(EndRecordedSpawn)));
            context.Patches.Patch(freshSpawn, postfix: Hook(nameof(CaptureCharacterSpawn)));
            context.Patches.Patch(move, prefix: Hook(nameof(BeginCharacterSpawn)),
                postfix: Hook(nameof(CompleteCharacterSpawn)), finalizer: Hook(nameof(EndCharacterSpawn)));
            context.Patches.Patch(turnStart, prefix: Hook(nameof(BeforeNativeFirstTurn)));
            context.Patches.Patch(spawn, postfix: Hook(nameof(ApplySpawnDeck)));
            ctx = context;
            // The startup loading state owns the completed Assets record used
            // throughout the application, including before opening a campaign.
            // Capture the actual registry, not a new/private test registry.
            try
            {
                var loading = Load("Jade.Application", "Jade.Application.AppStateLoadingGame");
                var assets = Load("Jade.Application", "Jade.Application.AppStateLoadingGame+Assets");
                loadedAssetsGetter = Exact(loading, "get_LoadedAssets", assets);
                startupCardRegistryGetter = Exact(assets, "get_CardRegistry", registryType);
                var leaveLoading = Exact(loading, "Exit", typeof(Il2CppSystem.Collections.IEnumerator));
                // Exit reads the completed record even if native setter calls
                // were inlined by IL2CPP. The setter is a second capture path.
                context.Patches.Patch(leaveLoading, prefix: Hook(nameof(CaptureStartupCatalog)));
                var setAssets = Exact(loading, "set_LoadedAssets", typeof(void), assets);
                context.Patches.Patch(setAssets, postfix: Hook(nameof(CaptureLoadedAssets)));
                context.Log.LogInfo("BMF Starting Decks: startup card registry hooks attached.");
            }
            catch (Exception ex) { context.Log.LogWarning("BMF Starting Decks startup catalog: " + ex.GetBaseException().Message); }
            Status = "Choose a saved hero and build a deck for the next new adventure.";
            context.Log.LogInfo("BMF Starting Decks: native fresh character-sheet coroutine, recorded hero, first-turn and SetupDependendencies hooks attached; GameMode from " +
                start.GetParameters()[0].ParameterType.Assembly.GetName().Name + ".");
        }
        catch (Exception ex)
        {
            Stop();
            Status = "Starting Decks unavailable: " + ex.GetBaseException().Message;
            context.Log.LogWarning("BMF " + Status);
        }
    }

    internal static void Stop()
    {
        ClearCampaign();
        ctx = null; store = null; refreshPending = startupRegistryObserved = false;
        catalog.Clear(); heroes.Clear(); draft.Clear(); selected = null; refreshed = lastMenuActive = false;
        lastMenuGeneration = -1; nextRefresh = DateTime.MinValue; loadedAssetsGetter = startupCardRegistryGetter = null;
        filter = ""; catalogPage = deckPage = 0;
        Status = "Starting Decks unavailable.";
    }
    private static void ClearCampaign()
    {
        freshApp = freshRoom = freshState = recordingSpawner = firstBoard = null;
        spawnTickets.Clear();
        initialClosed = false; freshSession = firstStage = null;
        choices.Clear(); applied.Clear(); scopeDiagnostics.Clear();
    }
    internal static void Disable() { refreshPending = false; ClearCampaign(); initialClosed = true; }

    private static void CaptureNewCampaign(object __instance, int __1)
    {
        if (!Bound) return;
        ClearCampaign();
        if (!Enabled) return;
        if (__1 != 1)
        {
            Report("New campaign skipped: expected one local player, got " + __1 + ".", true);
            return;
        }
        try
        {
            freshApp = Cast(__instance, appType);
            freshRoom = Cast(Call(__instance, "get_NetworkRoom"), roomType);
            if (freshApp == null || freshRoom == null)
            {
                ClearCampaign();
                Report("New campaign skipped: native local playing state/room unavailable.", true);
                return;
            }
            // Snapshot preferences before the new adventure. Edits made in
            // that adventure affect the next one, not an already chosen deck.
            foreach (var item in store.List()) choices.Add(item.CharacterKey, item);
            Report("Starting Decks: new local campaign captured (" + choices.Count + " saved decks). Waiting for native state setup.");
        }
        catch (Exception ex) { ClearCampaign(); Report(ex.GetBaseException().Message, true); }
    }

    private static void CaptureSetupState(object __instance, object __0)
    {
        if (!Enabled || freshApp == null || choices.Count == 0 || initialClosed) return;
        try
        {
            if (!SameNative(__instance, freshApp)) return;
            var room = Cast(Call(__instance, "get_NetworkRoom"), roomType);
            var state = Cast(__0, stateType);
            if (!SameNative(room, freshRoom) || state == null)
            {
                ClearCampaign();
                Report("Native state setup rejected: fresh local room/state changed.", true);
                return;
            }
            // SetupDependendencies receives the actual new state passed to
            // RoomSession.CreateNew; it precedes the first participation.
            // A resumed session never arms freshApp.
            if (freshState != null)
            {
                if (!SameNative(freshState, state))
                {
                    ClearCampaign();
                    Report("Native state setup rejected: state replaced.", true);
                }
                return;
            }
            if (Get(state, "state")?.ToString() != "InitialState")
            {
                ClearCampaign();
                Report("Native state setup rejected: not a new initial game.", true);
                return;
            }
            freshState = state;
            var session = Get(state, "sessionId") as string;
            freshSession = string.IsNullOrWhiteSpace(session) ? null : session;
            Report("Native fresh campaign state captured through SetupDependendencies.");
        }
        catch (Exception ex) { ClearCampaign(); Report("Native state setup: " + ex.GetBaseException().Message, true); }
    }
    private static void CaptureStartupCatalog(object __instance)
    {
        if (!Bound) return;
        try { CaptureLoadedAssets(loadedAssetsGetter.Invoke(__instance, null)); }
        catch (Exception ex) { ctx.Log.LogWarning("BMF Starting Decks startup catalog: " + ex.GetBaseException().Message); }
    }
    private static void CaptureLoadedAssets(object __0)
    {
        if (!Bound || __0 == null) return;
        try
        {
            var registry = startupCardRegistryGetter.Invoke(__0, null);
            if (registry is Il2CppObjectBase native && native.Pointer != IntPtr.Zero &&
                registryType.IsInstanceOfType(native) && !startupRegistryObserved)
            {
                // Observe readiness only. Do not retain a native registry
                // or walk its generic dictionaries/enumerators later.
                startupRegistryObserved = true;
                refreshed = false;
                ctx.Log.LogInfo("BMF Starting Decks: game startup card registry available before campaign.");
            }
        }
        catch (Exception ex) { ctx.Log.LogWarning("BMF Starting Decks loaded assets: " + ex.GetBaseException().Message); }
    }

    private static bool MatchLocalState(object state) => TryMatchLocalState(state, out _);

    private static bool TryMatchLocalState(object state, out string reason)
    {
        reason = "feature disabled or unverified";
        if (!Enabled) return false;
        reason = "native fresh state not captured";
        if (freshState == null) return false;
        reason = "spawner state differs from fresh game state";
        if (!SameNative(state, freshState)) return false;
        reason = "native local room unavailable";
        if (freshApp == null || freshRoom == null ||
            !SameNative(Cast(Call(freshApp, "get_NetworkRoom"), roomType), freshRoom)) return false;
        reason = "not a connected one-player local host";
        if (Call(freshRoom, "get_NumPlayers") is not int count || count != 1 ||
            Call(freshRoom, "IsConnected") is not bool connected || !connected ||
            Call(freshRoom, "IsHost") is not bool host || !host) return false;
        reason = "game state is not local solo";
        if (Call(state, "IsInMultiplayerContext") is not bool multiplayer || multiplayer ||
            Call(Get(state, "players"), "get_Count") is not int players || players != 1 ||
            Call(Get(state, "offlinePlayers"), "get_Count") is not int offline || offline != 0) return false;
        string mode = Get(state, "gameMode")?.ToString(), session = Get(state, "sessionId") as string;
        reason = "unsupported mode or missing session identity";
        if ((mode != "SinglePlayer" && mode != "Multiplayer") || string.IsNullOrWhiteSpace(session)) return false;
        if (freshSession == null) freshSession = session;
        reason = "native session changed";
        if (freshSession != session) return false;
        reason = null;
        return true;
    }
    private static void ScopeDiagnostic(string message)
    {
        if (scopeDiagnostics.Count < 64 && scopeDiagnostics.Add(message))
            ctx?.Log.LogInfo("BMF Starting Decks: " + message);
    }
    private static string Stage(object state)
    {
        var selection = Get(state, "scenarioSelection");
        if (selection == null || Get(selection, "currentScenarioStepIndex") is not int index || index < 0 ||
            Get(selection, "currentScenarioRunId") is not string run || string.IsNullOrWhiteSpace(run)) return null;
        string campaign = HeroFormPersistence.StageKey(Get(selection, "campaignId"));
        string scenario = HeroFormPersistence.StageKey(Get(selection, "scenarioId"));
        string step = HeroFormPersistence.StageKey(Get(selection, "stepId"));
        return string.IsNullOrWhiteSpace(scenario) || string.IsNullOrWhiteSpace(step) ? null : campaign + "\n" + scenario + "\n" + run + "\n" + index + "\n" + step;
    }
    private static void CloseInitialWindow(string reason)
    {
        if (initialClosed) return;
        initialClosed = true;
        spawnTickets.Clear();
        ScopeDiagnostic(reason + "; applied=" + applied.Count + ", remaining saved choices=" + choices.Count + ".");
    }
    // PlayingLevel is entered before the character-sheet coroutine spawns
    // the party. Freeze the first stage there, but not the deck window.
    // Bind the actual board only at a verified live spawn/first-turn boundary.
    private static bool ObserveFirstBoard(object state, bool bindBoard)
    {
        if (!MatchLocalState(state) || Get(state, "state")?.ToString() != "PlayingLevel") return false;
        var stage = Stage(state);
        if (stage == null) return false;
        if (firstStage == null)
        {
            firstStage = stage;
            ScopeDiagnostic("first playable board reached; waiting for fresh hero creation.");
        }
        if (firstStage != stage)
        {
            CloseInitialWindow("playable stage changed");
            return false;
        }
        var board = Get(state, "board") as Il2CppObjectBase;
        if (board == null || board.Pointer == IntPtr.Zero) return false;
        var queue = Get(board, "turnQueue") as Il2CppObjectBase;
        if (queue == null || queue.Pointer == IntPtr.Zero ||
            Call(queue, "get_TurnsHaveStarted") is not bool started) return false;
        if (firstBoard != null && !SameNative(firstBoard, board))
        {
            CloseInitialWindow("playable board changed");
            return false;
        }
        if ((bindBoard || started) && firstBoard == null) firstBoard = board;
        if (started)
        {
            CloseInitialWindow("first playable turn reached");
            return false;
        }
        return !initialClosed;
    }
    internal static void Tick()
    {
        if (!Bound) return;
        if (!Enabled) { Disable(); return; }
        if (refreshPending)
        {
            refreshPending = false;
            Refresh();
        }
        if (freshState == null || initialClosed) return;
        try
        {
            if (Get(freshState, "state")?.ToString() == "PlayingLevel")
                ObserveFirstBoard(freshState, false);
            else if (firstStage != null) CloseInitialWindow("left first playable stage");
        }
        catch (Exception ex) { ClearCampaign(); Report("Starting Decks scope lost: " + ex.GetBaseException().Message, true); }
    }
    private static bool FirstBoard(object state)
    {
        if (!MatchLocalState(state) || Get(state, "state")?.ToString() != "PlayingLevel") return false;
        var stage = Stage(state);
        return stage != null && firstStage != null && firstStage == stage && SameNative(firstBoard, Get(state, "board"));
    }
    private static bool BeforeFirstBoard(object state)
    {
        if (initialClosed || !MatchLocalState(state)) return false;
        string phase = Get(state, "state")?.ToString();
        if (phase == "PlayingLevel") return ObserveFirstBoard(state, true);
        if (firstStage != null)
        {
            CloseInitialWindow("left first playable stage");
            return false;
        }
        return phase == "InitialState" || phase == "HeroSelect" || phase == "CampaignSelection" || phase == "SelectingScenario" || phase == "CardShop";
    }
    private static void BeforeNativeFirstTurn(object __instance)
    {
        if (!Enabled || initialClosed || freshState == null) return;
        try
        {
            var state = Get(__instance, "gameState");
            if (!MatchLocalState(state) || Get(state, "state")?.ToString() != "PlayingLevel") return;
            ObserveFirstBoard(state, true);
            CloseInitialWindow("native first-turn start");
        }
        catch (Exception ex) { CloseInitialWindow("native first-turn scope lost"); Report(ex.GetBaseException().Message, true); }
    }
    private static void BeginRecordedSpawn(object __instance, out Il2CppObjectBase __state)
    {
        __state = recordingSpawner;
        recordingSpawner = null;
        if (!Enabled || choices.Count == 0 || initialClosed) return;
        try
        {
            var state = Get(__instance, "gameState");
            if (!TryMatchLocalState(state, out var reason))
            {
                ScopeDiagnostic("recorded hero spawn: skipped (" + reason + ").");
                return;
            }
            if (!BeforeFirstBoard(state))
            {
                ScopeDiagnostic("recorded hero spawn: skipped (phase " + Get(state, "state") + ").");
                return;
            }
            recordingSpawner = __instance as Il2CppObjectBase;
            ScopeDiagnostic("recorded hero spawn: verified fresh local state, phase " + Get(state, "state") + ".");
        }
        catch (Exception ex) { Report("Recorded hero scope: " + ex.GetBaseException().Message, true); }
    }
    private static Exception EndRecordedSpawn(Exception __exception, Il2CppObjectBase __state)
    {
        recordingSpawner = __state;
        return __exception;
    }
    private static void CaptureCharacterSpawn(object __instance, object __0, object __result)
    {
        if (!Enabled || choices.Count == 0 || initialClosed) return;
        try
        {
            var state = Get(__instance, "gameState");
            if (!TryMatchLocalState(state, out var reason))
            {
                ScopeDiagnostic("fresh character spawn: skipped (" + reason + ").");
                return;
            }
            if (!BeforeFirstBoard(state) ||
                Call(Get(__0, "playerId"), "get_Id") is not ulong player ||
                Call(Get(state, "hostPlayerId"), "get_Id") is not ulong host || player != host)
            {
                ScopeDiagnostic("fresh character spawn: skipped (unverified first-stage scope or owner).");
                return;
            }
            if (Call(__result, "get_IsStateChanged") is not bool changed || !changed) return;
            var iterator = Cast(Call(__result, "get_Enumerator"), spawnIteratorType);
            var spawner = Get(__instance, "pieceSpawner") as Il2CppObjectBase;
            if (iterator == null || spawner == null || spawner.Pointer == IntPtr.Zero ||
                !SameNative(Get(spawner, "gameState"), state))
            {
                ScopeDiagnostic("fresh character spawn: returned iterator or spawner could not be verified.");
                return;
            }
            if (spawnTickets.Count >= 16 && !spawnTickets.ContainsKey(iterator.Pointer))
            {
                CloseInitialWindow("fresh character spawn ticket bound exceeded");
                return;
            }
            spawnTickets[iterator.Pointer] = new SpawnTicket { Iterator = iterator, Spawner = spawner };
            ScopeDiagnostic("fresh character spawn: native character-sheet SpawnPieces iterator captured.");
        }
        catch (Exception ex) { Report("Fresh character spawn capture: " + ex.GetBaseException().Message, true); }
    }

    private static void BeginCharacterSpawn(object __instance, out Il2CppObjectBase __state)
    {
        __state = recordingSpawner;
        recordingSpawner = null;
        if (!Enabled || initialClosed || choices.Count == 0 ||
            __instance is not Il2CppObjectBase iterator || !spawnTickets.TryGetValue(iterator.Pointer, out var ticket)) return;
        try
        {
            if (!SameNative(ticket.Iterator, __instance)) return;
            var state = Get(ticket.Spawner, "gameState");
            if (!BeforeFirstBoard(state))
            {
                spawnTickets.Remove(iterator.Pointer);
                ScopeDiagnostic("fresh character spawn: initial board scope no longer valid.");
                return;
            }
            recordingSpawner = ticket.Spawner;
            ScopeDiagnostic("fresh character spawn: verified native iterator running on initial board.");
        }
        catch (Exception ex) { Report("Fresh character spawn scope: " + ex.GetBaseException().Message, true); }
    }
    private static void CompleteCharacterSpawn(object __instance, bool __result)
    {
        if (!__result && __instance is Il2CppObjectBase iterator) spawnTickets.Remove(iterator.Pointer);
    }
    private static Exception EndCharacterSpawn(object __instance, Exception __exception, Il2CppObjectBase __state)
    {
        recordingSpawner = __state;
        if (__exception != null && __instance is Il2CppObjectBase iterator) spawnTickets.Remove(iterator.Pointer);
        return __exception;
    }
    private static StartingDeckCard ReadCard(object value)
    {
        var card = Cast(value, cardType) as UObject;
        if (card == null || Get(card, "developerCard") is not bool developer || developer || Get(card, "cardUsageType") == null) return null;
        var id = Call(card, "get_CardTypeId");
        string name = Call(id, "get_Id") as string, guid = Call(id, "get_Guid") as string;
        var row = new StartingDeckCard { CardId = name, CardGuid = guid, Name = string.IsNullOrWhiteSpace(card.name) ? name : card.name };
        return StartingDeckStore.ValidCard(row) ? row : null;
    }
    private static List<object> ResolveCards(object registry, StartingDeckAssignment assignment)
    {
        if (Cast(registry, registryType) == null) throw new InvalidOperationException("Native card registry unavailable.");
        var ids = new List<object>();
        foreach (var slot in assignment.Cards)
        {
            var id = cardIdCtor.Invoke(new object[] { slot.CardId, slot.CardGuid });
            var definition = lookup.Invoke(registry, new[] { id });
            var verified = ReadCard(definition);
            if (verified == null || verified.CardId != slot.CardId || verified.CardGuid != slot.CardGuid)
                throw new InvalidOperationException("Card is unavailable or unregistered: " + slot.Name);
            ids.Add(id);
        }
        return ids;
    }
    private static string CharacterKey(object state, object piece)
    {
        if (!HeroFormPersistence.TryReadCharacterSheet(state, piece, out var sheet, out var account)) return null;
        string original = HeroFormPersistence.Key(Get(sheet, "pieceTypeId"));
        if (HeroFormPersistence.Key(Get(piece, "typeId")) != original) return null;
        return StartingFormStore.CharacterKey(Call(Get(piece, "characterSheetId"), "get_Id") as string, original, account);
    }
    private static void ApplySpawnDeck(object __instance, object __0, object __result)
    {
        if (!Enabled || !SameNative(recordingSpawner, __instance)) return;
        try
        {
            var state = Get(__instance, "gameState");
            if (!BeforeFirstBoard(state) || Cast(__result, pieceType) == null ||
                Get(__0, "isPlayerControlled") is not bool controlled || !controlled ||
                Get(__0, "isTransformedPiece") is not bool transformed || transformed ||
                Get(__0, "team")?.ToString() != "Players" ||
                Get(__0, "pieceToReplace") is Il2CppObjectBase replaced && replaced.Pointer != IntPtr.Zero ||
                Get(__result, "isPlayerControlled") is not bool player || !player ||
                Get(__result, "isTransformedPiece") is not bool form || form ||
                Get(__result, "team")?.ToString() != "Players" ||
                Get(__result, "isCreatureNonNpc") is not bool creature || !creature ||
                Get(__result, "isPOI") is not bool poi || poi)
            {
                ScopeDiagnostic("hero spawn: not a verified original player hero.");
                return;
            }
            if (Call(Get(__0, "owner"), "get_Id") is not ulong spawnOwner ||
                Call(Get(__result, "ownerId"), "get_Id") is not ulong pieceOwner || spawnOwner != pieceOwner ||
                Call(Get(__0, "characterSheetId"), "get_Id") as string != Call(Get(__result, "characterSheetId"), "get_Id") as string ||
                HeroFormPersistence.Key(Get(__0, "pieceTypeId")) != HeroFormPersistence.Key(Get(__result, "typeId")))
            {
                ScopeDiagnostic("hero spawn: native owner, sheet or type does not match spawn data.");
                return;
            }
            string key = CharacterKey(state, __result);
            if (key == null)
            {
                ScopeDiagnostic("hero spawn: saved character identity unavailable.");
                return;
            }
            if (applied.ContainsKey(key)) return;
            if (!choices.TryGetValue(key, out var assignment))
            {
                ScopeDiagnostic("hero spawn: no matching saved deck for character [" + key.Substring(0, 6) + "].");
                return;
            }
            ScopeDiagnostic("hero spawn: matched saved deck [" + key.Substring(0, 6) + "] with " + assignment.Cards.Length + " cards.");
            // Consume once even when native validation fails; no repeated
            // inventory resets whenever a hero is deselected and reselected.
            choices.Remove(key);
            var ids = ResolveCards(Get(__instance, "cardRegistry"), assignment);
            var current = Cast(Get(__result, "inventory"), inventoryType);
            if (current == null) throw new InvalidOperationException("Native hero inventory unavailable.");
            var oldHand = Cast(Call(current, "get_Hand"), handType);
            var oldBackpack = Cast(Call(current, "get_Backpack"), handType);
            var capacity = Get(oldHand, "capacityStat");
            if (capacity == null || oldBackpack == null || Call(oldHand, "get_Capacity") is not int nativeCapacity)
                throw new InvalidOperationException("Native inventory capacity unavailable.");
            int limit = Plugin.Instance?.HandSizeEnabled == true ? Plugin.Instance.MaxHandSize : nativeCapacity;
            if (ids.Count > limit)
                throw new InvalidOperationException("Deck has " + ids.Count + " cards; hand limit is " + limit + ". Increase Hand Size or shorten the deck.");
            var staged = Cast(inventoryCtor.Invoke(new[] { capacity }), inventoryType);
            if (staged == null) throw new InvalidOperationException("Could not create staged inventory.");
            var hand = Cast(Call(staged, "get_Hand"), handType);
            var backpack = Cast(Call(staged, "get_Backpack"), handType);
            var instanceIds = new HashSet<int>();
            // Keep the native backpack and its exact existing card state/IDs.
            var oldCards = Call(oldBackpack, "get_cards");
            if (Call(oldCards, "get_Count") is not int count || count < 0 || count > MaxBackpack)
                throw new InvalidOperationException("Native backpack scan bound exceeded.");
            var getItem = Exact(oldCards.GetType(), "get_Item", cardStateType, typeof(int));
            for (int i = 0; i < count; i++)
            {
                var card = getItem.Invoke(oldCards, new object[] { i });
                if (Get(card, "source")?.ToString() != "Backpack" ||
                    Get(card, "cardInstanceId") is not int id || !instanceIds.Add(id) ||
                    addExisting.Invoke(backpack, new[] { card }) is not bool added || !added)
                    throw new InvalidOperationException("Could not preserve native backpack.");
            }
            foreach (var id in ids)
            {
                if (nextCardId.Invoke(state, null) is not int instanceId || instanceId < 0 || !instanceIds.Add(instanceId))
                    throw new InvalidOperationException("Native card instance ID unavailable.");
                var args = new object[] { id, instanceId, true, null };
                if (addToHand.Invoke(hand, args) is not bool added || !added || args[3] == null ||
                    Get(args[3], "cardInstanceId") is not int actual || actual != instanceId ||
                    HeroFormPersistence.Key(Get(args[3], "cardTypeId")) != HeroFormPersistence.Key(id) ||
                    Get(args[3], "source")?.ToString() != "Hand")
                    throw new InvalidOperationException("Could not construct complete starting hand.");
            }
            if (!BeforeFirstBoard(state)) throw new InvalidOperationException("Starting deck session changed.");
            // Both native fresh spawn paths publish the Piece AFTER this
            // postfix. Native spawn events carry the staged hand.
            inventorySetter.Invoke(__result, new object[] { staged });
            applied.Add(key, assignment);
            Report("Starting deck ready: " + assignment.HeroName + " (" + ids.Count + " cards).");
        }
        catch (Exception ex) { Report("Starting deck unavailable; native deck kept: " + ex.GetBaseException().Message, true); }
    }
    // Only a Starting Form request may carry an applied starting deck into
    // its initial enemy form. Ordinary/manual transformations and later
    // carry-over retain their existing native enemy-deck behavior.
    internal static bool TryGetStartingOverride(object state, object original, string startingKey, object registry, out List<object> ids)
    {
        ids = null;
        if (!Enabled || startingKey == null) return false;
        try
        {
            if (!FirstBoard(state) || CharacterKey(state, original) != startingKey || !applied.TryGetValue(startingKey, out var item)) return false;
            ids = ResolveCards(registry, item);
            return true;
        }
        catch (Exception ex) { Report("Starting Form custom deck unavailable: " + ex.GetBaseException().Message, true); return false; }
    }
    private static void Report(string message, bool warning = false)
    {
        Status = message;
        if (warning) ctx?.Log.LogWarning("BMF Starting Decks: " + message);
        else ctx?.Log.LogInfo("BMF Starting Decks: " + message);
    }

    private static void AddCatalog(object value, HashSet<string> seen)
    {
        try
        {
            var card = ReadCard(value);
            if (card != null && catalog.Count < MaxCatalog && seen.Add(card.Key)) catalog.Add(card);
        }
        catch { /* A missing or unreadable asset is not a candidate. */ }
    }
    private static int CompareCards(StartingDeckCard a, StartingDeckCard b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    private static void ReadCatalog()
    {
        // Follow the existing Dev Tools card browser: inspect loaded Unity
        // assets, not native generic dictionary values or interface iterators.
        // The log confirmed the startup registry was present at the main menu.
        // Managed previews retain only strings; ResolveCards revalidates the
        // exact native registration at fresh hero spawn.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in catalog) seen.Add(card.Key);
        if (!typeof(UObject).IsAssignableFrom(cardType))
            throw new InvalidOperationException("Expected a Unity CardDefinition asset.");
        var cast = LevelEditor.FindCast(cardType);
        var assets = Resources.FindObjectsOfTypeAll(Il2CppType.From(cardType));
        int inspected = 0;
        if (assets != null)
            foreach (var asset in assets)
            {
                if (++inspected > MaxCatalog || catalog.Count >= MaxCatalog) break;
                if (asset == null) continue;
                try { AddCatalog(cast.Invoke(asset, null), seen); }
                catch { /* Ignore an unreadable or invalid Unity object. */ }
            }
        catalog.Sort(CompareCards);
    }
    private static List<HeroStartingForms.Choice> ReadHeroes()
    {
        var result = StartingFormMenu.ReadDeckHeroes();
        // The native local hero-selection state also permits browsing the
        // currently selected saved sheets before the first playable board.
        if (result.Count == 0 && freshState != null && MatchLocalState(freshState))
        {
            var host = Get(freshState, "hostPlayerId");
            var playerType = Model("Player");
            var args = new[] { host, (object)null };
            var find = Exact(stateType, "TryGetPlayerForPlayerId", typeof(bool), Model("PlayerId"), playerType.MakeByRefType());
            if (find.Invoke(freshState, args) is bool found && found && args[1] != null)
            {
                var player = args[1]; string account = Get(player, "accountId") as string;
                var sheets = Get(player, "characterSheets");
                if (Call(sheets, "get_Count") is int count && count >= 0 && count <= 256)
                {
                    var item = Exact(sheets.GetType(), "get_Item", Model("CharacterSheet"), typeof(int));
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < count; i++)
                    {
                        var sheet = item.Invoke(sheets, new object[] { i });
                        if (sheet == null || Get(sheet, "isRetired") is not bool retired || retired) continue;
                        string key = StartingFormStore.CharacterKey(Call(Get(sheet, "characterSheetId"), "get_Id") as string,
                            HeroFormPersistence.Key(Get(sheet, "pieceTypeId")), account);
                        if (key == null || !seen.Add(key)) continue;
                        string name = Call(sheet, "get_name") as string ?? "Hero";
                        if (name.Length > 200) name = name.Substring(0, 200);
                        result.Add(new HeroStartingForms.Choice { Key = key, Name = name + " [" + key.Substring(0, 6) + "]", Present = true });
                    }
                }
            }
        }
        return result;
    }
    // GUI drawing only schedules a refresh. Native reads run on the next
    // normal Unity update, just like the existing debug asset browser.
    private static void RequestRefresh()
    {
        if (!Enabled || refreshPending) return;
        refreshPending = true;
        refreshed = true;
        Status = "Loading saved heroes and cards...";
    }
    private static void Refresh()
    {
        if (!Enabled) return;
        nextRefresh = DateTime.UtcNow.AddSeconds(2);
        refreshed = true;
        try
        {
            Report("Deck refresh: reading saved heroes");
            var available = ReadHeroes();
            Report("Deck refresh: saved heroes=" + available.Count);
            heroes.Clear();
            heroes.AddRange(available);
            foreach (var saved in store.List())
            {
                bool present = false;
                foreach (var hero in heroes) if (hero.Key == saved.CharacterKey) { present = true; break; }
                if (!present) heroes.Add(new HeroStartingForms.Choice { Key = saved.CharacterKey, Name = saved.HeroName, Present = false });
            }
            Report("Deck refresh: scanning loaded card assets");
            ReadCatalog();
            Report("Deck refresh: card candidates=" + catalog.Count);
            string key = selected;
            selected = null;
            for (int i = 0; i < heroes.Count; i++)
                if (heroes[i].Key == key) { selected = key; break; }
            if (selected == null && key != null && available.Count == 0)
                selected = key; // Preserve unsaved edits during transient storage loading.
            if (selected == null && heroes.Count > 0) SelectHero(0);
            Status = catalog.Count == 0
                ? "Waiting for loaded card assets. Retrying automatically; see BepInEx log if empty."
                : available.Count + " local saved heroes | " + catalog.Count + " card candidates. Save before starting a new campaign.";
        }
        catch (Exception ex) { Report("Refresh: " + ex.GetBaseException().Message, true); }
    }
    private static void SelectHero(int index)
    {
        draft.Clear(); deckPage = 0;
        selected = heroes[index].Key;
        var saved = store.Get(selected);
        if (saved != null) draft.AddRange(saved.Cards);
    }
    private static void Save()
    {
        if (!Enabled || selected == null || draft.Count == 0) return;
        try
        {
            string name = null;
            foreach (var hero in ReadHeroes()) if (hero.Key == selected) { name = hero.Name; break; }
            if (name == null) name = store.Get(selected)?.HeroName;
            if (name == null) throw new InvalidOperationException("Refresh and select an owned saved character.");
            store.Set(new StartingDeckAssignment { CharacterKey = selected, HeroName = name, Cards = draft.ToArray() });
            Report("Saved " + draft.Count + " cards for " + name + " — next new adventure.");
        }
        catch (Exception ex) { Report("Save: " + ex.GetBaseException().Message, true); }
    }
    internal static void Draw(float x, float y, float width, float height)
    {
        if (!Enabled) { GUI.Label(new Rect(x + 12, y + 100, width - 24, 25), Status); return; }
        bool menuActive = StartingFormMenu.IsMenuActive;
        long generation = StartingFormMenu.MenuGeneration;
        if (menuActive != lastMenuActive || generation != lastMenuGeneration)
        {
            lastMenuActive = menuActive;
            lastMenuGeneration = generation;
            refreshed = false;
        }
        if (!refreshed || (menuActive && (catalog.Count == 0 || !heroes.Any(hero => hero.Present)) &&
            DateTime.UtcNow >= nextRefresh)) RequestRefresh();
        if (GUI.Button(new Rect(x + 12, y + 95, 115, 25), "Refresh")) RequestRefresh();
        GUI.Label(new Rect(x + 133, y + 95, width - 145, 25), (menuActive ? "Main menu | " : "") + "Starting Decks | Next new local solo adventure");
        int heroIndex = -1;
        for (int i = 0; i < heroes.Count; i++) if (heroes[i].Key == selected) { heroIndex = i; break; }
        if (heroIndex < 0)
        {
            GUI.Label(new Rect(x + 12, y + 130, width - 24, 25), "Waiting for local saved heroes. Create or select a hero in the game menu if needed.");
            GUI.Label(new Rect(x + 12, y + height - 42, width - 24, 25), Status);
            return;
        }
        if (GUI.Button(new Rect(x + 12, y + 126, 35, 25), "<")) { heroIndex = (heroIndex + heroes.Count - 1) % heroes.Count; SelectHero(heroIndex); }
        if (GUI.Button(new Rect(x + width - 47, y + 126, 35, 25), ">")) { heroIndex = (heroIndex + 1) % heroes.Count; SelectHero(heroIndex); }
        GUI.Label(new Rect(x + 52, y + 126, width - 104, 25), heroes[heroIndex].Name + " | " + draft.Count + "/" + StartingDeckStore.MaxCards + " cards");
        float half = (width - 34) / 2;
        GUI.Label(new Rect(x + 12, y + 157, half, 22), "Search cards");
        GUI.Label(new Rect(x + 22 + half, y + 157, half, 22), "Custom starting hand");
        string entered = GUI.TextField(new Rect(x + 12, y + 181, half, 24), filter, 100);
        if (entered != filter) { filter = entered; catalogPage = 0; }
        GUI.Label(new Rect(x + 22 + half, y + 181, half, 24), "Add copies; remove unwanted cards");
        var hits = new List<StartingDeckCard>();
        foreach (var card in catalog)
            if (card.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 || card.CardId.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) hits.Add(card);
        int rows = Math.Max(1, (int)((height - 317) / 26));
        int pages = Math.Max(1, (hits.Count + rows - 1) / rows), deckPages = Math.Max(1, (draft.Count + rows - 1) / rows);
        catalogPage = Math.Clamp(catalogPage, 0, pages - 1); deckPage = Math.Clamp(deckPage, 0, deckPages - 1);
        for (int i = 0; i < rows; i++)
        {
            float top = y + 208 + 26 * i;
            int n = catalogPage * rows + i;
            if (n < hits.Count)
            {
                GUI.Label(new Rect(x + 12, top, half - 46, 24), hits[n].Name);
                if (GUI.Button(new Rect(x + 12 + half - 43, top, 43, 24), "Add") && draft.Count < StartingDeckStore.MaxCards)
                { draft.Add(hits[n]); deckPage = (draft.Count - 1) / rows; }
            }
            int d = deckPage * rows + i;
            if (d < draft.Count)
            {
                GUI.Label(new Rect(x + 22 + half, top, half - 38, 24), (d + 1) + ". " + draft[d].Name);
                if (GUI.Button(new Rect(x + width - 48, top, 36, 24), "-")) draft.RemoveAt(d);
            }
        }
        float nav = y + height - 105;
        if (GUI.Button(new Rect(x + 12, nav, 34, 24), "<")) catalogPage = Math.Max(0, catalogPage - 1);
        GUI.Label(new Rect(x + 50, nav, half - 82, 24), (catalogPage + 1) + "/" + pages + " | " + hits.Count);
        if (GUI.Button(new Rect(x + 12 + half - 34, nav, 34, 24), ">")) catalogPage = Math.Min(pages - 1, catalogPage + 1);
        if (GUI.Button(new Rect(x + 22 + half, nav, 34, 24), "<")) deckPage = Math.Max(0, deckPage - 1);
        GUI.Label(new Rect(x + 60 + half, nav, half - 82, 24), (deckPage + 1) + "/" + deckPages);
        if (GUI.Button(new Rect(x + width - 46, nav, 34, 24), ">")) deckPage = Math.Min(deckPages - 1, deckPage + 1);
        if (GUI.Button(new Rect(x + 12, y + height - 76, half, 26), "Save starting deck")) Save();
        if (GUI.Button(new Rect(x + 22 + half, y + height - 76, half, 26), "Use normal deck next adventure"))
        {
            try { store.Clear(selected); draft.Clear(); Report("Saved custom deck cleared; native deck next adventure."); }
            catch (Exception ex) { Report(ex.GetBaseException().Message, true); }
        }
        GUI.Label(new Rect(x + 12, y + height - 48, width - 24, 22), "Deck must fit hand capacity; enable Hand Size for larger decks.");
        GUI.Label(new Rect(x + 12, y + height - 26, width - 24, 24), Status);
    }
}
