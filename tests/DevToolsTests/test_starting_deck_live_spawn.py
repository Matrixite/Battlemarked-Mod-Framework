"""Regression contracts for the native normal-hero creation coroutine.

v0.6.46's log captured the new campaign and state, but no recorded spawn.
Native IL2CPP disassembly identifies TrySpawnCharacterSheets -> SpawnPieces
iterator -> SpawnPieceInternal. PlayingLevel precedes hero creation.
"""
from pathlib import Path
import unittest

SOURCE = Path(__file__).resolve().parents[2] / "src" / "Framework" / "StartingDecks.cs"

class LiveSpawnTests(unittest.TestCase):
    def setUp(self):
        self.s = SOURCE.read_text()

    def test_exact_native_character_sheet_iterator_is_bound(self):
        for token in ('Logic("SpawnHeroPieceForPlayers")', '"TrySpawnCharacterSheets"',
                      '"get_IsStateChanged"', '"get_Enumerator"', '"SpawnPieces"',
                      '"d__28"', 'Exact(machine, "MoveNext", typeof(bool))',
                      'Hook(nameof(CaptureCharacterSpawn))', 'Hook(nameof(BeginCharacterSpawn))',
                      'Hook(nameof(EndCharacterSpawn))'):
            self.assertIn(token, self.s)

    def test_capture_and_step_scopes_use_exact_live_native_iterator(self):
        capture = self.s[self.s.index('private static void CaptureCharacterSpawn'):self.s.index('private static void BeginCharacterSpawn')]
        for token in ('BeforeFirstBoard(state)', 'get_IsStateChanged', 'get_Enumerator',
                      'SameNative(Get(spawner, "gameState"), state)', 'hostPlayerId', 'playerId', 'spawnTickets'):
            self.assertIn(token, capture)
        step = self.s[self.s.index('private static void BeginCharacterSpawn'):self.s.index('private static StartingDeckCard ReadCard')]
        for token in ('__state = recordingSpawner', 'recordingSpawner = null', 'SameNative(ticket.Iterator, __instance)',
                      'BeforeFirstBoard(state)', 'recordingSpawner = ticket.Spawner', 'recordingSpawner = __state',
                      'spawnTickets.Remove'):
            self.assertIn(token, step)

    def test_playing_level_is_open_until_native_first_turn(self):
        tick = self.s[self.s.index('internal static void Tick()'):self.s.index('private static bool FirstBoard')]
        self.assertIn('ObserveFirstBoard', tick)
        self.assertNotIn('initialClosed = true', tick)
        self.assertIn('get_TurnsHaveStarted', self.s)
        self.assertIn('Logic("AutoStartTurnQueueWhenPlayerPieceExists")', self.s)
        self.assertIn('Hook(nameof(BeforeNativeFirstTurn))', self.s)
        scope = self.s[self.s.index('private static bool BeforeFirstBoard'):self.s.index('private static void BeginRecordedSpawn')]
        self.assertIn('phase == "PlayingLevel"', scope)
        self.assertIn('ObserveFirstBoard', scope)

    def test_native_ticket_cleanup_and_exact_first_board_for_starting_forms(self):
        clear = self.s[self.s.index('private static void ClearCampaign()'):self.s.index('private static void CaptureNewCampaign')]
        self.assertIn('spawnTickets.Clear()', clear)
        self.assertIn('firstBoard', clear)
        first = self.s[self.s.index('private static bool FirstBoard'):self.s.index('private static bool BeforeFirstBoard')]
        self.assertIn('SameNative', first)
        self.assertIn('firstStage', first)
        self.assertNotIn('initialClosed = true', first)

if __name__ == "__main__":
    unittest.main()
