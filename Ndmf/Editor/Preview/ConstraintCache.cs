// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Touma.MeshSimplification.Ndmf.Editor.Preview
{
    /// <summary>
    /// Keeps the vertex constraints of previewed renderers. They depend on the displayed shape of the avatar, not on the
    /// simplification settings, so moving a slider or switching an option must not compute them again.
    /// </summary>
    /// <remarks>
    /// Every request compares signatures of what the constraints are computed from (meshes, blend shape weights, bone
    /// transforms). Unchanged inputs return the same <see cref="VertexConstraints"/> instance, so callers can compare references.
    /// </remarks>
    [InitializeOnLoad]
    internal static class ConstraintCache
    {
        sealed class Entry
        {
            public Hash128 TargetSignature;
            public Bounds TargetBounds;
            public Hash128 LayersSignature;
            public bool HasLayers;
            public VertexConstraints? Layers;

            public Hash128 PosesSignature;
            public bool HasPoses;
            public Vector3[][]? Poses;

            public VertexConstraints? CombinedLayers;
            public Vector3[][]? CombinedPoses;
            public VertexConstraints? Combined;

            public Hash128 HairWeightsSignature;
            public bool HasHairWeights;
            public float[]? HairWeights;

            public VertexConstraints? HairSource;
            public float[]? HairWeightsUsed;
            public VertexConstraints? Hair;

            public Hash128 PatternsSignature;
            public bool HasPatterns;
            public VertexConstraints? PatternsSource;
            public VertexConstraints? Patterns;
        }

        /// <summary>Seconds without use after which the prepared layer geometry is released.</summary>
        const double GeometryLifetime = 60;

        static readonly Dictionary<Renderer, Entry> Entries = new();
        static readonly LayerGeometryCache Geometries = new();
        static readonly Dictionary<Renderer, Hash128> GeometrySignatures = new();
        static double lastGeometryUse;

        /// <summary>Seconds without use after which the hidden posed skeleton is destroyed: long enough for dragging a blend shape.</summary>
        const double SkeletonLifetime = 5;

        static PoseSampler.PosedSkeleton? skeleton;
        static GameObject? skeletonAvatar;
        static Hash128 skeletonSignature;
        static double lastSkeletonUse;

        /// <summary>Time spent per editor update on destroying skeletons that are no longer needed.</summary>
        const double DisposeMilliseconds = 4;

        static readonly List<PoseSampler.PosedSkeleton> DiscardedSkeletons = new();

        // Signatures read the whole avatar; nothing changes it while one editor update processes preview nodes.
        static readonly Dictionary<Renderer, Hash128> SurfaceSignaturesThisUpdate = new();
        static readonly Dictionary<GameObject, Hash128> SkeletonSignaturesThisUpdate = new();
        static readonly Dictionary<GameObject, List<Renderer>> LayersThisUpdate = new();

        static ConstraintCache()
        {
            EditorApplication.update += OnUpdate;
            AssemblyReloadEvents.beforeAssemblyReload += Clear;
            EditorApplication.quitting += Clear;
            EditorApplication.playModeStateChanged += _ => Clear();
        }

        static void OnUpdate()
        {
            if (SurfaceSignaturesThisUpdate.Count > 0) SurfaceSignaturesThisUpdate.Clear();
            if (SkeletonSignaturesThisUpdate.Count > 0) SkeletonSignaturesThisUpdate.Clear();
            if (LayersThisUpdate.Count > 0) LayersThisUpdate.Clear();
            if (skeleton != null && EditorApplication.timeSinceStartup - lastSkeletonUse > SkeletonLifetime)
            {
                DiscardSkeleton();
            }
            if (DiscardedSkeletons.Count > 0 && DiscardedSkeletons[0].DisposeGradually(DisposeMilliseconds))
            {
                DiscardedSkeletons.RemoveAt(0);
            }
            if (GeometrySignatures.Count > 0 && EditorApplication.timeSinceStartup - lastGeometryUse > GeometryLifetime)
            {
                ClearGeometries();
                foreach (var destroyed in Entries.Keys.Where(r => r == null).ToList())
                {
                    Entries.Remove(destroyed);
                }
            }
        }

        static void ClearGeometries()
        {
            Geometries.Dispose();
            GeometrySignatures.Clear();
        }

        static void DiscardSkeleton()
        {
            if (skeleton != null) DiscardedSkeletons.Add(skeleton);
            skeleton = null;
            skeletonAvatar = null;
        }

        internal static void Clear()
        {
            // Nothing hidden may outlive an assembly reload, so no waiting for later updates here.
            DiscardSkeleton();
            foreach (var discarded in DiscardedSkeletons)
            {
                discarded.Dispose();
            }
            DiscardedSkeletons.Clear();
            ClearGeometries();
#if ENABLE_MODULAR_AVATAR
            ProtectedBones.ClearCache();
#endif
            Entries.Clear();
            OnUpdate();
        }

        /// <summary>
        /// Constraints of <paramref name="target"/> as the build computes them.
        /// </summary>
        /// <param name="previewed">
        /// All renderers previewed on this avatar. Posing the skeleton costs the same for one mesh as for all of them, so
        /// whatever is out of date is sampled together.
        /// </param>
        public static VertexConstraints? Get(GameObject avatarRoot, Renderer target, bool avoidLayerClipping, Func<IEnumerable<Renderer>> previewed)
        {
            var entry = GetEntry(target);
            var layers = avoidLayerClipping ? GetLayerConstraints(avatarRoot, target, entry) : null;
            var poses = GetPoses(avatarRoot, target, entry, previewed);
            if (entry.Combined == null || !ReferenceEquals(entry.CombinedLayers, layers) || !ReferenceEquals(entry.CombinedPoses, poses))
            {
                entry.CombinedLayers = layers;
                entry.CombinedPoses = poses;
                entry.Combined = layers == null && poses == null ? null : new VertexConstraints
                {
                    Weights = layers?.Weights,
                    MaxDeviation = layers?.MaxDeviation,
                    FallbackMaxDeviation = layers?.FallbackMaxDeviation,
                    CoveredGap = layers?.CoveredGap,
                    PosePositions = poses,
                    SwingingVertices = PoseSampler.GetSwingingVertices(poses),
                };
            }
            return entry.Combined;
        }

        /// <summary>
        /// <paramref name="constraints"/> (from <see cref="Get"/>, if any) with what <see cref="MeshSimplifierOptions.PreserveHairStrands"/> adds.
        /// </summary>
        public static VertexConstraints GetHair(GameObject avatarRoot, Renderer target, VertexConstraints? constraints)
        {
            var entry = GetEntry(target);
            var weights = GetHairWeights(avatarRoot, target, entry);
            // The displayed shape is part of the weights' signature, so the same weights mean the same blend shape weights.
            if (entry.Hair == null || !ReferenceEquals(entry.HairSource, constraints) || !ReferenceEquals(entry.HairWeightsUsed, weights))
            {
                entry.HairSource = constraints;
                entry.HairWeightsUsed = weights;
                entry.Hair = HairConstraints.Create(constraints, target, weights);
            }
            return entry.Hair;
        }

        /// <summary>
        /// <paramref name="constraints"/> (from the methods above, if any) with what <see cref="MeshSimplifierOptions.PreservePatterns"/> adds.
        /// </summary>
        public static VertexConstraints? GetPatterns(Renderer target, VertexConstraints? constraints)
        {
            var entry = GetEntry(target);
            var signature = PatternConstraints.Signature(target);
            AppendShape(ref signature, target);
            if (!entry.HasPatterns || entry.PatternsSignature != signature || !ReferenceEquals(entry.PatternsSource, constraints))
            {
                entry.PatternsSource = constraints;
                entry.PatternsSignature = signature;
                entry.Patterns = PatternConstraints.Create(constraints, target);
                entry.HasPatterns = true;
            }
            return entry.Patterns;
        }

        static float[]? GetHairWeights(GameObject avatarRoot, Renderer target, Entry entry)
        {
            var bounds = GetGeometry(target)?.Bounds ?? default;
            var occluders = HairConstraints.Occluders(target, bounds, GetLayers(avatarRoot)).ToList();
            var signature = SurfaceSignature(target);
            var material = OccluderTriangles.Signature(target);
            signature.Append(ref material);
            foreach (var occluder in occluders)
            {
                var occluderSignature = SurfaceSignature(occluder);
                signature.Append(ref occluderSignature);
                material = OccluderTriangles.Signature(occluder);
                signature.Append(ref material);
            }
            if (!entry.HasHairWeights || entry.HairWeightsSignature != signature)
            {
                foreach (var occluder in occluders)
                {
                    GetGeometry(occluder);
                }
                entry.HairWeights = HairConstraints.ComputeWeights(target, occluders, Geometries);
                entry.HairWeightsSignature = signature;
                entry.HasHairWeights = true;
                // Even if the weights could not be computed (null both times), the shape may have changed.
                entry.Hair = null;
            }
            return entry.HairWeights;
        }

        static List<Renderer> GetLayers(GameObject avatarRoot)
        {
            if (!LayersThisUpdate.TryGetValue(avatarRoot, out var layers))
            {
                LayersThisUpdate[avatarRoot] = layers = LayerProximityWeights.CollectLayers(avatarRoot);
            }
            return layers;
        }

        static Entry GetEntry(Renderer renderer)
        {
            if (!Entries.TryGetValue(renderer, out var entry))
            {
                Entries[renderer] = entry = new Entry();
            }
            return entry;
        }

        static VertexConstraints? GetLayerConstraints(GameObject avatarRoot, Renderer target, Entry entry)
        {
            var layers = GetLayers(avatarRoot);
            var targetSignature = SurfaceSignature(target);
            if (!entry.HasLayers || entry.TargetSignature != targetSignature)
            {
                entry.HasLayers = false;
                entry.TargetSignature = targetSignature;
                entry.TargetBounds = GetGeometry(target)?.Bounds ?? default;
            }

            var signature = targetSignature;
            signature.Append(LayerProximityWeights.SearchDistance);
            signature.Append(LayerProximityWeights.GapRatio);
            signature.Append(LayerProximityWeights.MinimumDeviation);
            signature.Append(LayerProximityWeights.OwnBackFaceDot);
            signature.Append(LayerProximityWeights.OwnGapRatio);
            var near = LayerProximityWeights.IntersectingLayers(target, entry.TargetBounds, layers).ToList();
            foreach (var layer in near)
            {
                var layerSignature = SurfaceSignature(layer);
                signature.Append(ref layerSignature);
            }

            if (!entry.HasLayers || entry.LayersSignature != signature)
            {
                GetGeometry(target);
                foreach (var layer in near)
                {
                    GetGeometry(layer);
                }
                entry.Layers = LayerProximityWeights.ComputeConstraints(target, near, Geometries);
                entry.LayersSignature = signature;
                entry.HasLayers = true;
            }
            return entry.Layers;
        }

        /// <summary>Makes sure <see cref="Geometries"/> holds the current surface of <paramref name="renderer"/>.</summary>
        static LayerGeometry? GetGeometry(Renderer renderer)
        {
            lastGeometryUse = EditorApplication.timeSinceStartup;
            var signature = SurfaceSignature(renderer);
            signature.Append(LayerProximityWeights.SearchDistance);
            if (!GeometrySignatures.TryGetValue(renderer, out var existing) || existing != signature)
            {
                Geometries.Remove(renderer);
                GeometrySignatures[renderer] = signature;
            }
            return Geometries.Get(renderer);
        }

        static Vector3[][]? GetPoses(GameObject avatarRoot, Renderer target, Entry entry, Func<IEnumerable<Renderer>> previewed)
        {
            if (target is not SkinnedMeshRenderer)
            {
                return null;
            }
            if (entry.HasPoses && entry.PosesSignature == PosesSignature(avatarRoot, target))
            {
                return entry.Poses;
            }

            var outdated = previewed().Append(target).Distinct().Where(r =>
                r is SkinnedMeshRenderer && (GetEntry(r) is var other) && (!other.HasPoses || other.PosesSignature != PosesSignature(avatarRoot, r))).ToList();
            var samples = PoseSampler.CanSample(avatarRoot, outdated) ? GetSkeleton(avatarRoot).Sample(outdated) : new Dictionary<Renderer, Vector3[][]>();
            foreach (var renderer in outdated)
            {
                var updated = GetEntry(renderer);
                samples.TryGetValue(renderer, out updated.Poses);
                updated.PosesSignature = PosesSignature(avatarRoot, renderer);
                updated.HasPoses = true;
            }
            return entry.Poses;
        }

        static PoseSampler.PosedSkeleton GetSkeleton(GameObject avatarRoot)
        {
            lastSkeletonUse = EditorApplication.timeSinceStartup;
            var signature = SkeletonSignature(avatarRoot);
            if (skeleton == null || !skeleton.IsAlive || skeletonAvatar != avatarRoot || skeletonSignature != signature)
            {
                DiscardSkeleton();
                skeleton = new PoseSampler.PosedSkeleton(avatarRoot);
                skeletonAvatar = avatarRoot;
                skeletonSignature = signature;
            }
            return skeleton;
        }

        // ------------------------------------------------------------------ signatures

        static Hash128 SkeletonSignature(GameObject avatarRoot)
        {
            if (!SkeletonSignaturesThisUpdate.TryGetValue(avatarRoot, out var signature))
            {
                SkeletonSignaturesThisUpdate[avatarRoot] = signature = PoseSampler.SkeletonSignature(avatarRoot);
            }
            return signature;
        }

        static Hash128 PosesSignature(GameObject avatarRoot, Renderer renderer)
        {
            var signature = SkeletonSignature(avatarRoot);
            AppendShape(ref signature, renderer);
            if (renderer is SkinnedMeshRenderer skinned)
            {
                signature.Append(InstanceId(skinned.rootBone));
                foreach (var bone in skinned.bones)
                {
                    signature.Append(InstanceId(bone));
                }
            }
            return signature;
        }

        /// <summary>Identifies the surface of a renderer in world space: mesh, blend shape weights, bones and placement.</summary>
        static Hash128 SurfaceSignature(Renderer renderer)
        {
            if (SurfaceSignaturesThisUpdate.TryGetValue(renderer, out var signature))
            {
                return signature;
            }
            signature = default;
            AppendShape(ref signature, renderer);
            if (renderer is SkinnedMeshRenderer skinned)
            {
                foreach (var bone in skinned.bones)
                {
                    AppendTransform(ref signature, bone);
                }
                AppendTransform(ref signature, skinned.rootBone);
            }
            AppendTransform(ref signature, renderer.transform);
            SurfaceSignaturesThisUpdate[renderer] = signature;
            return signature;
        }

        static void AppendShape(ref Hash128 signature, Renderer renderer)
        {
            signature.Append(InstanceId(renderer));
            var mesh = RendererUtility.GetMesh(renderer);
            signature.Append(InstanceId(mesh));
            if (mesh == null)
            {
                return;
            }
            signature.Append(EditorUtility.GetDirtyCount(mesh));
            signature.Append(mesh.vertexCount);
            var bounds = mesh.bounds;
            signature.Append(ref bounds);
            if (renderer is SkinnedMeshRenderer skinned)
            {
                signature.Append((int)skinned.quality);
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    signature.Append(skinned.GetBlendShapeWeight(i));
                }
            }
        }

        static void AppendTransform(ref Hash128 signature, Transform? transform)
        {
            var matrix = transform != null ? transform.localToWorldMatrix : default;
            signature.Append(ref matrix);
        }

        static int InstanceId(UnityEngine.Object? target) => target != null ? target.GetInstanceID() : 0;

        /// <summary>A reimported model keeps its instance ids, so the signatures cannot see that its content changed.</summary>
        sealed class ReimportWatcher : AssetPostprocessor
        {
            static readonly HashSet<string> WithoutMeshes = new(StringComparer.OrdinalIgnoreCase)
            {
                ".mat", ".unity", ".anim", ".controller", ".cs", ".shader", ".png", ".jpg", ".jpeg", ".psd", ".tga", ".exr", ".json", ".txt",
            };

            static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
            {
                if (Entries.Count > 0 && importedAssets.Any(path => !WithoutMeshes.Contains(Path.GetExtension(path))))
                {
                    Clear();
                }
            }
        }
    }
}
