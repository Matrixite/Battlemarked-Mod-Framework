using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Microsoft.Win32;

namespace BMF.LevelEditor;

public sealed class EditorWindow : Window
{
    readonly Viewport3D viewport=new();
    readonly Border surface=new(){Background=BrushOf("#18222D"),ClipToBounds=true};
    readonly PerspectiveCamera camera=new(){FieldOfView=48,NearPlaneDistance=.05,FarPlaneDistance=60000};
    readonly ModelVisual3D scene=new();
    readonly Dictionary<Model3D,(int X,int Y)> objectHits=new();
    readonly Stack<Plan> undo=new(),redo=new();
    readonly TextBox planName=new(){Text="Untitled dungeon",MaxLength=100}, widthBox=new(){Text="16"}, heightBox=new(){Text="16"}, elevation=new(){Text="0"}, search=new();
    readonly ComboBox category=new(),rotation=new(),size=new();
    readonly ListBox library=new(){Height=180};
    readonly CheckBox solid=new(){Content="Solid terrain (planned)"};
    readonly TextBlock status=new(),inspector=new(),stats=new(),validation=new();
    readonly Button moveButton=new(),rotateButton=new(),solidButton=new(),removeButton=new(),undoButton=new(),redoButton=new();
    readonly Dictionary<string,Button> toolButtons=new();
    readonly Brush background=BrushOf("#121921"),panel=BrushOf("#1D2731"),edge=BrushOf("#394756"),fg=BrushOf("#E4EDF2"),dim=BrushOf("#A9BAC7"),accent=BrushOf("#74D9C9");
    Plan plan=Plans.Blank(16,16,"Untitled dungeon");
    (int X,int Y)? selected,wallStart;
    string moving,tool="select";
    bool dirty,updating;
    Point3D target;
    double azimuth=35,elevAngle=55,distance=28;
    Point dragStart;
    MouseButton? drag;
    static Brush BrushOf(string color)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    static readonly CatalogueItem[] Markers={
        new(){Category="marker",Key="start",Name="Hero start marker"},new(){Category="marker",Key="objective",Name="Objective marker"},
        new(){Category="marker",Key="exit",Name="Exit marker"},new(){Category="marker",Key="custom",Name="Custom marker"}
    };
    public EditorWindow()
    {
        Title="Battlemarked Mod Framework — 3D Level Editor";Width=1440;Height=900;MinWidth=950;MinHeight=620;WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Background=background;Foreground=fg;FontFamily=new FontFamily("Segoe UI");FontSize=13;
        BuildUi();viewport.Camera=camera;viewport.Children.Add(scene);
        surface.MouseLeftButtonDown+=Pick;
        surface.MouseRightButtonDown+=(s,e)=>BeginDrag(e,MouseButton.Right);
        surface.MouseRightButtonUp+=(s,e)=>EndDrag();
        surface.MouseDown+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle)BeginDrag(e,MouseButton.Middle);};
        surface.MouseUp+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle)EndDrag();};
        surface.MouseMove+=DragCamera;surface.LostMouseCapture+=(s,e)=>drag=null;
        surface.MouseWheel+=(s,e)=>{distance=Math.Clamp(distance*Math.Pow(.86,e.Delta/120.0),1,35000);UpdateCamera();e.Handled=true;};
        Closing+=(s,e)=>{if(!ConfirmDiscard())e.Cancel=true;};
        PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){SetTool("select");e.Handled=true;}
            else if((Keyboard.Modifiers&ModifierKeys.Control)!=0&&e.Key==Key.Z&&Keyboard.FocusedElement is not TextBox){Undo();e.Handled=true;}
            else if((Keyboard.Modifiers&ModifierKeys.Control)!=0&&e.Key==Key.Y&&Keyboard.FocusedElement is not TextBox){Redo();e.Handled=true;}};
        ResetView();RefreshLibrary();Render();Tell("Create a new map or open a BMF board export.");
    }
    void BuildUi()
    {
        var root=new DockPanel();Content=root;
        var head=new DockPanel{Background=panel,LastChildFill=true,Margin=new Thickness(0,0,0,1)};
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(12)};
        DockPanel.SetDock(actions,Dock.Right);head.Children.Add(actions);
        actions.Children.Add(MakeButton("New",NewPlan));actions.Children.Add(MakeButton("Open JSON",Open));actions.Children.Add(MakeButton("Save plan",Save));
        head.Children.Add(new TextBlock{Text="BMF  /  3D LEVEL EDITOR     •     ALPHA",FontSize=20,FontWeight=FontWeights.SemiBold,Foreground=accent,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(15,0,0,0)});
        var bottom=new Border{Background=panel,Padding=new Thickness(12,8,12,8),Child=status};
        status.Foreground=fg;status.TextWrapping=TextWrapping.Wrap;DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        var columns=new Grid();columns.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(240)});columns.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});columns.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(275)});root.Children.Add(columns);
        var left=new StackPanel{Margin=new Thickness(12)};var right=new StackPanel{Margin=new Thickness(12)};
        var lscroll=Side(left);columns.Children.Add(lscroll);
        var rscroll=Side(right);Grid.SetColumn(rscroll,2);columns.Children.Add(rscroll);
        Header(left,"01  MAP TOOLS");
        var grid=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};
        foreach(var item in new[]{("select","Select"),("floor","Floor"),("blocked","Blocked"),("void","Void"),("height","Height"),("wall","Wall"),("place","Place"),("erase","Erase")})
        {var value=item.Item1;var b=MakeButton(item.Item2,()=>SetTool(value));toolButtons.Add(value,b);grid.Children.Add(b);}
        left.Children.Add(grid);Label(left,"Tile elevation");StyleControl(elevation);left.Children.Add(elevation);
        Header(left,"02  ASSET CATALOGUE");
        Label(left,"Category");foreach(var c in Plans.Categories)category.Items.Add(c);category.SelectedIndex=0;StyleControl(category);left.Children.Add(category);
        Label(left,"Search");StyleControl(search);left.Children.Add(search);StyleControl(library);library.DisplayMemberPath="Name";left.Children.Add(library);
        category.SelectionChanged+=(s,e)=>RefreshLibrary();search.TextChanged+=(s,e)=>RefreshLibrary();
        library.SelectionChanged+=(s,e)=>{if(library.SelectedItem!=null&&!updating)SetTool("place");};
        Label(left,"Rotation");foreach(int n in new[]{0,90,180,270})rotation.Items.Add(n);rotation.SelectedIndex=0;StyleControl(rotation);left.Children.Add(rotation);
        Label(left,"Terrain size (tiles)");foreach(int n in new[]{1,2,4,8})size.Items.Add(n);size.SelectedIndex=1;StyleControl(size);left.Children.Add(size);solid.Foreground=fg;solid.Margin=new Thickness(0,6,0,6);left.Children.Add(solid);
        Note(left,"Open an exported board to load available game asset names. Models in this version are original geometric stand-ins, not extracted game meshes.");
        Header(right,"03  MAP");
        Label(right,"Plan name");StyleControl(planName);right.Children.Add(planName);planName.TextChanged+=(s,e)=>{if(!updating){plan.Name=string.IsNullOrWhiteSpace(planName.Text)?"Untitled dungeon":planName.Text;dirty=true;}};
        Label(right,"New map width");StyleControl(widthBox);right.Children.Add(widthBox);Label(right,"New map height");StyleControl(heightBox);right.Children.Add(heightBox);
        right.Children.Add(MakeButton("Create blank grid",NewPlan));Note(right,"New maps retain the loaded asset catalogue.");
        Header(right,"04  SELECTION");
        inspector.TextWrapping=TextWrapping.Wrap;inspector.Foreground=fg;right.Children.Add(inspector);
        Configure(moveButton,"Move selected object",()=>{var o=SelectedObject();if(o!=null){SetTool("select");moving=o.Id;Tell("Click an empty floor to move the selected object.");}});
        Configure(rotateButton,"Rotate selected object",()=>{if(SelectedObject()!=null)Edit(()=>SelectedObject().Rotation=(SelectedObject().Rotation+90)%360,"Object rotated.");});
        Configure(solidButton,"Toggle solid terrain",()=>{if(SelectedObject()?.Category=="terrain")Edit(()=>SelectedObject().Solid=!SelectedObject().Solid,"Terrain intent updated.");});
        Configure(removeButton,"Remove selected object",()=>{if(SelectedObject()!=null)Edit(()=>plan.Objects.Remove(SelectedObject()),"Object removed.");});
        foreach(var b in new[]{moveButton,rotateButton,solidButton,removeButton})right.Children.Add(b);
        Header(right,"05  VALIDATION");right.Children.Add(MakeButton("Check plan",Check));validation.TextWrapping=TextWrapping.Wrap;validation.Foreground=dim;right.Children.Add(validation);
        Note(right,"Planning only. Saved JSON does not change Battlemarked or create a playable adventure.");
        var center=new DockPanel{Background=background};Grid.SetColumn(center,1);columns.Children.Add(center);
        var bar=new WrapPanel{Background=panel,Margin=new Thickness(0,0,0,1)};
        Configure(undoButton,"Undo",Undo);Configure(redoButton,"Redo",Redo);bar.Children.Add(undoButton);bar.Children.Add(redoButton);
        bar.Children.Add(MakeButton("Fit view",ResetView));bar.Children.Add(MakeButton("Top",()=>{azimuth=0;elevAngle=89;UpdateCamera();}));
        stats.Foreground=dim;stats.VerticalAlignment=VerticalAlignment.Center;stats.Margin=new Thickness(8);bar.Children.Add(stats);DockPanel.SetDock(bar,Dock.Top);center.Children.Add(bar);
        var help=new TextBlock{Text="LEFT CLICK  select / paint     •     RIGHT DRAG  orbit     •     MIDDLE DRAG  pan     •     WHEEL  zoom",Foreground=dim,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(10,6,6,6)};
        DockPanel.SetDock(help,Dock.Bottom);center.Children.Add(help);
        // Border gives the viewport an input surface even where no mesh is hit.
        surface.Child=viewport;center.Children.Add(surface);
        SetTool("select");
    }
    ScrollViewer Side(StackPanel child)=>new(){Content=child,Background=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    void Header(StackPanel p,string text)=>p.Children.Add(new TextBlock{Text=text,Foreground=accent,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,12,0,8)});
    void Label(StackPanel p,string text)=>p.Children.Add(new TextBlock{Text=text,Foreground=dim,Margin=new Thickness(0,7,0,3)});
    void Note(StackPanel p,string text)=>p.Children.Add(new TextBlock{Text=text,Foreground=dim,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,6)});
    void StyleControl(Control c){c.Background=BrushOf("#2A3743");c.Foreground=c is ComboBox?Brushes.Black:fg;c.BorderBrush=edge;c.Padding=new Thickness(5);c.Margin=new Thickness(0,0,0,5);}
    Button MakeButton(string text,Action action){var b=new Button();Configure(b,text,action);return b;}
    void Configure(Button b,string text,Action action){b.Content=text;b.Padding=new Thickness(9,6,9,6);b.Margin=new Thickness(3);b.Background=BrushOf("#2A3743");b.Foreground=fg;b.BorderBrush=edge;b.Click+=(s,e)=>action();}
    void Tell(string text)=>status.Text=text;
    void SetTool(string value)
    {
        tool=value;moving=null;wallStart=null;
        foreach(var b in toolButtons)b.Value.Background=b.Key==tool?BrushOf("#28625C"):BrushOf("#2A3743");
        Tell(value switch {"wall"=>"Click two adjacent tiles to add or remove a wall.","place"=>"Choose an asset and click a free tile.","height"=>"Set elevation, then click a tile.",_=>"Tool: "+value});
        Render();
    }
    void RefreshLibrary()
    {
        if(category.SelectedItem is not string kind)return;
        updating=true;
        library.ItemsSource=plan.Catalogue.Concat(Markers).Where(i=>i.Category==kind&&i.Name.Contains(search.Text,StringComparison.OrdinalIgnoreCase)).OrderBy(i=>i.Name).ToList();
        updating=false;
    }
    bool ConfirmDiscard()=>!dirty||MessageBox.Show(this,"Discard unsaved plan changes?","BMF Level Editor",MessageBoxButton.YesNo,MessageBoxImage.Warning)==MessageBoxResult.Yes;
    void NewPlan()
    {
        if(!ConfirmDiscard())return;
        try{if(!int.TryParse(widthBox.Text,out int w)||!int.TryParse(heightBox.Text,out int h))throw new InvalidOperationException("Enter whole-number dimensions.");
            Replace(Plans.Blank(w,h,string.IsNullOrWhiteSpace(planName.Text)?"Untitled dungeon":planName.Text,plan.Catalogue),true);Tell("Created blank map.");}
        catch(Exception ex){Tell(ex.Message);}
    }
    void Open()
    {
        if(!ConfirmDiscard())return;
        var d=new OpenFileDialog{Filter="BMF level plans (*.json)|*.json|All files (*.*)|*.*",CheckFileExists=true};
        var root=FindDataDirectory();if(Directory.Exists(root))d.InitialDirectory=root;
        if(d.ShowDialog(this)!=true)return;
        try{Replace(Plans.Open(d.FileName),false);Tell("Opened "+Path.GetFileName(d.FileName));}
        catch(Exception ex){Tell("Open rejected: "+ex.Message);}
    }
    static string FindDataDirectory()
    {
        // Installed binaries live in a versioned subfolder of BMF-LevelEditor.
        var parent=new DirectoryInfo(AppContext.BaseDirectory);
        for(int i=0;i<7&&parent!=null;i++,parent=parent.Parent)if(parent.Name=="BMF-LevelEditor")return parent.FullName;
        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }
    void Save()
    {
        try
        {
            Plans.Validate(plan);
            var invalid=Path.GetInvalidFileNameChars();string name=new string(plan.Name.Select(c=>invalid.Contains(c)?'-':c).ToArray());
            var d=new SaveFileDialog{Filter="BMF level plan (*.bmf-level.json)|*.bmf-level.json",FileName=name+".bmf-level.json",DefaultExt=".json",AddExtension=true,OverwritePrompt=true,InitialDirectory=FindDataDirectory()};
            if(d.ShowDialog(this)!=true)return;
            Plans.Save(plan,d.FileName);dirty=false;Tell("Plan saved. No game files changed.");
        }
        catch(Exception ex){Tell("Save rejected: "+ex.Message);}
    }
    void Replace(Plan next,bool changed)
    {
        plan=next;dirty=changed;undo.Clear();redo.Clear();selected=wallStart=null;moving=null;
        SyncFields();RefreshLibrary();ResetView();Render();
    }
    void SyncFields(){updating=true;planName.Text=plan.Name;widthBox.Text=plan.Map.Width.ToString();heightBox.Text=plan.Map.Height.ToString();updating=false;}
    void Edit(Action action,string message)
    {
        var before=Plans.Clone(plan);
        try{action();Plans.Validate(plan);undo.Push(before);if(undo.Count>25){var keep=undo.Take(25).Reverse().ToArray();undo.Clear();foreach(var p in keep)undo.Push(p);}redo.Clear();dirty=true;Tell(message);}
        catch(Exception ex){plan=before;Tell(ex.Message);}
        Render();
    }
    void Undo(){if(undo.Count==0)return;redo.Push(plan);plan=undo.Pop();dirty=true;wallStart=null;moving=null;SyncFields();Render();Tell("Undone.");}
    void Redo(){if(redo.Count==0)return;undo.Push(plan);plan=redo.Pop();dirty=true;wallStart=null;moving=null;SyncFields();Render();Tell("Redone.");}
    void Check(){try{var warnings=Plans.Validate(plan);validation.Text="0 structural errors · "+warnings.Length+" warnings\n"+string.Join("\n",warnings.Take(12));Tell("Plan check complete (not an in-game test).");}catch(Exception ex){validation.Text=ex.Message;}}
    PlacedObject SelectedObject()=>selected.HasValue?Plans.ObjectAt(plan,selected.Value.X,selected.Value.Y):null;
    void UpdateInspector()
    {
        var o=SelectedObject();
        if(selected is { } s)
        {
            var c=Plans.At(plan,s.X,s.Y);
            inspector.Text=$"Tile {s.X}, {s.Y}\n"+(c==null?"Void":$"{c.Kind} · height {c.Height:0.##}\n{c.Detail}")+(o==null?"":$"\n\n{o.Name}\n{o.Category} · {o.Rotation}° · size {o.Size}"+(o.Solid?" · solid":""));
        }else inspector.Text="Select a tile or object.";
        moveButton.IsEnabled=rotateButton.IsEnabled=removeButton.IsEnabled=o!=null;solidButton.IsEnabled=o?.Category=="terrain";
        undoButton.IsEnabled=undo.Count>0;redoButton.IsEnabled=redo.Count>0;stats.Text=$"{plan.Map.Width} × {plan.Map.Height} · {plan.Objects.Count} objects";
    }
    void Pick(object sender,MouseButtonEventArgs e)
    {
        var p=e.GetPosition(viewport);RayMeshGeometry3DHitTestResult best=null;
        VisualTreeHelper.HitTest(viewport,null,result=>{
            if(result is RayMeshGeometry3DHitTestResult hit&&(best==null||hit.DistanceToRayOrigin<best.DistanceToRayOrigin))best=hit;
            return HitTestResultBehavior.Continue;},new PointHitTestParameters(p));
        if(best==null)return;
        var hitPoint=best.PointHit;
        var key=objectHits.TryGetValue(best.ModelHit,out var anchor)?anchor:
            (X:plan.Map.X+(int)Math.Floor(hitPoint.X),Y:plan.Map.Y+(int)Math.Floor(hitPoint.Z));
        if(!Plans.Inside(plan,key.X,key.Y))return;
        if(moving!=null){var id=moving;Edit(()=>{Plans.Move(plan,id,key.X,key.Y);selected=key;moving=null;},"Object moved.");return;}
        selected=key;
        if(tool=="select"){Render();return;}
        if(tool=="wall")
        {
            if(!wallStart.HasValue){wallStart=key;Tell("Select an adjacent tile.");Render();}
            else{var first=wallStart.Value;wallStart=null;Edit(()=>Plans.ToggleWall(plan,first.X,first.Y,key.X,key.Y),"Wall toggled.");}
            return;
        }
        if(tool=="place")
        {
            if(library.SelectedItem is not CatalogueItem item){Tell("Select an asset first.");Render();return;}
            Edit(()=>Plans.Put(plan,item,key.X,key.Y,(int)rotation.SelectedItem,(int)size.SelectedItem,solid.IsChecked==true),"Placed "+item.Name);return;
        }
        if(tool=="erase"){Edit(()=>{var o=SelectedObject();if(o!=null)plan.Objects.Remove(o);else Plans.Paint(plan,key.X,key.Y,"void",0);},"Erased selection.");return;}
        if(!double.TryParse(elevation.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double height)){Tell("Enter a valid numeric elevation.");return;}
        Edit(()=>Plans.Paint(plan,key.X,key.Y,tool,height),"Tile updated.");
    }
    void BeginDrag(MouseButtonEventArgs e,MouseButton button){drag=button;dragStart=e.GetPosition(viewport);surface.CaptureMouse();e.Handled=true;}
    void EndDrag(){drag=null;surface.ReleaseMouseCapture();}
    void DragCamera(object sender,MouseEventArgs e)
    {
        if(drag==null)return;var now=e.GetPosition(viewport);var d=now-dragStart;dragStart=now;
        if(drag==MouseButton.Right){azimuth-=d.X*.45;elevAngle=Math.Clamp(elevAngle+d.Y*.35,8,89);}
        else
        {
            double a=azimuth*Math.PI/180,scale=distance*.0018;
            target+=new Vector3D((-Math.Cos(a)*d.X-Math.Sin(a)*d.Y)*scale,0,(Math.Sin(a)*d.X-Math.Cos(a)*d.Y)*scale);
        }
        UpdateCamera();
    }
    void ResetView(){double low=plan.Cells.Count==0?0:plan.Cells.Min(c=>c.Height),high=plan.Cells.Count==0?0:plan.Cells.Max(c=>c.Height);target=new Point3D(plan.Map.Width*.5,(low+high)*.5,plan.Map.Height*.5);distance=Math.Max(8,Math.Max(Math.Max(plan.Map.Width,plan.Map.Height),high-low)*1.6);azimuth=35;elevAngle=55;UpdateCamera();}
    void UpdateCamera(){double a=azimuth*Math.PI/180,b=elevAngle*Math.PI/180;var v=new Vector3D(Math.Sin(a)*Math.Cos(b),Math.Sin(b),Math.Cos(a)*Math.Cos(b))*distance;camera.Position=target+v;camera.LookDirection=-v;camera.UpDirection=new Vector3D(0,1,0);}
    static GeometryModel3D Model(MeshGeometry3D mesh,string color)
    {
        mesh.Freeze();var material=new DiffuseMaterial(BrushOf(color));material.Freeze();return new GeometryModel3D(mesh,material){BackMaterial=material};
    }
    void Render()
    {
        if(viewport==null)return;
        var group=new Model3DGroup();objectHits.Clear();
        group.Children.Add(new AmbientLight(Color.FromRgb(100,108,122)));group.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-1,-2,-1)));group.Children.Add(new DirectionalLight(Color.FromRgb(91,128,155),new Vector3D(1,-1,1)));
        var batches=new Dictionary<string,MeshGeometry3D>();MeshGeometry3D Batch(string color){if(!batches.TryGetValue(color,out var m)){m=new MeshGeometry3D();batches.Add(color,m);}return m;}
        const double gap=.025;
        var indexed=plan.Cells.ToDictionary(c=>(c.X,c.Y));
        double low=plan.Cells.Count==0?0:plan.Cells.Min(c=>c.Height)-.4;
        for(int y=0;y<plan.Map.Height;y++)for(int x=0;x<plan.Map.Width;x++)
            if(!indexed.ContainsKey((plan.Map.X+x,plan.Map.Y+y)))Box(Batch("#263745"),x+gap,low,y+gap,1-gap*2,.09,1-gap*2,0,x+.5,y+.5);
        foreach(var c in plan.Cells)
        {
            double x=c.X-plan.Map.X,z=c.Y-plan.Map.Y;
            string color=c.Kind switch{"blocked"=>"#596170","occupied"=>"#8C6351",_=>"#5A8C83"};
            if(selected.HasValue&&selected.Value==(c.X,c.Y))color="#CDEDE4";if(wallStart.HasValue&&wallStart.Value==(c.X,c.Y))color="#D6AD68";
            Box(Batch(color),x+gap,c.Height-.18,z+gap,1-gap*2,.18,1-gap*2,0,x+.5,z+.5);
            if(c.Kind=="blocked")Box(Batch("#3E4652"),x+.08,c.Height,z+.08,.84,.12,.84,0,x+.5,z+.5);
            if(c.Kind=="occupied")Box(Batch("#A87962"),x+.28,c.Height,z+.28,.44,.45,.44,0,x+.5,z+.5);
        }
        foreach(var w in plan.Walls)
        {
            if(!indexed.TryGetValue((w.X,w.Y),out var a)||!indexed.TryGetValue((w.ToX,w.ToY),out var b))continue;
            double x=w.X-plan.Map.X,z=w.Y-plan.Map.Y,baseY=Math.Min(a.Height,b.Height);
            if(w.X!=w.ToX){x=Math.Max(w.X,w.ToX)-plan.Map.X-.075;Box(Batch("#BB9B70"),x,baseY,z,.15,.8,1,0,0,0);}
            else{z=Math.Max(w.Y,w.ToY)-plan.Map.Y-.075;Box(Batch("#BB9B70"),x,baseY,z,1,.8,.15,0,0,0);}
        }
        foreach(var m in batches)group.Children.Add(Model(m.Value,m.Key));
        foreach(var o in plan.Objects)
        {
            if(!indexed.TryGetValue((o.X,o.Y),out var c))continue;
            double x=o.X-plan.Map.X+.5,z=o.Y-plan.Map.Y+.5,y=c.Height;
            var mesh=new MeshGeometry3D();double angle=o.Rotation*Math.PI/180;
            string color=o.Category switch{"terrain"=>o.Solid?"#678F75":"#A1BF8A","enemy"=>"#D66E62","prop"=>"#6099D2","trap"=>"#BE83D5","interactable"=>"#E0B55C",_=>"#D4DFEB"};
            if(o.Category=="terrain")
            {
                double width=o.Size*.72;
                Box(mesh,x-width*.5,y,z-width*.32,width,.24+o.Size*.12,width*.64,angle,x,z);
                Box(mesh,x-width*.29,y+.24+o.Size*.12,z-width*.23,width*.58,.20+o.Size*.22,width*.46,angle,x,z);
            }
            else if(o.Category=="enemy")
            {
                Box(mesh,x-.20,y,z-.18,.4,.55,.36,angle,x,z);Box(mesh,x-.13,y+.55,z-.13,.26,.26,.26,angle,x,z);
            }
            else if(o.Category=="trap")Box(mesh,x-.36,y,z-.36,.72,.09,.72,angle,x,z);
            else if(o.Category=="marker")Box(mesh,x-.12,y,z-.12,.24,.65,.24,angle,x,z);
            else Box(mesh,x-.3,y,z-.23,.6,.4,.46,angle,x,z);
            // A short contrasting geometry marker exposes the selected orientation.
            Box(mesh,x-.07,y+.04,z+.18,.14,.12,.21,angle,x,z);
            var model=Model(mesh,selected.HasValue&&selected.Value==(o.X,o.Y)?"#F4F0B6":color);group.Children.Add(model);objectHits[model]=(o.X,o.Y);
        }
        scene.Content=group;UpdateInspector();
    }
    static void Box(MeshGeometry3D mesh,double x,double y,double z,double width,double height,double depth,double angle,double cx,double cz)
    {
        var pts=new[]{new Point3D(x,y,z),new Point3D(x+width,y,z),new Point3D(x+width,y,z+depth),new Point3D(x,y,z+depth),new Point3D(x,y+height,z),new Point3D(x+width,y+height,z),new Point3D(x+width,y+height,z+depth),new Point3D(x,y+height,z+depth)};
        if(angle!=0){double cos=Math.Cos(angle),sin=Math.Sin(angle);for(int i=0;i<pts.Length;i++){var p=pts[i];double a=p.X-cx,b=p.Z-cz;pts[i]=new Point3D(cx+a*cos-b*sin,p.Y,cz+a*sin+b*cos);}}
        int[][] faces={new[]{0,1,2,3},new[]{4,7,6,5},new[]{0,4,5,1},new[]{1,5,6,2},new[]{2,6,7,3},new[]{3,7,4,0}};
        foreach(var face in faces)
        {
            int offset=mesh.Positions.Count;
            foreach(int i in face)mesh.Positions.Add(pts[i]);
            foreach(int i in new[]{0,1,2,0,2,3})mesh.TriangleIndices.Add(offset+i);
        }
    }
}
