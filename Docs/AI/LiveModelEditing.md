# Editing a selected Unity model with an agent

Use Edit Mode in Unity 2022.3.62f3 with Unity MCP connected to this checkout. Select the model root in a loaded scene. Run the commands from the repository root. Pass `--instance <name@id>` before the command when multiple editors are connected. The CLI uses the existing file bridge and the SceneReplay automation menu. Run one request at a time.

## Find the part

```sh
python tools/scenereplay.py scene-query --filter arm --limit 16 --offset 0
```

The filter matches names or IDs without case sensitivity. Read `total` and page forward using the offset. The maximum page size is 100. Each result contains a parent ID, local transform, world position and active state. Mesh renderers also expose world-space bounds. A group has no aggregate bounds.

Use the returned ID exactly. SceneReplay bindings have stable IDs. Ordinary scene objects have temporary `unity:<instance-id>` identifiers. Query again after scene reloads. Mirrored instances are separate targets in this live view.

## Preview the change

Save the following as `edit.json`, substituting an ID from the query.

```json
{
  "schema": "scenereplay.patch/1.0",
  "operations": [
    {"kind": "updateNode", "nodeId": "sample.arm", "update": {"name": "Forearm"}}
  ]
}
```

```sh
python tools/scenereplay.py scene-preview edit.json
```

Review the selected root, before/after values, affected transform count and ticket. Supply one update per target and 1–64 updates per preview. To move a part, copy its complete `transform` from the query, change the intended components and pass it under `update.transform`. Include position, eulerAngles and scale, each with numeric x, y and z. Omit transform for a rename to preserve local adjustments.

## Apply and verify

```sh
python tools/scenereplay.py scene-apply <ticket>
python tools/scenereplay.py scene-query --filter Forearm
```

Replace the placeholder with the actual ticket. A new preview invalidates the previous ticket. The selection must match at apply time. A modified target field, missing target or changed direct parent aborts the operation before any writes. Query again and review a fresh preview if this happens. A ticket is consumed when execution starts, even on conflict.

The operation creates one native Unity Undo group and records prefab instance overrides. Scene and prefab files are never saved automatically. These are scene-instance edits. They do not rewrite the portable definition, update embedded source metadata or regenerate geometry. Use the document patch and compilation APIs for structural edits. See the regeneration rules below.

## Resource and validation boundaries

- Core defaults to 4,096 authored nodes, depth 64, 262,144 authored points and 8,192 expanded instances. Mirror IDs must be unique.
- Unity model generation defaults to 4,000,000 mesh vertices per model. Set `maximumMilliseconds` on `UnityShapeModelGenerator` to opt into a deadline. Checks occur between node operations and after appearance completion. A custom generator can finish its current call before cancellation. Vertex counts are charged after individual meshes are created.
- The shared FIFO cache retains up to 512 generated mesh and palette entries. `UnityResourceCache.CountReferences` scans loaded renderer, mesh filter and mesh collider references on demand. Eviction drops cache ownership. Unity reclaims unreferenced native assets on its normal unload cycle. Capacity limits entries, not bytes.
- Three.js name and transform patches with unchanged options write only dirty instances. Structural edits still build a candidate hierarchy and reuse matching geometry and materials. Core patching still validates and clones the document.

## Repeatable checks

To compare the saved-part checks across scene revisions, export successive versions of **one scene**
into a local folder with ordered names such as `000.unity`, `001.unity`. Use trusted local snapshots.

```sh
python tools/test_unity.py --editor <Unity.exe> --scene-history <snapshot-folder>
```

The optional trial imports each file under the same temporary scene path. Project scripts and external
assets stay out of the test project. The console reports aggregate decisions for consecutive versions,
including excluded source observations. Keep test logs private as Unity import warnings can contain asset
names. Only the same-root continuity of built-in readable primitive meshes with supported collision shapes
is scored. An accepted reference does not establish that the edit still makes sense for the user.
Use `--agent-smoke` to run the paired implementation tests without supplying any project files.

To replay a fixed pair of delayed script edits on one local snapshot, run

```sh
python tools/test_unity.py --editor <Unity.exe> --field-scene <scene.unity>
```

The [runner](../../tools/fixtures/FieldTrial.cs) reopens the copy for each case. It picks the first eligible
readable built-in Cube by local object ID, accepting Box, Sphere, Capsule or no colliders. Use a trusted scene
whose target does not require external dependencies. A missing target fails the run. Both implementations get
the same isolated callback and the same bottom-anchored 20% height goal. The runner checks the result,
the original geometry, other references, stale retries and the previous user Undo.
`FIELD_RESULT.ms` measures capture, preparation and the first apply attempt when available. It excludes
scene loading and scoring, and includes first-call initialization. `FIELD_SUMMARY` separates script rejection,
review before preparation, stale application and successful writes. These are scripted scenarios. No reviewer
is contacted. Reusing the frozen scripts cannot reproduce their original authoring times. For a new comparison,
time independent authors from brief access to source delivery, count changed requirements separately from
failed submissions and log actual review sessions only with participant consent.

