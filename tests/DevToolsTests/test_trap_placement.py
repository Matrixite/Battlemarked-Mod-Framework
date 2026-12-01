"""Source contracts for native local-only trap placement."""
from pathlib import Path
import unittest
SRC = Path(__file__).resolve().parents[2] / "src" / "Framework"

class TrapPlacementTests(unittest.TestCase):
    def source(self):
        return (SRC / "LevelEditor.cs").read_text()

    def test_traps_have_separate_catalog_and_selection(self):
        s = self.source()
        for token in ('traps.Clear()', 'showTraps ? traps :', '"Traps"', 'IsTrap', 'ScanTraps(live)'):
            self.assertIn(token, s)
        switch = s[s.index('if (Button(115, 15 + 3 * actionWidth'):s.index('if (snapshot == null)', s.index('if (Button(115, 15 + 3 * actionWidth'))]
        for token in ('selectedEnemy = null', 'selectedTile = null', 'pending = null', 'confirming = false', 'ApplyFilter()'):
            self.assertIn(token, switch)

    def test_registry_is_current_and_eligibility_is_native(self):
        s = self.source()
        section = s[s.index('private static Il2CppObjectBase TrapRegistry'):s.index('private void ScanTraps')]
        for token in ('TryGetLevelEditorPicker', '"boardPresenter"', '"tileEffectPresenters"', '"gameState"', 'context.State.Pointer', '"tileEffectRegistry"',
                      'GetTileEffectDefinition', 'TileEffectExecuteActionDefinitionOnTouch', 'TileEffectExecuteActionDefinitionOnTick',
                      'DealDamageActionDefinition', 'ApplyStatusEffectsActionDefinition', 'get_TileEffectProperties', 'get_TileEffectTypeId'):
            self.assertIn(token, section)

    def test_native_dispatch_revalidates_session_registry_and_tile(self):
        s = self.source()
        section = s[s.index('private void SpawnTrap('):s.index('private void Spawn(')]
        for token in ('VerifiedGame', 'TryGetLevelEditorContext', 'SameSession', 'TryGetLevelEditorPicker', 'RequireMapIdle',
                      'TrapRegistry', 'ValidateTrap', 'TryGetTileEffectsAt', 'RequestSpawnTileEffect', 'CheckedRequest',
                      'get_HasRequestsInQueue', 'LocalNetworkRoom'):
            self.assertLess(section.index(token), section.index('send.Invoke'))
        self.assertEqual(section.count('send.Invoke'), 1)
        self.assertIn('Constructor(messageType, ModelType("IntPoint2D"), ModelType("TileEffectTypeId"))', section)
        self.assertIn('if (command.Enemy.IsTrap) { SpawnTrap(command); return; }', s)
        self.assertNotIn('ApplyTileEffect(', section)

if __name__ == '__main__':
    unittest.main()
