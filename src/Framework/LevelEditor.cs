using System.Reflection;
using BepInEx.Logging;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using UnityEngine.SceneManagement;
using UObject = UnityEngine.Object;

namespace Battlemarked.ModFramework;

// Runtime board editor, not the Unity level-authoring component.
// Tile reads are bounded, explicit snapshots. Only normal local game requests write.
internal sealed class LevelEditor
{
    private const int WindowSize = 8, ScanLimit = 4096;
    private readonly Plugin plugin;
    private readonly ManualLogSource log;
    private int? scene;
    private Context snapshot;
    private readonly List<Enemy> enemies = new();
    private readonly List<Enemy> props = new();
    private readonly List<Enemy> traps = new();
    private readonly List<Enemy> pois = new();
    private readonly List<Enemy> terrain = new();
    private bool showProps, showTraps, showPois, showTerrain, terrainRefresh, exportExternalRequested;
    private int terrainRotation, terrainSize = 2;
    private string terrainCatalogStatus = "Select Terrain to inspect loaded scenery.";
    private TerrainEditor.Placed terrainTarget;
    private TileCell terrainDestination;
    private (Context Snapshot,TerrainEditor.Placed Target,TileCell Destination,int Action)? pendingTerrainEdit;
    private (int X,int Y)? terrainGridPick;
    private bool terrainRefreshAfterEdit;
    private (Context Snapshot, TerrainEditor.Placed Target)? pendingTerrainRemoval;
    private string PlacementKind => showTerrain ? "Terrain" : showPois ? "Interactable" : showTraps ? "Trap" : showProps ? "Prop" : "Enemy";
    private string PlacementCategory => showTerrain ? "Terrain" : showPois ? "Interactables" : showTraps ? "Traps" : showProps ? "Props" : "Enemies";
    private readonly List<Enemy> matches = new();
    private readonly List<Enemy> forms = new();
    private bool showForms, startingFormsView;
    private string startingHeroKey, menuMonsterKey;
    private SpawnCommand pendingForm;
    private RemovalTarget heroTarget;
    private TileCell[,] cells = new TileCell[WindowSize, WindowSize];
    private int minX, minY, sizeX, sizeY, startX, startY, enemyPage;
    private int panX, panY;
    private bool refresh, pan, confirming, guiErrorLogged;
    private string poiCatalogStatus = "Refresh to inspect registered chests/fountains.";
    private string trapCatalogStatus = "Refresh to inspect registered traps/hazards.";
    private string filter = "", status = "Refresh in a disposable local solo campaign.";
    private TileCell selectedTile;
    private Enemy selectedEnemy;
    private SpawnCommand pending;
    private RemovalCommand pendingRemoval;
    private RemovalTarget removalTarget;
    private RemovalTarget objectTarget;
    private TileCell objectDestination;
    private (RemovalTarget Target, TileCell Destination)? pendingObject;
    private TileCell wallSource;
    private WallEditor.Edge wallTarget, pendingWall;
    private (int X, int Y)? wallGridPick;
    private bool wallRefreshAfterEdit, wallFindRequested;
    private readonly Dictionary<(int X, int Y), WallEditor.Edge> wallChoices = new();
    private static readonly (int X, int Y)[] WallDirections = { (0,1), (0,-1), (-1,0), (1,0) };
    // 0 = full editor, 1 = placement, 2 = piece removal, 3 = hero form, 5 = edit props, 6 = edit walls.
    private int mapMode;
    private bool mapPickRequested;
    private float mapClickX, mapClickY;

    internal sealed class Context
    {
        internal readonly int Scene;
        internal readonly IntPtr Model;
        internal readonly Il2CppObjectBase State, Board, TileSet, Registry;
        internal readonly object Room, Spawner;
        internal Context(int scene, IntPtr model, Il2CppObjectBase state, Il2CppObjectBase board, Il2CppObjectBase tileSet, object room, Il2CppObjectBase registry, object spawner)
        { Scene = scene; Model = model; State = state; Board = board; TileSet = tileSet; Room = room; Registry = registry; Spawner = spawner; }
        internal bool SameSession(Context other) => other != null && Scene == other.Scene && Model == other.Model &&
            State.Pointer == other.State.Pointer && Board.Pointer == other.Board.Pointer && TileSet.Pointer == other.TileSet.Pointer &&
            Room is Il2CppObjectBase a && other.Room is Il2CppObjectBase b && a.Pointer != IntPtr.Zero && a.Pointer == b.Pointer &&
            ((Registry == null && other.Registry == null) ||
                (Registry != null && other.Registry != null && Registry.Pointer == other.Registry.Pointer));
    }
    private sealed class TileCell
    {
        internal readonly int X, Y;
        internal readonly bool Exists, Walkable, Occupied;
        internal readonly string Detail;
        internal readonly float Height;
        internal readonly int Flags;
        internal TileCell(int x, int y, bool exists, bool walkable, bool occupied, string detail, float height = float.NaN, int flags=0)
        { X = x; Y = y; Exists = exists; Walkable = walkable; Occupied = occupied; Detail = detail; Height = height; Flags=flags; }
        internal bool Available => Exists && Walkable && !Occupied;
        internal string Symbol => !Exists ? "-" : Occupied ? "P" : Walkable ? "." : "#";
    }
    private sealed class Enemy
    {
        internal readonly UObject Definition;
        internal readonly string Name, Key;
        internal readonly bool IsMonster, IsProp, IsTrap;
        internal readonly IntPtr TrapRegistryPointer, PoiStepPointer, PoiInteractionRegistryPointer;
        internal readonly object PoiLoot;
        internal readonly TerrainEditor.Entry TerrainEntry;
        internal bool IsPoi => PoiStepPointer != IntPtr.Zero;
        internal Enemy(UObject definition, string name, string key, bool isMonster = false, bool isProp = false,
            bool isTrap = false, IntPtr trapRegistryPointer = default, IntPtr poiStepPointer = default, object poiLoot = null, IntPtr poiInteractionRegistryPointer = default, TerrainEditor.Entry terrainEntry = null)
        {
            Definition = definition; Name = name; Key = key; IsMonster = isMonster; IsProp = isProp;
            IsTrap = isTrap; TrapRegistryPointer = trapRegistryPointer;
            TerrainEntry = terrainEntry;
            PoiStepPointer = poiStepPointer; PoiLoot = poiLoot; PoiInteractionRegistryPointer = poiInteractionRegistryPointer;
        }
    }
    private sealed class SpawnCommand
    {
        internal readonly Context Snapshot;
        internal readonly TileCell Tile;
        internal readonly Enemy Enemy;
        internal readonly int TerrainRotation, TerrainSize;
        internal SpawnCommand(Context snapshot, TileCell tile, Enemy enemy, int terrainRotation = 0, int terrainSize = 2)
        { Snapshot = snapshot; Tile = tile; Enemy = enemy; TerrainRotation = terrainRotation; TerrainSize = terrainSize; }
    }

    private sealed class RemovalTarget
    {
        internal readonly Il2CppObjectBase Piece;
        internal readonly int Id;
        internal readonly string TypeKey;
        internal readonly TileCell Tile;
        internal readonly bool IsTrap;
        internal RemovalTarget(Il2CppObjectBase piece, int id, string typeKey, TileCell tile, bool isTrap = false)
        { Piece = piece; Id = id; TypeKey = typeKey; Tile = tile; IsTrap = isTrap; }
        internal bool SamePiece(RemovalTarget other) => other != null && Id == other.Id &&
            IsTrap == other.IsTrap && TypeKey == other.TypeKey && Piece.Pointer != IntPtr.Zero && Piece.Pointer == other.Piece.Pointer;
    }
    private sealed class RemovalCommand
    {
        internal readonly Context Snapshot;
        internal readonly RemovalTarget Target;
        internal readonly bool ObjectEdit;
        internal RemovalCommand(Context snapshot, RemovalTarget target, bool objectEdit = false)
        { Snapshot = snapshot; Target = target; ObjectEdit = objectEdit; }
    }

    internal LevelEditor(Plugin plugin, ManualLogSource log) { this.plugin = plugin; this.log = log; }

    private void Clear()
    {
        snapshot = null;
        cells = new TileCell[WindowSize, WindowSize];
        selectedTile = null; selectedEnemy = null; menuMonsterKey = null; pending = null;
        pendingRemoval = null; removalTarget = null; mapMode = 0; mapPickRequested = false;
        ClearObjectSelection(); ClearWallSelection(); ObjectRelocator.Cancel();
        enemies.Clear(); props.Clear(); traps.Clear(); pois.Clear(); terrain.Clear(); matches.Clear(); forms.Clear();
        terrainTarget = null; terrainDestination=null; pendingTerrainEdit=null; terrainGridPick=null; pendingTerrainRemoval = null; terrainRefresh = false; terrainRefreshAfterEdit=false; exportExternalRequested=false; terrainRotation = 0; terrainSize = 2;
        pendingForm = null; heroTarget = null; HeroForms.Cancel();
        confirming = refresh = pan = false;
        panX = panY = enemyPage = 0;
        filter = ""; showProps = showTraps = showPois = showTerrain = false;
        terrainCatalogStatus = "Select Terrain to inspect loaded scenery.";
        poiCatalogStatus = "Refresh to inspect registered chests/fountains.";
        trapCatalogStatus = "Refresh to inspect registered traps/hazards.";
        status = "Refresh in a disposable local solo campaign.";
    }

    internal void Leave() { Clear(); scene = null; }

    // Both pages share exactly the same verified session and map picker, but
    // never carry target/selection/queued state from one page into the other.
    private void SelectView(bool heroView)
    {
        if (showForms == heroView) return;
        Leave();
        showForms = heroView;
    }

    internal void Tick(bool enabled, bool heroView = false)
    {
        try { TerrainEditor.Tick(); } catch (Exception ex) { log.LogWarning("BMF terrain cleanup: " + ex.GetBaseException().Message); }
        try { WallEditor.Tick(); } catch (Exception ex) { log.LogWarning("BMF wall cleanup: " + ex.GetBaseException().Message); }
        if (!enabled)
        {
            if (scene.HasValue) Leave();
            return;
        }
        SelectView(heroView);
        try
        {
            var current = SceneManager.GetActiveScene();
            if (!current.IsValid() || !current.isLoaded) { Clear(); scene = null; return; }
            if (scene != current.handle)
            {
                Clear();
                scene = current.handle;
                if (showForms && StartingFormMenu.IsOpen) startingFormsView = true;
                refresh = true;
            }
            if (exportExternalRequested)
            {
                exportExternalRequested=false;
                try { ExportExternalBoard(); }
                catch(Exception ex) { status="Export rejected: "+ex.GetBaseException().Message; log.LogWarning("BMF "+status); }
                return;
            }
            var command = pending;
            var remove = pendingRemoval;
            var form = pendingForm;
            var edit = pendingObject;
            var wall = pendingWall; pendingWall = null;
            var terrainRemoval = pendingTerrainRemoval; pendingTerrainRemoval = null;
            var terrainEdit=pendingTerrainEdit; pendingTerrainEdit=null;
            if (terrainRefreshAfterEdit && !ObjectRelocator.Waiting)
            {
                terrainRefreshAfterEdit=false;
                status=ObjectRelocator.Status;
                if (terrainTarget!=null && TerrainEditor.At(snapshot,terrainTarget.X,terrainTarget.Y)!=terrainTarget)
                    terrainTarget=null;
                if (snapshot!=null && HouseRules.TryGetLevelEditorContext(out var after,out _) && snapshot.SameSession(after)) RefreshWallGrid(0,0);
            }
            if (terrainEdit.HasValue)
            {
                try { EditTerrain(terrainEdit.Value); }
                catch(Exception ex) { status="Terrain edit rejected: "+ex.GetBaseException().Message; }
                return;
            }
            pendingObject = null;
            pendingForm = null;
            pending = null; // Never retry a submitted or rejected command.
            pendingRemoval = null;
            if (terrainRemoval.HasValue)
            {
                try
                {
                    var request = terrainRemoval.Value;
                    if (!showTerrain || ObjectRelocator.Waiting || !HouseRules.TryGetLevelEditorContext(out var terrainLive,out _) ||
                        !request.Snapshot.SameSession(terrainLive) ||
                        !HouseRules.TryGetLevelEditorPicker(terrainLive,out var terrainHandler,out _))
                        throw new InvalidOperationException("Terrain removal session changed.");
                    RequireMapIdle(terrainHandler);
                    if (request.Target.Solid)
                    {
                        status=ObjectRelocator.QueueTerrainSolid(terrainLive,new TerrainEditor.SolidEdit(request.Target,request.Target.SolidCells,false,true));
                        terrainRefreshAfterEdit=true;
                    }
                    else { TerrainEditor.Remove(terrainLive,request.Target); terrainTarget=null; status="Editor terrain removed."; }
                }
                catch (Exception ex) { status = ex.GetBaseException().Message; }
                return;
            }
            if (command != null) { Spawn(command); return; }
            if (remove != null) { Remove(remove); return; }
            if (form != null) { TransformHero(form); return; }
            if (edit.HasValue) { RelocateObject(edit.Value.Target, edit.Value.Destination); return; }
            if (wall != null)
            {
                ClearWallSelection();
                try
                {
                    if (mapMode != 6 || snapshot == null || !HouseRules.TryGetLevelEditorContext(out var wallLive, out _) || !snapshot.SameSession(wallLive) ||
                        !HouseRules.TryGetLevelEditorPicker(wallLive, out var wallHandler, out _))
                        throw new InvalidOperationException("Wall edit session changed; refresh.");
                    RequireMapIdle(wallHandler);
                    status = ObjectRelocator.QueueWall(wallLive, wall);
                    wallRefreshAfterEdit = true;
                }
                catch (Exception ex)
                {
                    status = "Wall edit rejected: " + ex.GetBaseException().Message;
                    log.LogInfo("BMF " + status);
                }
                return;
            }
            if (mapMode != 0)
            {
                if (mapMode==7)
                {
                    if (pan) { pan=false; RefreshWallGrid(panX,panY); }
                    if (terrainGridPick.HasValue)
                    {
                        var pick=terrainGridPick.Value; terrainGridPick=null;
                        try
                        {
                            if (!HouseRules.TryGetLevelEditorContext(out var live,out _) || !snapshot.SameSession(live) ||
                                !HouseRules.TryGetLevelEditorPicker(live,out var handler,out _))
                                throw new InvalidOperationException("Terrain session changed.");
                            RequireMapIdle(handler);
                            SelectTerrainTile(live,new BoardReader(live).Read(pick.X,pick.Y));
                        }
                        catch(Exception ex) { status=ex.GetBaseException().Message; }
                    }
                }
                if (mapMode == 6)
                {
                    if (wallRefreshAfterEdit && !ObjectRelocator.Waiting)
                    {
                        wallRefreshAfterEdit = false;
                        status = ObjectRelocator.Status;
                        RefreshWallGrid(0, 0);
                    }
                    if (pan)
                    {
                        pan = false;
                        RefreshWallGrid(panX, panY);
                    }
                    if (wallFindRequested)
                    {
                        wallFindRequested = false;
                        FindValidWall();
                    }
                    if (wallGridPick.HasValue)
                    {
                        var pick = wallGridPick.Value;
                        wallGridPick = null;
                        PickWallGridTile(pick.X, pick.Y);
                    }
                }
                if (mapPickRequested)
                {
                    mapPickRequested = false;
                    PickMapTile();
                }
                if (mapMode == 6 && status.StartsWith("Wall edit submitted", StringComparison.Ordinal))
                {
                    _ = ObjectRelocator.Waiting;
                    status = ObjectRelocator.Status;
                }
                if ((mapMode == 2 || mapMode == 5) && (status.StartsWith("Object relocation submitted", StringComparison.Ordinal) ||
                    status.StartsWith("Object deletion submitted", StringComparison.Ordinal)))
                {
                    _ = ObjectRelocator.Waiting;
                    status = ObjectRelocator.Status;
                }
                return;
            }
            if (showForms && startingFormsView && StartingFormMenu.IsOpen)
            {
                // No board or HUD is required to browse the native main menu.
                if (refresh || StartingFormMenu.NeedsRefresh)
                {
                    refresh = false; menuMonsterKey = null; enemyPage = 0;
                    StartingFormMenu.Refresh();
                }
                return;
            }
            if (terrainRefresh)
            {
                terrainRefresh = false;
                if (showTerrain && snapshot != null) ScanTerrain(snapshot);
            }
            if (refresh || pan)
            {
                bool full = refresh;
                refresh = pan = false;
                Scan(full);
            }
        }
        catch (Exception ex)
        {
            Clear();
            status = "Editor unavailable: " + ex.GetBaseException().Message;
            log.LogWarning("BMF level editor: " + ex.GetBaseException());
        }
    }

    private static Type Load(string assembly, string name) => Assembly.Load(new AssemblyName(assembly)).GetType(name, true);
    private static Type ModelType(string name) => Load("Jade.GameModel", "Jade.GameModel." + name);
    private static object Get(object obj, string name) => DebugWorkspace.ReadMember(obj, name);
    private static object Call(object obj, string method) => DebugWorkspace.Call(obj, method);
    private static MethodInfo Require(Type type, string name, bool isStatic, Type result, params Type[] parameters)
    {
        var flags = BindingFlags.Public | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        var m = type.GetMethod(name, flags, null, parameters, null);
        if (m == null || m.IsStatic != isStatic || m.IsAbstract || m.ContainsGenericParameters || m.ReturnType != result)
            throw new InvalidOperationException("Exact binding unavailable: " + type.Name + "." + name);
        return m;
    }
    private static ConstructorInfo Constructor(Type type, params Type[] parameters) =>
        type.GetConstructor(parameters) ?? throw new InvalidOperationException("Constructor unavailable: " + type.Name);

