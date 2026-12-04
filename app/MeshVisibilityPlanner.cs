using System;
using System.Collections.Generic;

namespace SoD2MapViewer;

public enum MeshAssetState { Unknown, Solid, Rejected }
public enum SceneBuildMode { VisibleOnly, WholeMap }

public sealed record SceneCandidate(MapObject Object, string MeshPath, bool Selected, MeshAssetState AssetState);
public sealed record SceneBuildStats(
    int Total, int SkippedNoTransform, int SkippedNonVisual, int SkippedNoMesh,
    int SkippedRejected, int MeshInstances, int FallbackMarkers);
public sealed record SceneBuildPolicy(bool IncludeFallbackMarkers)
{
    public static SceneBuildPolicy Default => new(true);
}
public sealed record SceneBuildPlan(IReadOnlyList<SceneCandidate> Candidates, SceneBuildStats Stats, SceneBuildPolicy Policy);

public static class MeshVisibilityPlanner
{
    public static SceneBuildPlan Build(
        SceneBuildMode mode,
        IReadOnlyList<MapObject> visible,
        MapModel? model,
        IReadOnlyCollection<MapObject> selected,
        Func<string, MeshAssetState> assetState,
        SceneBuildPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(visible);
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(assetState);

        IReadOnlyList<MapObject> source = mode == SceneBuildMode.WholeMap
            ? (IReadOnlyList<MapObject>?)model?.Objects ?? Array.Empty<MapObject>()
            : visible;

        var candidates = new List<SceneCandidate>();
        int skippedNoTransform = 0;
        int skippedNonVisual = 0;
        int skippedNoMesh = 0;
        int skippedRejected = 0;
        int meshInstances = 0;
        int fallbackMarkers = 0;

        var selectedSet = new HashSet<MapObject>(selected, ReferenceEqualityComparer.Instance);
        var effectivePolicy = policy ?? SceneBuildPolicy.Default;

        foreach (var o in source)
        {
            if (!o.HasTransform || !o.HasFiniteTransform || o.Deleted)
            {
                skippedNoTransform++;
                continue;
            }
            if (IsNonVisualActor(o))
            {
                skippedNonVisual++;
                continue;
            }
            if (string.IsNullOrWhiteSpace(o.MeshPath))
            {
                skippedNoMesh++;
                continue;
            }

            var state = assetState(o.MeshPath);
            if (state == MeshAssetState.Rejected)
            {
                skippedRejected++;
                continue;
            }

            bool isSelected = selectedSet.Contains(o);
            candidates.Add(new SceneCandidate(o, o.MeshPath, isSelected, state));
            if (state == MeshAssetState.Solid) meshInstances++;
            else if (effectivePolicy.IncludeFallbackMarkers) fallbackMarkers++;
        }

        return new SceneBuildPlan(
            candidates,
            new SceneBuildStats(source.Count, skippedNoTransform, skippedNonVisual, skippedNoMesh,
                skippedRejected, meshInstances, fallbackMarkers),
            effectivePolicy);
    }

    private static bool IsNonVisualActor(MapObject o)
    {
        var text = o.ClassName + " " + o.ComponentClass;
        string[] skip =
        {
            "Decal", "NavModifier", "Volume", "Trigger", "Light", "Fog", "Sound", "Camera",
            "TargetPoint", "Note", "ReflectionCapture", "Emitter", "Billboard", "Sprite",
            "PlayerStart", "LevelBounds", "Brush", "Sky", "Weather",
        };
        foreach (var word in skip)
            if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
