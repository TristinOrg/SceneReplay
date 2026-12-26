import tempfile
import unittest
from pathlib import Path

from tools.test_unity import history_inputs


class HistoryInputsTests(unittest.TestCase):
    def test_requires_a_pair_and_ignores_other_project_files(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            for name in ("001.unity", "001.unity.meta", "Editor.cs"):
                (folder / name).touch()
            with self.assertRaises(ValueError):
                history_inputs(folder)
            (folder / "000.unity").touch()
            self.assertEqual(["000.unity", "001.unity"], [p.name for p in history_inputs(folder)])
