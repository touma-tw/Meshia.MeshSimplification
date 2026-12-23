// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Limits how far simplification may move each part of a mesh based on the gap to the other layers of the avatar
    /// (skin under a tight top, a top under a corset...).
    /// </summary>
    /// <remarks>
    /// Where two layers are less than a few millimeters apart, the sub-millimeter displacement of a collapse is enough
    /// for the inner layer to poke through the outer one. The quadric error knows nothing about other meshes, and weighting
    /// does not help when a whole garment is tight, so each vertex instead gets a hard deviation limit of a fraction of its
    /// gap to the nearest other surface. Loose areas simplify freely; tight areas only take collapses that keep the gap.
    /// The mesh's own facing-away surfaces count as another layer too: the back of a thin ribbon or a double-sided
    /// panel sits a fraction of a millimeter behind the front and pokes through it just the same.
    /// </remarks>
    public static class LayerProximityWeights
    {
        /// <summary>World distance under which another layer limits the deviation.</summary>
        public static float SearchDistance = 0.004f;
        /// <summary>Allowed deviation as a fraction of the gap to the nearest other surface.</summary>
        public static float GapRatio = 0.25f;
        /// <summary>Smallest deviation limit (world), so already touching layers do not freeze the mesh.</summary>
        public static float MinimumDeviation = 0.0001f;
        /// <summary>Own triangles count as another layer when their normal and the vertex normal have a dot product below this.</summary>
        public static float OwnBackFaceDot = -0.5f;
        /// <summary>
        /// Allowed deviation as a fraction of the gap to the mesh's own back surface. Both sheets are simplified together under
        /// this limit; half the gap would be enough in theory, but the deviation check bounds an average, and ribbons still crossed at 35%.
        /// </summary>
        public static float OwnGapRatio = 0.25f;

        /// <summary>
        /// Computes the constraints of <paramref name="target"/>'s mesh, or null when no other layer is close.
        /// </summary>
        public static VertexConstraints? ComputeConstraints(Renderer target, IReadOnlyList<Renderer> layers)
        {
            using var cache = new LayerGeometryCache();
            return ComputeConstraints(target, layers, cache);
        }

        /// <summary>
        /// As <see cref="ComputeConstraints(Renderer, IReadOnlyList{Renderer})"/>, reusing the layers prepared in <paramref name="cache"/>
        /// by earlier calls. The caller makes sure the cache matches the current shape of the renderers.
        /// </summary>
        internal static VertexConstraints? ComputeConstraints(Renderer target, IReadOnlyList<Renderer> layers, LayerGeometryCache cache)
        {
            var targetGeometry = cache.Get(target);
            if (targetGeometry == null || targetGeometry.Vertices.Length == 0)
            {
                return null;
            }
            var localSize = RendererUtility.GetMesh(target)?.bounds.size.magnitude ?? 0f;
            var worldSize = targetGeometry.Bounds.size.magnitude;
            if (localSize <= 0f || worldSize <= 0f)
            {
                return null;
            }
            var worldToLocal = localSize / worldSize;

            var others = new List<LayerGeometry>();
            foreach (var layer in IntersectingLayers(target, targetGeometry.Bounds, layers))
            {
                if (cache.Get(layer) is { } geometry)
                {
                    others.Add(geometry);
                }
            }

            var count = targetGeometry.Vertices.Length;
            var squaredOwn = new NativeArray<float>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var squaredOthers = new NativeArray<float>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var squaredCovering = new NativeArray<float>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var squaredSearch = SearchDistance * SearchDistance;
            for (int i = 0; i < count; i++)
            {
                squaredOwn[i] = squaredOthers[i] = squaredCovering[i] = squaredSearch;
            }
            var dependency = new NearestSurfaceJob
            {
                Vertices = targetGeometry.Vertices,
                Normals = targetGeometry.Normals,
                HasNormals = targetGeometry.Normals.Length == count,
                Tree = targetGeometry.OwnTree,
                BackFacesOnly = true,
                BackFaceDot = OwnBackFaceDot,
                CloseEnough = CloseEnough(OwnGapRatio),
                SquaredDistances = squaredOwn,
            }.Schedule(count, 64, targetGeometry.Build);
            JobHandle othersDependency = default;
            JobHandle coveringDependency = default;
            var hasNormals = targetGeometry.Normals.Length == count;
            foreach (var geometry in others)
            {
                othersDependency = new NearestSurfaceJob
                {
                    Vertices = targetGeometry.Vertices,
                    Normals = targetGeometry.Normals,
                    Tree = geometry.Tree,
                    CloseEnough = CloseEnough(GapRatio),
                    SquaredDistances = squaredOthers,
                }.Schedule(count, 64, JobHandle.CombineDependencies(othersDependency, geometry.Build, targetGeometry.Build));
                if (!hasNormals) continue;
                coveringDependency = new NearestSurfaceJob
                {
                    Vertices = targetGeometry.Vertices,
                    Normals = targetGeometry.Normals,
                    HasNormals = true,
                    Tree = geometry.Tree,
                    CoveringOnly = true,
                    SquaredDistances = squaredCovering,
                }.Schedule(count, 64, JobHandle.CombineDependencies(coveringDependency, geometry.Build, targetGeometry.Build));
            }
            JobHandle.CombineDependencies(dependency, othersDependency, coveringDependency).Complete();

            var maxDeviation = new float[count];
            var othersOnly = new float[count];
            var coveredGap = new float[count];
            var anyCovered = false;
            var any = false;
            var anyOwn = false;
            for (int i = 0; i < count; i++)
            {
                var best = squaredOthers[i];
                var bestOwn = squaredOwn[i];
                coveredGap[i] = squaredCovering[i] < squaredSearch ? Mathf.Sqrt(squaredCovering[i]) * worldToLocal : float.MaxValue;
                anyCovered |= squaredCovering[i] < squaredSearch;
                if (best < squaredSearch || bestOwn < squaredSearch)
                {
                    var othersLimit = best < squaredSearch ? Mathf.Max(Mathf.Sqrt(best) * GapRatio, MinimumDeviation) * worldToLocal : float.MaxValue;
                    var ownLimit = bestOwn < squaredSearch ? Mathf.Max(Mathf.Sqrt(bestOwn) * OwnGapRatio, MinimumDeviation) * worldToLocal : float.MaxValue;
                    maxDeviation[i] = Mathf.Min(othersLimit, ownLimit);
                    othersOnly[i] = othersLimit;
                    anyOwn |= ownLimit < othersLimit;
                    any = true;
                }
                else
                {
                    maxDeviation[i] = float.MaxValue;
                    othersOnly[i] = float.MaxValue;
                }
            }
            squaredOwn.Dispose();
            squaredOthers.Dispose();
            squaredCovering.Dispose();
            // The own back-surface limits are best effort: double-sided hair cards are back to back everywhere and could
            // never reach their target under them, so the editor simplifier retries with the other layers' limits only.
            return any ? new VertexConstraints { MaxDeviation = maxDeviation, FallbackMaxDeviation = anyOwn ? othersOnly : null, CoveredGap = anyCovered ? coveredGap : null } : null;
        }

        /// <summary>Squared gap under which the deviation limit is <see cref="MinimumDeviation"/> anyway: no need to look closer.</summary>
        static float CloseEnough(float gapRatio)
        {
            if (gapRatio <= 0f) return 0f;
            var gap = MinimumDeviation / gapRatio * 0.999f;
            return gap * gap;
        }

        /// <summary>The layers near enough to <paramref name="target"/> (whose world bounds are given) to limit it.</summary>
        internal static IEnumerable<Renderer> IntersectingLayers(Renderer target, Bounds targetBounds, IReadOnlyList<Renderer> layers)
        {
            targetBounds.Expand(SearchDistance * 2f);
            foreach (var layer in layers)
            {
                if (layer != null && layer != target && layer.bounds.Intersects(targetBounds))
                {
                    yield return layer;
                }
            }
        }

        /// <summary>
        /// Renderers that can collide with others: active, enabled skinned or static mesh renderers.
        /// </summary>
        public static List<Renderer> CollectLayers(GameObject avatarRoot)
        {
            var result = new List<Renderer>();
            foreach (var renderer in avatarRoot.GetComponentsInChildren<Renderer>(false))
            {
                if (renderer.enabled && (renderer is SkinnedMeshRenderer || renderer is MeshRenderer))
                {
                    result.Add(renderer);
                }
            }
            return result;
        }
    }
}
