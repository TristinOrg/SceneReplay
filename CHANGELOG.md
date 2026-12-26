# Changelog

All notable repository-level changes are documented here. Package-specific details are available in each package's `CHANGELOG.md`.

## [Unreleased]

### Added

- Bernstein lattice deformation, local Bézier patch discovery and editable straight runs with rigid end fittings.
- Periodic relief recovery, thin-face preservation and separate handling of zero-area source faces.
- Multi-round visual correction with optional independent view validation, atomic replay and a Python client.
- Reproducible FBX folder tests with separate profile and span measurements.

- Mesh selection and sculpting, guarded simplification, material variants, UV edits and socket assembly for static Unity assets.
- FBX region evidence, measured caps and bent handle recovery, plus stricter source-triangle coverage checks.
- Calibrated mask comparison and resumable visual correction with preview verification and Undo.
- Character head proportions and coordinated clothing morphs.
- Scene inventory, layout and rendering budget tools, an async MCP client, optional Meshy integration and setup diagnostics.

- Character inspection, mirrored posing, bilateral body proportions and expression editing through the same Unity agent.
- An original parameterized skinned Humanoid with outfit and facial morphs, native Prefab creation, variant saving and cross-session verification.

- Static FBX recovery for capped and polar surfaces, stepped sections, offset shafts and bent tubes with measured ends.
- Agent goals `latheRadius` and `tubeRadius` with full profile readback, plus per-asset displacement and undo checks.

- Selection-aware static FBX editing with mechanical feature discovery, repeat and assembly evidence, geometric goals and follow-up commands.
- Full-goal previews, source change detection, dimension and preservation checks, reusable recipes and batch rollback.
- Sampled profile cages for beveled parts and per-asset measured edit and undo checks.

- First Three.js adapter slice for stable semantic IDs, hierarchy, local transforms, four Low Poly primitives, and an independent consuming sample.
- Three.js adapter preservation of anchors, gameplay tags, damage zones, collider rules, and LOD metadata.
- Three.js adapter geometry support for Low Poly wedges and parameterized frustums.
- Reversible semantic patch transactions that return an inverse patch for undoing AI edits.
- GLB 2.0 structural validation with optional external validator execution and machine-readable reports.
- Auditable FBX/USD converter profiles that pin tool identity, version, license, formats, and command.

### Fixed

- Apply FBX unit conversion once when verifying baked character movement. Stabilize first-use material checks on imported assets.

- Preserve imported material slots during hybrid undo and reload. Reject stale surface bindings and discontinuous sweep frame changes.

### Removed

- Reference-image preprocessing, image comparison, inverse fitting, and reconstruction workflow packages.
- The legacy Fantasy Hero, Humanoid Hero, Stylized Human, and Noctis Chibi experiment implementations.

## [0.1.0] - 2026-08-01

### Added

- Engine-agnostic Shape, Style, Reference, and Rig schemas.
- Core validation, fluent authoring, capabilities, templates, style inheritance, and complexity limits.
- Unity JSON, hierarchy, appearance, binding, prepared-plan, batch, and safe-regeneration workflows.
- Eleven Low Poly geometry capabilities with shared mesh and material caches.
- Stylized Human semantic compilation and generic multi-view Profile Cage mapping.
- Robot, Fantasy Hero, Inventor Workbench, Japanese Town, and Shibuya Crossing presets.
- Transform-based motion integration examples and semantic joint constraints.
- Repository release-contract validation through GitHub Actions.

### Removed

- The experimental character-specific LLM reference pipeline, replaced by generic reference contracts and mapping.

[0.1.0]: https://github.com/TristinOrg/SceneReplay/releases/tag/v0.1.0
