"""Source contracts for registered chest/fountain placement."""
from pathlib import Path
import unittest
SRC = Path(__file__).resolve().parents[2] / "src" / "Framework" / "LevelEditor.cs"

class PoiPlacementTests(unittest.TestCase):
    def test_native_catalogue_is_current_and_restricted(self):
        s = SRC.read_text()
        scan = s[s.index("private static UObject PoiStep("):s.index("private void ScanTraps")]
        for token in ('TryGetLevelEditorPicker', 'context.State.Pointer', 'TryGetScenarioStepDefinition',
                      'LevelScenarioStepDefinition', 'defaultPOISceneElementsPrefab', 'POISceneElement',
                      '"Chest"', '"HealingFountain"', 'GetPieceDefinition', 'GetInteractionDefinition',
                      'SingleUseInteractionDefinition', 'MultipleUseInteractionDefinition',
                      'GetDefaultLootTableTypeId', 'get_NoOverride', 'FormFootprint'):
            self.assertIn(token, scan)
        self.assertNotIn('Resources.FindObjectsOfTypeAll', scan)

    def test_scenario_lookup_closes_the_native_generic_parameter(self):
        # Metadata v39: method 86401 has a one-parameter generic container,
        # constrained to ScenarioStepDefinition; output parameter is T&.
        # A non-generic Require lookup cannot find this method.
        s = SRC.read_text()
        section = s[s.index("private static UObject PoiStep("):s.index("private static bool ValidatePoi(")]
        self.assertIn("IsGenericMethodDefinition", section)
        self.assertIn("GetGenericArguments()", section)
        self.assertIn("MakeGenericMethod(levelType)", section)
        self.assertIn("levelType.MakeByRefType()", section)
        self.assertIn("selectionType", section)
        self.assertIn("ReturnType != typeof(bool)", section)
        self.assertNotIn('Require(campaignType, "TryGetScenarioStepDefinition"', section)

    def test_empty_poi_catalogue_reports_candidate_rejections(self):
        s = SRC.read_text()
        section = s[s.index("private static bool ValidatePoi("):s.index("private void ScanTraps(")]
        for token in ("out string rejection", "POI catalogue", "omitted:", "registered chests/fountains", "mappings inspected"):
            self.assertIn(token, section)

    def test_native_request_has_poi_and_loot(self):
        s = SRC.read_text()
        data = s[s.index("private static object MakeSpawnData"):s.index("internal static object CheckedRequest")]
        for token in ('"isPOI"', '"poiMarkerPosition"', '"lootTableOverride"', 'args[10] = true',
                      'args[19] = poiLoot', 'get_None'):
            self.assertIn(token, data)
        dispatch = s[s.index("private void SpawnPoi("):s.index("private void SpawnTrap(")]
        for token in ('VerifiedGame', 'SameSession', 'RequireMapIdle', 'CanSpawnPieceOnPosition',
                      'TryGetTileEffectsAt', 'ReadPoiCatalog', 'PoiStepPointer', 'CheckedRequest',
                      'RequestSpawnPiece', 'LocalNetworkRoom', 'get_HasRequestsInQueue', 'PoiStep(final',
                      'isPoi: true'):
            self.assertLess(dispatch.index(token), dispatch.index('send.Invoke'))
        self.assertEqual(dispatch.count('send.Invoke'), 1)
        self.assertNotIn('SpawnPieces', dispatch)

    def test_category_is_isolated(self):
        s = SRC.read_text()
        for token in ('pois.Clear()', 'showPois ? pois :', '"Interactables"', 'ScanPois(live)',
                      'if (command.Enemy.IsPoi) { SpawnPoi(command); return; }',
                      'showTraps = false; showProps = false; showPois = true',
                      'if (showPois) { showPois = false;'):
            self.assertIn(token, s)

if __name__ == '__main__':
    unittest.main()
