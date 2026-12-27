using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Touma.MeshSimplification;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.TestTools;

namespace Touma.MeshSimplification.Tests
{
    public class MeshSimplifierTests
    {
        // Exercise all entry points and ensure the opt-in does not affect public calls.
        [TestCase("sync")]
        [TestCase("batch")]
        [TestCase("async")]
        public async Task MeshUtilityAccessIsExplicitAndEditorOnly(string entryPoint)
        {
            var source = Object.Instantiate(GetPrimitiveMesh(PrimitiveType.Sphere));
            Mesh destination = new();
            source.UploadMeshData(true);
            Assert.IsFalse(source.isReadable);
            var target = new MeshSimplificationTarget
            {
                Kind = MeshSimplificationTargetKind.RelativeVertexCount,
                Value = 0.5f,
            };
            var parameters = new (Mesh, MeshSimplificationTarget, MeshSimplifierOptions, BitArray, Mesh)[]
            {
                (source, target, MeshSimplifierOptions.Default, null, destination),
            };
            try
            {
                Assert.ThrowsAsync<System.InvalidOperationException>(async () => await RunPublic());
#if UNITY_EDITOR
                await RunInternal();
                Assert.Greater(destination.vertexCount, 0);
                Assert.LessOrEqual(destination.vertexCount, source.vertexCount * 0.5f);
#else
                Assert.ThrowsAsync<System.PlatformNotSupportedException>(async () => await RunInternal());
#endif
                Assert.ThrowsAsync<System.InvalidOperationException>(async () => await RunPublic());
            }
            finally
            {
                Object.Destroy(source);
                Object.Destroy(destination);
            }

            Task RunPublic()
            {
                switch (entryPoint)
                {
                    case "sync":
                        MeshSimplifier.Simplify(source, target, MeshSimplifierOptions.Default, destination);
                        return Task.CompletedTask;
                    case "batch":
                        MeshSimplifier.SimplifyBatch(parameters);
                        return Task.CompletedTask;
                    default:
                        return MeshSimplifier.SimplifyAsync(source, target, MeshSimplifierOptions.Default, destination);
                }
            }

            Task RunInternal()
            {
                switch (entryPoint)
                {
                    case "sync":
                        MeshSimplifier.Simplify(source, target, MeshSimplifierOptions.Default, null, destination, useMeshUtility: true);
                        return Task.CompletedTask;
                    case "batch":
                        MeshSimplifier.SimplifyBatch(parameters, useMeshUtility: true);
                        return Task.CompletedTask;
                    default:
                        return MeshSimplifier.SimplifyAsync(source, target, MeshSimplifierOptions.Default, null, destination, useMeshUtility: true);
                }
            }
        }

        static Mesh GetPrimitiveMesh(PrimitiveType type)
        {
            var gameObject = GameObject.CreatePrimitive(type);
            var mesh = gameObject.GetComponent<MeshFilter>().sharedMesh;
            Object.Destroy(gameObject);
            return mesh;
        }

        // Options matching the original engine behavior (all appearance-preserving features disabled).
        // The reduction-bound assertions below depend on the aggressive legacy behavior, so they pin
        // these options explicitly instead of relying on Default (which now enables some of them).
        static MeshSimplifierOptions CoreEngineOptions
        {
            get
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveSubMeshBoundaries = false;
                options.PreserveUVSeams = false;
                options.ConstrainOptimalPosition = false;
                options.UseAttributeAwareError = false;
                return options;
            }
        }
        [TestCase(PrimitiveType.Sphere)]
        [TestCase(PrimitiveType.Capsule)]
        [TestCase(PrimitiveType.Cylinder)]
        public async Task ShouldSimplifyPrimitive(PrimitiveType type)
        {
            var mesh = GetPrimitiveMesh(type);

            MeshSimplificationTarget target = new()
            {
                Kind = MeshSimplificationTargetKind.RelativeVertexCount,
                Value = 0.5f,
            };
            Mesh simplifiedMesh = new();
            await MeshSimplifier.SimplifyAsync(mesh, target, CoreEngineOptions, simplifiedMesh);
            Assert.LessOrEqual(simplifiedMesh.vertexCount, mesh.vertexCount * 0.5f);
            Object.Destroy(simplifiedMesh);
        }
        [TestCase(PrimitiveType.Sphere)]
        [TestCase(PrimitiveType.Capsule)]
        [TestCase(PrimitiveType.Cylinder)]
        public async Task ShouldSimplifyPrimitiveIncrementally(PrimitiveType type)
        {
            var allocator = Allocator.Persistent;
            var mesh = GetPrimitiveMesh(type);
            using var blendShapes = BlendShapeData.GetMeshBlendShapes(mesh, allocator);

            Assert.Zero(blendShapes.Length, "Primitive meshes should not have blend shapes by default.");
            var meshDataArray = Mesh.AcquireReadOnlyMeshData(mesh);
            var meshData = meshDataArray[0];

            using MeshSimplifier meshSimplifier = new(allocator);

            var load = meshSimplifier.ScheduleLoadMeshData(meshData, CoreEngineOptions);

            while (!load.IsCompleted)
            {
                await Task.Yield();
            }

            load.Complete();

            Mesh simplifiedMesh1 = await SimplifyToTarget(new()
            {
                Kind = MeshSimplificationTargetKind.RelativeVertexCount,
                Value = 0.5f,
            });

            Assert.LessOrEqual(simplifiedMesh1.vertexCount, mesh.vertexCount * 0.5f);

            Object.Destroy(simplifiedMesh1);
            Mesh simplifiedMesh2 = await SimplifyToTarget(new()
            {
                Kind = MeshSimplificationTargetKind.RelativeVertexCount,
                Value = 0.3f,
            });

            Assert.LessOrEqual(simplifiedMesh2.vertexCount, mesh.vertexCount * 0.3f);
            Object.Destroy(simplifiedMesh2);

            async Task<Mesh> SimplifyToTarget(MeshSimplificationTarget target)
            {
                var destinationMeshDataArray = Mesh.AllocateWritableMeshData(1);
                var destinationMeshData = destinationMeshDataArray[0];

                Mesh simplifiedMesh = new();
                var simplify = meshSimplifier.ScheduleSimplify(meshData, blendShapes, target, new JobHandle());

                using NativeList<BlendShapeData> destinationBlendShapes = new(allocator);
                var write = meshSimplifier.ScheduleWriteMeshData(meshData, blendShapes, destinationMeshData, destinationBlendShapes, simplify);

                while (!write.IsCompleted)
                {
                    await Task.Yield();
                }

                write.Complete();

                Assert.Zero(destinationBlendShapes.Length, "Primitive meshes should not have blend shapes after simplification.");

                Mesh.ApplyAndDisposeWritableMeshData(destinationMeshDataArray, simplifiedMesh);
                return simplifiedMesh;
            }
        }
        [TestCase(PrimitiveType.Sphere)]
        [TestCase(PrimitiveType.Capsule)]
        [TestCase(PrimitiveType.Cylinder)]
        public async Task ShouldSimplifyPrimitiveWithDuplicatedSubMeshes(PrimitiveType type)
        {
            var mesh = Object.Instantiate(GetPrimitiveMesh(type));
            var originalSubMeshCount = mesh.subMeshCount;
            mesh.subMeshCount += 1;
            mesh.SetTriangles(mesh.GetTriangles(originalSubMeshCount - 1), originalSubMeshCount);

            MeshSimplificationTarget target = new()
            {
                Kind = MeshSimplificationTargetKind.RelativeVertexCount,
                Value = 0.5f,
            };
            Mesh simplifiedMesh = new();
            await MeshSimplifier.SimplifyAsync(mesh, target, CoreEngineOptions, simplifiedMesh);
            Assert.LessOrEqual(simplifiedMesh.vertexCount, mesh.vertexCount * 0.5f);
            Object.Destroy(mesh);
            Object.Destroy(simplifiedMesh);
        }

