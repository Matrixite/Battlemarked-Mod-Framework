"""Interop boundary guards: never enumerate native card collections from Decks.

The Windows game runtime is unavailable in the local test environment. These
source contracts prevent reintroducing the suspect native calls or GUI-time
native scanning; Windows gameplay acceptance must still reproduce the symptom.
"""
import unittest
from pathlib import Path

SOURCE = Path(__file__).resolve().parents[2] / "src" / "Framework" / "StartingDecks.cs"

class DeckCrashGuardTests(unittest.TestCase):
    def test_catalog_never_enumerates_native_registry_collections(self):
        source = SOURCE.read_text()
        for risky in ('"get_CardDefinitions"', '"get_Values"', '"GetEnumerator"', 'ReadDefinitions('):
            self.assertNotIn(risky, source)
        self.assertIn('Resources.FindObjectsOfTypeAll', source)

    def test_gui_queues_native_refresh_instead_of_running_it(self):
        source = SOURCE.read_text()
        draw = source[source.index("internal static void Draw("):]
        self.assertNotIn('Refresh();', draw.replace('RequestRefresh();', ''))
        self.assertIn('RequestRefresh();', draw)
        tick = source[source.index("internal static void Tick()"):source.index("private static bool FirstBoard")]
        self.assertIn('refreshPending', tick)
        self.assertIn('Refresh();', tick)

    def test_refresh_logs_stage_boundaries(self):
        source = SOURCE.read_text()
        refresh = source[source.index("private static void Refresh()"):source.index("private static void SelectHero")]
        for start, action, done in (
                ('"Deck refresh: reading saved heroes"', 'ReadHeroes()', '"Deck refresh: saved heroes="'),
                ('"Deck refresh: scanning loaded card assets"', 'ReadCatalog()', '"Deck refresh: card candidates="')):
            self.assertIn(start, refresh)
            self.assertIn(done, refresh)
            self.assertLess(refresh.index(start), refresh.index(action))
            self.assertLess(refresh.index(action), refresh.index(done))
