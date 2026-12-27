#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.Rendering;

namespace Touma.MeshSimplification
{
    public struct MeshSimplifier : INativeDisposable
    {
        NativeList<float3> VertexPositionBuffer;

        NativeList<float4> VertexNormalBuffer;
        NativeList<float4> VertexTangentBuffer;

        NativeList<float4> VertexColorBuffer;

        NativeList<float4> VertexTexCoord0Buffer;
        NativeList<float4> VertexTexCoord1Buffer;
        NativeList<float4> VertexTexCoord2Buffer;
        NativeList<float4> VertexTexCoord3Buffer;
        NativeList<float4> VertexTexCoord4Buffer;
        NativeList<float4> VertexTexCoord5Buffer;
        NativeList<float4> VertexTexCoord6Buffer;
        NativeList<float4> VertexTexCoord7Buffer;

        NativeList<float> VertexBlendWeightBuffer;
        NativeList<uint> VertexBlendIndicesBuffer;

        NativeList<uint> VertexContainingSubMeshIndices;

        NativeList<ErrorQuadric> VertexErrorQuadrics;
        NativeList<AttributeErrorQuadric> VertexAttributeErrorQuadrics;
        NativeParallelMultiHashMap<int, int> VertexSeamPartners;
        /// <summary>
        /// Optional caller supplied per vertex importance (multiplies the error of each vertex); owned by the caller.
        /// </summary>
        internal NativeArray<float> ExternalVertexWeights;
        /// <summary>
        /// Optional caller supplied per vertex deviation limit (mesh units); owned by the caller, copied at load.
        /// </summary>
        internal NativeArray<float> ExternalVertexMaxDeviation;
        NativeList<float> VertexMaxDeviation;
        NativeList<int> VertexPlaneCounts;
        /// <summary>
        /// Optional caller supplied posed positions, pose-major (<c>pose * vertexCount + vertex</c>); owned by the caller, copied at load.
        /// </summary>
        internal NativeArray<float3> ExternalPosePositions;
        /// <summary>Optional, see <see cref="VertexConstraints.SwingingVertices"/>; owned by the caller, copied at load.</summary>
        internal NativeArray<bool> ExternalSwingingVertices;
        NativeList<bool> VertexSwings;
        /// <summary>Optional, see <see cref="VertexConstraints.CoveredGap"/>; owned by the caller, copied at load.</summary>
        internal NativeArray<float> ExternalCoveredGap;
        NativeList<float> VertexCoveredGap;
        /// <summary>
        /// Optional blend shapes of the mesh, to find the seams of parts collapsed into one point (see <see cref="CollectSeamPartnersJob"/>);
        /// owned by the caller, only read while loading.
        /// </summary>
        internal NativeList<BlendShapeData> ExternalBlendShapes;
        /// <summary>
        /// Optional weights of <see cref="ExternalBlendShapes"/>: the mesh is simplified in the shape they display instead of its
        /// base shape. Owned by the caller; needed until the mesh is written, which can then happen only once.
        /// </summary>
        internal NativeArray<float> ExternalBlendShapeWeights;
        NativeList<float3> VertexPosePositions;
        NativeList<ErrorQuadric> VertexPoseQuadrics;
        /// <summary>Per vertex small part id (-1 = large part); empty unless <see cref="MeshSimplifierOptions.PreserveSmallParts"/>.</summary>
        NativeList<int> VertexPartIds;
        /// <summary>Scratch per part id triangle counts for the small part floor (same length as <see cref="VertexPartIds"/>).</summary>
        NativeList<int> PartTriangleCounts;
        /// <summary>Per vertex: whether its strand must stay whole; empty unless <see cref="MeshSimplifierOptions.PreserveHairStrands"/>.</summary>
        NativeList<bool> VertexStrandGuards;
        /// <summary>Empty unless <see cref="MeshSimplifierOptions.PreserveShading"/>.</summary>
        NativeList<NormalQuadric> VertexNormalQuadrics;

        NativeList<int> VertexVersions;

        NativeList<int3> Triangles;
        NativeList<float3> TriangleNormals;

        NativeParallelMultiHashMap<int, int> VertexMergeOpponentVertices;
        NativeParallelMultiHashMap<int, int> VertexContainingTriangles;

        NativeBitArray VertexIsDiscardedBits;
        NativeBitArray VertexIsBorderEdgeBits;
        NativeBitArray VertexIsUVSeamBits;
        NativeBitArray TriangleIsDiscardedBits;

        NativeHashSet<int2> SmartLinks;

        NativeMinPriorityQueue<VertexMerge> VertexMerges;

        MeshSimplifierOptions Options;