        [TestCase(PrimitiveType.Sphere)]
        [TestCase(PrimitiveType.Capsule)]
        [TestCase(PrimitiveType.Cylinder)]
        public async Task ShouldSimplifyPrimitiveWithDefaultOptions(PrimitiveType type)
        {
            var mesh = GetPrimitiveMesh(type);

            MeshSimplificationTarget target = new()
            {
                Kind = MeshSimplificationTargetKind.RelativeVertexCount,
                Value = 0.5f,
            };
            Mesh simplifiedMesh = new();
            await MeshSimplifier.SimplifyAsync(mesh, target, MeshSimplifierOptions.Default, simplifiedMesh);

            // Default enables appearance-preserving options, which may keep the result above the
            // requested count. Only assert the pipeline produced a valid, non-empty, non-larger mesh.
            Assert.Greater(simplifiedMesh.vertexCount, 0);
            Assert.LessOrEqual(simplifiedMesh.vertexCount, mesh.vertexCount);
            Object.Destroy(simplifiedMesh);
        }

        /// <summary>
        /// Thin round strands reduced to a third: every tip stays where it was, and no strand breaks.
        /// </summary>
        [Test]
        public void ShouldKeepHairStrands()
        {
            const int StrandCount = 40;
            const int RingCount = 12;
            const int SideCount = 5;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            var tips = new List<Vector3>();
            for (int strand = 0; strand < StrandCount; strand++)
            {
                var first = vertices.Count;
                Vector3 Center(int ring) => new(strand * 0.02f, ring * -0.01f, 0.02f * Mathf.Sin(ring * 0.25f + strand));
                for (int ring = 0; ring < RingCount; ring++)
                {
                    var radius = 0.0015f * (1f - ring / (float)RingCount);
                    for (int side = 0; side < SideCount; side++)
                    {
                        var angle = side * 2f * Mathf.PI / SideCount;
                        vertices.Add(Center(ring) + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius);
                    }
                }
                tips.Add(Center(RingCount));
                vertices.Add(tips[strand]);
                for (int side = 0; side < SideCount; side++)
                {
                    var next = (side + 1) % SideCount;
                    for (int ring = 0; ring < RingCount - 1; ring++)
                    {
                        int a = first + ring * SideCount + side, b = first + ring * SideCount + next;
                        triangles.AddRange(new[] { a, b, a + SideCount, b, b + SideCount, a + SideCount });
                    }
                    var last = first + (RingCount - 1) * SideCount;
                    triangles.AddRange(new[] { last + side, last + next, last + SideCount });
                }
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            var options = MeshSimplifierOptions.Default;
            options.PreserveHairStrands = true;
            var targetCount = triangles.Count / 3 / 3;
            Mesh simplifiedMesh = new();
            MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = targetCount }, options, simplifiedMesh);

