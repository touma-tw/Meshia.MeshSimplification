// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Touma.MeshSimplification
{
    /// <summary>
    /// Finds the connected parts of the mesh (seam groups count as connected), marks the small ones (bounds diagonal
    /// at most <see cref="SmallPartSizeRatio"/> of the largest part), so the simplifier can
    /// keep each small part from being reduced more than the mesh as a whole (see <c>SimplifyJob</c>).
    /// Optionally also scales each vertex's error by <c>(largest diagonal / part diagonal) ^ exponent</c>.
    /// </summary>
    /// <remarks>
    /// The quadric error is an absolute distance, so cutting a 5 mm eyelet into an octagon costs about as much as
    /// a 0.3 mm bump on a large panel, although the eyelet visibly changes shape. Scaling the error of small parts
    /// makes the error relative to the size of the part it belongs to.
    /// </remarks>
    [BurstCompile]
    struct ComputePartSizeWeightsJob : IJob
    {
        [ReadOnly]
        public NativeArray<float3> VertexPositionBuffer;
        [ReadOnly]
        public NativeArray<int3> Triangles;
        [ReadOnly]
        public NativeParallelMultiHashMap<int, int> VertexSeamPartners;
        public float Exponent;
        public float SmallPartSizeRatio;
        public NativeArray<double> VertexWeights;
        /// <summary>Per vertex: the id of its small part, or -1 when it belongs to a large part.</summary>
        public NativeArray<int> VertexPartIds;

        public void Execute()
        {
            var vertexCount = VertexPositionBuffer.Length;
            var parents = new NativeArray<int>(vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < vertexCount; i++)
            {
                parents[i] = i;
            }
            var used = new NativeBitArray(vertexCount, Allocator.Temp);
            foreach (var triangle in Triangles)
            {
                Union(parents, triangle.x, triangle.y);
                Union(parents, triangle.y, triangle.z);
                used.Set(triangle.x, true);
                used.Set(triangle.y, true);
                used.Set(triangle.z, true);
            }
            if (VertexSeamPartners.IsCreated)
            {
                for (int vertex = 0; vertex < vertexCount; vertex++)
                {
                    foreach (var partner in VertexSeamPartners.GetValuesForKey(vertex))
                    {
                        Union(parents, vertex, partner);
                    }
                }
            }

            var minimums = new NativeArray<float3>(vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var maximums = new NativeArray<float3>(vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < vertexCount; i++)
            {
                minimums[i] = new float3(float.MaxValue);
                maximums[i] = new float3(float.MinValue);
            }
            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                if (!used.IsSet(vertex))
                {
                    continue;
                }
                var root = Find(parents, vertex);
                minimums[root] = math.min(minimums[root], VertexPositionBuffer[vertex]);
                maximums[root] = math.max(maximums[root], VertexPositionBuffer[vertex]);
            }

            var largest = 0f;
            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                if (used.IsSet(vertex) && parents[vertex] == vertex)
                {
                    largest = math.max(largest, math.distance(minimums[vertex], maximums[vertex]));
                }
            }

            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                var weight = 1.0;
                VertexPartIds[vertex] = -1;
                if (used.IsSet(vertex) && largest > 0f)
                {
                    var root = Find(parents, vertex);
                    var size = math.max(math.distance(minimums[root], maximums[root]), largest * 1e-3f);
                    if (Exponent > 0f)
                    {
                        weight = math.min(math.pow((double)largest / size, Exponent), 1e6);
                    }
                    if (size <= largest * SmallPartSizeRatio)
                    {
                        VertexPartIds[vertex] = root;
                    }
                }
                VertexWeights[vertex] *= weight;
            }

            parents.Dispose();
            used.Dispose();
            minimums.Dispose();
            maximums.Dispose();
        }

        static int Find(NativeArray<int> parents, int vertex)
        {
            while (parents[vertex] != vertex)
            {
                parents[vertex] = parents[parents[vertex]];
                vertex = parents[vertex];
            }
            return vertex;
        }

        static void Union(NativeArray<int> parents, int a, int b)
        {
            a = Find(parents, a);
            b = Find(parents, b);
            if (a != b)
            {
                parents[math.max(a, b)] = math.min(a, b);
            }
        }
    }

    /// <summary>
    /// Initializes the per vertex weights to 1, or to caller supplied weights when given.
    /// </summary>
    [BurstCompile]
    struct InitializeVertexWeightsJob : IJob
    {
        [ReadOnly]
        public NativeArray<float> ExternalWeights;
        public NativeArray<double> VertexWeights;

        public void Execute()
        {
            for (int i = 0; i < VertexWeights.Length; i++)
            {
                VertexWeights[i] = ExternalWeights.Length == VertexWeights.Length ? math.max(ExternalWeights[i], 0f) : 1.0;
            }
        }
    }

    /// <summary>
    /// Multiplies each vertex's quadrics by its weight.
    /// </summary>
    [BurstCompile]
    struct ScaleVertexQuadricsJob : IJobParallelForDefer
    {
        [ReadOnly]
        public NativeArray<double> VertexWeights;
        public NativeArray<ErrorQuadric> VertexErrorQuadrics;
        [NativeDisableParallelForRestriction]
        public NativeArray<AttributeErrorQuadric> VertexAttributeErrorQuadrics;

        public void Execute(int vertex)
        {
            var weight = VertexWeights[vertex];
            if (weight == 1.0)
            {
                return;
            }
            VertexErrorQuadrics[vertex] = VertexErrorQuadrics[vertex] * weight;
            if (VertexAttributeErrorQuadrics.Length == VertexErrorQuadrics.Length)
            {
                VertexAttributeErrorQuadrics[vertex] = VertexAttributeErrorQuadrics[vertex] * weight;
            }
        }
    }

    /// <summary>
    /// Number of triangle planes in each vertex's initial quadric, to turn the quadric error into an RMS distance.
    /// </summary>
    [BurstCompile]
    struct CountVertexPlanesJob : IJobParallelFor
    {
        [ReadOnly]
        public NativeParallelMultiHashMap<int, int> VertexContainingTriangles;
        public NativeArray<int> VertexPlaneCounts;

        public void Execute(int vertex)
        {
            VertexPlaneCounts[vertex] = VertexContainingTriangles.CountValuesForKey(vertex);
        }
    }

    /// <summary>
    /// Builds, for each sample pose, every vertex's quadric from its incident triangles at their posed positions.
    /// Layout: pose-major, <c>pose * vertexCount + vertex</c>.
    /// </summary>
    [BurstCompile]
    struct ComputePoseQuadricsJob : IJobParallelFor
    {
        [ReadOnly]
        public NativeArray<float3> PosePositions;
        [ReadOnly]
        public NativeArray<int3> Triangles;
        [ReadOnly]
        public NativeParallelMultiHashMap<int, int> VertexContainingTriangles;
        public int VertexCount;
        public int PoseCount;
        [NativeDisableParallelForRestriction]
        public NativeArray<ErrorQuadric> PoseQuadrics;

        public void Execute(int vertex)
        {
            for (int pose = 0; pose < PoseCount; pose++)
            {
                var offset = pose * VertexCount;
                var quadric = new ErrorQuadric();
                foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
                {
                    var triangle = Triangles[triangleIndex];
                    var p0 = PosePositions[offset + triangle.x];
                    var p1 = PosePositions[offset + triangle.y];
                    var p2 = PosePositions[offset + triangle.z];
                    var normal = math.normalizesafe(math.cross(p1 - p0, p2 - p0));
                    if (math.all(normal == float3.zero))
                    {
                        continue;
                    }
                    quadric += new ErrorQuadric(new Unity.Mathematics.Geometry.Plane(normal, p0));
                }
                PoseQuadrics[offset + vertex] = quadric;
            }
        }
    }

    /// <summary>
    /// Multiplies the pose quadrics by the caller supplied vertex weights, like the errors at rest.
    /// </summary>
    [BurstCompile]
    struct ScalePoseQuadricsJob : IJobParallelFor
    {
        [ReadOnly]
        public NativeArray<float> VertexWeights;
        public NativeArray<ErrorQuadric> PoseQuadrics;

        public void Execute(int index)
        {
            PoseQuadrics[index] = PoseQuadrics[index] * math.max(VertexWeights[index % VertexWeights.Length], 0f);
        }
    }
}
