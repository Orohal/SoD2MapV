using System;
using System.Collections.Generic;
using System.Numerics;

namespace SoD2MapViewer;

/// <summary>
/// One landscape layer allocation as stored on a ULandscapeComponent:
/// the layer name plus the weightmap texture/channel that carries its weight.
/// Pure DTO - no CUE4Parse/WinForms dependency.
/// </summary>
public readonly record struct LandscapeLayerAllocation(string LayerName, int TextureIndex, int Channel);

/// <summary>One blend slot of a landscape material (the 3D preview supports 4).</summary>
public readonly record struct LandscapeLayerSlot(
    string LayerName, int TextureIndex, int Channel, int AllocationIndex, float Weight);

/// <summary>Top-N layer selection for one landscape component plus the raw weight sum it was based on.</summary>
public sealed record LandscapeLayerPlan(
    IReadOnlyList<LandscapeLayerSlot> Slots, float TotalWeight, bool UsedFallback)
{
    public static readonly LandscapeLayerPlan Empty =
        new(Array.Empty<LandscapeLayerSlot>(), 0f, false);
}

/// <summary>
/// Pure landscape layer selection/normalisation for the 3D preview:
/// top-4 layers by weight, normalised to sum 1, deterministic tie-breaks (allocation order)
/// and token matching from layer names to the texture parameter names used by the
/// SoD2 landscape materials ("Grass A", "Soil A", "Rock a", "P1 A", "P3 A", ...).
/// </summary>
public static class LandscapeLayerPlanner
{
    public const int MaxLayers = 4;

    /// <summary>Ordered token rules: first case-insensitive substring match wins.</summary>
    private static readonly (string Token, string Parameter)[] Rules =
    {
        ("grass", "Grass A"),
        ("dirt", "Soil A"),
        ("soil", "Soil A"),
        ("gravel", "Gravel A"),
        ("scrub", "Scrub A"),
        ("forest", "P3 A"),
        ("hill", "P3 A"),
        ("exposed", "P1 A"),
        ("rock", "Rock a"),
        ("water", "Soil A"),
        ("wet", "Soil A"),
    };

    /// <summary>Maps a landscape layer name to a texture parameter of the landscape material.
    /// Returns "" when no token matches (caller falls back to PM_Diffuse/Diffuse/first texture).</summary>
    public static string MatchTextureParameter(string? layerName)
    {
        if (string.IsNullOrEmpty(layerName)) return "";
        foreach (var (token, parameter) in Rules)
            if (layerName.Contains(token, StringComparison.OrdinalIgnoreCase))
                return parameter;
        return "";
    }

    /// <summary>Picks the texture parameter for one layer from the parameters the material
    /// actually provides: token match, then PM_Diffuse, then Diffuse, then the first parameter.</summary>
    public static string? ResolveTextureParameter(string? layerName, IReadOnlyList<string>? availableParameters)
    {
        if (availableParameters is null || availableParameters.Count == 0) return null;
        var matched = MatchTextureParameter(layerName);
        if (matched.Length > 0)
            foreach (var parameter in availableParameters)
                if (string.Equals(parameter, matched, StringComparison.Ordinal))
                    return parameter;
        foreach (var fallback in new[] { "PM_Diffuse", "Diffuse" })
            foreach (var parameter in availableParameters)
                if (string.Equals(parameter, fallback, StringComparison.Ordinal))
                    return parameter;
        return availableParameters[0];
    }

    /// <summary>Clamps a raw weight to a finite, non-negative value (NaN/Inf/negative -> 0).</summary>
    public static float Sanitize(float value) =>
        float.IsFinite(value) && value > 0f ? value : 0f;

    /// <summary>Byte offset of a weightmap channel inside a 4-byte texel.
    /// UE weightmaps are usually PF_B8G8R8A8, so channel 0 (R) is byte 2.</summary>
    public static int ChannelByteOffset(int channel, bool bgra)
    {
        channel = Math.Clamp(channel, 0, 3);
        if (!bgra) return channel;
        return channel switch { 0 => 2, 1 => 1, 2 => 0, _ => 3 };
    }

    /// <summary>
    /// Selects up to 4 layers by weight (descending, ties by allocation order) and normalises
    /// them to sum 1. Without usable weights the first allocation is used as dominant layer
    /// (<see cref="LandscapeLayerPlan.UsedFallback"/>), so missing weightmaps still texture.
    /// </summary>
    public static LandscapeLayerPlan Plan(
        IReadOnlyList<LandscapeLayerAllocation>? allocations,
        IReadOnlyList<float>? rawWeights)
    {
        if (allocations is null || allocations.Count == 0) return LandscapeLayerPlan.Empty;

        var weights = new float[allocations.Count];
        var sum = 0f;
        for (var i = 0; i < weights.Length; i++)
        {
            weights[i] = rawWeights is not null && i < rawWeights.Count ? Sanitize(rawWeights[i]) : 0f;
            sum += weights[i];
        }

        var usedFallback = false;
        if (sum <= 0f)
        {
            weights[0] = 1f;
            sum = 1f;
            usedFallback = true;
        }

        var order = new List<int>(weights.Length);
        for (var i = 0; i < weights.Length; i++)
            if (weights[i] > 0f) order.Add(i);
        order.Sort((a, b) =>
        {
            var cmp = weights[b].CompareTo(weights[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        var count = Math.Min(MaxLayers, order.Count);
        var selectedSum = 0f;
        for (var i = 0; i < count; i++) selectedSum += weights[order[i]];
        if (selectedSum <= 0f) selectedSum = 1f;

        var slots = new LandscapeLayerSlot[count];
        for (var i = 0; i < count; i++)
        {
            var allocationIndex = order[i];
            var allocation = allocations[allocationIndex];
            slots[i] = new LandscapeLayerSlot(allocation.LayerName, allocation.TextureIndex,
                allocation.Channel, allocationIndex, weights[allocationIndex] / selectedSum);
        }
        return new LandscapeLayerPlan(slots, selectedSum, usedFallback);
    }

    /// <summary>
    /// Normalised 4-component blend weights for one vertex in plan-slot order.
    /// Missing/zero weights fall back to slot 0 so the layer textures never turn black.
    /// </summary>
    public static Vector4 Blend(LandscapeLayerPlan? plan, IReadOnlyList<float>? rawWeights)
    {
        if (plan is null || plan.Slots.Count == 0) return Vector4.Zero;
        float x = 0f, y = 0f, z = 0f, w = 0f;
        var sum = 0f;
        for (var i = 0; i < plan.Slots.Count && i < MaxLayers; i++)
        {
            var allocationIndex = plan.Slots[i].AllocationIndex;
            var value = rawWeights is not null && allocationIndex >= 0 && allocationIndex < rawWeights.Count
                ? Sanitize(rawWeights[allocationIndex])
                : 0f;
            sum += value;
            switch (i)
            {
                case 0: x = value; break;
                case 1: y = value; break;
                case 2: z = value; break;
                default: w = value; break;
            }
        }
        if (sum <= 0f) return new Vector4(1f, 0f, 0f, 0f);
        return new Vector4(x / sum, y / sum, z / sum, w / sum);
    }
}
