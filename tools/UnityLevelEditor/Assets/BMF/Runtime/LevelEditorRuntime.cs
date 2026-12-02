using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bmf.UnityEditor
{
    // An independent Unity application. It never reads game assemblies or
    // mutates running Battlemarked state; all changes are to a local plan.
    public sealed class LevelEditorRuntime : MonoBehaviour
    {
        const int PreviewLayer=30;
        readonly Dictionary<Color32,Material> materials=new Dictionary<Color32,Material>();
        readonly List<Mesh> meshes=new List<Mesh>(),selectionMeshes=new List<Mesh>();
        readonly Dictionary<Collider,Vector2Int> anchors=new Dictionary<Collider,Vector2Int>();
        readonly Stack<LevelPlan> undo=new Stack<LevelPlan>(),redo=new Stack<LevelPlan>();
        static readonly AssetEntry[] Markers={
            new AssetEntry{category="marker",key="start",name="Hero start marker"},new AssetEntry{category="marker",key="objective",name="Objective marker"},
            new AssetEntry{category="marker",key="exit",name="Exit marker"},new AssetEntry{category="marker",key="custom",name="Custom marker"}
        };
        Camera previewCamera;
        GameObject geometry,selection;
        LevelPlan plan;
        Vector2Int? picked,wallStart;
        AssetEntry asset;
        int categoryIndex,rotation,sizeIndex=1;
        string tool="select",filter="",elevation="0",width="16",height="16",filePath="",status="",moving;
        string validation="No check run yet.";
        bool solid,dirty,confirmOverwrite,confirmDiscard;
        Action afterDiscard,pendingUi;
        Vector2 catalogueScroll,inspectScroll,filesScroll;
        List<string> files=new List<string>();
        Vector3 target;
        float azimuth=35,tilt=55,distance=28;
        int drag=-1;
        Rect canvasRect;
        static readonly Color32 Floor=new Color32(82,128,115,255),Blocked=new Color32(70,78,94,255),Occupied=new Color32(139,93,72,255),
            VoidColor=new Color32(34,47,61,255),WallColor=new Color32(184,153,109,255),Highlight=new Color32(255,233,145,255);

        void Awake()
        {
            Application.targetFrameRate=60;
            plan=PlanIO.Blank(16,16,"Untitled dungeon");
            var cameraRoot=new GameObject("BMF Editor Camera");cameraRoot.transform.SetParent(transform,false);
            previewCamera=cameraRoot.AddComponent<Camera>();previewCamera.clearFlags=CameraClearFlags.SolidColor;
            previewCamera.backgroundColor=new Color(0.075f,.105f,.15f);previewCamera.cullingMask=1<<PreviewLayer;
            previewCamera.nearClipPlane=.05f;previewCamera.farClipPlane=60000;previewCamera.fieldOfView=48;
            var sun=new GameObject("BMF Key Light");sun.transform.SetParent(transform,false);
            sun.transform.rotation=Quaternion.Euler(48,-35,0);var light=sun.AddComponent<Light>();
            light.type=LightType.Directional;light.intensity=1.25f;light.color=new Color(1f,.94f,.83f);light.cullingMask=1<<PreviewLayer;
            var fill=new GameObject("BMF Fill Light");fill.transform.SetParent(transform,false);fill.transform.rotation=Quaternion.Euler(35,145,0);
            var back=fill.AddComponent<Light>();back.type=LightType.Directional;back.intensity=.55f;back.color=new Color(.66f,.83f,1f);back.cullingMask=1<<PreviewLayer;
            filePath=Path.Combine(DataDirectory(),"Untitled-dungeon.bmf-level.json");RefreshFiles();
            ResetView();Rebuild();Tell("Open an exported board or create a new layout.");
        }
        void OnDestroy()
        {
            foreach(var mesh in meshes.Concat(selectionMeshes))if(mesh!=null)Destroy(mesh);
            foreach(var material in materials.Values)if(material!=null)Destroy(material);
        }
        static string DataDirectory()
        {
            // BMF installs the project and standalone build next to board exports.
            try { var dir=new DirectoryInfo(Application.dataPath);for(int i=0;i<7&&dir!=null;i++,dir=dir.Parent)if(dir.Name=="BMF-LevelEditor")return dir.FullName; }
            catch(Exception){}
            return Application.persistentDataPath;
        }
        void Tell(string message){status=message;}
        void LayoutViewport()
        {
            float left=Mathf.Min(235,Screen.width*.25f),right=Mathf.Min(280,Screen.width*.29f);
            canvasRect=new Rect(left,50,Mathf.Max(1,Screen.width-left-right),Mathf.Max(1,Screen.height-98));
            if(previewCamera!=null)previewCamera.rect=new Rect(canvasRect.x/Screen.width,(Screen.height-canvasRect.yMax)/Screen.height,canvasRect.width/Screen.width,canvasRect.height/Screen.height);
        }
        void Update()
        {
            if(Screen.width>0&&Screen.height>0)LayoutViewport();
            var action=pendingUi;pendingUi=null;
            if(action!=null)action();
        }
        void QueueUi(Action action){pendingUi=action;}
        void ResetView()
        {
            float lo=plan.cells.Count==0?0:plan.cells.Min(c=>c.height),hi=plan.cells.Count==0?0:plan.cells.Max(c=>c.height);
            target=new Vector3(plan.map.width*.5f,(lo+hi)*.5f,plan.map.height*.5f);
            distance=Mathf.Max(7,Mathf.Max(Mathf.Max(plan.map.width,plan.map.height),hi-lo)*1.7f);
            azimuth=35;tilt=55;UpdateCamera();
        }
        void UpdateCamera()
        {
            if(previewCamera==null)return;
            float a=azimuth*Mathf.Deg2Rad,b=tilt*Mathf.Deg2Rad;
            Vector3 offset=new Vector3(Mathf.Sin(a)*Mathf.Cos(b),Mathf.Sin(b),Mathf.Cos(a)*Mathf.Cos(b))*distance;
            previewCamera.transform.position=target+offset;previewCamera.transform.rotation=Quaternion.LookRotation(-offset,Vector3.up);
        }
        void CameraInput(Event e)
        {
            if(confirmDiscard||confirmOverwrite)return;
            if(e.type==EventType.MouseUp&&drag>=0){drag=-1;e.Use();return;}
            if(e.type==EventType.MouseDrag&&drag>=0)
            {
                if(drag==1){azimuth-=e.delta.x*.45f;tilt=Mathf.Clamp(tilt+e.delta.y*.35f,8,89);}
                else
                {
                    float a=azimuth*Mathf.Deg2Rad,k=distance*.002f;
                    target+=new Vector3((-Mathf.Cos(a)*e.delta.x-Mathf.Sin(a)*e.delta.y)*k,0,(Mathf.Sin(a)*e.delta.x-Mathf.Cos(a)*e.delta.y)*k);
                }
                UpdateCamera();e.Use();return;
            }
            if(!canvasRect.Contains(e.mousePosition))return;
            if(e.type==EventType.ScrollWheel){distance=Mathf.Clamp(distance*Mathf.Pow(1.13f,e.delta.y),1,35000);UpdateCamera();e.Use();}
            else if(e.type==EventType.MouseDown&&e.button==0){Pick(e.mousePosition);e.Use();GUIUtility.ExitGUI();}
            else if(e.type==EventType.MouseDown&&(e.button==1||e.button==2)){drag=e.button;e.Use();}
        }
        void SetTool(string value)
        {
            tool=value;moving=null;wallStart=null;
            Tell(value=="wall"?"Click two adjacent tiles to toggle a wall.":value=="place"?"Choose an asset, then a free floor tile.":"Tool: "+value);
            UpdateSelection();
        }
        void Pick(Vector2 mouse)
        {
            var ray=previewCamera.ScreenPointToRay(new Vector3(mouse.x,Screen.height-mouse.y,0));
            if(!Physics.Raycast(ray,out var hit,previewCamera.farClipPlane,1<<PreviewLayer,QueryTriggerInteraction.Ignore))return;
            Vector2Int key;
            if(!anchors.TryGetValue(hit.collider,out key))key=new Vector2Int(plan.map.x+Mathf.FloorToInt(hit.point.x),plan.map.y+Mathf.FloorToInt(hit.point.z));
            if(!PlanIO.Inside(plan,key.x,key.y))return;
            if(moving!=null)
            {
                string id=moving;Edit(()=>{PlanIO.Move(plan,id,key.x,key.y);picked=key;moving=null;},"Object moved.");return;
            }
            picked=key;
            if(tool=="select"){UpdateSelection();return;}
            if(tool=="wall")
            {
                if(!wallStart.HasValue){wallStart=key;Tell("Choose an adjacent tile.");UpdateSelection();}
                else{var first=wallStart.Value;wallStart=null;Edit(()=>PlanIO.ToggleWall(plan,first.x,first.y,key.x,key.y),"Wall toggled.");}
                return;
            }
            if(tool=="place")
            {
                if(asset==null){Tell("Choose a catalogue item.");UpdateSelection();return;}
                Edit(()=>PlanIO.Put(plan,asset,key.x,key.y,rotation,new[]{1,2,4,8}[sizeIndex],solid),"Placed "+asset.name);return;
            }
            if(tool=="erase"){Edit(()=>{var o=Selected();if(o!=null)plan.objects.Remove(o);else PlanIO.Paint(plan,key.x,key.y,"void",0);},"Erased selection.");return;}
            if(!float.TryParse(elevation,NumberStyles.Float,CultureInfo.InvariantCulture,out float h)){Tell("Enter a numeric elevation.");return;}
            Edit(()=>PlanIO.Paint(plan,key.x,key.y,tool,h),"Tile updated.");
        }
        Placed Selected()=>picked.HasValue?PlanIO.ObjectAt(plan,picked.Value.x,picked.Value.y):null;
        void Edit(Action action,string message)
        {
            var previous=PlanIO.Clone(plan);
            try
            {
                action();PlanIO.Validate(plan);undo.Push(previous);
                if(undo.Count>25){var keep=undo.Take(25).Reverse().ToArray();undo.Clear();foreach(var p in keep)undo.Push(p);}
                redo.Clear();dirty=true;Tell(message);
            }
            catch(Exception ex){plan=previous;Tell(ex.Message);}
            Rebuild();
        }
        void Undo(){if(undo.Count==0)return;redo.Push(plan);plan=undo.Pop();dirty=true;moving=null;wallStart=null;Rebuild();Tell("Undone.");}
        void Redo(){if(redo.Count==0)return;undo.Push(plan);plan=redo.Pop();dirty=true;moving=null;wallStart=null;Rebuild();Tell("Redone.");}
        void Replace(LevelPlan next,bool changed)
        {
            plan=next;dirty=changed;undo.Clear();redo.Clear();picked=wallStart=null;moving=null;asset=null;
            width=plan.map.width.ToString();height=plan.map.height.ToString();validation="No check run yet.";
            ResetView();Rebuild();
        }
        void WithDiscardCheck(Action action)
        {
            if(!dirty){action();return;}confirmDiscard=true;afterDiscard=action;
        }
        void NewPlan()=>WithDiscardCheck(()=>{
            try
            {
                if(!int.TryParse(width,out int w)||!int.TryParse(height,out int h))throw new InvalidOperationException("Enter whole-number dimensions.");
                Replace(PlanIO.Blank(w,h,SanitizedName(),plan.catalogue),true);Tell("Created new layout; catalogue retained.");
            }
            catch(Exception ex){Tell(ex.Message);}
        });
        string SanitizedName()=>string.IsNullOrWhiteSpace(plan.name)?"Untitled dungeon":plan.name;
        void OpenPlan()=>WithDiscardCheck(()=>{
            try { Replace(PlanIO.Open(filePath),false);Tell("Opened "+Path.GetFileName(filePath)); }
            catch(Exception ex){Tell("Open rejected: "+ex.Message);}
        });
        void SavePlan(bool confirmed=false)
        {
            try
            {
                if(string.IsNullOrWhiteSpace(filePath))throw new InvalidOperationException("Choose a JSON save path.");
                if(!filePath.EndsWith(".json",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Use a .json file name.");
                if(File.Exists(filePath)&&!confirmed){confirmOverwrite=true;return;}
                plan.name=SanitizedName();PlanIO.Save(plan,filePath);dirty=false;RefreshFiles();Tell("Saved plan; game state unchanged.");
            }
            catch(Exception ex){Tell("Save rejected: "+ex.Message);}
        }
        void RefreshFiles()
        {
            try { string dir=DataDirectory();Directory.CreateDirectory(dir);files=Directory.GetFiles(dir,"*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(200).ToList(); }
            catch(Exception ex){files.Clear();Tell("File list unavailable: "+ex.Message);}
        }
        void Browse(bool save)
        {
#if UNITY_EDITOR
            string path=save?global::UnityEditor.EditorUtility.SaveFilePanel("Save BMF plan",DataDirectory(),SanitizedName()+".bmf-level.json","json"):
                global::UnityEditor.EditorUtility.OpenFilePanel("Open BMF plan",DataDirectory(),"json");
            if(!string.IsNullOrEmpty(path)){filePath=path;if(save)SavePlan(true);else OpenPlan();}
#else
            if(save)SavePlan();else OpenPlan();
#endif
        }
        void Check()
        {
            try{var warnings=PlanIO.Validate(plan);validation="0 structural errors · "+warnings.Count+" warnings\n"+string.Join("\n",warnings.Take(8));}
            catch(Exception ex){validation=ex.Message;}
        }
        void OnGUI()
        {
            if(plan==null||Screen.width<1||Screen.height<1)return;
            LayoutViewport();CameraInput(Event.current);
            if(Event.current.type==EventType.KeyDown&&Event.current.keyCode==KeyCode.Escape){if(confirmDiscard||confirmOverwrite){confirmDiscard=confirmOverwrite=false;afterDiscard=null;}else SetTool("select");Event.current.Use();}
            float left=canvasRect.x,right=Screen.width-canvasRect.xMax;
            GUI.Box(new Rect(0,0,Screen.width,50),GUIContent.none);
            GUILayout.BeginArea(new Rect(8,5,Screen.width-16,40));GUILayout.BeginHorizontal();
            GUILayout.Label("BMF  /  UNITY 3D LEVEL EDITOR",GUILayout.MinWidth(250));
            if(GUILayout.Button("New",GUILayout.Width(65)))QueueUi(NewPlan);
            if(GUILayout.Button("Open JSON",GUILayout.Width(90)))QueueUi(()=>Browse(false));
            if(GUILayout.Button("Save as",GUILayout.Width(75)))QueueUi(()=>Browse(true));
            GUI.enabled=undo.Count>0;if(GUILayout.Button("Undo",GUILayout.Width(60)))QueueUi(Undo);GUI.enabled=redo.Count>0;if(GUILayout.Button("Redo",GUILayout.Width(60)))QueueUi(Redo);GUI.enabled=true;
            if(GUILayout.Button("Fit",GUILayout.Width(50)))ResetView();
            if(GUILayout.Button("Top",GUILayout.Width(50))){azimuth=0;tilt=89;UpdateCamera();}
            GUILayout.FlexibleSpace();GUILayout.Label(plan.map.width+" × "+plan.map.height+" | "+plan.objects.Count+" objects");GUILayout.EndHorizontal();GUILayout.EndArea();

            GUI.Box(new Rect(0,50,left,Screen.height-98),GUIContent.none);
            GUILayout.BeginArea(new Rect(7,55,left-14,Screen.height-108));
            GUILayout.Label("01  MAP TOOLS");
            foreach(var pair in new[]{new[]{"select","floor"},new[]{"blocked","void"},new[]{"height","wall"},new[]{"place","erase"}})
            {
                GUILayout.BeginHorizontal();foreach(string t in pair)
                {var old=GUI.backgroundColor;if(tool==t)GUI.backgroundColor=new Color(.3f,.95f,.8f);if(GUILayout.Button(t.ToUpperInvariant()))SetTool(t);GUI.backgroundColor=old;}GUILayout.EndHorizontal();
            }
            GUILayout.Label("Tile elevation");elevation=GUILayout.TextField(elevation,16);
            GUILayout.Space(8);GUILayout.Label("02  ASSET CATALOGUE");
            int oldCategory=categoryIndex;categoryIndex=GUILayout.SelectionGrid(categoryIndex,PlanIO.Categories,2);
            if(oldCategory!=categoryIndex){asset=null;GUIUtility.ExitGUI();}
            string oldFilter=filter;filter=GUILayout.TextField(filter,100);if(oldFilter!=filter)GUIUtility.ExitGUI();
            catalogueScroll=GUILayout.BeginScrollView(catalogueScroll,GUILayout.MinHeight(90),GUILayout.MaxHeight(190));
            foreach(var item in plan.catalogue.Concat(Markers).Where(i=>i.category==PlanIO.Categories[categoryIndex]&&i.name.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0).OrderBy(i=>i.name))
            {
                var color=GUI.backgroundColor;if(asset==item)GUI.backgroundColor=Color.cyan;
                if(GUILayout.Button(item.name)){asset=item;SetTool("place");}GUI.backgroundColor=color;
            }
            GUILayout.EndScrollView();
            GUILayout.Label("Rotation: "+rotation+"°");if(GUILayout.Button("Rotate 90°"))rotation=(rotation+90)%360;
            GUILayout.Label("Terrain size");sizeIndex=GUILayout.SelectionGrid(sizeIndex,new[]{"1","2","4","8"},4);
            solid=GUILayout.Toggle(solid,"Solid terrain (planned)");
            GUILayout.Label("Original 3D stand-ins; open a board export for the game catalogue.");
            GUILayout.EndArea();

            GUI.Box(new Rect(canvasRect.xMax,50,right,Screen.height-98),GUIContent.none);
            GUILayout.BeginArea(new Rect(canvasRect.xMax+7,55,right-14,Screen.height-108));inspectScroll=GUILayout.BeginScrollView(inspectScroll);
            GUILayout.Label("03  MAP & FILES");
            string oldName=plan.name;plan.name=GUILayout.TextField(plan.name??"",100);if(oldName!=plan.name)dirty=true;
            GUILayout.BeginHorizontal();GUILayout.Label("Width",GUILayout.Width(48));width=GUILayout.TextField(width,4);GUILayout.Label("Height",GUILayout.Width(48));height=GUILayout.TextField(height,4);GUILayout.EndHorizontal();
            if(GUILayout.Button("Create blank grid"))QueueUi(NewPlan);
            GUILayout.Label("JSON file path");filePath=GUILayout.TextField(filePath,2048);
            GUILayout.BeginHorizontal();if(GUILayout.Button("Open path"))QueueUi(OpenPlan);if(GUILayout.Button("Save path"))QueueUi(()=>SavePlan());GUILayout.EndHorizontal();
            if(GUILayout.Button("Refresh board exports"))QueueUi(RefreshFiles);
            filesScroll=GUILayout.BeginScrollView(filesScroll,GUILayout.Height(88));
            foreach(string path in files)if(GUILayout.Button(Path.GetFileName(path)))filePath=path;
            GUILayout.EndScrollView();
            GUILayout.Space(8);GUILayout.Label("04  SELECTION");
            var obj=Selected();
            if(picked.HasValue)
            {
                var p=picked.Value;var tile=PlanIO.At(plan,p.x,p.y);
                GUILayout.Label("Tile "+p.x+", "+p.y+"\n"+(tile==null?"Void":tile.kind+" / height "+tile.height.ToString("0.##")+"\n"+tile.detail));
                if(obj!=null)GUILayout.Label(obj.name+"\n"+obj.category+" • "+obj.rotation+"° • size "+obj.size+(obj.solid?" • solid":""));
            }else GUILayout.Label("Select a tile or object.");
            GUI.enabled=obj!=null;
            if(GUILayout.Button("Move object")&&obj!=null){SetTool("select");moving=obj.id;Tell("Click an empty floor to move.");}
            if(GUILayout.Button("Rotate object")&&obj!=null)QueueUi(()=>Edit(()=>obj.rotation=(obj.rotation+90)%360,"Object rotated."));
            if(GUILayout.Button("Remove object")&&obj!=null)QueueUi(()=>Edit(()=>plan.objects.Remove(obj),"Object removed."));
            GUI.enabled=obj!=null&&obj.category=="terrain";
            if(GUILayout.Button("Toggle solid terrain")&&obj!=null)QueueUi(()=>Edit(()=>obj.solid=!obj.solid,"Terrain intent updated."));
            GUI.enabled=true;
            GUILayout.Space(8);GUILayout.Label("05  VALIDATION");if(GUILayout.Button("Check plan"))Check();GUILayout.Label(validation);
            GUILayout.Label("Planning only — no live game import or native meshes.");
            GUILayout.EndScrollView();GUILayout.EndArea();

            GUI.Box(new Rect(0,Screen.height-48,Screen.width,48),GUIContent.none);
            GUI.Label(new Rect(8,Screen.height-46,Screen.width-16,23),"LMB select / edit   •   RMB drag orbit   •   MMB drag pan   •   Scroll zoom");
            GUI.Label(new Rect(8,Screen.height-25,Screen.width-16,23),status);
            if(confirmDiscard||confirmOverwrite)
            {
                var modal=new Rect(Screen.width*.5f-190,Screen.height*.5f-60,380,120);GUI.ModalWindow(10,modal,_=>{
                    GUILayout.Label(confirmDiscard?"Discard unsaved changes?":"Replace the existing JSON file?");
                    GUILayout.BeginHorizontal();
                    if(GUILayout.Button("Yes"))
                    {
                        bool discard=confirmDiscard;var action=afterDiscard;confirmDiscard=confirmOverwrite=false;afterDiscard=null;
                        if(discard){if(action!=null)QueueUi(action);}else QueueUi(()=>SavePlan(true));
                    }
                    if(GUILayout.Button("Cancel")){confirmDiscard=confirmOverwrite=false;afterDiscard=null;}
                    GUILayout.EndHorizontal();
                },"Confirm");
            }
        }
        Material MaterialFor(Color32 color)
        {
            if(materials.TryGetValue(color,out var known))return known;
            var template=Resources.Load<Material>("BMF/PreviewMaterial");
            var shader=Shader.Find("Standard")??Shader.Find("Diffuse")??Shader.Find("Unlit/Color");
            Material m=template!=null?new Material(template):new Material(shader);
            m.color=color;materials[color]=m;return m;
        }
        static void Retire(GameObject go)
        {
            if(go==null)return;go.SetActive(false);Destroy(go);
        }
        void Rebuild()
        {
            Retire(geometry);ClearSelection();foreach(var mesh in meshes)if(mesh!=null)Destroy(mesh);meshes.Clear();anchors.Clear();
            geometry=new GameObject("BMF Level Geometry");geometry.transform.SetParent(transform,false);
            var batches=new Dictionary<Color32,MeshBatch>();
            MeshBatch Batch(Color32 c){if(!batches.TryGetValue(c,out var b)){b=new MeshBatch();batches.Add(c,b);}return b;}
            var indexed=plan.cells.ToDictionary(c=>(c.x,c.y));float low=plan.cells.Count==0?0:plan.cells.Min(c=>c.height)-.4f;
            for(int y=0;y<plan.map.height;y++)for(int x=0;x<plan.map.width;x++)
                if(!indexed.ContainsKey((plan.map.x+x,plan.map.y+y)))Batch(VoidColor).Box(new Vector3(x+.5f,low-.05f,y+.5f),new Vector3(.95f,.1f,.95f),Quaternion.identity);
            foreach(var tile in plan.cells)
            {
                float x=tile.x-plan.map.x+.5f,z=tile.y-plan.map.y+.5f;
                var c=tile.kind=="occupied"?Occupied:tile.kind=="blocked"?Blocked:Floor;
                Batch(c).Box(new Vector3(x,tile.height-.09f,z),new Vector3(.95f,.18f,.95f),Quaternion.identity);
                if(tile.kind=="blocked")Batch(Blocked).Box(new Vector3(x,tile.height+.06f,z),new Vector3(.78f,.12f,.78f),Quaternion.identity);
                if(tile.kind=="occupied")Batch(Occupied).Box(new Vector3(x,tile.height+.2f,z),new Vector3(.48f,.4f,.48f),Quaternion.identity);
            }
            foreach(var w in plan.walls)
            {
                var a=indexed[(w.x,w.y)];var b=indexed[(w.toX,w.toY)];
                var center=new Vector3(((w.x-plan.map.x)+(w.toX-plan.map.x))*.5f+.5f,Mathf.Min(a.height,b.height)+.4f,((w.y-plan.map.y)+(w.toY-plan.map.y))*.5f+.5f);
                Batch(WallColor).Box(center,w.x!=w.toX?new Vector3(.15f,.8f,.98f):new Vector3(.98f,.8f,.15f),Quaternion.identity);
            }
            foreach(var b in batches)AddMesh(geometry,b.Value,b.Key,true,null);
            foreach(var o in plan.objects)
            {
                var tile=indexed[(o.x,o.y)];var basePos=new Vector3(o.x-plan.map.x+.5f,tile.height,o.y-plan.map.y+.5f);
                var turn=Quaternion.Euler(0,o.rotation,0);var m=new MeshBatch();Color32 color;
                void Part(Vector3 offset,Vector3 scale)=>m.Box(basePos+turn*offset,scale,turn);
                switch(o.category)
                {
                    case "terrain":
                        color=o.solid?new Color32(106,143,111,255):new Color32(154,184,111,255);
                        float s=o.size*.72f;Part(new Vector3(0,.15f+o.size*.05f,0),new Vector3(s,.30f+o.size*.1f,s*.65f));
                        Part(new Vector3(0,.34f+o.size*.18f,0),new Vector3(s*.58f,.25f+o.size*.22f,s*.44f));break;
                    case "enemy":
                        color=new Color32(216,110,93,255);Part(new Vector3(0,.28f,0),new Vector3(.38f,.56f,.34f));Part(new Vector3(0,.68f,0),Vector3.one*.25f);break;
                    case "trap":color=new Color32(184,120,205,255);Part(new Vector3(0,.06f,0),new Vector3(.74f,.12f,.74f));break;
                    case "prop":color=new Color32(99,153,207,255);Part(new Vector3(0,.25f,0),new Vector3(.55f,.5f,.48f));break;
                    case "interactable":color=new Color32(228,179,86,255);Part(new Vector3(0,.25f,0),new Vector3(.6f,.5f,.45f));break;
                    default:color=new Color32(218,229,242,255);Part(new Vector3(0,.35f,0),new Vector3(.26f,.7f,.26f));break;
                }
                Part(new Vector3(0,.09f,.27f),new Vector3(.15f,.18f,.27f));
                AddMesh(geometry,m,color,true,new Vector2Int(o.x,o.y));
            }
            Physics.SyncTransforms();UpdateSelection();
        }
        void ClearSelection()
        {
            Retire(selection);selection=null;
            foreach(var mesh in selectionMeshes)if(mesh!=null)Destroy(mesh);selectionMeshes.Clear();
        }
        void UpdateSelection()
        {
            ClearSelection();
            if(!picked.HasValue&&!wallStart.HasValue)return;
            selection=new GameObject("BMF Selection");selection.transform.SetParent(transform,false);
            // Four thin bars form a visible selection outline without a collider.
            foreach(var p in new[]{picked,wallStart})
            {
                if(!p.HasValue||!PlanIO.Inside(plan,p.Value.x,p.Value.y))continue;
                var t=PlanIO.At(plan,p.Value.x,p.Value.y);
                float y=(t?.height??(plan.cells.Count==0?0:plan.cells.Min(c=>c.height)-.4f))+.035f,x=p.Value.x-plan.map.x+.5f,z=p.Value.y-plan.map.y+.5f;
                var m=new MeshBatch();m.Box(new Vector3(x-.44f,y,z),new Vector3(.045f,.045f,.92f),Quaternion.identity);m.Box(new Vector3(x+.44f,y,z),new Vector3(.045f,.045f,.92f),Quaternion.identity);
                m.Box(new Vector3(x,y,z-.44f),new Vector3(.92f,.045f,.045f),Quaternion.identity);m.Box(new Vector3(x,y,z+.44f),new Vector3(.92f,.045f,.045f),Quaternion.identity);
                // Selection meshes are independently destroyed when replacing highlights.
                var obj=AddMesh(selection,m,Highlight,false,null);selectionMeshes.Add(obj.GetComponent<MeshFilter>().sharedMesh);
            }
        }
        GameObject AddMesh(GameObject parent,MeshBatch batch,Color32 color,bool collider,Vector2Int? anchor)
        {
            var mesh=batch.Build();if(collider)meshes.Add(mesh);
            var go=new GameObject(anchor.HasValue?"Planned object":"Board mesh");go.layer=PreviewLayer;go.transform.SetParent(parent.transform,false);
            go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=MaterialFor(color);
            if(collider){var mc=go.AddComponent<MeshCollider>();mc.sharedMesh=mesh;if(anchor.HasValue)anchors[mc]=anchor.Value;}
            return go;
        }
    }
    // Mesh build uses 24 vertices per box for crisp, separate face normals.
    internal sealed class MeshBatch
    {
        readonly List<Vector3> verts=new List<Vector3>();readonly List<int> triangles=new List<int>();
        static readonly int[][] Faces={new[]{0,1,2,3},new[]{4,7,6,5},new[]{0,4,5,1},new[]{1,5,6,2},new[]{2,6,7,3},new[]{3,7,4,0}};
        public void Box(Vector3 center,Vector3 size,Quaternion rotation)
        {
            var h=size*.5f;var p=new[]{new Vector3(-h.x,-h.y,-h.z),new Vector3(h.x,-h.y,-h.z),new Vector3(h.x,-h.y,h.z),new Vector3(-h.x,-h.y,h.z),new Vector3(-h.x,h.y,-h.z),new Vector3(h.x,h.y,-h.z),new Vector3(h.x,h.y,h.z),new Vector3(-h.x,h.y,h.z)};
            foreach(var f in Faces){int start=verts.Count;foreach(int i in f)verts.Add(center+rotation*p[i]);foreach(int n in new[]{0,1,2,0,2,3})triangles.Add(start+n);}
        }
        public Mesh Build(){var m=new Mesh{indexFormat=IndexFormat.UInt32,name="BMF Preview Mesh"};m.SetVertices(verts);m.SetTriangles(triangles,0);m.RecalculateNormals();m.RecalculateBounds();return m;}
    }
}
