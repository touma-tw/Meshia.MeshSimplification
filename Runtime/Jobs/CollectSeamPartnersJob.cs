// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace Touma.MeshSimplification
{
    static class BorderConstraint
    {
        /// <summary>
        /// Weight of the plane through a border edge, perpendicular to its triangle, relative to a triangle plane.
        /// </summary>
        public const double Weight = 10.0;

        // Development knobs (set by the eval server via reflection).
        internal static double DevWeight = Weight;
        internal static bool DevWeldSeams = true;
    }

    static class NormalError
    {
        /// <summary>
        /// Weight of the shading term of a merge (<see cref="MeshSimplifierOptions.PreserveShading"/>): edge length squared
        /// times the normal deviation (1 - cos) of both vertices from the interpolated normal. Without it, low poly parts
        /// shaded round by smooth normals (straps, metal trims) look flat to the quadric and lose the vertices that carry
        /// their highlights. The value is empirical: 1e4 starts to help a gold strap, 1e5 keeps its reflections; applied to
        /// every mesh it hurts faces and hair, hence an opt-in option.
        /// </summary>
        public const float Weight = 1e5f;

        // Development knob (set by the eval server via reflection).
        internal static float DevWeight = Weight;
    }

    /// <summary>
    /// Groups vertices that share exactly the same position. Unity splits a vertex wherever any attribute is
    /// discontinuous (UV seams, hard normals, material boundaries), so one surface point becomes several vertices.
    /// The simplifier keeps such a group welded: the whole group moves together or not at all, so seams never crack.
    /// </summary>
    [BurstCompile]
    struct CollectSeamPartnersJob : IJob
    {
        [ReadOnly]
        public NativeArray<float3> VertexPositionBuffer;
        [ReadOnly]
        public NativeBitArray VertexIsDiscardedBits;
        public NativeParallelMultiHashMap<int, int> VertexSeamPartners;
        public bool Enabled;

        public void Execute()
        {
            VertexSeamPartners.Clear();
            if (!Enabled)
            {
                return;
            }
            var vertexCount = VertexPositionBuffer.Length;
            var verticesByPosition = new NativeParallelMultiHashMap<float3, int>(vertexCount, Allocator.Temp);
            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                if (VertexIsDiscardedBits.IsSet(vertex))
                {
                    continue;
                }
                verticesByPosition.Add(Key(VertexPositionBuffer[vertex]), vertex);
            }
            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                if (VertexIsDiscardedBits.IsSet(vertex))
                {
                    continue;
                }
                foreach (var other in verticesByPosition.GetValuesForKey(Key(VertexPositionBuffer[vertex])))
                {
                    if (other != vertex)
                    {
                        VertexSeamPartners.Add(vertex, other);
                    }
                }
            }
            verticesByPosition.Dispose();
        }

        // -0 and +0 compare equal but hash differently.
        static float3 Key(float3 position) => math.select(position, float3.zero, position == float3.zero);
    }

    /// <summary>
    /// Collects the directed edges that are true open borders (hems, cuts, holes): edges without a twin
    /// that are not seam edges either. A seam edge has its twin on the other side of the split, between
    /// the seam partners of its endpoints.
    /// </summary>
    [BurstCompile]
    struct CollectBorderEdgesJob : IJob
    {
        [ReadOnly]
        public NativeHashSet<int2> Edges;
        [ReadOnly]
        public NativeParallelMultiHashMap<int, int> VertexSeamPartners;
        public NativeHashSet<int2> BorderEdges;

        public void Execute()
        {
            BorderEdges.Clear();
            foreach (var edge in Edges)
            {
                if (Edges.Contains(edge.yx))
                {
                    continue;
                }
                if (IsSeamEdge(edge))
                {
                    continue;
                }
                BorderEdges.Add(edge);
            }
        }

        readonly bool IsSeamEdge(int2 edge)
        {
            if (!VertexSeamPartners.ContainsKey(edge.x) || !VertexSeamPartners.ContainsKey(edge.y))
            {
                return false;
            }
            using var xs = Ring(edge.x);
            using var ys = Ring(edge.y);
            foreach (var x in xs)
            {
                foreach (var y in ys)
                {
                    if (x == edge.x && y == edge.y)
                    {
                        continue;
                    }
                    if (Edges.Contains(new int2(y, x)) || Edges.Contains(new int2(x, y)))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        readonly UnsafeList<int> Ring(int vertex)
        {
            var ring = new UnsafeList<int>(4, Allocator.Temp);
            ring.Add(vertex);
            foreach (var partner in VertexSeamPartners.GetValuesForKey(vertex))
            {
                ring.Add(partner);
            }
            return ring;
        }
    }
}
