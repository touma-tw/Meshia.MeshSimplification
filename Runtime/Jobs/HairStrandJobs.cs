// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Plane = Unity.Mathematics.Geometry.Plane;

namespace Touma.MeshSimplification
{
    /// <summary>Tuning of <see cref="MeshSimplifierOptions.PreserveHairStrands"/>.</summary>
    static class HairStrands
    {
        /// <summary>Weight of the plane that keeps a strand's tip where it is, relative to a triangle plane.</summary>
        internal static double TipWeight = 10.0;
        /// <summary>A vertex is a tip when all its edges lie within this angle (cosine) of their common direction.</summary>
        internal static float TipCosine = 0.64f;
        /// <summary>Edges shorter than this fraction of the vertex's longest edge do not tell where the strand goes.</summary>
        internal static float TipShortEdge = 0.35f;
        /// <summary>
        /// Error scale of the vertices next to a tip: they decide how a strand tapers. Without them a thin strand becomes one long
        /// needle that is narrower than the original almost everywhere.
        /// </summary>
        internal static double TaperWeight = 3.0;
        /// <summary>Strands whose vertices weigh at least this much (hidden ones weigh less) are kept whole.</summary>
        internal static float GuardWeight = 0.25f;
    }

    /// <summary>
    /// Moves the vertices to the shape the blend shape weights display, or back (<see cref="Sign"/> -1). Blend shape deltas are
    /// interpolated along with the vertices, so after simplification the same sum gives the base position back.
    /// </summary>
    [BurstCompile]
    struct ApplyBlendShapeWeightsJob : IJob
    {
        public NativeArray<float3> VertexPositionBuffer;
        [ReadOnly]
        public NativeList<BlendShapeData> BlendShapes;
        [ReadOnly]
        public NativeArray<float> Weights;
        public float Sign;

        public void Execute()
        {
            for (int shape = 0; shape < BlendShapes.Length && shape < Weights.Length; shape++)
            {
                var weight = Weights[shape];
                var frames = BlendShapes[shape].Frames;
                if (weight == 0f || frames.Length == 0)
                {
                    continue;
                }
                // The frames around the weight; before the first one the shape grows from zero.
                var next = 0;
                while (next < frames.Length - 1 && weight > frames[next].Weight)
                {
                    next++;
                }
                var previousWeight = next == 0 ? 0f : frames[next - 1].Weight;
                var span = frames[next].Weight - previousWeight;
                var t = span != 0f ? (weight - previousWeight) / span : 1f;
                Add(frames[next], t * Sign);
                if (next > 0)
                {
                    Add(frames[next - 1], (1f - t) * Sign);
                }
            }
        }

        void Add(in BlendShapeFrameData frame, float factor)
        {
            var deltas = frame.DeltaVertices;
            if (deltas.Length != VertexPositionBuffer.Length)
            {
                return;
            }
            for (int i = 0; i < deltas.Length; i++)
            {
                VertexPositionBuffer[i] += deltas[i] * factor;
            }
        }
    }

    /// <summary>
    /// Keeps the tips of strands in place. All surfaces and borders around a pointed tip run along the strand, so the quadric
    /// sees no error when the tip slides back along it and strands get shorter and blunt first. A plane across the
    /// strand through the tip adds the missing direction.
    /// </summary>
    [BurstCompile]
    struct AnchorStrandTipsJob : IJob
    {
        [ReadOnly]
        public NativeArray<float3> VertexPositionBuffer;
        [ReadOnly]
        public NativeArray<int3> Triangles;
        [ReadOnly]
        public NativeParallelMultiHashMap<int, int> VertexContainingTriangles;
        [ReadOnly]
        public NativeParallelMultiHashMap<int, int> VertexSeamPartners;
        public double Weight;
        public double TaperWeight;
        public float Cosine;
        public float ShortEdge;
        public NativeArray<ErrorQuadric> VertexErrorQuadrics;
        /// <summary>May be empty.</summary>
        public NativeArray<AttributeErrorQuadric> VertexAttributeErrorQuadrics;

        public void Execute()
        {
            var edges = new NativeList<float3>(32, Allocator.Temp);
            var nextToTip = new NativeBitArray(VertexPositionBuffer.Length, Allocator.Temp);
            for (int vertex = 0; vertex < VertexPositionBuffer.Length; vertex++)
            {
                edges.Clear();
                AddEdges(vertex, edges);
                if (edges.Length == 0)
                {
                    continue;
                }
                foreach (var partner in VertexSeamPartners.GetValuesForKey(vertex))
                {
                    AddEdges(partner, edges);
                }
                if (!TryGetTip(edges.AsArray(), out var direction))
                {
                    continue;
                }
                foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
                {
                    var triangle = Triangles[triangleIndex];
                    nextToTip.Set(triangle.x, true);
                    nextToTip.Set(triangle.y, true);
                    nextToTip.Set(triangle.z, true);
                }
                var position = VertexPositionBuffer[vertex];
                VertexErrorQuadrics[vertex] += new ErrorQuadric(new Plane(direction, position)) * Weight;
                if (VertexAttributeErrorQuadrics.Length != 0)
                {
                    VertexAttributeErrorQuadrics[vertex] += AttributeErrorQuadric.FromPositionPlane(direction, position) * Weight;
                }
            }
            for (int vertex = 0; vertex < VertexPositionBuffer.Length; vertex++)
            {
                if (!nextToTip.IsSet(vertex))
                {
                    continue;
                }
                VertexErrorQuadrics[vertex] *= TaperWeight;
                if (VertexAttributeErrorQuadrics.Length != 0)
                {
                    VertexAttributeErrorQuadrics[vertex] *= TaperWeight;
                }
            }
        }

        readonly void AddEdges(int vertex, NativeList<float3> edges)
        {
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                var triangle = Triangles[triangleIndex];
                for (int i = 0; i < 3; i++)
                {
                    if (triangle[i] != vertex)
                    {
                        edges.Add(VertexPositionBuffer[triangle[i]] - VertexPositionBuffer[vertex]);
                    }
                }
            }
        }

        readonly bool TryGetTip(NativeArray<float3> edges, out float3 direction)
        {
            direction = default;
            var longest = 0f;
            foreach (var edge in edges)
            {
                longest = math.max(longest, math.length(edge));
            }
            if (longest <= 0f)
            {
                return false;
            }
            var sum = float3.zero;
            foreach (var edge in edges)
            {
                if (math.length(edge) >= longest * ShortEdge)
                {
                    sum += math.normalize(edge);
                }
            }
            direction = math.normalizesafe(sum);
            if (math.all(direction == float3.zero))
            {
                return false;
            }
            foreach (var edge in edges)
            {
                var length = math.length(edge);
                if (length >= longest * ShortEdge && math.dot(edge / length, direction) < Cosine)
                {
                    return false;
                }
            }
            return true;
        }
    }
}