            Assert.Greater(simplifiedMesh.triangles.Length, 0);
            Assert.LessOrEqual(simplifiedMesh.triangles.Length / 3, targetCount);
            var simplifiedVertices = simplifiedMesh.vertices;
            foreach (var tip in tips)
            {
                var nearest = float.MaxValue;
                foreach (var vertex in simplifiedVertices)
                {
                    nearest = Mathf.Min(nearest, Vector3.Distance(vertex, tip));
                }
                Assert.Less(nearest, 0.0005f);
            }
            Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(simplifiedMesh);
        }

        /// <summary>
        /// Flat strands (1 cm per column, 1 mm thick) that swing: when one side loses a ring the other one still has, it cuts through the other
        /// side as soon as the strand bends, and the strand shows its inside.
        /// </summary>
        [TestCase(3)]
        [TestCase(6)]
        public void ShouldNotTurnSwingingStrandsInsideOut(int columnCount)
        {
            const int StrandCount = 8;
            const int RingCount = 14;
// One side from left to right, then the other one back; a little thicker in the middle.
            var front = Enumerable.Range(0, columnCount).Select(column => new Vector2((column - (columnCount - 1) * 0.5f) * 0.01f, 0.0005f + 0.0001f * Mathf.Sin(column * Mathf.PI / (columnCount - 1)))).ToArray();
            var section = front.Select(p => new Vector2(p.x, -p.y)).Concat(front.Reverse()).ToArray();
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            // The strands hang down and bend by the given angle around a few rings in the middle.
            Vector3 Point(int strand, int ring, Vector2 offset, float degrees)
            {
                var position = Vector3.zero;
                var angle = 0f;
                for (int i = 1; i <= ring; i++)
                {
                    angle = 0.12f * Mathf.Sin(i * 0.5f + strand) + degrees * Mathf.Deg2Rad * Mathf.Clamp01((i - 4) / 4f);
                    position += new Vector3(0f, -Mathf.Cos(angle), Mathf.Sin(angle)) * 0.022f;
                }
                return new Vector3(strand * 0.1f + offset.x, 0f, 0f) + position + new Vector3(0f, Mathf.Sin(angle), Mathf.Cos(angle)) * offset.y;
            }
            List<Vector3> Shape(float degrees) => Enumerable.Range(0, StrandCount).SelectMany(strand => Enumerable.Range(0, RingCount).SelectMany(ring => section.Select(offset => Point(strand, ring, offset, degrees)))).ToList();
            vertices = Shape(0f);
            for (int strand = 0; strand < StrandCount; strand++)
            {
                for (int ring = 0; ring < RingCount - 1; ring++)
                {
                    for (int side = 0; side < section.Length; side++)
                    {
                        int first = (strand * RingCount + ring) * section.Length, a = first + side, b = first + (side + 1) % section.Length;
                        triangles.AddRange(new[] { a, b, a + section.Length, b, b + section.Length, a + section.Length });
                    }
                }
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            // Interpolated like bone weights, so the shapes show how the result bends.
            foreach (var degrees in new[] { 30f, -30f })
            {
                mesh.AddBlendShapeFrame("Bend" + degrees, 100f, Shape(degrees).Select((v, i) => v - vertices[i]).ToArray(), null, null);
            }
            var options = MeshSimplifierOptions.Default;
            options.PreserveHairStrands = true;
            var constraints = new VertexConstraints
            {
                PosePositions = new[] { Shape(20f).ToArray() },
                SwingingVertices = Enumerable.Repeat(true, vertices.Count).ToArray(),
            };
            Mesh simplifiedMesh = new();
            var targetCount = triangles.Count / 3 / 4;
            MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = targetCount }, options, null, simplifiedMesh, false, constraints);

            Assert.LessOrEqual(simplifiedMesh.triangles.Length / 3, targetCount);
            for (int shape = 0; shape < 2; shape++)
            {
                Assert.AreEqual(0, CountInsideOut(Displayed(mesh, shape), mesh.triangles, Displayed(simplifiedMesh, shape), simplifiedMesh.triangles));
            }
            Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(simplifiedMesh);
        }

        static Vector3[] Displayed(Mesh mesh, int shape)
        {
            var deltas = new Vector3[mesh.vertexCount];
            mesh.GetBlendShapeFrameVertices(shape, 0, deltas, null, null);
            return mesh.vertices.Select((v, i) => v + deltas[i]).ToArray();
        }

        /// <summary>The triangles of the source where the result, seen from outside, shows its inside.</summary>
        static int CountInsideOut(Vector3[] vertices, int[] triangles, Vector3[] resultVertices, int[] resultTriangles)
        {
            var count = 0;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                var normal = Vector3.Cross(b - a, c - a).normalized;
                var origin = (a + b + c) / 3f + normal * 0.004f;
                var nearest = 0.008f;
                var facing = 1f;
                for (int j = 0; j < resultTriangles.Length; j += 3)
                {
                    Vector3 p = resultVertices[resultTriangles[j]], q = resultVertices[resultTriangles[j + 1]] - p, r = resultVertices[resultTriangles[j + 2]] - p;
                    var cross = Vector3.Cross(q, r);
                    var slope = Vector3.Dot(cross, normal);
                    if (Mathf.Abs(slope) < 1e-12f)
                    {
                        continue;
                    }
                    var distance = Vector3.Dot(origin - p, cross) / slope;
                    var hit = origin - normal * distance - p;
                    var v = Vector3.Dot(Vector3.Cross(hit, r), cross) / cross.sqrMagnitude;
                    var w = Vector3.Dot(Vector3.Cross(q, hit), cross) / cross.sqrMagnitude;
                    if (distance >= 0f && distance < nearest && v >= 0f && w >= 0f && v + w <= 1f)
                    {
                        nearest = distance;
                        facing = slope;
                    }
                }
                if (facing < 0f)
                {
                    count++;
                }
            }
            return count;
        }

        /// <summary>
        /// Two sided strands with a UV seam: split vertices move together, so no edge opens.
        /// </summary>
        [Test]
        public void ShouldKeepSeamsOfHairStrandsClosed()
        {
            const int RingCount = 40;
            const int SideCount = 8;
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            for (int ring = 0; ring < RingCount; ring++)
            {
                var angle = ring * 0.05f;
                var outward = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
                // The last column repeats the first one with another UV.
                for (int side = 0; side <= SideCount; side++)
                {
                    var turn = side % SideCount * 2f * Mathf.PI / SideCount;
                    vertices.Add(outward * (0.1f + 0.004f * Mathf.Cos(turn)) + new Vector3(0f, 0f, 0.004f * Mathf.Sin(turn)));
                    uvs.Add(new Vector2(side / (float)SideCount, ring / (float)RingCount));
                }
            }
            for (int ring = 0; ring < RingCount - 1; ring++)
            {
                for (int side = 0; side < SideCount; side++)
                {
                    int a = ring * (SideCount + 1) + side, c = a + SideCount + 1;
                    triangles.AddRange(new[] { a, a + 1, c, a + 1, c + 1, c });
                }
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            var options = MeshSimplifierOptions.Default;
            options.PreserveHairStrands = true;
            Mesh simplifiedMesh = new();
            MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = triangles.Count / 3 / 4 }, options, simplifiedMesh);

            var positions = simplifiedMesh.vertices;
            var simplifiedTriangles = simplifiedMesh.triangles;
            Assert.LessOrEqual(simplifiedTriangles.Length / 3, triangles.Count / 3 / 4);
            var edges = new Dictionary<(Vector3, Vector3), int>();
            for (int i = 0; i < simplifiedTriangles.Length; i++)
            {
                var from = positions[simplifiedTriangles[i]];
                var to = positions[simplifiedTriangles[i % 3 == 2 ? i - 2 : i + 1]];
                edges[(from, to)] = edges.TryGetValue((from, to), out var count) ? count + 1 : 1;
            }
            var firstEnd = new Vector3(1f, 0f, 0f);
            var lastEnd = new Vector3(Mathf.Cos((RingCount - 1) * 0.05f), Mathf.Sin((RingCount - 1) * 0.05f), 0f);
            foreach (var (from, to) in edges.Keys)
            {
                if (edges.ContainsKey((to, from))) continue;
                // Only the two open ends have borders.
                var middle = ((from + to) * 0.5f).normalized;
                Assert.IsTrue(Vector3.Angle(middle, firstEnd) < 6f || Vector3.Angle(middle, lastEnd) < 6f, $"open edge {from:F4} - {to:F4}");
            }
            Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(simplifiedMesh);
        }

        /// <summary>
        /// A smoothly shaded tube with a UV seam: with Preserve Shading the normals follow the original surface better than without, and
        /// both sides of the seam keep the same normal (no visible shading edge).
        /// </summary>
        [Test]
        public void ShouldPreserveShading()
        {
            const int RingCount = 24;
            const int SideCount = 24;
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            float Radius(float z) => 0.05f + 0.01f * Mathf.Sin(z * 40f);
            Vector3 NormalAt(Vector3 p) => new Vector3(p.x, p.y, 0f).normalized + new Vector3(0f, 0f, -0.4f * Mathf.Cos(p.z * 40f));
            for (int ring = 0; ring < RingCount; ring++)
            {
                for (int side = 0; side <= SideCount; side++)
                {
                    var angle = side % SideCount * 2f * Mathf.PI / SideCount;
                    var z = ring * 0.01f;
                    var position = new Vector3(Mathf.Cos(angle) * Radius(z), Mathf.Sin(angle) * Radius(z), z);
                    vertices.Add(position);
                    normals.Add(NormalAt(position).normalized);
                    uvs.Add(new Vector2(side / (float)SideCount, ring / (float)RingCount));
                }
            }
            for (int ring = 0; ring < RingCount - 1; ring++)
            {
                for (int side = 0; side < SideCount; side++)
                {
                    int a = ring * (SideCount + 1) + side, c = a + SideCount + 1;
                    triangles.AddRange(new[] { a, a + 1, c, a + 1, c + 1, c });
                }
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);

            float Simplify(bool preserveShading)
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveShading = preserveShading;
                Mesh simplifiedMesh = new();
                MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = triangles.Count / 3 / 4 }, options, simplifiedMesh);
                Assert.LessOrEqual(simplifiedMesh.triangles.Length / 3, triangles.Count / 3 / 4);
                var newVertices = simplifiedMesh.vertices;
                var newNormals = simplifiedMesh.normals;
                var normalAt = new Dictionary<Vector3, Vector3>();
                for (int i = 0; i < newVertices.Length; i++)
                {
                    if (preserveShading && normalAt.TryGetValue(newVertices[i], out var other))
                    {
                        Assert.Greater(Vector3.Dot(other, newNormals[i]), 0.999f);
                    }
                    normalAt[newVertices[i]] = newNormals[i];
                }
                var newTriangles = simplifiedMesh.triangles;
                float error = 0f, area = 0f;
                for (int i = 0; i < newTriangles.Length; i += 3)
                {
                    int a = newTriangles[i], b = newTriangles[i + 1], c = newTriangles[i + 2];
                    var size = Vector3.Cross(newVertices[b] - newVertices[a], newVertices[c] - newVertices[a]).magnitude;
                    foreach (var w in new[] { new Vector3(1, 1, 1) / 3f, new Vector3(0.6f, 0.2f, 0.2f), new Vector3(0.2f, 0.6f, 0.2f), new Vector3(0.2f, 0.2f, 0.6f) })
                    {
                        var position = newVertices[a] * w.x + newVertices[b] * w.y + newVertices[c] * w.z;
                        var normal = newNormals[a] * w.x + newNormals[b] * w.y + newNormals[c] * w.z;
                        error += size * Vector3.Angle(normal, NormalAt(position));
                        area += size;
                    }
                }
                Object.DestroyImmediate(simplifiedMesh);
                return error / area;
            }
            var without = Simplify(false);
            var with = Simplify(true);
            Assert.Less(with, without * 0.8f, $"mean normal error {with:F2} deg with, {without:F2} deg without");
            Object.DestroyImmediate(mesh);
        }

