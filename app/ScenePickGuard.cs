using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

public static class ScenePickGuard
{
    public static bool CanSelect(MapObject? picked, SceneBuildMode mode, IReadOnlyList<MapObject> visible)
        => picked is not null && (mode == SceneBuildMode.VisibleOnly
            || visible.Any(o => ReferenceEquals(o, picked)));
}
