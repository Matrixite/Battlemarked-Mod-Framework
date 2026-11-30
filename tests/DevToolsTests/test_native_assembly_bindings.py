"""Regression contracts for the two v0.6.47 native TypeLoadExceptions.

Verified against the supplied IL2CPP v39 image/type tables:
17021 Jade.GameModel.SpawnData -> Jade.GameModel.dll
11040 Jade.GameLogic.ActionHierarchyNode -> GameDefinitions.dll
"""
from pathlib import Path
import unittest

SRC = Path(__file__).resolve().parents[2] / "src" / "Framework"

class NativeAssemblyBindingTests(unittest.TestCase):
    def test_carryover_spawn_data_uses_game_model(self):
        source = (SRC / "HeroFormPersistence.cs").read_text()
        self.assertIn('Exact(Logic("PieceSpawner"), "SpawnPieceInternal", false, pieceType, Model("SpawnData"), typeof(int))', source)
        self.assertNotIn('Logic("SpawnData")', source)

    def test_movement_hierarchy_preserves_namespace_but_uses_definitions_assembly(self):
        source = (SRC / "EnemyMover.cs").read_text()
        self.assertIn('hierarchyType = Load("GameDefinitions", "Jade.GameLogic.ActionHierarchyNode");', source)
        self.assertNotIn('hierarchyType = Logic("ActionHierarchyNode");', source)
        self.assertIn('hierarchyType.GetConstructor(new[] { typeof(string) })', source)

if __name__ == "__main__":
    unittest.main()
