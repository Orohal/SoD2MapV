using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace SoD2MapViewer;

/// <summary>
/// Patches actor positions inside decoded .umap bytes (editor MVP).
/// SoD2 .umap entries are single-file packages (uasset+uexp concatenated); CUE4Parse
/// deserializes each export at its package-absolute SerialOffset, so we can locate the
/// root component's serialized byte range and rewrite the location floats in place.
/// </summary>
public static class UmapPatcher
{
    public sealed class PatchResult
    {
        public int Hits;          // number of patched pattern occurrences
        public long FirstOffset;  // file offset of the first patch
        public string Error = "";
        public string Warning = "";   // P13: ambiguous multi-hit, no error but visible
    }

    /// <summary>Rewrites the component's location (X, Y, and Z when given) in <paramref name="data"/>.</summary>
    public static PatchResult PatchLocation(byte[] data, MapObject obj, float newX, float newY, float? newZ = null)
        => PatchFloats(data, obj,
            new[] { obj.OrigX, obj.OrigY, obj.OrigZ },
            new[] { newX, newY, newZ ?? obj.OrigZ },
            $"location (X={obj.OrigX:0.##}, Y={obj.OrigY:0.##}, Z={obj.OrigZ:0.##})");

    /// <summary>Rewrites the component's rotation in <paramref name="data"/>. SoD2 stores most actors'
    /// RelativeRotation as an FRotator (pitch/yaw/roll degrees), so when <see cref="MapObject.RotationStoredAsRotator"/>
    /// is set we patch those three floats (converted from the edited quaternion); otherwise we patch
    /// the four quaternion floats of an FTransform.</summary>
    public static PatchResult PatchRotation(byte[] data, MapObject obj, float qx, float qy, float qz, float qw)
    {
        if (obj.RotationStoredAsRotator)
        {
            var (np, ny, nr) = QuatToRotator(qx, qy, qz, qw);
            return PatchFloats(data, obj,
                new[] { obj.OrigPitch, obj.OrigYaw, obj.OrigRoll },
                new[] { np, ny, nr },
                $"rotation (Pitch={obj.OrigPitch:0.##}, Yaw={obj.OrigYaw:0.##}, Roll={obj.OrigRoll:0.##})");
        }
        return PatchFloats(data, obj,
            new[] { obj.OrigQX, obj.OrigQY, obj.OrigQZ, obj.OrigQW },
            new[] { qx, qy, qz, qw },
            $"rotation (QX={obj.OrigQX:0.##}, QY={obj.OrigQY:0.##}, QZ={obj.OrigQZ:0.##}, QW={obj.OrigQW:0.##})");
    }

    /// <summary>UE-style conversion from a quaternion (X,Y,Z,W) to an FRotator (Pitch,Yaw,Roll degrees).</summary>
    public static (float Pitch, float Yaw, float Roll) QuatToRotator(float qx, float qy, float qz, float qw)
    {
        const float singularity = 0.4999995f;
        float s = qz * qx - qw * qy; // SingularityTest = Z*X - W*Y
        float yawY = 2f * (qw * qz + qx * qy);
        float yawX = 1f - 2f * (qy * qy + qz * qz);
        float pitch, yaw, roll;
        if (s < -singularity)
        {
            yaw = MathF.Atan2(-2f * (qy * qz - qw * qx), 1f - 2f * (qx * qx + qz * qz)) * 180f / MathF.PI;
            roll = 0f;
            pitch = -90f;
        }
        else if (s > singularity)
        {
            yaw = MathF.Atan2(2f * (qy * qz + qw * qx), 1f - 2f * (qx * qx + qz * qz)) * 180f / MathF.PI;
            roll = 0f;
            pitch = 90f;
        }
        else
        {
            yaw = MathF.Atan2(yawY, yawX) * 180f / MathF.PI;
            roll = MathF.Atan2(2f * (qw * qx + qy * qz), 1f - 2f * (qx * qx + qy * qy)) * 180f / MathF.PI;
            pitch = MathF.Asin(2f * s) * 180f / MathF.PI;
        }
        return (pitch, yaw, roll);
    }