    // Resolve all board methods by exact signatures on the verified build.
    private sealed class BoardReader
    {
        internal readonly object Board, Tiles;
        internal readonly Type PointType, BoardType;
        private readonly Type helpers;
        private readonly ConstructorInfo pointCtor;
        private readonly MethodInfo exists, getTile, occupied, walkable, canSpawn;
        internal readonly int MinX, MinY, SizeX, SizeY;
        internal BoardReader(Context context)
        {
            Board = context.Board;
            BoardType = ModelType("Board");
            var tileSetType = ModelType("TileSet");
            var tileType = ModelType("Tile");
            var pieceType = ModelType("Piece");
            PointType = ModelType("IntPoint2D");
            var tileHelpers = ModelType("TileSetHelpers");
            helpers = ModelType("BoardHelpers");
            Tiles = context.TileSet;
            if (!BoardType.IsInstanceOfType(Board) || !tileSetType.IsInstanceOfType(Tiles))
                throw new InvalidOperationException("Unexpected board or tile set.");
            SizeX = (int)Require(tileHelpers, "SizeX", true, typeof(int), tileSetType).Invoke(null, new[] { Tiles });
            SizeY = (int)Require(tileHelpers, "SizeY", true, typeof(int), tileSetType).Invoke(null, new[] { Tiles });
            var min = Require(tileHelpers, "MinCoordinate", true, PointType, tileSetType).Invoke(null, new[] { Tiles });
            MinX = (int)Get(min, "x"); MinY = (int)Get(min, "y");
            // Reject impossible dimensions and overflowing coordinates before reading a tile.
            if (SizeX < 1 || SizeY < 1 || SizeX > 100000 || SizeY > 100000 ||
                (long)MinX + SizeX - 1 > int.MaxValue || (long)MinY + SizeY - 1 > int.MaxValue)
                throw new InvalidOperationException("Board bounds unavailable.");
            pointCtor = Constructor(PointType, typeof(int), typeof(int));
            exists = Require(tileHelpers, "TileExist", true, typeof(bool), tileSetType, typeof(int), typeof(int));
            getTile = Require(tileHelpers, "GetTile", true, tileType, tileSetType, typeof(int), typeof(int));
            occupied = Require(helpers, "TryGetPieceAtPoint", true, typeof(bool), BoardType, PointType, pieceType.MakeByRefType());
            walkable = Require(helpers, "IsWalkable", true, typeof(bool), BoardType, PointType);
            // Only needed for placement; absence must not disable board inspection.
            canSpawn = helpers.GetMethod("CanSpawnPieceOnPosition", BindingFlags.Public | BindingFlags.Static,
                null, new[] { BoardType, PointType, ModelType("PieceId") }, null);
        }
        internal object Point(int x, int y) => pointCtor.Invoke(new object[] { x, y });
        internal Il2CppObjectBase PieceAt(object point)
        {
            var args = new[] { Board, point, (object)null };
            if (occupied.Invoke(null, args) is not bool found || !found) return null;
            return args[2] as Il2CppObjectBase;
        }
        internal TileCell Read(int x, int y)
        {
            if (x < MinX || y < MinY || (long)x >= (long)MinX + SizeX || (long)y >= (long)MinY + SizeY ||
                exists.Invoke(null, new object[] { Tiles, x, y }) is not bool found || !found)
                return new TileCell(x, y, false, false, false, "No tile");
            var tile = getTile.Invoke(null, new object[] { Tiles, x, y });
            var point = Point(x, y);
            var args = new[] { Board, point, (object)null };
            bool hasPiece = (bool)occupied.Invoke(null, args);
            bool canWalk = Call(tile, "get_IsWalkable") is bool tileWalk && tileWalk &&
                walkable.Invoke(null, new[] { Board, point }) is bool boardWalk && boardWalk &&
                Get(tile, "tileIsTemporarilyBlocked") is bool blocked && !blocked;
            float height = Convert.ToSingle(Call(tile, "get_Height"));
            string detail = "Height " + height + " | " + Get(tile, "flags");
            if (hasPiece) detail += " | Occupied: " + (args[2] == null ? "piece" : Call(Get(args[2], "typeId"), "get_Id"));
            return new TileCell(x, y, true, canWalk, hasPiece, detail, height,Convert.ToInt32(Get(tile,"flags")));
        }
        internal bool CanSpawnPieceOnPosition(object point) => canSpawn != null && canSpawn.ReturnType == typeof(bool) &&
            canSpawn.Invoke(null, new[] { Board, point, (object)null }) is bool yes && yes;
    }