```sh
python .github/scripts/validate_repository.py
python -m unittest discover -s tools/tests
python tools/test_unity.py --editor "<path-to-Unity-executable>"
```

The Unity runner copies the four packages into a temporary project. It rejects missing suites, skipped cases and failed tests. XML and logs are retained under `Library/SceneReplayTests`. The 2,001-node benchmark reports 20 reversible document patches after warm-up. Compare repeated runs on the same host. It does not measure rendering or network round trips.

## Regeneration protection

New UnityShapeModel bindings serialize their original name, local position, rotation, scale and active state. Save the scene or prefab as usual to persist those edits. UnityShapeModelGenerator.Regenerate compares the saved baseline, current scene values and the incoming definition per stable ID. Changes to separate fields merge. Competing edits to one field, a missing baseline, changed hierarchy, extra unbound children or removal of an edited target abort replacement. Resolve the reported conflict in the old model or source and retry. A position or scale vector counts as one field.

This protection applies to generated models. It does not transfer arbitrary components, materials, scripts, object references or metadata to replacements. For existing prefabs with custom components, use live edits or the prefab compiler with source metadata and keep the original asset.

## Spatial comparison

Run `python tools/scenereplay.py scene-relate arm torso --tolerance 0.001` with two IDs from the same selection. The result describes the first part relative to the second. It uses world-axis-aligned renderer bounds including descendants. Right, above and front mean +X, +Y and +Z. Distance is the shortest gap between boxes in Unity units. Vertical clearance compares the first bottom to the second top. Adjacent means the boxes meet within tolerance without deep overlap. Containment is inclusive. An overlapping box is a candidate for inspection, not proof of mesh intersection.

## Semantic batch selection

Run `python tools/scenereplay.py scene-select selector.json`. For example, use the following to preview raising all roof-colored tiles by 0.2 local units and scaling their local Y by 15 percent.

```json
{"where":{"colorRole":"roof","name":"tile"},"edit":{"translate":[0,0.2,0],"scaleBy":[1,1.15,1]}}
```

Omit edit to list up to 100 matches and the full count. Predicates combine with AND. Name is a case-insensitive substring. ID prefix uses `idPrefix`. Exact matches are available for `tag` (Unity tag), `material` (shared material name), `shapeType`, `rigRole` and `colorRole`. The last three are serialized on newly generated bindings and returned by scene-query. A mirrored instance inherits the authored shape and palette, while rig roles use explicit IDs. The edit requires 1–64 matches and rejects nested targets. Use scene-apply with the returned ticket to commit the entire preview as one Undo group.

## Quality checks and support repair

Run `python tools/scenereplay.py scene-quality --ground-y 0 --tolerance 0.001 --max-aspect 20` to inspect the selected subtree. It checks up to 1,024 active enabled renderers and returns the first 100 findings plus a total count. It uses world-space renderer boxes and assumes Y is up. A positive gap means the bottom sits above the highest horizontal support or ground. Review intentional suspension, thin parts, and intersecting or rotated shapes manually. Geometry outside the selected hierarchy is not considered.

Add `--repair --max-correction 0.25` to propose vertical corrections in Unity units. Only independent leaf mesh renderers with a small gap or ground penetration qualify. The check excludes overlaps, extreme aspect ratios, degenerate boxes, supports in contact with other parts and moves that would create an overlap. A changed bounds snapshot blocks application. Inspect `preview.changes`, run `scene-apply` with `preview.ticket`, then repeat the check with the same ground and tolerance. Use native Undo to revert the whole batch. If more than 64 corrections qualify, inspect a smaller subtree.

## Local geometry edits

Use `python tools/scenereplay.py scene-geometry geometry.json` on a model generated with geometry bindings. Send `{"nodeId":"roof"}` to inspect current inputs, numeric defaults and ranges. To edit a tapered roof, use the following request.

```json
{"edits":[{"nodeId":"roof","parameters":{"topWidth":0.4,"bottomDepth":1.25}}]}
```

Numeric fields merge with existing parameters. Arrays replace the complete profile, path, profileSections or profileCageSections. Changing type clears incompatible geometry inputs. Supply all required sections for the new type. All eleven Low Poly types use their registered compiler. For example, convert a primitive to a triangular extruded section with this request.

