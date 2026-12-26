# SceneReplay Development Roadmap

This document is the repository-owned continuation point for maintainers and coding agents. Update it in the same commit that completes or materially changes a milestone.

The public execution board is [SceneReplay Roadmap](https://github.com/orgs/TristinOrg/projects/1). GitHub Issues are the task/status source of truth; this file preserves architectural context and acceptance criteria beside the code.

## Product direction

SceneReplay is an engine-neutral semantic intermediate layer for AI-authored 3D assets:

```text
AI / Authoring Tool / Existing Asset
                -> SceneReplay Semantic Definition
                -> Validate / Diff / Patch
                -> Engine Adapter / Portable Asset
```

SceneReplay owns stable semantic identity, editable structure, deterministic validation and patches, semantic completeness, and portable engine adaptation. Rendering, geometry authoring, and image-to-3D reconstruction belong to external engines and tools. Core and Schema must remain independent of render engines, concrete art styles, and AI providers.

## Static Unity modeling acceptance scope

The following stages target editable static Unity hierarchies and FBX assets. The user-facing entry point is `scenereplay_agent`. See [usage, limits and verification](Docs/AI/NativeMCP.zh-CN.md).

| Stage | Scope | Verification |
| --- | --- | --- |
| P9-01 through P9-04 | Source-aware candidate ranking, bore/chamfer/fillet edits, repeat arrays and coaxial constraints | Compare correspondence, measured feature values, graph propagation, collision previews and original channels after Undo |
| P9-05 through P9-08 | Retained-region diagnostics, automatic tool selection, explicit follow-up context and wider benchmark | Check independent parameter readback, ambiguous targets, stale context and 21 separate FBX outcomes |
| P10-01 through P10-03 | Full goal preview, single-use tickets, stale state rejection and postconditions | Check model and asset changes, world lengths and protected subtrees. Roll back all changes on failure |
| P11-01 through P11-03 | Versioned recipes, isolated per-selection trials and optional atomic batches | Re-evaluate roles on another model, compare accepted and committed counts and verify one native Undo |
| P12-01 through P12-02 | Recover sampled beveled sections, run live integration and publish a repeatable acceptance command | Run `python tools/verify_modeling.py --help` for inputs. Test the pinned provider and local assets without redistributing them |
| P13-01 through P13-06 | Recover source-bound radial samples, capped and polar surfaces, stepped sections, offset shafts and swept handles | Check face orientation, channel layout, displacement and exact restoration on imported regions |
| P13-07 through P13-14 | Preserve materials, guard edits, add whole-profile goals, validate native tickets and enforce asset-level coverage | Exercise the local lamp and turntable via MCP. Require at least 61% verified industrial coverage and per-asset limits |

The stopping criterion is a verified and reversible editor workflow for this bounded set of model classes. Record unsupported regions and report source-triangle coverage separately from visual fidelity. Future expansion should be driven by failing representative models or measured workflow gaps. Assembly suggestions require mechanical review. No claim of arbitrary CAD or skinned-mesh reconstruction is made.

## Character modeling in the Unity Editor

| Stage | Scope | Verification |
| --- | --- | --- |
| P14 | Humanoid and name-based bone resolution, chain measurements, bind poses, skin weights, blend channels | Exercise ambiguous and broken chains, morph-only meshes and influences beyond the first four |
| P15 | Bilateral measurements, foot preservation, mirrored pose and expression edits | Compare baked vertices in world space, reject collapsed faces and stale tickets, undo as one group |
| P16 | Original clothed Humanoid with adjustable size and colors, weighted limbs, face and outfit, persistent Prefabs | Validate Avatar, joint motion, expression deltas, saved meshes and materials |
| P17 | Agent and native MCP integration, optional external rigged FBX and independent Editor reload | Compare source and edited Prefabs, limb lengths, joint rotations, morph weights and skin bindings |

This workflow targets an existing biped rig or the supplied procedural character. Animation retargeting, automatic skinning of arbitrary meshes and cloth simulation remain outside the verified scope.

## General Unity editing and visual feedback

All stages below are available through the Unity adapter or its companion tools. Keep external generation optional. Compare a suggested edit against the live selection before committing it. See the [agent examples](Docs/AI/NativeMCP.zh-CN.md) and [isolated verification command](tools/verify_modeling.py).

| Stage | Delivered capability | Verification |
| --- | --- | --- |
| P18 | Connected mesh edits by region, indexed selection or box | Test gradual falloff, seams, point-only joins and Undo |
| P19 | Surface brushes for grab, inflate, smooth and flatten | Check pinned boundaries and reject invalid displacement |
| P20 | Semantic hypotheses and routes for static FBX regions | Check ambiguity, structural evidence and actual hybrid IDs |
| P21 | Measured rims, polar caps, section cages and oval bent handles | Require 77% industrial edit coverage and per-asset floors. Check transported displacement and Undo |
| P22 | Ingest calibrated orthographic masks and extract silhouette constraints | Compare known projections, malformed inputs and fixed-frame residuals |
| P23 | Search supported geometry or local transforms | Re-evaluate each view on apply and roll back regressions |
| P24 | Head-to-body ratio and coordinated clothing morphs | Measure actual deformed vertices, chin and floor drift |
| P25 | Clean faces, orient neighbors and simplify planar detail | Test seams, hard edges, error bounds and rejection of unsafe edits |
| P26 | Per-slot UV, color and texture adjustments | Check shared vertices, source materials and persistence |
| P27 | Optional Meshy multiview bridge | Validate inputs and mock provider calls offline. Live generation needs credentials and credits |
| P28 | Ordered socket assembly with clearance and twist | Verify transforms, stale sockets and rollback |
| P29 | Filtered scene pages and batch placement | Check revision changes, large hierarchies and world gaps |
| P30 | Rank visual errors, step through alternatives and verify the winner | Test cancellation, stale scenes and an unchanged neighbor. Jobs live in one editor session |
| P31 | Estimate rendering cost and share identical meshes | Compare buffers, materials, collider bindings and reclaimed bytes |
| P32 | Async Python client for other agents | Exercise actual Coplay transport, paged reads, visual correction and explicit ticket application |
| P33 | Setup diagnostics and usage examples | Check package lock, editor version and optional provider installation |

The visual tests use silhouettes from calibrated views. They measure projected shape only. A region may be preserved verbatim when the solver cannot derive an editable representation. The benchmark reports this separately from the reconstruction score.

## Measured surfaces and multi-round editing

| Stage | Capability | Acceptance |
| --- | --- | --- |
| P34 | Bernstein volume deformation for raw static meshes | Check indexed faces, UV seams, collider sharing, Jacobian samples and one-step Undo |
| P35 | Discover and reconstruct local quadratic or cubic patches | Enforce maximum residuals, preserve boundary points and verify a local control edit on a real rock |
| P36 | Recover periodic relief with measured angular samples | Require consistent sector geometry and preserve the original indexed surface. The six-asset industrial gate is 77% |
| P37 | Isolate invalid faces, retain thin cage offsets, handle edge-on views and infer straight spans | Verify all 143 factory assets with a separate source-triangle denominator. Measure end-preserving length changes independently |
| P38 | Replan after each measured correction | Fix two different parts, replay the exact accepted changes and undo both together |
| P39 | Hold a camera out of the optimization | Reject an otherwise successful fit on conflicting independent evidence |
| P40 | Native MCP and Python approval workflow | Run a multi-part fit over real Coplay transport, then read back all views |
| P41 | Reproducible regression checks for complete external folders | Require the expected file count and compare profile and span coverage without double counting |

[Commands and results](Docs/AI/NativeMCP.zh-CN.md) distinguish model-level editability, source-triangle coverage and projected appearance. The factory collection was used to diagnose failures. A new independently sourced dataset is needed to measure out-of-sample performance. Do not extrapolate these results to arbitrary scanned surfaces or CAD models.

## Resume instructions

Before changing code:

1. Read `AGENTS.md` and `C:/Users/Administrator/.codex/PREFERENCES.md`.
2. Read this roadmap and inspect the latest commits.
3. Preserve unrelated working-tree changes.
4. Extend existing package boundaries instead of creating parallel systems.
5. Complete one coherent stage, validate it, commit with Conventional Commits, and push.

Useful commands:

```text
python tools/scenereplay.py repository
python tools/scenereplay.py verify
git log --oneline -15
git status --short
```

`verify` requires a connected Unity MCP session. Document operations use the real C# implementation through the Editor automation bridge.

## Definition of done

Every milestone should include, where applicable:

- engine-neutral versioned contracts;
- deterministic validation with stable diagnostic codes and JSON-style paths;
- Core behavior and EditMode tests;
- Draft 2020-12 JSON Schema and minimal examples;
- Unity JSON/adapter integration without leaking Unity into Core;
- Python CLI orchestration for repeatable agent workflows;
- README and changelog updates;
- repository validation and relevant Unity tests;
- independently useful commits pushed to the current branch.

## Completed foundation

### Framework and generation foundation — Complete

- Schema, Core, Unity, and Low Poly package boundaries.
- Deterministic semantic definitions, styles, capabilities, templates, validation, and generation.
- Unity hierarchy adaptation, lifecycle-safe regeneration, cached materials, and Prefab-safe mesh storage.
- Semantic rigs, canonical Humanoid roles, runtime Avatar creation, and FBX Humanoid animation integration.

### LLM editing foundation — Complete

- Structured validation diagnostics — `56c82a3`.
- Deterministic semantic definition diffs — `3ed6c1e`.
- Atomic ShapePatch add/remove/move/update operations — `3a42cce`.
- Reversible ShapePatch transactions that produce inverse operations for deterministic undo.
- Patch JSON workflow — `960e53c`.
- Declarative Quality Gate and structural metrics — `c80c2d9`.
- Quality/Patch schemas and LLM correction loop — `3639fc6`.

### De-scoped image reconstruction work

Reference-image preprocessing, image comparison, inverse fitting, and reconstruction orchestration were removed. They expanded SceneReplay into image-to-3D tooling instead of strengthening its semantic interoperability layer. Do not restore these workflows without a demonstrated need that cannot be handled by an external authoring or reconstruction tool.

### Automation CLI — Implemented

- C# Editor bridge and Python document commands — `46fc66d`.
- Repository verification, Unity test orchestration, instance selection, reconnect handling, and Python tests — `9cd471d`.

Current validation note: on 2026-08-12 the connected Unity Editor completed all three first-party EditMode assemblies with 22/22 tests passing and no compilation errors. Python tests and repository validation also pass.

## Ordered milestones

### M2 — Construction Pass System

Status: Done — [#3](https://github.com/TristinOrg/SceneReplay/issues/3). Commits `fb66be1`, `1ccdc22`; live validation `792eb37`.

Goal: build and review assets in deterministic passes rather than one monolithic generation.

Initial passes:

```text
Structure -> Primary Forms -> Secondary Forms -> Details -> Appearance -> Gameplay Semantics -> Final Quality
```

Deliverables include versioned pass plans, dependencies, completion state, per-pass patches, quality policies, resumability, and reports.

### M3 — Game Semantic Metadata

Status: Done — [#4](https://github.com/TristinOrg/SceneReplay/issues/4). Commits `b28ce6e`, `784d7f0`, `cf75cb1`; live validation `792eb37`.

Goal: make generated output directly useful as a game asset rather than only a model.

Develop in this order:

1. generic semantic anchors and sockets;
2. hand grips, weapon sockets, mount points, and interaction points;
3. damage zones and gameplay tags;
4. Foot IK and grounding markers;
5. collider rules;
6. LOD rules.

Core owns engine-neutral contracts and validation. Engine packages compile them into native components and assets.

### M4 — Semantic Template Library

Status: Done — [#5](https://github.com/TristinOrg/SceneReplay/issues/5). Commits `12cb22d`, `0cc90ba`; live validation `792eb37`.

Expand reusable templates only after the metadata foundation exists:

1. hair;
2. clothing and armor;
3. weapons and props;
4. buildings;
5. vehicles.

Each library must publish discovery metadata, bounded parameters, detail inventories, quality policies, representative presets, and tests. Low Poly remains the first implementation, not the framework identity.

### M6 — MotionForge boundary integration

Status: Done — [#7](https://github.com/TristinOrg/SceneReplay/issues/7). Commit `56cd954`; live validation `792eb37`.

SceneReplay continues to own rest pose, stable nodes, semantic rig roles, constraints, and transform targets. MotionForge should own engine-neutral motion intent/IR, tracks, keyframes, curves, composition, and serialization. Native adapters own playback, blending, IK, retargeting, and optimization.

Do not place complete animation formats or Unity Animator ownership in SceneReplay Core.

### M7 — Engine adapters and export

Status: Portable export scope done; Unity is the first engine adapter, followed by tested Three.js and Godot integrations. Cross-engine availability is a product goal. Adapter descriptor and hierarchy/transform conformance contract v1 are implemented in Core and Unity. Game-metadata capability and stable-node reference checks are part of the shared conformance validator, and Core verifies reversible semantic edits across authored-value and structural operations. Unity's native Prefab workflow now persists complete source metadata and supports compiling reversible semantic edits; EditMode coverage saves and reloads edited and restored Prefabs. Unity Prefab compilation and initial adapter conformance are implemented in `eb652b2` and `d431b7b`; self-contained GLB export in `94cd8b9`; the licensed external FBX/USD tool boundary in `c3863b3`; GLB validation and auditable converter profiles in `cc902cc` and `d9a7ae4`.

Develop in this order:

1. Three.js and Godot adapters now compile all eleven current Low Poly geometry types, preserve game metadata, and apply atomic semantic patches in standalone consumers; next add Unreal against a real consuming project;
2. publish adapter setup guides and conformance fixtures for additional engine teams;
3. validate each engine's metadata and reversible edits through its native asset workflow;
4. export geometry-preserving GLB with stable semantic node metadata;
5. delegate FBX/USD conversion through an explicit, verified external toolchain.

### M8 — SceneReplay Agent and MCP

Status: Done — [#9](https://github.com/TristinOrg/SceneReplay/issues/9). Commit `a29d133` plus the earlier automation commits; live MCP validation `792eb37`.

Expose stable workflows only after their local APIs and Python orchestration are mature:

- capability and template discovery;
- validate, inventory, diff, patch, and quality operations;
- staged build execution and resumability;
- concise machine-readable results with bounded output.

MCP must remain a thin orchestration surface, not a second implementation of SceneReplay rules.

## Explicit non-goals

- Competing with image-to-3D systems on raw reconstruction fidelity.
- Ingesting reference images or fitting geometry to reference renders.
- Owning rendering, camera, or visual-comparison systems supplied by target engines.
- Moving provider SDKs into Schema or Core.
- Treating Low Poly or Unity as the SceneReplay framework identity.
- Reimplementing C# validation, Patch, Diff, or Quality Gate logic in Python or MCP.
- Adding primitives without a demonstrated semantic/template requirement.
- Starting multi-engine adapters before the conformance contracts are stable.

## Agent editing milestone

The first live workflow supports bounded selection queries, local name and transform previews, stale-edit detection and native Unity Undo for ordinary scene instances and SceneReplay models. See [the command guide](Docs/AI/LiveModelEditing.md).

Prioritize repeatable edits to existing assets. Measure unintended changes, restoration after undo, edit latency and context size per request. Unity now preserves bound field edits through regeneration, compares world bounds, stages semantic batch edits and previews conservative ground and support corrections. The Unity agent workflow now supports parametric mesh swaps, sparse profile updates, bounded context pages, disk checkpoints, contact inference, joint resize and fit, and live GLB export. Two separate Unity sessions exercise a Japanese Town edit and verify the restored GLB through `tools/test_unity.py --agent-smoke`. Next measure real artist workflows, interoperability on imported assets and replay across adapters. Keep Unreal dependent on a real consumer.

## Adapter and export continuation

1. build and validate the Unreal adapter against a real consuming project; keep native LOD and mirrored-geometry gaps visible in the feature matrix until they have engine-native implementations;
2. validate metadata and reversible edits through each engine's native asset workflow;
3. run `validate-glb` with the Khronos validator and real consuming pipelines; local structural and external-command validation landed in `cc902cc`;
4. create a pinned converter profile from `Docs/converter-profile.example.json` before publishing FBX/USD artifacts; profile enforcement and reporting landed in `d9a7ae4`.
