import contextlib
import io
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from tools import scenereplay_meshy as client


class MeshyTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.target = Path(folder.name) / "output.fbx"
        self.view = self.target.with_suffix(".png")
        self.view.write_bytes(b"\x89PNG\r\n\x1a\n" + bytes(100))

    @patch.object(client, "fetch")
    def test_local_default(self, fetch):
        with contextlib.redirect_stdout(io.StringIO()) as out:
            client.main(["--views", str(self.view)])
        self.assertFalse(json.loads(out.getvalue())["uploaded"])
        fetch.assert_not_called()
        with self.assertRaises(ValueError):
            client.prepare([self.view] * 5)

    @patch.object(client, "fetch")
    def test_generate_and_collect(self, fetch):
        url = "https://assets.meshy.ai/model.fbx"
        data = (Path(__file__).resolve().parents[2] / "Samples/agent/hybrid-lamp.fbx").read_bytes()
        fetch.side_effect = [{"id": "test"}, {"status": "SUCCEEDED", "output": {"model_urls": {"fbx": url}}}, data]
        with contextlib.redirect_stdout(io.StringIO()):
            client.main(["--views", str(self.view), "--submit", "--out", str(self.target)])
        self.assertEqual(data, self.target.read_bytes())
        self.assertEqual(fetch.call_args_list[0].args[1]["target_formats"], ["fbx"])
        fetch.assert_called_with(url, asset=True)
        with self.assertRaises(ValueError):
            client.collect("test", self.target, 0)

    def test_rejects_unknown_origins(self):
        for url in ("http://assets.meshy.ai/a", "https://x@assets.meshy.ai/a", "https://assets.meshy.ai.example.org"):
            with self.assertRaises(ValueError):
                client.fetch(url, asset=True)

    @patch.object(client, "fetch")
    def test_no_placeholder_on_failure_or_timeout(self, fetch):
        for status, exc in (("PENDING", TimeoutError), ("FAILED", ValueError)):
            fetch.return_value = {"status": status}
            with self.assertRaises(exc):
                client.collect("task", self.target, 0)
            self.assertFalse(self.target.exists())
