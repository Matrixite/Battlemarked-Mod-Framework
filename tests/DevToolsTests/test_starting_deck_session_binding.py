"""Interop-boundary regression contracts for the fresh campaign state.

The user's BepInEx log showed the constructor hook falling back from the
IL2CPP detour backend. The verified native fresh-campaign delegate calls the
ordinary SetupDependendencies(GameState) method before participating. Tests
guard that path, exact room/state matching and one-time deck application.
"""
from pathlib import Path
import unittest

SOURCE = Path(__file__).resolve().parents[2] / "src" / "Framework" / "StartingDecks.cs"

class StartingDeckSessionTests(unittest.TestCase):
    def test_fresh_state_uses_actual_native_setup_not_constructor_detour(self):
        s = SOURCE.read_text()
        self.assertNotIn('Logic("RequestHandlerSelectHero").GetConstructor', s)
        self.assertIn('Exact(app, "SetupDependendencies", typeof(void), stateType)', s)
        self.assertIn('Patch(setup, prefix: Hook(nameof(CaptureSetupState)))', s)
        capture = s[s.index("private static void CaptureSetupState"):s.index("private static void CaptureStartupCatalog")]
        self.assertIn('SameNative(__instance, freshApp)', capture)
        self.assertIn('SameNative(room, freshRoom)', capture)
        self.assertIn('Cast(__0, stateType)', capture)
        self.assertIn('freshState = state', capture)

    def test_fresh_campaign_scope_requires_exact_app_and_clears_on_resume(self):
        s = SOURCE.read_text()
        clear = s[s.index("private static void ClearCampaign()"):s.index("internal static void Disable()")]
        self.assertIn('freshApp', clear)
        self.assertIn('choices.Clear()', clear)
        self.assertIn('applied.Clear()', clear)
        start = s[s.index("private static void CaptureNewCampaign"):s.index("private static void CaptureStartupCatalog")]
        self.assertIn('freshApp = Cast(__instance, appType)', start)
        self.assertIn('__1 != 1', start)
        self.assertIn('store.List()', start)
        self.assertIn('Patch(resume, prefix: Hook(nameof(ClearCampaign)))', s)
        self.assertIn('Patch(exit, prefix: Hook(nameof(ClearCampaign)))', s)

    def test_native_spawn_rejections_are_visible_in_diagnostics(self):
        s = SOURCE.read_text()
        self.assertIn('TryMatchLocalState', s)
        self.assertIn('recorded hero spawn:', s)
        self.assertIn('saved character identity unavailable', s)
        self.assertIn('no matching saved deck for character', s)
        self.assertIn('first playable board reached', s)
