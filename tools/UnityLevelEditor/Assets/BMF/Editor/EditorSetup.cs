using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Bmf.UnityEditor
{
    public static class EditorSetup
    {
        const string ScenePath="Assets/BMF/Scenes/LevelEditor.unity";
        const string MaterialPath="Assets/Resources/BMF/PreviewMaterial.mat";

        [MenuItem("BMF/Open Level Editor Scene",false,10)]
        public static void OpenEditor()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode){EditorUtility.DisplayDialog("BMF","Stop Play mode first.","OK");return;}
            if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
            EnsureScene();
            EditorSceneManager.OpenScene(ScenePath,OpenSceneMode.Single);
            Selection.activeGameObject=GameObject.Find("BMF Unity Level Editor");
        }

        static void EnsureScene()
        {
            if(!AssetDatabase.IsValidFolder("Assets/BMF/Scenes"))AssetDatabase.CreateFolder("Assets/BMF","Scenes");
            if(!AssetDatabase.IsValidFolder("Assets/Resources"))AssetDatabase.CreateFolder("Assets","Resources");
            if(!AssetDatabase.IsValidFolder("Assets/Resources/BMF"))AssetDatabase.CreateFolder("Assets/Resources","BMF");
            if(AssetDatabase.LoadAssetAtPath<Material>(MaterialPath)==null)
            {
                var shader=Shader.Find("Standard")??Shader.Find("Diffuse")??Shader.Find("Unlit/Color");
                if(shader==null)throw new InvalidOperationException("Built-in preview shader is unavailable.");
                var m=new Material(shader);m.color=Color.white;AssetDatabase.CreateAsset(m,MaterialPath);
            }
            if(AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath)==null)
            {
                var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                new GameObject("BMF Unity Level Editor").AddComponent<LevelEditorRuntime>();
                RenderSettings.ambientMode=UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight=new Color(.4f,.44f,.48f);
                if(!EditorSceneManager.SaveScene(scene,ScenePath))throw new InvalidOperationException("Could not save the editor scene.");
            }
            EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(ScenePath,true)};
            PlayerSettings.productName="BMF Unity Level Editor";
            PlayerSettings.companyName="Battlemarked Mod Framework";
            PlayerSettings.defaultScreenWidth=1440;PlayerSettings.defaultScreenHeight=900;
            PlayerSettings.resizableWindow=true;
            PlayerSettings.fullScreenMode=FullScreenMode.Windowed;
            AssetDatabase.SaveAssets();
        }

        [MenuItem("BMF/Play Level Editor",false,11)]
        public static void PlayEditor()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode)return;
            if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
            EnsureScene();
            EditorSceneManager.OpenScene(ScenePath,OpenSceneMode.Single);
            EditorApplication.isPlaying=true;
        }

        [MenuItem("BMF/Build Windows Standalone",false,30)]
        public static void BuildWindows()
        {
            if(EditorApplication.isPlayingOrWillChangePlaymode){EditorUtility.DisplayDialog("BMF","Stop Play mode first.","OK");return;}
            if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
            if(!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone,BuildTarget.StandaloneWindows64))
            {
                EditorUtility.DisplayDialog("BMF","Install Windows Build Support for this Unity version through Unity Hub.","OK");
                return;
            }
            string folder=EditorUtility.OpenFolderPanel("Choose an empty folder for the standalone editor",Path.GetDirectoryName(Application.dataPath),"");
            if(string.IsNullOrEmpty(folder))return;
            if(Directory.GetFileSystemEntries(folder).Length!=0){EditorUtility.DisplayDialog("BMF","Choose an empty folder to avoid overwriting existing files.","OK");return;}
            EnsureScene();
            var options=new BuildPlayerOptions
            {
                scenes=new[]{ScenePath},locationPathName=Path.Combine(folder,"BMF.UnityLevelEditor.exe"),
                target=BuildTarget.StandaloneWindows64,options=BuildOptions.None
            };
            var result=BuildPipeline.BuildPlayer(options);
            if(result.summary.result!=BuildResult.Succeeded)
            {
                EditorUtility.DisplayDialog("BMF","Build failed. Check the Unity Console.","OK");return;
            }
            EditorUtility.RevealInFinder(options.locationPathName);
        }

        [MenuItem("BMF/Run Plan Self-Test",false,50)]
        public static void Test()
        {
            string path=Path.Combine(Path.GetTempPath(),"bmf-unity-"+Guid.NewGuid().ToString("N")+".json");
            try
            {
                var p=PlanIO.Blank(6,5,"Test map");
                Assert(p.cells.Count==30,"Blank map");
                PlanIO.Paint(p,1,1,"void",0);Assert(PlanIO.At(p,1,1)==null,"Void");
                PlanIO.Paint(p,1,1,"floor",2);Reject(()=>PlanIO.ToggleWall(p,1,1,2,1),"Height mismatch");
                PlanIO.Paint(p,1,1,"height",0);PlanIO.ToggleWall(p,1,1,2,1);Assert(p.walls.Count==1,"Wall");
                PlanIO.ToggleWall(p,2,1,1,1);Assert(p.walls.Count==0,"Wall removal");
                var entry=new AssetEntry{category="terrain",key="test",name="Generic test terrain"};
                p.catalogue.Add(entry);PlanIO.Put(p,entry,3,2,90,4,true);
                Reject(()=>PlanIO.Put(p,entry,3,2,0,1,false),"Duplicate placement");
                var obj=PlanIO.ObjectAt(p,3,2);PlanIO.Move(p,obj.id,4,2);
                Assert(PlanIO.ObjectAt(p,4,2)==obj&&obj.solid&&obj.rotation==90,"Move and orientation");
                PlanIO.At(p,5,4).kind="occupied";Reject(()=>PlanIO.Paint(p,5,4,"void",0),"Protected tile");
                PlanIO.Save(p,path);var reloaded=PlanIO.Open(path);
                Assert(reloaded.map.width==6&&reloaded.objects[0].id==obj.id&&reloaded.catalogue[0].key=="test","Round trip");
                File.WriteAllText(path,"{}");Reject(()=>PlanIO.Open(path),"Invalid schema");
                File.WriteAllText(path,"{\"format\":\"bmf-level-plan\",\"schema\":1,\"name\":\"Snapshot\",\"source\":\"live-board\",\"map\":{\"x\":-3,\"y\":-2,\"width\":2,\"height\":2},\"cells\":[{\"x\":-3,\"y\":-2,\"kind\":\"floor\",\"height\":0,\"detail\":\"native\"}],\"walls\":[],\"objects\":[],\"catalogue\":[]}");
                var native=PlanIO.Open(path);Assert(PlanIO.At(native,-3,-2).detail=="native","Native export origin");
                Debug.Log("BMF Unity plan self-test passed.");
                EditorUtility.DisplayDialog("BMF","Plan self-test passed.","OK");
            }
            finally{if(File.Exists(path))File.Delete(path);}
        }
        static void Assert(bool ok,string label){if(!ok)throw new InvalidOperationException("Test failed: "+label);}
        static void Reject(Action action,string label){try{action();}catch(InvalidDataException){return;}catch(InvalidOperationException){return;}throw new InvalidOperationException("Expected rejection: "+label);}
    }
}