```json
{"edits":[{"nodeId":"roof","type":"lowpoly/extruded-profile","profile":[{"x":-1,"y":0},{"x":1,"y":0},{"x":0,"y":0.6}],"parameters":{"profileDepth":2}}]}
```

Inspect the vertex counts, triangles, local size and instance count before using scene-apply. Edits affect all mirrors of one source and are limited to 64 distinct sources. The transaction swaps MeshFilter references and matching MeshColliders. It preserves the object, material and transforms. Primitive colliders, custom collision shapes and external asset files are untouched. Save a version before changing complex assets. A competing incoming geometry change blocks regeneration. Older bindings without geometry inputs need a new generation from their source definition.

## Check a compiled mesh script

Use `UnityScriptEdit` from an Editor assembly referencing `SceneReplay.Unity.Editor` and Newtonsoft.Json.
This C# entry point accepts a trusted, synchronous function operating only on the supplied object.
For example, pass your own existing `Func<GameObject, bool> stretchByTwentyPercent`.
A [test fixture](../../tools/fixtures/DirectStretch.cs) demonstrates the callback signature.
The caller declares the expected geometry independently and reviews the returned JSON before applying.

```csharp
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEngine;

// Inside your Editor command, store selection and preview for review.
var focus = new JObject { ["role"] = "support" };
string preview = UnityScriptEdit.Preview(selection, focus, stretchByTwentyPercent,
    UnityScriptEdit.Stretch(1, 1.2f));
Debug.Log(preview);

// Only after accepting the reported target, sizes and vertex counts
UnityEditPreview.Apply(selection, (string)JObject.Parse(preview)["ticket"]);
```

A single-target script can also pass `refitBox: true` as the fifth argument to `Preview` when the task
explicitly requires a fitted solid BoxCollider to follow the edited mesh. The default preserves that box.
Review `changes[0].box.beforeCenter`, `afterCenter` and the mesh sizes. The original center and size must
exactly match the local mesh bounds. Missing, disabled, trigger, custom or multiple primitive shapes cause
an `ArgumentException` with `ParamName == "refitBox"` before the callback. Ask for review in that case.
A linked MeshCollider may coexist with the box. Applying the ticket rechecks the target and groups the mesh
and collider writes in the same Undo. Batch previews keep the existing primitive shapes.

For a delayed edit, pass the saved evidence to the preview. Resolving a bookmark and passing only the resulting ID loses the historical checks if the object changes between those steps.

```csharp
// Start from a saved, clean scene. Keep this JSON in the calling tool.
var record = UnitySceneFleet.Run(selection, new JObject {
    ["action"] = "bookmark", ["nodeId"] = "unity:" + part.GetInstanceID()
})["bookmark"].ToString();  // part is the selected Transform

// In a later session, after opening the same scene and selecting the same root
var focus = new JObject { ["bookmark"] = JObject.Parse(record) };
string preview = UnityScriptEdit.Preview(selection, focus, stretchByTwentyPercent,
    UnityScriptEdit.Stretch(1, 1.2f));
```

Version 2 checks scene identity, mesh content, the effective frame inside the root including its scale,
and directly attached 3D collision shapes. It checks Box, Sphere and Capsule dimensions and MeshCollider
geometry, along with enabled and trigger flags. Moving the assembly rigidly is allowed. Physics materials,
joint behavior, custom scripts and gameplay outcomes need separate checks. A `legacy` refusal means the
record lacks this evidence. Review the target before saving a new bookmark. A single bookmarked script
checks the target subtree and revalidates its bookmark when applying. Use a batch with a combined
check when other parts affect acceptance.

- Pass `null` for a single static MeshFilter, a current node ID for a known part, or a unique explicitly annotated role on a bound root. Mark each asset once. A wrong but unique label can still select the wrong part.
- `Stretch` fixes the low end of a local axis. `Radius` scales the two other axes around the bounds center. Axis indices are 0 for X, 1 for Y and 2 for Z. A custom `(bounds, point) => expectedPoint` can pin a region by returning its input. Tolerances are relative to each axis extent.
- The callback receives an isolated identity-transform proxy with a private readable mesh and at most one linked MeshCollider. Use local coordinates. Register any new mesh with Unity Undo. Keep the same vertex order, triangles, colors and UVs. The adapter replays only checked positions, normals and tangents onto a fresh source copy. The callback runs once per target.
- `UnityScriptEdit.PreviewBatch(selection, instances, focus, script, intent, check)` uses disjoint instances under one selection. The optional read-only `Func<bool>` checks the combined scene after all writes. False or an exception rolls back the group. Apply a successful batch with the same single-use ticket API. Use one native Undo to restore it.
- Tickets expire on a new preview or domain reload. After an edit, save and refresh the part bookmark before resuming. Validate the returned geometry and pose. Bookmarks cannot prove a role label was correct.
- No code is compiled or downloaded by this API. Keep callbacks away from global scene objects, assets, selection, external files and Undo history controls. The proxy cannot sandbox C# side effects. Trial Undo operations may clear prior redo history. Review shading and materials separately.