#if UNITY_EDITOR
        /// <summary>
        /// A glove with protected fingers: they stay untouched while the sleeve can take the reduction, but the sleeve is not used up
        /// for them when the target is too low.
        /// </summary>
        [Test]
        public void ShouldNotUseUpTheRestForProtectedBones()
        {
            const int Sides = 16, Rings = 60, ProtectedRings = 40;
            const float Radius = 0.04f;
            var vertices = new List<Vector3>();
            var weights = new List<BoneWeight>();
            var triangles = new List<int>();
            for (int ring = 0; ring < Rings; ring++)
            {
                for (int side = 0; side < Sides; side++)
                {
                    var angle = side * 2f * Mathf.PI / Sides;
                    var radius = Radius * (1f + 0.1f * Mathf.Sin(ring * 0.5f));
                    vertices.Add(new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius, ring * 0.005f));
                    weights.Add(new BoneWeight { boneIndex0 = ring < ProtectedRings ? 0 : 1, weight0 = 1f });
                }
            }
            for (int ring = 0; ring < Rings - 1; ring++)
            {
                for (int side = 0; side < Sides; side++)
                {
                    int a = ring * Sides + side, b = ring * Sides + (side + 1) % Sides;
                    triangles.AddRange(new[] { a, b, a + Sides, b, b + Sides, a + Sides });
                }
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.boneWeights = weights.ToArray();
            mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
            // This assembly does not reference the editor one.
            var simplify = System.Type.GetType("Touma.MeshSimplification.Editor.EditorMeshSimplifier, Touma.MeshSimplification.Editor").GetMethod("Simplify", new[]
            {
                typeof(Mesh), typeof(MeshSimplificationTarget), typeof(MeshSimplifierOptions), typeof(System.Collections.BitArray), typeof(VertexConstraints), typeof(Mesh),
            });

            (int Triangles, int ProtectedVertices, float SmallestSleeveRadius) Simplify(int target)
            {
                Mesh simplifiedMesh = new();
                simplify.Invoke(null, new object[]
                {
                    mesh, new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = target }, MeshSimplifierOptions.Default,
                    new System.Collections.BitArray(new[] { true, false }), null, simplifiedMesh,
                });
                var positions = simplifiedMesh.vertices;
                var indices = simplifiedMesh.triangles;
                var newWeights = simplifiedMesh.boneWeights;
                var smallest = float.MaxValue;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var center = (positions[indices[i]] + positions[indices[i + 1]] + positions[indices[i + 2]]) / 3f;
                    if (center.z > ProtectedRings * 0.005f) smallest = Mathf.Min(smallest, new Vector2(center.x, center.y).magnitude);
                }
                var result = (indices.Length / 3, newWeights.Count(w => w.boneIndex0 == 0), smallest);
                Object.DestroyImmediate(simplifiedMesh);
                return result;
            }

            var total = triangles.Count / 3;
            var easy = Simplify(total * 9 / 10);
            Assert.AreEqual(ProtectedRings * Sides, easy.ProtectedVertices, "protected vertices while the target is easy");
            var low = Simplify(total / 2);
            Assert.AreEqual(total / 2, low.Triangles, 12, "triangles with a target below the protected count");
            Assert.Greater(low.SmallestSleeveRadius, Radius * 0.75f, "sleeve radius");
            Object.DestroyImmediate(mesh);
        }

        /// <summary>
        /// Two equal tubes, one on a protected bone, with a target too low to keep it untouched: it still keeps more detail than the
        /// other one, also under deviation limits. Knuckles vanished when giving up the protection left the fingers without any priority.
        /// </summary>
        [Test]
        public void ShouldPreferProtectedBonesBelowTheirCount([Values] bool limited)
        {
            const int Sides = 16, Rings = 40;
            var vertices = new List<Vector3>();
            var weights = new List<BoneWeight>();
            var triangles = new List<int>();
            for (int tube = 0; tube < 2; tube++)
            {
                for (int ring = 0; ring < Rings; ring++)
                {
                    for (int side = 0; side < Sides; side++)
                    {
                        var angle = side * 2f * Mathf.PI / Sides;
                        var radius = 0.01f * (1f + 0.15f * Mathf.Sin(ring * 0.7f));
                        vertices.Add(new Vector3(Mathf.Cos(angle) * radius + tube * 0.1f, Mathf.Sin(angle) * radius, ring * 0.002f));
                        weights.Add(new BoneWeight { boneIndex0 = tube, weight0 = 1f });
                        if (ring == Rings - 1) continue;
                        int a = vertices.Count - 1, b = a - side + (side + 1) % Sides;
                        triangles.AddRange(new[] { a, b, a + Sides, b, b + Sides, a + Sides });
                    }
                }
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.boneWeights = weights.ToArray();
            mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
            var constraints = limited ? new VertexConstraints { MaxDeviation = Enumerable.Repeat(0.0005f, vertices.Count).ToArray() } : null;
            // This assembly does not reference the editor one.
            var simplify = System.Type.GetType("Touma.MeshSimplification.Editor.EditorMeshSimplifier, Touma.MeshSimplification.Editor").GetMethod("Simplify", new[]
            {
                typeof(Mesh), typeof(MeshSimplificationTarget), typeof(MeshSimplifierOptions), typeof(System.Collections.BitArray), typeof(VertexConstraints), typeof(Mesh),
            });
            var target = triangles.Count / 3 * 4 / 10;
            Mesh simplifiedMesh = new();
            simplify.Invoke(null, new object[]
            {
                mesh, new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = target }, MeshSimplifierOptions.Default,
                new System.Collections.BitArray(new[] { true, false }), constraints, simplifiedMesh,
            });
            var kept = simplifiedMesh.boneWeights.Count(w => w.boneIndex0 == 0);
            var other = simplifiedMesh.boneWeights.Count(w => w.boneIndex0 == 1);
            Assert.AreEqual(target, simplifiedMesh.triangles.Length / 3, target * 0.01f + 2f, "triangles");
            Assert.Greater(kept, other * 1.25f, $"{kept} vertices on the protected bone, {other} on the other one");
            Assert.Greater(other, 0, "vertices on the other bone");
            Object.DestroyImmediate(simplifiedMesh);
            Object.DestroyImmediate(mesh);
        }
