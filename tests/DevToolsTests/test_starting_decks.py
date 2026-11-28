"""Contracts for verified native starting deck integration; game acceptance separate."""
from pathlib import Path
import unittest

SRC = Path(__file__).resolve().parents[2] / "src" / "Framework"
def read(p):
    path = SRC / p
    return path.read_text() if path.exists() else ""

class StartingDeckTests(unittest.TestCase):
    def test_independent_saved_deck_feature_and_editor(self):
        self.assertIn('config.Bind("Menu", "StartingDecksEnabled", false', read("ModMenu.cs"))
        self.assertIn('if (title == "Starting Decks") return startingDecksEnabled;', read("MenuModuleVisibility.cs"))
        self.assertIn('StartingDecks.Draw', read("ModMenu.cs"))
        self.assertIn('StartingDecks.Attach(ctx)', read("HouseRules.cs"))
        self.assertIn('StartingDecks.Stop()', read("HouseRules.cs"))

    def test_native_fresh_room_proof_and_no_resumed_or_later_deck_reset(self):
        s = read("StartingDecks.cs")
        for token in ("StartNewCampaign", "JoinExistingCampaign", "SpawnRecordedPlayerPieces", "SpawnPieceInternal",
                      "IsInMultiplayerContext", "LocalNetworkRoom", "get_NumPlayers", "IsConnected", "IsHost",
                      "TryReadCharacterSheet", "StartingFormStore.CharacterKey", "PlayingLevel", "FirstBoard",
                      "freshRoom", "freshState", "applied.ContainsKey", "isTransformedPiece", "pieceToReplace"):
            self.assertIn(token, s)

    def test_fresh_campaign_mode_is_resolved_by_exact_native_method_signature(self):
        s = read("StartingDecks.cs")
        self.assertNotIn('Model("GameMode")', s)
        for token in ('method.Name == "StartNewCampaign"', 'p[0].ParameterType.IsEnum',
                      'p[0].ParameterType.FullName == "Jade.GameModel.GameMode"',
                      'p[1].ParameterType == typeof(int)', 'Ambiguous fresh campaign binding'):
            self.assertIn(token, s)

    def test_card_shop_catalog_uses_the_registered_campaign_namespace(self):
        s = read("StartingDecks.cs")
        self.assertNotIn('Definition("CampaignRegistry")', s)
        self.assertIn('Load("GameDefinitions", "Jade.GameDefinitions.Campaign.CampaignRegistry")', s)

    def test_staged_hand_only_with_backpack_preserved(self):
        s = read("StartingDecks.cs")
        for token in ('GetCardDefinition', 'developerCard', 'GenerateNewCardInstanceId', 'TryAdd',
                      'get_Backpack', 'get_cards', 'inventorySetter.Invoke', 'staged', 'capacityStat'):
            self.assertIn(token, s)
        self.assertNotIn('TryRemoveCard', s)
        self.assertNotIn('SetCapacityStat', s)

    def test_saved_per_character_order_repeats_and_validation(self):
        s = read("StartingDeckStore.cs")
        for token in ('CharacterKey', 'MaxCards', 'MaxEntries', 'JsonSerializer', 'File.Move', 'CardId', 'CardGuid'):
            self.assertIn(token, s)

    def test_catalog_available_without_hero_forms_and_starting_form_only_override(self):
        s = read("StartingDecks.cs")
        self.assertIn('StartingFormMenu.ReadDeckHeroes', s)
        self.assertIn('FindObjectsOfTypeAll', s)
        self.assertIn('get_CardDefinitions', s)
        self.assertIn('StartingDecks.TryGetStartingOverride', read("HeroFormCards.cs"))
        self.assertIn('command.StartingKey', read("HeroForms.cs"))
        self.assertIn('IsMenuActive', read("StartingFormMenu.cs"))

if __name__ == "__main__":
    unittest.main()
