// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
using Unity.Collections;
using Unity.Mathematics;

namespace Touma.MeshSimplification
{
    /// <summary>
    /// Where a merged vertex that does not lie on its edge ends up in a pose. The bones it follows are those of the edge, so its offset
    /// from the edge turns with a triangle beside the edge. Along a straight tube such an offset costs nothing at rest, but once
    /// the tube bends the vertex sticks out of the curve.
    /// </summary>
    struct PoseOffset
    {
        /// <summary>The triangle that carries the offset.</summary>
        int3 triangle;
        /// <summary>The offset in the triangle's frame.</summary>
        float3 offset;
        bool isValid;

        /// <param name="t">Where on the edge from <paramref name="a"/> to <paramref name="b"/> the vertex takes its bones.</param>
        /// <param name="swings">See <see cref="VertexConstraints.SwingingVertices"/>.</param>
        public static PoseOffset Create(NativeArray<float3> positions, NativeArray<int3> triangles, NativeParallelMultiHashMap<int, int> vertexContainingTriangles, int a, int b, float t, float3 position, NativeArray<bool> swings)
        {
            var result = new PoseOffset();
            if (swings.Length == 0 || !(swings[a] || swings[b]))
            {
                return result;
            }
            var difference = position - math.lerp(positions[a], positions[b], t);
            if (math.all(difference == float3.zero))
            {
                return result;
            }
            foreach (var triangleIndex in vertexContainingTriangles.GetValuesForKey(a))
            {
                var candidate = triangles[triangleIndex];
                if (math.any(candidate == b) && TryGetFrame(positions[candidate.x], positions[candidate.y], positions[candidate.z], out var frame))
                {
                    result.triangle = candidate;
                    result.offset = math.mul(math.transpose(frame), difference);
                    result.isValid = true;
                    break;
                }
            }
            return result;
        }

        /// <summary>The offset in the pose whose positions start at <paramref name="start"/>.</summary>
        public readonly float3 InPose(NativeArray<float3> posePositions, int start)
            => isValid && TryGetFrame(posePositions[start + triangle.x], posePositions[start + triangle.y], posePositions[start + triangle.z], out var frame)
                ? math.mul(frame, offset)
                : float3.zero;

        static bool TryGetFrame(float3 p0, float3 p1, float3 p2, out float3x3 frame)
        {
            var edge = math.normalizesafe(p1 - p0);
            var normal = math.normalizesafe(math.cross(edge, p2 - p0));
            frame = new float3x3(edge, math.cross(normal, edge), normal);
            return !math.all(normal == float3.zero);
        }
    }
}
