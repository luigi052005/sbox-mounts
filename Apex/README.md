# Apex Legends mount for s&box (work in progress)

Reads assets from the player's own Apex install at runtime; nothing from the game is bundled or redistributed.
Personal use. The Oodle port (`Code/Oodle`) is derived from ooz (GPL-3.0).

## What works
- RPak v8 parsing (non-patch paks), Oodle Leviathan/Kraken/Mermaid decoding in safe C#, starpak streaming.
- Textures (`txtr` to DDS), materials (`matl`: colour, normal, roughness/specular, opacity), global asset index.
- Models (`mdl_`): charms and legend skins (heads, arms, eyes, per-mesh materials), spawnable from the spawn list.
- Skeletons for legend skins: real bone names, poseToBone bind poses, per-vertex skin weights.
- Ragdoll for humanoid legend skins: 16 capsule bodies with ball/hinge joints. Bones are given to the model builder in model space, as the SourceEngine mount does.

## Not done
See [TODO.md](TODO.md): face morphs, animations, maps, normals from the file, LODs. Patch paks are applied; weapons come from common.rpak and common_mp.rpak.

## Compile check (the real mount compiler, whitelist on, unsafe off)
    cd "<steam>\steamapps\common\sbox"
    bin\managed\ProjectBuild.exe --project <repo>\Apex\.sbproj --out <scratch folder>

## Research harness (tests/OodleTest, net9.0)
Decoder tests and format-survey modes (`--typesurvey`, `--asset`, `--ptr`, `--aseqnames`, `--skelsurvey`, ...). Run with
`dotnet run -c Release --project Apex/tests/OodleTest -- <mode> ...`. `tools/` holds the python viewers used with it.
