using BMF.LevelEditor;
using System.IO;

static void Check(bool ok,string label){if(!ok)throw new Exception(label);}
static void Reject(Action action,string label){try{action();}catch(InvalidDataException){return;}catch(InvalidOperationException){return;}throw new Exception("Expected rejection: "+label);}
var p=Plans.Blank(6,5,"Test layout");
Check(p.Cells.Count==30,"Blank map");
Plans.Paint(p,1,1,"void",0);Check(Plans.At(p,1,1)==null,"Void paint");
Plans.Paint(p,1,1,"floor",2);Reject(()=>Plans.ToggleWall(p,1,1,2,1),"Unequal height");
Plans.Paint(p,1,1,"height",0);Plans.ToggleWall(p,1,1,2,1);Check(p.Walls.Count==1,"Wall");
Plans.ToggleWall(p,2,1,1,1);Check(p.Walls.Count==0,"Reverse edge removal");
var asset=new CatalogueItem{Category="terrain",Name="Generic terrain test",Key="test"};
p.Catalogue.Add(asset);Plans.Put(p,asset,2,2,90,4,true);var o=Plans.ObjectAt(p,2,2);
Check(o.Solid&&o.Rotation==90&&o.Size==4,"Placement properties");
Reject(()=>Plans.Put(p,asset,2,2,0,1,false),"Overlap");
Plans.Move(p,o.Id,3,2);Check(Plans.ObjectAt(p,3,2)==o,"Move");
Plans.At(p,5,4).Kind="occupied";Reject(()=>Plans.Paint(p,5,4,"void",0),"Protected native occupancy");
Reject(()=>Plans.Move(p,o.Id,5,4),"Occupied destination");
Reject(()=>Plans.Paint(p,3,2,"blocked",0),"Blocked object");
var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");
try{
    Plans.Save(p,path);var q=Plans.Open(path);Check(q.Map.Width==6&&q.Objects.Single().Id==o.Id&&q.Catalogue.Single().Key=="test","JSON round-trip");
    File.WriteAllText(path,"{}");Reject(()=>Plans.Open(path),"Missing schema");
    File.WriteAllText(path,"{\"format\":\"bmf-level-plan\",\"schema\":1,\"name\":\"Native board\",\"source\":\"live-board\",\"map\":{\"x\":-2,\"y\":-3,\"width\":2,\"height\":2},\"cells\":[{\"x\":-2,\"y\":-3,\"kind\":\"floor\",\"height\":0,\"detail\":\"native\"}],\"walls\":[],\"objects\":[],\"catalogue\":[]}");
    var native=Plans.Open(path);Check(Plans.Inside(native,-2,-3)&&Plans.At(native,-2,-3).Detail=="native","Native export with negative coordinates");
    native.Cells.Add(native.Cells[0]);Reject(()=>Plans.Validate(native),"Duplicate tiles");
}finally{File.Delete(path);}
Console.WriteLine("Native editor plan tests passed.");
