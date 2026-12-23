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

    /// <summary>
    /// A corner where three or more surfaces meet (the facets of a gem, hard edges, the islands of a texture) has one vertex per
    /// surface. When it slides along an edge, the surfaces beside the edge collapse a triangle; the others have no vertex at the
    /// other end to merge with. Their vertex comes along instead: it moves to the other end with its own texture coordinate and
    /// normal. Without that no such corner could ever move, and faceted parts of a few millimeters kept hundreds of triangles.
    /// </summary>
    static class SeamCorners
    {
        // Development knob (set by the eval server via reflection).
        /// <summary>0 = corners stay, 1 = they slide along seams, 2 = they also move into a surface.</summary>
        internal static int Mode = 1;
        /// <summary>Largest seam group a corner joins (work grows with the size, see <see cref="CollectSeamPartnersJob"/>).</summary>
        public const int MaxGroupSize = 32;
    }

    static class CoveredSurface
    {
        /// <summary>
        /// How much of the gap to a layer on top of it (<see cref="VertexConstraints.CoveredGap"/>) a surface may use up in all;
        /// 0 = not checked.
        /// </summary>
        internal static float GapShare = 0.75f;
    }

    static class NormalError
    {
        /// <summary>
        /// Weight of the normal error of a merge (<see cref="MeshSimplifierOptions.PreserveShading"/>, see
        /// <see cref="NormalQuadric"/>) relative to the squared distance to the original planes.
        /// </summary>
        public const float Weight = 0.5f;

        // Development knob (set by the eval server via reflection).
        internal static float DevWeight = Weight;
    }

    /// <summary>
    /// Groups vertices that share exactly the same position. Unity splits a vertex wherever any attribute is
    /// discontinuous (UV seams, hard normals, material boundaries), so one surface point becomes several vertices.
    /// The simplifier keeps such a group welded: the whole group moves together or not at all, so seams never crack.
    /// </summary>
    /// <remarks>
    /// The work on a group grows with the square (partner pairs) to the cube (merges) of its size. A surface point is split
    /// into a few vertices only, but a mesh can also hide a whole part by collapsing it into one point that a blend shape
    /// opens; welding thousands of unrelated vertices took minutes to hours. Groups above <see cref="MaxGroupSize"/> are
    /// therefore split into the points that stay together in every blend shape, which are the real seams of the hidden part.
    /// </remarks>
    [BurstCompile]
    struct CollectSeamPartnersJob : IJob
    {
        [ReadOnly]
        public NativeArray<float3> VertexPositionBuffer;
        [ReadOnly]
        public NativeBitArray VertexIsDiscardedBits;
        public NativeParallelMultiHashMap<int, int> VertexSeamPartners;
        public bool Enabled;
        /// <summary>Blend shapes of the mesh, to tell apart the points of an oversized group. May be empty.</summary>
        [ReadOnly]
        public NativeList<BlendShapeData> BlendShapes;

        /// <summary>
        /// Largest group welded by position alone. The largest one seen in real avatar meshes is 38 (the tip of a braid).
        /// </summary>
        public const int MaxGroupSize = 64;

        public void Execute()
        {
            VertexSeamPartners.Clear();
            if (!Enabled)
            {
                return;
            }
            var vertexCount = VertexPositionBuffer.Length;
            var verticesByPosition = new NativeParallelMultiHashMap<float3, int>(vertexCount, Allocator.Temp);
            var groupSizes = new NativeHashMap<float3, int>(vertexCount, Allocator.Temp);
            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                if (VertexIsDiscardedBits.IsSet(vertex))
                {
                    continue;
                }
                var key = Key(VertexPositionBuffer[vertex]);
                verticesByPosition.Add(key, vertex);
                groupSizes.TryGetValue(key, out var size);
                groupSizes[key] = size + 1;
            }
            var oversized = new NativeList<int>(Allocator.Temp);
            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                if (VertexIsDiscardedBits.IsSet(vertex))
                {
                    continue;
                }
                var key = Key(VertexPositionBuffer[vertex]);
                if (groupSizes[key] > MaxGroupSize)
                {
                    oversized.Add(vertex);
                    continue;
                }
                foreach (var other in verticesByPosition.GetValuesForKey(key))
                {
                    if (other != vertex)
                    {
                        VertexSeamPartners.Add(vertex, other);
                    }
                }
            }
            if (oversized.Length != 0)
            {
                WeldByBlendShapes(oversized.AsArray());
            }
            oversized.Dispose();
            groupSizes.Dispose();
            verticesByPosition.Dispose();
        }

        /// <summary>
        /// Welds the given vertices where they share the position in the mesh and in every blend shape frame. Groups that
        /// are still oversized have nothing that tells their points apart and stay unwelded: they have no visible seams.
        /// </summary>
        void WeldByBlendShapes(NativeArray<int> vertices)
        {
            var keys = new NativeArray<uint3>(vertices.Length, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < vertices.Length; i++)
            {
                keys[i] = math.hashwide(Key(VertexPositionBuffer[vertices[i]]));
            }
            for (int shape = 0; shape < BlendShapes.Length; shape++)
            {
                var frames = BlendShapes[shape].Frames;
                for (int frame = 0; frame < frames.Length; frame++)
                {
                    var deltas = frames[frame].DeltaVertices;
                    if (deltas.Length != VertexPositionBuffer.Length)
                    {
                        continue;
                    }
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        keys[i] = keys[i] * 0x9E3779B1u + math.hashwide(Key(deltas[vertices[i]]));
                    }
                }
            }

            var verticesByKey = new NativeParallelMultiHashMap<uint3, int>(vertices.Length, Allocator.Temp);
            var groupSizes = new NativeHashMap<uint3, int>(vertices.Length, Allocator.Temp);
            for (int i = 0; i < vertices.Length; i++)
            {
                verticesByKey.Add(keys[i], vertices[i]);
                groupSizes.TryGetValue(keys[i], out var size);
                groupSizes[keys[i]] = size + 1;
            }
            for (int i = 0; i < vertices.Length; i++)
            {
                if (groupSizes[keys[i]] > MaxGroupSize)
                {
                    continue;
                }
                foreach (var other in verticesByKey.GetValuesForKey(keys[i]))
                {
                    if (other != vertices[i])
                    {
                        VertexSeamPartners.Add(vertices[i], other);
                    }
                }
            }
            groupSizes.Dispose();
            verticesByKey.Dispose();
            keys.Dispose();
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
            // One end may be unsplit: that is where a seam ends.
            if (!VertexSeamPartners.ContainsKey(edge.x) && !VertexSeamPartners.ContainsKey(edge.y))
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