## Bounded model context

`python tools/scenereplay.py scene-context --focus house --filter roof --depth 4 --budget 4096` returns compact rows for matching IDs, names, shape types, palette roles and rig roles. The default is the whole selection through depth 64. Depth zero means only the focus. The JSON payload budget is 512–65,536 UTF-8 bytes. Follow the returned next offset with the same filter and unchanged scene until it is null. No partial rows are emitted. Raise the budget if a single row cannot fit.

Use this view to identify parts. It omits Euler angles and renderer bounds and rounds local positions and scales to four decimals. Fetch the exact transform with scene-query before editing.

## Local checkpoints across sessions

With a generated model selected, run `python tools/scenereplay.py scene-save --label "Before roof redesign"` to create an immutable checkpoint. Run `scene-history --limit 20` to list version IDs, then `scene-restore <revision>` to preview a rollback. Apply the returned ticket with scene-apply. Both mesh and scene field changes share one native Undo group.

Checkpoints live in the project-local, Git-ignored UserSettings/SceneReplayHistory folder. Back up this directory to retain history across machines or clean checkouts. Checkpoints match by stable root and binding hierarchy. Models sharing the same root and binding IDs can share revisions, so check the preview. The snapshot covers names, local transforms, active flags and source geometry. It does not capture arbitrary Unity components, textures, materials or changes in topology of the object hierarchy. Incompatible hierarchies and restores with more than 64 changed geometry sources are rejected. Scene and prefab files remain unsaved until the author saves them.

## Infer and refit an assembly

1. Before resizing parts, run `python tools/scenereplay.py scene-assembly --tolerance 0.001 -o links.json`. Review the inferred face contacts. Remove intentional near misses from the file.
2. Resize the parts. Run `python tools/scenereplay.py scene-fit links.json --anchor base --max-correction 1`, substituting a connected ID. The result returns one fixed part per connected component. Without an anchor the lowest part wins, with ID as a tie breaker.
3. Review the translations and apply the preview ticket. A second fit should return zero moves. Use native Undo for the entire fit.

World-axis-aligned boxes describe face contact on X, Y or Z. Offsets preserve in-plane center spacing while allowing the face distance to follow resized extents. Support points from lower to upper, side contacts from negative to positive. These are editable geometric hypotheses, not mesh proofs or physics joints. The solver is explicit, never a per-frame driver. It rejects inconsistent cycles, missing contacts, nested renderer movement, new overlaps, excessive shifts and stale previews. Limits are 512 active mesh renderers, 1,024 contacts and 64 moves. Generated stable IDs can be reused across sessions. Temporary Unity IDs cannot.

## Atomic resize and assembly fit

Add an optional fit object to scene-geometry to infer the current contacts first. The solver projects the replacement meshes into world space and stages all required translations alongside the geometry changes.

```json
{"edits":[{"nodeId":"base","parameters":{"topWidth":1.4}}],"fit":{"anchor":"base","tolerance":0.001,"maxCorrection":1}}
```

The anchor must belong to a contact. Review the inferred contact count and moves. Applying the ticket checks all active mesh bounds against the prediction. A failed verification rolls the group back. An empty fit object uses default anchors and limits. Omit fit for independent edits.

## Create an editable instance and export its current state

In a regular Unity scene in Edit Mode, use `python tools/scenereplay.py scene-create Samples/three-consumer/examples/japanese-town.json`. This adds one generated model, selects it and records a creation Undo group. Use scene-context to inspect it. No scene or mesh asset is saved automatically.

Run `python tools/scenereplay.py scene-export edited-town.glb` to export the selected hierarchy with its actual geometry and transforms, then `python tools/scenereplay.py validate-glb edited-town.glb`. The destination must be new. GLB is a delivery format. Keep the original definition and a local checkpoint for further edits. Persist transient meshes through the Unity asset store before saving a standalone prefab.

## Full isolated workflow check

Run `python tools/test_unity.py --editor "<Unity executable>" --agent-smoke`. After the normal EditMode suite, two separate Editor processes use the real menu and file bridge in a temporary project. They create the town from JSON, query one roof, change its type and name, save a checkpoint, restore it in the next process, export a GLB and exercise Undo. The Python reader checks the exported roof ID, name and width. The run directory retains the GLB and logs. This test does not require a running MCP server or test its network connection.

