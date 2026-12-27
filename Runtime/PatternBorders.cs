// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System.Linq;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Touma.MeshSimplification
{
    /// <summary>
    /// Finds where the colours of a mesh's texture change (<see cref="MeshSimplifierOptions.PreservePatterns"/>). A texture that slides over
    /// the surface is only seen at the borders between its colours, so the vertices around them get more of the triangles than
    /// those in plain areas.
    /// </summary>
    internal static class PatternBorders
    {
        /// <summary>Error weight of the vertices of triangles in which the colour changes.</summary>
        internal static float BorderWeight = 4f;
        /// <summary>
        /// Error weight of the others. Below 1 rather than an even larger border weight: the normals are not weighted, and between the
        /// two <see cref="MeshSimplifierOptions.PreserveShading"/> keeps its share.
        /// </summary>
        internal static float PlainWeight = 0.5f;
        /// <summary>Smallest difference (of 255, in one channel) that counts as another colour; shading painted on the texture stays below.</summary>
        internal static int ColorDifference = 40;
        /// <summary>Samples along the longest edge of a triangle at most.</summary>
        const int MaxSteps = 64;

        internal struct PatternTexture
        {
            public NativeArray<Color32> Pixels;
            public int2 Size;
            public float2 Scale;
            public float2 Offset;
            /// <summary>Whether transparency shows (cutout and transparent materials); otherwise the alpha is ignored.</summary>
            public bool HasAlpha;
        }

        /// <summary>Marks the vertices of the triangles in which <paramref name="texture"/> changes its colour.</summary>
        public static void Mark(NativeArray<Vector2> uvs, NativeArray<int> triangles, PatternTexture texture, NativeArray<bool> borders)
        {
            var found = new NativeArray<bool>(triangles.Length / 3, Allocator.TempJob);
            new FindJob { Uvs = uvs.Reinterpret<float2>(), Triangles = triangles, Texture = texture, Difference = ColorDifference, Found = found }.Schedule(found.Length, 64).Complete();
            for (int i = 0; i < found.Length; i++)
            {
                if (!found[i]) continue;
                for (int corner = 0; corner < 3; corner++) borders[triangles[i * 3 + corner]] = true;
            }
            found.Dispose();
        }

        /// <summary>A copy of <paramref name="constraints"/> that spends more on the marked vertices; unchanged when there is nothing to prefer.</summary>
        public static VertexConstraints? Prefer(VertexConstraints? constraints, NativeArray<bool> borders)
        {
            var count = 0;
            foreach (var border in borders) if (border) count++;
            if (count == 0 || count == borders.Length) return constraints;
            var weights = borders.Select(border => border ? BorderWeight : PlainWeight).ToArray();
            // Limits are compared with the weighted error, so they have to follow or the weight would tighten them.
            float[]? Scale(float[]? limits) => limits?.Select((limit, i) => limit < float.MaxValue ? limit * math.sqrt(weights[i]) : limit).ToArray();
            return new()
            {
                Weights = constraints?.Weights is { } existing ? existing.Select((weight, i) => weight * weights[i]).ToArray() : weights,
                MaxDeviation = Scale(constraints?.MaxDeviation),
                FallbackMaxDeviation = Scale(constraints?.FallbackMaxDeviation),
                CoveredGap = constraints?.CoveredGap,
                PosePositions = constraints?.PosePositions,
                SwingingVertices = constraints?.SwingingVertices,
                BlendShapeWeights = constraints?.BlendShapeWeights,
            };
        }

        [BurstCompile]
        struct FindJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float2> Uvs;
            [ReadOnly] public NativeArray<int> Triangles;
            [ReadOnly] public PatternTexture Texture;
            public int Difference;
            [WriteOnly] public NativeArray<bool> Found;

            public void Execute(int index)
            {
                var a = Texel(Uvs[Triangles[index * 3]]);
                var ab = Texel(Uvs[Triangles[index * 3 + 1]]) - a;
                var ac = Texel(Uvs[Triangles[index * 3 + 2]]) - a;
                if (!math.all(math.isfinite(a + ab + ac)))
                {
                    return;
                }
                var length = math.sqrt(math.max(math.lengthsq(ab), math.max(math.lengthsq(ac), math.lengthsq(ab - ac))));
                var steps = (int)math.clamp(math.ceil(length), 1f, MaxSteps);
                var low = new int4(255);
                var high = new int4(0);
                for (int i = 0; i <= steps; i++)
                {
                    for (int j = 0; j <= steps - i; j++)
                    {
                        var color = Sample(a + ab * ((float)i / steps) + ac * ((float)j / steps));
                        low = math.min(low, color);
                        high = math.max(high, color);
                    }
                    if (math.cmax(high - low) > Difference)
                    {
                        Found[index] = true;
                        return;
                    }
                }
            }

            readonly float2 Texel(float2 uv) => (uv * Texture.Scale + Texture.Offset) * Texture.Size;

            readonly int4 Sample(float2 texel)
            {
                var cell = (int2)math.floor(texel - math.floor(texel / Texture.Size) * Texture.Size);
                cell = math.clamp(cell, 0, Texture.Size - 1);
                var color = Texture.Pixels[cell.y * Texture.Size.x + cell.x];
                var rgba = new int4(color.r, color.g, color.b, color.a);
                // The colour of a transparent pixel is not seen.
                return Texture.HasAlpha ? new int4(rgba.xyz * rgba.w / 255, rgba.w) : new int4(rgba.xyz, 255);
            }
        }
    }
}
