"""Regression contracts for main-menu starter deck editing."""
from pathlib import Path
import unittest

SRC = Path(__file__).resolve().parents[2] / "src" / "Framework"

def read(name):
    return (SRC / name).read_text()

class MainMenuDeckTests(unittest.TestCase):
    def test_startup_assets_registry_is_captured_without_campaign(self):
        decks = read("StartingDecks.cs")
        for token in ('Jade.Application.AppStateLoadingGame', 'get_LoadedAssets', 'get_CardRegistry',
                      'CaptureStartupCatalog', 'set_LoadedAssets', 'CaptureLoadedAssets'):
            self.assertIn(token, decks)
        capture = decks[decks.index("private static void CaptureStartupCatalog") : decks.index("private static bool MatchLocalState")]
        self.assertIn('startupRegistryObserved = true', capture)
        self.assertNotIn('freshRoom', capture)
        self.assertNotIn('Enabled', capture)

    def test_shared_hero_menu_owned_by_house_rules_not_hero_forms(self):
        house = read("HouseRules.cs")
        forms = read("HeroStartingForms.cs")
        self.assertIn("StartingFormMenu.Attach(ctx)", house)
        self.assertIn("StartingFormMenu.Stop()", house)
        self.assertNotIn("StartingFormMenu.Attach", forms)
        self.assertNotIn("StartingFormMenu.Stop", forms)
        menu = read("StartingFormMenu.cs")
        deck_heroes = menu[menu.index("internal static List<HeroStartingForms.Choice> ReadDeckHeroes"):menu.index("private static UObject MenuConfig")]
        self.assertIn("ReadMenu(false)", deck_heroes)

    def test_refresh_retries_without_campaign_and_preserves_current_draft(self):
        s = read("StartingDecks.cs")
        self.assertNotIn("Enter a local campaign, then return", s)
        refresh = s[s.index("private static void Refresh()"):s.index("private static void SelectHero")]
        self.assertIn("nextRefresh", refresh)
        self.assertIn("selected = key", refresh)
        draw = s[s.index("internal static void Draw("):]
        self.assertIn("StartingFormMenu.IsMenuActive", draw)
        self.assertIn("nextRefresh", draw)
        self.assertIn("StartingFormMenu.MenuGeneration", draw)
        self.assertIn("RequestRefresh()", draw)
