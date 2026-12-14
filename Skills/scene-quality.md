---
name: scene-quality
description: Load when building, dressing or reviewing a scene or level for visual and physical correctness: placement, z-fighting, floating or sunken objects, scale, colliders, cameras.
---

# Scene quality: what players notice

The checks in check_scene (and project_doctor's scene_quality) find most of these; the project settings
(Project Settings › AI Agent › Scene quality) say which run. Build so they find nothing.

## Placement
- Surfaces never share a plane: a rug, decal, road mark, poster or puddle sits 1 cm off the surface it
  covers (2–5 cm for things seen from far). Two floors in the same place, or an object duplicated onto
  itself, flicker (z-fighting).
- Objects rest on what is under them: create_object(ground: true), or measure the surface (inspect_object,
  a raycast in execute_csharp) and set y so the lowest point touches it. Nothing floats unless it is meant to
  (lamps hang from something, pickups bob on purpose).
- Objects stay out of walls and each other: a table 2 cm from the wall, a chair pulled out or tucked under,
  not through. Kit pieces may overlap at their joints; props may not.
- Rocks, plants and ruins may be partly buried on purpose; boxes, furniture and buildings stand on the ground.

## Scale and orientation
- 1 unit = 1 m. Door about 2.1 m, ceiling 2.6–3 m, table 0.75 m, chair seat 0.45 m, person 1.6–1.9 m,
  stair step 0.18 m. Measure the player first (level-design skill).
- Scale 1 and positive on placed objects; fix a model's size in its import Scale Factor or by resizing once,
  not with negative or extreme values. Never rotate a child inside a parent with uneven scale: it skews.
- Pivots at the base, +Z forward, Y up (fix in Blender: blender_open_model).

## Rendering
- Camera near 0.1–0.3 m (0.05 for first person, or a separate weapon camera), far only as far as the player
  sees: a big far/near ratio loses depth precision and distant surfaces flicker.
- Keep the playable world within about 5 km of the origin, or shift the world (floating origin).
- Shadow acne or detached shadows: adjust the light's bias, not the geometry. Light leaking through corners:
  thicker walls, no overlapping lightmap UVs.
- Textures: no stretching, the same texel density on neighbours, mipmaps on 3D textures and off for UI,
  normal maps and masks not sRGB. Transparent objects sort by distance: avoid large intersecting ones.

## Physics
- Floors, walls and obstacles the player can reach get colliders: primitives (Box, Capsule) where they fit,
  MeshCollider for static complex shapes. Decoration out of reach and plants need none.
- Moving things use Rigidbody with interpolation; fast ones continuous collision; set the layer collision matrix.

## Checking and fixing
1. After your own placements, the tool result ends with "Scene check of your changes" when something is wrong:
   fix it in the same turn (check_scene fix with objects, or move it yourself).
2. In a scene the user made: check_scene once, group the findings in a few lines, and follow the scene-existing
   setting: by default ask with ask_user ("Fix" / "Leave it, it's intended" / "Always fix"). "Leave it" →
   check_scene ignore on those objects; "Always fix" → set_project_setting scene-existing auto.
3. Findings can be wrong: a hanging sign held by an invisible hook, a deliberately sunk rock, an overlap
   inside one prop. Look (capture_view) before fixing anything surprising, and offer "Leave it".
4. After fixes, check_scene again on the same objects and look at them once in a capture.
