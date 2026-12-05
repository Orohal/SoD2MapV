namespace SoD2MapViewer;

public sealed class CanvasSpatialIndex
{
    private readonly Dictionary<(int Cx, int Cy), List<int>> _cells = new();
    private float _cellSize;

    public float CellSize => _cellSize;
    public int Count { get; private set; }

    public CanvasSpatialIndex(float cellSize = 5000f)
    {
        _cellSize = cellSize > 0 && float.IsFinite(cellSize) ? cellSize : 1f;
    }

    public void Build(IReadOnlyList<(int Index, float X, float Y)> entries)
    {
        Clear();
        if (entries is null || entries.Count == 0) return;

        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (!float.IsFinite(e.X) || !float.IsFinite(e.Y)) continue;
            var key = (Cell(e.X), Cell(e.Y));
            if (!_cells.TryGetValue(key, out var list))
            {
                list = new List<int>(4);
                _cells[key] = list;
            }
            list.Add(e.Index);
            Count++;
        }
    }

    public IReadOnlyList<int> Query(float minX, float maxX, float minY, float maxY)
    {
        if (_cells.Count == 0) return Array.Empty<int>();
        if (!float.IsFinite(minX) || !float.IsFinite(maxX) || !float.IsFinite(minY) || !float.IsFinite(maxY))
            return Array.Empty<int>();
        if (minX > maxX || minY > maxY) return Array.Empty<int>();

        int cx0 = Cell(minX) - 1;
        int cx1 = Cell(maxX) + 1;
        int cy0 = Cell(minY) - 1;
        int cy1 = Cell(maxY) + 1;

        HashSet<int>? seen = null;
        List<int>? result = null;
        for (int cx = cx0; cx <= cx1; cx++)
        {
            for (int cy = cy0; cy <= cy1; cy++)
            {
                if (!_cells.TryGetValue((cx, cy), out var list)) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    seen ??= new HashSet<int>();
                    if (seen.Add(list[i]))
                    {
                        result ??= new List<int>();
                        result.Add(list[i]);
                    }
                }
            }
        }

        if (result is null) return Array.Empty<int>();
        result.Sort();
        return result;
    }

    public void Clear()
    {
        _cells.Clear();
        Count = 0;
    }

    private int Cell(float coord)
    {
        return (int)MathF.Floor(coord / _cellSize);
    }
}
