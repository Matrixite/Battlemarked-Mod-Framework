"""Contracts for guarded native tile-effect and registered chest/fountain deletion."""
from pathlib import Path
import unittest

SRC = Path(__file__).resolve().parents[2] / "src" / "Framework"

class ExtendedRemovalTests(unittest.TestCase):
    def test_trap_removal_uses_the_native_single_effect_coroutine(self):
        s = (SRC / "ObjectRelocator.cs").read_text()
        for text in ("QueueTrapDelete", "RemoveSingleTileEffectWithDelay", "SpawnTileEffect",
                     "tileEffectRemovalHelper", "ValidateTileEffect", "TileEffectRemovalContext"):
            self.assertIn(text, s)
        self.assertEqual(s.count("send.Invoke"), 1)

    def test_effect_removal_does_not_reject_native_removal_actions(self):
        s = (SRC / "LevelEditor.cs").read_text()
        method = s[s.index("internal static (Il2CppObjectBase Effect, string Key, UObject Definition) ValidateTileEffect("):
                   s.index("internal static string ValidatePoiIdentity(")]
        self.assertIn("count != 1", method)
        self.assertNotIn("protected from no-damage deletion", method)
        self.assertNotIn("TileEffectExecuteActionDefinitionOnRemoval", method)

    def test_removal_actions_are_suppressed_for_the_exact_editor_coroutine(self):
        r = (SRC / "ObjectRelocator.cs").read_text()
        for text in ("_ExecuteOnRemovalActions_d__16", "SuppressEditorRemovalActions", "rootRemovalHierarchy",
                     "scope.Hierarchy", "scope.Effect", "scope.Helper", "scope.Board", "__result = false"):
            self.assertIn(text, r)
        self.assertIn("prefix: Hook(nameof(SuppressEditorRemovalActions))", r)

    def test_poi_deletion_matches_native_catalog_not_placement_receipt(self):
        s = (SRC / "LevelEditor.cs").read_text()
        self.assertNotIn("pendingPoiReceipt", s)
        self.assertNotIn("placedPois", s)
        for text in ("ValidateRemovablePoi", "ReadPoiCatalog(live, null)", "candidate.Definition.Pointer",
                     'kindName != "Chest" && kindName != "HealingFountain"'):
            self.assertIn(text, s)
        r = (SRC / "ObjectRelocator.cs").read_text()
        self.assertIn("ValidateRemovablePoi", r)
        self.assertIn("ValidatePoiIdentity", r)