    /// <summary>Inverse of <see cref="QuatToRotator"/> using the same convention as
    /// <see cref="MapLoader"/>'s rotator->quaternion conversion (degrees).</summary>
    public static (float QX, float QY, float QZ, float QW) RotatorToQuat(float pitch, float yaw, float roll)
    {
        float p = pitch * MathF.PI / 180f * 0.5f;
        float y = yaw * MathF.PI / 180f * 0.5f;
        float r = roll * MathF.PI / 180f * 0.5f;
        float sp = MathF.Sin(p), cp = MathF.Cos(p);
        float sy = MathF.Sin(y), cy = MathF.Cos(y);
        float sr = MathF.Sin(r), cr = MathF.Cos(r);
        return (
            cr * sp * sy - sr * cp * cy,
            -(cr * sp * cy + sr * cp * sy),
            cr * cp * sy - sr * sp * cy,
            cr * cp * cy + sr * sp * sy
        );
    }

    /// <summary>Rewrites the component's scale (SX, SY, SZ) in <paramref name="data"/>.</summary>
    public static PatchResult PatchScale(byte[] data, MapObject obj, float sx, float sy, float sz)
        => PatchFloats(data, obj,
            new[] { obj.OrigSX, obj.OrigSY, obj.OrigSZ },
            new[] { sx, sy, sz },
            $"scale (SX={obj.OrigSX:0.##}, SY={obj.OrigSY:0.##}, SZ={obj.OrigSZ:0.##})");