## Sparse profile and path changes

Read selected numbers with `{"nodeId":"roof","coordinates":["/profile/2/y","/profile/1/x"]}`. To move a single point, use `{"edits":[{"nodeId":"roof","coordinates":{"/profile/2/y":2.75}}]}`. Both use scene-geometry. The preview returns just the requested values and mesh statistics. Paths are zero-based and must exist. Other examples include /path/1/z, /profileSections/0/scale/x and /profileCageSections/1/profile/2/y. Each source supports up to 64 coordinate changes per request. Change topology or numeric parameters in a separate step.

## Adopting Unity objects, Prefabs and FBX

Use `scene-bind` with a scene hierarchy selected. To instantiate a linked model from the project, select its asset or run `scene-bind --asset Assets/Models/Chair.fbx`. Repeating scene-bind on the selected instance refreshes the map. Save the scene to retain local IDs. Source-linked nodes use GUID and file ID where unique. Unlinked or repeated references use serialized per-instance IDs. A reimport that changes source IDs may require new checkpoints.

The binding preserves components, mesh references and prefab links. scene-query reports materials and vertex counts. Use scene-preview for names and transforms, scene-save and scene-restore for local checkpoints, and scene-unbind to remove the added binding only. Binding does not infer a procedural mesh recipe. Regeneration is blocked for imported objects. Static GLB export refuses skinned models to prevent a partial export. No importer settings or source models are rewritten.

## Recognizing parts

Use `scene-recognize --limit 50` on the selection, then pass e.g. `{"where":{"role":"furniture.leg"}}` to scene-select. The report includes each ID, candidate role and evidence. Rig and palette metadata take priority. Other hints include English and Chinese names, parent names, shared material names and simple furniture proportions. These rules classify existing transforms, not individual regions of a combined mesh. Review ambiguous matches before editing. A missing cue yields unknown.

## Mesh contact audit

Run `scene-contacts --tolerance 0.00001` or add `--focus ID` for pairs touching one mesh. Active static meshes and baked skinned poses are tested in world coordinates. A bounds pass rejects distant pairs. The narrow pass uses separating axes on nondegenerate triangle pairs, including coplanar edges. Samples are zero-based triangle indices in the flattened mesh. Contact includes tangency. Transverse pairs indicate triangles crossing both planes, not a penetration volume. Fully nested shells can return a possiblyEnclosed hint from a winding sample. This hint assumes closed consistently wound geometry. Open, disconnected or self-intersecting geometry may be ambiguous.

The command does not edit meshes or inspect self-intersections within one renderer. It caps input at 1,024 renderers and 200,000 triangles, rejects expensive scans after five million candidate checks and returns the first 100 pairs with a total count.

## Parametric buildings and furniture

Use `template house --width 10 --height 9 --depth 6 --rows 3 --bays 4 -o house.json` then `scene-create house.json`. Templates produce editable ShapeDefinition documents. Width, height and depth are overall dimensions in metres. Omitted or zero values select defaults. Houses and bookshelves support rows and bays. Tables and chairs support dimensions only. House floor heights and bay spacing, shelf clearance and finite dimensions are validated before scene creation. Panels, legs, posts and roof parts use stable IDs and palette roles.

## Inspect visibility and iterate

Run `scene-review review.png` for a read-only 2x2 geometry sheet (isometric, front, top, right).
Use a new filename each time. `--resolution 256` sets pixels per side per view (128–512).
The CPU depth buffer works without a GPU, uses flat first-material colors and opaque triangles,
and samples enabled mesh and skinned renderers. It omits textures, transparency and scene lighting.
An unseen ID may be occluded or smaller than one pixel. Disabled objects are excluded.
Budgets are 200,000 triangles and 120 million candidate pixels per sheet.

`scene-review corrected.png --iterate 2 --ground-y 0 --max-correction 0.1` opts into scene changes.
Up to five support correction passes use quality previews. A pass must reduce the issue count,
keep the renderer count and introduce no newly unseen IDs. The first rejected step is reverted.
Accepted steps form a single Unity Undo operation. No scene save is performed.

## Reuse local definitions and linked assets

1. Run `template chair --height 1.2 -o chair.json`, then `library-add chair.json --label "Dining chair"`.
2. For an existing prefab or FBX, run `library-link Assets/Seat.fbx --label "Dining seat"`.
3. Use `library-list --filter Dining --offset 0 --limit 20` to find the entry ID.
4. `library-place ID` creates and selects an undoable instance. `library-get ID -o copy.json` retrieves a definition for editing.

