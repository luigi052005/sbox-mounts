# Mount conventions: read the working mounts first

Why this exists: the Apex ragdolls were stretched for ~10 test rounds. Cause: `ModelBuilder.AddBone` takes **model-space** bone transforms for a model that has meshes
(SourceEngine `Model.Skeleton.cs`, `parentLocal: vtx == null`), and I passed parent-relative ones. SourceEngine already had the answer. I wrote my own builder, guessed at fixes, and
my diagnostics only compared the engine's output with my own (wrong) input, so they passed.

## Rule
Before writing any s&box-side piece (skeleton, skinning, physics, morphs, animation, materials, collision), find the same piece in a working mount, read it fully, and copy its
conventions. Only the game-file parsing is ours to invent.

## Where to look (local clones: `D:\AI\_ref\sbox-mounts-luigi`, engine `D:\AI\_ref\sbox-public`)
| Piece | Reference |
| --- | --- |
| Skeleton, bone space | `SourceEngine/Code/Resource/Model.Skeleton.cs`, `Model.cs` |
| Ragdoll bodies and joints | `SourceEngine/Code/Resource/Model.Physics.cs`, `GoldSrc/.../NpcRagdoll.cs`, `NaturalSelection2/Code/Resource/Model.cs` |
| Morph targets (Face Poser needs `Model.Morphs > 0`) | `SourceEngine/Code/Resource/Model.Morphs.cs`, `Unity/.../CharacterBuilder.cs` |
| Animations | `SourceEngine/Code/Resource/*Anim*`, `SourceEngine2`, `Overgrowth` |
| How the spawner uses the model | `sbox-public/game/addons/sandbox/Code/Spawner/MountSpawner.cs`, `Prop.cs`, `ModelPhysics*.cs` |

## Checklist for a new feature
1. Grep the mounts for the s&box API call (`AddBones`, `AddBody`, `AddMorph`...). Read the caller, not just the call.
2. List every convention they follow (space, units, ordering, null handling, limits) and match each one.
3. Validate against the **engine's** behaviour (spawn it, screenshot), never only against my own input. A round-trip check of my own data proves nothing.
4. If a result looks wrong after one fix, go back to step 1 instead of trying another guess.

## Known conventions (verified)
- Skeleton for a model with meshes: bone transforms in model space. Names must match what physics bodies reference (`AddBody(..., boneName)`).
- Physics: `AddBody(mass, surface, bone).SetBindPose(world pose)`, joints child to parent, `WithMass(total)`. One part means a rigid prop, more than one means a ragdoll (`Prop.cs`).
- Face Poser and morph sliders need real morph targets on the mesh.

## Audit of the Apex mount against the other mounts (2026-12-17)
Fixed:
- Logging: the other mounts use `Log.Trace` for diagnostics and `Log.Warning` only for real failures (GoldSrc 0 `Info`, SourceEngine 2). Per-spawn diagnostics are now `Trace`.
- `Shutdown`: GoldSrc clears its caches. Apex now disposes the pak cache and clears the static material/texture caches.
- Index cache: Respawn code in SourceEngine keeps it under `sbox-mounts/` with a (name, size) signature per pak. Apex used its own folder and names only (stale after a game update).
- `ResourceFlags`: helper models are registered and flagged (`DeveloperOnly` for viewmodels and arms, `Effect` for shell ejects, projectiles and smears), not dropped.
- Physics: no hull on rigid models (see MOUNT_CONVENTIONS above and the memory note): the spawner adds the box collider itself.
Fixed in the second pass:
- Patch paks: `RPakPatcher` is a port of the Respawn mount's patcher (Titanfall 2). The v8 patch has the same layout (8 byte prefix, 16 bytes per older pak, a u16 level each, then the final tables, the edit stream and only the new pages). Because common.rpak is 1.5 GB, the stream is played once into per-page segments (`RPakPatcher.PlanPage`) and a page is only built when `Resolve` reaches it (`RPakFile.Patched.cs`). `ApexMount.OpenPak` opens the newest patch level of a family. Checked on common(01): 19,597 pages rebuilt, every model name readable, geometry of unchanged models identical to the base pak.
- Memory: the pak cache evicts by decoded bytes (`RPakFile.ResidentBytes`, 512 MB budget) instead of holding six whole paks. Pinned shared paks stay.
- Surfaces: the model's own surface property (the string after `name.rmdl` in the studio blob) maps to the engine's builtin surfaces and is used for the ragdoll bodies and hitboxes.
- Attachments and hitboxes (legend skins): decoded from the studio blob (`ModelAsset.ReadGameplayData`): header byte 0x83 = attachment count, u16 0x84 = offset, 56 byte records; the default hitbox set follows them, 32 byte boxes with the Source hit groups. Axes use the same permutation as the bones.
- Weapons: the real guns live at `techart/mshop/weapons/class/<class>/<gun>/<gun>_base_w` (and `_v` viewmodels) in common.rpak and common_mp.rpak, so the filter is a `/weapons/`, `/weapons_r2/` or `/weapons_r5/` path segment (about 1,900 models, 1,050 world models).
Still open:
- Hitboxes, attachments and bones for rigid weapons (they have no skeleton in the builder).
- Asset lookup by name with the `RPakFile.Guid(name)` hash instead of an index scan.
- Legends and charms are registered by pak file name, not by their game path.
