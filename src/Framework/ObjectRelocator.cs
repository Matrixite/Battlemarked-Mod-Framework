using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using IEnumerator = Il2CppSystem.Collections.IEnumerator;

namespace Battlemarked.ModFramework;

// Object relocation is independent of automatic hero movement. The existing native
// debug request routes a single validated prop move through the simulation runner.
internal static class ObjectRelocator
{
    private static ModuleContext ctx;
    private static int mainThread;
    private static Type requestType, commandType, handlerType, interactType, requestIdType, handlerInterface;
    private static MethodInfo forceMove, makeContext, despawn, addPiece;
    private static ConstructorInfo pieceListCtor;
    private static Type despawnerType, trapHandlerType, trapHelperType;
    private static MethodInfo removeTileEffect;
    private static ConstructorInfo removalContextCtor, removalRequestsCtor;
    private static object singleTilePattern;
    private static bool removalActionsGuardReady;
    private sealed class TrapRemovalScope
    {
        internal Il2CppObjectBase Hierarchy, Effect, Helper, Board;
    }
    private static readonly Dictionary<IntPtr, TrapRemovalScope> trapRemovalScopes = new();
    private static readonly Dictionary<IntPtr, (Il2CppObjectBase State, Il2CppObjectBase Helper)> despawners = new();
    private static MemberInfo coroutineMember;
    private static Type animationType, hierarchyType;
    private static object direct, noCorrection;
    private static Command pending;
    private static ConstructorInfo emptyListCtor;
    private static MethodInfo emptyEnumerator;
    internal static string Status { get; private set; } = "Native object editor unavailable.";
    private sealed class Command
    {
        internal LevelEditor.Context Context;
        internal string Token, Session, TypeKey, Level;
        internal IntPtr ViewPiece;
        internal bool Delete, PropOnly, Poi, Trap;
        internal WallEditor.Edge Wall;
        internal TerrainEditor.SolidEdit Terrain;
        internal Il2CppObjectBase TileRegistry;
        internal ulong Host;
        internal int Id, X, Y, DestX, DestY;
        internal DateTime Expires;
        internal Il2CppObjectBase Handler, Helper, State;
    }

