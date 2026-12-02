using System.Windows;
namespace BMF.LevelEditor;
internal static class Program
{
    [STAThread]
    public static void Main()
    {
        var app=new Application();
        app.Run(new EditorWindow());
    }
}
