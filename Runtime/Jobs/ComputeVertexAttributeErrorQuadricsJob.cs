using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Touma.MeshSimplification
{
    /// <summary>
    /// Accumulates the per vertex attribute aware quadric by summing the quadrics of incident triangles.
    /// Mirrors <see cref="ComputeVertexErrorQuadricsJob"/>: open border edges are constrained with
    /// position axis planes so the boundary does not drift.
    /// </summary>
    [BurstCompile]
    struct ComputeVertexAttributeErrorQuadricsJob : IJobParallelForDefer
    {
        [ReadOnly]
        public NativeArray<float3> VertexPositionBuffer;
        [ReadOnly]
        public NativeArray<int3> Triangles;
        [ReadOnly]
        public NativeParallelMultiHashMap<int, int> VertexContainingTriangles;
        /// <summary>
        /// Directed true border edges (see <see cref="CollectBorderEdgesJob"/>). Seam edges are not borders: the
        /// surface continues on the other side of the split and seam vertices are kept welded instead.
        /// </summary>
        [ReadOnly]
        public NativeHashSet<int2> BorderEdges;
        public double BorderWeight;
        [ReadOnly]
        public NativeArray<AttributeErrorQuadric> TriangleAttributeErrorQuadrics;
        [WriteOnly]
        public NativeArray<AttributeErrorQuadric> VertexAttributeErrorQuadrics;

        public void Execute(int vertexIndex)
        {
            var vertexErrorQuadric = new AttributeErrorQuadric();
            var vertexPosition = VertexPositionBuffer[vertexIndex];
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertexIndex))
            {
                var triangle = Triangles[triangleIndex];

                int2x2 belongingEdges;
                if (vertexIndex == triangle.x)
                {
                    belongingEdges = new(triangle.xy, triangle.zx);
                }
                else if (vertexIndex == triangle.y)
                {
                    belongingEdges = new(triangle.xy, triangle.yz);
                }
                else if (vertexIndex == triangle.z)
                {
                    belongingEdges = new(triangle.yz, triangle.zx);
                }
                else
                {
                    throw new Exception();
                }

                vertexErrorQuadric += TriangleAttributeErrorQuadrics[triangleIndex];

                if (BorderEdges.Contains(belongingEdges.c0) || BorderEdges.Contains(belongingEdges.c1))
                {
                    var p0 = VertexPositionBuffer[triangle.x];
                    var p1 = VertexPositionBuffer[triangle.y];
                    var p2 = VertexPositionBuffer[triangle.z];
                    var faceNormal = math.normalizesafe(math.cross(p1 - p0, p2 - p0));
                    for (int i = 0; i < 2; i++)
                    {
                        var edge = belongingEdges[i];
                        if (!BorderEdges.Contains(edge))
                        {
                            continue;
                        }
                        var edgeStart = VertexPositionBuffer[edge.x];
                        var edgeEnd = VertexPositionBuffer[edge.y];
                        var boundaryNormal = math.normalizesafe(math.cross(edgeEnd - edgeStart, faceNormal));
                        if (math.all(boundaryNormal == float3.zero))
                        {
                            continue;
                        }
                        vertexErrorQuadric += AttributeErrorQuadric.FromPositionPlane(boundaryNormal, edgeStart) * BorderWeight;
                    }
                }
            }
            VertexAttributeErrorQuadrics[vertexIndex] = vertexErrorQuadric;
        }
    }
}