    private static Type Load(string asm, string type) => Assembly.Load(new AssemblyName(asm)).GetType(type, true);
    private static Type Model(string name) => Load("Jade.GameModel", "Jade.GameModel." + name);
    private static Type Logic(string name) => Load("GameLogic", "Jade.GameLogic." + name);
    private static Type Definition(string name) => Load("GameDefinitions", "Jade.GameDefinitions." + name);
    private static object Get(object obj, string name) => DebugWorkspace.ReadMember(obj, name);
    private static object Call(object obj, string name) => DebugWorkspace.Call(obj, name);
    private static bool CaptureAllowed => ctx != null && Plugin.Instance?.VerifiedGame == true &&
        Environment.CurrentManagedThreadId == mainThread;
    internal static bool Ready => CaptureAllowed && forceMove != null &&
        Plugin.Instance?.DeveloperModeEnabled == true;
    internal static bool DeleteReady => CaptureAllowed && Plugin.Instance?.DeveloperModeEnabled == true &&
        despawn != null && pieceListCtor != null && addPiece != null;
    internal static bool TrapDeleteReady => CaptureAllowed && Plugin.Instance?.DeveloperModeEnabled == true &&
        removeTileEffect != null && removalContextCtor != null && removalRequestsCtor != null && removalActionsGuardReady;
    internal static bool WallReady => DeleteReady && WallEditor.Ready && emptyEnumerator != null;
    private static bool Allowed(Command command) => (command.Wall != null || command.Terrain != null) ? WallReady : command.Trap ? TrapDeleteReady : command.Delete ? DeleteReady : Ready;
    private static MethodInfo Exact(Type type, string name, bool isStatic, Type result, params Type[] args)
    {
        var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic |
            (isStatic ? BindingFlags.Static : BindingFlags.Instance), null, args, null);
        if (method == null || method.IsAbstract || method.ContainsGenericParameters || method.ReturnType != result)
            throw new InvalidOperationException("Object editor binding missing: " + type.Name + "." + name);
        return method;
    }
    private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(ObjectRelocator).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));
    private static Il2CppObjectBase Cast(object value, Type type)
    {
        if (value is not Il2CppObjectBase obj || obj.Pointer == IntPtr.Zero) return null;
        if (type.IsInstanceOfType(obj)) return obj;
        var cast = LevelEditor.FindCast(type).Invoke(obj, null) as Il2CppObjectBase;
        return cast != null && cast.Pointer == obj.Pointer && type.IsInstanceOfType(cast) ? cast : null;
    }
    private static bool SameNative(object a, object b) => a is Il2CppObjectBase x && b is Il2CppObjectBase y &&
        x.Pointer != IntPtr.Zero && x.Pointer == y.Pointer;
    private static Type MemberType(MemberInfo member) => member is PropertyInfo p ? p.PropertyType :
        member is FieldInfo f ? f.FieldType : null;

    internal static void Attach(ModuleContext context)
    {
        Stop();
        try
        {
            mainThread = Environment.CurrentManagedThreadId;
            requestType = Load("Jade.Messaging", "Jade.Messaging.IRequest");
            commandType = Load("Jade.Messaging", "Jade.Messaging.RequestDebugCommand");
            requestIdType = Load("Jade.Messaging", "Jade.Messaging.RequestID");
            handlerInterface = Logic("IRequestHandler");
            handlerType = Logic("RequestHandlerDebugCommand");
            interactType = Logic("RequestHandlerInteract");
            var runner = Logic("GameLogicRunner");
            var helper = Logic("TeleportPieceHelper");
            var piece = Model("Piece");
            var point = Model("IntPoint2D");
            var actionContext = Definition("ActionContext");
            animationType = Definition("TeleportAnimationUseDefaultTeleport");
            // Native type lives in GameDefinitions.dll despite its GameLogic namespace.
            hierarchyType = Load("GameDefinitions", "Jade.GameLogic.ActionHierarchyNode");
            makeContext = Exact(Logic("PieceOverlapResolutionHelper"), "CreateActionContext", true, actionContext, piece, point);
            var expected = new[] { piece, point, Definition("TeleportAnimationBase"), actionContext, hierarchyType };
            foreach (var method in helper.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (method.Name != "ForceMovePiece" || method.IsAbstract || method.ContainsGenericParameters) continue;
                var p = method.GetParameters();
                if (p.Length != 7 || !p.Take(5).Select(a => a.ParameterType).SequenceEqual(expected) ||
                    !p[5].ParameterType.IsEnum || p[5].ParameterType.Name != "TeleportPathingMode" ||
                    !p[6].ParameterType.IsEnum || p[6].ParameterType.Name != "TeleportCorrectionMode") continue;
                if (forceMove != null) throw new InvalidOperationException("Ambiguous native force movement.");
                forceMove = method;
                direct = Enum.Parse(p[5].ParameterType, "TeleportDirectly");
                noCorrection = Enum.Parse(p[6].ParameterType, "DoNotCorrect");
            }
            if (forceMove == null) throw new InvalidOperationException("Native force movement signature unavailable.");
            // Verified metadata: ValueTuple<System.Collections.IEnumerator,
            // Jade.Utils.IProgressMarker>. Native ForceMoveSinglePieceActionExecutor
            // returns Item1 to its action runner. We do the same.
            var result = forceMove.ReturnType;
            const BindingFlags members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            coroutineMember = (MemberInfo)result.GetProperty("Item1", members) ?? result.GetField("Item1", members);
            var progress = (MemberInfo)result.GetProperty("Item2", members) ?? result.GetField("Item2", members);
            if (result.Name != "ValueTuple`2" || MemberType(coroutineMember) != typeof(IEnumerator) ||
                MemberType(progress)?.FullName != "Jade.Utils.IProgressMarker")
                throw new InvalidOperationException("Native movement coroutine result signature unavailable.");
            if (animationType.GetConstructor(Type.EmptyTypes) == null || hierarchyType.GetConstructor(new[] { typeof(string) }) == null)
                throw new InvalidOperationException("Native movement animation or hierarchy unavailable.");
            var process = Exact(runner, "ProcessRequest", false, typeof(void), requestType);
            var handle = Exact(handlerType, "HandleRequest", false, typeof(IEnumerator), requestType);
            context.Patches.Patch(process, prefix: Hook(nameof(CaptureRunner)));
            context.Patches.Patch(handle, prefix: Hook(nameof(HandleCommand)));
            ctx = context;
            Status = "Native object editor ready.";
            context.Log.LogInfo("BMF object editor: native request and force-movement bindings attached.");
            try { AttachTrapDeletion(); }
            catch (Exception ex)
            {
                removeTileEffect = null;
                context.Log.LogWarning("BMF native tile-effect deletion unavailable: " + ex.GetBaseException().Message);
            }
            try { AttachDeletion(context); }
            catch (Exception ex)
            {
                despawn = null; pieceListCtor = null; addPiece = null; despawners.Clear();
                context.Log.LogWarning("BMF native deletion unavailable: " + ex.GetBaseException().Message);
            }
            try
            {
                var list = typeof(IEnumerator).Assembly.GetType("Il2CppSystem.Collections.ArrayList", true);
                emptyListCtor = list.GetConstructor(Type.EmptyTypes) ?? throw new InvalidOperationException("Empty iterator unavailable.");
                emptyEnumerator = Exact(list, "GetEnumerator", false, typeof(IEnumerator));
                WallEditor.Attach();
                context.Log.LogInfo("BMF native wall bindings attached.");
            }
            catch (Exception ex)
            {
                emptyEnumerator = null;
                context.Log.LogWarning("BMF native wall editing unavailable: " + ex.GetBaseException().Message);
            }
        }
        catch (Exception ex)
        {
            Stop();
            Status = "Object editor unavailable: " + ex.GetBaseException().Message;
            context.Log.LogWarning("BMF " + Status);
        }
    }

    private static void AttachDeletion(ModuleContext context)
    {
        despawnerType = Logic("PieceDespawner");
        var pieceType = Model("Piece");
        var timeline = Model("TimelineId");
        // Verified native metadata v39 token 0x06001183, method 52110:
        // IEnumerator DespawnPiece(List<Piece>, bool, TimelineId, bool, bool).
        // The other overload takes IEncounterDespawnAnimationType instead.
        foreach (var candidate in despawnerType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (candidate.Name != "DespawnPiece" || candidate.ReturnType != typeof(IEnumerator) ||
                candidate.IsAbstract || candidate.ContainsGenericParameters) continue;
            var p = candidate.GetParameters();
            if (p.Length != 5 || p[0].Name != "piecesToDespawn" ||
                !p[0].ParameterType.IsGenericType ||
                p[0].ParameterType.GetGenericTypeDefinition().FullName != "Il2CppSystem.Collections.Generic.List`1" ||
                p[0].ParameterType.GetGenericArguments()[0] != pieceType ||
                p[1].Name != "despawnWithDelays" || p[1].ParameterType != typeof(bool) ||
                p[2].Name != "despawnAnimationOverride" || p[2].ParameterType != timeline ||
                p[3].Name != "removeFromTurnQueue" || p[3].ParameterType != typeof(bool) ||
                p[4].Name != "shouldFreeEngulfedPieces" || p[4].ParameterType != typeof(bool)) continue;
            if (despawn != null) throw new InvalidOperationException("Ambiguous native despawn signature.");
            despawn = candidate;
            pieceListCtor = p[0].ParameterType.GetConstructor(Type.EmptyTypes);
            addPiece = Exact(p[0].ParameterType, "Add", false, typeof(void), pieceType);
        }
        if (despawn == null || pieceListCtor == null || addPiece == null)
            throw new InvalidOperationException("Exact single-list native despawn binding unavailable.");
        var factory = Exact(Logic("RequestHandlerDebugCommandFactory"), "Create", true, handlerType,
            Logic("IDebugCommands"), Model("GameState"), Logic("PieceAIRunner"), despawnerType,
            Logic("CharacterSheets.ICharacterSheetUpdater"), Definition("PieceAnimationConfig"),
            Logic("ITelegraphedTilesHelper"), Load("GameTags", "Jade.GameTags.AffectedPiecesConfig"),
            Definition("PieceRegistry"), Logic("IPieceSpawner"), Logic("ParallelBufferingViewEventPlayer"));
        context.Patches.Patch(factory, postfix: Hook(nameof(CaptureDespawner)));
        context.Log.LogInfo("BMF object editor: native no-damage despawn binding attached.");
    }

    private static void AttachTrapDeletion()
    {
        trapHandlerType = Logic("RequestHandlerSpawnTileEffect");
        trapHelperType = Logic("TileEffectRemovalHelper");
        var contextType = Definition("TileEffectRemovalContext");
        var requestsType = Definition("TileEffectRemovalRequests");
        var patternType = Model("TileConnectionRule");
        removeTileEffect = Exact(trapHelperType, "RemoveSingleTileEffectWithDelay", false, typeof(IEnumerator),
            Model("TileEffectInstance"), typeof(float), Definition("TileEffectDefinition"), Model("Board"),
            Model("TileEffects"), contextType, requestsType, hierarchyType);
        // Native metadata contains a five-argument context and two-list request
        // constructor; match parameter shapes, never manufacture a native object.
        removalContextCtor = contextType.GetConstructors().Single(c =>
        {
            var p = c.GetParameters();
            return p.Length == 5 && p[0].Name == "touchingPiece" && p[0].ParameterType.Name == "PieceWithDefinition" &&
                IsNativeList(p[1].ParameterType, "StatusEffectWithDefinition") &&
                IsNativeList(p[2].ParameterType, "DamageWithProperties") &&
                IsNativeList(p[3].ParameterType, "TileEffectWithDefinition") && p[4].ParameterType == patternType;
        });
        removalRequestsCtor = requestsType.GetConstructors().Single(c =>
        {
            var p = c.GetParameters();
            return p.Length == 2 && IsNativeList(p[0].ParameterType, "TileEffectTypeRemovalRequest") &&
                IsNativeList(p[1].ParameterType, "TileEffectTagRemovalRequest");
        });
        singleTilePattern = Enum.Parse(patternType, "None");
        // Native metadata token 0x06000809 (single-effect MoveNext) invokes
        // ExecuteOnRemovalActions at 0x180825abc AFTER board and view cleanup.
        // Terminate only the child action iterator for our unique hierarchy.
        var actionIterator = Logic("TileEffectRemovalHelper+_ExecuteOnRemovalActions_d__16");
        var moveNext = Exact(actionIterator, "MoveNext", false, typeof(bool));
        foreach (var member in new[] { "rootRemovalHierarchy", "tileEffect", "__4__this", "board" })
            if (actionIterator.GetProperty(member, BindingFlags.Public | BindingFlags.Instance) == null)
                throw new InvalidOperationException("Native removal action iterator member missing: " + member);
        ctx.Patches.Patch(moveNext, prefix: Hook(nameof(SuppressEditorRemovalActions)));
        removalActionsGuardReady = true;
        ctx.Log.LogInfo("BMF native single-tile effect removal binding attached.");
    }

    private static bool IsNativeList(Type type, string elementName) => type.IsGenericType &&
        type.GetGenericTypeDefinition().FullName == "Il2CppSystem.Collections.Generic.List`1" &&
        type.GetGenericArguments()[0].Name == elementName && type.GetConstructor(Type.EmptyTypes) != null;

    // Native normal removals keep their actions. The unique hierarchy pointer
    // can only be created by our confirmed request; never change shared definitions.
    private static bool SuppressEditorRemovalActions(object __instance, ref bool __result)
    {
        if (trapRemovalScopes.Count == 0) return true;
        bool scoped = false;
        try
        {
            if (Get(__instance, "rootRemovalHierarchy") is not Il2CppObjectBase hierarchy ||
                !trapRemovalScopes.TryGetValue(hierarchy.Pointer, out var scope) ||
                !SameNative(hierarchy, scope.Hierarchy))
                return true;
            scoped = true;
            // A matching unique root is sufficient to fail closed. The other
            // identity checks diagnose an unexpected native iterator change.
            if (!SameNative(Get(__instance, "tileEffect"), scope.Effect) ||
                !SameNative(Get(__instance, "__4__this"), scope.Helper) ||
                !SameNative(Get(__instance, "board"), scope.Board))
                ctx?.Log.LogWarning("BMF editor removal action scope identity differed; suppressing its actions.");
            __result = false;
            ctx?.Log.LogInfo("BMF tile-effect editor deletion: skipped native on-removal actions.");
            return false;
        }
        catch (Exception ex)
        {
            ctx?.Log.LogWarning("BMF removal action scope: " + ex.GetBaseException().Message);
            if (scoped) { __result = false; return false; }
            return true;
        }
    }

    private static IEnumerator RemoveTileEffect(LevelEditor.Context simulation, Command command)
    {
        if (!trapHelperType.IsInstanceOfType(command.Helper) ||
            !SameNative(Get(command.Helper, "tileEffectRegistry"), command.TileRegistry))
            throw new InvalidOperationException("Native tile-effect registry changed.");
        var target = LevelEditor.ValidateTileEffect(simulation, command.X, command.Y, command.TileRegistry);
        if (target.Key != command.TypeKey)
            throw new InvalidOperationException("Authoritative tile effect changed.");
        var cp = removalContextCtor.GetParameters();
        var rp = removalRequestsCtor.GetParameters();
        var context = removalContextCtor.Invoke(new[] { null, Activator.CreateInstance(cp[1].ParameterType),
            Activator.CreateInstance(cp[2].ParameterType), Activator.CreateInstance(cp[3].ParameterType), singleTilePattern });
        var requests = removalRequestsCtor.Invoke(new[] { Activator.CreateInstance(rp[0].ParameterType),
            Activator.CreateInstance(rp[1].ParameterType) });
        var hierarchy = Activator.CreateInstance(hierarchyType, new object[] { command.Token }) as Il2CppObjectBase;
        if (hierarchy == null || hierarchy.Pointer == IntPtr.Zero || !removalActionsGuardReady)
            throw new InvalidOperationException("Scoped no-damage removal guard unavailable.");
        // Requests are serialized. Keep exact native references bounded for
        // delayed iterator execution, not a global removal-action toggle.
        if (trapRemovalScopes.Count >= 32) trapRemovalScopes.Clear();
        trapRemovalScopes[hierarchy.Pointer] = new TrapRemovalScope
        { Hierarchy = hierarchy, Effect = target.Effect, Helper = command.Helper, Board = simulation.Board };
        try
        {
            var coroutine = removeTileEffect.Invoke(command.Helper, new[] { target.Effect, (object)0f, target.Definition,
                simulation.Board, Get(simulation.Board, "tileEffects"), context, requests, hierarchy });
            return Cast(coroutine, typeof(IEnumerator)) as IEnumerator ??
                throw new InvalidOperationException("Native tile-effect removal coroutine unavailable.");
        }
        catch { trapRemovalScopes.Remove(hierarchy.Pointer); throw; }
    }

    private static void CaptureDespawner(object __1, object __3, object __result)
    {
        if (!CaptureAllowed || despawn == null) return;
        try
        {
            var handler = Cast(__result, handlerType);
            var state = Cast(__1, Model("GameState"));
            var helper = Cast(__3, despawnerType);
            if (handler == null || state == null || helper == null || !SameNative(Get(helper, "gameState"), state))
                return;
            if (despawners.Count >= 8 && !despawners.ContainsKey(handler.Pointer)) despawners.Clear();
            despawners[handler.Pointer] = (state, helper);
            ctx.Log.LogInfo("BMF object editor: native despawner captured.");
        }
        catch (Exception ex) { ctx?.Log.LogWarning("BMF despawner capture: " + ex.GetBaseException().Message); }
    }

    internal static bool Waiting
    {
        get
        {
            if (pending != null && (!Allowed(pending) || DateTime.UtcNow > pending.Expires))
            {
                pending = null;
                Status = "Object edit cancelled or timed out.";
            }
            return pending != null;
        }
    }
    internal static void Cancel() { pending = null; }
    internal static void Stop()
    {
        WallEditor.Stop(); emptyListCtor = null; emptyEnumerator = null;
        Cancel(); ctx = null; forceMove = null; makeContext = null; coroutineMember = null;
        despawn = null; addPiece = null; pieceListCtor = null; despawners.Clear();
        removeTileEffect = null; removalContextCtor = null; removalRequestsCtor = null;
        removalActionsGuardReady = false; trapRemovalScopes.Clear();
    }

    private static int Id(object piece) => (int)Call(Get(piece, "pieceId"), "get_Id");
    private static object Point(int x, int y) => Model("IntPoint2D").GetConstructor(new[] { typeof(int), typeof(int) })
        ?.Invoke(new object[] { x, y }) ?? throw new InvalidOperationException("Native grid point unavailable.");
    private static object PieceAt(object board, object point)
    {
        var args = new[] { board, point, (object)null };
        return Exact(Model("BoardHelpers"), "TryGetPieceAtPoint", true, typeof(bool), Model("Board"), Model("IntPoint2D"), Model("Piece").MakeByRefType())
            .Invoke(null, args) is bool found && found ? args[2] : null;
    }
    private static string Session(object state) => Get(state, "sessionId") as string;
    private static string Level(object board) => Get(board, "currentLevelSceneName") as string;
    private static bool MatchState(object state, Command command) =>
        !string.IsNullOrWhiteSpace(command.Session) && Session(state) == command.Session &&
        Call(Get(state, "hostPlayerId"), "get_Id") is ulong host && host == command.Host &&
        !string.IsNullOrWhiteSpace(command.Level) && Level(Get(state, "board")) == command.Level;

    internal static string Queue(LevelEditor.Context context, Il2CppObjectBase piece, int x, int y, int destX, int destY)
    {
        if (!Ready || Waiting) throw new InvalidOperationException("Object relocation not ready.");
        if (!HouseRules.TryGetLevelEditorContext(out var live, out var reason) || !context.SameSession(live))
            throw new InvalidOperationException("Object relocation rejected: " + reason);
        var command = new Command
        {
            Context = live, Token = "bmf-object-relocate-" + Guid.NewGuid().ToString("N"),
            Session = Session(live.State), Host = (ulong)Call(Get(live.State, "hostPlayerId"), "get_Id"),
            Level = Level(live.Board), Id = Id(piece), TypeKey = LevelEditor.ValidateEditableProp(live, piece),
            ViewPiece = piece.Pointer, X = x, Y = y, DestX = destX, DestY = destY,
            Expires = DateTime.UtcNow.AddSeconds(15)
        };
        ValidateSource(live, PieceAt(live.Board, Point(x, y)), command, true);
        LevelEditor.ValidateObjectDestination(live, destX, destY);
        return Submit(live, command);
    }

    internal static string QueueTerrainSolid(LevelEditor.Context context,TerrainEditor.SolidEdit edit)
    {
        if (!WallReady || Waiting) throw new InvalidOperationException("Native terrain movement editing not ready.");
        if (!HouseRules.TryGetLevelEditorContext(out var live,out var reason) || !context.SameSession(live))
            throw new InvalidOperationException("Terrain edit rejected: "+reason);
        TerrainEditor.ValidateSolid(live,edit);
        return Submit(live,new Command
        {
            Context=live,Token="bmf-terrain-edit-"+Guid.NewGuid().ToString("N"),
            Session=Session(live.State),Host=(ulong)Call(Get(live.State,"hostPlayerId"),"get_Id"),
            Level=Level(live.Board),Terrain=edit,Delete=true,TypeKey="terrain",
            X=edit.Target.X,Y=edit.Target.Y,Expires=DateTime.UtcNow.AddSeconds(15)
        });
    }

    internal static string QueueWall(LevelEditor.Context context, WallEditor.Edge edge)
    {
        if (!WallReady || Waiting) throw new InvalidOperationException("Native wall editing not ready.");
        if (!HouseRules.TryGetLevelEditorContext(out var live, out var reason) || !context.SameSession(live))
            throw new InvalidOperationException("Wall edit rejected: " + reason);
        WallEditor.Validate(live, edge);
        var command = new Command
        {
            Context = live, Token = "bmf-wall-edit-" + Guid.NewGuid().ToString("N"),
            Session = Session(live.State), Host = (ulong)Call(Get(live.State, "hostPlayerId"), "get_Id"),
            Level = Level(live.Board), Wall = edge, Delete = true, TypeKey = "wall",
            X = edge.X, Y = edge.Y, Expires = DateTime.UtcNow.AddSeconds(15)
        };
        return Submit(live, command);
    }

    internal static string QueueDelete(LevelEditor.Context context, Il2CppObjectBase piece, int x, int y, bool propOnly)
    {
        if (!DeleteReady || Waiting) throw new InvalidOperationException("Native object deletion not ready.");
        if (!HouseRules.TryGetLevelEditorContext(out var live, out var reason) || !context.SameSession(live))
            throw new InvalidOperationException("Object deletion rejected: " + reason);
        var command = new Command
        {
            Context = live, Token = "bmf-object-delete-" + Guid.NewGuid().ToString("N"),
            Session = Session(live.State), Host = (ulong)Call(Get(live.State, "hostPlayerId"), "get_Id"),
            Level = Level(live.Board), Id = Id(piece),
            Poi = !propOnly && Get(piece, "isPOI") is bool poi && poi,
            TypeKey = propOnly ? LevelEditor.ValidateEditableProp(live, piece) :
                Get(piece, "isPOI") is bool isPoi && isPoi ? LevelEditor.ValidateRemovablePoi(live, piece) : LevelEditor.ValidateDeletablePiece(live, piece),
            ViewPiece = piece.Pointer, X = x, Y = y, Delete = true, PropOnly = propOnly,
            Expires = DateTime.UtcNow.AddSeconds(15)
        };
        ValidateSource(live, PieceAt(live.Board, Point(x, y)), command, true);
        return Submit(live, command);
    }

    internal static string QueueTrapDelete(LevelEditor.Context context, Il2CppObjectBase effect, string key, int x, int y)
    {
        if (!TrapDeleteReady || Waiting) throw new InvalidOperationException("Native trap deletion not ready.");
        if (!HouseRules.TryGetLevelEditorContext(out var live, out var reason) || !context.SameSession(live))
            throw new InvalidOperationException("Trap deletion rejected: " + reason);
        var registry = LevelEditor.CurrentTrapRegistry(live);
        var target = LevelEditor.ValidateTileEffect(live, x, y, registry);
        if (target.Key != key || !SameNative(target.Effect, effect))
            throw new InvalidOperationException("Selected trap changed.");
        var command = new Command
        {
            Context = live, Token = "bmf-tile-effect-delete-" + Guid.NewGuid().ToString("N"),
            Session = Session(live.State), Host = (ulong)Call(Get(live.State, "hostPlayerId"), "get_Id"),
            Level = Level(live.Board), TypeKey = key, ViewPiece = effect.Pointer, X = x, Y = y,
            Delete = true, Trap = true, TileRegistry = registry, Expires = DateTime.UtcNow.AddSeconds(15)
        };
        return Submit(live, command);
    }

    private static void ValidateSource(LevelEditor.Context context, object piece, Command command, bool isView)
    {
        if (piece is not Il2CppObjectBase native || native.Pointer == IntPtr.Zero ||
            (isView && native.Pointer != command.ViewPiece) || Id(piece) != command.Id ||
            (command.Poi ? (isView ? LevelEditor.ValidateRemovablePoi(context, piece) : LevelEditor.ValidatePoiIdentity(context, piece)) :
                command.Delete && !command.PropOnly ? LevelEditor.ValidateDeletablePiece(context, piece) :
                LevelEditor.ValidateEditableProp(context, piece)) != command.TypeKey)
            throw new InvalidOperationException("Selected prop moved or changed.");
        if (command.Delete) return; // The selected occupied tile may be a corner of a multi-tile enemy.
        var pos = HeroForms.PieceCenter(piece);
        if ((int)Get(pos, "x") != command.X || (int)Get(pos, "y") != command.Y)
            throw new InvalidOperationException("Selected prop position changed.");
    }

    private static string Submit(LevelEditor.Context live, Command command)
    {
        if (!MatchState(live.State, command)) throw new InvalidOperationException("Session identity unavailable.");
        if (Call(live.Room, "get_HasRequestsInQueue") is not bool busy || busy)
            throw new InvalidOperationException("Local request queue busy; retry when idle.");
        var message = commandType.GetConstructor(new[] { typeof(string) })?.Invoke(new object[] { command.Token });
        var request = LevelEditor.CheckedRequest(message, commandType, requestType);
        var roomType = Load("Jade.Networking", "Jade.Networking.LocalNetworkRoom");
        if (!roomType.IsInstanceOfType(live.Room))
            throw new InvalidOperationException("Native local edit room unavailable.");
        var send = Exact(roomType, "Send", false, typeof(void), requestType);
        if (!Allowed(command) || !HouseRules.TryGetLevelEditorContext(out var final, out _) || !live.SameSession(final))
            throw new InvalidOperationException("Session changed before move dispatch.");
        pending = command;
        Status = command.Terrain != null ? "Terrain edit submitted; waiting for game." : command.Wall != null ? "Wall edit submitted; waiting for game." : command.Delete ? "Object deletion submitted; waiting for game." : "Object relocation submitted; waiting for game.";
        try { send.Invoke(live.Room, new[] { request }); }
        catch { pending = null; throw; }
        ctx.Log.LogInfo(command.Delete ? "BMF object deletion request submitted: " + command.TypeKey + " at " + command.X + "," + command.Y :
            "BMF object relocation request submitted: " + command.TypeKey + " to " + command.DestX + "," + command.DestY);
        return Status;
    }

    private static bool Matches(object request, Command command)
    {
        var msg = Cast(request, commandType);
        return msg != null && Call(msg, "get_Command") is string token && token == command.Token;
    }
    private static Il2CppObjectBase Handler(object dictionary, string key, Type type)
    {
        var args = new[] { Enum.Parse(requestIdType, key), (object)null };
        var lookup = Exact(dictionary.GetType(), "TryGetValue", false, typeof(bool), requestIdType, handlerInterface.MakeByRefType());
        return lookup.Invoke(dictionary, args) is bool found && found ? Cast(args[1], type) : null;
    }
    private static void CaptureRunner(object __instance, object __0)
    {
        var command = pending;
        if (command == null || !Allowed(command)) return;
        try
        {
            if (!Matches(__0, command) || DateTime.UtcNow > command.Expires) return;
            // Only read the live runner for our exact request. Native fallback
            // runners are followed in their normal dispatch order, bounded.
            Il2CppObjectBase debug = null, interact = null, trapHandler = null;
            var runner = __instance as Il2CppObjectBase;
            var visited = new HashSet<IntPtr>();
            for (int i = 0; i < 8 && runner != null && runner.Pointer != IntPtr.Zero && visited.Add(runner.Pointer); i++)
            {
                var dictionary = Get(runner, "requestHandlers");
                debug ??= Handler(dictionary, "DebugCommand", handlerType);
                if (!command.Delete) interact ??= Handler(dictionary, "Interact", interactType);
                if (command.Trap) trapHandler ??= Handler(dictionary, "SpawnTileEffect", trapHandlerType);
                if (debug != null && (command.Trap ? trapHandler != null : command.Delete || interact != null)) break;
                runner = Get(runner, "runnerForRequestIDontKnowOf") as Il2CppObjectBase;
            }
            if (command.Trap)
            {
                if (debug == null || trapHandler == null)
                    throw new InvalidOperationException("Native tile-effect request handler unavailable.");
                var apply = Cast(Get(trapHandler, "tileEffectApplyHelper"), Logic("TileEffectApplyHelper"));
                var trapState = Cast(Get(apply, "gameState"), Model("GameState"));
                var removal = Cast(Get(apply, "tileEffectRemovalHelper"), trapHelperType);
                if (trapState == null || removal == null || !MatchState(trapState, command) ||
                    !SameNative(Get(removal, "gameState"), trapState) ||
                    !SameNative(Get(removal, "tileEffectRegistry"), command.TileRegistry))
                    throw new InvalidOperationException("Native tile-effect helper or state changed.");
                command.Handler = debug; command.State = trapState; command.Helper = removal;
                return;
            }
            if (command.Delete)
            {
                if (debug == null || !despawners.TryGetValue(debug.Pointer, out var capture) ||
                    !MatchState(capture.State, command) || !SameNative(Get(capture.Helper, "gameState"), capture.State))
                {
                    ctx.Log.LogWarning("BMF native deletion: matching despawner unavailable.");
                    return;
                }
                command.Handler = debug; command.State = capture.State; command.Helper = capture.Helper;
                return;
            }
            if (debug == null || interact == null)
            {
                ctx.Log.LogWarning("BMF object editor: matching native debug/interact handlers unavailable.");
                return;
            }
            var state = Cast(Get(interact, "gameState"), Model("GameState"));
            var helper = Cast(Get(interact, "teleportPieceHelper"), Logic("TeleportPieceHelper"));
            if (state == null || helper == null || !MatchState(state, command) || !SameNative(Get(helper, "gameState"), state))
            {
                ctx.Log.LogWarning("BMF object editor: native room state or teleport helper did not match.");
                return;
            }
            command.Handler = debug; command.State = state; command.Helper = helper;
        }
        catch (Exception ex) { ctx?.Log.LogWarning("BMF object editor runner capture: " + ex.GetBaseException().Message); }
    }

    private static bool HandleCommand(object __instance, object __0, ref IEnumerator __result)
    {
        var command = pending;
        if (command == null || !Allowed(command)) return true;
        try
        {
            if (!Matches(__0, command)) return true;
            pending = null; // Consume exactly once before any native action.
            if (DateTime.UtcNow > command.Expires ||
                !HouseRules.TryGetLevelEditorContext(out var live, out _) || !command.Context.SameSession(live) ||
                !MatchState(live.State, command) || command.State == null || command.Helper == null ||
                !SameNative(command.Handler, __instance) || !MatchState(command.State, command) ||
                !SameNative(Get(command.Helper, "gameState"), command.State) ||
                !HeroFormPersistence.MatchesStage(command.State, live.State))
                throw new InvalidOperationException("Native object edit request does not match the confirmed solo session.");
            var board = Get(command.State, "board");
            if (Call(board, "get_IsLoaded") is not bool loaded || !loaded)
                throw new InvalidOperationException("Native board not loaded.");
            if (board is not Il2CppObjectBase nativeBoard || Get(board, "tileSet") is not Il2CppObjectBase tiles)
                throw new InvalidOperationException("Authoritative board unavailable.");
            var simulation = new LevelEditor.Context(live.Scene, live.Model, command.State, nativeBoard, tiles,
                live.Room, live.Registry, null);
            if (command.Terrain != null)
            {
                var iterator = Cast(emptyEnumerator.Invoke(emptyListCtor.Invoke(null), null), typeof(IEnumerator)) as IEnumerator;
                if (iterator == null) throw new InvalidOperationException("Native empty terrain coroutine unavailable.");
                Status=TerrainEditor.ApplySolid(live,simulation,command.Terrain);
                __result=iterator;
                ctx.Log.LogInfo("BMF "+Status);
                return false;
            }
            if (command.Wall != null)
            {
                var iterator = Cast(emptyEnumerator.Invoke(emptyListCtor.Invoke(null), null), typeof(IEnumerator)) as IEnumerator;
                if (iterator == null) throw new InvalidOperationException("Native empty wall coroutine unavailable.");
                Status = WallEditor.Apply(live, simulation, command.Wall);
                __result = iterator;
                ctx.Log.LogInfo("BMF " + Status);
                return false;
            }
            if (command.Trap)
            {
                if (!SameNative(LevelEditor.CurrentTrapRegistry(live), command.TileRegistry))
                    throw new InvalidOperationException("Current tile-effect registry changed.");
                var effect = LevelEditor.ValidateTileEffect(live, command.X, command.Y, command.TileRegistry);
                if (effect.Key != command.TypeKey || effect.Effect.Pointer != command.ViewPiece ||
                    PieceAt(live.Board, Point(command.X, command.Y)) != null ||
                    PieceAt(board, Point(command.X, command.Y)) != null)
                    throw new InvalidOperationException("Selected tile effect or occupancy changed.");
                __result = RemoveTileEffect(simulation, command);
                Status = "Native trap deletion accepted; check the board.";
                ctx.Log.LogInfo("BMF tile effect deletion: native removal coroutine returned.");
                return false;
            }
            var piece = PieceAt(board, Point(command.X, command.Y));
            ValidateSource(live, PieceAt(live.Board, Point(command.X, command.Y)), command, true);
            if (!command.Delete) LevelEditor.ValidateObjectDestination(live, command.DestX, command.DestY);
            ValidateSource(simulation, piece, command, false);
            if (command.Delete)
            {
                if (!despawnerType.IsInstanceOfType(command.Helper) || !SameNative(Get(command.Helper, "pieceRegistry"), live.Registry))
                    throw new InvalidOperationException("Native despawner registry does not match the active board.");
                var pieces = pieceListCtor.Invoke(null);
                addPiece.Invoke(pieces, new[] { piece });
                // Null animation override selects the native default (0x180877bab);
                // keep turn-queue removal and freeing engulfed pieces enabled.
                var removal = despawn.Invoke(command.Helper, new object[] { pieces, false, null, true, true });
                __result = Cast(removal, typeof(IEnumerator)) as IEnumerator;
                if (__result == null) throw new InvalidOperationException("Native despawn coroutine unavailable.");
                Status = "Native deletion accepted; check the board.";
                ctx.Log.LogInfo("BMF object deletion: native despawn coroutine returned.");
                return false;
            }
            LevelEditor.ValidateObjectDestination(simulation, command.DestX, command.DestY);
            var destination = Point(command.DestX, command.DestY);
            var action = makeContext.Invoke(null, new[] { piece, destination });
            var animation = Activator.CreateInstance(animationType);
            var hierarchy = Activator.CreateInstance(hierarchyType, new object[] { "bmf-object-relocate" });
            // Native simulation retains the piece ID and operates its usual
            // movement/interaction/view events. No path or correction to a
            // different tile is requested.
            var result = forceMove.Invoke(command.Helper, new[] { piece, destination, animation, action, hierarchy, direct, noCorrection });
            var coroutine = coroutineMember is PropertyInfo property ? property.GetValue(result) : ((FieldInfo)coroutineMember).GetValue(result);
            __result = Cast(coroutine, typeof(IEnumerator)) as IEnumerator;
            if (__result == null) throw new InvalidOperationException("Native move coroutine unavailable.");
            Status = "Native prop relocation accepted; check arrival.";
            ctx.Log.LogInfo("BMF object editor: native force movement coroutine returned.");
            return false;
        }
        catch (Exception ex)
        {
            pending = null;
            Status = (command.Terrain != null ? "Terrain edit rejected: " : command.Wall != null ? "Wall edit rejected: " : command.Delete ? "Deletion rejected: " : "Move rejected: ") + ex.GetBaseException().Message;
            ctx?.Log.LogWarning("BMF " + Status);
            return true;
        }
    }
}
