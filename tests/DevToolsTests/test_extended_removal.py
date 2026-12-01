"""Contracts for guarded native tile-effect and editor-placed POI deletion."""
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

    def test_effect_selection_rejects_stacks_and_removal_actions(self):
        s = (SRC / "LevelEditor.cs").read_text()
        for text in ("ValidateTileEffect", "count != 1", "TileEffectExecuteActionDefinitionOnRemoval",
                     "TileEffectGiveAdditionalDataIntegerAsGoldWhenRemoved", "command.Target.IsTrap"):
            self.assertIn(text, s)

    def test_poi_deletion_requires_editor_placement_receipt(self):
        s = (SRC / "LevelEditor.cs").read_text()
        for text in ("RememberPoiPlacement", "ObservePoiPlacement", "ValidatePlacedPoi",
                     "receipt.Context.SameSession", "receipt.Piece.Pointer"):
            self.assertIn(text, s)
        r = (SRC / "ObjectRelocator.cs").read_text()
        self.assertIn("ValidatePlacedPoi", r)
        self.assertIn("ValidatePoiIdentity", r)