    /// <summary>
    /// Single implementation for location/rotation/scale: find the pristine float tuple
    /// inside the component's serial range and replace every occurrence (P12).
    /// Search by ORIGINAL values — the in-memory X/Y/... may already be edited.
    /// </summary>
    private static PatchResult PatchFloats(byte[] data, MapObject obj,
                                           float[] original, float[] replacement, string kind)
    {
        var res = new PatchResult();
        if (!obj.HasTransform) { res.Error = "object has no transform"; return res; }
        for (int i = 0; i < replacement.Length; i++)
        {
            if (!float.IsFinite(replacement[i]))
            { res.Error = "non-finite edit value"; return res; }
        }
        if (obj.ComponentSerialSize <= 0 || obj.ComponentSerialOffset + obj.ComponentSerialSize > data.Length)
        { res.Error = "component serial range out of bounds"; return res; }

        var pattern = new byte[original.Length * 4];
        for (int i = 0; i < original.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(pattern.AsSpan(i * 4, 4), original[i]);

        var from = obj.ComponentSerialOffset;
        var to = obj.ComponentSerialOffset + obj.ComponentSerialSize - pattern.Length;
        var hits = new List<long>();
        for (long p = from; p <= to; p++)
        {
            if (data[p] != pattern[0]) continue;
            bool match = true;
            for (int k = 1; k < pattern.Length; k++)
                if (data[p + k] != pattern[k]) { match = false; break; }
            if (match) hits.Add(p);
        }
        if (hits.Count == 0)
        {
            res.Error = $"{kind} pattern not found in component data";
            return res;
        }

        for (int i = 0; i < replacement.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(pattern.AsSpan(i * 4, 4), replacement[i]);
        foreach (var h in hits)
            Array.Copy(pattern, 0, data, h, pattern.Length);

        res.Hits = hits.Count;
        res.FirstOffset = hits[0];
        if (hits.Count > 1)
            res.Warning = $"{kind}: {hits.Count} identische Treffer – alle wurden geändert (P13)";
        return res;
    }

    /// <summary>
    /// Computes the location that must be written into the umap for an object whose transform is
    /// stored RELATIVE to its owner actor (doors, claim terminals, containers, ... nested under a
    /// building prefab). The editor applies world-space deltas to every group member, but the
    /// owner's local frame is rotated (yaw) and scaled, and the owner itself usually moves with
    /// the group: writing the world delta verbatim into the child's relative transform both
    /// double-moves it (the owner already carries it) and smears it by the owner's rotation —
    /// in v0.6.2 in-game testing doors/terminals ended up metres away and underground.
    ///
    /// Rules:
    ///  • no owner (top-level actor): model values are world/tile-local — write as-is.
    ///  • owner moves with the same delta: the child is carried by the owner — restore pristine values.
    ///  • otherwise: convert the remaining delta into the owner's local frame
    ///    (localΔ = S⁻¹ ∘ R_yaw⁻¹ ∘ Δworld) and add it to the pristine values.
    /// Owner pitch/roll is ignored (ground prefabs are yaw-only).
    /// Frame model verified against game data: prefab world + R(yaw 110°)·terminal-local
    /// (262.4, −536.9, 18.4) = (−60897, 18868, 21297) ≈ claim terminal world (−60896, 18867, 21298).
    /// </summary>
    public static (float X, float Y, float Z) OwnerLocalLocation(
        MapObject o, IReadOnlyDictionary<string, MapObject> owners)
    {
        if (o.Owner.Length == 0 || !owners.TryGetValue(o.Owner, out var par) || ReferenceEquals(par, o))
            return (o.X, o.Y, o.Z);

        // total deltas since load, in world/tile space (editor intent)
        var dcx = o.X - o.OrigX; var dcy = o.Y - o.OrigY; var dcz = o.Z - o.OrigZ;
        var dpx = par.X - par.OrigX; var dpy = par.Y - par.OrigY; var dpz = par.Z - par.OrigZ;
        var dx = dcx - dpx; var dy = dcy - dpy; var dz = dcz - dpz;
        // float32 cancellation at umap-scale coordinates (~1e5 cm) loses ~0.008 cm per subtraction;
        // treat deltas as "carried" when they agree within a magnitude-scaled epsilon
        var eps = 0.05f + 1e-5f * MathF.Max(MathF.Abs(dcx), MathF.Max(MathF.Abs(dcy), MathF.Abs(dcz)));
        if (MathF.Abs(dx) < eps && MathF.Abs(dy) < eps && MathF.Abs(dz) < eps)
            return (o.OrigX, o.OrigY, o.OrigZ); // carried by the owner — relative transform stays pristine

        // UE yaw from quaternion: atan2(2(wz + xy), 1 − 2(y² + z²))
        var yaw = MathF.Atan2(2f * (par.QW * par.QZ + par.QX * par.QY),
                              1f - 2f * (par.QY * par.QY + par.QZ * par.QZ));
        var cy = MathF.Cos(yaw); var sy = MathF.Sin(yaw);
        var rx = dx * cy + dy * sy;      // R⁻¹ — rotate the world delta into the owner's local frame
        var ry = -dx * sy + dy * cy;
        var isx = MathF.Abs(par.SX) > 1e-6f ? 1f / par.SX : 1f;
        var isy = MathF.Abs(par.SY) > 1e-6f ? 1f / par.SY : 1f;
        var isz = MathF.Abs(par.SZ) > 1e-6f ? 1f / par.SZ : 1f;
        return (o.OrigX + rx * isx, o.OrigY + ry * isy, o.OrigZ + dz * isz);
    }

    public const float DeleteFarAwayCm = -5_000_000f; // 50 km nach unten

    /// <summary>
    /// Hides an object by moving its location far away instead of zeroing component bytes.
    /// Uses the same float-pattern patching as location edits so the export stays format-valid.
    /// </summary>
    public static PatchResult PatchHideFarAway(byte[] data, MapObject obj, float targetX, float targetY, float targetZ)
        => PatchFloats(data, obj,
            new[] { obj.OrigX, obj.OrigY, obj.OrigZ },
            new[] { targetX, targetY, targetZ },
            $"delete/hide location (X={obj.OrigX:0.##}, Y={obj.OrigY:0.##}, Z={obj.OrigZ:0.##})");

    /// <summary>Zeros out the component's serialized byte range in <paramref name="data"/>, effectively erasing the object.</summary>
    public static PatchResult PatchErase(byte[] data, MapObject obj)
    {
        var res = new PatchResult();
        if (!obj.HasTransform) { res.Error = "object has no transform"; return res; }
        if (obj.ComponentSerialSize <= 0 || obj.ComponentSerialOffset + obj.ComponentSerialSize > data.Length)
        { res.Error = "component serial range out of bounds"; return res; }

        Array.Clear(data, (int)obj.ComponentSerialOffset, (int)obj.ComponentSerialSize);

        res.Hits = 1;
        res.FirstOffset = obj.ComponentSerialOffset;
        return res;
    }
}
