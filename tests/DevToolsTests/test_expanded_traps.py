"""Native trap/effect catalogue expansion; the v0.6.53 write path stays guarded."""
from pathlib import Path
import unittest
SRC = Path(__file__).resolve().parents[2] / "src" / "Framework"

class ExpandedTrapTests(unittest.TestCase):
    def source(self):
        return (SRC / "LevelEditor.cs").read_text()

    def test_catalogue_includes_native_terrain_and_reactive_effects(self):
        s = self.source()
        v = s[s.index('private static bool ValidateTrap'):s.index('private void ScanTraps')]
        for token in ('get_PenaltyType', 'NotHarmful', 'get_BlocksVision',
                      'TileEffectPropagatesOnTick', 'TileEffectRemovedByTouch',
                      'TileEffectExecuteActionDefinitionOnRemoval', 'TileEffectExecuteActionDefinitionOnDamageTaken',
                      'TileEffectExecuteActionDefinitionOnDamageDealt', 'get_ActionDefinition',
                      'SequentialActionDefinition', 'GetTileEffectDefinition'):
            self.assertIn(token, v)
        self.assertIn('return labels.Count > 0', v)

    def test_special_ids_and_gold_rules_excluded(self):
        s = self.source()
        v = s[s.index('private static bool ValidateTrap'):s.index('private void ScanTraps')]
        for token in ('"Gold"', '"AbilityTelegraph"', 'TileEffectGiveAdditionalDataIntegerAsGoldWhenRemoved'):
            self.assertIn(token, v)

    def test_live_registry_catalogue_and_fallback(self):
        s = self.source()
        scan = s[s.index('private void ScanTraps'):s.index('private static bool TryGetTileEffectsAt')]
        for token in ('TrapRegistry(context)', '"tileEffectDefinitions"', 'Resources.FindObjectsOfTypeAll',
                      'ValidateTrap', 'ScanLimit', 'trapRegistryPointer', 'BMF level editor trap catalogue'):
            self.assertIn(token, scan)
        self.assertIn('registry.Pointer', scan)
        self.assertIn('kind', scan)
        self.assertNotIn('RequestDebugStartEncounter', s)

if __name__ == '__main__':
    unittest.main()
