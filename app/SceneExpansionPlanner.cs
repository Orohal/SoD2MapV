using System;
using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

public sealed record SceneNodeInfo(string MeshPath);

public sealed record SceneExpansionRequest(MapObject Owner);
public sealed record SceneExpansionInstance(MapObject Owner, int NodeIndex, string MeshPath);
public sealed record SceneExpansionPlan(
    IReadOnlyList<SceneExpansionRequest> OwnersToRequest,
    IReadOnlyList<SceneExpansionInstance> Instances,
    int PendingNodes, int TotalOwners, int TotalNodes);

public static class SceneExpansionPlanner
{
    public const int MaxOwnersPerRebuild = 12;
    public const int MaxNodesPerRebuild = 256;
    // Landscape owners are budget-exempt (terrain must always be found), but a whole region
    // has one landscape actor per tile. Requesting all of them at once queues hundreds of
    // heavy scene extractions whose terrain/spline GPU uploads freeze the UI, so only the
    // nearest N landscapes (the sort puts the closest first) are considered per rebuild.
    public const int MaxLandscapeOwnersPerRebuild = 6;

    public static bool IsExpandable(MapObject o)
    {
        return o.ClassName.Contains("PrefabActor", StringComparison.OrdinalIgnoreCase)
            || o.ClassName.Contains("InstancedStaticMesh", StringComparison.OrdinalIgnoreCase)
            || o.ComponentClass.Contains("InstancedStaticMesh", StringComparison.OrdinalIgnoreCase)
            || o.ClassName.Contains("Foliage", StringComparison.OrdinalIgnoreCase)
            || IsLandscape(o);
    }

    /// <summary>Landscape actors (ALandscape/ALandscapeStreamingProxy) have no mesh path of
    /// their own; their terrain is expanded from the embedded landscape components.</summary>
    public static bool IsLandscape(MapObject o)
    {
        return o.ClassName.Contains("Landscape", StringComparison.OrdinalIgnoreCase)
            || o.ComponentClass.Contains("Landscape", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Editor-only landscape helper actors (LandscapeGizmoActiveActor) carry no
    /// renderable components; they must not consume a landscape slot or a scene request.</summary>
    public static bool IsEditorLandscapeHelper(MapObject o)
    {
        return o.ClassName.Contains("LandscapeGizmo", StringComparison.OrdinalIgnoreCase);
    }

    public static SceneExpansionPlan Build(
        SceneBuildMode mode,
        IReadOnlyList<MapObject> source,
        IReadOnlyCollection<MapObject> selected,
        Func<MapObject, IReadOnlyList<SceneNodeInfo>?> cachedScene,
        Func<string, bool> assetReady,
        (float X, float Y, float Z) focusUe,
        bool singleTile = false,
        Func<MapObject, bool>? inFrustum = null)
    {
        // VisibleOnly without a selection stays empty, except for landscape: terrain is always
        // expanded, independent of selection, object-list filter and owner budget.
        if (mode == SceneBuildMode.VisibleOnly && (selected is null || selected.Count == 0)
            && !ContainsLandscape(source))
            return new SceneExpansionPlan(Array.Empty<SceneExpansionRequest>(), Array.Empty<SceneExpansionInstance>(), 0, 0, 0);

        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(cachedScene);
        ArgumentNullException.ThrowIfNull(assetReady);

        var selectedSet = new HashSet<MapObject>(selected, ReferenceEqualityComparer.Instance);
        var candidates = new List<MapObject>();
        foreach (var o in source)
        {
            if (o is null) continue;
            if (!o.HasTransform || !o.HasFiniteTransform || o.Deleted) continue;
            if (!IsExpandable(o)) continue;
            if (mode == SceneBuildMode.VisibleOnly && !selectedSet.Contains(o) && !IsLandscape(o)) continue;
            candidates.Add(o);
        }

        candidates.Sort((a, b) =>
        {
            // Landscape first: it carries no owner budget and should always be requested.
            bool la = IsLandscape(a);
            bool lb = IsLandscape(b);
            if (la != lb) return la ? -1 : 1;

            // In region mode prefer landscapes visible in the camera frustum over pure distance.
            if (la && lb && inFrustum is not null)
            {
                bool fa = inFrustum(a);
                bool fb = inFrustum(b);
                if (fa != fb) return fa ? -1 : 1;
            }

            bool sa = selectedSet.Contains(a);
            bool sb = selectedSet.Contains(b);
            if (sa != sb) return sa ? -1 : 1;

            var da = DistSq(a, focusUe);
            var db = DistSq(b, focusUe);
            int cmp = da.CompareTo(db);
            if (cmp != 0) return cmp;

            cmp = a.ExportIndex.CompareTo(b.ExportIndex);
            if (cmp != 0) return cmp;

            return string.CompareOrdinal(a.Name ?? string.Empty, b.Name ?? string.Empty);
        });

        var ownersToRequest = new List<SceneExpansionRequest>();
        var instances = new List<SceneExpansionInstance>();
        int pendingNodes = 0;
        int totalNodes = 0;
        int ownerCount = 0;
        int landscapeRequestCount = 0;

        // Landscape owners are processed first (sort order) and do not consume the owner
        // budget; the landscape cap and the node cap still apply. Capped landscapes are
        // skipped (not a break) so the non-landscape owners after them are still processed.
        // Single-tile mode never caps (all landscapes of the loaded tile are base terrain).
        // In region mode the cap limits only NEW scene requests; already-cached landscapes
        // stay in the plan (stable terrain, no disappearing on focus change).
        for (int i = 0; i < candidates.Count; i++)
        {
            var owner = candidates[i];
            if (IsLandscape(owner))
            {
                if (IsEditorLandscapeHelper(owner)) continue;
                if (!singleTile)
                {
                    var cached = cachedScene(owner);
                    if (cached is null)
                    {
                        if (landscapeRequestCount >= MaxLandscapeOwnersPerRebuild) continue;
                        landscapeRequestCount++;
                    }
                }
            }
            else
            {
                if (ownerCount >= MaxOwnersPerRebuild) break;
                ownerCount++;
            }

            var nodes = cachedScene(owner);
            if (nodes is null)
            {
                ownersToRequest.Add(new SceneExpansionRequest(owner));
                continue;
            }

            totalNodes += nodes.Count;
            for (int n = 0; n < nodes.Count; n++)
            {
                var node = nodes[n];
                if (assetReady(node.MeshPath) && instances.Count < MaxNodesPerRebuild)
                    instances.Add(new SceneExpansionInstance(owner, n, node.MeshPath));
                else
                    pendingNodes++;
            }
        }

        return new SceneExpansionPlan(ownersToRequest, instances, pendingNodes, candidates.Count, totalNodes);
    }

    private static bool ContainsLandscape(IReadOnlyList<MapObject>? source)
    {
        if (source is null) return false;
        foreach (var o in source)
            if (o is not null && IsLandscape(o)) return true;
        return false;
    }

    private static float DistSq(MapObject o, (float X, float Y, float Z) focusUe)
    {
        float dx = o.X - focusUe.X;
        float dy = o.Y - focusUe.Y;
        float dz = o.Z - focusUe.Z;
        return dx * dx + dy * dy + dz * dz;
    }
}