#endif

        /// <summary>
        /// Preserve Shading is on by default, so it also meets meshes that have no normals (or no usable ones).
        /// </summary>
        [Test]
        public void ShouldPreserveShadingWithoutNormals([Values] bool zeroNormals)
        {
            var sphere = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
            var mesh = new Mesh { vertices = sphere.vertices, uv = sphere.uv, triangles = sphere.triangles };
            if (zeroNormals)
            {
                mesh.normals = new Vector3[mesh.vertexCount];
            }
            var options = MeshSimplifierOptions.Default;
            Assert.IsTrue(options.PreserveShading);
            var count = mesh.triangles.Length / 3 / 2;
            Mesh simplifiedMesh = new();
            MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = count }, options, simplifiedMesh);
            Assert.AreEqual(count, simplifiedMesh.triangles.Length / 3, 2);
            foreach (var position in simplifiedMesh.vertices)
            {
                Assert.AreEqual(sphere.vertices[0].magnitude, position.magnitude, 0.1f);
            }
            Object.DestroyImmediate(simplifiedMesh);
            Object.DestroyImmediate(mesh);
        }

        /// <summary>
        /// Skin with shallow folds under a layer close above it: no point of the simplified surface may use up the gap, although the
        /// average deviation around each vertex stays small.
        /// </summary>
        [Test]
        public void ShouldStayUnderCoveringLayer()
        {
            const int Size = 40;
            const float Step = 0.005f, Gap = 0.0002f;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            float Height(float x, float z) => 0.0006f * Mathf.Sin(x * 90f) * Mathf.Cos(z * 70f);
            for (int x = 0; x <= Size; x++)
            {
                for (int z = 0; z <= Size; z++) vertices.Add(new Vector3(x * Step, Height(x * Step, z * Step), z * Step));
            }
            for (int x = 0; x < Size; x++)
            {
                for (int z = 0; z < Size; z++)
                {
                    int a = x * (Size + 1) + z, b = a + Size + 1;
                    triangles.AddRange(new[] { a, a + 1, b, b, a + 1, b + 1 });
                }
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            var gaps = new float[vertices.Count];
            System.Array.Fill(gaps, Gap);

            float LargestRise(float[] coveredGap)
            {
                Mesh simplifiedMesh = new();
                MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = triangles.Count / 3 / 12 }, MeshSimplifierOptions.Default, null, simplifiedMesh, false, new VertexConstraints { CoveredGap = coveredGap });
                var positions = simplifiedMesh.vertices;
                var indices = simplifiedMesh.triangles;
                var largest = 0f;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    for (int u = 0; u <= 6; u++)
                    {
                        for (int v = 0; u + v <= 6; v++)
                        {
                            var p = (positions[indices[i]] * u + positions[indices[i + 1]] * v + positions[indices[i + 2]] * (6 - u - v)) / 6f;
                            largest = Mathf.Max(largest, p.y - Height(p.x, p.z));
                        }
                    }
                }
                Object.DestroyImmediate(simplifiedMesh);
                return largest;
            }
            Assert.Greater(LargestRise(null), Gap, "the surface comes through without the check, or this test shows nothing");
            Assert.Less(LargestRise(gaps), Gap);
            Object.DestroyImmediate(mesh);
        }

        /// <summary>
        /// A faceted gem: every triangle has its own vertices, so many surfaces meet at each corner. It has to be reducible,
        /// without cracks and without losing its volume.
        /// </summary>
        [Test]
        public void ShouldReduceFacetedParts()
        {
            var sphere = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
            var sourceVertices = sphere.vertices;
            var sourceTriangles = sphere.triangles;
            var vertices = new Vector3[sourceTriangles.Length];
            var normals = new Vector3[sourceTriangles.Length];
            for (int i = 0; i < sourceTriangles.Length; i += 3)
            {
                for (int k = 0; k < 3; k++) vertices[i + k] = sourceVertices[sourceTriangles[i + k]];
                var normal = Vector3.Cross(vertices[i + 1] - vertices[i], vertices[i + 2] - vertices[i]).normalized;
                normals[i] = normals[i + 1] = normals[i + 2] = normal;
            }
            var mesh = new Mesh { vertices = vertices, normals = normals, triangles = System.Linq.Enumerable.Range(0, vertices.Length).ToArray() };

            static float Volume(Mesh m)
            {
                var positions = m.vertices;
                var indices = m.triangles;
                var volume = 0f;
                for (int i = 0; i < indices.Length; i += 3) volume += Vector3.Dot(positions[indices[i]], Vector3.Cross(positions[indices[i + 1]], positions[indices[i + 2]])) / 6f;
                return Mathf.Abs(volume);
            }

            var target = sourceTriangles.Length / 3 / 5;
            Mesh simplifiedMesh = new();
            MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = target }, MeshSimplifierOptions.Default, simplifiedMesh);
            Assert.AreEqual(target, simplifiedMesh.triangles.Length / 3, 3);
            Assert.Greater(Volume(simplifiedMesh), Volume(mesh) * 0.8f, "volume");

            var newVertices = simplifiedMesh.vertices;
            var newTriangles = simplifiedMesh.triangles;
            var edges = new Dictionary<(Vector3, Vector3), int>();
            for (int i = 0; i < newTriangles.Length; i++)
            {
                var a = newVertices[newTriangles[i]];
                var b = newVertices[newTriangles[i % 3 == 2 ? i - 2 : i + 1]];
                edges[(a, b)] = edges.TryGetValue((a, b), out var count) ? count + 1 : 1;
            }
            foreach (var (a, b) in edges.Keys)
            {
                Assert.IsTrue(edges.ContainsKey((b, a)), "open edge: the facets came apart");
            }
            Object.DestroyImmediate(simplifiedMesh);
            Object.DestroyImmediate(mesh);
        }

        /// <summary>
        /// A closed bead whose UV seam ends at vertices that are not split has no border: Preserve Border Edges must not change anything.
        /// </summary>
        [Test]
        public void ShouldNotTreatSeamEndsAsBorders()
        {
            const int Sides = 8, Rings = 5;
            var vertices = new List<Vector3> { Vector3.up * 0.01f, Vector3.down * 0.01f };
            var uvs = new List<Vector2> { new Vector2(0.5f, 1f), new Vector2(0.5f, 0f) };
            var triangles = new List<int>();
            for (int ring = 0; ring < Rings; ring++)
            {
                for (int side = 0; side <= Sides; side++)
                {
                    float theta = (ring + 1) * Mathf.PI / (Rings + 1), phi = side % Sides * 2f * Mathf.PI / Sides;
                    vertices.Add(new Vector3(Mathf.Sin(theta) * Mathf.Cos(phi), Mathf.Cos(theta), Mathf.Sin(theta) * Mathf.Sin(phi)) * 0.01f);
                    uvs.Add(new Vector2(side / (float)Sides, 1f - (ring + 1f) / (Rings + 1f)));
                }
            }
            for (int side = 0; side < Sides; side++)
            {
                int last = 2 + (Rings - 1) * (Sides + 1) + side;
                triangles.AddRange(new[] { 0, 2 + side + 1, 2 + side, 1, last, last + 1 });
                for (int ring = 0; ring < Rings - 1; ring++)
                {
                    int a = 2 + ring * (Sides + 1) + side, b = a + Sides + 1;
                    triangles.AddRange(new[] { a, a + 1, b, a + 1, b + 1, b });
                }
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();

            Vector3[] Simplify(bool preserveBorderEdges)
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = preserveBorderEdges;
                Mesh simplifiedMesh = new();
                MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = triangles.Count / 3 / 2 }, options, simplifiedMesh);
                var positions = simplifiedMesh.vertices;
                Object.DestroyImmediate(simplifiedMesh);
                return positions;
            }
            CollectionAssert.AreEqual(Simplify(false), Simplify(true));
            Object.DestroyImmediate(mesh);
        }

        /// <summary>
        /// A thin star shaped charm between shiny rings: the notches of the star must not be filled to keep the normals of the rings.
        /// </summary>
        [Test]
        public void ShouldKeepOutlineWhilePreservingShading()
        {
            const int RingCount = 24, RingSegments = 7, TubeSides = 3;
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            void Add(Vector3 position, Vector3 normal)
            {
                vertices.Add(position);
                normals.Add(normal.normalized);
                uvs.Add(new Vector2(position.x, position.y) * 10f);
            }

            Vector3 Outline(int i, float z)
            {
                var angle = i * Mathf.PI / 5f;
                var radius = i % 2 == 0 ? 0.0058f : 0.0028f;
                return new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius, z);
            }
            Add(new Vector3(0f, 0f, 0.0009f), Vector3.forward);
            for (int i = 0; i < 10; i++)
            {
                Add(Outline(i, 0f), Outline(i, 0f) + new Vector3(0f, 0f, 0.01f));
            }
            for (int i = 0; i < 10; i++)
            {
                triangles.AddRange(new[] { 0, 1 + i, 1 + (i + 1) % 10 });
            }
            for (int i = 0; i < 10; i++)
            {
                Add(Outline(i, 0f), Outline(i, 0f));
                Add(Outline(i, -0.00015f), Outline(i, 0f));
            }
            for (int i = 0; i < 10; i++)
            {
                int a = 11 + i * 2, b = 11 + (i + 1) % 10 * 2;
                triangles.AddRange(new[] { a, a + 1, b, b, a + 1, b + 1 });
            }
            for (int ring = 0; ring < RingCount; ring++)
            {
                var start = vertices.Count;
                for (int segment = 0; segment < RingSegments; segment++)
                {
                    var angle = segment * 2f * Mathf.PI / RingSegments;
                    var outward = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
                    for (int side = 0; side < TubeSides; side++)
                    {
                        var tubeAngle = side * 2f * Mathf.PI / TubeSides;
                        var normal = outward * Mathf.Cos(tubeAngle) + Vector3.forward * Mathf.Sin(tubeAngle);
                        Add(new Vector3(0.02f + ring * 0.01f, 0f, 0f) + outward * 0.003f + normal * 0.0004f, normal);
                    }
                }
                for (int segment = 0; segment < RingSegments; segment++)
                {
                    for (int side = 0; side < TubeSides; side++)
                    {
                        int a = start + segment * TubeSides + side, b = start + segment * TubeSides + (side + 1) % TubeSides;
                        int c = start + (segment + 1) % RingSegments * TubeSides + side, d = start + (segment + 1) % RingSegments * TubeSides + (side + 1) % TubeSides;
                        triangles.AddRange(new[] { a, c, b, b, c, d });
                    }
                }
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);

            float FrontArea(Mesh target)
            {
                var positions = target.vertices;
                var indices = target.triangles;
                var area = 0f;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    Vector3 a = positions[indices[i]], b = positions[indices[i + 1]], c = positions[indices[i + 2]];
                    if (a.x < 0.01f)
                    {
                        area += Mathf.Max(Vector3.Cross(b - a, c - a).z / 2f, 0f);
                    }
                }
                return area;
            }

            var options = MeshSimplifierOptions.Default;
            options.PreserveShading = true;
            Mesh simplifiedMesh = new();
            MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = triangles.Count / 3 / 2 }, options, simplifiedMesh);
            Assert.AreEqual(1f, FrontArea(simplifiedMesh) / FrontArea(mesh), 0.05f, "area of the star");
            Object.DestroyImmediate(simplifiedMesh);
            Object.DestroyImmediate(mesh);
        }

        /// <summary>
        /// Simplifying in the displayed shape must still give back the base shape: with nothing to reduce, nothing moves.
        /// </summary>
        [Test]
        public void ShouldReturnToBaseShapeAfterSimplifyingDisplayedShape()
        {
            var mesh = Object.Instantiate(GetPrimitiveMesh(PrimitiveType.Sphere));
            var vertices = mesh.vertices;
            var first = System.Array.ConvertAll(vertices, v => new Vector3(v.y, 0f, 0.5f));
            var second = System.Array.ConvertAll(vertices, v => new Vector3(0f, v.x * 2f, 0f));
            mesh.AddBlendShapeFrame("Shape", 50f, first, null, null);
            mesh.AddBlendShapeFrame("Shape", 100f, second, null, null);
            var constraints = new VertexConstraints { BlendShapeWeights = new[] { 80f } };
            Mesh simplifiedMesh = new();
            MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.RelativeTriangleCount, Value = 1f }, MeshSimplifierOptions.Default, null, simplifiedMesh, false, constraints);
            var simplifiedVertices = simplifiedMesh.vertices;
            Assert.AreEqual(vertices.Length, simplifiedVertices.Length);
            for (int i = 0; i < vertices.Length; i++)
            {
                Assert.Less(Vector3.Distance(vertices[i], simplifiedVertices[i]), 1e-5f);
            }
            Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(simplifiedMesh);
        }

        static PatternBorders.PatternTexture CreatePattern(int size, System.Func<int, int, Color32> color, bool hasAlpha)
        {
            var pixels = new NativeArray<Color32>(size * size, Allocator.TempJob);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++) pixels[y * size + x] = color(x, y);
            }
            return new() { Pixels = pixels, Size = size, Scale = 1f, Offset = 0f, HasAlpha = hasAlpha };
        }

        [Test]
        public void ShouldFindWhereTheTextureChangesColor()
        {
            var red = new Color32(200, 20, 20, 255);
            var darkerRed = new Color32(180, 15, 15, 255);
            var white = new Color32(255, 255, 255, 255);
            var clear = new Color32(200, 20, 20, 0);
            // Triangles in the plain part, across the border at u = 0.5, and in the plain part of the next repetition.
            using var uvs = new NativeArray<Vector2>(new Vector2[] { new(0.1f, 0.1f), new(0.3f, 0.1f), new(0.1f, 0.3f), new(0.4f, 0.4f), new(0.6f, 0.4f), new(0.4f, 0.6f), new(-0.9f, 1.1f), new(-0.7f, 1.1f), new(-0.9f, 1.3f) }, Allocator.TempJob);
            using var triangles = new NativeArray<int>(Enumerable.Range(0, 9).ToArray(), Allocator.TempJob);
            bool[] Find(Color32 left, Color32 right, bool hasAlpha, float offset = 0f)
            {
                var pattern = CreatePattern(64, (x, _) => x < 32 ? left : right, hasAlpha);
                pattern.Offset = new Unity.Mathematics.float2(offset, 0f);
                using var borders = new NativeArray<bool>(uvs.Length, Allocator.TempJob);
                PatternBorders.Mark(uvs, triangles, pattern, borders);
                pattern.Pixels.Dispose();
                return borders.ToArray();
            }
            static bool[] Only(int triangle) => Enumerable.Range(0, 9).Select(i => i / 3 == triangle).ToArray();
            CollectionAssert.AreEqual(Only(1), Find(red, white, false));
            CollectionAssert.AreEqual(Only(-1), Find(red, darkerRed, false), "painted shading");
            CollectionAssert.AreEqual(Only(-1), Find(red, clear, false), "alpha of an opaque material");
            CollectionAssert.AreEqual(Only(1), Find(red, clear, true), "edge of a cutout");
            CollectionAssert.AreEqual(Enumerable.Range(0, 9).Select(i => i / 3 != 1).ToArray(), Find(red, white, false, 0.3f), "moved texture");
        }

        [Test]
        public void ShouldKeepPatternBorders()
        {
            const int Size = 40;
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            // Texture coordinates that are stretched unevenly, as on clothes.
            static Vector2 Uv(float x, float y) => new(x + 0.03f * Mathf.Sin(y * 23f) * Mathf.Sin(x * 17f), y + 0.03f * Mathf.Sin(x * 19f) * Mathf.Sin(y * 13f));
            static bool IsRed(Vector2 uv) => uv.x > 0.35f && uv.x < 0.65f && uv.y > 0.3f;
            for (int y = 0; y <= Size; y++)
            {
                for (int x = 0; x <= Size; x++)
                {
                    float u = x / (float)Size, v = y / (float)Size;
                    vertices.Add(new Vector3(u, v, 0.05f * Mathf.Sin(u * 9f) * Mathf.Cos(v * 7f)));
                    uvs.Add(Uv(u, v));
                    if (x == Size || y == Size) continue;
                    var i = y * (Size + 1) + x;
                    triangles.AddRange(new[] { i, i + Size + 1, i + 1, i + 1, i + Size + 1, i + Size + 2 });
                }
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();

            var pattern = CreatePattern(256, (x, y) => IsRed(new Vector2(x + 0.5f, y + 0.5f) / 256f) ? new Color32(200, 20, 20, 255) : new Color32(255, 255, 255, 255), false);
            var borders = new NativeArray<bool>(vertices.Count, Allocator.TempJob);
            using (var uvArray = new NativeArray<Vector2>(uvs.ToArray(), Allocator.TempJob))
            using (var indices = new NativeArray<int>(triangles.ToArray(), Allocator.TempJob))
            {
                PatternBorders.Mark(uvArray, indices, pattern, borders);
            }
            pattern.Pixels.Dispose();
            var preferred = PatternBorders.Prefer(null, borders);
            borders.Dispose();

            // Share of the surface that shows the other colour.
            float WrongColor(VertexConstraints constraints, float ratio = 0.25f)
            {
                Mesh simplifiedMesh = new();
                MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.RelativeTriangleCount, Value = ratio }, MeshSimplifierOptions.Default, null, simplifiedMesh, false, constraints);
                var p = simplifiedMesh.vertices;
                var uv = simplifiedMesh.uv;
                var t = simplifiedMesh.triangles;
                Assert.LessOrEqual(t.Length, triangles.Count * ratio);
                var wrong = 0f;
                for (int i = 0; i < t.Length; i += 3)
                {
                    var area = Mathf.Abs(Vector3.Cross(p[t[i + 1]] - p[t[i]], p[t[i + 2]] - p[t[i]]).z) / 2f;
                    const int Steps = 24;
                    for (int j = 0; j < Steps; j++)
                    {
                        for (int k = 0; k < Steps - j; k++)
                        {
                            float b = (j + 1f / 3f) / Steps, c = (k + 1f / 3f) / Steps, a = 1f - b - c;
                            var place = p[t[i]] * a + p[t[i + 1]] * b + p[t[i + 2]] * c;
                            var shown = uv[t[i]] * a + uv[t[i + 1]] * b + uv[t[i + 2]] * c;
                            if (IsRed(shown) != IsRed(Uv(place.x, place.y))) wrong += area / (Steps * (Steps + 1) / 2);
                        }
                    }
                }
                Object.DestroyImmediate(simplifiedMesh);
                return wrong;
            }
            // The mesh itself is only close to the coordinates above.
            var unavoidable = WrongColor(null, 1f);
            var before = WrongColor(null) - unavoidable;
            var after = WrongColor(preferred) - unavoidable;
            Object.DestroyImmediate(mesh);
            Assert.Less(after, before * 0.6f, $"{before:P3} before, {after:P3} after, {unavoidable:P3} in the original");
        }

        [Test]
        public void ShouldNotWeightMeshesWithoutPattern([Values] bool everywhere)
        {
            var constraints = new VertexConstraints { MaxDeviation = new[] { 1f, 2f, float.MaxValue } };
            using var borders = new NativeArray<bool>(new[] { everywhere, everywhere, everywhere }, Allocator.TempJob);
            Assert.AreSame(constraints, PatternBorders.Prefer(constraints, borders));
        }

        [Test]
        public void ShouldTellPreservePatternsApart()
        {
            var options = MeshSimplifierOptions.Default;
            Assert.IsFalse(options.PreservePatterns);
            options.PreservePatterns = true;
            Assert.AreNotEqual(MeshSimplifierOptions.Default, options);
        }

        /// <summary>
        /// Triangles without area (three vertices on a line) have no plane; their undefined normal must not reach the result.
        /// </summary>
        [Test]
        public void ShouldNotBreakOnTrianglesWithoutArea([Values] bool useAttributeAwareError, [Values(0.7f, 0.4f, 0.15f)] float ratio)
        {
            const int Size = 24;
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            for (int y = 0; y <= Size; y++)
            {
                for (int x = 0; x <= Size; x++)
                {
                    vertices.Add(new Vector3(x * 0.25f, y * 0.25f, Mathf.Sin(x * 0.5f) * Mathf.Cos(y * 0.4f)));
                    uvs.Add(new Vector2(x, y) / Size);
                }
            }
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    var i = y * (Size + 1) + x;
                    triangles.AddRange(new[] { i, i + Size + 1, i + 1, i + 1, i + Size + 1, i + Size + 2 });
                    if ((x + y) % 5 == 0)
                    {
                        // A facet squeezed into an edge: vertices of its own, at the places of the surface's vertices.
                        var first = vertices.Count;
                        vertices.AddRange(new[] { vertices[i], vertices[i + 1], vertices[i] });
                        uvs.AddRange(new[] { uvs[i], uvs[i + 1], uvs[i] });
                        triangles.AddRange(new[] { first, first + 1, first + 2 });
                    }
                }
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            var options = MeshSimplifierOptions.Default;
            options.UseAttributeAwareError = useAttributeAwareError;
            Mesh simplifiedMesh = new();
            MeshSimplifier.Simplify(mesh, new() { Kind = MeshSimplificationTargetKind.RelativeTriangleCount, Value = ratio }, options, simplifiedMesh);
            Assert.Greater(simplifiedMesh.triangles.Length, 0);
            foreach (var vertex in simplifiedMesh.vertices)
            {
                Assert.IsTrue(float.IsFinite(vertex.x) && float.IsFinite(vertex.y) && float.IsFinite(vertex.z), "vertex at " + vertex);
            }
            Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(simplifiedMesh);
        }

        /// <summary>
        /// A part hidden by collapsing it into one point, opened by a blend shape: thousands of vertices share a position
        /// without being one seam. It used to take minutes to hours.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        [Timeout(30000)]
        public void ShouldSimplifyPartCollapsedIntoOnePoint(bool hasBlendShape)
        {
            const int StripCount = 156;
            const int SegmentCount = 8;
            var opened = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            for (int strip = 0; strip < StripCount; strip++)
            {
                // Two halves joined by a UV seam.
                for (int half = 0; half < 2; half++)
                {
                    var first = opened.Count;
                    for (int i = 0; i <= SegmentCount; i++)
                    {
                        for (int side = 0; side < 2; side++)
                        {
                            opened.Add(new Vector3(strip * 0.02f + (half + side) * 0.004f, i * -0.012f, 0.01f * Mathf.Sin(i * 0.4f)));
                            uvs.Add(new Vector2(half * 0.5f + side * 0.45f, i / (float)SegmentCount));
                        }
                    }
                    for (int i = 0; i < SegmentCount; i++)
                    {
                        var quad = first + i * 2;
                        triangles.AddRange(new[] { quad, quad + 1, quad + 2, quad + 1, quad + 3, quad + 2 });
                    }
                }
            }
            var point = new Vector3(0f, 1.5f, 0f);
            var mesh = new Mesh();
            mesh.SetVertices(opened.ConvertAll(_ => point));
            mesh.SetNormals(opened.ConvertAll(_ => Vector3.back));
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            if (hasBlendShape)
            {
                mesh.AddBlendShapeFrame("Open", 100f, opened.ConvertAll(p => p - point).ToArray(), null, null);
            }
            var triangleCount = triangles.Count / 3;
            MeshSimplificationTarget target = new()
            {
                Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount,
                Value = triangleCount / 2,
            };
            Mesh simplifiedMesh = new();
            MeshSimplifier.Simplify(mesh, target, MeshSimplifierOptions.Default, simplifiedMesh);

            var simplifiedTriangleCount = simplifiedMesh.triangles.Length / 3;
            Assert.Greater(simplifiedTriangleCount, 0);
            Assert.LessOrEqual(simplifiedTriangleCount, triangleCount / 2);
            Assert.AreEqual(hasBlendShape ? 1 : 0, simplifiedMesh.blendShapeCount);
            foreach (var vertex in simplifiedMesh.vertices)
            {
                Assert.Less(Vector3.Distance(point, vertex), 1e-4f);
            }
            Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(simplifiedMesh);
        }
    }

}
