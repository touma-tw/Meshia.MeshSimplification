// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System.Collections.Generic;
using System.Linq;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Constraints of meshes with <see cref="MeshSimplifierOptions.PreserveHairStrands"/>. Hair is many overlapping strands of which
    /// only the outer ones are seen, so the error of a vertex is weighted by how much of it can be seen from around the avatar and
    /// by how thin its strand is.
    /// Hair is also commonly restyled with blend shapes, so it is simplified in the displayed shape.
    /// </summary>
    public static class HairConstraints
    {
        /// <summary>Error weight of vertices that are never seen. Physics can still uncover them, so it is not zero.</summary>
        internal static float HiddenWeight = 0.005f;
        /// <summary>Vertices seen from at least this fraction of the directions have the full weight.</summary>
        internal static float FullyVisible = 0.4f;
        /// <summary>World distance a vertex may lie behind the frontmost surface and still count as seen.</summary>
        internal static float DepthBias = 0.0007f;
        internal static int Directions = 64;
        internal static int Resolution = 512;
        /// <summary>World width of a strand from which on it has no extra weight.</summary>
        internal static float WideStrand = 0.01f;
        /// <summary>
        /// Error weight of thinner strands: <c>(WideStrand / width) ^ exponent</c>. The same deviation that is invisible on a wide lock
        /// bends a thin one into visible corners.
        /// </summary>
        internal static float ThinExponent = 1f;
        internal static float MaxThinWeight = 30f;
        /// <summary>World radius around a vertex in which its strand's width is measured.</summary>
        internal static float WidthRadius = 0.006f;
        internal static bool DisplayedShape = true;
        internal static bool KeepPoses = true;
        internal static bool OwnLimit = false;

        /// <summary>
        /// The constraints of <paramref name="target"/> with everything <paramref name="options"/> asks for besides <paramref name="constraints"/>.
        /// </summary>
        public static VertexConstraints? Apply(MeshSimplifierOptions options, VertexConstraints? constraints, Renderer target, IReadOnlyList<Renderer> layers)
        {
            if (!options.PreserveHairStrands) return constraints;
            using var cache = new LayerGeometryCache();
            return Create(constraints, target, ComputeWeights(target, layers, cache));
        }

        /// <summary>Adds the hair constraints to a copy of <paramref name="constraints"/>.</summary>
        internal static VertexConstraints Create(VertexConstraints? constraints, Renderer target, float[]? weights)
        {
            var result = new VertexConstraints
            {
                Weights = weights,
                // Strands are thin and lie on each other, so limits from the mesh's own back surfaces would hold nearly everything.
                MaxDeviation = OwnLimit ? constraints?.MaxDeviation : constraints?.FallbackMaxDeviation ?? constraints?.MaxDeviation,
                FallbackMaxDeviation = OwnLimit ? constraints?.FallbackMaxDeviation : null,
                // The bones of hair swing (see SwingingBones), but it follows no joints: one pose shows what bends, and the others would
                // only repeat the shape and count it more than the tips.
                PosePositions = KeepPoses ? constraints?.PosePositions?.Take(1).ToArray() : null,
                SwingingVertices = KeepPoses ? constraints?.SwingingVertices : null,
            };
            if (DisplayedShape && target is SkinnedMeshRenderer skinned && skinned.sharedMesh != null && skinned.sharedMesh.blendShapeCount > 0)
            {
                result.BlendShapeWeights = Enumerable.Range(0, skinned.sharedMesh.blendShapeCount).Select(skinned.GetBlendShapeWeight).ToArray();
            }
            return result;
        }

        /// <summary>
        /// Error weight of each vertex of <paramref name="target"/>: how much of it can be seen, and more for thin strands.
        /// Null when the mesh cannot be read.
        /// </summary>
        internal static float[]? ComputeWeights(Renderer target, IReadOnlyList<Renderer> layers, LayerGeometryCache cache)
        {
            var visibility = ComputeVisibility(target, layers, cache);
            if (visibility == null) return null;
            var geometry = cache.Get(target)!;
            var widths = new NativeArray<float>(geometry.Vertices.Length, Allocator.TempJob);
            StrandWidths.Compute(geometry.Vertices, geometry.Triangles, WidthRadius, widths);
            var weights = new float[visibility.Length];
            for (int i = 0; i < weights.Length; i++)
            {
                var thin = ThinExponent > 0f ? Mathf.Clamp(Mathf.Pow(WideStrand / Mathf.Max(widths[i], 1e-6f), ThinExponent), 1f, MaxThinWeight) : 1f;
                weights[i] = Mathf.Lerp(HiddenWeight, 1f, Mathf.Clamp01(visibility[i] / FullyVisible)) * thin;
            }
            widths.Dispose();
            return weights;
        }

        /// <summary>
        /// The fraction of directions around the avatar from which each vertex of <paramref name="target"/> can be seen, past itself and
        /// the solid <paramref name="layers"/>; null when the mesh cannot be read.
        /// </summary>
        internal static float[]? ComputeVisibility(Renderer target, IReadOnlyList<Renderer> layers, LayerGeometryCache cache)
        {
            var geometry = cache.Get(target);
            if (geometry == null || geometry.Vertices.Length == 0) return null;
            using var occluders = new OccluderTriangles();
            occluders.Add(target, geometry);
            foreach (var layer in Occluders(target, geometry.Bounds, layers))
            {
                if (cache.Get(layer) is { } other) occluders.Add(layer, other);
            }
            var vertexCount = geometry.Vertices.Length;
            var directions = new NativeArray<float3>(ViewDirections().ToArray(), Allocator.TempJob);
            var seen = new NativeArray<byte>(vertexCount * directions.Length, Allocator.TempJob);
            new VisibilityJob
            {
                Vertices = geometry.Vertices.Reinterpret<float3>(),
                VertexTriangles = geometry.Triangles,
                Occluders = occluders.Triangles.AsArray(),
                Directions = directions,
                Center = geometry.Bounds.center,
                Radius = geometry.Bounds.extents.magnitude * 1.01f,
                Resolution = Resolution,
                Bias = DepthBias,
                Seen = seen,
            }.Schedule(directions.Length, 1).Complete();
            var result = new float[vertexCount];
            for (int view = 0; view < directions.Length; view++)
            {
                for (int vertex = 0; vertex < vertexCount; vertex++) result[vertex] += seen[view * vertexCount + vertex];
            }
            for (int vertex = 0; vertex < vertexCount; vertex++) result[vertex] /= directions.Length;
            directions.Dispose();
            seen.Dispose();
            return result;
        }

        /// <summary>The layers that can hide parts of a mesh with the given world bounds.</summary>
        internal static IEnumerable<Renderer> Occluders(Renderer target, Bounds bounds, IReadOnlyList<Renderer> layers)
            => layers.Where(layer => layer != null && layer != target && layer.bounds.Intersects(bounds));

        /// <summary>Evenly spread directions, without the ones from far below (nobody looks at hair from there).</summary>
        static IEnumerable<float3> ViewDirections()
        {
            for (int i = 0; i < Directions; i++)
            {
                var y = 1f - (2f * i + 1f) / Directions;
                if (y < -0.75f) continue;
                math.sincos((i + 0.5f) * 2.3999632f, out var sin, out var cos);
                var radius = math.sqrt(1f - y * y);
                yield return new float3(radius * cos, y, radius * sin);
            }
        }

        /// <summary>For one direction each: draws the occluders into a depth buffer and tests the vertices against it.</summary>
        [BurstCompile]
        struct VisibilityJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float3> Vertices;
            [ReadOnly] public NativeArray<int> VertexTriangles;
            [ReadOnly] public NativeArray<float3x3> Occluders;
            [ReadOnly] public NativeArray<float3> Directions;
            public float3 Center;
            public float Radius;
            public int Resolution;
            public float Bias;
            [NativeDisableParallelForRestriction] public NativeArray<byte> Seen;

            public void Execute(int view)
            {
                var direction = Directions[view];
                var right = math.normalize(math.cross(math.abs(direction.y) < 0.95f ? new float3(0, 1, 0) : new float3(1, 0, 0), direction));
                // Rows: pixel x, pixel y, depth (world units, smaller = nearer).
                var scale = Resolution / (2f * Radius);
                var toView = math.transpose(new float3x3(right * scale, math.cross(direction, right) * scale, -direction));
                var offset = new float3(Resolution * 0.5f, Resolution * 0.5f, 0f);
                var depth = new NativeArray<float>(Resolution * Resolution, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                for (int i = 0; i < depth.Length; i++) depth[i] = float.MaxValue;
                foreach (var triangle in Occluders)
                {
                    Draw(depth, math.mul(toView, triangle.c0 - Center) + offset, math.mul(toView, triangle.c1 - Center) + offset, math.mul(toView, triangle.c2 - Center) + offset);
                }
                var first = view * Vertices.Length;
                for (int vertex = 0; vertex < Vertices.Length; vertex++)
                {
                    if (IsSeen(depth, math.mul(toView, Vertices[vertex] - Center) + offset)) Seen[first + vertex] = 1;
                }
                // The middle of a large triangle can be seen between strands that hide its corners.
                for (int i = 0; i + 2 < VertexTriangles.Length; i += 3)
                {
                    int a = VertexTriangles[i], b = VertexTriangles[i + 1], c = VertexTriangles[i + 2];
                    if ((Seen[first + a] & Seen[first + b] & Seen[first + c]) != 0) continue;
                    if (IsSeen(depth, math.mul(toView, (Vertices[a] + Vertices[b] + Vertices[c]) / 3f - Center) + offset))
                    {
                        Seen[first + a] = Seen[first + b] = Seen[first + c] = 1;
                    }
                }
                depth.Dispose();
            }

            /// <summary>The farthest depth around the point counts, so a vertex on an edge or next to a gap is seen.</summary>
            readonly bool IsSeen(NativeArray<float> depth, float3 point)
            {
                var pixel = (int2)math.floor(point.xy);
                for (int y = math.max(pixel.y - 1, 0); y <= math.min(pixel.y + 1, Resolution - 1); y++)
                {
                    for (int x = math.max(pixel.x - 1, 0); x <= math.min(pixel.x + 1, Resolution - 1); x++)
                    {
                        if (depth[y * Resolution + x] >= point.z - Bias) return true;
                    }
                }
                return false;
            }

            readonly void Draw(NativeArray<float> depth, float3 a, float3 b, float3 c)
            {
                var min = (int2)math.max(math.floor(math.min(a.xy, math.min(b.xy, c.xy))), 0f);
                var max = (int2)math.min(math.ceil(math.max(a.xy, math.max(b.xy, c.xy))), Resolution - 1f);
                var area = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                if (area == 0f) return;
                for (int y = min.y; y <= max.y; y++)
                {
                    for (int x = min.x; x <= max.x; x++)
                    {
                        var p = new float2(x + 0.5f, y + 0.5f);
                        var u = ((b.x - p.x) * (c.y - p.y) - (b.y - p.y) * (c.x - p.x)) / area;
                        var v = ((c.x - p.x) * (a.y - p.y) - (c.y - p.y) * (a.x - p.x)) / area;
                        var w = 1f - u - v;
                        if (u < 0f || v < 0f || w < 0f) continue;
                        var z = u * a.z + v * b.z + w * c.z;
                        var index = y * Resolution + x;
                        if (z < depth[index]) depth[index] = z;
                    }
                }
            }
        }
    }
}
