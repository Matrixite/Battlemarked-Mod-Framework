from pathlib import Path
import unittest
SRC = Path(__file__).resolve().parents[2] / 'src' / 'Framework'

class TerrainEditorTests(unittest.TestCase):
    def test_terrain_catalogue_and_confirmed_placement(self):
        s=(SRC/'LevelEditor.cs').read_text()
        for token in ('showTerrain','"Terrain"','ScanTerrain','SpawnTerrain','TerrainEditor.Scan',
                      'TerrainEditor.Place','TerrainEditor.Remove','terrainRotation','"Confirm terrain removal"'):
            self.assertIn(token,s)
    def test_uses_loaded_native_mesh_and_material_without_gameplay_components(self):
        s=(SRC/'TerrainEditor.cs').read_text()
        for token in ('Resources.FindObjectsOfTypeAll','MeshRenderer','MeshFilter','sharedMesh',
                      'sharedMaterials','RootFor','SameSession','BoardPositionToWorld','TryGetLevelEditorContext',
                      'TerrainEditor','Quaternion.Euler','SetParent','UObject.Destroy'):
            self.assertIn(token,s)
        for forbidden in ('Instantiate(', 'Add<Collider>', 'SetTileFlag', 'UnsetTileFlag', 'RequestSpawnPiece'):
            self.assertNotIn(forbidden,s)
