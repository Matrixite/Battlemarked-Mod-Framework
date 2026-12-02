# BMF Unity 3D Level Editor

Open this folder as a project using **Unity 6 LTS** (project created for 6000.0.34f1); use Open-Unity-Editor.cmd if that version is installed in the normal Unity Hub directory, or add the folder through Unity Hub. No third-party packages or game assets are required.

Once scripts compile, choose **BMF > Play Level Editor**. The setup generates the dedicated scene and a built-in preview material; changes to map plans are saved only through the JSON controls.

- Left click: select or use a tool. Right drag: orbit. Middle drag: pan. Wheel: zoom. Fit/Top reset the camera.
- Open a schema-1 BMF board export for the real catalogue names; create a new map to retain the catalogue. Save plans as JSON.
- **BMF > Build Windows Standalone** builds a separate executable in an empty folder. Install Windows Build Support through Unity Hub if needed.
- **BMF > Run Plan Self-Test** checks the plan operations and schema compatibility in Unity.
- The standalone player uses an editable file path and a list of nearby exports instead of an OS-specific file dialog.

Preview geometry is original generic 3D stand-ins, not Battlemarked meshes. This project does not modify the game or import plans into it.
