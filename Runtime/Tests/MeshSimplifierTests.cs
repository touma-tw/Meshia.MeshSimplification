using System.Collections;
using System.Collections.Generic;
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
