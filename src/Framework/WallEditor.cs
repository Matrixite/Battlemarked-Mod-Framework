using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;
using UObject = UnityEngine.Object;

namespace Battlemarked.ModFramework;

// A session-local edge editor. Authored meshes are not individually addressable
// in the runtime scene, so only walls created by this editor can be removed.
internal static class WallEditor
{
    internal sealed class Edge
    {
        internal readonly int X, Y, ToX, ToY;
        internal readonly bool Remove;
        internal (int,int,int,int) Key => (X,Y,ToX,ToY);
        internal Edge(int x, int y, int toX, int toY, bool remove)
        { X=x; Y=y; ToX=toX; ToY=toY; Remove=remove; }
    }
    private static readonly Dictionary<(int,int,int,int), GameObject> walls = new();
    private static LevelEditor.Context session;
    private static Type flagType;
    private static MethodInfo exists, getTile, occupied, set, unset, blocked, minimum, sizeX, sizeY;
    private static ConstructorInfo point;
    internal static bool Ready => blocked != null;
    private static Type Model(string name) => Assembly.Load("Jade.GameModel").GetType("Jade.GameModel." + name, true);
    private static object Get(object o, string name) => DebugWorkspace.ReadMember(o, name);
    private static object Call(object o, string name) => DebugWorkspace.Call(o, name);
    private static MethodInfo Bind(Type t, string name, Type result, params Type[] args)
    {
        var method = t.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, args, null);
        if (method == null || method.ReturnType != result || method.ContainsGenericParameters)
            throw new InvalidOperationException("Wall binding missing: " + name);
        return method;
    }
    private static int Flag(string name) => Convert.ToInt32(Enum.Parse(flagType, name));
    internal static void Attach()
    {
        blocked = null;
        var tiles = Model("TileSet"); var helpers = Model("TileSetHelpers");
        var p = Model("IntPoint2D"); flagType = Model("TileFlag");
        if (Flag("WallNorth") != 1 || Flag("WallSouth") != 2 || Flag("WallEast") != 4 || Flag("WallWest") != 8)
            throw new InvalidOperationException("Unexpected wall flag layout.");
        foreach (string name in new[] { "Door", "Stair", "BlocksWalking" }) _ = Flag(name);
        point = p.GetConstructor(new[] { typeof(int), typeof(int) }) ??
            throw new InvalidOperationException("Native point unavailable.");
        minimum = Bind(helpers, "MinCoordinate", p, tiles);
        sizeX = Bind(helpers, "SizeX", typeof(int), tiles);
        sizeY = Bind(helpers, "SizeY", typeof(int), tiles);
        exists = Bind(helpers, "TileExist", typeof(bool), tiles, typeof(int), typeof(int));
        getTile = Bind(helpers, "GetTile", Model("Tile"), tiles, typeof(int), typeof(int));
        occupied = Bind(Model("BoardHelpers"), "TryGetPieceAtPoint", typeof(bool), Model("Board"), p, Model("Piece").MakeByRefType());
        set = Bind(helpers, "SetTileFlag", typeof(void), tiles, typeof(int), typeof(int), flagType);
        unset = Bind(helpers, "UnsetTileFlag", typeof(void), tiles, typeof(int), typeof(int), flagType);
        blocked = Bind(helpers, "WallInTheWayOfMove", typeof(bool), tiles, typeof(int), typeof(int), typeof(int), typeof(int));
    }
    private static (int A,int B) Masks(Edge e) => e.ToX > e.X ? (4,8) : e.ToX < e.X ? (8,4) : e.ToY > e.Y ? (1,2) : (2,1);
    private static object Tile(LevelEditor.Context c, int x, int y)
    {
        var min = minimum.Invoke(null,new object[] { c.TileSet });
        int minX=(int)Get(min,"x"), minY=(int)Get(min,"y");
        int width=(int)sizeX.Invoke(null,new object[] { c.TileSet }), height=(int)sizeY.Invoke(null,new object[] { c.TileSet });
        if (width<1 || height<1 || x<minX || y<minY || (long)x>= (long)minX+width || (long)y>= (long)minY+height)
            throw new InvalidOperationException("Wall endpoint outside board bounds.");
        var args = new object[] { c.TileSet,x,y };
        if (exists.Invoke(null,args) is not bool found || !found)
            throw new InvalidOperationException("Both endpoints must be live board tiles.");
        return getTile.Invoke(null,args);
    }
    private static int Flags(LevelEditor.Context c, int x,int y) => Convert.ToInt32(Get(Tile(c,x,y),"flags"));
    private static float CheckTile(LevelEditor.Context c, int x,int y)
    {
        var tile = Tile(c,x,y);
        int flags = Convert.ToInt32(Get(tile,"flags"));
        if (Call(tile,"get_IsWalkable") is not bool walk || !walk ||
            Get(tile,"tileIsTemporarilyBlocked") is not bool temp || temp ||
            (flags & (Flag("Door") | Flag("Stair") | Flag("BlocksWalking"))) != 0)
            throw new InvalidOperationException("Doors, stairs and blocked tiles are protected.");
        var p = point.Invoke(new object[] { x,y });
        if (occupied.Invoke(null,new object[] { c.Board,p,null }) is not bool hasPiece || hasPiece ||
            LevelEditor.HasWallTileEffect(c,p))
            throw new InvalidOperationException("Both tiles must be free of pieces and tile effects.");
        return Convert.ToSingle(Call(tile,"get_Height"));
    }
    private static bool Blocked(LevelEditor.Context c, Edge e, bool reverse) => (bool)blocked.Invoke(null,
        reverse ? new object[] { c.TileSet,e.ToX,e.ToY,e.X,e.Y } : new object[] { c.TileSet,e.X,e.Y,e.ToX,e.ToY });
    internal static Edge Prepare(LevelEditor.Context c,int x,int y,int toX,int toY)
    {
        if (!Ready) throw new InvalidOperationException("Native wall bindings unavailable.");
        if (Math.Abs((long)x-toX)+Math.Abs((long)y-toY)!=1)
            throw new InvalidOperationException("Select two orthogonally adjacent tiles.");
        if (x>toX || (x==toX && y>toY)) { (x,toX)=(toX,x); (y,toY)=(toY,y); }
        if (session != null && !session.SameSession(c))
            throw new InvalidOperationException("Wall editor session changed.");
        var edge = new Edge(x,y,toX,toY,walls.ContainsKey((x,y,toX,toY)));
        Validate(c,edge);
        return edge;
    }
    // Shared by the read-only selection UI and authoritative mutation checks.
    internal static bool SameHeight(float first, float second) =>
        float.IsFinite(first) && float.IsFinite(second) && Math.Abs(first-second)<=0.001f;

    internal static bool TryPrepare(LevelEditor.Context c, int x,int y,int toX,int toY, out Edge edge)
    {
        edge=null;
        try { edge=Prepare(c,x,y,toX,toY); return true; }
        catch (InvalidOperationException) { return false; }
    }

    internal static void Validate(LevelEditor.Context c, Edge e)
    {
        if (!Ready || Math.Abs((long)e.X-e.ToX)+Math.Abs((long)e.Y-e.ToY)!=1)
            throw new InvalidOperationException("Invalid wall edge.");
        float h1=CheckTile(c,e.X,e.Y), h2=CheckTile(c,e.ToX,e.ToY);
        if (!SameHeight(h1,h2))
            throw new InvalidOperationException("Tile heights differ (" + h1.ToString("R") + " / " + h2.ToString("R") + ").");
        var (a,b)=Masks(e);
        bool first=(Flags(c,e.X,e.Y)&a)!=0, second=(Flags(c,e.ToX,e.ToY)&b)!=0;
        if (e.Remove != walls.ContainsKey(e.Key) || first!=e.Remove || second!=e.Remove ||
            Blocked(c,e,false)!=e.Remove || Blocked(c,e,true)!=e.Remove)
            throw new InvalidOperationException("Existing authored walls or changed edges are protected.");
    }
    private static void Write(LevelEditor.Context c,int x,int y,int mask,bool on) =>
        (on ? set : unset).Invoke(null,new object[] { c.TileSet,x,y,Enum.ToObject(flagType,mask) });
    // Only the editor-owned BlocksWalking bit may be changed. Other native
    // tile flags, including authored walls, must survive unchanged.
    internal static void ValidateTerrainCell(LevelEditor.Context c,int x,int y,bool owned)
    {
        if (!Ready) throw new InvalidOperationException("Native terrain movement bindings unavailable.");
        if (!owned) { CheckTile(c,x,y); return; }
        int flags=Flags(c,x,y);
        if ((flags&Flag("BlocksWalking"))==0 || (flags&(Flag("Door")|Flag("Stair")))!=0)
            throw new InvalidOperationException("Editor-owned terrain block changed; cannot clear safely.");
    }
    internal static void WriteTerrainCell(LevelEditor.Context c,int x,int y,bool on)
    {
        int before=Flags(c,x,y), mask=Flag("BlocksWalking");
        Write(c,x,y,mask,on);
        int after=Flags(c,x,y);
        if (after!=(on ? before|mask : before&~mask) ||
            (on && Call(Tile(c,x,y),"get_IsWalkable") is not false))
            throw new InvalidOperationException("Native terrain movement flag verification failed.");
    }

    private static void SetPair(LevelEditor.Context c,Edge e,bool on)
    {
        var (a,b)=Masks(e);
        Write(c,e.X,e.Y,a,on); Write(c,e.ToX,e.ToY,b,on);
        if (((Flags(c,e.X,e.Y)&a)!=0)!=on || ((Flags(c,e.ToX,e.ToY)&b)!=0)!=on ||
            Blocked(c,e,false)!=on || Blocked(c,e,true)!=on)
            throw new InvalidOperationException("Native wall verification failed.");
    }
    private static GameObject CreateVisual(LevelEditor.Context live, Edge e)
    {
        if (!HouseRules.TryGetLevelEditorPicker(live,out var handler,out var reason))
            throw new InvalidOperationException(reason);
        var cameraRoot=Call(Get(handler,"cameraControlModel"),"get_ActiveCamera");
        if (Call(cameraRoot,"get_Camera") is not Camera camera || camera==null || !camera.isActiveAndEnabled)
            throw new InvalidOperationException("Active game camera unavailable for wall visual.");
        var presenter=Get(handler,"boardPresenter");
        if (presenter==null) throw new InvalidOperationException("Board presenter unavailable.");
        var method=presenter.GetType().GetMethod("BoardPositionToWorld",new[] { point.DeclaringType });
        if (method==null || method.ReturnType!=typeof(Vector3)) throw new InvalidOperationException("Board world coordinates unavailable.");
        var a=(Vector3)method.Invoke(presenter,new[] { point.Invoke(new object[] { e.X,e.Y }) });
        var b=(Vector3)method.Invoke(presenter,new[] { point.Invoke(new object[] { e.ToX,e.ToY }) });
        var delta=b-a;
        float spacing=delta.magnitude;
        if (!float.IsFinite(spacing) || spacing<0.01f || Math.Abs(delta.y)>0.01f)
            throw new InvalidOperationException("Invalid wall world coordinates.");
        try
        {
            return WallVisual.Create("BMF editor wall "+e.Key,(a+b)*0.5f,
                Quaternion.LookRotation(delta.normalized,Vector3.up),spacing,WallVisual.VisibleLayer(camera,live.Scene),camera,live.Scene);
        }
        catch
        {
            if (walls.Count==0) WallVisual.Release();
            throw;
        }
    }
    internal static string Apply(LevelEditor.Context live, LevelEditor.Context simulation, Edge edge)
    {
        if (session!=null && !session.SameSession(live)) throw new InvalidOperationException("Wall session changed.");
        Validate(live, edge); Validate(simulation, edge);
        GameObject visual=null;
        if (!edge.Remove) visual=CreateVisual(live,edge);
        else if (walls[edge.Key]==null) throw new InvalidOperationException("Editor wall visual no longer exists.");
        bool distinct=live.TileSet.Pointer!=simulation.TileSet.Pointer;
        try
        {
            SetPair(simulation,edge,!edge.Remove);
            if (distinct) SetPair(live,edge,!edge.Remove);
            if (edge.Remove)
            {
                UObject.Destroy(walls[edge.Key]);
                walls.Remove(edge.Key);
                if (walls.Count==0) WallVisual.Release();
            }
            else
            {
                visual.SetActive(true);
                walls.Add(edge.Key,visual);
            }
            session=live;
            return edge.Remove ? "Editor wall removed; check movement." : "Editor wall placed; check movement.";
        }
        catch
        {
            if (visual!=null) UObject.Destroy(visual);
            if (walls.Count==0) WallVisual.Release();
            // Rollback both copies, including a partially applied pair.
            Exception rollback=null;
            try { SetPair(simulation,edge,edge.Remove); } catch(Exception ex) { rollback=ex; }
            if (distinct) try { SetPair(live,edge,edge.Remove); } catch(Exception ex) { rollback=ex; }
            if (rollback!=null) throw new InvalidOperationException("Wall rollback failed; exit disposable save.",rollback);
            throw;
        }
    }
    internal static void Tick()
    {
        if (session==null) return;
        // Do not clear when the editor UI closes or temporary actions are in progress.
        if (SceneManager.GetActiveScene().handle!=session.Scene ||
            (Time.frameCount % 30 == 0 && HouseRules.TryGetLevelEditorContext(out var current,out _) && !session.SameSession(current)))
            ClearVisuals();
    }
    private static void ClearVisuals()
    {
        foreach(var wall in walls.Values) if(wall!=null) UObject.Destroy(wall);
        walls.Clear(); WallVisual.Release(); session=null;
    }
    // Stopping the module while on the board must not hide still-active walls.
    // Keep the ledger until a scene/session transition; reattach can remove them.
    internal static void Stop() { blocked=null; }
}
