"""External editor bridge contracts; native WPF execution requires Windows."""
from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]
class ExternalEditorTests(unittest.TestCase):
    def test_snapshot_remains_read_only(self):
        source=(ROOT/'src/Framework/ExternalLevelEditor.cs').read_text()
        for token in ('bmf-level-plan','JsonSerializer','CreateNew','BMF-LevelEditor'):
            self.assertIn(token,source)
        for forbidden in ('SetTileFlag','RequestSpawnPiece','ForceMovePiece','Deserialize','GetManifestResourceStream'):
            self.assertNotIn(forbidden,source)
        level=(ROOT/'src/Framework/LevelEditor.cs').read_text()
        for token in ('Export board','ExportExternalBoard','exportExternalRequested','SameSession','RequireMapIdle','ExternalLevelEditor.Export'):
            self.assertIn(token,level)
        self.assertNotIn('BMF.LevelEditor.html',(ROOT/'src/Framework/Battlemarked.ModFramework.csproj').read_text())
    def test_native_csharp_editor(self):
        directory=ROOT/'tools/LevelEditor3D'
        project=(directory/'BMF.LevelEditor.csproj').read_text()
        self.assertIn('<UseWPF>true</UseWPF>',project)
        self.assertIn('net8.0-windows',project)
        self.assertNotIn('PackageReference',project)
        plan=(directory/'Plan.cs').read_text()
        for token in ('bmf-level-plan','Validate(','JsonSerializer','ToggleWall','Paint','Move','MaxDimension'):
            self.assertIn(token,plan)
        view=(directory/'EditorWindow.cs').read_text()
        for token in ('Viewport3D','PerspectiveCamera','RayMeshGeometry3DHitTestResult','MouseWheel','Undo','Redo','OpenFileDialog','SaveFileDialog'):
            self.assertIn(token,view)
        installer=(ROOT/'scripts/Build-Install.ps1').read_text()
        self.assertIn('Install-UnityEditor.ps1',installer)
        self.assertIn('Unity editor project copy failed',installer)
    def test_companion_install_is_separate_and_preserves_files(self):
        script=(ROOT/'scripts/Build-Install.ps1').read_text()
        self.assertLess(script.index('Installed to $dest'),script.index("Install-UnityEditor.ps1"))
        self.assertIn('catch { Write-Warning ("Unity editor project copy failed',script)
        companion=(ROOT/'scripts/Install-ExternalEditor.ps1').read_text()
        for token in ('Editor-v$version','-RedirectStandardOutput','--disable-build-servers','BMF.LevelEditor.exe','Move-Item -LiteralPath $stage'):
            self.assertIn(token,companion)
        self.assertNotIn('BepInEx\\plugins',companion)
        self.assertTrue((ROOT/'tools/LevelEditor3D.Tests/Program.cs').is_file())
        unity=(ROOT/'scripts/Install-UnityEditor.ps1').read_text()
        for token in ('UnityEditor-v$version','ProjectVersion.txt','Move-Item -LiteralPath $stage','Open-Unity-Editor.cmd'):
            self.assertIn(token,unity)
        self.assertNotIn('Start-Process',unity)
    def test_unity_editor_uses_native_scene_and_keeps_schema(self):
        unity=ROOT/'tools/UnityLevelEditor'
        self.assertTrue((unity/'ProjectSettings/ProjectVersion.txt').is_file())
        plan=(unity/'Assets/BMF/Runtime/LevelPlan.cs').read_text()
        for token in ('bmf-level-plan','JsonUtility','ToggleWall','Paint','Move','Validate'):
            self.assertIn(token,plan)
        view=(unity/'Assets/BMF/Runtime/LevelEditorRuntime.cs').read_text()
        for token in ('Camera','Physics.Raycast','MeshCollider','Quaternion.Euler','OnGUI','Undo','Redo','PlanIO.Open','PlanIO.Save'):
            self.assertIn(token,view)
        setup=(unity/'Assets/BMF/Editor/EditorSetup.cs').read_text()
        for token in ('MenuItem','BuildPipeline.BuildPlayer','StandaloneWindows64','EditorSceneManager'):
            self.assertIn(token,setup)
