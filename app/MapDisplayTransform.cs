using System;
using System.Collections.Generic;
using System.Numerics;

namespace SoD2MapViewer;

/// <summary>
/// UE-space transform (translation in cm, quaternion in X/Y/Z/W order, scale) used for
/// display-only composition. Values mirror <see cref="MapObject"/> but are never written back.
/// </summary>
public readonly record struct DisplayTransform(
    float X, float Y, float Z,
    float QX, float QY, float QZ, float QW,
    float SX, float SY, float SZ);

/// <summary>
/// Resolves the DISPLAY transform of actors nested under an owner prefab (containers,
/// interactables, ...). SoD2 stores these actors with transforms relative to their owner
/// actor, so drawing them at their local X/Y/Z piles them up near the tile origin. The
/// editor's X/Y/Z grid values stay relative on purpose (that is what the umap stores and
/// what the patcher edits); only rendering/picking/hit-testing use the composed transform.
///
/// Composition is the standard UE FTransform product (position = owner translation +
/// owner rotation applied to owner scale * child translation; rotation and scale multiply).
/// Verified against the shipped .tgc world positions of 471 matched owner children
/// (basalt x5_y4, faustite x2_y3, copper x3_y1): median XY error 0 cm (max 0.008 cm float
/// rounding), versus a median of 0.29-1.61 km for the raw local position.
/// </summary>
public static class MapDisplayTransform
{
    /// <summary>Owner chains deeper than this are treated as corrupt data (fallback to local).</summary>
    public const int MaxOwnerDepth = 8;

    public static readonly DisplayTransform Identity =
        new(0f, 0f, 0f, 0f, 0f, 0f, 1f, 1f, 1f, 1f);

    /// <summary>Raw (uncomposed) transform of an object.</summary>
    public static DisplayTransform From(MapObject o) => o is null
        ? Identity
        : new DisplayTransform(o.X, o.Y, o.Z, o.QX, o.QY, o.QZ, o.QW, o.SX, o.SY, o.SZ);

    /// <summary>
    /// Name -> object lookup for owner resolution. First entry wins (same rule as the
    /// exporter's owner map); objects without a transform cannot act as owners.
    /// </summary>
    public static Dictionary<string, MapObject> BuildLookup(IEnumerable<MapObject>? objects)
    {
        var lookup = new Dictionary<string, MapObject>(StringComparer.Ordinal);
        if (objects is null) return lookup;
        foreach (var o in objects)
        {
            if (o is null || !o.HasTransform || string.IsNullOrEmpty(o.Name)) continue;
            if (!lookup.ContainsKey(o.Name)) lookup[o.Name] = o;
        }
        return lookup;
    }

    /// <summary>
    /// Display transform of <paramref name="o"/> with all resolvable owner transforms composed.
    /// Fallbacks keep the previous display: missing lookup/owner or invalid owner values return
    /// the object's own transform; a self-owner or owner cycle returns the object's own
    /// transform as well (deterministic, no NaN, no unbounded walk).
    /// </summary>
    public static DisplayTransform Resolve(MapObject? o, IReadOnlyDictionary<string, MapObject>? byName)
    {
        if (o is null) return Identity;
        var own = From(o);
        if (!o.HasTransform || o.Owner.Length == 0 || byName is null || byName.Count == 0)
            return own;

        var chain = new List<MapObject>(4) { o };
        var seen = new HashSet<MapObject>(ReferenceEqualityComparer.Instance) { o };
        var current = o;
        while (current.Owner.Length > 0)
        {
            if (!byName.TryGetValue(current.Owner, out var parent) || parent is null) break;
            if (ReferenceEquals(parent, current)) break; // self-owner: keep the old display
            // A broken owner must not poison the display; stop at the last valid frame.
            if (!parent.HasTransform || !parent.HasFiniteTransform) break;
            if (!seen.Add(parent)) return own; // cycle: fall back to the unchanged display
            chain.Add(parent);
            if (chain.Count > MaxOwnerDepth) return own;
            current = parent;
        }
        if (chain.Count == 1) return own;

        var result = From(chain[^1]);
        for (var i = chain.Count - 2; i >= 0; i--)
            result = Compose(result, From(chain[i]));
        return result;
    }

    /// <summary>2D display position (tile-local X/Y, no tile offset) for canvas drawing/picking.</summary>
    public static (float X, float Y) Position(MapObject? o, IReadOnlyDictionary<string, MapObject>? byName)
    {
        var t = Resolve(o, byName);
        return (t.X, t.Y);
    }

    /// <summary>UE FTransform product: parent world transform applied to a child local transform.</summary>
    public static DisplayTransform Compose(in DisplayTransform parent, in DisplayTransform child)
    {
        var pr = Rotation(parent.QX, parent.QY, parent.QZ, parent.QW);
        var cr = Rotation(child.QX, child.QY, child.QZ, child.QW);
        var ps = new Vector3(parent.SX, parent.SY, parent.SZ);
        var cs = new Vector3(child.SX, child.SY, child.SZ);

        // UE FTransform product: the parent's scale is applied to the child translation
        // BEFORE the parent rotation (ComponentToWorld = Parent * Child).
        var local = Vector3.Transform(new Vector3(child.X, child.Y, child.Z) * ps, pr);
        var pos = local + new Vector3(parent.X, parent.Y, parent.Z);
        var rot = Quaternion.Normalize(pr * cr);
        var scale = ps * cs;
        return new DisplayTransform(
            pos.X, pos.Y, pos.Z,
            rot.X, rot.Y, rot.Z, rot.W,
            scale.X, scale.Y, scale.Z);
    }

    /// <summary>Normalized quaternion; degenerate/non-finite input becomes identity.</summary>
    private static Quaternion Rotation(float x, float y, float z, float w)
    {
        var lenSq = x * x + y * y + z * z + w * w;
        if (!float.IsFinite(lenSq) || lenSq < 1e-12f) return Quaternion.Identity;
        var inv = 1f / MathF.Sqrt(lenSq);
        return new Quaternion(x * inv, y * inv, z * inv, w * inv);
    }
}
