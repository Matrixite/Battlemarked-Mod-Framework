"""External editor bridge contracts; browser rules have executable Node tests."""
from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]
class ExternalEditorTests(unittest.TestCase):
    def test_snapshot_is_read_only_and_embedded(self):
        source=(ROOT/'src/Framework/ExternalLevelEditor.cs').read_text()
        for token in ('bmf-level-plan','JsonSerializer','GetManifestResourceStream','CreateNew','BMF-LevelEditor'):
            self.assertIn(token,source)
        for forbidden in ('SetTileFlag','RequestSpawnPiece','ForceMovePiece','Deserialize'):
            self.assertNotIn(forbidden,source)
        level=(ROOT/'src/Framework/LevelEditor.cs').read_text()
        for token in ('Export board','ExportExternalBoard','exportExternalRequested','SameSession','RequireMapIdle','ExternalLevelEditor.Export'):
            self.assertIn(token,level)
        self.assertIn('BMF.LevelEditor.html',(ROOT/'src/Framework/Battlemarked.ModFramework.csproj').read_text())
    def test_editor_is_offline(self):
        text=(ROOT/'tools/LevelEditor/index.html').read_text()
        self.assertIn('bmf-level-plan',text)
        self.assertNotIn('<script src=',text)
        self.assertNotIn('fetch(',text)
        self.assertNotIn('https://',text)
