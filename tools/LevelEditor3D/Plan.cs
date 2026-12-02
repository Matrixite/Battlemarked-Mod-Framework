using System.IO;
using System.Text.Json;

namespace BMF.LevelEditor;

public sealed class Bounds
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }=16;
    public int Height { get; set; }=16;
}
public sealed class Cell
{
    public int X { get; set; }
    public int Y { get; set; }
    public string Kind { get; set; }="floor";
    public double Height { get; set; }
    public string Detail { get; set; }="";
}
public sealed class Wall
{
    public int X { get; set; }
    public int Y { get; set; }
    public int ToX { get; set; }
    public int ToY { get; set; }
}
public sealed class CatalogueItem
{
    public string Category { get; set; }
    public string Key { get; set; }
    public string Name { get; set; }
    public override string ToString()=>Name;
}
public sealed class PlacedObject
{
    public string Id { get; set; }
    public string Category { get; set; }
    public string Key { get; set; }
    public string Name { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Rotation { get; set; }
    public int Size { get; set; }=1;
    public bool Solid { get; set; }
}
public sealed class Plan
{
    public string Format { get; set; }="bmf-level-plan";
    public int Schema { get; set; }=1;
    public string Name { get; set; }="Untitled dungeon";
    public string Source { get; set; }="blank";
    public Bounds Map { get; set; }=new();
    public List<Cell> Cells { get; set; }=new();
    public List<Wall> Walls { get; set; }=new();
    public List<PlacedObject> Objects { get; set; }=new();
    public List<CatalogueItem> Catalogue { get; set; }=new();
}
public static class Plans
{
    public const int MaxDimension=128, MaxBytes=16*1024*1024;
    public static readonly string[] Categories={"terrain","enemy","prop","trap","interactable","marker"};
    static readonly string[] Kinds={"floor","blocked","occupied"};
    static readonly JsonSerializerOptions Json=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true};
    static bool Text(string s,int max,bool nonempty=false)=>s!=null && s.Length<=max && (!nonempty||s.Length>0);
    static bool Height(double h)=>double.IsFinite(h)&&Math.Abs(h)<=10000;
    public static Plan Blank(int width,int height,string name,List<CatalogueItem> catalogue=null)
    {
        if(width<1||width>MaxDimension||height<1||height>MaxDimension)throw new InvalidDataException("Map dimensions must be 1–128.");
        var p=new Plan{Map=new Bounds{Width=width,Height=height},Name=name,Catalogue=catalogue==null?new():catalogue.Select(i=>new CatalogueItem{Category=i.Category,Key=i.Key,Name=i.Name}).ToList()};
        for(int y=0;y<height;y++)for(int x=0;x<width;x++)p.Cells.Add(new Cell{X=x,Y=y});
        Validate(p);return p;
    }
    public static bool Inside(Plan p,int x,int y)=>x>=p.Map.X&&y>=p.Map.Y&&(long)x<p.Map.X+(long)p.Map.Width&&(long)y<p.Map.Y+(long)p.Map.Height;
    public static Cell At(Plan p,int x,int y)=>p.Cells.Find(c=>c.X==x&&c.Y==y);
    public static PlacedObject ObjectAt(Plan p,int x,int y)=>p.Objects.Find(o=>o.X==x&&o.Y==y);
    static (int,int,int,int) Edge(int x,int y,int a,int b)=>x<a||(x==a&&y<b)?(x,y,a,b):(a,b,x,y);
    static (int,int,int,int) Edge(Wall w)=>Edge(w.X,w.Y,w.ToX,w.ToY);
    public static string[] Validate(Plan p)
    {
        if(p==null||p.Format!="bmf-level-plan"||p.Schema!=1||!Text(p.Name,100,true)||!Text(p.Source,100,true)||p.Map==null||
            Math.Abs((long)p.Map.X)>1000000000||Math.Abs((long)p.Map.Y)>1000000000||p.Map.Width<1||p.Map.Width>128||p.Map.Height<1||p.Map.Height>128)
            throw new InvalidDataException("Invalid BMF schema or map dimensions.");
        if(p.Cells==null||p.Walls==null||p.Objects==null||p.Catalogue==null||p.Cells.Count>16384||p.Walls.Count>32768||p.Objects.Count>16384||p.Catalogue.Count>4096)
            throw new InvalidDataException("Invalid plan collection sizes.");
        var cells=new Dictionary<(int,int),Cell>();
        foreach(var c in p.Cells)
            if(c==null||!Inside(p,c.X,c.Y)||!Kinds.Contains(c.Kind)||!Height(c.Height)||!Text(c.Detail,2000)||!cells.TryAdd((c.X,c.Y),c))
                throw new InvalidDataException("Invalid or duplicate tile.");
        var warnings=new List<string>();var edges=new HashSet<(int,int,int,int)>();
        foreach(var w in p.Walls)
        {
            if(w==null||!cells.TryGetValue((w.X,w.Y),out var a)||!cells.TryGetValue((w.ToX,w.ToY),out var b)||
                Math.Abs((long)w.X-w.ToX)+Math.Abs((long)w.Y-w.ToY)!=1||!edges.Add(Edge(w)))throw new InvalidDataException("Invalid or duplicate wall.");
            if(Math.Abs(a.Height-b.Height)>.001)warnings.Add($"Wall at {w.X},{w.Y} spans different heights.");
        }
        var catalog=new HashSet<(string,string)>();
        foreach(var i in p.Catalogue)
            if(i==null||!Categories.Contains(i.Category)||!Text(i.Key,1000,true)||!Text(i.Name,500,true)||!catalog.Add((i.Category,i.Key)))
                throw new InvalidDataException("Invalid or duplicate catalogue entry.");
        var ids=new HashSet<string>();var anchors=new HashSet<(int,int)>();
        foreach(var o in p.Objects)
        {
            if(o==null||!cells.TryGetValue((o.X,o.Y),out var c)||c.Kind!="floor"||!anchors.Add((o.X,o.Y))||
                !Text(o.Id,100,true)||!ids.Add(o.Id)||!Categories.Contains(o.Category)||!Text(o.Key,1000,true)||!Text(o.Name,500,true)||
                !new[]{0,90,180,270}.Contains(o.Rotation)||!new[]{1,2,4,8}.Contains(o.Size)||(o.Solid&&o.Category!="terrain"))
                throw new InvalidDataException("Invalid object placement.");
            if(o.Category=="marker"||!catalog.Contains((o.Category,o.Key)))warnings.Add("Planning placeholder or unavailable asset: "+o.Name);
        }
        return warnings.ToArray();
    }
    public static Plan Clone(Plan p)=>JsonSerializer.Deserialize<Plan>(JsonSerializer.SerializeToUtf8Bytes(p,Json),Json);
    public static Plan Open(string path)
    {
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length>MaxBytes)throw new InvalidDataException("Plan exceeds 16 MB.");
        using var document=JsonDocument.Parse(file);
        var root=document.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("format",out var format)||format.ValueKind!=JsonValueKind.String||
            format.GetString()!="bmf-level-plan"||!root.TryGetProperty("schema",out var schema)||!schema.TryGetInt32(out int version)||version!=1)
            throw new InvalidDataException("Not a BMF level plan (schema 1).");
        foreach(string field in new[]{"name","source","map","cells","walls","objects","catalogue"})
            if(!root.TryGetProperty(field,out _))throw new InvalidDataException("Missing plan field: "+field);
        var p=root.Deserialize<Plan>(Json);Validate(p);return p;
    }
    public static void Save(Plan p,string path)
    {
        Validate(p);var bytes=JsonSerializer.SerializeToUtf8Bytes(p,Json);
        if(bytes.Length>MaxBytes)throw new InvalidDataException("Plan exceeds 16 MB.");
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))f.Write(bytes);File.Move(temp,path,true); }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
    public static void Paint(Plan p,int x,int y,string tool,double height)
    {
        if(!Inside(p,x,y)||!double.IsFinite(height)||Math.Abs(height)>10000)throw new InvalidOperationException("Invalid tile or elevation.");
        var c=At(p,x,y);if(c?.Kind=="occupied")throw new InvalidOperationException("Occupied snapshot tiles are protected.");
        if(tool=="height"){if(c==null)throw new InvalidOperationException("Create a tile first.");c.Height=height;return;}
        if(tool!="floor"&&tool!="blocked"&&tool!="void")throw new InvalidOperationException("Invalid paint tool.");
        if(tool!="floor"&&ObjectAt(p,x,y)!=null)throw new InvalidOperationException("Remove the object first.");
        if(tool=="void"){if(c!=null)p.Cells.Remove(c);p.Walls.RemoveAll(w=>(w.X==x&&w.Y==y)||(w.ToX==x&&w.ToY==y));return;}
        if(c==null)p.Cells.Add(new Cell{X=x,Y=y,Kind=tool,Height=height});else c.Kind=tool;
    }
    public static void ToggleWall(Plan p,int x,int y,int a,int b)
    {
        var first=At(p,x,y);var second=At(p,a,b);
        if(first==null||second==null||Math.Abs((long)x-a)+Math.Abs((long)y-b)!=1)throw new InvalidOperationException("Choose two adjacent existing tiles.");
        var old=p.Walls.Find(w=>Edge(w)==Edge(x,y,a,b));
        if(old!=null){p.Walls.Remove(old);return;}
        if(first.Kind!="floor"||second.Kind!="floor"||Math.Abs(first.Height-second.Height)>.001)throw new InvalidOperationException("Walls need two free tiles at the same height.");
        p.Walls.Add(new Wall{X=x,Y=y,ToX=a,ToY=b});
    }
    public static void Put(Plan p,CatalogueItem item,int x,int y,int rotation,int size,bool solid)
    {
        if(At(p,x,y)?.Kind!="floor"||ObjectAt(p,x,y)!=null)throw new InvalidOperationException("Choose an empty floor tile.");
        p.Objects.Add(new PlacedObject{Id=Guid.NewGuid().ToString("N"),Category=item.Category,Key=item.Key,Name=item.Name,X=x,Y=y,Rotation=rotation,Size=item.Category=="terrain"?size:1,Solid=solid&&item.Category=="terrain"});
    }
    public static void Move(Plan p,string id,int x,int y)
    {
        var o=p.Objects.Find(o=>o.Id==id)??throw new InvalidOperationException("Object no longer exists.");
        if(o.X==x&&o.Y==y)return;
        if(At(p,x,y)?.Kind!="floor"||ObjectAt(p,x,y)!=null)throw new InvalidOperationException("Choose an empty floor tile.");
        o.X=x;o.Y=y;
    }
}
