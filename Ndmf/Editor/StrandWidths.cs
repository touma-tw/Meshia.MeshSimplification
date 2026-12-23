// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Estimates how wide the surface is around each vertex: the area connected to it within a small ball, divided by the
    /// ball's diameter. For a strand narrower than the ball that is its width (its circumference for a closed tube).
    /// </summary>
    internal static class StrandWidths
    {
        public static void Compute(NativeArray<Vector3> vertices, NativeArray<int> triangles, float radius, NativeArray<float> widths)
        {
            var points = new NativeArray<int>(vertices.Length, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var firsts = new NativeArray<int>(vertices.Length + 1, Allocator.TempJob);
            var incident = new NativeArray<int>(triangles.Length, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var connect = new ConnectJob { Vertices = vertices.Reinterpret<float3>(), Triangles = triangles, Points = points, Firsts = firsts, Incident = incident }.Schedule();
            new WidthJob
            {
                Vertices = vertices.Reinterpret<float3>(), Triangles = triangles, Points = points, Firsts = firsts, Incident = incident, Radius = radius, Widths = widths,
            }.Schedule(vertices.Length, 64, connect).Complete();
            points.Dispose();
            firsts.Dispose();
            incident.Dispose();
        }

        /// <summary>Joins the vertices split by seams into points and lists the triangles around each point.</summary>
        [BurstCompile]
        struct ConnectJob : IJob
        {
            [ReadOnly] public NativeArray<float3> Vertices;
            [ReadOnly] public NativeArray<int> Triangles;
            public NativeArray<int> Points;
            public NativeArray<int> Firsts;
            public NativeArray<int> Incident;

            public void Execute()
            {
                var ids = new NativeHashMap<int3, int>(Vertices.Length, Allocator.Temp);
                for (int i = 0; i < Vertices.Length; i++)
                {
                    // Skinning moves the copies of a split vertex apart by rounding errors.
                    var key = (int3)math.round(Vertices[i] * 1e5f);
                    if (!ids.TryGetValue(key, out var id))
                    {
                        id = ids.Count;
                        ids.Add(key, id);
                    }
                    Points[i] = id;
                }
                foreach (var vertex in Triangles) Firsts[Points[vertex] + 1]++;
                for (int i = 1; i < Firsts.Length; i++) Firsts[i] += Firsts[i - 1];
                var next = new NativeArray<int>(Firsts, Allocator.Temp);
                for (int i = 0; i < Triangles.Length; i++) Incident[next[Points[Triangles[i]]]++] = i / 3;
                next.Dispose();
                ids.Dispose();
            }
        }

        [BurstCompile]
        struct WidthJob : IJobParallelFor
        {
            /// <summary>Triangles looked at per vertex: dense meshes are covered well before.</summary>
            const int MaxTriangles = 256;
            /// <summary>A triangle is measured by the centers of this many squared equal pieces.</summary>
            const int Subdivisions = 5;

            [ReadOnly] public NativeArray<float3> Vertices;
            [ReadOnly] public NativeArray<int> Triangles;
            [ReadOnly] public NativeArray<int> Points;
            [ReadOnly] public NativeArray<int> Firsts;
            [ReadOnly] public NativeArray<int> Incident;
            public float Radius;
            [WriteOnly] public NativeArray<float> Widths;

            public void Execute(int vertex)
            {
                var center = Vertices[vertex];
                var visited = new NativeHashSet<int>(MaxTriangles, Allocator.Temp);
                var queue = new NativeList<int>(MaxTriangles, Allocator.Temp);
                Enqueue(Points[vertex], visited, ref queue);
                var area = 0f;
                for (int i = 0; i < queue.Length; i++)
                {
                    var inside = AreaInside(queue[i], center);
                    area += inside;
                    if (inside <= 0f) continue;
                    for (int corner = 0; corner < 3; corner++) Enqueue(Points[Triangles[queue[i] * 3 + corner]], visited, ref queue);
                }
                Widths[vertex] = area / (2f * Radius);
                visited.Dispose();
                queue.Dispose();
            }

            readonly void Enqueue(int point, NativeHashSet<int> visited, ref NativeList<int> queue)
            {
                for (int i = Firsts[point]; i < Firsts[point + 1] && queue.Length < MaxTriangles; i++)
                {
                    if (visited.Add(Incident[i])) queue.Add(Incident[i]);
                }
            }

            readonly float AreaInside(int triangle, float3 center)
            {
                float3 a = Vertices[Triangles[triangle * 3]], b = Vertices[Triangles[triangle * 3 + 1]], c = Vertices[Triangles[triangle * 3 + 2]];
                var count = 0;
                for (int i = 0; i < Subdivisions; i++)
                {
                    for (int j = 0; j < Subdivisions - i; j++)
                    {
                        if (IsInside(a, b, c, i + 1f / 3f, j + 1f / 3f, center)) count++;
                        if (j < Subdivisions - i - 1 && IsInside(a, b, c, i + 2f / 3f, j + 2f / 3f, center)) count++;
                    }
                }
                return count * math.length(math.cross(b - a, c - a)) * 0.5f / (Subdivisions * Subdivisions);
            }

            readonly bool IsInside(float3 a, float3 b, float3 c, float u, float v, float3 center)
                => math.distancesq(a + (b - a) * (u / Subdivisions) + (c - a) * (v / Subdivisions), center) <= Radius * Radius;
        }
    }
}
