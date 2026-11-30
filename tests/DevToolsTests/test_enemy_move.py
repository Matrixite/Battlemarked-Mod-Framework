"""Manual enemy movement was removed in v0.6.50; keep hero relocation only."""
from pathlib import Path
import unittest
SRC = Path(__file__).resolve().parents[2] / "src" / "Framework"

class EnemyMoveRemovalTests(unittest.TestCase):
    def test_manual_map_action_and_queue_removed(self):
        editor = (SRC / "LevelEditor.cs").read_text()
        for token in ("Move on map", "Confirm move", "BeginMapTool(4)", "mapMode == 4",
                      "moveSource", "pendingMove", "MoveCommand", "ValidateMoveTarget", "EnemyMover"):
            self.assertNotIn(token, editor)
        for token in ('"Refresh"', '"Place on map"', '"Remove on map"', "BeginMapTool(1)", "BeginMapTool(2)", "BeginMapTool(3)"):
            self.assertIn(token, editor)

    def test_native_move_only_authorized_original_heroes(self):
        mover = (SRC / "EnemyMover.cs").read_text()
        for token in ("ValidateEnemy(", "EnemyOfPlayers", "bmf-enemy-move", "TryGetLevelEditorContext", "DeveloperModeEnabled", "internal static string Queue("):
            self.assertNotIn(token, mover)
        for token in ("QueueStarting", "QueueCarry", "HeroStartingForms.AuthorizesRelocation",
                      "HeroFormPersistence.AuthorizesRelocation", "TryGetHeroFormsContext", "TryValidateLocalHero",
                      "ValidateStartingDestination", "ForceMovePiece", "pending = null"):
            self.assertIn(token, mover)
        self.assertIn("!string.IsNullOrWhiteSpace(command.StartingKey)", mover)

    def test_hero_movement_lifecycle_preserved(self):
        rules = (SRC / "HouseRules.cs").read_text()
        self.assertIn("EnemyMover.Attach(ctx)", rules)
        self.assertIn("EnemyMover.Stop()", rules)
        self.assertNotIn("EnemyMover.Cancel()", rules)
        self.assertIn("EnemyMover.QueueStarting", (SRC / "HeroStartingForms.cs").read_text())
        self.assertIn("EnemyMover.QueueCarry", (SRC / "HeroFormPersistence.cs").read_text())

if __name__ == "__main__":
    unittest.main()
