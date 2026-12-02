using System.Reflection;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.SceneManagement;
using UObject = UnityEngine.Object;

namespace Battlemarked.ModFramework;

// Session-only terrain visuals with optional editor-owned movement flags. Rebuild complete static visual assemblies
// using references to the installed game's loaded meshes/materials; never clone
// game scripts, colliders, interactions, native pieces or an entire level.
internal static class TerrainEditor
{
    private const int ScanLimit=4096, PartLimit=32, CatalogueLimit=256;
    internal sealed class Part
    {
        internal Mesh Mesh;
        internal Il2CppReferenceArray<Material> Materials;
        internal MeshRenderer Source;
        internal Vector3 Position, Scale, Min, Max;
        internal Quaternion Rotation;
        internal int Layer;
    }
    internal sealed class Entry
    {
        internal GameObject Source;
        internal string Key, Name;
        internal readonly List<Part> Parts=new();
        internal Vector3 Min, Max;
        internal bool Oversized;
    }
    internal sealed class Placed
    {
        internal GameObject Visual;
        internal string Name;
        internal int X,Y,Rotation,Size;
        internal Vector3 Dimensions;
        internal (int X,int Y)[] SolidCells=Array.Empty<(int,int)>();
        internal bool Solid => SolidCells.Length!=0;
    }
    internal sealed class SolidEdit
    {
        internal readonly Placed Target;
        internal readonly (int X,int Y)[] Cells;
        internal readonly bool MakeSolid,Remove;
        internal SolidEdit(Placed target,(int X,int Y)[] cells,bool makeSolid,bool remove=false)
        { Target=target; Cells=cells; MakeSolid=makeSolid; Remove=remove; }
    }
    private static LevelEditor.Context session;
    private static readonly Dictionary<(int,int),Placed> placed=new();