Entries are project-local files in `UserSettings/SceneReplayAssets`. Adding a new snapshot leaves earlier IDs intact.
Native links resolve by Unity GUID across moves, report missing assets, and require the original project.
The library does not capture unsaved scene overrides. Use scene-save for instance edits.

## Import a standalone FBX from disk

`scene-import-fbx D:/Models/Chair.fbx` copies one trusted mesh-bearing FBX to a unique path under
`Assets/`, runs the Unity importer, and selects a linked, bound scene instance. The report includes
the final asset path. Undo removes the instance only. No texture sidecars are copied.
For models already in the project use `scene-bind --asset Assets/Chair.fbx` to preserve their GUID.

## Correct native recognition by stable ID

After `scene-bind`, run `scene-recognize` and copy exact IDs into a JSON object like
`{"asset:GUID:FILE_ID":"furniture.seat"}`. Run `scene-annotate roles.json` to apply a batch
of 1–256 assignments as one Undo step. Each value is a lowercase role (custom dotted roles
such as `vehicle.hood` work too), or null to resume inference. Unknown IDs reject the entire batch.
The role takes priority in recognition and selection. Save the scene to persist the metadata.
It belongs to the instance binding and is discarded on unbind. Keep the JSON to reapply it
to other instances with matching IDs. Role edits are outside transform checkpoints.

The isolated smoke test also reloads an annotated native scene, retrieves a house from the library,
compares its definition, and exports validated house and town GLBs with four-view PNGs.

## Inspect merged static meshes

Use `scene-regions` to read mesh-local components or `scene-split` to create a separate selected assembly at the origin. Both accept `--focus ID` when the selection has multiple filters. Region IDs follow first triangle order and must be refreshed after topology changes. Exact positions weld UV seams across slots. Point-only contacts stay separate. Continuous welded surfaces remain one region. Limits are 200k nondegenerate triangles and 1024 islands. Split preserves common vertex channels and material slots in temporary meshes, without colliders or animation. Export or persist meshes before closing the scene.

Region inspection includes Y-up role hypotheses, evidence and a heuristic score (not a probability). Repeated panels, slender supports and edge backrests provide context. Edges incident to more than two faces do not directly join components. Split carries higher-scoring roles into editable instance annotations. Use scene-annotate to correct them.

## Edit native vertices

Run `scene-vertices edit.json` with `{"region":"r0","translate":[0,0.1,0],"scale":[1.2,1,1]}`. Optionally add a focus ID. Replace region with `"vertices":[0,1,2]` for exact indices, including seam copies as needed. Coordinates are mesh-local. Scaling uses the selection bounds center. Review and use scene-apply with the ticket. Geometry changes invalidate previews. Collapsed or inverted triangles are rejected. Matching MeshColliders follow the temporary copy, other colliders stay unchanged. Normals and existing UV tangents are recalculated. Undo restores the source. Export before closing.

## Reconstruct an imported model

For one static MeshFilter, run `scene-fit-report` then `scene-reconstruct -o model.json`, followed by `scene-create model.json`. Use --focus ID for a specific filter. The result uses local coordinates and dimensions, independent of importer and parent transforms. Preserve the source for comparison. Each island becomes a lowpoly box, rectangular frustum, vertical cylinder or ellipsoid with yaw, per-axis scale, role and first material color. UVs, textures and rigging are outside this approximation.

A centered rectangular taper produces four independent parameters (topWidth, topDepth, bottomWidth and bottomDepth). Each is relative to the corresponding overall dimension. The fit report includes these parameters for accepted frustums. Candidate orientations come from sampled side normals around the Y axis.

Fits compare vertices and triangle centroids to normalized primitive surfaces. RMS must be at most 0.035, peak residual at most 0.10 and relative signed-volume magnitude error at most 0.12. These sampled residuals are dimensionless, not guaranteed distances. The entire export fails on any rejected region or unmatched directed edge. Check the report for unsupported forms or open surfaces.

Use `scene-symmetry` to find matching islands reflected around the local X extent midpoint. The check uses bounds, counts and quantized reflected positions. It excludes center-crossing or ambiguous parts. Add `"mirrorX":true` to a scene-vertices region request to reflect X translation and apply the same scale about each pivot in one preview.

## Plan a local edit

`scene-plan "move seat up 5cm"` and `scene-plan "把靠背加宽10%"` resolve a unique part and return the edit JSON, evidence, steps and preview ticket. This is a constrained grammar for one translation (up/down/left/right in m, cm or mm) or percentage enlargement (wider/taller/deeper). Use a region ID instead of a role for ambiguous targets. Coordinates assume one mesh unit per metre. Review the proposal before scene-apply.

## Refine a region against a reference

