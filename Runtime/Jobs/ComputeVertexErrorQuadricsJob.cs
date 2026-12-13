using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Plane = Unity.Mathematics.Geometry.Plane;
namespace Touma.MeshSimplification
{
    [BurstCompile]
    struct ComputeVertexErrorQuadricsJob : IJobParallelForDefer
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
        public NativeArray<ErrorQuadric> TriangleErrorQuadrics;
        [WriteOnly]
        public NativeArray<ErrorQuadric> VertexErrorQuadrics;
        public void Execute(int vertexIndex)
        {
            var vertexErrorQuadric = new ErrorQuadric();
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


                vertexErrorQuadric += TriangleErrorQuadrics[triangleIndex];

                // Garland-Heckbert boundary constraint: a plane through each incident border edge, perpendicular
                // to the triangle. It keeps the border curve in place while still allowing collapses along it.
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
                        vertexErrorQuadric += new ErrorQuadric(new Plane(boundaryNormal, edgeStart)) * BorderWeight;
                    }
                }
            }
            VertexErrorQuadrics[vertexIndex] = vertexErrorQuadric;
        }
    }
}


