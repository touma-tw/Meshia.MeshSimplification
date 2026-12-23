// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Touma.MeshSimplification
{
    /// <summary>
    /// Builds every vertex's <see cref="NormalQuadric"/> from its incident triangles. Vertices split by a UV seam only (same position
    /// and normal) share the triangles of both sides, so their normals stay equal and no shading edge appears along the seam.
    /// </summary>
    [BurstCompile]
    struct ComputeVertexNormalQuadricsJob : IJobParallelFor
    {
        /// <summary>Seam partners whose normals have at least this dot product belong to one smooth surface.</summary>
        public const float SmoothDot = 0.9999f;

        [ReadOnly]
        public NativeArray<float3> VertexPositionBuffer;
        [ReadOnly]
        public NativeArray<float4> VertexNormalBuffer;
        [ReadOnly]
        public NativeArray<int3> Triangles;
        [ReadOnly]
        public NativeParallelMultiHashMap<int, int> VertexContainingTriangles;
        [ReadOnly]
        public NativeParallelMultiHashMap<int, int> VertexSeamPartners;
        [WriteOnly]
        public NativeArray<NormalQuadric> VertexNormalQuadrics;

        public void Execute(int vertex)
        {
            var quadric = new NormalQuadric();
            if (VertexNormalBuffer.Length == VertexPositionBuffer.Length)
            {
                AddTriangles(vertex, ref quadric);
                foreach (var partner in VertexSeamPartners.GetValuesForKey(vertex))
                {
                    if (math.dot(VertexNormalBuffer[vertex].xyz, VertexNormalBuffer[partner].xyz) >= SmoothDot)
                    {
                        AddTriangles(partner, ref quadric);
                    }
                }
            }
            VertexNormalQuadrics[vertex] = quadric;
        }

        readonly void AddTriangles(int vertex, ref NormalQuadric quadric)
        {
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                var t = Triangles[triangleIndex];
                quadric += NormalQuadric.FromTriangle(VertexPositionBuffer[t.x], VertexPositionBuffer[t.y], VertexPositionBuffer[t.z],
                    VertexNormalBuffer[t.x].xyz, VertexNormalBuffer[t.y].xyz, VertexNormalBuffer[t.z].xyz);
            }
        }
    }
}
