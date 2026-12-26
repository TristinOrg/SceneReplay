"""Optional Meshy v2 bridge. A dry run is local. Only --submit creates a billable job."""
import argparse
import base64
import json
import os
from pathlib import Path
import re
import sys
import time
from urllib import error, parse, request

API = "https://api.meshy.ai/openapi/v2/"
MAX_FBX = 256 * 1024 * 1024


class NoRedirect(request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        raise ValueError("Unexpected redirect from generation provider")


def fetch(url, payload=None, *, asset=False):
    address = parse.urlsplit(url)
    if asset:
        if address.scheme != "https" or address.netloc != "assets.meshy.ai":
            raise ValueError("Unexpected download origin")
        headers = {}
    else:
        if not url.startswith(API):
            raise ValueError("Unexpected API origin")
        key = os.environ.get("MESHY_API_KEY")
        if not key:
            raise ValueError("Set MESHY_API_KEY for live calls")
        headers = {"Authorization": "Bearer " + key, "Content-Type": "application/json"}
    body = None if payload is None else json.dumps(payload).encode()
    req = request.Request(url, data=body, headers=headers)
    limit = MAX_FBX if asset else 2_000_000
    try:
        with request.build_opener(NoRedirect).open(req, timeout=90) as response:
            data = response.read(limit + 1)
    except error.HTTPError as exc:
        raise ValueError(f"Provider HTTP {exc.code}") from None
    if len(data) > limit:
        raise ValueError("Provider response too large")
    return data if asset else json.loads(data)


def prepare(paths):
    if not 1 <= len(paths) <= 4:
        raise ValueError("Expected one to four PNG or JPEG views, front first")
    views = []
    for path in paths:
        with Path(path).open("rb") as stream:
            data = stream.read(20 * 1024 * 1024 + 1)
        if len(data) > 20 * 1024 * 1024:
            raise ValueError("View exceeds 20 MiB")
        if data.startswith(b"\x89PNG\r\n\x1a\n"):
            mime = "image/png"
        elif data.startswith(b"\xff\xd8\xff"):
            mime = "image/jpeg"
        else:
            raise ValueError("Unrecognized image header")
        views.append(f"data:{mime};base64," + base64.b64encode(data).decode("ascii"))
    return {"image_urls": views, "target_formats": ["fbx"], "should_texture": False}


def collect(task, path, wait):
    if not isinstance(task, str) or not re.fullmatch(r"[A-Za-z0-9_-]{1,128}", task):
        raise ValueError("Invalid task ID")
    if path.suffix.lower() != ".fbx" or path.exists() or not path.parent.is_dir():
        raise ValueError("Select a new .fbx file in an existing directory")
    deadline = time.monotonic() + wait
    while True:
        record = fetch(API + "tasks/" + task)
        state = record["status"]
        if record.get("id", task) != task:
            raise ValueError("Provider returned the wrong task")
        if state == "SUCCEEDED":
            break
        if state not in ("PENDING", "IN_PROGRESS", "QUEUED", "RUNNING"):
            raise ValueError("Generation failed or was canceled")
        if time.monotonic() >= deadline:
            raise TimeoutError(f"Still pending. Resume with --task {task}")
        time.sleep(min(5, max(0, deadline - time.monotonic())))
    data = fetch(record["output"]["model_urls"]["fbx"], asset=True)
    if len(data) < 64 or not data.startswith((b"Kaydara FBX Binary  ", b"; FBX")):
        raise ValueError("Expected an FBX payload")
    with path.open("xb") as out:
        try:
            out.write(data)
            out.flush()
        except OSError:
            out.close()
            path.unlink(missing_ok=True)
            raise
    return path


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--views", nargs="+", type=Path)
    group.add_argument("--task", help="Resume an existing job without submitting a new one")
    parser.add_argument("--submit", action="store_true", help="Upload the photographs and spend provider credits")
    parser.add_argument("--out", type=Path)
    parser.add_argument("--wait", type=int, default=300)
    args = parser.parse_args(argv)
    if not 0 <= args.wait <= 3600 or (args.task and (args.submit or not args.out)):
        parser.error("Use --task with --out, --wait 0 to 3600 and no --submit")
    task = args.task
    if args.views:
        payload = prepare(args.views)
        if not args.submit:
            print(json.dumps({"views": len(args.views), "format": "fbx", "uploaded": False}))
            return
        if args.out and (args.out.suffix.lower() != ".fbx" or args.out.exists() or not args.out.parent.is_dir()):
            parser.error("Supply a new FBX destination before submitting")
        reply = fetch(API + "multi-image-to-3d", payload)
        task = reply.get("id") or reply.get("result")
        if not isinstance(task, str) or not re.fullmatch(r"[A-Za-z0-9_-]{1,128}", task):
            raise ValueError("Missing task ID, check provider dashboard before retrying")
        print(json.dumps({"task": task}), flush=True)
    if args.out:
        path = collect(task, args.out, args.wait)
        print(json.dumps({"file": str(path.resolve()), "unityCommand": ["scene-import-fbx", str(path.resolve())]}))


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError) as exc:
        sys.exit(str(exc))
