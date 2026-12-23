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
            Finish(mesh, target, options, preserveBorderEdgesBoneIndices, constraints, destination);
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
                Finish(p.Mesh, p.Target, p.Options, p.PreserveBorderEdgesBoneIndices, i < constraints.Count ? constraints[i] : null, p.Destination);
            }
        }

        /// <summary>
        /// Relaxes the constraints of a simplified mesh that cannot meet its target under them: first the deviation
        /// limits where a layer on top is checked anyway, then that check, then the protected bones, then the other limits. Same steps as <see cref="SimplifyAsync(Mesh, MeshSimplificationTarget, MeshSimplifierOptions, BitArray?, VertexConstraints?, Mesh, CancellationToken)"/>.
        /// </summary>
        static void Finish(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? bones, VertexConstraints? constraints, Mesh destination)
        {
            var requested = constraints;
            bool Fails() => MissedTarget(destination, target) || LostParts(mesh, destination);
            void Run(MeshSimplificationTarget to, BitArray? kept, VertexConstraints? limits, Mesh output)
                => MeshSimplifier.Simplify(mesh, to, options.ForEditorTools(), kept, output, useMeshUtility: true, limits);

            if (constraints?.CoveredGap != null && Fails())
            {
                Run(target, bones, constraints = WithoutLimitsUnderCover(constraints), destination);
                if (Fails()) Run(target, bones, constraints = WithoutCover(requested), destination);
            }
            if (ProtectsBones(mesh, target, bones))
            {
                var missed = MissedTarget(destination, target);
                if (!missed)
                {
                    var probe = new Mesh();
                    try
                    {
                        Run(WithReserve(target), bones, WithoutCover(requested), probe);
                        missed = MissedTarget(probe, WithReserve(target));
                    }
                    finally
                    {
                        Object.DestroyImmediate(probe);
                    }
                }
                if (missed)
                {
                    bones = null;
                    Run(target, null, constraints, destination);
                }
            }
            if (constraints?.FallbackMaxDeviation != null && Fails())
            {
                Run(target, bones, WithFallback(constraints), destination);
            }
        }

        public static async Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, VertexConstraints? constraints, Mesh destination, CancellationToken cancellationToken = default)
        {
            var bones = preserveBorderEdgesBoneIndices;
            var requested = constraints;
            bool Fails() => MissedTarget(destination, target) || LostParts(mesh, destination);
            Task Run(MeshSimplificationTarget to, BitArray? kept, VertexConstraints? limits, Mesh output)
                => MeshSimplifier.SimplifyAsync(mesh, to, options.ForEditorTools(), kept, limits, output, useMeshUtility: true, cancellationToken: cancellationToken);

            await Run(target, bones, constraints, destination);
            if (constraints?.CoveredGap != null && Fails())
            {
                await Run(target, bones, constraints = WithoutLimitsUnderCover(constraints), destination);
                if (Fails()) await Run(target, bones, constraints = WithoutCover(requested), destination);
            }
            if (ProtectsBones(mesh, target, bones))
            {
                var missed = MissedTarget(destination, target);
                if (!missed)
                {
                    var probe = new Mesh();
                    try
                    {
                        await Run(WithReserve(target), bones, WithoutCover(requested), probe);
                        missed = MissedTarget(probe, WithReserve(target));
                    }
                    finally
                    {
                        Object.DestroyImmediate(probe);
                    }
                }
                if (missed)
                {
                    bones = null;
                    await Run(target, null, constraints, destination);
                }
            }
            if (constraints?.FallbackMaxDeviation != null && Fails())
            {
                await Run(target, bones, WithFallback(constraints), destination);
            }
        }

        /// <summary>
        /// Protected bones are given up when the rest of the mesh cannot reach a target this much lower. Right above the lowest count
        /// it can reach, everything else is already used up: a glove with intact fingers lost its sleeve.
        /// </summary>
        const float ProtectedBonesReserve = 0.05f;

        static MeshSimplificationTarget WithReserve(MeshSimplificationTarget target)
            => new() { Kind = target.Kind, Value = target.Value * (1f - ProtectedBonesReserve) };

        /// <summary>Whether bones are kept while the mesh is reduced to an absolute triangle count.</summary>
        static bool ProtectsBones(Mesh mesh, MeshSimplificationTarget target, BitArray? bones)
            => bones != null && target.Kind == MeshSimplificationTargetKind.AbsoluteTriangleCount && bones.Cast<bool>().Any(kept => kept) && CountTriangles(mesh) > target.Value;

        /// <summary>Whether best-effort constraints kept the mesh noticeably above an absolute triangle target.</summary>
        static bool MissedTarget(Mesh destination, MeshSimplificationTarget target)
            => target.Kind == MeshSimplificationTargetKind.AbsoluteTriangleCount
                && CountTriangles(destination) > target.Value + Mathf.Max(2f, target.Value * 0.01f);

        /// <summary>
        /// Whether whole parts of the mesh are gone. It happens when limits hold nearly everything else: the few parts without limits
        /// then pay for the whole reduction until nothing is left of them, although the target is reached.
        /// </summary>
        static bool LostParts(Mesh mesh, Mesh destination) => CountParts(destination) < CountParts(mesh);

        /// <summary>Number of connected parts; vertices split by seams share their position and belong together.</summary>
        static int CountParts(Mesh mesh)
        {
            var vertices = mesh.vertices;
            var parents = new int[vertices.Length];
            var first = new Dictionary<Vector3, int>(vertices.Length);
            for (int i = 0; i < vertices.Length; i++)
            {
                if (!first.TryGetValue(vertices[i], out parents[i])) first[vertices[i]] = parents[i] = i;
            }
            int Root(int i)
            {
                while (parents[i] != i) i = parents[i] = parents[parents[i]];
                return i;
            }
            var triangles = mesh.triangles;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                var root = Root(triangles[i]);
                parents[Root(triangles[i + 1])] = root;
                parents[Root(triangles[i + 2])] = root;
            }
            var roots = new HashSet<int>();
            foreach (var vertex in triangles) roots.Add(Root(vertex));
            return roots.Count;
        }

        static long CountTriangles(Mesh mesh)
        {
            long triangles = 0;
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                if (mesh.GetTopology(i) == MeshTopology.Triangles)
                {
                    triangles += mesh.GetIndexCount(i) / 3;
                }
            }
            return triangles;
        }

        /// <summary>
        /// Lifts the average limits under other layers and leaves only the check of the gap itself, which keeps the surface inside with
        /// fewer triangles: skin under tight stockings could not get below 7,300 of 9,228 triangles before, and gets to 6,500 now.
        /// </summary>
        static VertexConstraints WithoutLimitsUnderCover(VertexConstraints constraints)
        {
            float[]? Lift(float[]? limits) => limits?.Select((limit, i) => constraints.CoveredGap![i] < float.MaxValue ? float.MaxValue : limit).ToArray();
            return new()
            {
                Weights = constraints.Weights,
                MaxDeviation = Lift(constraints.MaxDeviation),
                FallbackMaxDeviation = constraints.FallbackMaxDeviation,
                CoveredGap = constraints.CoveredGap,
                PosePositions = constraints.PosePositions,
                SwingingVertices = constraints.SwingingVertices,
                BlendShapeWeights = constraints.BlendShapeWeights,
            };
        }

        static VertexConstraints? WithoutCover(VertexConstraints? constraints) => constraints?.CoveredGap == null ? constraints : new()
        {
            Weights = constraints.Weights,
            MaxDeviation = constraints.MaxDeviation,
            FallbackMaxDeviation = constraints.FallbackMaxDeviation,
            PosePositions = constraints.PosePositions,
            SwingingVertices = constraints.SwingingVertices,
            BlendShapeWeights = constraints.BlendShapeWeights,
        };

        static VertexConstraints WithFallback(VertexConstraints constraints) => new()
        {
            Weights = constraints.Weights,
            MaxDeviation = constraints.FallbackMaxDeviation,
            PosePositions = constraints.PosePositions,
            SwingingVertices = constraints.SwingingVertices,
            BlendShapeWeights = constraints.BlendShapeWeights,
        };

        public static Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, CancellationToken cancellationToken = default)
            => MeshSimplifier.SimplifyAsync(mesh, target, options.ForEditorTools(), preserveBorderEdgesBoneIndices, destination, useMeshUtility: true, cancellationToken: cancellationToken);
    
        static List<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> Sanitize(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters)
            => parameters.Select(p => (p.Mesh, p.Target, p.Options.ForEditorTools(), p.PreserveBorderEdgesBoneIndices, p.Destination)).ToList();
    }
}
