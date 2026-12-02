using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Bmf.UnityEditor
{
    // Field names deliberately match BMF schema 1, including exported board
    // files and plans made with the previous HTML or WPF editor.
    [Serializable] public sealed class MapBounds { public int x,y,width,height; }
    [Serializable] public sealed class Tile { public int x,y; public string kind; public float height; public string detail; }
    [Serializable] public sealed class Wall { public int x,y,toX,toY; }
    [Serializable] public sealed class AssetEntry { public string category,key,name; }
    [Serializable] public sealed class Placed { public string id,category,key,name; public int x,y,rotation,size; public bool solid; }
    [Serializable] public sealed class LevelPlan
    {
        public string format,name,source;
        public int schema;
        public MapBounds map;
        public List<Tile> cells;
        public List<Wall> walls;
        public List<Placed> objects;
        public List<AssetEntry> catalogue;
    }

    public static class PlanIO
    {
        public const int MaxSize=128, MaxBytes=16*1024*1024;
        public static readonly string[] Categories={"terrain","enemy","prop","trap","interactable","marker"};
        static readonly string[] Kinds={"floor","blocked","occupied"};
        static bool Text(string s,int max,bool nonempty=false)=>s!=null&&s.Length<=max&&(!nonempty||s.Length>0);
        static bool Height(float h)=>!float.IsInfinity(h)&&!float.IsNaN(h)&&Math.Abs(h)<=10000;
        public static LevelPlan Blank(int w,int h,string name,List<AssetEntry> catalogue=null)
        {
            if(w<1||h<1||w>MaxSize||h>MaxSize)throw new InvalidDataException("Map dimensions must be 1–128.");
            var p=new LevelPlan{format="bmf-level-plan",schema=1,name=name,source="blank",map=new MapBounds{width=w,height=h},
                cells=new List<Tile>(),walls=new List<Wall>(),objects=new List<Placed>(),catalogue=catalogue==null?new List<AssetEntry>():catalogue.Select(i=>new AssetEntry{category=i.category,key=i.key,name=i.name}).ToList()};
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)p.cells.Add(new Tile{x=x,y=y,kind="floor",detail="",height=0});
            Validate(p);return p;
        }
        public static bool Inside(LevelPlan p,int x,int y)=>x>=p.map.x&&y>=p.map.y&&(long)x<p.map.x+(long)p.map.width&&(long)y<p.map.y+(long)p.map.height;
        public static Tile At(LevelPlan p,int x,int y)=>p.cells.Find(c=>c.x==x&&c.y==y);
        public static Placed ObjectAt(LevelPlan p,int x,int y)=>p.objects.Find(o=>o.x==x&&o.y==y);
        static (int,int,int,int) Edge(int x,int y,int a,int b)=>x<a||(x==a&&y<b)?(x,y,a,b):(a,b,x,y);
        static (int,int,int,int) Edge(Wall w)=>Edge(w.x,w.y,w.toX,w.toY);
        public static List<string> Validate(LevelPlan p)
        {
            if(p==null||p.format!="bmf-level-plan"||p.schema!=1||!Text(p.name,100,true)||!Text(p.source,100,true)||p.map==null||
                Math.Abs((long)p.map.x)>1000000000||Math.Abs((long)p.map.y)>1000000000||p.map.width<1||p.map.width>128||p.map.height<1||p.map.height>128)
                throw new InvalidDataException("Invalid BMF schema or map dimensions.");
            if(p.cells==null||p.walls==null||p.objects==null||p.catalogue==null||p.cells.Count>16384||p.walls.Count>32768||p.objects.Count>16384||p.catalogue.Count>4096)
                throw new InvalidDataException("Invalid plan collection sizes.");
            var cells=new Dictionary<(int,int),Tile>();
            foreach(var c in p.cells)
            {
                if(c==null||!Inside(p,c.x,c.y)||!Kinds.Contains(c.kind)||!Height(c.height)||!Text(c.detail,2000)||cells.ContainsKey((c.x,c.y)))
                    throw new InvalidDataException("Invalid or duplicate tile.");
                cells.Add((c.x,c.y),c);
            }
            var warnings=new List<string>();var edges=new HashSet<(int,int,int,int)>();
            foreach(var w in p.walls)
            {
                if(w==null||!cells.TryGetValue((w.x,w.y),out var a)||!cells.TryGetValue((w.toX,w.toY),out var b)||
                    Math.Abs((long)w.x-w.toX)+Math.Abs((long)w.y-w.toY)!=1||!edges.Add(Edge(w)))throw new InvalidDataException("Invalid or duplicate wall.");
                if(Math.Abs(a.height-b.height)>.001)warnings.Add("Wall crosses heights at "+w.x+","+w.y);
            }
            var catalog=new HashSet<(string,string)>();
            foreach(var i in p.catalogue)
                if(i==null||!Categories.Contains(i.category)||!Text(i.key,1000,true)||!Text(i.name,500,true)||!catalog.Add((i.category,i.key)))throw new InvalidDataException("Invalid catalogue entry.");
            var ids=new HashSet<string>();var anchors=new HashSet<(int,int)>();
            foreach(var o in p.objects)
            {
                if(o==null||!cells.TryGetValue((o.x,o.y),out var c)||c.kind!="floor"||!anchors.Add((o.x,o.y))||
                   !Text(o.id,100,true)||!ids.Add(o.id)||!Categories.Contains(o.category)||!Text(o.key,1000,true)||!Text(o.name,500,true)||
                   !new[]{0,90,180,270}.Contains(o.rotation)||!new[]{1,2,4,8}.Contains(o.size)||(o.solid&&o.category!="terrain"))
                    throw new InvalidDataException("Invalid object placement.");
                if(o.category=="marker"||!catalog.Contains((o.category,o.key)))warnings.Add("Planning placeholder or unavailable asset: "+o.name);
            }
            return warnings;
        }
        public static LevelPlan Clone(LevelPlan p)=>JsonUtility.FromJson<LevelPlan>(JsonUtility.ToJson(p));
        public static LevelPlan Open(string path)
        {
            var file=new FileInfo(path);if(file.Length>MaxBytes)throw new InvalidDataException("Plan exceeds 16 MB.");
            var p=JsonUtility.FromJson<LevelPlan>(File.ReadAllText(path));Validate(p);return p;
        }
        public static void Save(LevelPlan p,string path)
        {
            Validate(p);var data=System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(p,true));
            if(data.Length>MaxBytes)throw new InvalidDataException("Plan exceeds 16 MB.");
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))stream.Write(data,0,data.Length);
                if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            }
            finally {if(File.Exists(temp))File.Delete(temp);}
        }
        public static void Paint(LevelPlan p,int x,int y,string tool,float height)
        {
            if(!Inside(p,x,y)||!Height(height))throw new InvalidOperationException("Invalid tile or height.");
            var c=At(p,x,y);if(c?.kind=="occupied")throw new InvalidOperationException("Occupied snapshot tiles are protected.");
            if(tool=="height"){if(c==null)throw new InvalidOperationException("Create a tile first.");c.height=height;return;}
            if(tool!="floor"&&tool!="blocked"&&tool!="void")throw new InvalidOperationException("Invalid paint tool.");
            if(tool!="floor"&&ObjectAt(p,x,y)!=null)throw new InvalidOperationException("Remove the object first.");
            if(tool=="void"){if(c!=null)p.cells.Remove(c);p.walls.RemoveAll(w=>(w.x==x&&w.y==y)||(w.toX==x&&w.toY==y));return;}
            if(c==null)p.cells.Add(new Tile{x=x,y=y,height=height,kind=tool,detail=""});else c.kind=tool;
        }
        public static void ToggleWall(LevelPlan p,int x,int y,int a,int b)
        {
            var first=At(p,x,y);var second=At(p,a,b);
            if(first==null||second==null||Math.Abs((long)x-a)+Math.Abs((long)y-b)!=1)throw new InvalidOperationException("Choose adjacent existing tiles.");
            var old=p.walls.Find(w=>Edge(w)==Edge(x,y,a,b));if(old!=null){p.walls.Remove(old);return;}
            if(first.kind!="floor"||second.kind!="floor"||Math.Abs(first.height-second.height)>.001)throw new InvalidOperationException("Wall needs two free tiles at the same height.");
            p.walls.Add(new Wall{x=x,y=y,toX=a,toY=b});
        }
        public static void Put(LevelPlan p,AssetEntry item,int x,int y,int rotation,int size,bool solid)
        {
            if(At(p,x,y)?.kind!="floor"||ObjectAt(p,x,y)!=null)throw new InvalidOperationException("Choose an empty floor tile.");
            p.objects.Add(new Placed{id=Guid.NewGuid().ToString("N"),category=item.category,key=item.key,name=item.name,x=x,y=y,rotation=rotation,size=item.category=="terrain"?size:1,solid=solid&&item.category=="terrain"});
        }
        public static void Move(LevelPlan p,string id,int x,int y)
        {
            var o=p.objects.Find(v=>v.id==id)??throw new InvalidOperationException("Object not found.");
            if(o.x==x&&o.y==y)return;
            if(At(p,x,y)?.kind!="floor"||ObjectAt(p,x,y)!=null)throw new InvalidOperationException("Choose an empty floor tile.");
            o.x=x;o.y=y;
        }
    }
}
