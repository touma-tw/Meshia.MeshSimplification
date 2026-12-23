#nullable enable
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Touma.MeshSimplification.Editor
{
    /// <summary>
    /// Editor-only variant of <see cref="MeshSimplifier"/> which allows meshes with <c>Mesh.isReadable == false</c> .
    /// </summary>
    public static class EditorMeshSimplifier
    {
        public static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, Mesh destination)
            => Simplify(mesh, target, options, null, destination);

        public static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination)
            => MeshSimplifier.Simplify(mesh, target, options.ForEditorTools(), preserveBorderEdgesBoneIndices, destination, useMeshUtility: true);

        public static void SimplifyBatch(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, Mesh Destination)> parameters)
            => SimplifyBatch(parameters.Select<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, Mesh Destination), (Mesh, MeshSimplificationTarget, MeshSimplifierOptions, BitArray?, Mesh)>(p => (p.Mesh, p.Target, p.Options, null, p.Destination)).ToList());

        public static void SimplifyBatch(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters)
            => MeshSimplifier.SimplifyBatch(Sanitize(parameters), useMeshUtility: true);

        public static Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, Mesh destination, CancellationToken cancellationToken = default)
            => SimplifyAsync(mesh, target, options, null, destination, cancellationToken);

        /// <summary>
        /// Simplifies with optional per vertex constraints (importance weights and deviation limits).
        /// </summary>
        public static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, VertexConstraints? constraints, Mesh destination)
        {
            MeshSimplifier.Simplify(mesh, target, options.ForEditorTools(), preserveBorderEdgesBoneIndices, destination, useMeshUtility: true, constraints);
            if (MissedTarget(destination, target, constraints))
            {
                MeshSimplifier.Simplify(mesh, target, options.ForEditorTools(), preserveBorderEdgesBoneIndices, destination, useMeshUtility: true, WithFallback(constraints!));
            }
        }

        /// <summary>
        /// Batch variant with optional per vertex constraints for each mesh (an entry may be null).
        /// </summary>
        public static void SimplifyBatch(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters, IReadOnlyList<VertexConstraints?> constraints)
        {
            MeshSimplifier.SimplifyBatch(Sanitize(parameters), useMeshUtility: true, constraints);
            for (int i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                if (i < constraints.Count && MissedTarget(p.Destination, p.Target, constraints[i]))
                {
                    MeshSimplifier.Simplify(p.Mesh, p.Target, p.Options.ForEditorTools(), p.PreserveBorderEdgesBoneIndices, p.Destination, useMeshUtility: true, WithFallback(constraints[i]!));
                }
            }
        }

        public static async Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, VertexConstraints? constraints, Mesh destination, CancellationToken cancellationToken = default)
        {
            await MeshSimplifier.SimplifyAsync(mesh, target, options.ForEditorTools(), preserveBorderEdgesBoneIndices, constraints, destination, useMeshUtility: true, cancellationToken: cancellationToken);
            if (MissedTarget(destination, target, constraints))
            {
                await MeshSimplifier.SimplifyAsync(mesh, target, options.ForEditorTools(), preserveBorderEdgesBoneIndices, WithFallback(constraints!), destination, useMeshUtility: true, cancellationToken: cancellationToken);
            }
        }

        /// <summary>
        /// Whether best-effort deviation limits kept the mesh noticeably above an absolute triangle target, so the
        /// simplification should be redone with <see cref="VertexConstraints.FallbackMaxDeviation"/>.
        /// </summary>
        static bool MissedTarget(Mesh destination, MeshSimplificationTarget target, VertexConstraints? constraints)
        {
            if (constraints?.FallbackMaxDeviation == null || target.Kind != MeshSimplificationTargetKind.AbsoluteTriangleCount)
            {
                return false;
            }
            long triangles = 0;
            for (int i = 0; i < destination.subMeshCount; i++)
            {
                if (destination.GetTopology(i) == MeshTopology.Triangles)
                {
                    triangles += destination.GetIndexCount(i) / 3;
                }
            }
            return triangles > target.Value + Mathf.Max(2f, target.Value * 0.01f);
        }

        static VertexConstraints WithFallback(VertexConstraints constraints) => new()
        {
            Weights = constraints.Weights,
            MaxDeviation = constraints.FallbackMaxDeviation,
            PosePositions = constraints.PosePositions,
            BlendShapeWeights = constraints.BlendShapeWeights,
        };

        public static Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, CancellationToken cancellationToken = default)
            => MeshSimplifier.SimplifyAsync(mesh, target, options.ForEditorTools(), preserveBorderEdgesBoneIndices, destination, useMeshUtility: true, cancellationToken: cancellationToken);
    
        static List<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> Sanitize(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters)
            => parameters.Select(p => (p.Mesh, p.Target, p.Options.ForEditorTools(), p.PreserveBorderEdgesBoneIndices, p.Destination)).ToList();
    }
}
