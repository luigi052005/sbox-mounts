# TODO

- **Face Poser support.** The Face Poser tool needs `Model.Morphs.Count > 0`. Apex models carry no flex or morph data; the face is bone driven
  (`def_c_jawA`, `def_c_mouth`, eyelid, cheek, lip and brow bones). Needs animation decoding first, then morph targets baked from face-bone poses.
  Legends have no standalone expression clips in `common.rpak` (only Spectre robots have `add_face_*`); poses would come from frames of full-body clips.
- **Animations.** `aseq` (30,599 sequences, paks such as `common.rpak`) and `arig` (852 rigs) found; header layout partly known, frame/bone data format not decoded.
  A legend skin pak only holds an 8 byte `asqd` stub.
- Verify the secondary bone-weight decode (extras block) and the knee/elbow hinge direction in game.
- Normals from the file (currently computed from triangles), LODs.
- Weapons (`wepn`, `mdl_` in common paks) and maps (props in `mp_*` paks).
- Patch paks (`name(01).rpak`): edit stream not decoded.
- Remove the per-spawn diagnostic logging in `ModelConverter.Diagnose`.