        AllocatorManager.AllocatorHandle Allocator;
        /// <summary>
        /// Simplifies the given <paramref name="mesh"/> and writes the result to <paramref name="destination"/>.
        /// </summary>
        /// <param name="mesh">The mesh to simplify.</param>
        /// <param name="target">The simplification target for this mesh simplification.</param>
        /// <param name="options">The options for this mesh simplification.</param>
        /// <param name="destination">The destination to write simplified mesh.</param>
        /// <remarks>To process multiple meshes at once, use <see cref="SimplifyBatch(IReadOnlyList{ValueTuple{Mesh, MeshSimplificationTarget, MeshSimplifierOptions, Mesh}})"/> instead.</remarks>
        public static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, Mesh destination) 
            => Simplify(mesh, target, options, null, destination);
        /// <summary>
        /// Simplifies the given <paramref name="mesh"/> and writes the result to <paramref name="destination"/>.
        /// </summary>
        /// <param name="mesh">The mesh to simplify.</param>
        /// <param name="target">The simplification target for this mesh simplification.</param>
        /// <param name="options">The options for this mesh simplification.</param>
        /// <param name="destination">The destination to write simplified mesh.</param>
        /// <remarks>To process multiple meshes at once, use <see cref="SimplifyBatch(IReadOnlyList{ValueTuple{Mesh, MeshSimplificationTarget, MeshSimplifierOptions, Mesh}})"/> instead.</remarks>
        public static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination)
            => Simplify(mesh, target, options, preserveBorderEdgesBoneIndices, destination, false);

        internal static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, bool useMeshUtility, VertexConstraints? constraints = null)
        {
            Allocator allocator = Unity.Collections.Allocator.TempJob;
            var originalMeshDataArray = AcquireReadOnlyMeshData(mesh, useMeshUtility);
            var originalMeshData = originalMeshDataArray[0];
            var blendShapes = BlendShapeData.GetMeshBlendShapes(mesh, allocator);

            var meshSimplifier = new MeshSimplifier(allocator);
            var constraintsForMesh = constraints;
            var nativeVertexWeights = constraintsForMesh?.Weights is { } weightsForMesh ? new NativeArray<float>(weightsForMesh, allocator) : default;
            var nativeMaxDeviation = constraintsForMesh?.MaxDeviation is { } maxDeviationForMesh ? new NativeArray<float>(maxDeviationForMesh, allocator) : default;
            meshSimplifier.ExternalVertexWeights = nativeVertexWeights;
            meshSimplifier.ExternalVertexMaxDeviation = nativeMaxDeviation;
            var nativePosePositions = FlattenPosePositions(constraintsForMesh, allocator);
            meshSimplifier.ExternalPosePositions = nativePosePositions;
            var nativeSwinging = constraintsForMesh?.SwingingVertices is { } swingingForMesh ? new NativeArray<bool>(swingingForMesh, allocator) : default;
            meshSimplifier.ExternalSwingingVertices = nativeSwinging;
            var nativeCoveredGap = constraintsForMesh?.CoveredGap is { } coveredGapForMesh ? new NativeArray<float>(coveredGapForMesh, allocator) : default;
            meshSimplifier.ExternalCoveredGap = nativeCoveredGap;
            meshSimplifier.ExternalBlendShapes = blendShapes;
            var nativeBlendShapeWeights = constraintsForMesh?.BlendShapeWeights is { } shapeWeightsForMesh ? new NativeArray<float>(shapeWeightsForMesh, allocator) : default;
            meshSimplifier.ExternalBlendShapeWeights = nativeBlendShapeWeights;

            NativeBitArray nativePreserveBorderEdgesBoneIndices = new(preserveBorderEdgesBoneIndices?.Length ?? 0, allocator, NativeArrayOptions.UninitializedMemory);
            if (preserveBorderEdgesBoneIndices is not null)
            {
                for (int i = 0; i < preserveBorderEdgesBoneIndices.Length; i++)
                {
                    nativePreserveBorderEdgesBoneIndices.Set(i, preserveBorderEdgesBoneIndices[i]);
                }
            }

            var load = meshSimplifier.ScheduleLoadMeshData(originalMeshData, options, nativePreserveBorderEdgesBoneIndices);
            if (nativeVertexWeights.IsCreated) nativeVertexWeights.Dispose(load);
            if (nativeMaxDeviation.IsCreated) nativeMaxDeviation.Dispose(load);
            if (nativePosePositions.IsCreated) nativePosePositions.Dispose(load);
            if (nativeSwinging.IsCreated) nativeSwinging.Dispose(load);
            if (nativeCoveredGap.IsCreated) nativeCoveredGap.Dispose(load);

            var simplifiedMeshDataArray = Mesh.AllocateWritableMeshData(1);
            NativeList<BlendShapeData> simplifiedBlendShapes = new(allocator);
            var simplify = meshSimplifier.ScheduleSimplify(originalMeshData, blendShapes, target, nativePreserveBorderEdgesBoneIndices, load);
            nativePreserveBorderEdgesBoneIndices.Dispose(simplify);
            var write = meshSimplifier.ScheduleWriteMeshData(originalMeshData, blendShapes, simplifiedMeshDataArray[0], simplifiedBlendShapes, simplify);
            meshSimplifier.Dispose(write);
            if (nativeBlendShapeWeights.IsCreated) nativeBlendShapeWeights.Dispose(write);
            JobHandle.ScheduleBatchedJobs();
            write.Complete();

            originalMeshDataArray.Dispose();

            foreach (var blendShape in blendShapes)
            {
                blendShape.Dispose();
            }
            blendShapes.Dispose();

            ApplySimplifiedMesh(mesh, simplifiedMeshDataArray, simplifiedBlendShapes.AsArray(), destination);

            foreach (var simplifiedBlendShape in simplifiedBlendShapes)
            {
                simplifiedBlendShape.Dispose();
            }
            simplifiedBlendShapes.Dispose();
        }
        public static void SimplifyBatch(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, Mesh Destination)> parameters) 
            => SimplifyBatch(parameters.Select<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, Mesh Destination), (Mesh, MeshSimplificationTarget, MeshSimplifierOptions, BitArray?, Mesh)>(p => (p.Mesh, p.Target, p.Options, null, p.Destination)).ToList());

        public static void SimplifyBatch(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters)
            => SimplifyBatch(parameters, false);

        internal static void SimplifyBatch(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters, bool useMeshUtility, IReadOnlyList<VertexConstraints?>? constraints = null)
        {
            Allocator allocator = Unity.Collections.Allocator.TempJob;

            using (ListPool<Mesh>.Get(out var meshes))
            using (ListPool<Mesh>.Get(out var destinations))
            {
                Span<NativeList<BlendShapeData>> blendShapesList = stackalloc NativeList<BlendShapeData>[parameters.Count];
                Span<NativeList<BlendShapeData>> simplifiedBlendShapesList = stackalloc NativeList<BlendShapeData>[parameters.Count];
                Span<MeshSimplifier> meshSimplifiers = stackalloc MeshSimplifier[parameters.Count];
                Span<JobHandle> jobHandles = stackalloc JobHandle[parameters.Count];
                foreach (var parameter in parameters)
                {
                    meshes.Add(parameter.Mesh);
                    destinations.Add(parameter.Destination);
                }

                var originalMeshDataArray = AcquireReadOnlyMeshData(meshes, useMeshUtility);
                var simplifiedMeshDataArray = Mesh.AllocateWritableMeshData(originalMeshDataArray.Length);

                for (int i = 0; i < parameters.Count; i++)
                {
                    var (mesh, target, options, preserveBorderEdgesBoneIndices, destination) = parameters[i];
                    var originalMeshData = originalMeshDataArray[i];
                    var blendShapes = BlendShapeData.GetMeshBlendShapes(mesh, allocator);
                    blendShapesList[i] = blendShapes;
                    var meshSimplifier = new MeshSimplifier(allocator);
                    var constraintsForMesh = (constraints is not null && i < constraints.Count ? constraints[i] : null);
                    var nativeVertexWeights = constraintsForMesh?.Weights is { } weightsForMesh ? new NativeArray<float>(weightsForMesh, allocator) : default;
                    var nativeMaxDeviation = constraintsForMesh?.MaxDeviation is { } maxDeviationForMesh ? new NativeArray<float>(maxDeviationForMesh, allocator) : default;
                    meshSimplifier.ExternalVertexWeights = nativeVertexWeights;
                    meshSimplifier.ExternalVertexMaxDeviation = nativeMaxDeviation;
                    var nativePosePositions = FlattenPosePositions(constraintsForMesh, allocator);
                    meshSimplifier.ExternalPosePositions = nativePosePositions;
                    var nativeSwinging = constraintsForMesh?.SwingingVertices is { } swingingForMesh ? new NativeArray<bool>(swingingForMesh, allocator) : default;
                    meshSimplifier.ExternalSwingingVertices = nativeSwinging;
                    var nativeCoveredGap = constraintsForMesh?.CoveredGap is { } coveredGapForMesh ? new NativeArray<float>(coveredGapForMesh, allocator) : default;
                    meshSimplifier.ExternalCoveredGap = nativeCoveredGap;
                    meshSimplifier.ExternalBlendShapes = blendShapes;
                    var nativeBlendShapeWeights = constraintsForMesh?.BlendShapeWeights is { } shapeWeightsForMesh ? new NativeArray<float>(shapeWeightsForMesh, allocator) : default;
                    meshSimplifier.ExternalBlendShapeWeights = nativeBlendShapeWeights;
                    NativeBitArray nativePreserveBorderEdgesBoneIndices = new(preserveBorderEdgesBoneIndices?.Length ?? 0, allocator, NativeArrayOptions.UninitializedMemory);
                    if (preserveBorderEdgesBoneIndices is not null)
                    {
                        for (int boneIndex = 0; boneIndex < preserveBorderEdgesBoneIndices.Length; boneIndex++)
                        {
                            nativePreserveBorderEdgesBoneIndices.Set(boneIndex, preserveBorderEdgesBoneIndices[boneIndex]);
                        }
                    }
                    var load = meshSimplifier.ScheduleLoadMeshData(originalMeshData, options, nativePreserveBorderEdgesBoneIndices);
                    if (nativeVertexWeights.IsCreated) nativeVertexWeights.Dispose(load);
                    if (nativeMaxDeviation.IsCreated) nativeMaxDeviation.Dispose(load);
                    if (nativePosePositions.IsCreated) nativePosePositions.Dispose(load);
                    if (nativeSwinging.IsCreated) nativeSwinging.Dispose(load);
                    if (nativeCoveredGap.IsCreated) nativeCoveredGap.Dispose(load);
                    NativeList<BlendShapeData> simplifiedBlendShapes = new(allocator);
                    simplifiedBlendShapesList[i] = simplifiedBlendShapes;

                    var simplify = meshSimplifier.ScheduleSimplify(originalMeshData, blendShapes, target, nativePreserveBorderEdgesBoneIndices, load);
                    nativePreserveBorderEdgesBoneIndices.Dispose(simplify);
                    var write = meshSimplifier.ScheduleWriteMeshData(originalMeshData, blendShapes, simplifiedMeshDataArray[i], simplifiedBlendShapes, simplify);
                    meshSimplifier.Dispose(write);
                    if (nativeBlendShapeWeights.IsCreated) nativeBlendShapeWeights.Dispose(write);
                    jobHandles[i] = write;

                }
                JobHandle.ScheduleBatchedJobs();
                jobHandles.CombineDependencies().Complete();
                originalMeshDataArray.Dispose();
                foreach (var blendShapes in blendShapesList)
                {
                    foreach (var blendShape in blendShapes)
                    {
                        blendShape.Dispose();
                    }
                    blendShapes.Dispose();
                }
                ApplySimplifiedMeshes(meshes, simplifiedMeshDataArray, simplifiedBlendShapesList, destinations);
                foreach (var simplifiedBlendShapes in simplifiedBlendShapesList)
                {
                    foreach (var simplifiedBlendShape in simplifiedBlendShapes)
                    {
                        simplifiedBlendShape.Dispose();
                    }
                    simplifiedBlendShapes.Dispose();
                }
            }


        }
        /// <summary>
        /// Asynchronously simplifies the given <paramref name="mesh"/> and writes the result to <paramref name="destination"/>.
        /// </summary>
        /// <param name="mesh">The mesh to simplify.</param>
        /// <param name="target">The simplification target for this mesh simplification.</param>
        /// <param name="options">The options for this mesh simplification.</param>
        /// <param name="destination">The destination to write simplified mesh.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation requests. The default value is <see cref="CancellationToken.None"/>.</param>
        /// <returns>A task that represents the asynchronous mesh simplification operation.</returns>
        public static Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, Mesh destination, CancellationToken cancellationToken = default)
            => SimplifyAsync(mesh, target, options, null, destination, cancellationToken);

        /// <summary>
        /// Asynchronously simplifies the given <paramref name="mesh"/> and writes the result to <paramref name="destination"/>.
        /// </summary>
        /// <param name="mesh">The mesh to simplify.</param>
        /// <param name="target">The simplification target for this mesh simplification.</param>
        /// <param name="options">The options for this mesh simplification.</param>
        /// <param name="destination">The destination to write simplified mesh.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation requests. The default value is <see cref="CancellationToken.None"/>.</param>
        /// <returns>A task that represents the asynchronous mesh simplification operation.</returns>
        public static Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, CancellationToken cancellationToken = default)
            => SimplifyAsync(mesh, target, options, preserveBorderEdgesBoneIndices, destination, false, cancellationToken);

        internal static Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, bool useMeshUtility, CancellationToken cancellationToken = default)
            => SimplifyAsync(mesh, target, options, preserveBorderEdgesBoneIndices, (VertexConstraints?)null, destination, useMeshUtility, cancellationToken);

        internal static async Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, VertexConstraints? constraints, Mesh destination, bool useMeshUtility, CancellationToken cancellationToken = default)
        {
            Allocator allocator = Unity.Collections.Allocator.Persistent;
            var originalMeshDataArray = AcquireReadOnlyMeshData(mesh, useMeshUtility);
            var originalMeshData = originalMeshDataArray[0];
            var blendShapes = BlendShapeData.GetMeshBlendShapes(mesh, allocator);

            var meshSimplifier = new MeshSimplifier(allocator);
            var constraintsForMesh = constraints;
            var nativeVertexWeights = constraintsForMesh?.Weights is { } weightsForMesh ? new NativeArray<float>(weightsForMesh, allocator) : default;
            var nativeMaxDeviation = constraintsForMesh?.MaxDeviation is { } maxDeviationForMesh ? new NativeArray<float>(maxDeviationForMesh, allocator) : default;
            meshSimplifier.ExternalVertexWeights = nativeVertexWeights;
            meshSimplifier.ExternalVertexMaxDeviation = nativeMaxDeviation;
            var nativePosePositions = FlattenPosePositions(constraintsForMesh, allocator);
            meshSimplifier.ExternalPosePositions = nativePosePositions;
            var nativeSwinging = constraintsForMesh?.SwingingVertices is { } swingingForMesh ? new NativeArray<bool>(swingingForMesh, allocator) : default;
            meshSimplifier.ExternalSwingingVertices = nativeSwinging;
            var nativeCoveredGap = constraintsForMesh?.CoveredGap is { } coveredGapForMesh ? new NativeArray<float>(coveredGapForMesh, allocator) : default;
            meshSimplifier.ExternalCoveredGap = nativeCoveredGap;
            meshSimplifier.ExternalBlendShapes = blendShapes;
            var nativeBlendShapeWeights = constraintsForMesh?.BlendShapeWeights is { } shapeWeightsForMesh ? new NativeArray<float>(shapeWeightsForMesh, allocator) : default;
            meshSimplifier.ExternalBlendShapeWeights = nativeBlendShapeWeights;

            NativeBitArray nativePreserveBorderEdgesBoneIndices = new(preserveBorderEdgesBoneIndices?.Length ?? 0, allocator, NativeArrayOptions.UninitializedMemory);
            if(preserveBorderEdgesBoneIndices is not null)
            {
                for (int i = 0; i < preserveBorderEdgesBoneIndices.Length; i++)
                {
                    nativePreserveBorderEdgesBoneIndices.Set(i, preserveBorderEdgesBoneIndices[i]);
                }
            }

            var load = meshSimplifier.ScheduleLoadMeshData(originalMeshData, options, nativePreserveBorderEdgesBoneIndices);
            if (nativeVertexWeights.IsCreated) nativeVertexWeights.Dispose(load);
            if (nativeMaxDeviation.IsCreated) nativeMaxDeviation.Dispose(load);
            if (nativePosePositions.IsCreated) nativePosePositions.Dispose(load);
            if (nativeSwinging.IsCreated) nativeSwinging.Dispose(load);
            if (nativeCoveredGap.IsCreated) nativeCoveredGap.Dispose(load);

            var simplifiedMeshDataArray = Mesh.AllocateWritableMeshData(1);
            NativeList<BlendShapeData> simplifiedBlendShapes = new(allocator);
            var simplify = meshSimplifier.ScheduleSimplify(originalMeshData, blendShapes, target, nativePreserveBorderEdgesBoneIndices, load);
            nativePreserveBorderEdgesBoneIndices.Dispose(simplify);
            var write = meshSimplifier.ScheduleWriteMeshData(originalMeshData, blendShapes, simplifiedMeshDataArray[0], simplifiedBlendShapes, simplify);
            meshSimplifier.Dispose(write);
            if (nativeBlendShapeWeights.IsCreated) nativeBlendShapeWeights.Dispose(write);
            JobHandle.ScheduleBatchedJobs();
            while (!write.IsCompleted)
            {
                await Task.Yield();
            }
            write.Complete();

            originalMeshDataArray.Dispose();

            foreach (var blendShape in blendShapes)
            {
                blendShape.Dispose();
            }
            blendShapes.Dispose();

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                ApplySimplifiedMesh(mesh, simplifiedMeshDataArray, simplifiedBlendShapes.AsArray(), destination);
            }
            catch (OperationCanceledException)
            {
                simplifiedMeshDataArray.Dispose();
                throw;
            }
            finally
            {
                foreach (var simplifiedBlendShape in simplifiedBlendShapes)
                {
                    simplifiedBlendShape.Dispose();
                }
                simplifiedBlendShapes.Dispose();
            }
        }

        static NativeArray<float3> FlattenPosePositions(VertexConstraints? constraints, Allocator allocator)
        {
            var poses = constraints?.PosePositions;
            if (poses is null || poses.Length == 0 || poses[0] is null)
            {
                return default;
            }
            var vertexCount = poses[0].Length;
            var flattened = new NativeArray<float3>(vertexCount * poses.Length, allocator, NativeArrayOptions.UninitializedMemory);
            for (int pose = 0; pose < poses.Length; pose++)
            {
                if (poses[pose] is null || poses[pose].Length != vertexCount)
                {
                    flattened.Dispose();
                    return default;
                }
                for (int vertex = 0; vertex < vertexCount; vertex++)
                {
                    flattened[pose * vertexCount + vertex] = poses[pose][vertex];
                }
            }
            return flattened;
        }

        private static Mesh.MeshDataArray AcquireReadOnlyMeshData(Mesh mesh, bool useMeshUtility)
        {
            if (useMeshUtility)
            {
#if UNITY_EDITOR
                return UnityEditor.MeshUtility.AcquireReadOnlyMeshData(mesh);
#else
                throw new PlatformNotSupportedException("MeshUtility mesh access is only available in the Unity Editor.");
#endif
            }
            else
            {
                return Mesh.AcquireReadOnlyMeshData(mesh);
            }
        }

        private static Mesh.MeshDataArray AcquireReadOnlyMeshData(List<Mesh> meshes, bool useMeshUtility)
        {
            if (useMeshUtility)
            {
#if UNITY_EDITOR
                return UnityEditor.MeshUtility.AcquireReadOnlyMeshData(meshes);
#else
                throw new PlatformNotSupportedException("MeshUtility mesh access is only available in the Unity Editor.");
#endif
            }
            else
            {
                return Mesh.AcquireReadOnlyMeshData(meshes);
            }
        }

        private static void ApplySimplifiedMesh(Mesh mesh, Mesh.MeshDataArray simplifiedMeshDataArray, ReadOnlySpan<BlendShapeData> simplifiedBlendShapes, Mesh destination)
        {
            Mesh.ApplyAndDisposeWritableMeshData(simplifiedMeshDataArray, destination, MeshUpdateFlags.DontValidateIndices);
            CopyBoundsAndBindposes(mesh, destination);

            // https://github.com/RamType0/Touma.MeshSimplification/issues/23
            // Setting blend shapes on a mesh with no vertices possibly causes crash.
            if (destination.vertexCount != 0)
            {
                BlendShapeData.SetBlendShapes(destination, simplifiedBlendShapes);
            }
            else
            {
                destination.ClearBlendShapes();
            }
        }

        private static void CopyBoundsAndBindposes(Mesh source, Mesh destination)
        {
            if (source != destination)
            {
                destination.bounds = source.bounds;
#if UNITY_2023_1_OR_NEWER
                var bindposes = source.GetBindposes();
                if (bindposes.Length != 0)
                {
                    destination.SetBindposes(bindposes);
                }
#else
                var bindposes = source.bindposes;
                if (bindposes.Length != 0)
                {
                    destination.bindposes = bindposes;
                }
#endif
            }
        }

        private static void ApplySimplifiedMeshes(List<Mesh> meshes, Mesh.MeshDataArray simplifiedMeshDataArray, ReadOnlySpan<NativeList<BlendShapeData>> simplifiedBlendShapesList, List<Mesh> destinations)
        {
            Mesh.ApplyAndDisposeWritableMeshData(simplifiedMeshDataArray, destinations, MeshUpdateFlags.DontValidateIndices);
            for (int i = 0; i < meshes.Count; i++)
            {
                var mesh = meshes[i];
                var destination = destinations[i];
                var simplifiedBlendShapes = simplifiedBlendShapesList[i];
                CopyBoundsAndBindposes(mesh, destination);
                BlendShapeData.SetBlendShapes(destination, simplifiedBlendShapes.AsArray());
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="MeshSimplifier"/> with the given allocator.
        /// </summary>
        /// <param name="allocator">The <see cref="AllocatorManager.AllocatorHandle"/> for this <see cref="MeshSimplifier"/>.</param>
        public MeshSimplifier(AllocatorManager.AllocatorHandle allocator)
        {
            VertexPositionBuffer = new(allocator);

            VertexNormalBuffer = new(allocator);
            VertexTangentBuffer = new(allocator);

            VertexColorBuffer = new(allocator);

            VertexTexCoord0Buffer = new(allocator);
            VertexTexCoord1Buffer = new(allocator);
            VertexTexCoord2Buffer = new(allocator);
            VertexTexCoord3Buffer = new(allocator);
            VertexTexCoord4Buffer = new(allocator);
            VertexTexCoord5Buffer = new(allocator);
            VertexTexCoord6Buffer = new(allocator);
            VertexTexCoord7Buffer = new(allocator);

            VertexBlendWeightBuffer = new(allocator);
            VertexBlendIndicesBuffer = new(allocator);

            VertexContainingSubMeshIndices = new(allocator);

            VertexErrorQuadrics = new(allocator);
            VertexAttributeErrorQuadrics = new(allocator);
            VertexSeamPartners = new(0, allocator);
            ExternalVertexWeights = default;
            ExternalVertexMaxDeviation = default;
            VertexMaxDeviation = new(allocator);
            VertexPlaneCounts = new(allocator);
            ExternalPosePositions = default;
            ExternalSwingingVertices = default;
            VertexSwings = new(allocator);
            ExternalCoveredGap = default;
            VertexCoveredGap = new(allocator);
            ExternalBlendShapes = default;
            ExternalBlendShapeWeights = default;
            VertexPosePositions = new(allocator);
            VertexPoseQuadrics = new(allocator);
            VertexPartIds = new(allocator);
            PartTriangleCounts = new(allocator);
            VertexStrandGuards = new(allocator);
            VertexNormalQuadrics = new(allocator);


            VertexVersions = new(allocator);

            Triangles = new(allocator);
            TriangleNormals = new(allocator);

            VertexMergeOpponentVertices = new(0, allocator);
            VertexContainingTriangles = new(0, allocator);

            VertexIsDiscardedBits = new(0, allocator, NativeArrayOptions.UninitializedMemory);
            VertexIsBorderEdgeBits = new(0, allocator, NativeArrayOptions.UninitializedMemory);
            VertexIsUVSeamBits = new(0, allocator, NativeArrayOptions.UninitializedMemory);
            TriangleIsDiscardedBits = new(0, allocator, NativeArrayOptions.UninitializedMemory);

            SmartLinks = new(0, allocator);

            VertexMerges = new(allocator);
            Options = default;

            Allocator = allocator;

        }

        /// <summary>
        /// Creates and schedules a job that will load mesh data from the <paramref name="meshData"/> into this <see cref="MeshSimplifier"/>.
        /// </summary>
        /// <param name="meshData">The mesh data to load.</param>
        /// <param name="options">The options for this mesh simplification.</param>
        /// <param name="dependency">The handle of a job which the new job will depend upon.</param>
        /// <returns>The handle of a new job that will load mesh data from the <paramref name="meshData"/> into this <see cref="MeshSimplifier"/>.</returns>
        public JobHandle ScheduleLoadMeshData(Mesh.MeshData meshData, MeshSimplifierOptions options, JobHandle dependency = default)
        {
            NativeBitArray preserveBorderEdgesBoneIndices = new(0, Allocator);
            var jobHandle = ScheduleLoadMeshData(meshData, options, preserveBorderEdgesBoneIndices, dependency);

            preserveBorderEdgesBoneIndices.Dispose(jobHandle);
            return jobHandle;
        }
        
        /// <summary>
         /// Creates and schedules a job that will load mesh data from the <paramref name="meshData"/> into this <see cref="MeshSimplifier"/>.
         /// </summary>
         /// <param name="meshData">The mesh data to load.</param>
         /// <param name="options">The options for this mesh simplification.</param>
         /// <param name="dependency">The handle of a job which the new job will depend upon.</param>
         /// <returns>The handle of a new job that will load mesh data from the <paramref name="meshData"/> into this <see cref="MeshSimplifier"/>.</returns>
        public JobHandle ScheduleLoadMeshData(Mesh.MeshData meshData, MeshSimplifierOptions options, NativeBitArray preserveBorderEdgesBoneIndices, JobHandle dependency = default)
        {
            Options = options;
            var constructVertexPositionBuffer = ScheduleCopyVertexPositionBuffer(meshData, dependency);
            var constructVertexNormalBuffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.Normal, dependency);
            var constructVertexTangentBuffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.Tangent, dependency);
            var constructVertexColorBuffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.Color, dependency);
            var constructVertexTexcoord0Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord0, dependency);
            var constructVertexTexcoord1Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord1, dependency);
            var constructVertexTexcoord2Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord2, dependency);
            var constructVertexTexcoord3Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord3, dependency);
            var constructVertexTexcoord4Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord4, dependency);
            var constructVertexTexcoord5Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord5, dependency);
            var constructVertexTexcoord6Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord6, dependency);
            var constructVertexTexcoord7Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord7, dependency);
            var constructVertexBlendWeightBuffer = ScheduleCopyVertexBlendWeightBuffer(meshData, dependency);
            var constructVertexBlendIndicesBuffer = ScheduleCopyVertexBlendIndicesBuffer(meshData, dependency);

            var collectVertexContainingSubMeshIndices = ScheduleCollectVertexContainingSubMeshIndices(meshData, dependency);
            var initializeVertexVersions = ScheduleInitializeVertexVersions(meshData, dependency);

            var constructTriangles = ScheduleCopyTriangles(meshData, dependency);

            var constructVertexContainingTrianglesAndTriangleDiscardedBits = ScheduleInitializeVertexContainingTrianglesAndTriangleIsDiscardedBits(constructTriangles);

            var constructEdges = ScheduleConstructEdges(out var edges, Triangles, constructTriangles, Allocator);

            var constructVertexIsDiscardedBits = ScheduleInitializeVertexIsDiscardedBits(meshData, dependency, constructVertexContainingTrianglesAndTriangleDiscardedBits);
            var markUVSeamVertices = options.PreserveUVSeams
                ? ScheduleMarkUVSeamVertices(meshData, options, dependency, constructVertexPositionBuffer, constructVertexTexcoord0Buffer, constructVertexIsDiscardedBits)
                : new JobHandle();
            var collectSmartLinks = options.EnableSmartLink
                ? ScheduleCollectSmartLinks(
                    meshData,
                    VertexPositionBuffer,
                    VertexNormalBuffer,
                    VertexColorBuffer,
                    VertexTexCoord0Buffer,
                    VertexTexCoord1Buffer,
                    VertexTexCoord2Buffer,
                    VertexTexCoord3Buffer,
                    VertexTexCoord4Buffer,
                    VertexTexCoord5Buffer,
                    VertexTexCoord6Buffer,
                    VertexTexCoord7Buffer,
                    VertexIsDiscardedBits,
                    options,
                    SmartLinks,
                    dependency,
                    constructVertexPositionBuffer,
                    stackalloc[]
                    {
                        constructVertexNormalBuffer,
                        constructVertexColorBuffer,
                        constructVertexTexcoord0Buffer,
                        constructVertexTexcoord1Buffer,
                        constructVertexTexcoord2Buffer,
                        constructVertexTexcoord3Buffer,
                        constructVertexTexcoord4Buffer,
                        constructVertexTexcoord5Buffer,
                        constructVertexTexcoord6Buffer,
                        constructVertexTexcoord7Buffer,
                    }.CombineDependencies(),
                    constructVertexIsDiscardedBits,
                    Allocator
                    )
                : new JobHandle();


            var constructMergePairs = ScheduleConstructMergePairs(out var mergePairs, edges, SmartLinks, JobHandle.CombineDependencies(constructEdges, collectSmartLinks), Allocator);

            var blendShapes = ExternalBlendShapes.IsCreated ? ExternalBlendShapes : new NativeList<BlendShapeData>(0, Allocator);
            var collectSeamPartners = new CollectSeamPartnersJob
            {
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                VertexIsDiscardedBits = VertexIsDiscardedBits,
                VertexSeamPartners = VertexSeamPartners,
                Enabled = BorderConstraint.DevWeldSeams,
                BlendShapes = blendShapes,
            }.Schedule(JobHandle.CombineDependencies(constructVertexPositionBuffer, constructVertexIsDiscardedBits));
            if (!ExternalBlendShapes.IsCreated)
            {
                blendShapes.Dispose(collectSeamPartners);
            }
            else if (ExternalBlendShapeWeights.IsCreated)
            {
                // Seams are found on the base shape, where split vertices coincide exactly; everything else sees the displayed one.
                constructVertexPositionBuffer = new ApplyBlendShapeWeightsJob
                {
                    VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                    BlendShapes = blendShapes,
                    Weights = ExternalBlendShapeWeights,
                    Sign = 1f,
                }.Schedule(stackalloc[] { constructVertexPositionBuffer, collectSeamPartners, markUVSeamVertices, collectSmartLinks }.CombineDependencies());
            }

            NativeHashSet<int2> borderEdges = new(0, Allocator);
            var collectBorderEdges = new CollectBorderEdgesJob
            {
                Edges = edges,
                VertexSeamPartners = VertexSeamPartners,
                BorderEdges = borderEdges,
            }.Schedule(JobHandle.CombineDependencies(constructEdges, collectSeamPartners));

            var constructVertexIsBorderEdgeBits = ScheduleInitializeVertexIsBorderEdgeBits(meshData, borderEdges, dependency, collectBorderEdges);
            NativeList<ErrorQuadric> triangleErrorQuadrics = new(Allocator);
            var constructTriangleNormalsAndErrorQuadrics = ScheduleInitializeTriangleNormalsAndTriangleErrorQuadrics(meshData, triangleErrorQuadrics, dependency, constructVertexPositionBuffer, constructTriangles);

            var constructVertexErrorQuadrics = ScheduleInitializeVertexErrorQuadrics(meshData, borderEdges, triangleErrorQuadrics, dependency, constructVertexPositionBuffer, constructTriangles, constructVertexContainingTrianglesAndTriangleDiscardedBits, collectBorderEdges, constructTriangleNormalsAndErrorQuadrics);

            var constructVertexAttributeErrorQuadrics = options.UseAttributeAwareError
                ? ScheduleInitializeVertexAttributeErrorQuadrics(meshData, borderEdges, options, dependency, constructVertexPositionBuffer, constructVertexTexcoord0Buffer, constructTriangles, constructVertexContainingTrianglesAndTriangleDiscardedBits, collectBorderEdges)
                : new JobHandle();

            if (options.PreserveHairStrands && HairStrands.TipWeight > 0)
            {
                var anchorStrandTips = new AnchorStrandTipsJob
                {
                    VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                    Triangles = Triangles.AsDeferredJobArray(),
                    VertexContainingTriangles = VertexContainingTriangles,
                    VertexSeamPartners = VertexSeamPartners,
                    Weight = HairStrands.TipWeight,
                    Cosine = HairStrands.TipCosine,
                    ShortEdge = HairStrands.TipShortEdge,
                    VertexErrorQuadrics = VertexErrorQuadrics.AsDeferredJobArray(),
                    VertexAttributeErrorQuadrics = VertexAttributeErrorQuadrics.AsDeferredJobArray(),
                }.Schedule(stackalloc[] { constructVertexErrorQuadrics, constructVertexAttributeErrorQuadrics, collectSeamPartners, constructVertexPositionBuffer }.CombineDependencies());
                constructVertexErrorQuadrics = anchorStrandTips;
                constructVertexAttributeErrorQuadrics = anchorStrandTips;
            }

            var hasExternalWeights = ExternalVertexWeights.IsCreated && ExternalVertexWeights.Length == meshData.vertexCount;
            VertexPartIds.Clear();
            PartTriangleCounts.Clear();
            VertexStrandGuards.Clear();
            if (options.PreserveHairStrands)
            {
                for (int i = 0; i < meshData.vertexCount; i++)
                {
                    VertexStrandGuards.Add(!hasExternalWeights || ExternalVertexWeights[i] >= HairStrands.GuardWeight);
                }
            }
            if (options.PreserveSmallParts || hasExternalWeights)
            {
                var vertexWeights = CollectionHelper.CreateNativeArray<double>(meshData.vertexCount, Allocator, NativeArrayOptions.UninitializedMemory);
                var externalWeights = hasExternalWeights ? ExternalVertexWeights : CollectionHelper.CreateNativeArray<float>(0, Allocator);
                var computeWeights = new InitializeVertexWeightsJob
                {
                    ExternalWeights = externalWeights,
                    VertexWeights = vertexWeights,
                }.Schedule(dependency);
                if (!hasExternalWeights)
                {
                    externalWeights.Dispose(computeWeights);
                }
                if (options.PreserveSmallParts)
                {
                    VertexPartIds.ResizeUninitialized(meshData.vertexCount);
                    PartTriangleCounts.ResizeUninitialized(meshData.vertexCount);
                    computeWeights = new ComputePartSizeWeightsJob
                    {
                        VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                        Triangles = Triangles.AsDeferredJobArray(),
                        VertexSeamPartners = VertexSeamPartners,
                        Exponent = MeshSimplifierOptions.SmallPartExponent,
                        SmallPartSizeRatio = MeshSimplifierOptions.SmallPartSizeRatio,
                        VertexWeights = vertexWeights,
                        VertexPartIds = VertexPartIds.AsArray(),
                    }.Schedule(stackalloc[] { constructVertexPositionBuffer, constructTriangles, collectSeamPartners, computeWeights }.CombineDependencies());
                }
                var scaleQuadrics = new ScaleVertexQuadricsJob
                {
                    VertexWeights = vertexWeights,
                    VertexErrorQuadrics = VertexErrorQuadrics.AsDeferredJobArray(),
                    VertexAttributeErrorQuadrics = VertexAttributeErrorQuadrics.AsDeferredJobArray(),
                }.Schedule(VertexErrorQuadrics, JobsUtility.CacheLineSize, stackalloc[] { computeWeights, constructVertexErrorQuadrics, constructVertexAttributeErrorQuadrics }.CombineDependencies());
                vertexWeights.Dispose(scaleQuadrics);
                constructVertexErrorQuadrics = scaleQuadrics;
                constructVertexAttributeErrorQuadrics = scaleQuadrics;
            }

            var hasMaxDeviation = ExternalVertexMaxDeviation.IsCreated && ExternalVertexMaxDeviation.Length == meshData.vertexCount;
            JobHandle constructDeviationLimits = dependency;
            if (hasMaxDeviation)
            {
                VertexMaxDeviation.ResizeUninitialized(meshData.vertexCount);
                VertexMaxDeviation.AsArray().CopyFrom(ExternalVertexMaxDeviation);
                VertexPlaneCounts.ResizeUninitialized(meshData.vertexCount);
                constructDeviationLimits = new CountVertexPlanesJob
                {
                    VertexContainingTriangles = VertexContainingTriangles,
                    VertexPlaneCounts = VertexPlaneCounts.AsArray(),
                }.Schedule(meshData.vertexCount, 256, constructVertexContainingTrianglesAndTriangleDiscardedBits);
            }
            else
            {
                VertexMaxDeviation.Clear();
                VertexPlaneCounts.Clear();
            }

            var vertexCount = meshData.vertexCount;
            var poseCount = vertexCount > 0 && ExternalPosePositions.IsCreated ? ExternalPosePositions.Length / vertexCount : 0;
            if (poseCount > 0 && ExternalPosePositions.Length == poseCount * vertexCount)
            {
                VertexPosePositions.ResizeUninitialized(ExternalPosePositions.Length);
                VertexPosePositions.AsArray().CopyFrom(ExternalPosePositions);
                VertexPoseQuadrics.ResizeUninitialized(ExternalPosePositions.Length);
                var poseQuadrics = VertexPoseQuadrics.AsArray();
                var computePoseQuadrics = new ComputePoseQuadricsJob
                {
                    PosePositions = VertexPosePositions.AsArray(),
                    Triangles = Triangles.AsDeferredJobArray(),
                    VertexContainingTriangles = VertexContainingTriangles,
                    VertexCount = vertexCount,
                    PoseCount = poseCount,
                    PoseQuadrics = poseQuadrics,
                }.Schedule(vertexCount, 64, JobHandle.CombineDependencies(constructTriangles, constructVertexContainingTrianglesAndTriangleDiscardedBits));
                if (hasExternalWeights)
                {
                    computePoseQuadrics = new ScalePoseQuadricsJob
                    {
                        VertexWeights = ExternalVertexWeights,
                        PoseQuadrics = poseQuadrics,
                    }.Schedule(poseCount * vertexCount, 256, computePoseQuadrics);
                }
                constructDeviationLimits = JobHandle.CombineDependencies(constructDeviationLimits, computePoseQuadrics);
            }
            else
            {
                VertexPosePositions.Clear();
                VertexPoseQuadrics.Clear();
            }

            VertexCoveredGap.Clear();
            if (ExternalCoveredGap.IsCreated && ExternalCoveredGap.Length == vertexCount)
            {
                VertexCoveredGap.AddRange(ExternalCoveredGap);
            }
            VertexSwings.Clear();
            if (VertexPosePositions.Length != 0 && ExternalSwingingVertices.IsCreated && ExternalSwingingVertices.Length == vertexCount)
            {
                VertexSwings.AddRange(ExternalSwingingVertices);
            }

            VertexNormalQuadrics.Clear();
            if (options.PreserveShading && meshData.HasVertexAttribute(VertexAttribute.Normal))
            {
                VertexNormalQuadrics.ResizeUninitialized(vertexCount);
                var computeNormalQuadrics = new ComputeVertexNormalQuadricsJob
                {
                    VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                    VertexNormalBuffer = VertexNormalBuffer.AsDeferredJobArray(),
                    Triangles = Triangles.AsDeferredJobArray(),
                    VertexContainingTriangles = VertexContainingTriangles,
                    VertexSeamPartners = VertexSeamPartners,
                    VertexNormalQuadrics = VertexNormalQuadrics.AsArray(),
                }.Schedule(vertexCount, 64, stackalloc[] { constructVertexPositionBuffer, constructVertexNormalBuffer, constructTriangles, constructVertexContainingTrianglesAndTriangleDiscardedBits, collectSeamPartners }.CombineDependencies());
                constructDeviationLimits = JobHandle.CombineDependencies(constructDeviationLimits, computeNormalQuadrics);
            }

            edges.Dispose(stackalloc[] { constructMergePairs, constructVertexIsBorderEdgeBits, constructVertexErrorQuadrics, constructVertexAttributeErrorQuadrics, collectBorderEdges }.CombineDependencies());
            borderEdges.Dispose(stackalloc[] { constructVertexIsBorderEdgeBits, constructVertexErrorQuadrics, constructVertexAttributeErrorQuadrics }.CombineDependencies());

            triangleErrorQuadrics.Dispose(constructVertexErrorQuadrics);

            var constructVertexMerges = ScheduleInitializeVertexMerges(mergePairs, preserveBorderEdgesBoneIndices, constructVertexPositionBuffer, constructVertexBlendIndicesBuffer, constructVertexErrorQuadrics, constructTriangleNormalsAndErrorQuadrics, constructVertexContainingTrianglesAndTriangleDiscardedBits, constructVertexIsBorderEdgeBits, constructMergePairs, collectVertexContainingSubMeshIndices, markUVSeamVertices, constructVertexAttributeErrorQuadrics, constructVertexTexcoord0Buffer, JobHandle.CombineDependencies(collectSeamPartners, constructDeviationLimits, constructVertexNormalBuffer));

            mergePairs.Dispose(constructVertexMerges);

            return stackalloc[]
            {
                dependency,
                collectSeamPartners,
                constructDeviationLimits,

                constructVertexPositionBuffer,

                constructVertexNormalBuffer,
                constructVertexTangentBuffer,

                constructVertexColorBuffer,

                constructVertexTexcoord0Buffer,
                constructVertexTexcoord1Buffer,
                constructVertexTexcoord2Buffer,
                constructVertexTexcoord3Buffer,
                constructVertexTexcoord4Buffer,
                constructVertexTexcoord5Buffer,
                constructVertexTexcoord6Buffer,
                constructVertexTexcoord7Buffer,

                constructVertexBlendWeightBuffer,
                constructVertexBlendIndicesBuffer,

                collectVertexContainingSubMeshIndices,

                initializeVertexVersions,

                constructVertexErrorQuadrics,
                constructVertexAttributeErrorQuadrics,

                constructTriangles,
                constructTriangleNormalsAndErrorQuadrics,

                constructVertexContainingTrianglesAndTriangleDiscardedBits,

                constructVertexIsDiscardedBits,
                constructVertexIsBorderEdgeBits,

                collectSmartLinks,
                markUVSeamVertices,
                constructVertexMerges,

            }.CombineDependencies();

        }
        /// <summary>
        /// Creates and schedules a job that will simplify the mesh data.
        /// </summary>
        /// <param name="meshData">The mesh data to simplify. It must be the same with the mesh which was passed to <see cref="ScheduleLoadMeshData(Mesh.MeshData, MeshSimplifierOptions, JobHandle)"/>.</param>
        /// <param name="blendShapes">The blend shapes of the <paramref name="meshData"/>.</param>
        /// <param name="target">The simplification target for this mesh simplification.</param>
        /// <param name="dependency">The handle of a job which the new job will depend upon.</param>
        /// <returns>The handle of the new job.</returns>
        /// <remarks>
        /// After you call <see cref="ScheduleLoadMeshData(Mesh.MeshData, MeshSimplifierOptions, JobHandle)"/>, you can call this method repeatedly to incrementally simplify the same mesh data with different targets.
        /// </remarks>
        public JobHandle ScheduleSimplify(Mesh.MeshData meshData, NativeList<BlendShapeData> blendShapes, MeshSimplificationTarget target, JobHandle dependency)
        {

            NativeBitArray preserveBorderEdgesBoneIndices = new(0, Allocator);
            var jobHandle = ScheduleSimplify(meshData, blendShapes, target, preserveBorderEdgesBoneIndices, dependency);

            preserveBorderEdgesBoneIndices.Dispose(jobHandle);

            return jobHandle;
        }/// <summary>
         /// Creates and schedules a job that will simplify the mesh data.
         /// </summary>
         /// <param name="meshData">The mesh data to simplify. It must be the same with the mesh which was passed to <see cref="ScheduleLoadMeshData(Mesh.MeshData, MeshSimplifierOptions, JobHandle)"/>.</param>
         /// <param name="blendShapes">The blend shapes of the <paramref name="meshData"/>.</param>
         /// <param name="target">The simplification target for this mesh simplification.</param>
         /// <param name="dependency">The handle of a job which the new job will depend upon.</param>
         /// <returns>The handle of the new job.</returns>
         /// <remarks>
         /// After you call <see cref="ScheduleLoadMeshData(Mesh.MeshData, MeshSimplifierOptions, JobHandle)"/>, you can call this method repeatedly to incrementally simplify the same mesh data with different targets.
         /// </remarks>
        public JobHandle ScheduleSimplify(Mesh.MeshData meshData, NativeList<BlendShapeData> blendShapes, MeshSimplificationTarget target, NativeBitArray preserveBorderEdgesBoneIndices, JobHandle dependency)
        {
            return new SimplifyJob
            {
                Mesh = meshData,
                SimplificationTarget = target,
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                VertexNormalBuffer = VertexNormalBuffer.AsDeferredJobArray(),
                VertexNormalQuadrics = VertexNormalQuadrics.AsArray(),
                NormalErrorWeight = NormalError.DevWeight,
                MoveSeams = (Options.PreserveHairStrands || Options.PreserveShading) && HairStrands.MoveSeams,
                SeamCornerMode = SeamCorners.Mode,
                VertexSwings = VertexSwings.AsArray(),
                VertexTangentBuffer = VertexTangentBuffer.AsDeferredJobArray(),
                VertexColorBuffer = VertexColorBuffer.AsDeferredJobArray(),
                VertexTexCoord0Buffer = VertexTexCoord0Buffer.AsDeferredJobArray(),
                VertexTexCoord1Buffer = VertexTexCoord1Buffer.AsDeferredJobArray(),
                VertexTexCoord2Buffer = VertexTexCoord2Buffer.AsDeferredJobArray(),
                VertexTexCoord3Buffer = VertexTexCoord3Buffer.AsDeferredJobArray(),
                VertexTexCoord4Buffer = VertexTexCoord4Buffer.AsDeferredJobArray(),
                VertexTexCoord5Buffer = VertexTexCoord5Buffer.AsDeferredJobArray(),
                VertexTexCoord6Buffer = VertexTexCoord6Buffer.AsDeferredJobArray(),
                VertexTexCoord7Buffer = VertexTexCoord7Buffer.AsDeferredJobArray(),
                BlendShapes = blendShapes,
                VertexBlendWeightBuffer = VertexBlendWeightBuffer.AsDeferredJobArray(),
                VertexBlendIndicesBuffer = VertexBlendIndicesBuffer.AsDeferredJobArray(),
                VertexContainingSubMeshIndices = VertexContainingSubMeshIndices.AsDeferredJobArray(),
                VertexVersions = VertexVersions.AsDeferredJobArray(),
                Triangles = Triangles.AsDeferredJobArray(),
                TriangleNormals = TriangleNormals.AsDeferredJobArray(),
                VertexContainingTriangles = VertexContainingTriangles,
                VertexErrorQuadrics = VertexErrorQuadrics.AsDeferredJobArray(),
                VertexAttributeErrorQuadrics = VertexAttributeErrorQuadrics.AsDeferredJobArray(),
                VertexMergeOpponentVertices = VertexMergeOpponentVertices,
                DiscardedTriangle = TriangleIsDiscardedBits,
                DiscardedVertex = VertexIsDiscardedBits,
                VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
                VertexIsUVSeamBits = VertexIsUVSeamBits,
                Options = Options,
                VertexMerges = VertexMerges,
                PreserveBorderEdgesBoneIndices = preserveBorderEdgesBoneIndices,
                SmartLinks = SmartLinks,
                VertexSeamPartners = VertexSeamPartners,
                VertexMaxDeviation = VertexMaxDeviation.AsArray(),
                VertexCoveredGap = VertexCoveredGap.AsArray(),
                CoveredGapShare = CoveredSurface.GapShare,
                VertexPlaneCounts = VertexPlaneCounts.AsArray(),
                VertexPosePositions = VertexPosePositions.AsArray(),
                VertexPoseQuadrics = VertexPoseQuadrics.AsArray(),
                VertexPartIds = VertexPartIds.AsArray(),
                PartTriangleCounts = PartTriangleCounts.AsArray(),
                SmallPartFloorExponent = MeshSimplifierOptions.SmallPartFloorExponent,
                VertexStrandGuards = VertexStrandGuards.AsArray(),
                StrandSwingRange = HairStrands.SwingRange,
            }.Schedule(dependency);
        }


        /// <summary>
        /// Creates and schedules a job that will simplify the mesh data..
        /// </summary>
        /// <param name="meshData">The original mesh data.</param>
        /// <param name="blendShapes">The blend shapes of the <paramref name="meshData"/>.</param>
        /// <param name="destinationMeshData">The destination to write simplified mesh data.</param>
        /// <param name="destinationBlendShapes">The destination to write simplified blend shapes.</param>
        /// <param name="dependency">The handle of a job which the new job will depend upon.</param>
        /// <returns>The handle of the new job.</returns>
        /// <remarks>
        /// After you call <see cref="ScheduleLoadMeshData(Mesh.MeshData, MeshSimplifierOptions, JobHandle)"/>, you can call this method repeatedly to incrementally simplify the same mesh data with different targets.
        /// </remarks>
        public JobHandle ScheduleWriteMeshData(Mesh.MeshData meshData, NativeList<BlendShapeData> blendShapes, Mesh.MeshData destinationMeshData, NativeList<BlendShapeData> destinationBlendShapes, JobHandle dependency)
        {
            if (ExternalBlendShapeWeights.IsCreated)
            {
                dependency = new ApplyBlendShapeWeightsJob
                {
                    VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                    BlendShapes = blendShapes,
                    Weights = ExternalBlendShapeWeights,
                    Sign = -1f,
                }.Schedule(dependency);
            }
            return new WriteToMeshDataJob
            {
                SourceMesh = meshData,
                DestinationMesh = destinationMeshData,
                DestinationBlendShapes = destinationBlendShapes,
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                VertexNormalBuffer = VertexNormalBuffer.AsDeferredJobArray(),
                VertexTangentBuffer = VertexTangentBuffer.AsDeferredJobArray(),
                VertexColorBuffer = VertexColorBuffer.AsDeferredJobArray(),
                VertexTexCoord0Buffer = VertexTexCoord0Buffer.AsDeferredJobArray(),
                VertexTexCoord1Buffer = VertexTexCoord1Buffer.AsDeferredJobArray(),
                VertexTexCoord2Buffer = VertexTexCoord2Buffer.AsDeferredJobArray(),
                VertexTexCoord3Buffer = VertexTexCoord3Buffer.AsDeferredJobArray(),
                VertexTexCoord4Buffer = VertexTexCoord4Buffer.AsDeferredJobArray(),
                VertexTexCoord5Buffer = VertexTexCoord5Buffer.AsDeferredJobArray(),
                VertexTexCoord6Buffer = VertexTexCoord6Buffer.AsDeferredJobArray(),
                VertexTexCoord7Buffer = VertexTexCoord7Buffer.AsDeferredJobArray(),
                BlendShapes = blendShapes,
                VertexBlendWeightBuffer = VertexBlendWeightBuffer.AsDeferredJobArray(),
                VertexBlendIndicesBuffer = VertexBlendIndicesBuffer.AsDeferredJobArray(),
                VertexContainingSubMeshIndices = VertexContainingSubMeshIndices.AsDeferredJobArray(),
                Triangles = Triangles.AsDeferredJobArray(),
                DiscardedTriangle = TriangleIsDiscardedBits,
                DiscardedVertex = VertexIsDiscardedBits,
                Allocator = Allocator,
            }.Schedule(dependency);
        }
        /// <summary>
        /// Creates and schedules a job that will dispose this <see cref="MeshSimplifier"/>.
        /// </summary>
        /// <param name="inputDeps">The handle of a job which the new job will depend upon.</param>
        /// <returns>The handle of a new job that will dispose this <see cref="MeshSimplifier"/>. The new job depends upon <paramref name="inputDeps"/>.</returns>
        public JobHandle Dispose(JobHandle inputDeps)
        {
            return stackalloc[]
            {
                VertexPositionBuffer.Dispose(inputDeps),
                VertexNormalBuffer.Dispose(inputDeps),
                VertexTangentBuffer.Dispose(inputDeps),
                VertexColorBuffer.Dispose(inputDeps),
                VertexTexCoord0Buffer.Dispose(inputDeps),
                VertexTexCoord1Buffer.Dispose(inputDeps),
                VertexTexCoord2Buffer.Dispose(inputDeps),
                VertexTexCoord3Buffer.Dispose(inputDeps),
                VertexTexCoord4Buffer.Dispose(inputDeps),
                VertexTexCoord5Buffer.Dispose(inputDeps),

                VertexTexCoord6Buffer.Dispose(inputDeps),
                VertexTexCoord7Buffer.Dispose(inputDeps),

                VertexBlendWeightBuffer.Dispose(inputDeps),
                VertexBlendIndicesBuffer.Dispose(inputDeps),

                VertexContainingSubMeshIndices.Dispose(inputDeps),

                VertexErrorQuadrics.Dispose(inputDeps),
                VertexAttributeErrorQuadrics.Dispose(inputDeps),
                VertexSeamPartners.Dispose(inputDeps),
                VertexMaxDeviation.Dispose(inputDeps),
                VertexPlaneCounts.Dispose(inputDeps),
                VertexPosePositions.Dispose(inputDeps),
                VertexPoseQuadrics.Dispose(inputDeps),
                VertexSwings.Dispose(inputDeps),
                VertexCoveredGap.Dispose(inputDeps),
                VertexPartIds.Dispose(inputDeps),
                PartTriangleCounts.Dispose(inputDeps),
                VertexStrandGuards.Dispose(inputDeps),
                VertexNormalQuadrics.Dispose(inputDeps),
                VertexVersions.Dispose(inputDeps),
                Triangles.Dispose(inputDeps),
                TriangleNormals.Dispose(inputDeps),
                VertexMergeOpponentVertices.Dispose(inputDeps),
                VertexContainingTriangles.Dispose(inputDeps),
                VertexIsDiscardedBits.Dispose(inputDeps),

                VertexIsBorderEdgeBits.Dispose(inputDeps),
                VertexIsUVSeamBits.Dispose(inputDeps),
                TriangleIsDiscardedBits.Dispose (inputDeps),
                SmartLinks.Dispose(inputDeps),
                VertexMerges.Dispose(inputDeps),
            }.CombineDependencies();
        }
        /// <summary>
        /// Disposes this <see cref="MeshSimplifier"/> and releases all its resources.
        /// </summary>
        public void Dispose()
        {
            VertexPositionBuffer.Dispose();
            VertexNormalBuffer.Dispose();
            VertexTangentBuffer.Dispose();
            VertexColorBuffer.Dispose();
            VertexTexCoord0Buffer.Dispose();
            VertexTexCoord1Buffer.Dispose();
            VertexTexCoord2Buffer.Dispose();
            VertexTexCoord3Buffer.Dispose();
            VertexTexCoord4Buffer.Dispose();
            VertexTexCoord5Buffer.Dispose();

            VertexTexCoord6Buffer.Dispose();
            VertexTexCoord7Buffer.Dispose();

            VertexBlendWeightBuffer.Dispose();
            VertexBlendIndicesBuffer.Dispose();

            VertexContainingSubMeshIndices.Dispose();

            VertexErrorQuadrics.Dispose();
            VertexAttributeErrorQuadrics.Dispose();
            VertexSeamPartners.Dispose();
            VertexMaxDeviation.Dispose();
            VertexPlaneCounts.Dispose();
            VertexPosePositions.Dispose();
            VertexPoseQuadrics.Dispose();
            VertexSwings.Dispose();
            VertexCoveredGap.Dispose();
            VertexPartIds.Dispose();
            PartTriangleCounts.Dispose();
            VertexStrandGuards.Dispose();
            VertexNormalQuadrics.Dispose();
            VertexVersions.Dispose();
            Triangles.Dispose();
            TriangleNormals.Dispose();
            VertexMergeOpponentVertices.Dispose();
            VertexContainingTriangles.Dispose();
            VertexIsDiscardedBits.Dispose();

            VertexIsBorderEdgeBits.Dispose();
            VertexIsUVSeamBits.Dispose();
            TriangleIsDiscardedBits.Dispose();
            SmartLinks.Dispose();
            VertexMerges.Dispose();
        }


        JobHandle ScheduleCopyVertexPositionBuffer(Mesh.MeshData meshData, JobHandle meshDependency)
        {
            return new CopyVertexPositionBufferJob
            {
                Mesh = meshData,
                VertexPositionBuffer = VertexPositionBuffer,
            }.Schedule(meshDependency);
        }
        JobHandle ScheduleCopyVertexAttributeBufferAsFloat4(Mesh.MeshData meshData, VertexAttribute vertexAttribute, JobHandle meshDependency)
        {
            var targetBuffer = vertexAttribute switch
            {
                VertexAttribute.Normal => VertexNormalBuffer,
                VertexAttribute.Tangent => VertexTangentBuffer,
                VertexAttribute.Color => VertexColorBuffer,
                VertexAttribute.TexCoord0 => VertexTexCoord0Buffer,
                VertexAttribute.TexCoord1 => VertexTexCoord1Buffer,
                VertexAttribute.TexCoord2 => VertexTexCoord2Buffer,
                VertexAttribute.TexCoord3 => VertexTexCoord3Buffer,
                VertexAttribute.TexCoord4 => VertexTexCoord4Buffer,
                VertexAttribute.TexCoord5 => VertexTexCoord5Buffer,
                VertexAttribute.TexCoord6 => VertexTexCoord6Buffer,
                VertexAttribute.TexCoord7 => VertexTexCoord7Buffer,
                _ => throw new ArgumentOutOfRangeException(nameof(vertexAttribute)),
            };
            return new CopyVertexAttributeBufferAsFloat4Job
            {
                Mesh = meshData,
                VertexAttribute = vertexAttribute,
                VertexAttributeBuffer = targetBuffer,
            }.Schedule(meshDependency);
        }
        JobHandle ScheduleCopyVertexBlendWeightBuffer(Mesh.MeshData meshData, JobHandle meshDependency)
        {
            return new CopyVertexBlendWeightBufferJob
            {
                Mesh = meshData,
                VertexBlendWeightBuffer = VertexBlendWeightBuffer,
            }.Schedule(meshDependency);
        }
        JobHandle ScheduleCopyVertexBlendIndicesBuffer(Mesh.MeshData meshData, JobHandle meshDependency)
        {
            return new CopyVertexBlendIndicesBufferJob
            {
                Mesh = meshData,
                VertexBlendIndicesBuffer = VertexBlendIndicesBuffer,
            }.Schedule(meshDependency);
        }
        JobHandle ScheduleCollectVertexContainingSubMeshIndices(Mesh.MeshData mesh, JobHandle meshDependency)
        {
            return new CollectVertexContainingSubMeshIndicesJob
            {
                Mesh = mesh,
                VertexContainingSubMeshIndices = VertexContainingSubMeshIndices,
            }.Schedule(meshDependency);
        }

        JobHandle ScheduleInitializeVertexVersions(Mesh.MeshData mesh, JobHandle meshDependency)
        {
            return new InitializeVertexListJob<int>
            {
                MeshData = mesh,
                Buffer = VertexVersions,
                Options = NativeArrayOptions.ClearMemory,
            }.Schedule(meshDependency);
        }

        JobHandle ScheduleCopyTriangles(Mesh.MeshData mesh, JobHandle meshDependency)
        {
            return new CopyTrianglesJob
            {
                Mesh = mesh,
                Triangles = Triangles,
            }.Schedule(meshDependency);
        }
        JobHandle ScheduleInitializeVertexContainingTrianglesAndTriangleIsDiscardedBits(JobHandle trianglesDependency)
        {
            return new CollectVertexContainingTrianglesAndMarkInvalidTrianglesJob
            {
                Triangles = Triangles.AsDeferredJobArray(),
                VertexContainingTriangles = VertexContainingTriangles,
                TriangleIsDiscardedBits = TriangleIsDiscardedBits,
            }.Schedule(trianglesDependency);
        }
        static JobHandle ScheduleConstructEdges(out NativeHashSet<int2> edges, NativeList<int3> triangles, JobHandle dependency, AllocatorManager.AllocatorHandle allocator)
        {
            edges = new(0, allocator);
            return new CollectEdgesJob
            {
                Triangles = triangles.AsDeferredJobArray(),
                Edges = edges,
            }.Schedule(dependency);
        }
        JobHandle ScheduleInitializeVertexIsDiscardedBits(
            Mesh.MeshData mesh,
            JobHandle meshDependency,
            JobHandle vertexContainingTrianglesDependency)
        {
            return new FindNonReferencedVerticesJob
            {
                Mesh = mesh,
                VertexContainingTriangles = VertexContainingTriangles,
                VertexIsDiscardedBits = VertexIsDiscardedBits,
            }.Schedule(JobHandle.CombineDependencies(meshDependency, vertexContainingTrianglesDependency));
        }
        static JobHandle ScheduleCollectSmartLinks(
            Mesh.MeshData mesh,

            NativeList<float3> vertexPositionBuffer,
            NativeList<float4> vertexNormalBuffer,
            NativeList<float4> vertexColorBuffer,
            NativeList<float4> vertexTexcoord0Buffer,
            NativeList<float4> vertexTexcoord1Buffer,
            NativeList<float4> vertexTexcoord2Buffer,
            NativeList<float4> vertexTexcoord3Buffer,
            NativeList<float4> vertexTexcoord4Buffer,
            NativeList<float4> vertexTexcoord5Buffer,
            NativeList<float4> vertexTexcoord6Buffer,
            NativeList<float4> vertexTexcoord7Buffer,
            NativeBitArray vertexIsDiscardedBits,
            MeshSimplifierOptions options,
            NativeHashSet<int2> smartLinks,
            JobHandle meshDependency,
            JobHandle vertexPositionBufferDependency,
            JobHandle otherVertexAttributeBufferDependency,
            JobHandle vertexIsDiscardedBitsDependency,
            AllocatorManager.AllocatorHandle allocator
            )
        {

            NativeList<UnsafeList<int2>> subMeshSmartLinkLists = new(allocator);
            var initializeSubMeshSmartLinkLists = new InitializeSubMeshListJob<UnsafeList<int2>>
            {
                MeshData = mesh,
                Options = NativeArrayOptions.UninitializedMemory,
                Buffer = subMeshSmartLinkLists,
            }.Schedule(meshDependency);
            var collectNeighborVertexPairs = new CollectNeighborVertexPairsJob
            {
                Mesh = mesh,
                VertexPositionBuffer = vertexPositionBuffer.AsDeferredJobArray(),
                VertexIsDiscardedBits = vertexIsDiscardedBits,
                Options = options,
                SubMeshSmartLinkListAllocator = allocator,
                SubMeshSmartLinkLists = subMeshSmartLinkLists.AsDeferredJobArray(),
            }.Schedule(subMeshSmartLinkLists, 1, JobHandle.CombineDependencies(initializeSubMeshSmartLinkLists, vertexPositionBufferDependency, vertexIsDiscardedBitsDependency));
            var removeHighCostSmartLinks = new RemoveHighCostSmartLinksJob
            {
                VertexNormalBuffer = vertexNormalBuffer.AsDeferredJobArray(),
                VertexColorBuffer = vertexColorBuffer.AsDeferredJobArray(),
                VertexTexCoord0Buffer = vertexTexcoord0Buffer.AsDeferredJobArray(),
                VertexTexCoord1Buffer = vertexTexcoord1Buffer.AsDeferredJobArray(),
                VertexTexCoord2Buffer = vertexTexcoord2Buffer.AsDeferredJobArray(),
                VertexTexCoord3Buffer = vertexTexcoord3Buffer.AsDeferredJobArray(),
                VertexTexCoord4Buffer = vertexTexcoord4Buffer.AsDeferredJobArray(),
                VertexTexCoord5Buffer = vertexTexcoord5Buffer.AsDeferredJobArray(),
                VertexTexCoord6Buffer = vertexTexcoord6Buffer.AsDeferredJobArray(),
                VertexTexCoord7Buffer = vertexTexcoord7Buffer.AsDeferredJobArray(),

                Options = options,
                SubMeshSmartLinkLists = subMeshSmartLinkLists.AsDeferredJobArray(),
            }.Schedule(subMeshSmartLinkLists, 1, JobHandle.CombineDependencies(collectNeighborVertexPairs, otherVertexAttributeBufferDependency));

            var collectSmartLinks = new CollectSmartLinksJob
            {
                SubMeshSmartLinkLists = subMeshSmartLinkLists.AsDeferredJobArray(),
                SmartLinks = smartLinks,
            }.Schedule(removeHighCostSmartLinks);
            subMeshSmartLinkLists.Dispose(collectSmartLinks);
            return collectSmartLinks;
        }
        static JobHandle ScheduleConstructMergePairs(out NativeList<int2> mergePairs, NativeHashSet<int2> edges, NativeHashSet<int2> smartLinks, JobHandle dependency, AllocatorManager.AllocatorHandle allocator)
        {
            mergePairs = new(allocator);
            return new CollectMergePairsJob
            {
                Edges = edges,
                SmartLinks = smartLinks,
                MergePairs = mergePairs,
            }.Schedule(dependency);
        }

        JobHandle ScheduleInitializeVertexIsBorderEdgeBits(Mesh.MeshData mesh, NativeHashSet<int2> edges, JobHandle meshDependency, JobHandle edgesDependency)
        {
            return new MarkBorderEdgeVerticesJob
            {
                Mesh = mesh,
                BorderEdges = edges,
                VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
            }.Schedule(JobHandle.CombineDependencies(meshDependency, edgesDependency));
        }

        JobHandle ScheduleMarkUVSeamVertices(
            Mesh.MeshData mesh,
            MeshSimplifierOptions options,
            JobHandle meshDependency,
            JobHandle vertexPositionBufferDependency,
            JobHandle vertexTexCoord0BufferDependency,
            JobHandle vertexIsDiscardedBitsDependency)
        {
            return new MarkUVSeamVerticesJob
            {
                Mesh = mesh,
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                VertexTexCoord0Buffer = VertexTexCoord0Buffer.AsDeferredJobArray(),
                VertexIsDiscardedBits = VertexIsDiscardedBits,
                PositionEpsilon = math.max(options.VertexLinkDistance, 1e-6f),
                UvThreshold = options.VertexLinkUvDistance,
                VertexIsUVSeamBits = VertexIsUVSeamBits,
            }.Schedule(stackalloc[]
            {
                meshDependency,
                vertexPositionBufferDependency,
                vertexTexCoord0BufferDependency,
                vertexIsDiscardedBitsDependency,
            }.CombineDependencies());
        }


        JobHandle ScheduleInitializeTriangleNormalsAndTriangleErrorQuadrics(
            Mesh.MeshData mesh,
            NativeList<ErrorQuadric> triangleErrorQuadrics,
            JobHandle meshDependency,
            JobHandle vertexPositionBufferDependency,
            JobHandle trianglesDependency)
        {

            var initializeTriangleNormalsJob = new InitializeTriangleListJob<float3>
            {
                MeshData = mesh,
                Options = NativeArrayOptions.UninitializedMemory,
                Buffer = TriangleNormals,
            }.Schedule(meshDependency);

            var initializeTriangleErrorQuadricsJob = new InitializeTriangleListJob<ErrorQuadric>
            {
                MeshData = mesh,
                Options = NativeArrayOptions.UninitializedMemory,
                Buffer = triangleErrorQuadrics,
            }.Schedule(meshDependency);

            var computeTriangleNormalsAndErrorQuadrics = new ComputeTriangleNormalsAndErrorQuadricsJob
            {
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                Triangles = Triangles.AsDeferredJobArray(),
                TriangleNormals = TriangleNormals.AsDeferredJobArray(),
                TriangleErrorQuadrics = triangleErrorQuadrics.AsDeferredJobArray(),
            }.Schedule(
                Triangles,
            JobsUtility.CacheLineSize,
            stackalloc[]
            {
                vertexPositionBufferDependency,
                trianglesDependency,
                initializeTriangleNormalsJob,
                initializeTriangleErrorQuadricsJob,
            }.CombineDependencies());

            return computeTriangleNormalsAndErrorQuadrics;
        }

        JobHandle ScheduleInitializeVertexErrorQuadrics(
            Mesh.MeshData mesh,
            NativeHashSet<int2> edges,
            NativeList<ErrorQuadric> triangleErrorQuadrics,
            JobHandle meshDependency,
            JobHandle vertexPositionBufferDependency,
            JobHandle trianglesDependency,
            JobHandle vertexContainingTrianglesDependency,
            JobHandle edgesDependency,
            JobHandle triangleErrorQuadricsDependency)
        {

            var initializeVertexErrorQuadricsJob = new InitializeVertexListJob<ErrorQuadric>
            {
                MeshData = mesh,
                Options = NativeArrayOptions.UninitializedMemory,
                Buffer = VertexErrorQuadrics,
            }.Schedule(meshDependency);

            var computeVertexErrorQuadricsJob = new ComputeVertexErrorQuadricsJob
            {
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                Triangles = Triangles.AsDeferredJobArray(),
                VertexContainingTriangles = VertexContainingTriangles,
                BorderEdges = edges,
                BorderWeight = BorderConstraint.DevWeight,
                TriangleErrorQuadrics = triangleErrorQuadrics.AsDeferredJobArray(),
                VertexErrorQuadrics = VertexErrorQuadrics.AsDeferredJobArray(),
            }.Schedule(VertexErrorQuadrics, JobsUtility.CacheLineSize,
            stackalloc[]
            {
                vertexPositionBufferDependency,
                trianglesDependency,
                vertexContainingTrianglesDependency,
                edgesDependency,
                triangleErrorQuadricsDependency,
                initializeVertexErrorQuadricsJob,
            }.CombineDependencies());

            return computeVertexErrorQuadricsJob;
        }

        JobHandle ScheduleInitializeVertexAttributeErrorQuadrics(
            Mesh.MeshData mesh,
            NativeHashSet<int2> edges,
            MeshSimplifierOptions options,
            JobHandle meshDependency,
            JobHandle vertexPositionBufferDependency,
            JobHandle vertexTexCoord0BufferDependency,
            JobHandle trianglesDependency,
            JobHandle vertexContainingTrianglesDependency,
            JobHandle edgesDependency)
        {
            NativeList<AttributeErrorQuadric> triangleAttributeErrorQuadrics = new(Allocator);

            var initializeTriangleAttributeErrorQuadricsJob = new InitializeTriangleListJob<AttributeErrorQuadric>
            {
                MeshData = mesh,
                Options = NativeArrayOptions.UninitializedMemory,
                Buffer = triangleAttributeErrorQuadrics,
            }.Schedule(meshDependency);

            var computeTriangleAttributeErrorQuadricsJob = new ComputeTriangleAttributeErrorQuadricsJob
            {
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                VertexTexCoord0Buffer = VertexTexCoord0Buffer.AsDeferredJobArray(),
                Triangles = Triangles.AsDeferredJobArray(),
                UvWeight = options.UvErrorWeight,
                TriangleAttributeErrorQuadrics = triangleAttributeErrorQuadrics.AsDeferredJobArray(),
            }.Schedule(
                Triangles,
                JobsUtility.CacheLineSize,
                stackalloc[]
                {
                    vertexPositionBufferDependency,
                    vertexTexCoord0BufferDependency,
                    trianglesDependency,
                    initializeTriangleAttributeErrorQuadricsJob,
                }.CombineDependencies());

            var initializeVertexAttributeErrorQuadricsJob = new InitializeVertexListJob<AttributeErrorQuadric>
            {
                MeshData = mesh,
                Options = NativeArrayOptions.UninitializedMemory,
                Buffer = VertexAttributeErrorQuadrics,
            }.Schedule(meshDependency);

            var computeVertexAttributeErrorQuadricsJob = new ComputeVertexAttributeErrorQuadricsJob
            {
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                Triangles = Triangles.AsDeferredJobArray(),
                VertexContainingTriangles = VertexContainingTriangles,
                BorderEdges = edges,
                BorderWeight = BorderConstraint.DevWeight,
                TriangleAttributeErrorQuadrics = triangleAttributeErrorQuadrics.AsDeferredJobArray(),
                VertexAttributeErrorQuadrics = VertexAttributeErrorQuadrics.AsDeferredJobArray(),
            }.Schedule(
                VertexAttributeErrorQuadrics,
                JobsUtility.CacheLineSize,
                stackalloc[]
                {
                    vertexPositionBufferDependency,
                    trianglesDependency,
                    vertexContainingTrianglesDependency,
                    edgesDependency,
                    computeTriangleAttributeErrorQuadricsJob,
                    initializeVertexAttributeErrorQuadricsJob,
                }.CombineDependencies());

            triangleAttributeErrorQuadrics.Dispose(computeVertexAttributeErrorQuadricsJob);
            return computeVertexAttributeErrorQuadricsJob;
        }

        JobHandle ScheduleInitializeVertexMerges(
            NativeList<int2> edges,
            NativeBitArray preserveBorderEdgesBoneIndices,
            JobHandle vertexPositionBufferDependency,
            JobHandle vertexBlendIndicesBufferDependency,
            JobHandle vertexErrorQuadricsDependency,
            JobHandle triangleNormalsDependency,
            JobHandle vertexContainingTrianglesDependency,
            JobHandle vertexIsBorderEdgeBitsDependency,
            JobHandle edgesDependency,
            JobHandle vertexContainingSubMeshIndicesDependency,
            JobHandle vertexIsUVSeamBitsDependency,
            JobHandle vertexAttributeErrorQuadricsDependency,
            JobHandle vertexTexCoord0BufferDependency,
            JobHandle seamPartnersDependency)
        {
            NativeList<VertexMerge> unorderedDirtyVertexMerges = new(Allocator);
            var initializeVertexMergesJob = new InitializeUnorderedDirtyVertexMergesJob
            {
                Edges = edges.AsDeferredJobArray(),
                UnorderedDirtyVertexMerges = unorderedDirtyVertexMerges,
            }.Schedule(edgesDependency);

            var computeMergesJob = new ComputeMergesJob
            {
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                VertexErrorQuadrics = VertexErrorQuadrics.AsDeferredJobArray(),
                VertexAttributeErrorQuadrics = VertexAttributeErrorQuadrics.AsDeferredJobArray(),
                VertexTexCoord0Buffer = VertexTexCoord0Buffer.AsDeferredJobArray(),
                TriangleNormals = TriangleNormals.AsDeferredJobArray(),
                VertexContainingTriangles = VertexContainingTriangles,
                VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
                VertexIsUVSeamBits = VertexIsUVSeamBits,
                Edges = edges.AsDeferredJobArray(),
                UnorderedDirtyVertexMerges = unorderedDirtyVertexMerges.AsDeferredJobArray(),

                PreserveBorderEdges = Options.PreserveBorderEdges,
                PreserveSurfaceCurvature = Options.PreserveSurfaceCurvature,
                PreserveSubMeshBoundaries = Options.PreserveSubMeshBoundaries,
                PreserveUVSeams = Options.PreserveUVSeams,
                ConstrainOptimalPosition = Options.ConstrainOptimalPosition,
                MaxCollapseDisplacementFactor = Options.MaxCollapseDisplacementFactor,
                UseAttributeAwareError = Options.UseAttributeAwareError,
                UvErrorWeight = Options.UvErrorWeight,
                VertexSeamPartners = VertexSeamPartners,
                Triangles = Triangles.AsDeferredJobArray(),
                VertexMaxDeviation = VertexMaxDeviation.AsArray(),
                VertexPlaneCounts = VertexPlaneCounts.AsArray(),
                VertexPosePositions = VertexPosePositions.AsArray(),
                VertexPoseQuadrics = VertexPoseQuadrics.AsArray(),
                VertexNormalBuffer = VertexNormalBuffer.AsDeferredJobArray(),
                VertexNormalQuadrics = VertexNormalQuadrics.AsArray(),
                NormalErrorWeight = NormalError.DevWeight,
                MoveSeams = (Options.PreserveHairStrands || Options.PreserveShading) && HairStrands.MoveSeams,
                SeamCornerMode = SeamCorners.Mode,
                VertexSwings = VertexSwings.AsArray(),
                VertexBlendIndicesBuffer = VertexBlendIndicesBuffer.AsDeferredJobArray(),
                VertexContainingSubMeshIndices = VertexContainingSubMeshIndices.AsDeferredJobArray(),
                PreserveBorderEdgesBoneIndices = preserveBorderEdgesBoneIndices,
            }.Schedule(edges, JobsUtility.CacheLineSize,
            stackalloc[]
            {
                vertexPositionBufferDependency,
                vertexBlendIndicesBufferDependency,
                vertexErrorQuadricsDependency,
                triangleNormalsDependency,
                vertexContainingTrianglesDependency,
                vertexIsBorderEdgeBitsDependency,
                edgesDependency,
                vertexContainingSubMeshIndicesDependency,
                vertexIsUVSeamBitsDependency,
                vertexAttributeErrorQuadricsDependency,
                vertexTexCoord0BufferDependency,
                seamPartnersDependency,
                initializeVertexMergesJob,
            }.CombineDependencies());
            var collectVertexMergeOpponentsJob = new CollectVertexMergeOpponmentsJob
            {
                UnorderedDirtyVertexMerges = unorderedDirtyVertexMerges.AsDeferredJobArray(),
                VertexMergeOpponentVertices = VertexMergeOpponentVertices,
            }.Schedule(computeMergesJob);
            var collectVertexMergesJob = new CollectVertexMergesJob
            {
                UnorderedDirtyVertexMerges = unorderedDirtyVertexMerges.AsDeferredJobArray(),
                VertexMerges = VertexMerges,
            }.Schedule(computeMergesJob);
            var jobHandle = JobHandle.CombineDependencies(collectVertexMergeOpponentsJob, collectVertexMergesJob);
            unorderedDirtyVertexMerges.Dispose(jobHandle);
            return jobHandle;
        }


    }
}
