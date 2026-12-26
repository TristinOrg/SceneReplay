import json
import unittest
from types import SimpleNamespace
from unittest.mock import AsyncMock

from tools.scenereplay_sdk import SceneReplay, SceneReplayError


class SdkTests(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.call = AsyncMock()
        self.sdk = SceneReplay(self.call)

    async def test_capture_envelope_and_compare_text(self):
        self.call.side_effect = [
            {"result": {"success": True, "data": {"reference": {"views": {}}}}},
            SimpleNamespace(isError=False, structuredContent=None, content=[SimpleNamespace(text='{"score":1}')])]
        ref = await self.sdk.capture()
        self.assertEqual((await self.sdk.compare(ref))["score"], 1)
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"])["reference"], {"views": {}})

    async def test_inventory_pins_revision(self):
        self.call.side_effect = [
            dict(revision="v", rows=[{"id": "a"}], next=1, matched=2),
            dict(revision="v", rows=[{"id": "b"}], next=None, matched=2)]
        self.assertEqual([r["id"] async for r in self.sdk.inventory(limit=1, kind="static")], ["a", "b"])
        self.assertEqual(json.loads(self.call.call_args.args[1]["json"]),
                         dict(mode="scene", action="inventory", kind="static", offset=1, limit=1, revision="v"))

    async def test_inventory_stops_on_inconsistency(self):
        for revision, key, cursor in [("v2", "b", None), ("v", "a", None), ("v", "b", 1)]:
            self.call.side_effect = [
                dict(revision="v", rows=[{"id": "a"}], next=1, matched=2),
                dict(revision=revision, rows=[{"id": key}], next=cursor, matched=2)]
            with self.assertRaises(SceneReplayError):
                _ = [r async for r in self.sdk.inventory()]

    async def test_proposal_needs_explicit_apply(self):
        self.call.side_effect = [{"job": "j"}, {"ready": True, "ticket": "t"}, {"changed": 1}]
        session = await self.sdk.start_fit({"views": {}}, maxTrials=2)
        result = await self.sdk.advance(session["job"])
        self.assertEqual(self.call.await_count, 2)
        self.assertEqual((await self.sdk.apply(result))["changed"], 1)
        self.call.assert_awaited_with("scenereplay_apply", {"ticket": "t"})

    async def test_visual_loop_requires_holdout_evidence(self):
        ref = {"views": dict.fromkeys(["front", "top", "iso"], "mask")}
        with self.assertRaises(ValueError):
            await self.sdk.preview_loop(ref, holdout="front")
        self.call.assert_not_awaited()
        self.call.return_value = {"ready": True, "ticket": "abc"}
        with self.assertRaises(SceneReplayError):
            await self.sdk.preview_loop(ref, holdout="iso")
        self.call.return_value["holdout"] = {"view": "iso", "passed": True}
        plan = await self.sdk.preview_loop(ref, holdout="iso", maxRounds=3)
        self.assertEqual(plan["ticket"], "abc")
        payload = json.loads(self.call.call_args.args[1]["json"])
        self.assertEqual(payload, dict(mode="visualLoop", action="preview", reference=ref, holdout="iso", maxRounds=3))
        self.assertEqual(self.call.await_count, 2)

    async def test_visual_rejection_is_returned_without_apply(self):
        self.call.return_value = {"ready": False, "applied": False, "reason": "holdout rejected"}
        proposal = await self.sdk.preview_loop({"views": {}})
        with self.assertRaises(ValueError):
            await self.sdk.apply(proposal)
        self.assertEqual(self.call.await_count, 1)

    async def test_ticket_dispatch(self):
        self.call.return_value = {"applied": True}
        for mode, expected in [("character", {"mode": "character", "action": "apply"}),
                               ("preview", {"mode": "apply"})]:
            await self.sdk.apply({"ticket": "t"}, mode=mode)
            self.assertEqual(json.loads(self.call.call_args.args[1]["json"]), dict(expected, ticket="t"))

    async def test_rejects_unready_and_oversized_requests(self):
        with self.assertRaises(ValueError):
            await self.sdk.apply({"ready": False, "ticket": "t"})
        with self.assertRaises(ValueError):
            await self.sdk.agent("edit", instruction="x"*500000)
        with self.assertRaises(ValueError):
            await self.sdk.agent("vision", span=float("nan"))
        self.call.assert_not_awaited()

    async def test_no_retry_on_ambiguous_write_or_provider_failure(self):
        self.call.side_effect = [TimeoutError(), {"result": {"success": False, "message": "ticket expired"}}]
        with self.assertRaises(TimeoutError):
            await self.sdk.apply({"ticket": "t"})
        self.assertEqual(self.call.await_count, 1)
        with self.assertRaisesRegex(SceneReplayError, "ticket expired"):
            await self.sdk.apply({"ticket": "t"})
        self.assertEqual(self.call.await_count, 2)
