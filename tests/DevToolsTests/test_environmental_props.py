"""Advanced editor increment: native registered destructible prop placement."""
from pathlib import Path
import unittest
SRC = Path(__file__).resolve().parents[2] / "src" / "Framework"

class EnvironmentalPropTests(unittest.TestCase):
    def source(self):
        return (SRC / "LevelEditor.cs").read_text()

    def test_native_prop_classification(self):
        s = self.source()
        prop = s[s.index("private static bool ValidateProp"):s.index("private static bool ValidateFormDefinition")]
        for token in ('get_IsProp', 'get_UsesHealth', 'isAttackableProp', 'isNPC', 'isCreature',
                      'isNonAttackableTeamlessProp', 'get_IsDownable', 'get_PlayerControllable',
                      'get_Hp', 'FormFootprint', 'GetPieceDefinition', 'GetDefaultNonPlayerTeam'):
            self.assertIn(token, prop)
        self.assertIn('registered != definition', prop)
        self.assertIn('!= 1', prop)

    def test_category_and_selection_reset(self):
        s = self.source()
        self.assertIn("showProps ? props : enemies", s)
        self.assertIn("props.Clear()", s)
        start = s.index('if (Button(115, 15 + 3 * actionWidth')
        switch = s[start:s.index("if (snapshot == null)", start)]
        for token in ("else showProps = true", "showProps = false; showTraps = true", "selectedEnemy = null", "pending = null", "confirming = false", "ApplyFilter()"):
            self.assertIn(token, switch)

    def test_dispatch_revalidates_both_categories(self):
        s = self.source()
        spawn = s[s.index("private void Spawn("):s.index("private static void RequireMapIdle")]
        for token in ("ValidateProp", "ValidateEnemy", "command.Enemy.IsProp != showProps", "SameSession",
                      "CanSpawnPieceOnPosition", "CheckedRequest", "get_HasRequestsInQueue", "TryGetLevelEditorContext"):
            self.assertLess(spawn.index(token), spawn.index("send.Invoke"))
        self.assertEqual(spawn.count("send.Invoke"), 1)
        self.assertNotIn("SpawnPieces", spawn)

if __name__ == "__main__":
    unittest.main()
