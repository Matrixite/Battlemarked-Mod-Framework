"""Source regression contracts for the v0.6.48 runtime failures."""
from pathlib import Path
import unittest
SRC = Path(__file__).resolve().parents[2] / "src" / "Framework"

class FormRuntimeGeometryTests(unittest.TestCase):
    def source(self, name):
        return (SRC / name).read_text()

    def test_move_reads_native_center_not_tile_rect_xy(self):
        for file in ("EnemyMover.cs", "HeroStartingForms.cs", "StartingFormRelocation.cs"):
            source = self.source(file)
            self.assertNotIn('"gridPos"', source)
            self.assertIn("HeroForms.PieceCenter(", source)
        self.assertIn('Exact(Model("Piece"), "get_Center", false, Model("IntPoint2D"))', self.source("HeroForms.cs"))

    def test_transform_uses_non_null_typed_completion_action(self):
        source = self.source("HeroForms.cs")
        for token in ("TransformCallback()", "managedTransformCallback", "nativeTransformCallback",
                      "ConvertDelegate", "Delegate.CreateDelegate", "true, true, completion"):
            self.assertIn(token, source)
        self.assertNotIn('true, true, null })', source)
        handler = source[source.index("private static bool HandleCommand"):]
        self.assertLess(handler.index("TransformCallback()"), handler.index("HeroFormCards.Arm"))

    def test_automatic_forms_preflight_authoritative_board(self):
        for name in ("HeroStartingForms.cs", "HeroFormPersistence.cs"):
            source = self.source(name)
            self.assertIn("HeroForms.ResolveAutomaticSource", source)
            self.assertIn("HeroForms.ValidateFormFit(nativeBoard, nativePiece", source)
            self.assertIn("StartingFormRelocation.TryFind(nativeBoard, nativePiece", source)
        mover = self.source("EnemyMover.cs")
        self.assertIn("ValidateStartingDestination(nativeBoard, nativePiece, command)", mover)
        self.assertIn("ValidateStartingDestination(board, piece, command)", mover)

    def test_carry_moves_are_separately_authorized_once_and_wait_for_arrival(self):
        source = self.source("HeroFormPersistence.cs")
        for token in ("AuthorizesRelocation", "MoveAttempted", "MoveToken", "MoveStage", "MoveExpires",
                      "EnemyMover.QueueCarry", "hero reached relocation destination", "MatchesCharacter(form, state, piece)"):
            self.assertIn(token, source)
        mover = self.source("EnemyMover.cs")
        self.assertIn("HeroFormPersistence.AuthorizesRelocation", mover)
        self.assertIn("HeroStartingForms.AuthorizesRelocation", mover)
        self.assertIn("HeroStartingForms.PreferStartingForm", mover)
        self.assertIn("CancelCarry()", mover)
        self.assertIn("CancelStarting()", mover)

if __name__ == "__main__":
    unittest.main()
