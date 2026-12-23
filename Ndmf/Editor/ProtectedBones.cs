// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Decides which bones of a mesh keep their vertices, for the build and the preview alike.
    /// </summary>
    /// <remarks>
    /// The per bone list (hands and fingers by default) exists because a finger that looks round at rest turns into a polygon
    /// once it curls. That only concerns surfaces that bend with the hand: skin and gloves. A ring or bracelet merely follows
    /// one or two of those bones, so it is simplified to its target like any other accessory, unless the user asks to keep it
    /// with Preserve Border Edges. Bones outside the hands only get listed on purpose and always apply.
    /// </remarks>
    internal static class ProtectedBones
    {
        /// <summary>A connected surface following at least this many hand bones bends with the hand.</summary>
        const int BendingHandBones = 3;

        /// <param name="mergedInto">See <see cref="MergedBones"/>; null in the build, where outfits are already merged.</param>
        /// <param name="original">The rig before other build plugins changed it; null in the preview, where nothing has.</param>
        public static BitArray? Get(GameObject avatarRoot, AvatarMeshSimplifierTouma component, AvatarMeshSimplifierToumaRendererEntry entry, Func<Transform, Transform>? mergedInto, HumanoidRig? original = null)
        {
            var indices = AvatarMeshSimplifierTouma.GetPreserveBorderEdgesBoneIndices(avatarRoot, component, entry, mergedInto, original == null ? null : original.GetBone);
            if (indices == null || entry.Options.PreserveBorderEdges || entry.GetTargetRenderer(component) is not SkinnedMeshRenderer renderer
                || renderer.sharedMesh == null || !avatarRoot.TryGetComponent<Animator>(out var animator) || !animator.isHuman)
            {
                return indices;
            }

            var handBones = new Dictionary<Transform, int>();
            for (var bone = HumanBodyBones.LeftHand; bone < HumanBodyBones.LastBone; bone++)
            {
                if (!IsHand(bone)) continue;
                if (animator.GetBoneTransform(bone) is { } transform && transform != null) handBones[transform] = (int)bone;
                if (original?.GetBone(bone) is { } before) handBones[before] = (int)bone;
            }
            var bones = renderer.bones;
            // For each bone of the mesh, the hand bone it is (or will be merged into), or -1.
            var handBoneOf = new int[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                var bone = bones[i] != null && mergedInto != null ? mergedInto(bones[i]) : bones[i];
                handBoneOf[i] = bone != null && handBones.TryGetValue(bone, out var hand) ? hand : -1;
            }
            if (!Enumerable.Range(0, Math.Min(indices.Length, handBoneOf.Length)).Any(i => indices[i] && handBoneOf[i] >= 0)
                || BendsWithHandCached(renderer.sharedMesh, handBoneOf))
            {
                return indices;
            }
            for (int i = 0; i < indices.Length; i++)
            {
                if (handBoneOf[i] >= 0) indices[i] = false;
            }
            return indices;
        }

        static bool IsHand(HumanBodyBones bone)
            => bone is HumanBodyBones.LeftHand or HumanBodyBones.RightHand or (>= HumanBodyBones.LeftThumbProximal and <= HumanBodyBones.RightLittleDistal);

        static readonly Dictionary<int, (Hash128 Signature, bool Bends)> Cache = new();

        internal static void ClearCache() => Cache.Clear();

        static bool BendsWithHandCached(Mesh mesh, int[] handBoneOf)
        {
            var signature = new Hash128();
            signature.Append(EditorUtility.GetDirtyCount(mesh));
            signature.Append(mesh.vertexCount);
            signature.Append(handBoneOf);
            if (!Cache.TryGetValue(mesh.GetInstanceID(), out var cached) || cached.Signature != signature)
            {
                Cache[mesh.GetInstanceID()] = cached = (signature, BendsWithHand(mesh, handBoneOf));
            }
            return cached.Bends;
        }

        /// <summary>Whether a connected part of the mesh is mainly driven by several hand bones.</summary>
        internal static bool BendsWithHand(Mesh mesh, int[] handBoneOf)
        {
            if (!mesh.isReadable)
            {
                return true;
            }
            var bonesPerVertex = mesh.GetBonesPerVertex();
            var weights = mesh.GetAllBoneWeights();
            if (bonesPerVertex.Length != mesh.vertexCount)
            {
                return false; // no weights
            }
            // The dominant hand bone of each vertex (weights are sorted, the largest comes first), or -1.
            var dominant = new int[bonesPerVertex.Length];
            var used = 0UL;
            for (int vertex = 0, weight = 0; vertex < dominant.Length; weight += bonesPerVertex[vertex++])
            {
                var bone = bonesPerVertex[vertex] > 0 ? weights[weight].boneIndex : -1;
                dominant[vertex] = bone >= 0 && bone < handBoneOf.Length ? handBoneOf[bone] : -1;
                if (dominant[vertex] >= 0) used |= 1UL << dominant[vertex];
            }
            if (Count(used) < BendingHandBones)
            {
                return false;
            }

            // Connected parts; vertices split by texture seams share their position and belong together.
            var parent = new int[dominant.Length];
            var vertices = mesh.vertices;
            var byPosition = new Dictionary<Vector3, int>(parent.Length);
            for (int i = 0; i < parent.Length; i++)
            {
                parent[i] = byPosition.TryGetValue(vertices[i], out var first) ? first : i;
                if (parent[i] == i) byPosition[vertices[i]] = i;
            }
            int Root(int i)
            {
                while (parent[i] != i) i = parent[i] = parent[parent[i]];
                return i;
            }
            var triangles = mesh.triangles;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                var a = Root(triangles[i]);
                parent[Root(triangles[i + 1])] = a;
                parent[Root(triangles[i + 2])] = a;
            }
            var bonesOfPart = new Dictionary<int, ulong>();
            for (int i = 0; i < dominant.Length; i++)
            {
                if (dominant[i] < 0) continue;
                var part = Root(i);
                bonesOfPart.TryGetValue(part, out var bones);
                bonesOfPart[part] = bones |= 1UL << dominant[i];
                if (Count(bones) >= BendingHandBones) return true;
            }
            return false;
        }

        static int Count(ulong bits)
        {
            var count = 0;
            for (; bits != 0; bits &= bits - 1) count++;
            return count;
        }
    }
}
#endif