    private static void AddExternalCatalogue(ExternalLevelEditor.Plan result,List<Enemy> items,string category)
    {
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var item in items)
            if(!string.IsNullOrEmpty(item.Key) && item.Key.Length<=1000 && item.Name!=null && item.Name.Length<=500 && seen.Add(item.Key))
                result.Catalogue.Add(new ExternalLevelEditor.CatalogueItem { Category=category,Key=item.Key,Name=item.Name });
    }

    private void ExportExternalBoard()
    {
        if(showForms || mapMode!=0 || !plugin.VerifiedGame || snapshot==null || ObjectRelocator.Waiting ||
            !HouseRules.TryGetLevelEditorContext(out var live,out _) || !snapshot.SameSession(live) ||
            !HouseRules.TryGetLevelEditorPicker(live,out var handler,out _))
            throw new InvalidOperationException("Refresh a verified idle local solo board first.");
        RequireMapIdle(handler);
        var reader=new BoardReader(live);
        if(reader.SizeX>ExternalLevelEditor.MaxDimension || reader.SizeY>ExternalLevelEditor.MaxDimension ||
            Math.Abs((long)reader.MinX)>1000000000 || Math.Abs((long)reader.MinY)>1000000000)
            throw new InvalidOperationException("Board exceeds the external editor's 128 x 128 limit.");
        var plan=new ExternalLevelEditor.Plan
        {
            Map=new ExternalLevelEditor.MapBounds { X=reader.MinX,Y=reader.MinY,Width=reader.SizeX,Height=reader.SizeY }
        };
        var index=new Dictionary<(int,int),ExternalLevelEditor.Cell>();
        for(int dy=0;dy<reader.SizeY;dy++)
            for(int dx=0;dx<reader.SizeX;dx++)
            {
                var tile=reader.Read(reader.MinX+dx,reader.MinY+dy);
                if(!tile.Exists) continue;
                if(!float.IsFinite(tile.Height) || Math.Abs(tile.Height)>10000) throw new InvalidOperationException("Invalid board elevation.");
                var cell=new ExternalLevelEditor.Cell { X=tile.X,Y=tile.Y,Kind=tile.Occupied?"occupied":tile.Walkable?"floor":"blocked",
                    Height=tile.Height,Detail=tile.Detail.Length>2000?tile.Detail.Substring(0,2000):tile.Detail,WallFlags=tile.Flags };
                plan.Cells.Add(cell); index.Add((cell.X,cell.Y),cell);
            }
        // Only interpret wall bit layout if native WallEditor.Attach verified it.
        if(WallEditor.Ready)
            foreach(var cell in plan.Cells)
            {
                if(index.TryGetValue((cell.X+1,cell.Y),out var east) && ((cell.WallFlags&4)!=0 || (east.WallFlags&8)!=0))
                    plan.Walls.Add(new ExternalLevelEditor.Wall { X=cell.X,Y=cell.Y,ToX=east.X,ToY=east.Y });
                if(index.TryGetValue((cell.X,cell.Y+1),out var north) && ((cell.WallFlags&1)!=0 || (north.WallFlags&2)!=0))
                    plan.Walls.Add(new ExternalLevelEditor.Wall { X=cell.X,Y=cell.Y,ToX=north.X,ToY=north.Y });
            }
        ScanTerrain(live);
        AddExternalCatalogue(plan,enemies,"enemy"); AddExternalCatalogue(plan,props,"prop");
        AddExternalCatalogue(plan,traps,"trap"); AddExternalCatalogue(plan,pois,"interactable"); AddExternalCatalogue(plan,terrain,"terrain");
        if(plan.Catalogue.Count>4096) throw new InvalidOperationException("Catalogue exceeds the external editor limit.");
        if(!HouseRules.TryGetLevelEditorContext(out var final,out _) || !live.SameSession(final))
            throw new InvalidOperationException("Board changed during export.");
        RequireMapIdle(handler);
        string path=ExternalLevelEditor.Export(plan);
        status="Board exported to BMF-LevelEditor: "+Path.GetFileName(path);
        log.LogInfo("BMF external board exported: "+path);
    }

    private static int ClampStart(long value, int min, int size) =>
        (int)Math.Clamp(value, (long)min, (long)min + Math.Max(0, size - WindowSize));
    private void Scan(bool full)
    {
        selectedTile = null; confirming = false;
        if (!plugin.VerifiedGame) { Clear(); status = "Unverified game build."; return; }
        Context live;
        string reason;
        if (!(showForms ? HouseRules.TryGetHeroFormsContext(out live, out reason) : HouseRules.TryGetLevelEditorContext(out live, out reason)))
        {
            Clear();
            status = reason;
            return;
        }
        if (snapshot == null || !snapshot.SameSession(live)) full = true;
        var reader = new BoardReader(live);
        minX = reader.MinX; minY = reader.MinY; sizeX = reader.SizeX; sizeY = reader.SizeY;
        startX = ClampStart(full ? minX : (long)startX + panX, minX, sizeX);
        startY = ClampStart(full ? minY : (long)startY + panY, minY, sizeY);
        var result = new TileCell[WindowSize, WindowSize];
        for (int row = 0; row < WindowSize && (long)startY + row < (long)minY + sizeY; row++)
            for (int col = 0; col < WindowSize && (long)startX + col < (long)minX + sizeX; col++)
                result[col, row] = reader.Read(startX + col, startY + row);
        cells = result;
        snapshot = live;
        status = "Board snapshot ready. Select a tile.";
        if (full)
        {
            selectedEnemy = null; terrain.Clear();
            enemies.Clear(); props.Clear(); traps.Clear(); pois.Clear(); matches.Clear(); forms.Clear(); enemyPage = 0;
            try
            {
                if (live.Registry == null) throw new InvalidOperationException("Current HUD piece registry unavailable.");
                var config = ResolveConfig(live);
                ScanEnemies(live, config);
            }
            catch (Exception ex)
            {
                enemies.Clear(); props.Clear(); traps.Clear(); pois.Clear(); matches.Clear(); forms.Clear();
                status = "Tiles ready; " + ex.GetBaseException().Message;
                log.LogWarning("BMF level editor enemy registry: " + ex.GetBaseException());
            }
            // Trap inspection is independent of the piece and tag registries.
            if (!showForms)
            {
                try { ScanTraps(live); }
                catch (Exception ex)
                {
                    traps.Clear(); ApplyFilter();
                    trapCatalogStatus = "Trap catalogue unavailable: " + ex.GetBaseException().Message;
                    if (showTraps) status = trapCatalogStatus;
                    log.LogWarning("BMF level editor traps: " + ex.GetBaseException());
                }
                try { ScanPois(live); }
                catch (Exception ex)
                {
                    pois.Clear(); ApplyFilter();
                    poiCatalogStatus = "Interactable catalogue unavailable: " + ex.GetBaseException().Message;
                    if (showPois) status = poiCatalogStatus;
                    log.LogWarning("BMF level editor interactables: " + ex.GetBaseException());
                }
            }
            if (showTerrain) ScanTerrain(live);
        }
    }

    private static Type ConfigType() => Load("GameTags", "Jade.GameTags.AffectedPiecesConfig");

    // Prefer the exact captured configuration when it matches both the HUD
    // state and registry. Otherwise the game has a ScriptableObject config:
    // resolve it from loaded assets, only if there is exactly one live choice.
    // No asset loading, synthetic tag rules, or selection by asset name.
    internal static UObject ResolveConfig(Context context)
    {
        var type = ConfigType();
        if (!typeof(UObject).IsAssignableFrom(type))
            throw new InvalidOperationException("Unexpected affected-pieces config type.");
        if (context?.Spawner != null && context.Registry != null)
        {
            try
            {
                var state = Get(context.Spawner, "gameState") as Il2CppObjectBase;
                var registry = Get(context.Spawner, "pieceRegistry") as Il2CppObjectBase;
                if (state != null && state.Pointer == context.State.Pointer &&
                    registry != null && registry.Pointer == context.Registry.Pointer &&
                    Get(context.Spawner, "affectedPiecesConfig") is UObject captured &&
                    captured != null && captured.Pointer != IntPtr.Zero && type.IsInstanceOfType(captured))
                    return captured;
            }
            catch { /* A stale capture never authorizes placement. Use the unique loaded config instead. */ }
        }
        var cast = FindCast(type);
        UObject config = null;
        int inspected = 0;
        var objects = Resources.FindObjectsOfTypeAll(Il2CppType.From(type));
        if (objects != null)
            foreach (var obj in objects)
            {
                if (++inspected > ScanLimit) throw new InvalidOperationException("Affected-pieces config scan capped.");
                if (obj == null) continue;
                if (cast.Invoke(obj, null) is not UObject candidate || candidate == null || candidate.Pointer == IntPtr.Zero ||
                    !type.IsInstanceOfType(candidate))
                    throw new InvalidOperationException("Affected-pieces config cannot be read.");
                if (config != null && config.Pointer != candidate.Pointer)
                    throw new InvalidOperationException("Ambiguous affected-pieces config; placement unavailable.");
                config = candidate;
            }
        if (config == null) throw new InvalidOperationException("No loaded affected-pieces config.");
        return config;
    }

    // Classification uses the current HUD registry and the game's PieceQualities
    // logic, not names, guesses, or the entire loaded asset list.
    private static bool ValidateEnemy(Context context, UObject config, UObject definition, out object id, out object team, out string key)
    {
        id = team = null; key = null;
        if (context.Registry == null || config == null || definition == null) return false;
        var defType = Load("GameDefinitions", "Jade.GameDefinitions.PieceDefinition");
        var aiType = Load("GameDefinitions", "Jade.GameDefinitions.PieceAIBehaviourDefinition");
        var idType = ModelType("PieceTypeId");
        var teamType = ModelType("Team");
        var pointType = ModelType("IntPoint2D");
        if (!defType.IsInstanceOfType(definition) || !teamType.IsEnum) return false;
        id = Call(definition, "get_PieceTypeId");
        if (!idType.IsInstanceOfType(id) || Call(id, "get_Id") is not string name || string.IsNullOrWhiteSpace(name) ||
            Call(id, "get_Guid") is not string guid || string.IsNullOrWhiteSpace(guid)) return false;
        key = name + " | " + guid;
        if (Call(definition, "get_PlayerControllable") is not bool player || player ||
            Call(definition, "get_Hp") is not int hp || hp <= 0 ||
            Call(definition, "get_AiBehaviourDefinition") is not Il2CppObjectBase ai ||
            ai.Pointer == IntPtr.Zero || !aiType.IsInstanceOfType(ai)) return false;
        var size = Call(definition, "get_PieceSize");
        if (size == null || !size.GetType().IsEnum || size.GetType().FullName != "Jade.SharedEnums.PieceSize") return false;
        var footprint = Require(ModelType("PieceSizeHelper"), "PieceSizeToTileSize", true, pointType,
            size.GetType(), typeof(float)).Invoke(null, new[] { size, (object)0f });
        if ((int)Get(footprint, "x") != 1 || (int)Get(footprint, "y") != 1) return false;
        var registry = context.Registry;
        if (registry == null || registry.GetType().FullName != "Jade.GameDefinitions.PieceRegistry" ||
            Require(registry.GetType(), "GetPieceDefinition", false, defType, idType).Invoke(registry, new[] { id }) is not UObject registered ||
            registered == null || registered != definition) return false;
        var configType = ConfigType();
        if (!configType.IsInstanceOfType(config)) return false;
        var qualitiesType = Load("GameDefinitions", "Jade.GameDefinitions.PieceQualities");
        var qualities = Constructor(qualitiesType, defType, configType).Invoke(new object[] { definition, config });
        if (Call(qualities, "get_IsNonNpcCreature") is not bool creature || !creature) return false;
        team = Require(qualitiesType, "GetDefaultNonPlayerTeam", false, teamType).Invoke(qualities, null);
        return team != null && team.ToString() == "EnemyOfPlayers";
    }

    // Native PieceQualities (metadata v39) distinguishes attackable props
    // from creatures, NPCs and non-attackable teamless scenery. Restrict this
    // first editor increment to objects the existing removal tool can target.
    private static bool ValidateProp(Context context, UObject config, UObject definition, out object id, out object team, out string key)
    {
        id = team = null; key = null;
        if (context.Registry == null || config == null || definition == null) return false;
        var defType = Load("GameDefinitions", "Jade.GameDefinitions.PieceDefinition");
        var idType = ModelType("PieceTypeId");
        var teamType = ModelType("Team");
        if (!defType.IsInstanceOfType(definition) || !teamType.IsEnum || !ConfigType().IsInstanceOfType(config)) return false;
        if (Call(definition, "get_PlayerControllable") is not bool player || player ||
            Call(definition, "get_IsDownable") is not bool downable || downable ||
            Call(definition, "get_Hp") is not int hp || hp <= 0) return false;
        id = Call(definition, "get_PieceTypeId");
        if (!idType.IsInstanceOfType(id) || Call(id, "get_Id") is not string name || string.IsNullOrWhiteSpace(name) ||
            Call(id, "get_Guid") is not string guid || string.IsNullOrWhiteSpace(guid)) return false;
        key = name + " | " + guid;
        var qualitiesType = Load("GameDefinitions", "Jade.GameDefinitions.PieceQualities");
        var qualities = Constructor(qualitiesType, defType, ConfigType()).Invoke(new object[] { definition, config });
        if (Call(qualities, "get_IsProp") is not bool prop || !prop ||
            Call(qualities, "get_IsNonNpcCreature") is not bool creature || creature ||
            Call(qualities, "get_UsesHealth") is not bool health || !health ||
            Get(qualities, "isAttackableProp") is not bool attackable || !attackable ||
            Get(qualities, "isNPC") is not bool npc || npc ||
            Get(qualities, "isCreature") is not bool creatureTag || creatureTag ||
            Get(qualities, "isNonAttackableTeamlessProp") is not bool permanent || permanent) return false;
        // Preserve the same single-tile placement and occupancy rule as enemies.
        var footprint = HeroForms.FormFootprint(definition, 0f);
        if ((int)Get(footprint, "x") != 1 || (int)Get(footprint, "y") != 1) return false;
        var registry = context.Registry;
        if (registry.GetType().FullName != "Jade.GameDefinitions.PieceRegistry" ||
            Require(registry.GetType(), "GetPieceDefinition", false, defType, idType)
                .Invoke(registry, new[] { id }) is not UObject registered || registered == null || registered != definition) return false;
        team = Require(qualitiesType, "GetDefaultNonPlayerTeam", false, teamType).Invoke(qualities, null);
        return team != null && (team.ToString() == "None" || team.ToString() == "EnemyOfPlayers");
    }

    // Resolve the tile-effect registry from the current native board presenter,
    // not from a global cache or unrelated loaded ScriptableObjects.
    internal static Il2CppObjectBase CurrentTrapRegistry(Context context) => TrapRegistry(context);

    private static Il2CppObjectBase TrapRegistry(Context context)
    {
        if (!HouseRules.TryGetLevelEditorPicker(context, out var handler, out var reason))
            throw new InvalidOperationException(reason);
        var presenter = Get(handler, "boardPresenter");
        var state = Get(presenter, "gameState") as Il2CppObjectBase;
        if (state == null || state.Pointer != context.State.Pointer)
            throw new InvalidOperationException("Board presenter changed.");
        var effects = Get(presenter, "tileEffectPresenters");
        if (effects == null || effects.GetType().FullName != "Jade.GameView.TileEffectPresenters" ||
            Get(effects, "gameState") is not Il2CppObjectBase effectState || effectState.Pointer != context.State.Pointer)
            throw new InvalidOperationException("Current tile-effect presenter unavailable.");
        var registry = Get(effects, "tileEffectRegistry") as Il2CppObjectBase;
        if (registry == null || registry.Pointer == IntPtr.Zero || registry.GetType().FullName != "Jade.GameDefinitions.TileEffectRegistry")
            throw new InvalidOperationException("Current tile-effect registry unavailable.");
        return registry;
    }

    private static bool HasNativeType(Il2CppObjectBase value, Type type)
    {
        if (value == null || value.Pointer == IntPtr.Zero) return false;
        return FindCast(type).Invoke(value, null) is Il2CppObjectBase cast && cast.Pointer == value.Pointer;
    }

    // Read native registry/property lists without assuming a CLR collection ABI.
    private static (long Count, MethodInfo Item) NativeIndexedCollection(object collection, Type elementType, int max)
    {
        if (collection == null) return (0, null);
        var type = collection.GetType();
        var length = type.GetProperty("Count") ?? type.GetProperty("Length");
        if (length == null || length.GetIndexParameters().Length != 0)
            throw new InvalidOperationException("Native collection count binding unavailable.");
        long count = Convert.ToInt64(length.GetValue(collection));
        if (count < 0 || count > max) throw new InvalidOperationException("Native collection count outside supported bounds.");
        if (count == 0) return (0, null);
        var item = type.GetMethod("get_Item", BindingFlags.Public | BindingFlags.Instance,
            null, new[] { typeof(int) }, null) ??
            type.GetMethod("get_Item", BindingFlags.Public | BindingFlags.Instance,
                null, new[] { typeof(long) }, null);
        if (item == null || item.ReturnType != elementType || item.IsAbstract || item.ContainsGenericParameters)
            throw new InvalidOperationException("Native collection item binding unavailable.");
        return (count, item);
    }

    private static object NativeIndexedItem(object collection, MethodInfo item, int i)
    {
        object index = item.GetParameters()[0].ParameterType == typeof(long) ? (object)(long)i : i;
        return item.Invoke(collection, new[] { index });
    }

    // Register actual gameplay tile effects, not just simple damage-on-touch.
    // The game still decides targeting, duration, propagation and all actions.
    // Reserve the two native special-purpose IDs (verified metadata constants),
    // and reject gold award rules rather than spawn an incomplete loot record.
    private static bool ValidateTrap(Il2CppObjectBase registry, UObject definition, out object id, out string key, out string kind)
    {
        id = null; key = null; kind = "Not a registered tile effect";
        var defType = Load("GameDefinitions", "Jade.GameDefinitions.TileEffectDefinition");
        var idType = ModelType("TileEffectTypeId");
        if (registry == null || definition == null || !defType.IsInstanceOfType(definition)) return false;
        id = Call(definition, "get_TileEffectTypeId");
        if (!idType.IsInstanceOfType(id) || Call(id, "get_Id") is not string name || string.IsNullOrWhiteSpace(name) ||
            Call(id, "get_Guid") is not string guid || string.IsNullOrWhiteSpace(guid)) return false;
        if (Require(registry.GetType(), "GetTileEffectDefinition", false, defType, idType).Invoke(registry, new[] { id })
            is not UObject registered || registered == null || registered != definition) return false;
        key = name + " | " + guid;
        if (string.Equals(name, "Gold", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "AbilityTelegraph", StringComparison.OrdinalIgnoreCase))
        { kind = "Reserved native effect"; return false; }

        var labels = new List<string>();
        void Label(string value) { if (!labels.Contains(value)) labels.Add(value); }
        Type DefinitionType(string typeName) => Load("GameDefinitions", "Jade.GameDefinitions." + typeName);
        var penalty = Call(definition, "get_PenaltyType");
        var penaltyType = ModelType("TilePenaltyType");
        if (penalty != null && penaltyType.IsEnum && penalty.GetType() == penaltyType &&
            Enum.IsDefined(penaltyType, penalty) && penalty.ToString() != "NotHarmful")
            Label("Hazard");
        if (Call(definition, "get_BlocksVision") is bool blocksVision && blocksVision)
            Label("Vision");

        var triggers = new[]
        {
            (DefinitionType("TileEffectExecuteActionDefinitionOnTouch"), "Touch"),
            (DefinitionType("TileEffectExecuteActionDefinitionOnTick"), "Turn"),
            (DefinitionType("TileEffectExecuteActionDefinitionOnRemoval"), "Removal"),
            (DefinitionType("TileEffectExecuteActionDefinitionOnDamageTaken"), "Damage taken"),
            (DefinitionType("TileEffectExecuteActionDefinitionOnDamageDealt"), "Damage dealt")
        };
        var damage = DefinitionType("DealDamageActionDefinition");
        var statusEffect = DefinitionType("ApplyStatusEffectsActionDefinition");
        var sequence = DefinitionType("SequentialActionDefinition");
        var propagates = DefinitionType("TileEffectPropagatesOnTick");
        var removedOnTouch = DefinitionType("TileEffectRemovedByTouch");
        var gold = DefinitionType("TileEffectGiveAdditionalDataIntegerAsGoldWhenRemoved");
        var propertyType = DefinitionType("TileEffectDefinition+TileEffectProperty");
        var properties = Call(definition, "get_TileEffectProperties");
        var (count, item) = NativeIndexedCollection(properties, propertyType, 128);
        for (int i = 0; i < count; i++)
        {
            var property = Get(NativeIndexedItem(properties, item, i), "property") as Il2CppObjectBase;
            if (property == null || property.Pointer == IntPtr.Zero) continue;
            if (HasNativeType(property, gold))
            { kind = "Gold award rule"; return false; }
            if (HasNativeType(property, propagates)) Label("Spreading");
            if (HasNativeType(property, removedOnTouch)) Label("Touch removal");
            foreach (var (type, label) in triggers)
            {
                var trigger = FindCast(type).Invoke(property, null) as Il2CppObjectBase;
                if (trigger == null || trigger.Pointer != property.Pointer) continue;
                var action = Call(trigger, "get_ActionDefinition") as Il2CppObjectBase;
                if (action == null || action.Pointer == IntPtr.Zero) continue;
                Label(label);
                if (HasNativeType(action, damage)) Label("Damage");
                if (HasNativeType(action, statusEffect)) Label("Status");
                if (HasNativeType(action, sequence)) Label("Sequence");
            }
        }
        kind = labels.Count > 0 ? string.Join(", ", labels) : "No supported gameplay property";
        return labels.Count > 0;
    }

    private static Type PoiType(string name) => Load("GameDefinitions", "Jade.GameDefinitions." + name);
    private static Type CampaignType(string name) => PoiType("Campaign." + name);

    private static UObject PoiStep(Context context, out Il2CppObjectBase interactions)
    {
        interactions = null;
        if (!HouseRules.TryGetLevelEditorPicker(context, out var handler, out var reason))
            throw new InvalidOperationException(reason);
        var presenter = Get(handler, "boardPresenter");
        if (Get(presenter, "gameState") is not Il2CppObjectBase state || state.Pointer != context.State.Pointer)
            throw new InvalidOperationException("Board presenter changed.");
        var campaign = Get(presenter, "campaignRegistry");
        var campaignType = CampaignType("CampaignRegistry");
        var baseStep = CampaignType("ScenarioStepDefinition");
        var levelType = CampaignType("LevelScenarioStepDefinition");
        var selectionType = ModelType("GameState+ScenarioSelectionData");
        var selection = Get(context.State, "scenarioSelection");
        if (!campaignType.IsInstanceOfType(campaign) || !selectionType.IsInstanceOfType(selection))
            throw new InvalidOperationException("Current scenario selection unavailable.");
        // Native metadata v39 token 0x060017CC is a generic method:
        // bool TryGetScenarioStepDefinition<T>(ScenarioSelectionData, out T)
        // where T : ScenarioStepDefinition. A non-generic exact lookup cannot
        // bind the open T& parameter. Close the unique verified signature.
        MethodInfo lookup = null;
        if (!baseStep.IsAssignableFrom(levelType))
            throw new InvalidOperationException("Unexpected level scenario definition hierarchy.");
        foreach (var method in campaignType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (method.Name != "TryGetScenarioStepDefinition" || method.IsStatic || method.IsAbstract ||
                !method.IsGenericMethodDefinition || method.ReturnType != typeof(bool)) continue;
            var generic = method.GetGenericArguments();
            var parameters = method.GetParameters();
            if (generic.Length != 1 || parameters.Length != 2 ||
                parameters[0].ParameterType != selectionType ||
                parameters[1].ParameterType != generic[0].MakeByRefType()) continue;
            if (lookup != null) throw new InvalidOperationException("Ambiguous native generic scenario lookup.");
            var closed = method.MakeGenericMethod(levelType);
            var closedParameters = closed.GetParameters();
            if (closed.ContainsGenericParameters || closedParameters[0].ParameterType != selectionType ||
                closedParameters[1].ParameterType != levelType.MakeByRefType())
                throw new InvalidOperationException("Closed native level lookup signature unavailable.");
            lookup = closed;
        }
        if (lookup == null)
            throw new InvalidOperationException("Exact generic binding unavailable: CampaignRegistry.TryGetScenarioStepDefinition<T>.");
        var args = new[] { selection, (object)null };
        if (lookup.Invoke(campaign, args) is not bool found || !found ||
            args[1] is not Il2CppObjectBase native || native.Pointer == IntPtr.Zero ||
            FindCast(levelType).Invoke(native, null) is not UObject step || step == null || step.Pointer != native.Pointer)
            throw new InvalidOperationException("Current level scenario definition unavailable.");
        if (Get(step, "isTutorialLevel") is not bool tutorial || tutorial)
            throw new InvalidOperationException("Interactable placement is unavailable in tutorial levels.");
        interactions = Get(presenter, "interactionRegistry") as Il2CppObjectBase;
        if (interactions == null || interactions.Pointer == IntPtr.Zero ||
            !PoiType("InteractionRegistry").IsInstanceOfType(interactions))
            throw new InvalidOperationException("Current interaction registry unavailable.");
        return step;
    }

    // Both the piece and every attached interaction must resolve to their
    // current native registry definitions. Only ordinary native use actions
    // are eligible; never add encounters, exits or synthetic interactions.
    private static bool ValidatePoi(Context context, UObject config, Il2CppObjectBase interactions,
        UObject definition, out string key, out string rejection)
    {
        key = null;
        rejection = "Missing live piece registry, classification config or piece definition";
        var defType = PoiType("PieceDefinition");
        var idType = ModelType("PieceTypeId");
        if (context.Registry == null || config == null || definition == null ||
            !defType.IsInstanceOfType(definition)) return false;
        rejection = "Invalid registered piece ID";
        var id = Call(definition, "get_PieceTypeId");
        if (!idType.IsInstanceOfType(id) || Call(id, "get_Id") is not string name || string.IsNullOrWhiteSpace(name) ||
            Call(id, "get_Guid") is not string guid || string.IsNullOrWhiteSpace(guid)) return false;
        rejection = "Player-controlled or downable definition";
        if (Call(definition, "get_PlayerControllable") is not bool player || player ||
            Call(definition, "get_IsDownable") is not bool downable || downable) return false;
        rejection = "Piece definition is not the current registry entry";
        var registry = context.Registry;
        if (registry.GetType().FullName != "Jade.GameDefinitions.PieceRegistry" ||
            Require(registry.GetType(), "GetPieceDefinition", false, defType, idType).Invoke(registry, new[] { id })
            is not UObject registered || registered == null || registered != definition) return false;
        rejection = "Creature or NPC";
        var qualitiesType = PoiType("PieceQualities");
        var qualities = Constructor(qualitiesType, defType, ConfigType()).Invoke(new object[] { definition, config });
        if (Get(qualities, "isCreature") is not bool creature || creature ||
            Get(qualities, "isNPC") is not bool npc || npc) return false;
        rejection = "Not a single-tile piece";
        var footprint = HeroForms.FormFootprint(definition, 0f);
        if ((int)Get(footprint, "x") != 1 || (int)Get(footprint, "y") != 1) return false;

        rejection = "No native interactions";
        var interactionType = PoiType("InteractionDefinition");
        var interactionIdType = ModelType("InteractionId");
        var single = PoiType("SingleUseInteractionDefinition");
        var multiple = PoiType("MultipleUseInteractionDefinition");
        var list = Call(definition, "get_Interactions");
        var (count, item) = NativeIndexedCollection(list, interactionType, 128);
        if (count == 0) return false;
        for (int i = 0; i < count; i++)
        {
            rejection = "Missing or unregistered interaction";
            if (NativeIndexedItem(list, item, i) is not UObject interaction || interaction == null) return false;
            var interactionId = Call(interaction, "get_InteractionId");
            if (!interactionIdType.IsInstanceOfType(interactionId) ||
                Require(PoiType("InteractionRegistry"), "GetInteractionDefinition", false, interactionType, interactionIdType)
                    .Invoke(interactions, new[] { interactionId }) is not UObject registeredInteraction ||
                registeredInteraction == null || registeredInteraction != interaction) return false;
            rejection = "Unsupported interaction type: " + interaction.name;
            object action;
            if (FindCast(single).Invoke(interaction, null) is Il2CppObjectBase one && one.Pointer == interaction.Pointer)
                action = Call(one, "get_ActionDefinitionToExecute");
            else if (FindCast(multiple).Invoke(interaction, null) is Il2CppObjectBase many && many.Pointer == interaction.Pointer)
                action = Call(many, "get_ActionOnUse");
            else return false;
            rejection = "Missing native interaction action: " + interaction.name;
            if (action == null || Call(action, "get_ActionDefinition") is not UObject nativeAction || nativeAction == null) return false;
        }
        rejection = null;
        key = name + " | " + guid;
        return true;
    }

    private static object PoiLootId(object loot)
    {
        var idType = ModelType("LootTableId");
        if (loot != null && (!(loot is UObject asset) || asset != null))
        {
            var lootType = PoiType("LootTableType");
            if (!lootType.IsInstanceOfType(loot)) throw new InvalidOperationException("Unexpected native POI loot type.");
            var id = Require(PoiType("LootTableTypeHelper"), "GetDefaultLootTableTypeId", true, idType, lootType)
                .Invoke(null, new[] { loot });
            if (idType.IsInstanceOfType(id)) return id;
        }
        return Require(idType, "get_NoOverride", true, idType).Invoke(null, null);
    }

    private static List<Enemy> ReadPoiCatalog(Context context, ManualLogSource log)
    {
        var step = PoiStep(context, out var interactions);
        var config = ResolveConfig(context);
        var results = new List<Enemy>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int unreadable = 0, candidates = 0, omitted = 0;
        var inspectedMappings = new HashSet<(IntPtr, string, string)>();
        var mappingType = PoiType("POISceneElementsPrefabs");
        var elementType = PoiType("POISceneElement");
        var poiType = ModelType("POIType");

        void Inspect(object mapping, object loot)
        {
            if (mapping == null || (mapping is UObject asset && asset == null)) return;
            if (!mappingType.IsInstanceOfType(mapping) || mapping is not UObject mappingObject || mappingObject.Pointer == IntPtr.Zero)
                throw new InvalidOperationException("Unexpected POI mapping type.");
            var lootId = PoiLootId(loot);
            if (lootId == null || Call(lootId, "get_Id") is not string lootName)
                throw new InvalidOperationException("Native POI loot identity unavailable.");
            // Native sentinel IDs may have a null GUID. The sentinel is still
            // obtained from the native getter, never constructed by the editor.
            string lootGuid = Call(lootId, "get_Guid") as string ?? "";
            if (inspectedMappings.Count >= 128 || !inspectedMappings.Add((mappingObject.Pointer, lootName, lootGuid))) return;
            var elements = Get(mapping, "elements");
            var (count, item) = NativeIndexedCollection(elements, elementType, 128);
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var element = NativeIndexedItem(elements, item, i);
                    var kind = Get(element, "type");
                    if (kind == null || kind.GetType() != poiType || !poiType.IsEnum) continue;
                    string kindName = kind.ToString();
                    if (kindName != "Chest" && kindName != "HealingFountain") continue;
                    candidates++;
                    if (Get(element, "pieceDefinition") is not UObject def || def == null)
                    {
                        omitted++;
                        if (candidates <= 32) log?.LogInfo("BMF level editor POI catalogue: " + kindName + " | omitted: missing piece definition");
                        continue;
                    }
                    if (!ValidatePoi(context, config, interactions, def, out string key, out string rejection))
                    {
                        omitted++;
                        if (candidates <= 32) log?.LogInfo("BMF level editor POI catalogue: " + kindName + " " + def.name + " | omitted: " + rejection);
                        continue;
                    }
                    if (candidates <= 32) log?.LogInfo("BMF level editor POI catalogue: " + kindName + " " + def.name + " | eligible");
                    string label = kindName == "Chest" ? "Treasure chest" : "Healing fountain";
                    // A fountain does not need chest-specific loot variants.
                    var entryLoot = kindName == "Chest" ? lootId : PoiLootId(null);
                    string lootKey = kindName == "Chest" ? lootName + " | " + lootGuid : "default";
                    key = kindName + " | " + key + " | " + lootKey;
                    if (seen.Add(key))
                        results.Add(new Enemy(def, label + " - " + (def.name ?? key) +
                            (kindName == "Chest" && loot != null && (!(loot is UObject lootAsset) || lootAsset != null) ? " [" + lootName + "]" : ""), key,
                            poiStepPointer: step.Pointer, poiLoot: entryLoot, poiInteractionRegistryPointer: interactions.Pointer));
                }
                catch (Exception ex)
                {
                    if (++unreadable <= 5) log?.LogWarning("BMF level editor skipped POI: " + ex.GetBaseException().Message);
                }
            }
        }

        void InspectSafely(object mapping, object loot)
        {
            try { Inspect(mapping, loot); }
            catch (Exception ex)
            {
                if (++unreadable <= 5) log?.LogWarning("BMF level editor skipped POI mapping: " + ex.GetBaseException().Message);
            }
        }

        var defaultMapping = Get(step, "defaultPOISceneElementsPrefab");
        InspectSafely(defaultMapping, null);
        void InspectDefinitions(object definitions)
        {
            try
            {
                var (count, item) = NativeIndexedCollection(definitions, PoiType("POIDefinition"), ScanLimit);
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        var definition = NativeIndexedItem(definitions, item, i);
                        if (definition == null || (definition is UObject asset && asset == null)) continue;
                        var possible = Get(definition, "possiblePOITypes");
                        var general = ModelType("GeneralPOIType");
                        if (possible == null || possible.GetType() != general || !general.IsEnum) continue;
                        long mask = Convert.ToInt64(Enum.Parse(general, "General1x1POI"));
                        if ((Convert.ToInt64(possible) & mask) == 0) continue;
                        var mapping = Get(definition, "sceneElementsPrefabs");
                        if (mapping == null || (mapping is UObject mappingAsset && mappingAsset == null)) mapping = defaultMapping;
                        InspectSafely(mapping, Get(definition, "lootTable"));
                    }
                    catch (Exception ex)
                    {
                        if (++unreadable <= 5) log?.LogWarning("BMF level editor skipped authored POI: " + ex.GetBaseException().Message);
                    }
                }
            }
            catch (Exception ex)
            {
                if (++unreadable <= 5) log?.LogWarning("BMF level editor POI definition list unavailable: " + ex.GetBaseException().Message);
            }
        }
        InspectDefinitions(Get(step, "poiDefinitions"));
        var levelPois = Get(step, "levelPoisDefinition");
        if (levelPois is UObject levelAsset && levelAsset != null)
            InspectDefinitions(Get(levelPois, "poiDefinitions"));
        results.Sort(CompareEnemies);
        log?.LogInfo("BMF level editor: " + results.Count + " registered chests/fountains; " + inspectedMappings.Count +
            " mappings inspected; " + candidates + " chest/fountain candidates; " + omitted + " omitted; " +
            unreadable + " unreadable mappings or entries.");
        return results;
    }

    private void ScanPois(Context context)
    {
        pois.Clear();
        pois.AddRange(ReadPoiCatalog(context, log));
        ApplyFilter();
        poiCatalogStatus = pois.Count + " registered interactables available.";
        if (showPois) status = poiCatalogStatus;
    }

    private void ScanTraps(Context context)
    {
        traps.Clear();
        var registry = TrapRegistry(context);
        var type = Load("GameDefinitions", "Jade.GameDefinitions.TileEffectDefinition");
        var cast = FindCast(type);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var inspectedPointers = new HashSet<IntPtr>();
        int skipped = 0, omitted = 0, registryCount = 0, loadedCount = 0;
        bool capped = false;

        void Inspect(UObject def)
        {
            if (def == null || def.Pointer == IntPtr.Zero || inspectedPointers.Contains(def.Pointer)) return;
            if (inspectedPointers.Count >= ScanLimit) { capped = true; return; }
            inspectedPointers.Add(def.Pointer);
            try
            {
                bool eligible = ValidateTrap(registry, def, out _, out string key, out string kind);
                if (eligible && seen.Add(key))
                    traps.Add(new Enemy(def, (def.name ?? key) + " [" + kind + "]", key,
                        isTrap: true, trapRegistryPointer: registry.Pointer));
                if (!eligible) omitted++;
                // A bounded read-only inventory helps diagnose missing effects on future game logs.
                if (inspectedPointers.Count <= 128)
                    log.LogInfo("BMF level editor trap catalogue: " + (def.name ?? key ?? "(unnamed)") +
                        " | " + (eligible ? "eligible: " : "omitted: ") + kind);
            }
            catch (Exception ex)
            {
                if (++skipped <= 5) log.LogWarning("BMF level editor skipped trap definition: " + ex.GetBaseException().Message);
            }
        }

        // Prefer the registry's own already-loaded definitions. Retain the
        // proven v0.6.53 resource scan as a fallback/union if its list wrapper
        // is not indexable; every item still needs exact registry lookup proof.
        try
        {
            var definitions = Get(registry, "tileEffectDefinitions");
            var (count, item) = NativeIndexedCollection(definitions, type, ScanLimit);
            for (int i = 0; i < count; i++)
            {
                registryCount++;
                Inspect(NativeIndexedItem(definitions, item, i) as UObject);
            }
        }
        catch (Exception ex)
        {
            log.LogWarning("BMF level editor trap registry list unavailable; scanning loaded definitions: " + ex.GetBaseException().Message);
        }

        try
        {
            var objects = Resources.FindObjectsOfTypeAll(Il2CppType.From(type));
            if (objects != null)
                foreach (var obj in objects)
                {
                    if (++loadedCount > ScanLimit) { capped = true; break; }
                    if (obj == null) continue;
                    try { Inspect(cast.Invoke(obj, null) as UObject); }
                    catch (Exception ex)
                    {
                        if (++skipped <= 5) log.LogWarning("BMF level editor skipped trap asset: " + ex.GetBaseException().Message);
                    }
                }
        }
        catch (Exception ex)
        {
            // A failing asset scan must not discard already-proved registry entries.
            log.LogWarning("BMF level editor loaded trap scan unavailable: " + ex.GetBaseException().Message);
        }
        traps.Sort(CompareEnemies);
        ApplyFilter();
        log.LogInfo("BMF level editor: " + traps.Count + " registered traps/hazards; " +
            omitted + " omitted; " + skipped + " unreadable; " + registryCount +
            " registry entries; " + inspectedPointers.Count + " unique definitions inspected.");
        trapCatalogStatus = traps.Count + " registered traps/hazards available." +
            (skipped > 0 ? " | " + skipped + " unreadable." : "") +
            (capped ? " | Scan capped." : "");
        if (showTraps) status = trapCatalogStatus;
    }

    // Reject pre-existing effects rather than merge, replace or stack them.
    // Resolve the verified native (IntPoint2D, out collection) method exactly.
    internal static bool HasWallTileEffect(Context context, object point) => TryGetTileEffectsAt(context, point);
    private static bool TryGetTileEffectsAt(Context context, object point) => QueryTileEffects(context, point, out _);

    private static bool QueryTileEffects(Context context, object point, out object collection)
    {
        var effectsType = ModelType("TileEffects");
        var effects = Get(context.Board, "tileEffects");
        if (!effectsType.IsInstanceOfType(effects))
            throw new InvalidOperationException("Live tile-effect collection unavailable.");
        MethodInfo query = null;
        foreach (var candidate in effectsType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (candidate.Name != "TryGetTileEffectsAt" || candidate.ReturnType != typeof(bool) ||
                candidate.IsAbstract || candidate.ContainsGenericParameters) continue;
            var args = candidate.GetParameters();
            if (args.Length != 2 || args[0].Name != "point" || args[0].ParameterType != ModelType("IntPoint2D") ||
                args[1].Name != "tileEffects" || !args[1].ParameterType.IsByRef) continue;
            if (query != null) throw new InvalidOperationException("Ambiguous tile-effect query.");
            query = candidate;
        }
        if (query == null) throw new InvalidOperationException("Native tile-effect query unavailable.");
        var arguments = new[] { point, (object)null };
        bool found = (bool)query.Invoke(effects, arguments);
        collection = arguments[1];
        return found;
    }

    // The native model stores tile effects separately from occupied pieces.
    // Do not choose arbitrarily among stacked effects. Native removal triggers
    // are bypassed for the specifically confirmed editor coroutine.
    internal static (Il2CppObjectBase Effect, string Key, UObject Definition) ValidateTileEffect(
        Context context, int x, int y, Il2CppObjectBase registry)
    {
        var point = new BoardReader(context).Point(x, y);
        if (!QueryTileEffects(context, point, out var collection) || collection == null)
            throw new InvalidOperationException("No trap or hazard at this tile.");
        var (count, item) = NativeIndexedCollection(collection, ModelType("TileEffectInstance"), 128);
        if (count != 1)
            throw new InvalidOperationException("Stacked or unreadable tile effects are protected.");
        if (NativeIndexedItem(collection, item, 0) is not Il2CppObjectBase effect || effect.Pointer == IntPtr.Zero)
            throw new InvalidOperationException("Native tile-effect identity unavailable.");
        var state = Get(effect, "state");
        var id = Get(state, "tileEffectTypeId");
        var defType = PoiType("TileEffectDefinition");
        if (registry == null || !ModelType("TileEffectTypeId").IsInstanceOfType(id) ||
            Require(registry.GetType(), "GetTileEffectDefinition", false, defType, ModelType("TileEffectTypeId"))
                .Invoke(registry, new[] { id }) is not UObject definition || definition == null ||
            !ValidateTrap(registry, definition, out _, out string key, out _))
            throw new InvalidOperationException("Protected or unregistered tile effect.");
        var effectPoint = Get(effect, "point");
        if ((int)Get(effectPoint, "x") != x || (int)Get(effectPoint, "y") != y)
            throw new InvalidOperationException("Tile-effect position changed.");
        if (Get(state, "turnCount") is not int turns || Get(state, "turnLifespan") is not int lifespan)
            throw new InvalidOperationException("Tile-effect lifetime unavailable.");
        return (effect, key + " | " + Get(state, "team") + " | " + turns + " | " + lifespan, definition);
    }

    internal static string ValidatePoiIdentity(Context live, object piece)
    {
        if (piece is not Il2CppObjectBase native || native.Pointer == IntPtr.Zero ||
            !ModelType("Piece").IsInstanceOfType(piece) ||
            Get(piece, "isPlayerControlled") is not bool player || player ||
            Get(piece, "isDownable") is not bool downable || downable ||
            Get(piece, "isTransformedPiece") is not bool transformed || transformed ||
            Get(piece, "isPOI") is not bool poi || !poi ||
            Get(piece, "team")?.ToString() != "None")
            throw new InvalidOperationException("Protected interactable.");
        var none = Require(ModelType("PlayerId"), "get_None", true, ModelType("PlayerId")).Invoke(null, null);
        if (Call(Get(piece, "ownerId"), "get_Id") is not ulong owner ||
            Call(none, "get_Id") is not ulong unowned || owner != unowned ||
            Call(Get(piece, "pieceId"), "get_Id") is not int id || id < 0)
            throw new InvalidOperationException("Interactable identity unavailable.");
        var typeId = Get(piece, "typeId");
        var defType = PoiType("PieceDefinition");
        if (live.Registry == null || !ModelType("PieceTypeId").IsInstanceOfType(typeId) ||
            Call(typeId, "get_Id") is not string name || string.IsNullOrWhiteSpace(name) ||
            Call(typeId, "get_Guid") is not string guid || string.IsNullOrWhiteSpace(guid) ||
            Require(live.Registry.GetType(), "GetPieceDefinition", false, defType, ModelType("PieceTypeId"))
                .Invoke(live.Registry, new[] { typeId }) is not UObject definition || definition == null)
            throw new InvalidOperationException("Registered interactable unavailable.");
        var size = HeroForms.FormFootprint(definition, 0f);
        if ((int)Get(size, "x") != 1 || (int)Get(size, "y") != 1)
            throw new InvalidOperationException("Multi-tile interactables are protected.");
        return name + " | " + guid;
    }
    // Verify a chest/fountain by the current level's native POI catalogue,
    // not by when it was placed. Other authored POI kinds remain protected.
    internal static string ValidateRemovablePoi(Context live, object piece)
    {
        string key = ValidatePoiIdentity(live, piece);
        var typeId = Get(piece, "typeId");
        var defType = PoiType("PieceDefinition");
        var definition = Require(live.Registry.GetType(), "GetPieceDefinition", false, defType, ModelType("PieceTypeId"))
            .Invoke(live.Registry, new[] { typeId }) as UObject;
        if (definition == null || definition.Pointer == IntPtr.Zero)
            throw new InvalidOperationException("Current interactable definition unavailable.");
        foreach (var candidate in ReadPoiCatalog(live, null))
            if (candidate.IsPoi && candidate.Definition != null && candidate.Definition.Pointer == definition.Pointer)
                return key;
        throw new InvalidOperationException("Only registered treasure chests and healing fountains can be deleted.");
    }

    private static bool ValidateFormDefinition(Context context, UObject config, UObject definition, out object id, out string key, out string formSize) =>
        ValidateFormDefinition(context.Registry, config, definition, false, out id, out key, out formSize);

    private static bool ValidateFormDefinition(Il2CppObjectBase registry, UObject config, UObject definition, bool menuPreview,
        out object id, out string key, out string formSize)
    {
        id = null; key = formSize = null;
        if (registry == null || definition == null || (config == null && !menuPreview)) return false;
        var defType = Load("GameDefinitions", "Jade.GameDefinitions.PieceDefinition");
        var idType = ModelType("PieceTypeId");
        if (!defType.IsInstanceOfType(definition)) return false;
        id = Call(definition, "get_PieceTypeId");
        if (!idType.IsInstanceOfType(id) || Call(id, "get_Id") is not string name || string.IsNullOrWhiteSpace(name) ||
            Call(id, "get_Guid") is not string guid || string.IsNullOrWhiteSpace(guid)) return false;
        key = name + " | " + guid;
        if (Call(definition, "get_Hp") is not int hp || hp <= 0) return false;
        var footprint = HeroForms.FormFootprint(definition, 0f);
        formSize = Get(footprint, "x") + "x" + Get(footprint, "y");
        if (Require(registry.GetType(), "GetPieceDefinition", false, defType, idType)
            .Invoke(registry, new[] { id }) is not UObject registered || registered == null || registered != definition) return false;
        // Some menu scenes do not load the gameplay tag config. In that
        // case list only registered, living AI definitions as previews.
        // The full native creature/health/fit checks still run on the board.
        if (config == null)
            return menuPreview && Call(definition, "get_AiBehaviourDefinition") is Il2CppObjectBase ai &&
                ai.Pointer != IntPtr.Zero && Load("GameDefinitions", "Jade.GameDefinitions.PieceAIBehaviourDefinition").IsInstanceOfType(ai);
        var qualitiesType = Load("GameDefinitions", "Jade.GameDefinitions.PieceQualities");
        var qualities = Constructor(qualitiesType, defType, ConfigType()).Invoke(new object[] { definition, config });
        return Call(qualities, "get_IsNonNpcCreature") is bool creature && creature &&
            Call(qualities, "get_UsesHealth") is bool health && health;
    }

    internal static bool ValidateRegisteredStartingForm(Context context, UObject definition) =>
        Call(definition, "get_PlayerControllable") is bool controllable && !controllable &&
        ValidateFormDefinition(context, ResolveConfig(context), definition, out _, out _, out _);

    internal static bool ValidateMenuStartingForm(Il2CppObjectBase registry, UObject config, UObject definition,
        out object id, out string key, out string size)
    {
        id = null; key = size = null;
        return definition != null && Call(definition, "get_PlayerControllable") is bool controllable && !controllable &&
            ValidateFormDefinition(registry, config, definition, true, out id, out key, out size);
    }

    internal static MethodInfo FindCast(Type type)
    {
        MethodInfo cast = null;
        foreach (var method in typeof(Il2CppObjectBase).GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (method.Name != "TryCast" || !method.IsGenericMethodDefinition ||
                method.GetGenericArguments().Length != 1 || method.GetParameters().Length != 0) continue;
            if (cast != null) throw new InvalidOperationException("Ambiguous definition cast.");
            cast = method.MakeGenericMethod(type);
        }
        if (cast == null) throw new InvalidOperationException("Native checked cast unavailable: " + type.Name);
        return cast;
    }

    private void ScanEnemies(Context context, UObject config)
    {
        var type = Load("GameDefinitions", "Jade.GameDefinitions.PieceDefinition");
        if (!typeof(UObject).IsAssignableFrom(type)) throw new InvalidOperationException("Invalid definition type.");
        var cast = FindCast(type);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var seenForms = new HashSet<string>(StringComparer.Ordinal);
        var seenProps = new HashSet<string>(StringComparer.Ordinal);
        int propSkipped = 0;
        var objects = Resources.FindObjectsOfTypeAll(Il2CppType.From(type));
        int inspected = 0, skipped = 0;
        if (objects != null)
            foreach (var obj in objects)
            {
                if (++inspected > ScanLimit) break;
                if (obj == null) continue;
                try
                {
                    var def = cast.Invoke(obj, null) as UObject;
                    if (!showForms && ValidateEnemy(context, config, def, out _, out _, out string key) && seen.Add(key))
                        enemies.Add(new Enemy(def, def.name ?? key, key));
                    if (!showForms)
                    {
                        // A missing prop binding must never suppress the existing enemy catalogue.
                        try
                        {
                            if (ValidateProp(context, config, def, out _, out _, out string propKey) && seenProps.Add(propKey))
                                props.Add(new Enemy(def, def.name ?? propKey, propKey, isProp: true));
                        }
                        catch (Exception ex)
                        {
                            if (++propSkipped == 1) log.LogWarning("BMF level editor skipped prop definition: " + ex.GetBaseException().Message);
                        }
                    }
                    if (showForms && plugin.HeroFormsEnabled && ValidateFormDefinition(context, config, def, out _, out string formKey, out string formSize) && seenForms.Add(formKey))
                        forms.Add(new Enemy(def, (def.name ?? formKey) + " [" + formSize + "]", formKey,
                            Call(def, "get_PlayerControllable") is bool controllable && !controllable));
                }
                catch (Exception ex)
                {
                    if (++skipped == 1) log.LogWarning("BMF level editor skipped enemy definition: " + ex.GetBaseException().Message);
                }
            }
        enemies.Sort(CompareEnemies);
        props.Sort(CompareEnemies);
        forms.Sort(CompareEnemies);
        ApplyFilter();
        status = (showForms ? forms.Count + " eligible hero forms / " : enemies.Count + " eligible enemies, " + props.Count + " destructible props / ") + Math.Min(inspected, ScanLimit) + " scanned" +
            (inspected > ScanLimit ? " (capped)" : "") + (skipped > 0 ? " | " + skipped + " unreadable" : "") + ".";
        log.LogInfo("BMF level editor: " + status + " Source: current HUD registry and loaded native classification config.");
        if (!showForms && propSkipped > 0) log.LogInfo("BMF level editor: " + propSkipped + " unreadable prop candidates.");
    }
    private void ScanTerrain(Context live)
    {
        terrain.Clear();
        try
        {
            foreach (var entry in TerrainEditor.Scan(live))
                terrain.Add(new Enemy(entry.Source, entry.Name, entry.Key, terrainEntry: entry));
            terrainCatalogStatus = terrain.Count + " loaded terrain models (visual only).";
        }
        catch (Exception ex)
        {
            terrainCatalogStatus = "Terrain catalogue unavailable: " + ex.GetBaseException().Message;
            log.LogWarning("BMF " + terrainCatalogStatus);
        }
        ApplyFilter();
        if (showTerrain) status = terrainCatalogStatus;
    }

    private static int CompareEnemies(Enemy a, Enemy b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    private void ApplyFilter()
    {
        matches.Clear();
        foreach (var enemy in (showForms ? forms : showTerrain ? terrain : showPois ? pois : showTraps ? traps : showProps ? props : enemies))
            if (enemy.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || enemy.Key.Contains(filter, StringComparison.OrdinalIgnoreCase))
                matches.Add(enemy);
        enemyPage = 0;
    }

    // IL2CPP value types may appear as managed wrappers; construct an actual
    // default value, never pass a null wrapper in place of a native struct.
    private static object NativeDefault(Type type)
    {
        if (type.IsValueType) return Activator.CreateInstance(type);
        for (var t = type; t != null; t = t.BaseType)
            if (t.FullName == "Il2CppSystem.ValueType")
                return Constructor(type).Invoke(null);
        return null;
    }

    private static object MakeSpawnData(object id, object point, object team, bool isPoi = false, object poiLoot = null)
    {
        var type = ModelType("SpawnData");
        var player = ModelType("PlayerId");
        string[] names = { "pieceTypeId", "position", "orientation", "owner", "team", "isPlayerControlled",
            "pieceToReplace", "customPieceId", "summonerId", "poseState", "isPOI", "poiMarkerPosition",
            "characterSheetId", "awakeAI", "statusEffectTypesWithDuration", "forceFollowPlayersAiBehaviour",
            "isTransformedPiece", "modifiedStats", "spawnAnimation", "lootTableOverride", "lootChanceOverride",
            "customBaseplateId", "isElite", "additionCardSpawnData" };
        ConstructorInfo ctor = null;
        foreach (var candidate in type.GetConstructors())
        {
            var p = candidate.GetParameters();
            if (p.Length != names.Length || p[0].ParameterType != ModelType("PieceTypeId") ||
                p[1].ParameterType != ModelType("IntPoint2D") || p[2].ParameterType != typeof(float) ||
                p[3].ParameterType != player || p[4].ParameterType != ModelType("Team") || p[5].ParameterType != typeof(bool)) continue;
            bool exact = true;
            for (int i = 0; i < names.Length; i++) exact &= p[i].Name == names[i];
            if (!exact) continue;
            foreach (int i in new[] { 10, 13, 15, 16, 22 }) exact &= p[i].ParameterType == typeof(bool);
            if (!exact) continue;
            if (ctor != null) throw new InvalidOperationException("Ambiguous spawn data constructor.");
            ctor = candidate;
        }
        if (ctor == null) throw new InvalidOperationException("Verified spawn data signature unavailable.");
        var parameters = ctor.GetParameters();
        var args = new object[names.Length];
        args[0] = id; args[1] = point; args[2] = 0f;
        args[3] = Require(player, "get_None", true, player).Invoke(null, null);
        if (args[3] == null) throw new InvalidOperationException("No native unowned player ID.");
        args[4] = team; args[5] = false;
        // The supplied build's native optional values are default(T)/false.
        for (int i = 6; i < args.Length; i++) args[i] = NativeDefault(parameters[i].ParameterType);
        if (isPoi)
        {
            if (poiLoot == null || parameters[19].ParameterType != ModelType("LootTableId") ||
                !parameters[19].ParameterType.IsInstanceOfType(poiLoot))
                throw new InvalidOperationException("Exact POI loot binding unavailable.");
            args[10] = true;
            // The optional POI marker is not required for a native interaction.
            // If the wrapper exposes a direct point, use the chosen root tile.
            if (parameters[11].ParameterType.IsInstanceOfType(point)) args[11] = point;
            args[19] = poiLoot;
        }
        return ctor.Invoke(args);
    }

    // Generated interop classes can implement a native IL2CPP interface
    // without implementing the corresponding CLR wrapper type. Validate with
    // the same native checked cast used for current room and asset proof.
    internal static object CheckedRequest(object message, Type messageType, Type requestType)
    {
        if (!messageType.IsInstanceOfType(message) || message is not Il2CppObjectBase native || native.Pointer == IntPtr.Zero)
            throw new InvalidOperationException("Native request construction failed: " + messageType.Name);
        var cast = FindCast(requestType).Invoke(native, null) as Il2CppObjectBase;
        if (cast == null || cast.Pointer != native.Pointer || !requestType.IsInstanceOfType(cast))
            throw new InvalidOperationException("Native IRequest cast failed: " + messageType.Name);
        return cast;
    }

    private void SpawnPoi(SpawnCommand command)
    {
        if (!plugin.VerifiedGame || !showPois || showForms || !command.Enemy.IsPoi)
            throw new InvalidOperationException("Interactable placement not authorized.");
        if (!HouseRules.TryGetLevelEditorContext(out var live, out var reason) || !command.Snapshot.SameSession(live))
            throw new InvalidOperationException("Interactable placement rejected: " + reason);
        if (!HouseRules.TryGetLevelEditorPicker(live, out var handler, out reason))
            throw new InvalidOperationException(reason);
        RequireMapIdle(handler);
        var board = new BoardReader(live);
        var tile = board.Read(command.Tile.X, command.Tile.Y);
        var point = board.Point(tile.X, tile.Y);
        if (!tile.Available || !board.CanSpawnPieceOnPosition(point) || TryGetTileEffectsAt(live, point))
            throw new InvalidOperationException("Interactable needs a free walkable tile without another effect.");
        Enemy chosen = null;
        foreach (var candidate in ReadPoiCatalog(live, log))
            if (candidate.Key == command.Enemy.Key && candidate.PoiStepPointer == command.Enemy.PoiStepPointer &&
                candidate.PoiInteractionRegistryPointer == command.Enemy.PoiInteractionRegistryPointer &&
                candidate.Definition != null && candidate.Definition == command.Enemy.Definition)
            { chosen = candidate; break; }
        if (chosen == null) throw new InvalidOperationException("Selected interactable is no longer available in this level.");
        var id = Call(chosen.Definition, "get_PieceTypeId");
        var team = Enum.Parse(ModelType("Team"), "None");
        var roomType = Load("Jade.Networking", "Jade.Networking.LocalNetworkRoom");
        var requestType = Load("Jade.Messaging", "Jade.Messaging.IRequest");
        var messageType = Load("Jade.Messaging", "Jade.Messaging.RequestSpawnPiece");
        if (!roomType.IsInstanceOfType(live.Room))
            throw new InvalidOperationException("Native local interactable room unavailable.");
        var send = Require(roomType, "Send", false, typeof(void), requestType);
        var data = MakeSpawnData(id, point, team, isPoi: true, poiLoot: chosen.PoiLoot);
        var message = Constructor(messageType, ModelType("SpawnData")).Invoke(new[] { data });
        var request = CheckedRequest(message, messageType, requestType);
        if (!HouseRules.TryGetLevelEditorContext(out var final, out reason) || !live.SameSession(final) ||
            PoiStep(final, out var finalInteractions).Pointer != chosen.PoiStepPointer ||
            finalInteractions.Pointer != chosen.PoiInteractionRegistryPointer)
            throw new InvalidOperationException("Session changed before interactable dispatch: " + reason);
        if (Call(live.Room, "get_HasRequestsInQueue") is not bool busy || busy)
            throw new InvalidOperationException("Local room busy; retry manually.");
        send.Invoke(live.Room, new[] { request });
        log.LogInfo("BMF level editor POI request submitted: " + chosen.Name + " at " + tile.X + "," + tile.Y);
        selectedTile = null; confirming = false;
        if (mapMode == 1)
        {
            snapshot = live;
            status = "Interactable request submitted. Check the game; middle-click another tile.";
        }
        else
        {
            selectedEnemy = null;
            cells = new TileCell[WindowSize, WindowSize]; snapshot = null;
            status = "Interactable request submitted. Check the game, then Refresh.";
        }
    }

    private void SpawnTrap(SpawnCommand command)
    {
        if (!plugin.VerifiedGame || !showTraps || showForms || !command.Enemy.IsTrap)
            throw new InvalidOperationException("Trap placement not authorized.");
        if (!HouseRules.TryGetLevelEditorContext(out var live, out var reason) || !command.Snapshot.SameSession(live))
            throw new InvalidOperationException("Trap placement rejected: " + reason);
        if (!HouseRules.TryGetLevelEditorPicker(live, out var handler, out reason))
            throw new InvalidOperationException(reason);
        RequireMapIdle(handler);
        var board = new BoardReader(live);
        var tile = board.Read(command.Tile.X, command.Tile.Y);
        var point = board.Point(tile.X, tile.Y);
        if (!tile.Available || TryGetTileEffectsAt(live, point))
            throw new InvalidOperationException("Trap needs a free walkable tile without another effect.");
        var registry = TrapRegistry(live);
        if (registry.Pointer != command.Enemy.TrapRegistryPointer ||
            !ValidateTrap(registry, command.Enemy.Definition, out object id, out string key, out _) || key != command.Enemy.Key)
            throw new InvalidOperationException("Selected trap is no longer registered or eligible.");
        var roomType = Load("Jade.Networking", "Jade.Networking.LocalNetworkRoom");
        var requestType = Load("Jade.Messaging", "Jade.Messaging.IRequest");
        var messageType = Load("Jade.Messaging", "Jade.Messaging.RequestSpawnTileEffect");
        if (!roomType.IsInstanceOfType(live.Room))
            throw new InvalidOperationException("Native local trap room unavailable.");
        var send = Require(roomType, "Send", false, typeof(void), requestType);
        var message = Constructor(messageType, ModelType("IntPoint2D"), ModelType("TileEffectTypeId")).Invoke(new[] { point, id });
        var request = CheckedRequest(message, messageType, requestType);
        if (Call(live.Room, "get_HasRequestsInQueue") is not bool busy || busy)
            throw new InvalidOperationException("Local room busy; retry manually.");
        if (!HouseRules.TryGetLevelEditorContext(out var final, out reason) || !live.SameSession(final) ||
            TrapRegistry(final).Pointer != registry.Pointer)
            throw new InvalidOperationException("Session changed before trap dispatch: " + reason);
        send.Invoke(live.Room, new[] { request });
        log.LogInfo("BMF level editor trap request submitted: " + command.Enemy.Name + " at " + tile.X + "," + tile.Y);
        selectedTile = null; confirming = false;
        if (mapMode == 1)
        {
            snapshot = live;
            status = "Trap request submitted. Check the game; middle-click another tile.";
        }
        else
        {
            selectedEnemy = null;
            cells = new TileCell[WindowSize, WindowSize]; snapshot = null;
            status = "Trap request submitted. Check the game, then Refresh.";
        }
    }

    private static float MeasureTerrainSpacing(BoardReader board, object handler,TileCell tile,Vector3 anchor)
    {
        // Actual neighbour centres are preferred, when they exist.
        foreach (var offset in WallDirections)
        {
            long x=(long)tile.X+offset.X,y=(long)tile.Y+offset.Y;
            if (x<int.MinValue || x>int.MaxValue || y<int.MinValue || y>int.MaxValue || !board.Read((int)x,(int)y).Exists) continue;
            var next=TerrainEditor.BoardPositionToWorld(handler,board.Point((int)x,(int)y));
            float spacing=TerrainEditor.HorizontalSpacing(anchor,next);
            if (TerrainEditor.ValidSpacing(spacing)) return spacing;
        }
        return TerrainEditor.SubTileSpacing(handler,tile.X,tile.Y);
    }

    private void SpawnTerrain(SpawnCommand command)
    {
        try
        {
            if (!showTerrain || command.Enemy.TerrainEntry == null || !plugin.VerifiedGame ||
                !HouseRules.TryGetLevelEditorContext(out var live,out _) || !command.Snapshot.SameSession(live) ||
                !HouseRules.TryGetLevelEditorPicker(live,out var handler,out _))
                throw new InvalidOperationException("Terrain placement session changed.");
            RequireMapIdle(handler);
            var board = new BoardReader(live);
            var tile = board.Read(command.Tile.X,command.Tile.Y);
            var point = board.Point(tile.X,tile.Y);
            if (!tile.Available || TryGetTileEffectsAt(live,point))
                throw new InvalidOperationException("Terrain needs a free tile without an effect.");
            var anchor = TerrainEditor.BoardPositionToWorld(handler,point);
            float spacing=MeasureTerrainSpacing(board,handler,tile,anchor);
            if (!TerrainEditor.ValidSpacing(spacing))
            {
                // Sparse grid pages can contain an isolated anchor. Try other
                // real tile centres from this bounded current snapshot.
                foreach (var candidate in cells)
                {
                    if (candidate?.Exists!=true) continue;
                    var currentTile=board.Read(candidate.X,candidate.Y);
                    if (!currentTile.Exists) continue;
                    var world=TerrainEditor.BoardPositionToWorld(handler,board.Point(candidate.X,candidate.Y));
                    spacing=MeasureTerrainSpacing(board,handler,currentTile,world);
                    if (TerrainEditor.ValidSpacing(spacing)) break;
                }
            }
            var cameraRoot=Call(Get(handler,"cameraControlModel"),"get_ActiveCamera");
            if (Call(cameraRoot,"get_Camera") is not Camera camera || camera==null)
                throw new InvalidOperationException("Game camera unavailable.");
            TerrainEditor.Place(live,command.Enemy.TerrainEntry,tile.X,tile.Y,anchor,spacing,command.TerrainRotation,command.TerrainSize,camera);
            selectedTile = null; confirming = false;
            status = "Terrain placed (visual only). Select another tile.";
        }
        catch (Exception ex)
        {
            status = "Terrain rejected: " + ex.GetBaseException().Message;
            log.LogInfo("BMF " + status);
        }
    }

    private void Spawn(SpawnCommand command)
    {
        if (command.Enemy.TerrainEntry != null) { SpawnTerrain(command); return; }
        if (command.Enemy.IsTrap) { SpawnTrap(command); return; }
        if (command.Enemy.IsPoi) { SpawnPoi(command); return; }
        if (showTraps || showPois || showTerrain) throw new InvalidOperationException("Placement category changed.");
        if (!plugin.VerifiedGame) throw new InvalidOperationException("Spawn rejected: unverified build.");
        if (!HouseRules.TryGetLevelEditorContext(out var live, out var reason))
            throw new InvalidOperationException("Spawn rejected: " + reason);
        if (!command.Snapshot.SameSession(live)) throw new InvalidOperationException("Session changed. Refresh.");
        if (mapMode == 1)
        {
            if (!HouseRules.TryGetLevelEditorPicker(live, out var handler, out reason))
                throw new InvalidOperationException(reason);
            RequireMapIdle(handler);
        }
        var board = new BoardReader(live);
        var tile = board.Read(command.Tile.X, command.Tile.Y);
        var point = board.Point(tile.X, tile.Y);
        if (!tile.Available || !board.CanSpawnPieceOnPosition(point))
            throw new InvalidOperationException("Tile no longer available for spawn.");
        var config = ResolveConfig(live);
        object id, team;
        string key;
        bool eligible = command.Enemy.IsProp
            ? ValidateProp(live, config, command.Enemy.Definition, out id, out team, out key)
            : ValidateEnemy(live, config, command.Enemy.Definition, out id, out team, out key);
        if (!eligible || key != command.Enemy.Key || command.Enemy.IsProp != showProps)
            throw new InvalidOperationException("Selected definition is no longer eligible.");
        string kind = command.Enemy.IsProp ? "Prop" : "Enemy";
        var roomType = Load("Jade.Networking", "Jade.Networking.LocalNetworkRoom");
        var requestType = Load("Jade.Messaging", "Jade.Messaging.IRequest");
        var messageType = Load("Jade.Messaging", "Jade.Messaging.RequestSpawnPiece");
        if (!roomType.IsInstanceOfType(live.Room))
            throw new InvalidOperationException("Native local spawn room type unavailable.");
        var send = Require(roomType, "Send", false, typeof(void), requestType);
        var data = MakeSpawnData(id, point, team);
        var message = Constructor(messageType, ModelType("SpawnData")).Invoke(new[] { data });
        var request = CheckedRequest(message, messageType, requestType);
        if (Call(live.Room, "get_HasRequestsInQueue") is not bool busy || busy)
            throw new InvalidOperationException("Local room busy; refresh and retry manually.");
        // Recheck the live scope immediately before dispatch. Do not call the
        // spawner directly or bypass the normal request handler.
        if (!HouseRules.TryGetLevelEditorContext(out var final, out reason) || !live.SameSession(final))
            throw new InvalidOperationException("Session changed before dispatch: " + reason);
        send.Invoke(live.Room, new[] { request });
        log.LogInfo("BMF level editor " + (command.Enemy.IsProp ? "prop" : "enemy") + " request submitted: " + command.Enemy.Name + " at " + tile.X + "," + tile.Y);
        selectedTile = null; confirming = false;
        if (mapMode == 1)
        {
            snapshot = live;
            status = kind + " request submitted. Check the game; middle-click another tile.";
        }
        else
        {
            selectedEnemy = null;
            cells = new TileCell[WindowSize, WindowSize]; snapshot = null;
            status = kind + " request submitted. Check the game, then Refresh.";
        }
    }

    private static void RequireMapIdle(object handler)
    {
        var signal = Get(handler, "requestProcessingSignalReader");
        if (Call(signal, "get_IsProcessingRequests") is not bool processing || processing)
            throw new InvalidOperationException("Game is processing an action; wait and try again.");
        if (Call(handler, "get_IsGrabbingWithPointer") is not bool grabbing || grabbing)
            throw new InvalidOperationException("Release the currently grabbed piece first.");
    }

    private void ClearWallSelection()
    {
        wallSource = null; wallTarget = null; pendingWall = null;
        wallGridPick = null; wallRefreshAfterEdit = false; wallFindRequested = false; wallChoices.Clear();
    }

    private static bool WallGridAdjacent(TileCell a, TileCell b) => a != null && b != null &&
        Math.Abs((long)a.X - b.X) + Math.Abs((long)a.Y - b.Y) == 1;

    // Resolve all four sides on the main-thread tick, never inside OnGUI.
    // Heights, occupancy, protected flags and original walls are checked by
    // the same native validation used immediately before a confirmed edit.
    private void BuildWallChoices(Context live, TileCell anchor)
    {
        wallChoices.Clear();
        if (anchor == null || !anchor.Available) return;
        var reader = new BoardReader(live);
        foreach (var direction in WallDirections)
        {
            long x = (long)anchor.X + direction.X, y = (long)anchor.Y + direction.Y;
            if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue) continue;
            var neighbour = reader.Read((int)x, (int)y);
            if (!neighbour.Available || !WallEditor.SameHeight(anchor.Height, neighbour.Height)) continue;
            if (WallEditor.TryPrepare(live, anchor.X, anchor.Y, neighbour.X, neighbour.Y, out var edge))
                wallChoices.Add((neighbour.X, neighbour.Y), edge);
        }
    }

    private void SelectWallTile(Context live, TileCell tile)
    {
        if (!ObjectRelocator.WallReady) throw new InvalidOperationException("Native wall editing unavailable.");
        wallTarget = null;
        if (!tile.Available) throw new InvalidOperationException("Select a free walkable tile.");
        if (!WallGridAdjacent(wallSource, tile))
        {
            wallSource = tile;
            BuildWallChoices(live, tile);
            if (wallChoices.Count == 1)
            {
                wallTarget = wallChoices.Values.First();
                status = wallTarget.Remove ? "Valid wall selected. Confirm removal." : "Valid edge selected. Confirm placement.";
            }
            else status = wallChoices.Count == 0 ? "No valid sides. Try Find valid wall." : "Choose a green tile or available direction.";
        }
        else
        {
            // A cached green choice is only a preview; Prepare rechecks live state.
            BuildWallChoices(live, new BoardReader(live).Read(wallSource.X, wallSource.Y));
            if (!wallChoices.ContainsKey((tile.X, tile.Y)))
            { status = "That side is unavailable. Choose a green side or Find valid wall."; return; }
            wallTarget = WallEditor.Prepare(live, wallSource.X, wallSource.Y, tile.X, tile.Y);
            status = wallTarget.Remove ? "Editor wall selected. Confirm removal." : "Free edge selected. Confirm placement.";
        }
        selectedTile = tile;
    }

    // Find a valid edge on the visible grid. Bounded to the current 8x8
    // window; the first match is only selected, never dispatched.
    private void FindValidWall()
    {
        ClearWallSelection();
        try
        {
            if (!HouseRules.TryGetLevelEditorContext(out var live, out var reason) || snapshot == null || !snapshot.SameSession(live))
                throw new InvalidOperationException("Wall editor session changed: " + reason);
            if (!HouseRules.TryGetLevelEditorPicker(live, out var handler, out reason))
                throw new InvalidOperationException(reason);
            RequireMapIdle(handler);
            RefreshWallGrid(0, 0);
            int freePairs = 0, levelPairs = 0;
            for (int row = 0; row < WindowSize; row++)
                for (int col = 0; col < WindowSize; col++)
                {
                    var anchor = cells[col,row];
                    if (anchor?.Available != true) continue;
                    foreach (var offset in new[] { (X:1,Y:0), (X:0,Y:1) })
                    {
                        int nextCol = col + offset.X, nextRow = row + offset.Y;
                        if (nextCol >= WindowSize || nextRow >= WindowSize) continue;
                        var neighbour = cells[nextCol,nextRow];
                        if (neighbour?.Available != true) continue;
                        freePairs++;
                        if (!WallEditor.SameHeight(anchor.Height, neighbour.Height)) continue;
                        levelPairs++;
                        if (!WallEditor.TryPrepare(live, anchor.X, anchor.Y, neighbour.X, neighbour.Y, out _)) continue;
                        wallSource = anchor; selectedTile = neighbour;
                        BuildWallChoices(live, anchor);
                        if (!wallChoices.TryGetValue((neighbour.X,neighbour.Y), out wallTarget)) continue;
                        status = wallTarget.Remove ? "Valid wall found. Confirm removal." : "Valid edge found. Confirm placement.";
                        return;
                    }
                }
            wallSource = null; selectedTile = null; wallChoices.Clear();
            status = "No valid edges here. Pan the grid and retry.";
            log.LogInfo("BMF wall search: " + freePairs + " adjacent free pairs; " + levelPairs + " same-height pairs; no eligible edges.");
        }
        catch (Exception ex)
        {
            ClearWallSelection();
            status = ex.GetBaseException().Message;
            log.LogInfo("BMF find valid wall: " + status);
        }
    }

    private void QueueWallGridTile(long x, long y)
    {
        if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue) return;
        wallGridPick = ((int)x, (int)y);
    }

    private void PickWallGridTile(int x, int y)
    {
        wallTarget = null;
        try
        {
            if (!HouseRules.TryGetLevelEditorContext(out var live, out var reason) || snapshot == null || !snapshot.SameSession(live))
                throw new InvalidOperationException("Wall editor session changed: " + reason);
            if (!HouseRules.TryGetLevelEditorPicker(live, out var handler, out reason))
                throw new InvalidOperationException(reason);
            RequireMapIdle(handler);
            var tile = new BoardReader(live).Read(x, y);
            SelectWallTile(live, tile);
            if (x < startX || y < startY || (long)x >= (long)startX + WindowSize || (long)y >= (long)startY + WindowSize)
                RefreshWallGrid((long)x - startX - WindowSize / 2, (long)y - startY - WindowSize / 2);
        }
        catch (Exception ex)
        {
            wallTarget = null; wallChoices.Clear();
            status = ex.GetBaseException().Message;
            log.LogInfo("BMF wall grid pick: " + status);
        }
    }

    private void RefreshWallGrid(long dx, long dy)
    {
        if (!HouseRules.TryGetLevelEditorContext(out var live, out var reason) || snapshot == null || !snapshot.SameSession(live))
            throw new InvalidOperationException("Wall editor session changed: " + reason);
        var reader = new BoardReader(live);
        minX = reader.MinX; minY = reader.MinY; sizeX = reader.SizeX; sizeY = reader.SizeY;
        startX = ClampStart((long)startX + dx, minX, sizeX);
        startY = ClampStart((long)startY + dy, minY, sizeY);
        var result = new TileCell[WindowSize, WindowSize];
        for (int row = 0; row < WindowSize && (long)startY + row < (long)minY + sizeY; row++)
            for (int col = 0; col < WindowSize && (long)startX + col < (long)minX + sizeX; col++)
                result[col, row] = reader.Read(startX + col, startY + row);
        cells = result;
        snapshot = live;
        if (wallSource != null)
        {
            wallSource = reader.Read(wallSource.X, wallSource.Y);
            BuildWallChoices(live, wallSource);
            if (wallTarget != null)
            {
                var old = wallTarget;
                if (!wallChoices.Values.Any(edge => edge.Key == old.Key && edge.Remove == old.Remove))
                { wallTarget = null; status = "Selected side changed. Choose another green side."; }
            }
        }
    }

    private void BeginMapTool(int mode)
    {
        if (snapshot == null || ((mode == 1 || mode == 3) && selectedEnemy == null)) return;
        if (mode == 3 && (!showForms || !plugin.HeroFormsEnabled)) return;
        var initialTerrain=mode==7 && selectedTile!=null ? TerrainEditor.At(snapshot,selectedTile.X,selectedTile.Y) : null;
        mapMode = mode;
        terrainTarget = null; terrainDestination=null; pendingTerrainEdit=null; terrainGridPick=null; pendingTerrainRemoval = null;
        selectedTile = null; removalTarget = null; confirming = false;
        pending = null; pendingRemoval = null; pendingForm = null; heroTarget = null; mapPickRequested = false; refresh = pan = false;
        ClearObjectSelection(); ClearWallSelection(); ObjectRelocator.Cancel();
        if (mode==7) terrainTarget=initialTerrain;
        status = mode==7 ? "Select a T anchor, then a free destination." : mode == 1 ? "Middle-click a free tile on the 3D board." : mode == 3 ? "Middle-click a hero or transformed form in your party." : mode == 5 ? "Middle-click a destructible prop to select it." : mode == 6 ? "Select a tile or press Find valid wall." : showTerrain ? "Middle-click an editor terrain anchor tile." : "Middle-click an enemy, prop, trap, chest or healing fountain.";
    }

    private void EndMapTool()
    {
        mapMode = 0; mapPickRequested = false;
        terrainTarget = null; terrainDestination=null; pendingTerrainEdit=null; terrainGridPick=null; pendingTerrainRemoval = null;
        ClearObjectSelection(); ClearWallSelection(); ObjectRelocator.Cancel();
        pending = null; pendingRemoval = null; removalTarget = null; pendingForm = null; heroTarget = null; HeroForms.Cancel();
        selectedTile = null; confirming = false;
        refresh = true; pan = false;
    }

    // Pick using the currently ticking game input handler and actual active
    // game camera. Coordinates are obtained by the native board hit-test, not
    // guessed from a horizontal world plane (which fails on elevated tiles).
    private void PickMapTile()
    {
        selectedTile = null;
        if (mapMode!=7) terrainTarget = null; else terrainDestination=null; removalTarget = null; heroTarget = null;
        try
        {
            bool heroForm = mapMode == 3;
            if (heroForm != showForms) throw new InvalidOperationException("Map tool changed; select again.");
            Context live;
            string reason;
            if (!(heroForm ? HouseRules.TryGetHeroFormsContext(out live, out reason) : HouseRules.TryGetLevelEditorContext(out live, out reason)))
                throw new InvalidOperationException(reason);
            if (snapshot == null || !snapshot.SameSession(live))
                throw new InvalidOperationException("Campaign changed; return to editor and refresh.");
            object handler;
            if (!(heroForm ? HouseRules.TryGetHeroFormsPicker(live, out handler, out reason) :
                HouseRules.TryGetLevelEditorPicker(live, out handler, out reason)))
                throw new InvalidOperationException(reason);
            RequireMapIdle(handler);
            var cameraRoot = Call(Get(handler, "cameraControlModel"), "get_ActiveCamera");
            if (Call(cameraRoot, "get_Camera") is not Camera camera || camera == null || !camera.isActiveAndEnabled)
                throw new InvalidOperationException("Active game camera unavailable.");
            var pixel = new Vector2(mapClickX, Screen.height - mapClickY);
            if (!camera.pixelRect.Contains(pixel))
                throw new InvalidOperationException("Click inside the active game viewport.");
            var ray = camera.ScreenPointToRay(new Vector3(pixel.x, pixel.y, 0f));
            var hover = ModelType("TileSetHelpers+TileHoverData");
            var hit = handler.GetType().GetMethod("TryGetHoveredTile",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(Ray), hover.MakeByRefType() }, null);
            if (hit == null || hit.ReturnType != typeof(bool) || hit.IsAbstract || hit.ContainsGenericParameters)
                throw new InvalidOperationException("Exact native board hit-test unavailable.");
            var args = new object[] { ray, null };
            if (hit.Invoke(handler, args) is not bool found || !found || args[1] == null ||
                Call(args[1], "get_IsValid") is not bool valid || !valid)
                throw new InvalidOperationException("No board tile hit. Middle-click a visible tile.");
            var point = Get(args[1], "tilePoint");
            var reader = new BoardReader(live);
            var tile = reader.Read((int)Get(point, "x"), (int)Get(point, "y"));
            if (!tile.Exists) throw new InvalidOperationException("No live tile at that point.");
            if (mapMode == 6)
            {
                SelectWallTile(live, tile);
                if (tile.X < startX || tile.Y < startY || (long)tile.X >= (long)startX + WindowSize || (long)tile.Y >= (long)startY + WindowSize)
                    RefreshWallGrid((long)tile.X - startX - WindowSize / 2, (long)tile.Y - startY - WindowSize / 2);
            }
            else if (mapMode==7) SelectTerrainTile(live,tile);
            else if (mapMode == 1)
            {
                if (!tile.Available || ((showTraps || showTerrain) ? TryGetTileEffectsAt(live, reader.Point(tile.X, tile.Y)) :
                    !reader.CanSpawnPieceOnPosition(reader.Point(tile.X, tile.Y))) ||
                    (showPois && TryGetTileEffectsAt(live, reader.Point(tile.X, tile.Y))))
                    throw new InvalidOperationException(showTraps ? "Trap needs a free tile without another effect." : "That tile is occupied or blocked.");
                selectedTile = tile;
                status = "Selected (" + tile.X + "," + tile.Y + "). Confirm placement.";
            }
            else if (mapMode == 2 && showTerrain)
            {
                terrainTarget = TerrainEditor.At(live,tile.X,tile.Y);
                if (terrainTarget == null) throw new InvalidOperationException("No editor-placed terrain anchored here.");
                selectedTile = tile;
                status = "Terrain selected. Confirm terrain removal.";
            }
            else if (mapMode == 2)
            {
                removalTarget = ValidateRemovalTarget(live, reader, tile);
                selectedTile = tile;
                status = "Selected " + removalTarget.TypeKey + ". Confirm deletion.";
            }
            else if (mapMode == 5)
            {
                objectDestination = null;
                if (tile.Occupied)
                {
                    ClearObjectSelection();
                    selectedTile = tile;
                    var piece = reader.PieceAt(reader.Point(tile.X, tile.Y));
                    // Read-only inspection is allowed for protected objects.
                    string name = Call(Get(piece, "typeId"), "get_Id") as string ?? "piece";
                    try
                    {
                        string key = ValidateEditableProp(live, piece);
                        if (Call(Get(piece, "pieceId"), "get_Id") is not int id || id < 0)
                            throw new InvalidOperationException("Prop identity unavailable.");
                        objectTarget = new RemovalTarget(piece, id, key, tile);
                        status = "Selected " + name + ". Pick a free destination or remove.";
                    }
                    catch (InvalidOperationException ex)
                    {
                        status = "Inspecting " + name + " (read-only).";
                        log.LogInfo("BMF object selection rejected: " + name + " | " + ex.Message);
                    }
                }
                else if (objectTarget != null)
                {
                    ValidateObjectDestination(live, tile.X, tile.Y);
                    objectDestination = tile;
                    selectedTile = tile;
                    status = "Destination selected. Confirm relocation.";
                }
                else
                {
                    selectedTile = tile;
                    status = TryGetTileEffectsAt(live, reader.Point(tile.X, tile.Y))
                        ? "Tile effect present (read-only)." : "Select an occupied destructible prop first.";
                }
            }
            else if (mapMode == 3)
            {
                heroTarget = ValidateHeroTarget(live, reader, tile);
                if (selectedEnemy == null) throw new InvalidOperationException("Select a creature form first.");
                HeroForms.ValidateFormFit(live.Board, heroTarget.Piece, selectedEnemy.Definition);
                selectedTile = tile;
                status = "Selected " + heroTarget.TypeKey + ". Confirm hero form.";
            }
        }
        catch (Exception ex)
        {
            selectedTile = null; if (mapMode!=7) terrainTarget = null; else terrainDestination=null; removalTarget = null; heroTarget = null;
            ClearObjectSelection();
            if (mapMode == 6) { wallTarget = null; wallChoices.Clear(); }
            status = ex.GetBaseException().Message;
            log.LogInfo("BMF level editor map pick: " + status);
        }
    }

    private static RemovalTarget ValidateHeroTarget(Context live, BoardReader reader, TileCell tile)
    {
        if (!tile.Exists || !tile.Occupied) throw new InvalidOperationException("Select an occupied hero tile.");
        var piece = reader.PieceAt(reader.Point(tile.X, tile.Y));
        HeroForms.ValidatePiece(live.State, live.Board, piece);
        if (!HouseRules.TryValidateLocalHero(live, piece, out var reason)) throw new InvalidOperationException(reason);
        var id = (int)Call(Get(piece, "pieceId"), "get_Id");
        var key = (string)Call(Get(piece, "typeId"), "get_Id");
        return new RemovalTarget(piece, id, key, tile);
    }

    private void TransformHero(SpawnCommand command)
    {
        try
        {
            if (!showForms || !plugin.HeroFormsEnabled) throw new InvalidOperationException("Hero Forms disabled or tab changed.");
            if (heroTarget == null || !HouseRules.TryGetHeroFormsContext(out var live, out _) || !command.Snapshot.SameSession(live))
                throw new InvalidOperationException("Hero form target or session changed.");
            var reader = new BoardReader(live);
            var hero = ValidateHeroTarget(live, reader, reader.Read(command.Tile.X, command.Tile.Y));
            if (!heroTarget.SamePiece(hero)) throw new InvalidOperationException("Hero moved or changed; select again.");
            if (!HouseRules.TryGetHeroFormsPicker(live, out var handler, out var reason)) throw new InvalidOperationException(reason);
            RequireMapIdle(handler);
            if (!ValidateFormDefinition(live, ResolveConfig(live), command.Enemy.Definition, out var id, out var key, out _) || key != command.Enemy.Key)
                throw new InvalidOperationException("Creature definition no longer registered.");
            status = HeroForms.Queue(live, hero.Piece, command.Enemy.Definition, id);
        }
        catch (Exception ex)
        {
            status = ex.GetBaseException().Message;
            log.LogWarning("BMF hero forms: " + status);
        }
        finally { heroTarget = null; selectedTile = null; }
    }

    // Deletion means the native despawn process for an eligible
    // hostile creature or attackable prop. Never destroy Unity scene objects,
    // directly edit the board, down heroes, remove NPCs or touch POI pieces.
    private static RemovalTarget ValidateRemovalTarget(Context live, BoardReader board, TileCell tile)
    {
        if (!tile.Exists) throw new InvalidOperationException("No tile at this position.");
        if (!tile.Occupied)
        {
            var effect = ValidateTileEffect(live, tile.X, tile.Y, TrapRegistry(live));
            return new RemovalTarget(effect.Effect, -1, effect.Key, tile, isTrap: true);
        }
        var piece = board.PieceAt(board.Point(tile.X, tile.Y));
        string key = Get(piece, "isPOI") is bool poi && poi ? ValidateRemovablePoi(live, piece) : ValidateDeletablePiece(live, piece);
        var id = (int)Call(Get(piece, "pieceId"), "get_Id");
        return new RemovalTarget(piece, id, key, tile);
    }

    internal static string ValidateDeletablePiece(Context live, object piece)
    {
        if (piece is not Il2CppObjectBase native || native.Pointer == IntPtr.Zero || piece.GetType().FullName != "Jade.GameModel.Piece")
            throw new InvalidOperationException("Piece identity unavailable.");
        if (Get(piece, "isPlayerControlled") is not bool controlled || controlled ||
            Get(piece, "isDownable") is not bool downable || downable ||
            Get(piece, "isTransformedPiece") is not bool transformed || transformed ||
            Get(piece, "isPOI") is not bool poi || poi ||
            Get(piece, "usesHealth") is not bool usesHealth || !usesHealth ||
            Get(piece, "isCreatureNonNpc") is not bool creature ||
            Get(piece, "isAttackableProp") is not bool prop)
            throw new InvalidOperationException("Protected or non-destructible piece.");
        var player = ModelType("PlayerId");
        var none = Require(player, "get_None", true, player).Invoke(null, null);
        if (Call(Get(piece, "ownerId"), "get_Id") is not ulong owner ||
            Call(none, "get_Id") is not ulong unowned || owner != unowned)
            throw new InvalidOperationException("Owned pieces are protected.");
        var team = Get(piece, "team")?.ToString();
        if (!(creature && team == "EnemyOfPlayers") && !(prop && !creature && (team == "None" || team == "EnemyOfPlayers")))
            throw new InvalidOperationException("Only hostile creatures and destructible non-player props can be removed.");
        var pieceType = ModelType("Piece");
        if (Require(ModelType("PieceHelpers"), "IsDead", true, typeof(bool), pieceType)
            .Invoke(null, new object[] { piece }) is not bool dead || dead)
            throw new InvalidOperationException("Piece is already dead or unavailable.");
        var pieceId = Get(piece, "pieceId");
        if (!ModelType("PieceId").IsInstanceOfType(pieceId) || Call(pieceId, "get_Id") is not int id || id < 0)
            throw new InvalidOperationException("Piece ID unavailable.");
        var typeId = Get(piece, "typeId");
        if (Call(typeId, "get_Id") is not string key || string.IsNullOrWhiteSpace(key) ||
            Call(typeId, "get_Guid") is not string guid || string.IsNullOrWhiteSpace(guid))
            throw new InvalidOperationException("Piece type unavailable.");
        var registry = live.Registry;
        var definitionType = Load("GameDefinitions", "Jade.GameDefinitions.PieceDefinition");
        if (registry == null || !ModelType("PieceTypeId").IsInstanceOfType(typeId) ||
            Require(registry.GetType(), "GetPieceDefinition", false, definitionType, ModelType("PieceTypeId"))
                .Invoke(registry, new[] { typeId }) is not UObject definition || definition == null)
            throw new InvalidOperationException("Current registered piece unavailable.");
        return key + " | " + guid;
    }

    // Only current registered, living, unowned 1x1 destructible props.
    // Native POI markers, creatures, NPCs and other authored objects stay protected.
    internal static string ValidateEditableProp(Context live, object piece)
    {
        if (piece is not Il2CppObjectBase native || native.Pointer == IntPtr.Zero ||
            piece.GetType().FullName != "Jade.GameModel.Piece" ||
            Get(piece, "isPlayerControlled") is not bool controlled || controlled ||
            Get(piece, "isDownable") is not bool downable || downable ||
            Get(piece, "isPOI") is not bool poi || poi ||
            Get(piece, "isCreatureNonNpc") is not bool creature || creature ||
            Get(piece, "isAttackableProp") is not bool prop || !prop ||
            Get(piece, "usesHealth") is not bool health || !health ||
            Get(piece, "isTransformedPiece") is not bool transformed || transformed ||
            (Get(piece, "team")?.ToString() is not ("None" or "EnemyOfPlayers")))
            throw new InvalidOperationException("Only eligible destructible props can be edited.");
        var player = ModelType("PlayerId");
        var none = Require(player, "get_None", true, player).Invoke(null, null);
        if (Call(Get(piece, "ownerId"), "get_Id") is not ulong owner ||
            Call(none, "get_Id") is not ulong noneId || owner != noneId)
            throw new InvalidOperationException("Owned pieces are protected.");
        var pieceType = ModelType("Piece");
        if (Require(ModelType("PieceHelpers"), "IsDead", true, typeof(bool), pieceType)
            .Invoke(null, new[] { piece }) is not bool dead || dead)
            throw new InvalidOperationException("Prop is dead or unavailable.");
        var footprint = Require(ModelType("PieceSizeHelper"), "GetPieceTileSize", true, ModelType("IntPoint2D"), pieceType)
            .Invoke(null, new[] { piece });
        if ((int)Get(footprint, "x") != 1 || (int)Get(footprint, "y") != 1)
            throw new InvalidOperationException("Only single-tile props can be edited.");
        var typeId = Get(piece, "typeId");
        var definitionType = Load("GameDefinitions", "Jade.GameDefinitions.PieceDefinition");
        var registry = live.Registry;
        if (registry == null || !ModelType("PieceTypeId").IsInstanceOfType(typeId) ||
            Require(registry.GetType(), "GetPieceDefinition", false, definitionType, ModelType("PieceTypeId"))
                .Invoke(registry, new[] { typeId }) is not UObject definition ||
            !ValidateProp(live, ResolveConfig(live), definition, out _, out _, out string key))
            throw new InvalidOperationException("Prop definition is not currently eligible.");
        return key;
    }

    internal static void ValidateObjectDestination(Context live, int x, int y)
    {
        var reader = new BoardReader(live);
        var point = reader.Point(x, y);
        if (!reader.Read(x, y).Available || !reader.CanSpawnPieceOnPosition(point) || TryGetTileEffectsAt(live, point))
            throw new InvalidOperationException("Destination must be a free walkable tile without an effect.");
    }

    private void ClearObjectSelection()
    {
        objectTarget = null; objectDestination = null; pendingObject = null;
    }

    private void RelocateObject(RemovalTarget target, TileCell destination)
    {
        if (mapMode != 5 || !plugin.VerifiedGame || snapshot == null ||
            !HouseRules.TryGetLevelEditorContext(out var live, out _) || !snapshot.SameSession(live))
            throw new InvalidOperationException("Object editor session changed.");
        if (!HouseRules.TryGetLevelEditorPicker(live, out var handler, out var reason))
            throw new InvalidOperationException(reason);
        RequireMapIdle(handler);
        var reader = new BoardReader(live);
        var piece = reader.PieceAt(reader.Point(target.Tile.X, target.Tile.Y));
        if (piece == null || piece.Pointer != target.Piece.Pointer ||
            (int)Call(Get(piece, "pieceId"), "get_Id") != target.Id ||
            ValidateEditableProp(live, piece) != target.TypeKey)
            throw new InvalidOperationException("Selected prop moved or changed.");
        var center = HeroForms.PieceCenter(piece);
        if ((int)Get(center, "x") != target.Tile.X || (int)Get(center, "y") != target.Tile.Y)
            throw new InvalidOperationException("Selected prop position changed.");
        ValidateObjectDestination(live, destination.X, destination.Y);
        status = ObjectRelocator.Queue(live, piece, target.Tile.X, target.Tile.Y, destination.X, destination.Y);
        ClearObjectSelection(); selectedTile = null;
    }

    private void Remove(RemovalCommand command)
    {
        if (!plugin.VerifiedGame) throw new InvalidOperationException("Removal rejected: unverified build.");
        if (!HouseRules.TryGetLevelEditorContext(out var live, out var reason)) throw new InvalidOperationException(reason);
        if (!command.Snapshot.SameSession(live)) throw new InvalidOperationException("Session changed. Refresh.");
        var reader = new BoardReader(live);
        var tile = reader.Read(command.Target.Tile.X, command.Target.Tile.Y);
        var target = ValidateRemovalTarget(live, reader, tile);
        if (command.ObjectEdit)
        {
            if (mapMode != 5 || command.Target.Id != target.Id || command.Target.Piece.Pointer != target.Piece.Pointer ||
                ValidateEditableProp(live, target.Piece) != command.Target.TypeKey)
                throw new InvalidOperationException("Selected prop moved or changed.");
        }
        else if (!command.Target.SamePiece(target)) throw new InvalidOperationException("Selected piece moved or changed.");
        if (!HouseRules.TryGetLevelEditorPicker(live, out var handler, out reason)) throw new InvalidOperationException(reason);
        RequireMapIdle(handler);
        status = command.Target.IsTrap
            ? ObjectRelocator.QueueTrapDelete(live, target.Piece, target.TypeKey, tile.X, tile.Y)
            : ObjectRelocator.QueueDelete(live, target.Piece, tile.X, tile.Y, command.ObjectEdit);
        selectedTile = null; removalTarget = null; snapshot = live;
        ClearObjectSelection();
    }

    // A compact overlay leaves the game map visible. Middle-click is reserved
    // for picking so ordinary left-click piece/card interactions are not used.
    private void SelectTerrainTile(Context live,TileCell tile)
    {
        if (!tile.Exists) throw new InvalidOperationException("Select a live board tile.");
        var target=TerrainEditor.At(live,tile.X,tile.Y);
        if (target!=null)
        {
            terrainTarget=target; terrainDestination=null;
            status="Selected terrain anchor. Choose an action or destination.";
            return;
        }
        if (terrainTarget==null) throw new InvalidOperationException("Select a T terrain anchor first.");
        if (terrainTarget.Solid) throw new InvalidOperationException("Make terrain decorative before moving.");
        if (!tile.Available || TryGetTileEffectsAt(live,new BoardReader(live).Point(tile.X,tile.Y)))
            throw new InvalidOperationException("Destination must be a free tile without effects.");
        terrainDestination=tile;
        status="Destination selected. Confirm Move.";
    }

    private static (int X,int Y)[] TerrainFootprint(Context live,BoardReader board,object handler,TerrainEditor.Placed target)
    {
        var anchor=TerrainEditor.BoardPositionToWorld(handler,board.Point(target.X,target.Y));
        var d=target.Dimensions;
        float height=board.Read(target.X,target.Y).Height;
        float halfX=(target.Rotation%180==0 ? d.x : d.z)*0.5f;
        float halfZ=(target.Rotation%180==0 ? d.z : d.x)*0.5f;
        var cells=new List<(int X,int Y)>();
        int radius=target.Size;
        for (long y=(long)target.Y-radius;y<=(long)target.Y+radius;y++)
            for (long x=(long)target.X-radius;x<=(long)target.X+radius;x++)
            {
                if (x<int.MinValue || x>int.MaxValue || y<int.MinValue || y>int.MaxValue) continue;
                var cell=board.Read((int)x,(int)y);
                if (!cell.Exists) continue;
                var world=TerrainEditor.BoardPositionToWorld(handler,board.Point(cell.X,cell.Y));
                bool isAnchor=cell.X==target.X && cell.Y==target.Y;
                if (!isAnchor && (Math.Abs(world.x-anchor.x)>halfX+0.001f || Math.Abs(world.z-anchor.z)>halfZ+0.001f ||
                    !WallEditor.SameHeight(cell.Height,height))) continue;
                if (cell.Occupied || TerrainEditor.HasOwnedBlock(live,cell.X,cell.Y) ||
                    (TerrainEditor.At(live,cell.X,cell.Y) is TerrainEditor.Placed other && other!=target))
                    throw new InvalidOperationException("Terrain footprint overlaps another piece or terrain anchor.");
                if (!cell.Walkable && !isAnchor) continue; // Existing blocks remain untouched.
                WallEditor.ValidateTerrainCell(live,cell.X,cell.Y,false);
                cells.Add((cell.X,cell.Y));
            }
        if (!cells.Contains((target.X,target.Y))) throw new InvalidOperationException("Terrain anchor is unavailable.");
        return cells.ToArray();
    }

    private void EditTerrain((Context Snapshot,TerrainEditor.Placed Target,TileCell Destination,int Action) request)
    {
        if (!showTerrain || mapMode!=7 || ObjectRelocator.Waiting ||
            !HouseRules.TryGetLevelEditorContext(out var live,out _) || !request.Snapshot.SameSession(live) ||
            !HouseRules.TryGetLevelEditorPicker(live,out var handler,out _))
            throw new InvalidOperationException("Terrain session changed or game busy.");
        RequireMapIdle(handler);
        if (TerrainEditor.At(live,request.Target.X,request.Target.Y)!=request.Target)
            throw new InvalidOperationException("Terrain selection changed.");
        var board=new BoardReader(live);
        if (request.Action==0)
        {
            var dest=board.Read(request.Destination.X,request.Destination.Y);
            if (!dest.Available || TryGetTileEffectsAt(live,board.Point(dest.X,dest.Y)))
                throw new InvalidOperationException("Terrain destination is no longer free.");
            TerrainEditor.Move(live,request.Target,dest.X,dest.Y,TerrainEditor.BoardPositionToWorld(handler,board.Point(dest.X,dest.Y)));
            terrainDestination=null; status="Terrain moved.";
        }
        else if (request.Action==1) { TerrainEditor.Rotate(live,request.Target); status="Terrain rotated 90 degrees."; }
        else
        {
            bool solid=!request.Target.Solid;
            var footprint=solid ? TerrainFootprint(live,board,handler,request.Target) : request.Target.SolidCells;
            status=ObjectRelocator.QueueTerrainSolid(live,new TerrainEditor.SolidEdit(request.Target,footprint,solid));
            terrainDestination=null; terrainRefreshAfterEdit=true;
        }
    }

    private bool DrawTerrainTool()
    {
        float width=Math.Min(430f,Screen.width-24f), x=12f,y=10f;
        const float step=30f;
        float gridWidth=WindowSize*step;
        float gridX=x+(width-gridWidth)*0.5f;
        var panel=new Rect(x,y,width,gridWidth+208f);
        GUI.Box(panel,"BMF | Edit terrain");
        bool ready=!mapPickRequested && !terrainGridPick.HasValue && !pendingTerrainEdit.HasValue &&
            !pendingTerrainRemoval.HasValue && !ObjectRelocator.Waiting && !pan;
        GUI.Label(new Rect(x+10,y+24,width-20,22),terrainTarget==null ? "Select T or S on the grid, or middle-click its anchor." :
            terrainTarget.Name+" | "+(terrainTarget.Solid ? "Solid ("+terrainTarget.SolidCells.Length+" tiles)" : "Decorative"));
        GUI.Label(new Rect(x+10,y+46,width-20,22),terrainDestination==null ? "Choose destination or rotate / change movement." :
            "Destination: "+terrainDestination.X+","+terrainDestination.Y);
        if (GUI.Button(new Rect(x+10,y+70,45,25),"Back")) { EndMapTool(); return true; }
        if (ready)
        {
            if (GUI.Button(new Rect(x+60,y+70,38,25),"<")) { pan=true; panX=-WindowSize; panY=0; }
            if (GUI.Button(new Rect(x+100,y+70,38,25),">")) { pan=true; panX=WindowSize; panY=0; }
            if (GUI.Button(new Rect(x+140,y+70,38,25),"Up")) { pan=true; panX=0; panY=WindowSize; }
            if (GUI.Button(new Rect(x+180,y+70,48,25),"Down")) { pan=true; panX=0; panY=-WindowSize; }
        }
        for (int row=0;row<WindowSize;row++) for(int col=0;col<WindowSize;col++)
        {
            var cell=cells[col,row];
            if (cell?.Exists!=true) continue;
            var item=TerrainEditor.At(snapshot,cell.X,cell.Y);
            string symbol=item!=null ? item.Solid ? "S" : "T" : cell.Symbol;
            if (item!=null && item==terrainTarget) symbol="*"+symbol;
            if (terrainDestination!=null && cell.X==terrainDestination.X && cell.Y==terrainDestination.Y) symbol="D";
            if (GUI.Button(new Rect(gridX+col*step,y+100+(WindowSize-1-row)*step,step-2,step-2),symbol) && ready)
                terrainGridPick=(cell.X,cell.Y);
        }
        float bottom=y+100+gridWidth;
        float third=(width-26)/3;
        if (ready && terrainTarget!=null)
        {
            if (!terrainTarget.Solid && terrainDestination!=null && GUI.Button(new Rect(x+8,bottom,third,27),"Move"))
                pendingTerrainEdit=(snapshot,terrainTarget,terrainDestination,0);
            if (!terrainTarget.Solid && GUI.Button(new Rect(x+10+third,bottom,third,27),"Rotate 90"))
                pendingTerrainEdit=(snapshot,terrainTarget,null,1);
            if (ObjectRelocator.WallReady && GUI.Button(new Rect(x+12+third*2,bottom,third,27),terrainTarget.Solid?"Decorative":"Make solid"))
                pendingTerrainEdit=(snapshot,terrainTarget,null,2);
        }
        GUI.Label(new Rect(x+10,bottom+29,width-20,22),"T decorative | S solid | D destination");
        GUI.Label(new Rect(x+10,bottom+51,width-20,44),status);
        var e=Event.current;
        if (ready && e!=null && e.type==EventType.MouseDown && e.button==2 && !panel.Contains(e.mousePosition))
        { mapClickX=e.mousePosition.x; mapClickY=e.mousePosition.y; mapPickRequested=true; e.Use(); }
        return true;
    }

    internal bool DrawMapTool()
    {
        if (mapMode == 0) return false;
        if (mapMode == 3 && !plugin.HeroFormsEnabled) { EndMapTool(); return false; }
        try
        {
            if (mapMode == 6) return DrawWallGrid();
            if (mapMode==7) return DrawTerrainTool();
            float width = Math.Min(610f, Screen.width - 24f);
            float x = (Screen.width - width) * 0.5f, y = 10f;
            var panel = new Rect(x, y, width, (mapMode == 5 || (mapMode == 1 && showTerrain)) ? 180f : 152f);
            GUI.Box(panel, mapMode == 1 ? ("BMF | Place " + PlacementKind.ToLowerInvariant() + " on game map") : mapMode == 3 ? "BMF | Hero forms (experimental)" : mapMode == 5 ? "BMF | Edit objects" : "BMF | Remove from game map");
            bool formWaiting = mapMode == 3 && HeroForms.Waiting;
            bool ready = !mapPickRequested && pending == null && pendingRemoval == null && pendingForm == null && !formWaiting &&
                !pendingObject.HasValue && !pendingTerrainRemoval.HasValue && pendingWall == null && ((mapMode != 5 && mapMode != 2 && mapMode != 6) || !ObjectRelocator.Waiting);
            GUI.Label(new Rect(x + 12, y + 23, width - 24, 22), mapMode == 1 ?
                PlacementKind + ": " + (selectedEnemy?.Name ?? "(select an item first)") : mapMode == 3 ? "Play as: " + selectedEnemy?.Name + " | Native form, card rules may change." : mapMode == 5 ? (objectTarget == null ? "Select a prop; POIs, traps and creatures are protected." :
                    "Source: " + objectTarget.TypeKey.Split('|')[0].Trim() + " (" + objectTarget.Tile.X + "," + objectTarget.Tile.Y + ")") : showTerrain ? "Remove only terrain placed by this editor." : "Enemies, props, hazards, chests and healing fountains.");
            GUI.Label(new Rect(x + 12, y + 45, width - 24, 22), selectedTile == null ?
                "Middle-click a tile/piece on the 3D game board." : "Selected tile (" + selectedTile.X + "," + selectedTile.Y + ") " + selectedTile.Detail);
            float half = (width - 30) * 0.5f;
            if (GUI.Button(new Rect(x + 12, y + 72, half, 27), "Back to editor / cancel"))
            { EndMapTool(); return true; }
            if (ready && mapMode == 1 && selectedTile?.Available == true && selectedEnemy != null)
            {
                if (GUI.Button(new Rect(x + 18 + half, y + 72, half, 27), "Confirm placement"))
                    pending = new SpawnCommand(snapshot, selectedTile, selectedEnemy, terrainRotation, terrainSize);
            }
            else if (ready && mapMode == 2 && showTerrain && terrainTarget != null)
            {
                if (GUI.Button(new Rect(x + 18 + half, y + 72, half, 27), "Confirm terrain removal"))
                    pendingTerrainRemoval = (snapshot,terrainTarget);
            }
            else if (ready && mapMode == 2 && removalTarget != null)
            {
                if (removalTarget.IsTrap ? ObjectRelocator.TrapDeleteReady : ObjectRelocator.DeleteReady)
                {
                    if (GUI.Button(new Rect(x + 18 + half, y + 72, half, 27), "Confirm deletion"))
                        pendingRemoval = new RemovalCommand(snapshot, removalTarget);
                }
                else GUI.Label(new Rect(x + 18 + half, y + 72, half, 27), "Native deletion unavailable");
            }
            else if (ready && mapMode == 5 && objectTarget != null)
            {
                if (objectDestination != null && ObjectRelocator.Ready)
                {
                    if (GUI.Button(new Rect(x + 18 + half, y + 72, half, 27), "Confirm relocation"))
                        pendingObject = (objectTarget, objectDestination);
                }
                else GUI.Label(new Rect(x + 18 + half, y + 72, half, 27), ObjectRelocator.Ready ? "Middle-click free destination" : "Relocation binding unavailable");
                if (ObjectRelocator.DeleteReady)
                {
                    if (GUI.Button(new Rect(x + 12, y + 128, width - 24, 26), "Delete Object"))
                        pendingRemoval = new RemovalCommand(snapshot, objectTarget, objectEdit: true);
                }
                else GUI.Label(new Rect(x + 12, y + 128, width - 24, 26), "Native deletion unavailable");
            }
            else if (ready && mapMode == 3 && heroTarget != null && selectedEnemy != null)
            {
                if (GUI.Button(new Rect(x + 18 + half, y + 72, half, 27), "Confirm hero form"))
                    pendingForm = new SpawnCommand(snapshot, selectedTile, selectedEnemy);
            }
            else GUI.Label(new Rect(x + 18 + half, y + 72, half, 27), "Select an eligible target");
            GUI.Label(new Rect(x + 12, y + 102, width - 24, 25), mapMode == 3 && status.StartsWith("Hero form request submitted", StringComparison.Ordinal) ? HeroForms.Status : status);
            if (mapMode == 1 && showTerrain && ready)
            {
                if (GUI.Button(new Rect(x + 12,y + 128,half,26),"Rotation: "+terrainRotation+" degrees"))
                    terrainRotation = (terrainRotation + 90) % 360;
                if (GUI.Button(new Rect(x + 18 + half,y + 128,half,26),"Size: "+terrainSize+" tiles"))
                    terrainSize = terrainSize == 8 ? 1 : terrainSize * 2;
            }
            GUI.Label(new Rect(x + 12, y + ((mapMode == 5 || (mapMode == 1 && showTerrain)) ? 156 : 128), width - 24, 20), "Disposable local solo only | F10 cancels and closes");
            var e = Event.current;
            if (ready && e != null && e.type == EventType.MouseDown && e.button == 2 && !panel.Contains(e.mousePosition))
            {
                mapClickX = e.mousePosition.x; mapClickY = e.mousePosition.y;
                mapPickRequested = true; selectedTile = null; removalTarget = null; heroTarget = null;
                status = "Resolving live board tile...";
                e.Use();
            }
            return true;
        }
        catch (Exception ex)
        {
            EndMapTool();
            status = "Map toolbar unavailable: " + ex.GetBaseException().Message;
            log.LogWarning("BMF level editor toolbar: " + ex.GetBaseException());
            return false;
        }
    }

    // Large left-side grid keeps the 3D board visible to its right. A single
    // anchor click plus direction is sufficient, even across a grid page boundary.
    private bool DrawWallGrid()
    {
        const float x = 10f, y = 10f;
        float cell = Math.Max(14f, Math.Min(49f, Math.Min((Screen.width - 70f) / WindowSize, (Screen.height - 282f) / WindowSize)));
        float width = Math.Max(300f, cell * WindowSize + 58f);
        float gridTop = y + 90f, gridLeft = x + 35f;
        float bottom = gridTop + WindowSize * cell + 7f;
        var panel = new Rect(x, y, width, bottom - y + 168f);
        GUI.Box(panel, "BMF | Edit walls");
        GUI.Label(new Rect(x + 10, y + 23, width - 20, 22), "Select a tile or let Find valid wall choose an eligible edge.");
        bool ready = !mapPickRequested && !wallGridPick.HasValue && !wallFindRequested && !pan && pendingWall == null && !ObjectRelocator.Waiting;
        float quarter = (width - 20) / 4f;
        if (ready && GUI.Button(new Rect(x + 10, y + 46, quarter - 2, 22), "Grid left")) QueuePan(-4, 0);
        if (ready && GUI.Button(new Rect(x + 10 + quarter, y + 46, quarter - 2, 22), "Grid right")) QueuePan(4, 0);
        if (ready && GUI.Button(new Rect(x + 10 + 2 * quarter, y + 46, quarter - 2, 22), "Grid down")) QueuePan(0, -4);
        if (ready && GUI.Button(new Rect(x + 10 + 3 * quarter, y + 46, quarter - 2, 22), "Grid up")) QueuePan(0, 4);
        for (int col = 0; col < WindowSize; col++)
            GUI.Label(new Rect(gridLeft + col * cell, gridTop - 20, cell, 20), ((long)startX + col).ToString());
        for (int row = 0; row < WindowSize; row++)
        {
            float top = gridTop + (WindowSize - 1 - row) * cell;
            GUI.Label(new Rect(x + 5, top, 30, cell), ((long)startY + row).ToString());
            for (int col = 0; col < WindowSize; col++)
            {
                var tile = cells[col, row];
                if (tile == null || !tile.Exists) continue;
                bool anchor = wallSource != null && tile.X == wallSource.X && tile.Y == wallSource.Y;
                bool neighbour = WallGridAdjacent(wallSource, tile);
                bool valid = wallChoices.TryGetValue((tile.X, tile.Y), out var choice);
                bool target = wallTarget != null && !anchor &&
                    ((tile.X == wallTarget.X && tile.Y == wallTarget.Y) || (tile.X == wallTarget.ToX && tile.Y == wallTarget.ToY));
                var oldColor = GUI.backgroundColor;
                try
                {
                    GUI.backgroundColor = anchor ? new Color(0.3f, 0.65f, 1f, 1f) : target ? new Color(1f, 0.65f, 0.2f, 1f) :
                        valid ? new Color(0.4f, 1f, 0.5f, 1f) : neighbour ? new Color(0.75f, 0.3f, 0.3f, 1f) : oldColor;
                    if (GUI.Button(new Rect(gridLeft + col * cell, top, cell - 2, cell - 2),
                        anchor ? "A" : target ? "B" : valid ? (choice.Remove ? "-" : "+") :
                        neighbour ? "X" : tile.Available && float.IsFinite(tile.Height) ? tile.Height.ToString("0.##") : tile.Symbol) && ready && tile.Available && (!neighbour || valid))
                        QueueWallGridTile(tile.X, tile.Y);
                }
                finally { GUI.backgroundColor = oldColor; }
            }
        }
        GUI.Label(new Rect(x + 10, bottom, width - 20, 22), "Numbers = height | + add  - remove  X unavailable");
        GUI.Label(new Rect(x + 10, bottom + 22, width - 20, 22), wallSource == null ? "Select a free tile or Find valid wall." :
            "A (" + wallSource.X + "," + wallSource.Y + ") height " + wallSource.Height.ToString("0.###") + " | " + (wallTarget == null ? "Choose a side:" : wallTarget.Remove ? "Remove selected wall" : "Place selected wall"));
        if (wallSource != null && ready)
        {
            string[] labels = { "North (+Y)", "South (-Y)", "West (-X)", "East (+X)" };
            for (int i = 0; i < WallDirections.Length; i++)
            {
                long tx = (long)wallSource.X + WallDirections[i].X, ty = (long)wallSource.Y + WallDirections[i].Y;
                var rect = new Rect(x + 10 + i * quarter, bottom + 44, quarter - 2, 26);
                if (tx >= int.MinValue && tx <= int.MaxValue && ty >= int.MinValue && ty <= int.MaxValue &&
                    wallChoices.TryGetValue(((int)tx, (int)ty), out _))
                {
                    if (GUI.Button(rect, labels[i])) QueueWallGridTile(tx, ty);
                }
                else GUI.Label(rect, "Unavailable");
            }
        }
        float half = (width - 22) / 2f;
        if (ready && GUI.Button(new Rect(x + 10, bottom + 73, half, 26), "Clear selection"))
        { ClearWallSelection(); selectedTile = null; status = "Select a free tile."; }
        if (ready && wallTarget != null && ObjectRelocator.WallReady &&
            GUI.Button(new Rect(x + 12 + half, bottom + 73, half, 26), wallTarget.Remove ? "Confirm wall removal" : "Confirm wall placement"))
            pendingWall = wallTarget;
        GUI.Label(new Rect(x + 10, bottom + 101, width - 20, 22), status);
        float third = (width - 24) / 3f;
        if (ready && GUI.Button(new Rect(x + 10, bottom + 125, third, 26), "Find valid wall")) wallFindRequested = true;
        if (ready && GUI.Button(new Rect(x + 12 + third, bottom + 125, third, 26), "Refresh grid")) QueuePan(0, 0);
        if (GUI.Button(new Rect(x + 14 + 2 * third, bottom + 125, third, 26), "Back / cancel"))
        { EndMapTool(); return true; }
        var e = Event.current;
        if (ready && e != null && e.type == EventType.MouseDown && e.button == 2 && !panel.Contains(e.mousePosition))
        {
            mapClickX = e.mousePosition.x; mapClickY = e.mousePosition.y;
            mapPickRequested = true; status = "Resolving live board tile...";
            e.Use();
        }
        return true;
    }

    internal void Draw(float x, float y, float width, float height)
    {
        SelectView(false);
        try
        {
            float inner = width - 30, left = inner * 0.48f, right = inner - left - 10, rx = x + 25 + left;
            float cell = Math.Min(31f, Math.Min((left - 4) / WindowSize, (height - 266) / WindowSize));
            void Label(float top, string value) => GUI.Label(new Rect(x + 15, y + top, inner, 22), value);
            bool Button(float top, float l, float w, string value) => GUI.Button(new Rect(x + l, y + top, w, 24), value);
            GUI.Label(new Rect(x+15,y+91,inner-136,22),"Runtime level editor | Local solo only; back up saves.");
            if (Button(89,15+inner-130,130,"Export board"))
            {
                if (snapshot!=null && !refresh && !pan && pending==null && !pendingTerrainRemoval.HasValue && !ObjectRelocator.Waiting)
                    exportExternalRequested=true;
                else status="Refresh an idle board before exporting.";
            }
            float actionWidth = inner / 6f;
            if (Button(115, 15, actionWidth - 3, "Refresh"))
            { refresh = true; pan = confirming = false; pending = null; }
            if (Button(115, 15 + actionWidth, actionWidth - 3, "Place on map"))
            {
                if (snapshot != null && selectedEnemy != null && !refresh && !pan && !terrainRefresh)
                { BeginMapTool(1); return; }
                status = "Refresh and select a " + PlacementKind.ToLowerInvariant() + " first.";
            }
            if (Button(115, 15 + 2 * actionWidth, actionWidth - 3, "Remove on map"))
            {
                if (snapshot != null && !refresh && !pan) { BeginMapTool(2); return; }
                status = "Refresh the current solo board first.";
            }
            if (Button(115, 15 + 3 * actionWidth, actionWidth - 3, showTerrain ? "Edit terrain" : "Edit objects"))
            {
                if (snapshot != null && !refresh && !pan) { if (showTerrain) BeginMapTool(7); else BeginMapTool(5); return; }
                status = "Refresh the current solo board first.";
            }
            if (Button(115, 15 + 4 * actionWidth, actionWidth - 3, "Edit walls"))
            {
                if (snapshot != null && !refresh && !pan && ObjectRelocator.WallReady)
                {
                    var anchor = selectedTile;
                    BeginMapTool(6);
                    if (anchor?.Available == true) QueueWallGridTile(anchor.X, anchor.Y);
                    return;
                }
                status = ObjectRelocator.WallReady ? "Refresh the current solo board first." : "Native wall editing unavailable.";
            }
            if (Button(115, 15 + 5 * actionWidth, actionWidth - 3, PlacementCategory))
            {
                if (showTerrain) { showTerrain = false; showPois = false; showTraps = false; showProps = false; }
                else if (showPois) { showPois = false; showTraps = false; showProps = false; showTerrain = true; terrainRefresh = true; }
                else if (showTraps) { showTraps = false; showProps = false; showPois = true; }
                else if (showProps) { showProps = false; showTraps = true; }
                else showProps = true;
                selectedEnemy = null; selectedTile = null; pending = null; confirming = false;
                ApplyFilter();
                status = showTerrain ? terrainCatalogStatus : showPois ? poiCatalogStatus : showTraps ? trapCatalogStatus :
                    showProps ? props.Count + " destructible props available." : enemies.Count + " enemies available.";
            }
            if (snapshot == null)
            {
                Label(145, status);
                Label(171, "House rules must be running; start a new local solo campaign.");
                return;
            }
            float bw = left / 4;
            if (Button(141, 15, bw - 2, "X-")) QueuePan(-WindowSize, 0);
            if (Button(141, 15 + bw, bw - 2, "X+")) QueuePan(WindowSize, 0);
            if (Button(141, 15 + bw * 2, bw - 2, "Y-")) QueuePan(0, -WindowSize);
            if (Button(141, 15 + bw * 3, bw - 2, "Y+")) QueuePan(0, WindowSize);
            for (int row = 0; row < WindowSize; row++)
                for (int col = 0; col < WindowSize; col++)
                {
                    var tile = cells[col, row];
                    if (tile == null) continue;
                    if (GUI.Button(new Rect(x + 15 + col * cell, y + 168 + (WindowSize - 1 - row) * cell,
                        cell - 1, cell - 1), ReferenceEquals(tile, selectedTile) ? "*" : showTerrain && TerrainEditor.At(snapshot,tile.X,tile.Y)!=null ? "T" : tile.Symbol) && tile.Exists)
                    { selectedTile = tile; confirming = false; pending = null; }
                }
            var typed = GUI.TextField(new Rect(rx, y + 141, right, 24), filter, 100);
            if (typed != filter) { filter = typed; ApplyFilter(); confirming = false; selectedEnemy = null; pending = null; }
            float footer = height - 96;
            int rows = Math.Max(1, (int)((footer - 193) / 24));
            int pages = Math.Max(1, (matches.Count + rows - 1) / rows);
            enemyPage = Math.Clamp(enemyPage, 0, pages - 1);
            for (int i = 0; i < rows && enemyPage * rows + i < matches.Count; i++)
            {
                var enemy = matches[enemyPage * rows + i];
                if (GUI.Button(new Rect(rx, y + 167 + i * 24, right, 23), (ReferenceEquals(selectedEnemy, enemy) ? "* " : "") + enemy.Name))
                { selectedEnemy = enemy; confirming = false; pending = null; }
            }
            if (GUI.Button(new Rect(rx, y + footer - 25, 34, 24), "<")) enemyPage = Math.Max(0, enemyPage - 1);
            GUI.Label(new Rect(rx + 37, y + footer - 25, right - 75, 23), (enemyPage + 1) + "/" + pages + " | " + matches.Count);
            if (GUI.Button(new Rect(rx + right - 34, y + footer - 25, 34, 24), ">")) enemyPage = Math.Min(pages - 1, enemyPage + 1);
            Label(footer - 2, selectedTile == null ? "Board " + sizeX + "x" + sizeY + " | origin (" + startX + "," + startY + ")" + (showTerrain ? " | T = placed terrain" : " | . free # blocked P piece") :
                "(" + selectedTile.X + "," + selectedTile.Y + ") " + selectedTile.Detail);
            if (showTerrain)
            {
                GUI.Label(new Rect(x + 15,y + footer + 20,inner-228,22),"Terrain: "+(selectedEnemy?.Name ?? "choose a loaded model"));
                if (Button(footer + 20,15+inner-225,112,"Rotate "+terrainRotation+" deg"))
                { terrainRotation=(terrainRotation+90)%360; confirming=false; }
                if (Button(footer + 20,15+inner-111,111,"Size: "+terrainSize+" tiles"))
                { terrainSize=terrainSize==8?1:terrainSize*2; confirming=false; }
            }
            else Label(footer + 20, PlacementKind + ": " + (selectedEnemy?.Name ??
                (showPois ? "select registered chest or fountain" : showTraps ? "select registered native trap/hazard" : showProps ? "select registered 1x1 destructible prop" : "select registered 1x1 enemy from list")));
            var placedTerrain = showTerrain && selectedTile != null ? TerrainEditor.At(snapshot,selectedTile.X,selectedTile.Y) : null;
            if (placedTerrain != null && !refresh && !pan && !pendingTerrainRemoval.HasValue && !ObjectRelocator.Waiting)
            {
                if (Button(footer + 42,15,inner,confirming ? "Confirm terrain removal" : "Remove placed terrain"))
                {
                    if (confirming) { pendingTerrainRemoval=(snapshot,placedTerrain); confirming=false; }
                    else confirming=true;
                }
            }
            else if (selectedTile?.Available == true && selectedEnemy != null && !refresh && !pan && pending == null)
            {
                if (Button(footer + 42, 15, inner, confirming ? (showTerrain ? "Confirm terrain placement (visual only)" : showPois ? "Confirm interactable spawn (local solo)" : showTraps ? "Confirm trap spawn (local solo)" : showProps ? "Confirm prop spawn (local solo)" : "Confirm enemy spawn (local solo)") : (showTerrain ? "Place selected terrain" : showPois ? "Place selected interactable" : showTraps ? "Place selected trap" : showProps ? "Place selected prop" : "Place selected enemy")))
                {
                    if (confirming) { pending = new SpawnCommand(snapshot, selectedTile, selectedEnemy, terrainRotation, terrainSize); confirming = false; }
                    else confirming = true;
                }
            }
            else Label(footer + 42, "Select a free tile and eligible " + PlacementKind.ToLowerInvariant() + ".");
            Label(height - 27, status);
        }
        catch (Exception ex)
        {
            Clear();
            if (!guiErrorLogged) log.LogWarning("BMF level editor GUI: " + ex.GetBaseException().Message);
            guiErrorLogged = true;
            GUI.Label(new Rect(x + 15, y + 118, width - 30, 24), "Editor interface unavailable; see BepInEx log.");
        }
    }

    internal void DrawHeroForms(float x, float y, float width, float height)
    {
        if (!plugin.HeroFormsEnabled) return;
        SelectView(true);
        try
        {
            float inner = width - 30;
            void Label(float top, string value) => GUI.Label(new Rect(x + 15, y + top, inner, 22), value);
            float half = (inner - 6) / 2;
            if (GUI.Button(new Rect(x + 15, y + 91, half, 23), (startingFormsView ? "" : "* ") + "Live forms") && startingFormsView)
            { startingFormsView = false; selectedEnemy = null; enemyPage = 0; }
            if (GUI.Button(new Rect(x + 21 + half, y + 91, half, 23), (startingFormsView ? "* " : "") + "Starting Forms") && !startingFormsView)
            { startingFormsView = true; selectedEnemy = null; menuMonsterKey = null; enemyPage = 0; refresh = true; }
            if (startingFormsView) { DrawStartingForms(x, y, width, height); return; }
            if (GUI.Button(new Rect(x + 15, y + 115, half, 25), "Refresh forms"))
            { refresh = true; selectedEnemy = null; pendingForm = null; }
            if (GUI.Button(new Rect(x + 21 + half, y + 115, half, 25), "Transform hero"))
            {
                if (snapshot != null && selectedEnemy != null && !refresh)
                { BeginMapTool(3); return; }
                status = "Refresh and select a creature form first.";
            }
            if (snapshot == null)
            {
                Label(146, status);
                Label(172, StartingFormMenu.IsOpen ? "Open Starting Forms to choose heroes and monsters before playing." :
                    "House rules must be running; start a new local solo campaign.");
                return;
            }
            var typed = GUI.TextField(new Rect(x + 15, y + 145, inner, 25), filter, 100);
            if (typed != filter) { filter = typed; ApplyFilter(); selectedEnemy = null; pendingForm = null; }
            float footer = height - 103;
            int rows = Math.Max(1, (int)((footer - 203) / 24));
            int pages = Math.Max(1, (matches.Count + rows - 1) / rows);
            enemyPage = Math.Clamp(enemyPage, 0, pages - 1);
            for (int i = 0; i < rows && enemyPage * rows + i < matches.Count; i++)
            {
                var form = matches[enemyPage * rows + i];
                if (GUI.Button(new Rect(x + 15, y + 174 + i * 24, inner, 23), (ReferenceEquals(selectedEnemy, form) ? "* " : "") + form.Name))
                { selectedEnemy = form; pendingForm = null; }
            }
            if (GUI.Button(new Rect(x + 15, y + footer - 25, 65, 24), "<")) enemyPage = Math.Max(0, enemyPage - 1);
            GUI.Label(new Rect(x + 84, y + footer - 25, inner - 140, 23), (enemyPage + 1) + "/" + pages + " | " + matches.Count + " forms");
            if (GUI.Button(new Rect(x + 15 + inner - 65, y + footer - 25, 65, 24), ">")) enemyPage = Math.Min(pages - 1, enemyPage + 1);
            Label(footer, "Hero form: " + (selectedEnemy?.Name ?? "select registered creature or boss from list"));
            Label(footer + 24, "Select a form, press Transform hero, then middle-click a hero or transformed form.");
            Label(footer + 48, HeroFormPersistence.Status);
            Label(height - 27, status);
        }
        catch (Exception ex)
        {
            Clear();
            if (!guiErrorLogged) log.LogWarning("BMF Hero Forms GUI: " + ex.GetBaseException().Message);
            guiErrorLogged = true;
            GUI.Label(new Rect(x + 15, y + 118, width - 30, 24), "Hero Forms unavailable; see BepInEx log.");
        }
    }

    private void DrawStartingForms(float x, float y, float width, float height)
    {
        float inner = width - 30, half = (inner - 6) / 2;
        void Label(float top, string value) => GUI.Label(new Rect(x + 15, y + top, inner, 22), value);
        if (!HeroStartingForms.Available) { Label(120, HeroStartingForms.Status); return; }
        bool mainMenu = StartingFormMenu.IsOpen;
        if (GUI.Button(new Rect(x + 15, y + 115, half, 25),
            "Starting forms: " + (HeroStartingForms.Enabled ? "ON" : "OFF")))
            HeroStartingForms.SetEnabled(!HeroStartingForms.Enabled);
        if (GUI.Button(new Rect(x + 21 + half, y + 115, half, 25), "Refresh forms & party"))
        { refresh = true; selectedEnemy = null; menuMonsterKey = null; enemyPage = 0; }

        var heroes = HeroStartingForms.Choices();
        int index = 0;
        for (int i = 0; i < heroes.Count; i++)
            if (heroes[i].Key == startingHeroKey) { index = i; break; }
        if (GUI.Button(new Rect(x + 15, y + 145, 65, 24), "<")) index = Math.Max(0, index - 1);
        if (GUI.Button(new Rect(x + 15 + inner - 65, y + 145, 65, 24), ">")) index = Math.Min(Math.Max(0, heroes.Count - 1), index + 1);
        var hero = heroes.Count == 0 ? null : heroes[index];
        startingHeroKey = hero?.Key;
        GUI.Label(new Rect(x + 86, y + 145, inner - 142, 24), hero == null ? (mainMenu ? "Waiting for local saved heroes; press Refresh." : "Start a local solo adventure to select a hero.") :
            (index + 1) + "/" + heroes.Count + " | " + hero.Name + (hero.Present ? "" : " (saved, unavailable)"));
        Label(172, "Starting form: " + (hero?.Assignment?.FormName ?? "Original hero"));
        string typed = GUI.TextField(new Rect(x + 15, y + 197, inner, 25), filter, 100);
        if (typed != filter) { filter = typed; ApplyFilter(); selectedEnemy = null; menuMonsterKey = null; }
        var monsters = new List<Enemy>();
        if (mainMenu)
        {
            foreach (var candidate in StartingFormMenu.Monsters)
                if (candidate.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || candidate.Key.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    monsters.Add(new Enemy(null, candidate.Name, candidate.Key, true));
        }
        else foreach (var candidate in matches) if (candidate.IsMonster) monsters.Add(candidate);
        float footer = height - 103;
        int rows = Math.Max(1, (int)((footer - 253) / 24));
        int pages = Math.Max(1, (monsters.Count + rows - 1) / rows);
        enemyPage = Math.Clamp(enemyPage, 0, pages - 1);
        for (int i = 0; i < rows && enemyPage * rows + i < monsters.Count; i++)
        {
            var form = monsters[enemyPage * rows + i];
            if (GUI.Button(new Rect(x + 15, y + 226 + i * 24, inner, 23), ((mainMenu ? menuMonsterKey == form.Key : ReferenceEquals(selectedEnemy, form)) ? "* " : "") + form.Name))
            {
                if (mainMenu) menuMonsterKey = form.Key;
                else selectedEnemy = form;
            }
        }
        if (monsters.Count == 0) Label(226, mainMenu || snapshot == null ? StartingFormMenu.Status :
            "Refresh on a playable board to browse registered monsters.");
        if (GUI.Button(new Rect(x + 15, y + footer - 25, 65, 24), "<")) enemyPage = Math.Max(0, enemyPage - 1);
        GUI.Label(new Rect(x + 84, y + footer - 25, inner - 140, 23), (enemyPage + 1) + "/" + pages + " | " + monsters.Count + " monsters");
        if (GUI.Button(new Rect(x + 15 + inner - 65, y + footer - 25, 65, 24), ">")) enemyPage = Math.Min(pages - 1, enemyPage + 1);
        if (GUI.Button(new Rect(x + 15, y + footer, half, 25), "Save starting form"))
        {
            if (mainMenu && hero != null && hero.Present && menuMonsterKey != null && !refresh)
                HeroStartingForms.AssignFromMenu(hero.Key, menuMonsterKey);
            else if (!mainMenu && hero != null && hero.Present && snapshot != null && selectedEnemy != null && selectedEnemy.IsMonster && !refresh)
                HeroStartingForms.Assign(snapshot, hero.Key, selectedEnemy.Definition, Call(selectedEnemy.Definition, "get_PieceTypeId"), selectedEnemy.Name);
            else HeroStartingForms.ReportSelectionNeeded();
        }
        if (GUI.Button(new Rect(x + 21 + half, y + footer, half, 25), "Use original next adventure") && hero != null)
            HeroStartingForms.ClearChoice(hero.Key);
        string monsterName = mainMenu ? StartingFormMenu.FindMonster(menuMonsterKey)?.Name : selectedEnemy?.Name;
        Label(footer + 27, "Selected monster: " + (monsterName ?? "none"));
        Label(footer + 49, mainMenu ? "Main menu: saved per character; monster validated at adventure start." :
            "Saved per character. Blocked starting forms search for nearby space.");
        Label(height - 28, HeroStartingForms.Status);
    }

    private void QueuePan(int dx, int dy)
    {
        panX = dx; panY = dy; pan = true; confirming = false; pending = null;
    }
}
