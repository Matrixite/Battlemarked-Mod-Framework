using System.Text.Json;

namespace Battlemarked.ModFramework;

// Offline planning bridge: never consumes plans or applies edits to a live game.
internal static class ExternalLevelEditor
{
    internal const int MaxDimension=128;
    internal sealed class MapBounds
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }
    internal sealed class Cell
    {
        public int X { get; set; }
        public int Y { get; set; }
        public string Kind { get; set; }
        public float Height { get; set; }
        public string Detail { get; set; }
        internal int WallFlags;
    }
    internal sealed class Wall
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int ToX { get; set; }
        public int ToY { get; set; }
    }
    internal sealed class CatalogueItem
    {
        public string Category { get; set; }
        public string Key { get; set; }
        public string Name { get; set; }
    }
    internal sealed class Plan
    {
        public string Format { get; set; }="bmf-level-plan";
        public int Schema { get; set; }=1;
        public string Name { get; set; }="Live board snapshot";
        public string Source { get; set; }="live-board";
        public MapBounds Map { get; set; }
        public List<Cell> Cells { get; set; }=new();
        public List<Wall> Walls { get; set; }=new();
        public List<object> Objects { get; set; }=new();
        public List<CatalogueItem> Catalogue { get; set; }=new();
    }

    private static string DirectoryPath => Path.Combine(BepInEx.Paths.ConfigPath,"BattlemarkedModFramework","BMF-LevelEditor");
    internal static string InstallEditor()
    {
        Directory.CreateDirectory(DirectoryPath);
        string path=Path.Combine(DirectoryPath,"LevelEditor-v"+Framework.Version+".html");
        if (File.Exists(path)) return path;
        using var resource=typeof(ExternalLevelEditor).Assembly.GetManifestResourceStream("BMF.LevelEditor.html")
            ?? throw new InvalidOperationException("Bundled external editor missing.");
        // Use a unique temp file; avoid replacing user-created files or leaving a partial HTML.
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                resource.CopyTo(output);
            try { File.Move(temp,path); }
            catch(IOException) { if(!File.Exists(path)) throw; }
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
        return path;
    }

    internal static string Export(Plan plan)
    {
        InstallEditor();
        string path=Path.Combine(DirectoryPath,"Board-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+".bmf-level.json");
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(plan,new JsonSerializerOptions { PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true });
        string temp=path+".tmp";
        try
        {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                output.Write(bytes,0,bytes.Length);
            File.Move(temp,path);
            return path;
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
}
