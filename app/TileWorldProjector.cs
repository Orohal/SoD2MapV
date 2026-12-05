namespace SoD2MapViewer;

public readonly record struct TileWorldFrame(bool HasOffset, int OffsetXCm, int OffsetYCm);

public static class TileWorldProjector
{
    public static TileWorldFrame FromModel(MapModel model)
    {
        if (model == null)
            return default;
        return new TileWorldFrame(model.HasWorldTileOffset, model.WorldTileOffsetX, model.WorldTileOffsetY);
    }

    public static (float X, float Y) ToWorld(float localX, float localY, TileWorldFrame frame) =>
        frame.HasOffset ? (localX + frame.OffsetXCm, localY + frame.OffsetYCm) : (localX, localY);

    public static (float X, float Y) ToLocal(float worldX, float worldY, TileWorldFrame frame) =>
        frame.HasOffset ? (worldX - frame.OffsetXCm, worldY - frame.OffsetYCm) : (worldX, worldY);
}
