// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// World space surface of one renderer as displayed (posed, blend shapes applied), with search trees over its triangles.
    /// </summary>
    internal sealed class LayerGeometry : IDisposable
    {
        public NativeArray<Vector3> Vertices;
        public NativeArray<Vector3> Normals;
        /// <summary>Vertex indices of the mesh's triangles, in mesh order.</summary>
        public NativeArray<int> Triangles;
        public Bounds Bounds;
        /// <summary>All triangles, to search from other meshes.</summary>
        public TriangleTree Tree;
        /// <summary>Only the triangles that can count as the mesh's own back surface (see <see cref="BuildTreeJob.UsableNormalsOnly"/>).</summary>
        public TriangleTree OwnTree;
        /// <summary>Completes when the trees are ready.</summary>
        public JobHandle Build;

        /// <summary>Reads the renderer's current surface and starts building its trees; null when its mesh cannot be read.</summary>
        public static LayerGeometry? Create(Renderer renderer)
        {
            Mesh? baked = null;
            try
            {
                Mesh mesh;
                Matrix4x4 matrix = default;
                Vector3 position = default;
                Quaternion rotation = default;
                var skinned = renderer as SkinnedMeshRenderer;
                if (skinned != null)
                {
                    if (skinned.sharedMesh == null) return null;
                    mesh = baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                    skinned.BakeMesh(baked);
                    position = skinned.transform.position;
                    rotation = skinned.transform.rotation;
                }
                else if (renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null && filter.sharedMesh.isReadable)
                {
                    mesh = filter.sharedMesh;
                    matrix = renderer.transform.localToWorldMatrix;
                }
                else
                {
                    return null;
                }

                var triangles = new NativeArray<int>(mesh.triangles, Allocator.Persistent);
                var geometry = new LayerGeometry
                {
                    Vertices = new NativeArray<Vector3>(mesh.vertices, Allocator.Persistent),
                    Normals = new NativeArray<Vector3>(mesh.normals, Allocator.Persistent),
                    Triangles = triangles,
                    Tree = new TriangleTree(triangles.Length / 3),
                    OwnTree = new TriangleTree(triangles.Length / 3),
                };
                var bounds = new NativeReference<Bounds>(Allocator.TempJob);
                new ToWorldJob
                {
                    Skinned = skinned != null,
                    Position = position,
                    Rotation = rotation,
                    Matrix = matrix,
                    Vertices = geometry.Vertices,
                    Normals = geometry.Normals,
                    Bounds = bounds,
                }.Run();
                geometry.Bounds = bounds.Value;
                bounds.Dispose();

                var cellSize = LayerProximityWeights.SearchDistance;
                var all = new BuildTreeJob { Vertices = geometry.Vertices, Triangles = triangles, CellSize = cellSize, Tree = geometry.Tree }.Schedule();
                var own = new BuildTreeJob { Vertices = geometry.Vertices, Triangles = triangles, CellSize = cellSize, Tree = geometry.OwnTree, UsableNormalsOnly = true }.Schedule();
                geometry.Build = JobHandle.CombineDependencies(all, own);
                JobHandle.ScheduleBatchedJobs();
                return geometry;
            }
            catch (Exception)
            {
                return null; // Meshes whose data cannot be read are skipped.
            }
            finally
            {
                if (baked != null) Object.DestroyImmediate(baked);
            }
        }

        public void Dispose()
        {
            Build.Complete();
            Vertices.Dispose();
            Normals.Dispose();
            Triangles.Dispose();
            Tree.Dispose();
            OwnTree.Dispose();
        }
    }

    /// <summary>Geometry of the renderers seen so far, so a layer shared by many meshes is prepared once.</summary>
    internal sealed class LayerGeometryCache : IDisposable
    {
        readonly Dictionary<Renderer, LayerGeometry?> geometries = new();

        public LayerGeometry? Get(Renderer renderer)
        {
            if (!geometries.TryGetValue(renderer, out var geometry))
            {
                geometries[renderer] = geometry = LayerGeometry.Create(renderer);
            }
            return geometry;
        }

        public void Remove(Renderer renderer)
        {
            if (geometries.Remove(renderer, out var geometry))
            {
                geometry?.Dispose();
            }
        }

        public void Dispose()
        {
            foreach (var geometry in geometries.Values)
            {
                geometry?.Dispose();
            }
            geometries.Clear();
        }
    }

    internal struct LayerTriangle
    {
        public Vector3 A;
        public Vector3 B;
        public Vector3 C;
        public Vector3 Normal;
    }

    internal struct TriangleTreeNode
    {
        public Vector3 Min;
        public Vector3 Max;
        public Vector3 NormalMin;
        public Vector3 NormalMax;
    }

    /// <summary>
    /// Bounding volume hierarchy laid out as a complete binary tree over Morton ordered triangles:
    /// the children of node <c>i</c> are <c>2i</c> and <c>2i + 1</c>, and the last <see cref="LeafCount"/> nodes hold
    /// <see cref="LeafSize"/> triangles each.
    /// </summary>
    internal struct TriangleTree : IDisposable
    {
        public const int LeafSize = 4;

        public NativeArray<LayerTriangle> Triangles;
        public NativeArray<TriangleTreeNode> Nodes;
        /// <summary>Number of triangles actually stored.</summary>
        public NativeReference<int> Count;

        public TriangleTree(int capacity)
        {
            Triangles = new NativeArray<LayerTriangle>(capacity, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            Nodes = new NativeArray<TriangleTreeNode>(2 * LeavesFor(capacity), Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            Count = new NativeReference<int>(Allocator.Persistent);
        }

        public static int LeavesFor(int count) => Mathf.NextPowerOfTwo(Mathf.Max(1, (count + LeafSize - 1) / LeafSize));

        public void Dispose()
        {
            Triangles.Dispose();
            Nodes.Dispose();
            Count.Dispose();
        }
    }

    [BurstCompile]
    internal struct ToWorldJob : IJob
    {
        public bool Skinned;
        public Vector3 Position;
        public Quaternion Rotation;
        public Matrix4x4 Matrix;
        public NativeArray<Vector3> Vertices;
        public NativeArray<Vector3> Normals;
        public NativeReference<Bounds> Bounds;

        public void Execute()
        {
            for (int i = 0; i < Vertices.Length; i++)
            {
                Vertices[i] = Skinned ? Position + Rotation * Vertices[i] : Matrix.MultiplyPoint3x4(Vertices[i]);
            }
            for (int i = 0; i < Normals.Length; i++)
            {
                Normals[i] = Skinned ? Rotation * Normals[i] : Matrix.MultiplyVector(Normals[i]).normalized;
            }
            if (Vertices.Length == 0) return;
            var bounds = new Bounds(Vertices[0], Vector3.zero);
            for (int i = 0; i < Vertices.Length; i++)
            {
                bounds.Encapsulate(Vertices[i]);
            }
            Bounds.Value = bounds;
        }
    }

    [BurstCompile]
    internal struct BuildTreeJob : IJob
    {
        [ReadOnly] public NativeArray<Vector3> Vertices;
        [ReadOnly] public NativeArray<int> Triangles;
        public float CellSize;
        /// <summary>
        /// Leaves out triangles without a usable normal. <see cref="Vector3.normalized"/> returns zero for the cross product
        /// of edges shorter than about 3 mm, so such triangles never face away from anything and cannot be a back surface.
        /// </summary>
        public bool UsableNormalsOnly;
        public TriangleTree Tree;

        public void Execute()
        {
            var triangles = new NativeArray<LayerTriangle>(Triangles.Length / 3, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var count = 0;
            var inverseCell = 1f / CellSize;
            var low = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var high = -low;
            for (int i = 0; i + 2 < Triangles.Length; i += 3)
            {
                var a = Vertices[Triangles[i]];
                var b = Vertices[Triangles[i + 1]];
                var c = Vertices[Triangles[i + 2]];
                var normal = Vector3.Cross(b - a, c - a).normalized;
                if (UsableNormalsOnly && normal == default) continue;
                var min = Vector3.Min(a, Vector3.Min(b, c));
                var max = Vector3.Max(a, Vector3.Max(b, c));
                var cellMin = Vector3Int.FloorToInt(min * inverseCell);
                var cellMax = Vector3Int.FloorToInt(max * inverseCell);
                if ((long)(cellMax.x - cellMin.x + 1) * (cellMax.y - cellMin.y + 1) * (cellMax.z - cellMin.z + 1) > 512)
                {
                    continue; // huge triangles (floors, planes) are not clothing layers
                }
                var sum = a + b + c;
                if (float.IsNaN(sum.x + sum.y + sum.z) || float.IsInfinity(sum.x + sum.y + sum.z)) continue;
                triangles[count++] = new LayerTriangle { A = a, B = b, C = c, Normal = normal };
                low = Vector3.Min(low, min);
                high = Vector3.Max(high, max);
            }
            Tree.Count.Value = count;

            var keys = new NativeArray<ulong>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var size = high - low;
            var scale = 1023f / Mathf.Max(Mathf.Max(size.x, Mathf.Max(size.y, size.z)), 1e-9f);
            for (int i = 0; i < count; i++)
            {
                var t = triangles[i];
                var p = ((t.A + t.B + t.C) / 3f - low) * scale;
                keys[i] = (ulong)(Spread(p.x) << 2 | Spread(p.y) << 1 | Spread(p.z)) << 32 | (uint)i;
            }
            keys.Sort();
            for (int i = 0; i < count; i++)
            {
                Tree.Triangles[i] = triangles[(int)(uint)keys[i]];
            }

            var leaves = TriangleTree.LeavesFor(count);
            var nodes = Tree.Nodes;
            for (int leaf = 0; leaf < leaves; leaf++)
            {
                var infinity = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                var node = new TriangleTreeNode { Min = infinity, Max = -infinity, NormalMin = infinity, NormalMax = -infinity };
                for (int i = leaf * TriangleTree.LeafSize, end = Mathf.Min(count, i + TriangleTree.LeafSize); i < end; i++)
                {
                    var t = Tree.Triangles[i];
                    node.Min = Vector3.Min(node.Min, Vector3.Min(t.A, Vector3.Min(t.B, t.C)));
                    node.Max = Vector3.Max(node.Max, Vector3.Max(t.A, Vector3.Max(t.B, t.C)));
                    node.NormalMin = Vector3.Min(node.NormalMin, t.Normal);
                    node.NormalMax = Vector3.Max(node.NormalMax, t.Normal);
                }
                nodes[leaves + leaf] = node;
            }
            for (int i = leaves - 1; i > 0; i--)
            {
                var left = nodes[2 * i];
                var right = nodes[2 * i + 1];
                nodes[i] = new TriangleTreeNode
                {
                    Min = Vector3.Min(left.Min, right.Min),
                    Max = Vector3.Max(left.Max, right.Max),
                    NormalMin = Vector3.Min(left.NormalMin, right.NormalMin),
                    NormalMax = Vector3.Max(left.NormalMax, right.NormalMax),
                };
            }
        }

        /// <summary>Spreads the low 10 bits so two zero bits separate each of them.</summary>
        static uint Spread(float value)
        {
            var x = (uint)Mathf.Clamp(value, 0f, 1023f);
            x = (x | x << 16) & 0x030000FF;
            x = (x | x << 8) & 0x0300F00F;
            x = (x | x << 4) & 0x030C30C3;
            return (x | x << 2) & 0x09249249;
        }
    }

    /// <summary>Lowers each vertex's squared distance to the nearest triangle of a tree, if one is closer.</summary>
    [BurstCompile]
    internal struct NearestSurfaceJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<Vector3> Vertices;
        [ReadOnly] public NativeArray<Vector3> Normals;
        public bool HasNormals;
        [ReadOnly] public TriangleTree Tree;
        /// <summary>Only triangles whose normal and the vertex normal have a dot product below <see cref="BackFaceDot"/> count.</summary>
        public bool BackFacesOnly;
        /// <summary>Only triangles that cover the vertex count: they face the same way, and the vertex is behind them.</summary>
        public bool CoveringOnly;
        public float BackFaceDot;
        /// <summary>Squared distance at which the search may stop: anything closer gives the same limit.</summary>
        public float CloseEnough;
        public NativeArray<float> SquaredDistances;

        public void Execute(int index)
        {
            var count = Tree.Count.Value;
            var best = SquaredDistances[index];
            if (count == 0 || best <= CloseEnough) return;
            var point = Vertices[index];
            var pointNormal = HasNormals ? Normals[index] : Vector3.zero;
            var leaves = TriangleTree.LeavesFor(count);
            var stack = new FixedList512Bytes<int>();
            stack.Add(1);
            while (stack.Length > 0)
            {
                var node = stack[stack.Length - 1];
                stack.Length--;
                if (!CanImprove(node, point, pointNormal, best, out _)) continue;
                if (node >= leaves)
                {
                    var first = (node - leaves) * TriangleTree.LeafSize;
                    for (int i = first, end = Mathf.Min(count, first + TriangleTree.LeafSize); i < end; i++)
                    {
                        var t = Tree.Triangles[i];
                        if (BackFacesOnly && Vector3.Dot(t.Normal, pointNormal) >= BackFaceDot)
                        {
                            continue; // the vertex's own sheet, not a surface behind it
                        }
                        if (CoveringOnly && (Vector3.Dot(t.Normal, pointNormal) < 0.5f || Vector3.Dot(t.Normal, point - t.A) > 0f))
                        {
                            continue;
                        }
                        best = Mathf.Min(best, (ClosestPointOnTriangle(point, t.A, t.B, t.C) - point).sqrMagnitude);
                    }
                    if (best <= CloseEnough) break;
                    continue;
                }
                var left = CanImprove(2 * node, point, pointNormal, best, out var leftDistance);
                var right = CanImprove(2 * node + 1, point, pointNormal, best, out var rightDistance);
                // The nearer child is searched first (pushed last).
                var leftFirst = leftDistance <= rightDistance;
                if (leftFirst ? right : left) stack.Add(leftFirst ? 2 * node + 1 : 2 * node);
                if (leftFirst ? left : right) stack.Add(leftFirst ? 2 * node : 2 * node + 1);
            }
            SquaredDistances[index] = best;
        }

        readonly bool CanImprove(int index, Vector3 point, Vector3 pointNormal, float best, out float distance)
        {
            var node = Tree.Nodes[index];
            distance = float.PositiveInfinity;
            if (node.Min.x > node.Max.x) return false; // empty
            var outside = Vector3.Max(Vector3.Max(node.Min - point, point - node.Max), Vector3.zero);
            distance = outside.sqrMagnitude;
            // Small margins so rounding in the bounds never hides a triangle.
            if (distance * 0.9999f > best) return false;
            if (!BackFacesOnly) return true;
            var lowest = Mathf.Min(node.NormalMin.x * pointNormal.x, node.NormalMax.x * pointNormal.x)
                + Mathf.Min(node.NormalMin.y * pointNormal.y, node.NormalMax.y * pointNormal.y)
                + Mathf.Min(node.NormalMin.z * pointNormal.z, node.NormalMax.z * pointNormal.z);
            return lowest < BackFaceDot + 1e-4f;
        }

        // Ericson, Real-Time Collision Detection, 5.1.5.
        static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            var ab = b - a;
            var ac = c - a;
            var ap = p - a;
            var d1 = Vector3.Dot(ab, ap);
            var d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;
            var bp = p - b;
            var d3 = Vector3.Dot(ab, bp);
            var d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;
            var vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
            var cp = p - c;
            var d5 = Vector3.Dot(ab, cp);
            var d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;
            var vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
            var va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
            var denominator = 1f / (va + vb + vc);
            var v = vb * denominator;
            var w = vc * denominator;
            return a + ab * v + ac * w;
        }
    }
}
