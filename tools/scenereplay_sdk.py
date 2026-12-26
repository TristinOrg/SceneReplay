"""Async SceneReplay client. Supply a coroutine call(tool_name, arguments).

Accepts MCP CallToolResult, Coplay's JSON envelope or an unwrapped object.
All actions run once. Explicitly discard stale tickets after a Unity edit.
"""
import json


class SceneReplayError(RuntimeError):
    """Request failed, or returned a malformed or stale result."""


class SceneReplay:
    def __init__(self, call):
        self._call = call

    async def _invoke(self, tool, **args):
        result = await self._call("scenereplay_" + tool, args)
        if getattr(result, "isError", False):
            raise SceneReplayError(str(result.content))
        if hasattr(result, "content"):
            result = getattr(result, "structuredContent", None) or json.loads(result.content[0].text)
        for key in ("result", "data", None):
            if not isinstance(result, dict):
                raise SceneReplayError("Expected a structured SceneReplay response")
            if result.get("success") is False or result.get("accepted") is False or result.get("error"):
                raise SceneReplayError(str(result.get("message") or result.get("error") or result))
            if key and key in result:
                result = result[key]
        return result

    async def agent(self, mode, **options):
        payload = json.dumps(dict(mode=mode, **options), ensure_ascii=False, allow_nan=False, separators=(",", ":"))
        if len(payload.encode("utf-16-le")) > 1000000:
            raise ValueError("MCP request exceeds 500000 UTF-16 code units")
        return await self._invoke("agent", json=payload)

    async def inventory(self, *, limit=100, **filters):
        """Iterate rows on one revision. A hierarchy change requires a fresh iteration."""
        if set(filters) - {"name", "kind", "role"} or type(limit) is not int or not 1 <= limit <= 200:
            raise ValueError("Use name, kind, role and a page size from 1 to 200")
        seen = set()
        offset = 0
        revision = None
        while True:
            page = await self.agent("scene", action="inventory", offset=offset, limit=limit, **filters)
            rows = page.get("rows")
            if not isinstance(rows, list) or len(rows) > limit or not page.get("revision"):
                raise SceneReplayError("Malformed inventory page")
            if revision is not None and revision != page["revision"]:
                raise SceneReplayError("Scene changed during iteration")
            revision = filters["revision"] = page["revision"]
            following = page.get("next")
            offset += len(rows)
            if offset > 50000 or (following is not None and (not rows or following != offset)):
                raise SceneReplayError("Invalid page cursor")
            for row in rows:
                key = row.get("id")
                if not key or key in seen:
                    raise SceneReplayError("Missing or repeated part id")
                seen.add(key)
                yield row
            if following is None:
                if len(seen) != page.get("matched"):
                    raise SceneReplayError("Incomplete inventory")
                return

    async def capture(self):
        return (await self.agent("vision", action="capture"))["reference"]

    async def compare(self, reference, *, review=False):
        return await self.agent("vision", action="compare", reference=reference, review=review)

    async def preview_loop(self, reference, *, holdout=None, **options):
        """Replan several edits and return one ticket. A reserved view only judges the result."""
        if holdout is not None:
            views = reference.get("views", {})
            if holdout not in views or len(({"front", "top", "right"} & set(views)) - {holdout}) < 2:
                raise ValueError("Hold out an existing view and keep at least two orthographic views")
            options["holdout"] = holdout
        result = await self.agent("visualLoop", action="preview", reference=reference, **options)
        if result.get("applied") or (result.get("ticket") and not result.get("ready")):
            raise SceneReplayError("Unexpected visual preview state")
        if result.get("ready"):
            check = result.get("holdout", {})
            if not result.get("ticket") or (holdout and (check.get("view") != holdout or not check.get("passed"))):
                raise SceneReplayError("Missing approval ticket or independent verification")
        return result

    async def start_fit(self, reference, **options):
        """Calling this replaces any pending visual job and edit preview in the editor."""
        return await self.agent("autoFit", action="start", reference=reference, **options)

    async def advance(self, job, action="step"):
        if not job or action not in {"step", "finish", "cancel"}:
            raise ValueError("Expected job id and step, finish or cancel")
        return await self.agent("autoFit", action=action, job=job)

    async def apply(self, preview, *, mode="direct"):
        """Consume a ticket once. Use mode=preview or character for their separate stores."""
        ticket = preview.get("ticket")
        if (not isinstance(ticket, str) or not ticket or preview.get("applied")
                or preview.get("accepted") is False or preview.get("ready") is False):
            raise ValueError("A verified, unapplied ticket is required")
        if mode == "direct":
            return await self._invoke("apply", ticket=ticket)
        if mode == "character":
            return await self.agent("character", action="apply", ticket=ticket)
        if mode == "preview":
            return await self.agent("apply", ticket=ticket)
        raise ValueError("Unknown preview type")