Use `scene-refine request.json` with `{"region":"r2","reference":"r3","passes":5}`. Optional focus and referenceFocus choose mesh IDs under the selected root. Match centered local dimensions with three 96px orthographic masks, up to eight rounds, 10000 triangles per region. Each accepted axis scale increases intersection over union. Factors are bounded to 0.5–2 per axis. Only an improvement returns a ticket. This checks silhouettes, not support, topology or material quality. Review before applying.

## Gate edits with a baseline

Run `scene-score -o baseline.json` on a bound model and `scene-regress baseline.json` after edits. A missing renderer ID, newly hidden part, new bounds/support finding or worsened magnitude above 0.001 triggers failure even when the aggregate improves. Score starts at 100, subtracts 20 per finding and 30 per unseen part divided by renderer count, and floors at zero. Uses four 256px views and at most 100 findings. It is a heuristic for placement and visibility. Intentional overlaps can be accepted by capturing a reviewed baseline.

Use `scene-persist` after splitting or editing to store temporary meshes in a new asset under Assets/SceneReplay/Generated. Matching MeshColliders are updated. Save the Unity scene separately to retain references. Undo restores prior references and leaves the new asset available. Existing imported and persistent meshes are skipped.

## Edit a surface inside a welded solid

`scene-surfaces` groups triangles across manifold edges with at most 30 degrees of normal change. The area-weighted normal suggests top, bottom, side or slope. Supply `{"surface":"s0","translate":[0,0.05,0]}` to scene-vertices. Exact coincident vertices move together, including UV seams and any coincident points of neighboring shells. Check the vertex count before applying. A smooth connected curve can remain a single patch. Refresh IDs after editing.

## Recover profiles

For closed shapes outside the primitive fit thresholds, scene-fit-report and scene-reconstruct also test for straight extrusions. Two matching planar caps must have a single outline of 3–128 corners and a matching side strip. Concave footprints and tilted axes are supported. Parameters use mesh-local units. Holes and unmatched boundaries do not qualify.

Recovery also checks capped surfaces of revolution with 2–128 rings, each sharing 6–64 uniformly spaced samples and a common angular phase. It estimates the axis from principal directions and cap normals, checks strip connectivity and recovers the radius/height profile and radialSegments. Irregular or twisted rings are not accepted as lathes.

Run `scene-topology` (optional --focus ID) for crease count, welded vertices and edges, winding conflicts, open boundary perimeter and bounds. Handles are inferred from Euler characteristic assuming orientable manifold components. Branched boundaries and detected nonmanifold edges suppress the estimate. A boundary can be intentional. The command never fills holes.

## Boolean solids

`scene-boolean operation.json` takes `{"a":"r0","b":"r1","operation":"difference","resolution":48}` on two closed regions of one static mesh, optionally with a focus ID. Union, intersection and left-minus-right difference sample 8–96 cells across the longest extent. The new selected result is undoable in local coordinates. The report gives cell size and estimated volume. Small features may disappear, curved faces stair-step and UVs are not transferred. Inspect topology before persistence.

Run `scene-surface-edit edit.json` for a separate undoable geometry variant. Use a surface ID with operation subdivide (triangle centroid refinement), extrude (positive distance), or bevel (positive distance and fractional inset, e.g. 0.1). The bevel tapers the extruded patch about its bounds center. For a planar cut use `{"operation":"cut","axis":"y","at":0.25}`. This keeps the lower coordinate half and caps one star-shaped loop. Avoid planes through existing vertices. Output uses flat triangles and the first material, without source UVs. Inspect before persistence.

In a scene-assembly links document each link may add `"gap":0.01,"align":{"x":"max","z":"center"}` for a Y support. Gap is nonnegative in world units. Min, center and max align in-plane bounds. The existing scene-fit preview propagates through the constraint graph, rejects inconsistent cycles and supports Undo.

## Hybrid static FBX recovery

Select the imported root and run `scene-hybrid -o mapping.json`. It creates an independent sibling, leaves the original intact and selects the result. The report identifies parametric parts by generated node ID. Every preserved island points to its filter's shared .raw node. Mixed filters retain the full original vertex buffer (including unused vertices), normals, colors, UV channels, source triangle indices for residual faces and material slots. Whole unsupported meshes are cloned. The original hierarchy's local transforms and active flags are copied. Use scene-geometry on fitted IDs. Whole-model regeneration is blocked when original triangles remain. Use scene-persist then save the scene.

Hybrid fitting uses conservative primitive residual and volume limits. Multi-material islands, textured parts and vertex colors favor retention. This is a static geometry workflow for up to 128 filters. Scripts, animation, LOD settings, physics, custom lighting and shader behavior are not reconstructed. The report is a mapping, not a standalone model. Keep the source FBX and Unity materials.

