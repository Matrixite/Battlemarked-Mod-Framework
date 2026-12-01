using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace Battlemarked.ModFramework;

// Original procedural masonry: explicit mesh and UV atlas, no dependency on
// Unity's built-in cube mesh/default material. The installed game supplies
// a tested-in-scene material variant; all generated geometry is original.
internal static class WallVisual
{
    private static Mesh mesh;
    private static Texture2D texture;
    private static Material material;

    private sealed class Geometry
    {
        internal readonly List<Vector3> Vertices = new();
        internal readonly List<Vector2> UV = new();
        internal readonly List<int> Triangles = new();

        private void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, bool mortar)
        {
            int first = Vertices.Count;
            Vertices.AddRange(new[] { a, b, c, d });
            // Leave gutters between the stone and mortar regions.
            float u0 = mortar ? 0.90f : 0.012f, u1 = mortar ? 0.98f : 0.86f;
            UV.AddRange(new[] { new Vector2(u0, 0.012f), new Vector2(u0, 0.988f),
                new Vector2(u1, 0.988f), new Vector2(u1, 0.012f) });
            Triangles.AddRange(new[] { first, first+1, first+2, first, first+2, first+3 });
        }
        internal void AppendBox(float x0, float y0, float z0, float x1, float y1, float z1, bool mortar = false)
        {
            var a = new Vector3(x0,y0,z0); var b = new Vector3(x1,y0,z0);
            var c = new Vector3(x1,y1,z0); var d = new Vector3(x0,y1,z0);
            var e = new Vector3(x0,y0,z1); var f = new Vector3(x1,y0,z1);
            var g = new Vector3(x1,y1,z1); var h = new Vector3(x0,y1,z1);
            Face(a,d,c,b,mortar); Face(f,g,h,e,mortar);
            Face(e,h,d,a,mortar); Face(b,c,g,f,mortar);
            Face(a,b,f,e,mortar); Face(h,g,c,d,mortar);
        }
    }

    private static void BuildMesh()
    {
        var geo = new Geometry();
        // The wall is one tile wide; mortar is recessed behind three staggered
        // courses of individually modelled stones and a coping course.
        geo.AppendBox(-0.495f,0f,-0.055f,0.495f,0.655f,0.055f,true);
        for (int row=0; row<3; row++)
        {
            float y0=0.01f+row*0.215f, y1=y0+0.201f;
            int count=row==1 ? 4 : 3;
            for (int col=0; col<count; col++)
            {
                float x0=-0.5f+(float)col/count+0.006f;
                float x1=-0.5f+(float)(col+1)/count-0.006f;
                float depth=0.079f+0.006f*((col+row)%3);
                geo.AppendBox(x0,y0,-depth,x1,y1,depth);
            }
        }
        for (int col=0; col<3; col++)
            geo.AppendBox(-0.5f+col/3f+0.004f,0.655f,-0.105f,-0.5f+(col+1)/3f-0.004f,0.735f,0.105f);
        mesh = new Mesh();
        mesh.name = "BMF masonry wall mesh";
        mesh.vertices = NativeArray(geo.Vertices);
        mesh.uv = NativeArray(geo.UV);
        mesh.uv2 = NativeArray(geo.UV);
        // Some native scenery shaders multiply the texture by vertex colours.
        var colours = new Il2CppStructArray<Color>(geo.Vertices.Count);
        for (int i=0; i<geo.Vertices.Count; i++) colours[i]=Color.white;
        mesh.colors=colours;
        mesh.triangles = NativeArray(geo.Triangles);
        mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        if (mesh.vertexCount != geo.Vertices.Count)
            throw new InvalidOperationException("Generated wall mesh did not upload.");
    }

    private static Il2CppStructArray<T> NativeArray<T>(List<T> values) where T : unmanaged
    {
        var result = new Il2CppStructArray<T>(values.Count);
        for (int i=0; i<values.Count; i++) result[i]=values[i];
        return result;
    }

    // A small deterministic hand-cut stone/mortar texture atlas. All assets
    // are generated on the game thread and shared by this session's walls.
    private static void BuildTexture()
    {
        const int size=128;
        texture=new Texture2D(size,size,TextureFormat.RGBA32,false);
        texture.name="BMF stone and mortar texture";
        var pixels=new Il2CppStructArray<Color>(size*size);
        for (int y=0; y<size; y++)
            for (int x=0; x<size; x++)
            {
                uint hash=unchecked((uint)(x*73856093) ^ (uint)(y*19349663));
                hash=unchecked((hash ^ (hash>>13))*1274126177u);
                float grain=(hash&255)/255f-0.5f;
                float broad=(float)(Math.Sin(x*0.13+y*0.05)+Math.Cos(y*0.16-x*0.08))*0.035f;
                bool mortar=x>=112;
                int edge=Math.Min(Math.Min(x,111-x),Math.Min(y,127-y));
                float bevel=mortar ? 0f : edge<4 ? -0.095f : edge<7 ? 0.035f : 0f;
                float shade=(mortar ? 0.24f : 0.54f)+grain*(mortar?0.07f:0.14f)+broad+bevel;
                pixels[y*size+x]=new Color(shade*1.03f,shade,shade*0.91f,1f);
            }
        texture.SetPixels(pixels,0);
        texture.Apply(false,false);
    }

    private static readonly string[] BaseMaps = { "_BaseMap", "_MainTex", "_BaseColorMap", "_UnlitColorMap" };
    private static bool HasBaseMap(Material candidate) => BaseMaps.Any(property=>candidate.HasProperty(property));

    private static bool SetStoneTexture(Material candidate)
    {
        if (!HasBaseMap(candidate)) return false;
        foreach (string property in BaseMaps)
            if (candidate.HasProperty(property))
            {
                candidate.SetTexture(property,texture);
                candidate.SetTextureScale(property,Vector2.one);
                candidate.SetTextureOffset(property,Vector2.zero);
            }
        foreach (string property in new[] { "_BaseColor", "_Color", "_UnlitColor" })
            if (candidate.HasProperty(property)) candidate.SetColor(property,Color.white);
        if (candidate.HasProperty("_Metallic")) candidate.SetFloat("_Metallic",0f);
        if (candidate.HasProperty("_Smoothness")) candidate.SetFloat("_Smoothness",0.12f);
        return true;
    }

    // A name-based shader lookup can return a shader whose required variant was stripped
    // in the player build, leading to pink geometry even when isSupported
    // succeeds. Prefer a material already used by visible opaque scenery.
    // Copy its exact shader/keywords/passes, not just its shader name.
    private static List<(Material Source, string ObjectName, float Score)> FindSceneryMaterials(
        Camera camera, int scene, Vector3 position, float spacing)
    {
        var results=new List<(Material Source,string ObjectName,float Score)>();
        int mask=camera.cullingMask;
        var renderers=Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(MeshRenderer)));
        var cast=LevelEditor.FindCast(typeof(MeshRenderer));
        int inspected=0;
        if (renderers==null) return results;
        foreach (var obj in renderers)
        {
            if (++inspected>4096) break;
            try
            {
                if (obj==null || cast.Invoke(obj,null) is not MeshRenderer r || r==null || !r.enabled) continue;
                var go=r.gameObject;
                if (go==null || !go.activeInHierarchy || !go.scene.IsValid() || !go.scene.isLoaded ||
                    (mask & (1<<go.layer))==0 || go.name.StartsWith("BMF editor wall",StringComparison.Ordinal)) continue;
                var materials=r.sharedMaterials;
                if (materials==null) continue;
                float distance=(r.bounds.center-position).sqrMagnitude / (spacing*spacing);
                if (!float.IsFinite(distance)) continue;
                int slots=0;
                foreach (var source in materials)
                {
                    if (++slots>16) break;
                    if (source==null || source.shader==null || !source.shader.isSupported ||
                        source.shader.name.Contains("InternalErrorShader",StringComparison.OrdinalIgnoreCase) ||
                        source.shader.name.StartsWith("Hidden/",StringComparison.OrdinalIgnoreCase) ||
                        source.renderQueue>2500 || source.passCount<1) continue;
                    string name=(go.name+" "+source.name).ToLowerInvariant();
                    bool rock=name.Contains("stone") || name.Contains("rock") || name.Contains("wall") || name.Contains("cliff");
                    bool terrain=name.Contains("floor") || name.Contains("ground") || name.Contains("terrain") ||
                        name.Contains("tile") || name.Contains("board") || name.Contains("dungeon") || name.Contains("environment");
                    // A nearby rendered mesh with a conventional texture map
                    // is a last resort when scenery names are generic.
                    if (!rock && !terrain && (!r.isVisible || distance>49f || !HasBaseMap(source))) continue;
                    float score=(rock?2000f:terrain?1000f:0f)+(go.scene.handle==scene?100f:0f)+(r.isVisible?100f:0f)+
                        (HasBaseMap(source)?100f:0f)-Math.Min(distance,900f);
                    results.Add((source,go.name,score));
                }
            }
            catch (Exception ex)
            { Plugin.Instance?.Log.LogDebug("BMF scenery material skipped: "+ex.GetBaseException().Message); }
        }
        // The same material may be shared by many meshes; best instance first.
        return results.OrderByDescending(item=>item.Score).GroupBy(item=>item.Source.Pointer)
            .Select(group=>group.First()).ToList();
    }

    private static void BuildMaterial(Camera camera,int scene,Vector3 position,float spacing)
    {
        foreach (var entry in FindSceneryMaterials(camera,scene,position,spacing))
        {
            var source=entry.Source;
            Material candidate=null;
            try
            {
                // Preserve the exact native variant and render state. If the
                // game uses a custom texture input, retain the source's native
                // surface rather than assigning an incompatible shader.
                candidate=new Material(source);
                bool generated=SetStoneTexture(candidate);
                if (candidate.shader==null || candidate.shader.Pointer!=source.shader.Pointer || candidate.passCount<1)
                    throw new InvalidOperationException("Scenery material clone did not retain its shader.");
                candidate.name="BMF masonry material";
                material=candidate;
                Plugin.Instance?.Log.LogInfo("BMF wall material source: "+entry.ObjectName+" / "+source.name+
                    " / "+source.shader.name+"; "+(generated?"generated stone texture":"retained native surface"));
                return;
            }
            catch (Exception ex)
            {
                if (candidate!=null) UObject.Destroy(candidate);
                Plugin.Instance?.Log.LogWarning("BMF scenery material clone rejected: "+ex.GetBaseException().Message);
            }
        }
        throw new InvalidOperationException("No compatible live scenery material found; wall not placed.");
    }

    private static void EnsureAssets(Camera camera,int scene,Vector3 position,float spacing)
    {
        if (mesh!=null && texture!=null && material!=null) return;
        Release();
        try { BuildMesh(); BuildTexture(); BuildMaterial(camera,scene,position,spacing); }
        catch { Release(); throw; }
    }

    // Non-generic AddComponent and the checked interop cast are intentional.
    private static T Add<T>(GameObject root) where T : Component
    {
        var component=root.AddComponent(Il2CppType.From(typeof(T)));
        var typed=component==null ? null : LevelEditor.FindCast(typeof(T)).Invoke(component,null) as T;
        if (typed==null || typed.Pointer!=component.Pointer)
            throw new InvalidOperationException("Wall component unavailable: "+typeof(T).Name);
        return typed;
    }

    // No physics collider is created, so there is no reason to hide the
    // object on Ignore Raycast. Prefer Default only if the active camera
    // renders it; otherwise use a rendered mesh layer in the current scene.
    internal static int VisibleLayer(Camera camera, int scene)
    {
        int mask=camera.cullingMask;
        if ((mask & 1)!=0) return 0;
        var renderers=Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(MeshRenderer)));
        var cast=LevelEditor.FindCast(typeof(MeshRenderer));
        int inspected=0;
        if (renderers!=null)
        foreach (var obj in renderers)
        {
            if (++inspected>4096) break;
            if (obj==null || cast.Invoke(obj,null) is not MeshRenderer r || r==null || !r.enabled) continue;
            var go=r.gameObject;
            if (go==null || !go.activeInHierarchy || go.scene.handle!=scene) continue;
            string name=go.name.ToLowerInvariant();
            if (!name.Contains("floor") && !name.Contains("wall") && !name.Contains("tile") && !name.Contains("board")) continue;
            if ((mask & (1<<go.layer))!=0) return go.layer;
        }
        throw new InvalidOperationException("No camera-visible board geometry layer found; wall not placed.");
    }

    internal static GameObject Create(string name, Vector3 position, Quaternion rotation, float spacing, int layer, Camera camera, int scene)
    {
        EnsureAssets(camera,scene,position,spacing);
        var root=new GameObject(name);
        try
        {
            root.SetActive(false);
            root.layer=layer; // No collider is created at all.
            root.transform.position=position;
            root.transform.rotation=rotation;
            root.transform.localScale=new Vector3(spacing,spacing,spacing);
            var filter=Add<MeshFilter>(root);
            var renderer=Add<MeshRenderer>(root);
            filter.sharedMesh=mesh;
            renderer.sharedMaterial=material;
            renderer.enabled=true;
            if (filter.sharedMesh==null || filter.sharedMesh.Pointer!=mesh.Pointer ||
                renderer.sharedMaterial==null || renderer.sharedMaterial.Pointer!=material.Pointer)
                throw new InvalidOperationException("Wall mesh/material assignment failed.");
            Plugin.Instance?.Log.LogInfo("BMF wall visual: "+mesh.vertexCount+" vertices, "+
                texture.width+"x"+texture.height+" generated atlas, shader "+material.shader.name+", layer "+layer);
            return root;
        }
        catch { UObject.Destroy(root); throw; }
    }

    internal static void Release()
    {
        if (material!=null) UObject.Destroy(material);
        if (texture!=null) UObject.Destroy(texture);
        if (mesh!=null) UObject.Destroy(mesh);
        material=null; texture=null; mesh=null;
    }
}
