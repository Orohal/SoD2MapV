namespace SoD2MapViewer;

/// <summary>Render-space marker for the player position in the 3D viewport.</summary>
public sealed record Player3DMarker(float RenderX, float RenderY, float RenderZ, float Size);

/// <summary>
/// WinForms-free projection of the save/player world position to a 3D render marker.
/// World->local uses the same tile offset as the 2D canvas (world - offset);
/// local->render follows <c>ToRender</c> (UE X -> Render X, UE Z -> Render Y, UE Y -> -Render Z).
/// </summary>
public static class Player3DMarkerPlanner
{
    public const float DefaultSize = 0.9f;

    public static Player3DMarker? Plan(
        float? worldX, float? worldY, float? worldZ,
        int tileOffsetXCm, int tileOffsetYCm, bool hasTileOffset,
        float size = DefaultSize)
    {
        if (worldX is null || worldY is null || worldZ is null)
            return null;

        var offsetX = hasTileOffset ? tileOffsetXCm : 0f;
        var offsetY = hasTileOffset ? tileOffsetYCm : 0f;
        var lx = worldX.Value - offsetX;
        var ly = worldY.Value - offsetY;
        return new Player3DMarker(lx * 0.01f, worldZ.Value * 0.01f, -ly * 0.01f, size);
    }
}