## Execute a task

`scene-task job.json` takes e.g. `{"hybrid":true,"steps":[],"minScore":60,"png":"review.png"}`. Optional hybrid creates a new working assembly. Otherwise start with a bound model. Supply up to 12 single-key steps, each containing instruction, vertices, refine, geometry or fit with the same payload used by its command. Steps preview and apply automatically. A fixed 256px four-view check rejects new hidden parts, missing renderers, worse placement findings or a score below the requested floor. The baseline starts after optional hybrid creation. Rejection returns a nonzero CLI status and rolls back the task. Success forms one Undo group. The PNG path is relative to the Unity project unless absolute. No assets or scenes are automatically saved.
Optional `minSilhouetteIoU` in a scene-task request sets a 0–1 minimum overlap **per view**. The task compares the input (before optional hybrid recovery) against the proposed result in identical 256px isometric, front, top and right camera frames. Each output score is the intersection area divided by the union area. An empty union scores zero. A failing view reverts the whole transaction. Coverage cannot prove identical interior geometry or materials.

## Preserve surface bindings

Hybrid recovery now tries a two-way vertex correspondence on textured or multi-slot islands. A successful mapping retains the source material references, seam vertices, UV channels and triangle slots. The mapping report marks surface as source. A later procedural edit must preserve template connectivity and type. Unmatched surfaces remain original. This preserves Unity materials, without baking textures into GLB.

Use `"mode":"precision"` with scene-boolean for outward-facing closed convex operands of up to 1024 triangles each. Plane clipping generates the cut walls, welds neighboring intersections and checks boundary pairs before creating a result. Precision is relative to the operand scale. Concave solids still need voxel mode.

Closed bent cables with uniform circular rings can recover as lowpoly/profile-sweep. The fitter walks the welded neighborhoods from a planar end, then verifies each ring against the generator's transported frame. The report includes centerline coordinates. Branches, open pipes and varying radii are outside this fitter.

Use `scene-cage edit.json` with `{"region":"r0","degree":2,"controls":[{"index":[2,2,2],"delta":[0,0.05,0]}]}` and optional min/max local corners. Tensor-product Bernstein weights deform the selected region. The preview rejects inverted faces. Degree 1–4, at most 125 unique handles. A task can use the cage action.

## Link numeric parameters

`scene-graph links.json` previews installation and synchronization. Example `{"links":[{"from":"a/topWidth","to":"b/topDepth","scale":0.5,"offset":0.1}]}`. Use source IDs. The relation is target = source × scale + offset. Omitted coefficients default to 1 and 0. Each target has one driver. Chains and branches are evaluated in dependency order, regardless of JSON order. Cycles, direct writes to driven values, invalid output ranges and nonfinite values reject the plan.

Apply the ticket with scene-apply. Subsequent scene-geometry edits propagate through all reachable links and use one Undo group, also with assembly fit. A scene-task can install a graph via graph. Read links with scene-graph-read. Save the Unity scene to persist them. Clear with an empty links list before geometry history replacement, regeneration or changing a linked type. Limits are 256 links and 64 edited sources per plan.

## Automatic reconstruction choices

Scene-fit-report, scene-reconstruct and scene-hybrid share the same deterministic ranking. Exact primitive fits take a fast path. Other eligible closed islands evaluate compatible primitive, lathe, extrusion and sweep candidates in local space. Each gets four 128px shared-camera silhouettes and a signed volume magnitude comparison. The score minimizes mean silhouette mismatch plus one quarter of the relative volume error and a small complexity cost. Minimum view overlap is 0.93, maximum volume error 6%. The report records candidates, measurements and the decision. Up to 96 comparisons per filter and 8192 triangles per compared island. Hybrid preserves unverified regions.

## Optimize numeric modeling goals

`scene-optimize goals.json` executes a bounded search, e.g. `{"goals":[{"nodeId":"a","parameter":"topWidth","value":1.1}],"maxStep":0.1,"passes":6,"minSilhouetteIoU":0.85}`. Use 1–16 independent continuous parameters. Each trial applies the parameter graph, checks quality against the initial state and compares four fixed-frame silhouettes. Rejected trials roll back and halve the step. Up to 12 trials. Unless allowPartial is explicitly true the entire plan rolls back on an unmet target. Invalid geometry or dependency constraints abort the transaction. Success forms one Undo entry.

A rule can instead specify `{"terms":{"a/topWidth":0.5,"b/topWidth":0.5},"to":"c/topDepth","offset":0.1}` for a weighted sum. Up to 16 distinct inputs can contribute. Graph previews check the input snapshot again at apply time. Parallel branches meeting at one target produce one source edit.
