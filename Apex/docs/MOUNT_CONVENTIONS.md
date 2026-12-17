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
