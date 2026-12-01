"""Native boundary contracts; game-side execution needs the Windows game."""
from pathlib import Path
import unittest

SRC = Path(__file__).resolve().parents[2] / "src" / "Framework"

class ObjectEditorTests(unittest.TestCase):
    def test_object_selection_and_confirmation_are_separate_from_hero_and_enemy_tools(self):
        s = (SRC / "LevelEditor.cs").read_text()
        for token in ('"Edit objects"', 'BeginMapTool(5)', 'objectTarget', 'objectDestination',
                      '"Confirm relocation"', '"Remove selected prop (damage)"', 'ObjectRelocator.Queue'):
            self.assertIn(token, s)
        self.assertIn('ObjectRelocator.Cancel()', s)
        self.assertIn('ValidateEditableProp', s)

    def test_prop_validation_rejects_protected_and_multitile_pieces(self):
        s = (SRC / "LevelEditor.cs").read_text()
        start = s.find('internal static string ValidateEditableProp')
        self.assertGreaterEqual(start, 0)
        block = s[start:s.index('private static object PhysicalDamageId', start)]
        for token in ('isPlayerControlled', 'isDownable', 'isPOI', 'isCreatureNonNpc',
                      'isAttackableProp', 'GetPieceTileSize', 'ValidateProp', 'GetPieceDefinition',
                      'PieceCenter', 'IsDead', 'ownerId', 'get_None'):
            self.assertIn(token, block)

    def test_relocation_uses_single_native_request_and_revalidates_live_and_authoritative_boards(self):
        file = SRC / "ObjectRelocator.cs"
        self.assertTrue(file.is_file())
        s = file.read_text()
        for token in ('TryGetLevelEditorContext', 'SameSession', 'ValidateEditableProp',
                      'ValidateObjectDestination', 'MatchesStage', 'ForceMovePiece',
                      'TeleportDirectly', 'DoNotCorrect', 'CheckedRequest',
                      'get_HasRequestsInQueue', 'pending = null', 'DeveloperModeEnabled',
                      'RequestDebugCommand', 'bmf-object-relocate-', 'Object editor'):
            self.assertIn(token, s)
        self.assertEqual(s.count('send.Invoke'), 1)
        self.assertNotIn('Destroy(', s)
        self.assertNotIn('SpawnPiece(', s)
        rules = (SRC / 'HouseRules.cs').read_text()
        self.assertIn('ObjectRelocator.Attach(ctx)', rules)
        self.assertIn('ObjectRelocator.Stop()', rules)