    private static bool Has(string name, params string[] words) => words.Any(word=>name.Contains(word,StringComparison.OrdinalIgnoreCase));
    private static bool TerrainName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Has(name,"BMF ","hero","creature","enemy","character","player",
            "baseplate","fountain","chest","trigger","collider","collision","particle","hud","vfx","preview")) return false;
        string key=name.Trim().ToLowerInvariant();
        if (new[] { "terrain","environment","scene","level","walls","rocks","trees","floors","tiles","scenery","props" }.Contains(key)) return false;
        return Has(name,"rock","stone","boulder","cliff","wall","pillar","column","tree","bush","plant",
            "ruin","rubble","fence","bridge","arch","statue","floor","tile","platform","stair","building","house","roof","crate");
    }
    private static GameObject RootFor(MeshRenderer renderer)
    {
        GameObject result=null;
        var t=renderer.transform;
        // Group mesh children under a named terrain assembly, but never walk
        // unbounded ancestors into a whole scene or board root.
        for (int i=0;i<5 && t!=null;i++,t=t.parent)
        {
            var go=t.gameObject;
            if (go==null || Has(go.name,"BMF ","hero","creature","enemy","character","player","baseplate","chest","fountain","hud","vfx")) return null;
            if (TerrainName(go.name)) result=go;
        }
        return result;
    }
    private static T ComponentOf<T>(GameObject go) where T : Component
    {
        var raw=go.GetComponent(Il2CppType.From(typeof(T)));
        return raw==null ? null : LevelEditor.FindCast(typeof(T)).Invoke(raw,null) as T;
    }
    private static T Add<T>(GameObject go) where T : Component
    {
        var raw=go.AddComponent(Il2CppType.From(typeof(T)));
        var result=raw==null ? null : LevelEditor.FindCast(typeof(T)).Invoke(raw,null) as T;
        if (result==null || result.Pointer!=raw.Pointer) throw new InvalidOperationException("Terrain renderer component unavailable.");
        return result;
    }
    private static bool Finite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    private static float Largest(Vector3 v) => Math.Max(v.x,Math.Max(v.y,v.z));

    internal static List<Entry> Scan(LevelEditor.Context live)
    {
        if (!HouseRules.TryGetLevelEditorContext(out var current,out _) || !live.SameSession(current))
            throw new InvalidOperationException("Terrain catalogue session changed.");
        var groups=new Dictionary<IntPtr,Entry>();
        var renderers=Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(MeshRenderer)));
        var cast=LevelEditor.FindCast(typeof(MeshRenderer));
        int inspected=0, skipped=0;
        if (renderers!=null)
        foreach (var raw in renderers)
        {
            if (++inspected>ScanLimit) break;
            try
            {
                if (raw==null || cast.Invoke(raw,null) is not MeshRenderer renderer || renderer==null || !renderer.enabled) continue;
                var go=renderer.gameObject;
                if (go==null || (go.scene.IsValid() && (!go.scene.isLoaded || !go.activeInHierarchy))) continue;
                var root=RootFor(renderer);
                if (root==null || root.Pointer==IntPtr.Zero) continue;
                if (!groups.TryGetValue(root.Pointer,out var entry))
                {
                    entry=new Entry { Source=root, Name=root.name, Key=root.name+" | "+root.Pointer.ToString("X") };
                    groups.Add(root.Pointer,entry);
                }
                if (entry.Oversized) continue;
                if (entry.Parts.Count>=PartLimit) { entry.Oversized=true; continue; }
                var filter=ComponentOf<MeshFilter>(go);
                var mesh=filter?.sharedMesh;
                var mats=renderer.sharedMaterials;
                if (mesh==null || mesh.vertexCount<3 || mats==null || mats.Length<1 || mats.Length>16) continue;
                bool valid=true;
                foreach (var mat in mats)
                    if (mat==null || mat.shader==null || mat.shader.name.Contains("InternalErrorShader",StringComparison.OrdinalIgnoreCase))
                    { valid=false; break; }
                if (!valid) continue;
                var bounds=renderer.bounds;
                var part=new Part { Mesh=mesh, Materials=mats, Source=renderer, Position=renderer.transform.position,
                    Scale=renderer.transform.lossyScale, Rotation=renderer.transform.rotation, Min=bounds.min, Max=bounds.max, Layer=go.layer };
                if (!Finite(part.Position) || !Finite(part.Scale) || !Finite(part.Min) || !Finite(part.Max)) continue;
                if (entry.Parts.Count==0) { entry.Min=part.Min; entry.Max=part.Max; }
                else { entry.Min=Vector3.Min(entry.Min,part.Min); entry.Max=Vector3.Max(entry.Max,part.Max); }
                entry.Parts.Add(part);
            }
            catch (Exception) { skipped++; }
        }
        var results=new List<Entry>();
        var seen=new HashSet<string>();
        foreach (var entry in groups.Values.OrderBy(e=>e.Name,StringComparer.OrdinalIgnoreCase))
        {
            if (entry.Oversized || entry.Parts.Count==0 || !Finite(entry.Max-entry.Min) || Largest(entry.Max-entry.Min)<=0.001f) continue;
            // Deduplicate repeated instances of the same native mesh/material assembly.
            var signature=string.Join(";",entry.Parts.Select(p=>p.Mesh.Pointer.ToString("X")+":"+
                string.Join(",",p.Materials.Select(m=>m.Pointer.ToString("X")))+":"+LocalSignature(p,entry.Min)).OrderBy(s=>s,StringComparer.Ordinal));
            if (!seen.Add(signature)) continue;
            entry.Name+=" ("+entry.Parts.Count+" mesh"+(entry.Parts.Count==1?"":"es")+")";
            results.Add(entry);
            if (results.Count>=CatalogueLimit) break;
        }
        Plugin.Instance?.Log.LogInfo("BMF terrain catalogue: "+results.Count+" complete visual assemblies; "+Math.Min(inspected,ScanLimit)+
            " renderers inspected; "+skipped+" unreadable.");
        return results;
    }

    private static string LocalSignature(Part part,Vector3 origin)
    {
        var v=part.Position-origin;
        return string.Join(",",new[] { v.x,v.y,v.z,part.Scale.x,part.Scale.y,part.Scale.z,
            part.Rotation.x,part.Rotation.y,part.Rotation.z,part.Rotation.w }.Select(n=>Math.Round(n,3).ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    internal static Vector3 BoardPositionToWorld(object handler,object point)
    {
        var presenter=DebugWorkspace.ReadMember(handler,"boardPresenter");
        if (presenter==null || point==null) throw new InvalidOperationException("Board presenter unavailable.");
        var method=presenter.GetType().GetMethod("BoardPositionToWorld",new[] { point.GetType() });
        if (method==null || method.ReturnType!=typeof(Vector3)) throw new InvalidOperationException("Native board coordinates unavailable.");
        var position=(Vector3)method.Invoke(presenter,new[] { point });
        if (!Finite(position)) throw new InvalidOperationException("Invalid terrain coordinates.");
        return position;
    }

    // Fractional samples remain within the selected tile, avoiding the
    // requirement for an adjacent existing tile when measuring client scale.
    internal static float SubTileSpacing(object handler,int x,int y)
    {
        try
        {
            var presenter=DebugWorkspace.ReadMember(handler,"boardPresenter");
            var method=presenter?.GetType().GetMethod("SubTileBoardPositionToWorld",new[] { typeof(Vector2) });
            if (method==null || method.ReturnType!=typeof(Vector3)) return 0f;
            var center=(Vector3)method.Invoke(presenter,new object[] { new Vector2(x,y) });
            var right=(Vector3)method.Invoke(presenter,new object[] { new Vector2(x+0.25f,y) });
            var up=(Vector3)method.Invoke(presenter,new object[] { new Vector2(x,y+0.25f) });
            if (!Finite(center) || !Finite(right) || !Finite(up)) return 0f;
            float dx=HorizontalSpacing(center,right)*4f, dy=HorizontalSpacing(center,up)*4f;
            if (ValidSpacing(dx) && ValidSpacing(dy))
                return Math.Min(dx,dy);
            if (ValidSpacing(dx)) return dx;
            return ValidSpacing(dy)?dy:0f;
        }
        catch (Exception ex)
        { Plugin.Instance?.Log.LogDebug("BMF terrain fractional board scale: "+ex.GetBaseException().Message); return 0f; }
    }

    internal static bool ValidSpacing(float spacing) => float.IsFinite(spacing) && spacing>0.00001f;
    internal static float HorizontalSpacing(Vector3 first,Vector3 second)
    {
        var delta=second-first;
        return new Vector3(delta.x,0f,delta.z).magnitude;
    }

    internal static float FitScale(Vector3 bounds,float tileSpacing,int size)
    {
        if (size!=1 && size!=2 && size!=4 && size!=8)
            throw new InvalidOperationException("Terrain size must be 1, 2, 4 or 8 tiles.");
        if (!ValidSpacing(tileSpacing)) throw new InvalidOperationException("Could not measure board tile scale; choose another tile.");
        float largest=Largest(bounds);
        if (!Finite(bounds) || !float.IsFinite(largest) || largest<=0.00001f)
            throw new InvalidOperationException("Terrain model bounds are invalid; refresh catalogue.");
        float scale=tileSpacing*size/largest;
        if (!float.IsFinite(scale) || scale<=0f)
            throw new InvalidOperationException("Terrain model scale is invalid.");
        return scale;
    }

    internal static Placed At(LevelEditor.Context live,int x,int y) =>
        live!=null && session!=null && session.SameSession(live) && placed.TryGetValue((x,y),out var item) && item.Visual!=null ? item : null;

    internal static bool HasOwnedBlock(LevelEditor.Context live,int x,int y) =>
        session!=null && session.SameSession(live) && placed.Values.Any(item=>item.SolidCells.Contains((x,y)));

    internal static void Place(LevelEditor.Context live,Entry entry,int x,int y,Vector3 anchor,float spacing,int rotation,int size,Camera camera)
    {
        if (!HouseRules.TryGetLevelEditorContext(out var current,out _) || !live.SameSession(current) ||
            (session!=null && !session.SameSession(live))) throw new InvalidOperationException("Terrain session changed.");
        if (At(live,x,y)!=null) throw new InvalidOperationException("Remove the placed terrain at this tile first.");
        if (placed.TryGetValue((x,y),out var expired) && expired.Visual==null) placed.Remove((x,y));
        if (placed.Count>=128) throw new InvalidOperationException("Terrain placement limit reached.");
        if (entry==null || entry.Parts.Count==0 || entry.Oversized)
            throw new InvalidOperationException("Terrain assembly is unavailable; refresh catalogue.");
        if (!Finite(anchor)) throw new InvalidOperationException("Terrain anchor is invalid.");
        var dimensions=entry.Max-entry.Min;
        Plugin.Instance?.Log.LogInfo("BMF terrain fit: "+entry.Name+"; native bounds "+dimensions+
            "; board spacing "+spacing.ToString("R")+"; requested "+size+" tiles.");
        float scale=FitScale(dimensions,spacing,size);
        if (camera==null || !camera.isActiveAndEnabled) throw new InvalidOperationException("Game camera unavailable.");
        var center=(entry.Min+entry.Max)*0.5f; center.y=entry.Min.y;
        var turn=Quaternion.Euler(0f,rotation,0f);
        var root=new GameObject("BMF placed terrain "+entry.Name);
        try
        {
            root.SetActive(false);
            root.transform.position=anchor;
            // Scale the assembly once, preserving every original part, offset
            // and relative proportion. No individual mesh is cropped.
            root.transform.localScale=Vector3.one*scale;
            int index=0;
            foreach (var part in entry.Parts)
            {
                if (part.Mesh==null || part.Materials==null || part.Materials.Length==0)
                    throw new InvalidOperationException("Loaded terrain asset disappeared; refresh catalogue.");
                foreach (var mat in part.Materials)
                    if (mat==null || mat.shader==null) throw new InvalidOperationException("Terrain material unloaded; refresh catalogue.");
                int layer=(camera.cullingMask & (1<<part.Layer))!=0 ? part.Layer : WallVisual.VisibleLayer(camera,live.Scene);
                var child=new GameObject("Terrain mesh "+(++index));
                child.transform.SetParent(root.transform,false);
                child.layer=layer;
                child.transform.localPosition=turn*(part.Position-center);
                child.transform.localRotation=turn*part.Rotation;
                child.transform.localScale=part.Scale;
                var filter=Add<MeshFilter>(child);
                var renderer=Add<MeshRenderer>(child);
                filter.sharedMesh=part.Mesh;
                renderer.sharedMaterials=part.Materials;
                renderer.enabled=true;
                if (filter.sharedMesh==null || filter.sharedMesh.Pointer!=part.Mesh.Pointer)
                    throw new InvalidOperationException("Terrain mesh assignment failed.");
                // Preserve live per-renderer overrides without modifying native materials.
                if (part.Source!=null)
                {
                    try
                    {
                        var block=new MaterialPropertyBlock();
                        part.Source.GetPropertyBlock(block);
                        renderer.SetPropertyBlock(block);
                    }
                    catch (Exception ex) { Plugin.Instance?.Log.LogDebug("Terrain property overrides unavailable: "+ex.GetBaseException().Message); }
                }
            }
            if (!HouseRules.TryGetLevelEditorContext(out current,out _) || !live.SameSession(current))
                throw new InvalidOperationException("Terrain session changed before activation.");
            root.SetActive(true);
            placed.Add((x,y),new Placed { Visual=root,Name=entry.Name,X=x,Y=y,Rotation=rotation,Size=size,Dimensions=dimensions*scale });
            session=live;
            Plugin.Instance?.Log.LogInfo("BMF terrain placed: "+entry.Name+" at "+x+","+y+" rotation "+rotation+" size "+size+" tiles; scale "+scale.ToString("R"));
        }
        catch { UObject.Destroy(root); throw; }
    }

    private static void ValidateTarget(LevelEditor.Context live,Placed expected)
    {
        if (expected==null || !HouseRules.TryGetLevelEditorContext(out var current,out _) || !live.SameSession(current) ||
            !ReferenceEquals(At(live,expected.X,expected.Y),expected)) throw new InvalidOperationException("Selected editor terrain changed.");
    }
    internal static void Move(LevelEditor.Context live,Placed expected,int x,int y,Vector3 anchor)
    {
        ValidateTarget(live,expected);
        if (expected.Solid) throw new InvalidOperationException("Make terrain decorative before moving.");
        if (placed.ContainsKey((x,y)) || !Finite(anchor)) throw new InvalidOperationException("Terrain destination unavailable.");
        var old=(expected.X,expected.Y);
        placed.Add((x,y),expected);
        try { expected.Visual.transform.position=anchor; }
        catch { placed.Remove((x,y)); throw; }
        placed.Remove(old); expected.X=x; expected.Y=y;
    }
    internal static void Rotate(LevelEditor.Context live,Placed expected)
    {
        ValidateTarget(live,expected);
        if (expected.Solid) throw new InvalidOperationException("Make terrain decorative before rotating.");
        expected.Visual.transform.rotation=Quaternion.Euler(0f,90f,0f)*expected.Visual.transform.rotation;
        expected.Rotation=(expected.Rotation+90)%360;
    }
    internal static void Remove(LevelEditor.Context live,Placed expected)
    {
        ValidateTarget(live,expected);
        if (expected.Solid) throw new InvalidOperationException("Clear native terrain movement blocks before removal.");
        UObject.Destroy(expected.Visual);
        placed.Remove((expected.X,expected.Y));
    }
    internal static void ValidateSolid(LevelEditor.Context live,SolidEdit edit)
    {
        ValidateTarget(live,edit.Target);
        if (edit.MakeSolid==edit.Target.Solid || (edit.Remove && edit.MakeSolid) ||
            edit.Cells.Length==0 || edit.Cells.Length>289 || edit.Cells.Distinct().Count()!=edit.Cells.Length ||
            !edit.Cells.Contains((edit.Target.X,edit.Target.Y)) ||
            (!edit.MakeSolid && !edit.Cells.SequenceEqual(edit.Target.SolidCells)))
            throw new InvalidOperationException("Terrain movement edit changed.");
        foreach(var cell in edit.Cells)
            WallEditor.ValidateTerrainCell(live,cell.X,cell.Y,!edit.MakeSolid);
    }
    internal static string ApplySolid(LevelEditor.Context live,LevelEditor.Context simulation,SolidEdit edit)
    {
        ValidateSolid(live,edit);
        foreach(var cell in edit.Cells)
            WallEditor.ValidateTerrainCell(simulation,cell.X,cell.Y,!edit.MakeSolid);
        var writes=new List<(LevelEditor.Context Board,int X,int Y)>();
        try
        {
            foreach(var board in live.TileSet.Pointer==simulation.TileSet.Pointer ? new[]{simulation} : new[]{simulation,live})
                foreach(var cell in edit.Cells)
                {
                    writes.Add((board,cell.X,cell.Y));
                    WallEditor.WriteTerrainCell(board,cell.X,cell.Y,edit.MakeSolid);
                }
            if (edit.Remove)
            {
                UObject.Destroy(edit.Target.Visual);
                placed.Remove((edit.Target.X,edit.Target.Y));
            }
            edit.Target.SolidCells=edit.MakeSolid ? edit.Cells : Array.Empty<(int,int)>();
            return edit.Remove ? "Terrain removed and movement restored." : edit.MakeSolid ?
                "Terrain solid: "+edit.Cells.Length+" blocked tiles. Check movement." : "Terrain decorative; movement restored.";
        }
        catch
        {
            Exception rollback=null;
            foreach(var write in Enumerable.Reverse(writes))
                try { WallEditor.WriteTerrainCell(write.Board,write.X,write.Y,!edit.MakeSolid); }
                catch(Exception ex) { rollback=ex; }
            if (rollback!=null) throw new InvalidOperationException("Terrain rollback failed; exit disposable save.",rollback);
            throw;
        }
    }

    internal static void Tick()
    {
        if (session==null) return;
        if (SceneManager.GetActiveScene().handle==session.Scene &&
            (Time.frameCount%30!=0 || !HouseRules.TryGetLevelEditorContext(out var current,out _) || session.SameSession(current))) return;
        foreach (var item in placed.Values) if (item.Visual!=null) UObject.Destroy(item.Visual);
        placed.Clear(); session=null;
    }
}
