using System;
using System.Collections.Generic;
using System.Drawing;
using OpenTK.Mathematics;

namespace SoD2MapViewer;

public enum GizmoMode { None, Move, Rotate, Scale }
public enum GizmoAxis { None, X, Y, Z, Yaw, Uniform }

/// <summary>Simple screen-picked transform gizmo for the 3D editor.</summary>
public static class TransformGizmo
{
    private static readonly Vector3 X = new(1f, 0f, 0f);
    private static readonly Vector3 Y = new(0f, 1f, 0f);
    private static readonly Vector3 Z = new(0f, 0f, 1f);
    private static readonly Vector3 XColor = new(0.95f, 0.30f, 0.30f);
    private static readonly Vector3 YColor = new(0.35f, 0.65f, 1f);
    private static readonly Vector3 ZColor = new(0.35f, 0.90f, 0.45f);
    private static readonly Vector3 Accent = new(1f, 0.78f, 0.47f);

    public static Vector3 AxisVector(GizmoAxis axis) => axis switch
    {
        GizmoAxis.X => X,
        GizmoAxis.Y => Y,
        GizmoAxis.Z => Z,
        _ => Vector3.Zero,
    };

    public static void Append(List<float> lines, Vector3 origin, GizmoMode mode)
    {
        if (mode == GizmoMode.None) return;
        const float length = 4f;
        if (mode == GizmoMode.Move)
        {
            AddArrow(lines, origin, origin + X * length, XColor);
            AddArrow(lines, origin, origin + Y * length, YColor);
            AddArrow(lines, origin, origin + Z * length, ZColor);
        }
        else if (mode == GizmoMode.Rotate)
        {
            const int segments = 64;
            const float radius = 3f;
            Vector3? previous = null;
            for (var i = 0; i <= segments; i++)
            {
                var a = i / (float)segments * MathF.Tau;
                var point = origin + new Vector3(MathF.Cos(a) * radius, 0f, MathF.Sin(a) * radius);
                if (previous is Vector3 p) AddLine(lines, p, point, Accent);
                previous = point;
            }
        }
        else if (mode == GizmoMode.Scale)
        {
            AddArrow(lines, origin, origin + X * length, Accent);
            AddLine(lines, origin + new Vector3(length, -0.4f, 0f), origin + new Vector3(length, 0.4f, 0f), Accent);
            AddLine(lines, origin + new Vector3(length, 0f, -0.4f), origin + new Vector3(length, 0f, 0.4f), Accent);
        }
    }

    public static GizmoAxis Pick(Point screen, Vector3 origin, Matrix4 vp, int width, int height, GizmoMode mode)
    {
        if (mode == GizmoMode.None) return GizmoAxis.None;
        var center = ToScreen(origin, vp, width, height);
        const float length = 4f;
        if (mode == GizmoMode.Move)
        {
            if (NearSegment(screen, center, ToScreen(origin + X * length, vp, width, height))) return GizmoAxis.X;
            if (NearSegment(screen, center, ToScreen(origin + Y * length, vp, width, height))) return GizmoAxis.Y;
            if (NearSegment(screen, center, ToScreen(origin + Z * length, vp, width, height))) return GizmoAxis.Z;
        }
        else if (mode == GizmoMode.Scale)
        {
            if (NearSegment(screen, center, ToScreen(origin + X * length, vp, width, height))) return GizmoAxis.Uniform;
        }
        else if (mode == GizmoMode.Rotate)
        {
            const int segments = 64;
            const float radius = 3f;
            PointF? previous = null;
            for (var i = 0; i <= segments; i++)
            {
                var a = i / (float)segments * MathF.Tau;
                var world = origin + new Vector3(MathF.Cos(a) * radius, 0f, MathF.Sin(a) * radius);
                var point = ToScreen(world, vp, width, height);
                if (previous is PointF p && NearSegment(screen, p, point)) return GizmoAxis.Yaw;
                previous = point;
            }
        }
        return GizmoAxis.None;
    }

    private static PointF ToScreen(Vector3 point, Matrix4 vp, int width, int height)
    {
        var clip = SceneCamera.Project(point, vp);
        if (MathF.Abs(clip.W) < 1e-6f) return new PointF(float.NaN, float.NaN);
        return new PointF(
            (clip.X / clip.W + 1f) * 0.5f * width,
            (1f - clip.Y / clip.W) * 0.5f * height);
    }

    private static bool NearSegment(Point point, PointF a, PointF b)
    {
        if (float.IsNaN(a.X) || float.IsNaN(a.Y) || float.IsNaN(b.X) || float.IsNaN(b.Y)) return false;
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len = dx * dx + dy * dy;
        var t = len <= 1e-6f ? 0f : Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / len, 0f, 1f);
        var px = a.X + t * dx - point.X;
        var py = a.Y + t * dy - point.Y;
        return px * px + py * py <= 12f * 12f;
    }

    private static void AddArrow(List<float> lines, Vector3 a, Vector3 b, Vector3 color)
    {
        AddLine(lines, a, b, color);
        var dir = (b - a).Normalized();
        var side = Vector3.Cross(dir, MathF.Abs(dir.Y) > 0.9f ? X : Y).Normalized();
        var back = b - dir * 0.45f;
        AddLine(lines, b, back + side * 0.22f, color);
        AddLine(lines, b, back - side * 0.22f, color);
    }

    private static void AddLine(List<float> target, Vector3 a, Vector3 b, Vector3 color)
    {
        target.Add(a.X); target.Add(a.Y); target.Add(a.Z);
        target.Add(color.X); target.Add(color.Y); target.Add(color.Z);
        target.Add(b.X); target.Add(b.Y); target.Add(b.Z);
        target.Add(color.X); target.Add(color.Y); target.Add(color.Z);
    }
}
