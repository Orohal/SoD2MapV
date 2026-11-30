# SoD2MapV v0.7.4 (English)

## Changes since v0.7.3
- The optional 3D viewport now always renders real in-game meshes. The clean marker-only view and the **3D: Game meshes** toggle were removed.
- Solid static meshes are filtered by bounds and class; terrain stays visible as a spatial reference. Materials are neutral gray, instance data has a correct stride, picking/zoom/focus are stable, and the grid follows the camera.
- The 2D editor and export path are unchanged.

## Known limitation
About 90% of the meshes are displayed, but the sheer mass of "bodyless" actors still blows the frame. Actors without a usable mesh therefore remain in the 2D editor instead of cluttering the 3D view.

## Verification
- 44/44 self-tests pass.
- Mesh rendering, picking, orbit/pan/zoom, fit and view switching verified on a real game map (no GL errors).
