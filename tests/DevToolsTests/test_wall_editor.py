from pathlib import Path
import unittest
SRC = Path(__file__).resolve().parents[2] / 'src' / 'Framework'
class WallEditorTests(unittest.TestCase):
    def test_edge_selection_and_confirmation(self):
        s = (SRC / 'LevelEditor.cs').read_text()
        for token in ('"Edit walls"', 'BeginMapTool(6)', 'wallSource', 'wallTarget', '"Confirm wall placement"', '"Confirm wall removal"', 'ObjectRelocator.QueueWall'):
            self.assertIn(token,s)
    def test_native_bidirectional_flags_and_rollback(self):
        s = (SRC / 'WallEditor.cs').read_text()
        for token in ('WallNorth','WallSouth','WallEast','WallWest','SetTileFlag','UnsetTileFlag','WallInTheWayOfMove','Validate(live, edge)','Validate(simulation, edge)','Rollback','authored walls','Math.Abs','TileExist','TryGetPieceAtPoint'):
            self.assertIn(token,s)
    def test_dispatch_and_visual_lifetime(self):
        s = (SRC / 'ObjectRelocator.cs').read_text()
        for token in ('QueueWall','WallEditor.Apply(live, simulation, command.Wall)','bmf-wall-edit-','WallEditor.Stop()'):
            self.assertIn(token,s)
        self.assertEqual(s.count('send.Invoke'),1)
        s = (SRC / 'WallEditor.cs').read_text()
        for token in ('WallVisual.Create','SameSession','UObject.Destroy','BoardPositionToWorld'):
            self.assertIn(token,s)

    def test_large_grid_and_one_click_direction_choices(self):
        s = (SRC / 'LevelEditor.cs').read_text()
        for token in ('DrawWallGrid()', 'QueueWallGridTile', 'RefreshWallGrid', 'SelectWallTile',
                      '"North (+Y)"', '"South (-Y)"', '"West (-X)"', '"East (+X)"',
                      '"Clear selection"', 'WallGridAdjacent', 'wallGridPick'):
            self.assertIn(token, s)
        self.assertIn('if (mapMode == 6) return DrawWallGrid();', s)
        self.assertIn('WallEditor.Prepare(live, wallSource.X, wallSource.Y, tile.X, tile.Y)', s)
        self.assertIn('ObjectRelocator.QueueWall(wallLive, wall)', s)

    def test_grid_pick_is_deferred_and_checks_live_session(self):
        s = (SRC / 'LevelEditor.cs').read_text()
        start = s.index('private void PickWallGridTile(')
        body = s[start:s.index('private void RefreshWallGrid(', start)]
        for token in ('TryGetLevelEditorContext', 'snapshot.SameSession(live)', 'RequireMapIdle', 'new BoardReader(live)', 'SelectWallTile'):
            self.assertIn(token, body)
        self.assertIn('wallGridPick = null', s)

    def test_wall_choices_are_prevalidated_and_auto_find_requires_confirmation(self):
        s = (SRC / 'LevelEditor.cs').read_text()
        for token in ('wallChoices', 'BuildWallChoices', 'FindValidWall', '"Find valid wall"',
                      'TryPrepare', 'Height', 'wallFindRequested', 'pendingWall = wallTarget'):
            self.assertIn(token, s)
        draw = s[s.index('private bool DrawWallGrid()'):s.index('internal void Draw(float x')]
        self.assertIn('wallChoices.TryGetValue', draw)
        self.assertNotIn('WallEditor.Prepare(', draw)
        self.assertIn('wallFindRequested = true', draw)
        w = (SRC / 'WallEditor.cs').read_text()
        self.assertIn('TryPrepare', w)
        self.assertIn('Validate(c,edge)', w)

    def test_wall_visual_owns_real_textured_mesh_and_material(self):
        s = (SRC / 'WallVisual.cs').read_text()
        for token in ('new Mesh()', 'mesh.vertices', 'mesh.triangles', 'mesh.uv',
                      'MeshFilter', 'MeshRenderer', 'sharedMesh', 'sharedMaterial',
                      'new Texture2D', 'SetPixels', 'new Material(source)', 'isSupported',
                      'FindSceneryMaterials', '_BaseMap', 'AppendBox',
                      'RecalculateNormals', 'RecalculateBounds', 'Release'):
            self.assertIn(token,s)
        w = (SRC / 'WallEditor.cs').read_text()
        self.assertIn('WallVisual.Create(',w)
        self.assertIn('WallVisual.Release()',w)
        self.assertNotIn('GameObject.CreatePrimitive',w)
        self.assertLess(w.index('visual=CreateVisual(live,edge)'),w.index('SetPair(simulation,edge,!edge.Remove)'))

    def test_wall_visual_respects_active_camera_and_has_no_collider(self):
        s = (SRC / 'WallVisual.cs').read_text()
        self.assertIn('camera.cullingMask', s)
        self.assertIn('root.layer=layer', s)
        self.assertNotIn('Add<Collider>', s)
        self.assertNotIn('CreatePrimitive', s)
        w = (SRC / 'WallEditor.cs').read_text()
        self.assertIn('WallVisual.VisibleLayer(camera,live.Scene)', w)
        self.assertIn('get_ActiveCamera', w)

    def test_wall_material_clones_live_opaque_scenery_variant(self):
        s = (SRC / 'WallVisual.cs').read_text()
        for token in ('FindSceneryMaterials', 'new Material(source)', 'sharedMaterials',
                      'camera.cullingMask', 'go.scene.isLoaded', 'source.renderQueue',
                      'SetStoneTexture(candidate)', 'BMF wall material source', 'InternalErrorShader'):
            self.assertIn(token,s)
        self.assertNotIn('Shader.Find(',s)
        self.assertNotIn('new Material(shader)',s)
