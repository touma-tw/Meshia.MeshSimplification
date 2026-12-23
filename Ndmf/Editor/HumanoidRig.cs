// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// The humanoid bones of an avatar at one moment.
    /// </summary>
    /// <remarks>
    /// Other build plugins may rebuild the humanoid avatar around bones of their own (body scaling tools add separate tracking
    /// bones) while the meshes stay on the original ones. The Animator then names a hand that no mesh follows: nothing would be
    /// protected, and posing it would not bend a single finger. So the build remembers the rig before anything else changes it.
    /// </remarks>
    internal sealed class HumanoidRig
    {
        /// <summary>Holds the rig read at the start of a build (NDMF build state).</summary>
        internal sealed class Original
        {
            public HumanoidRig? Rig;
        }

        public readonly Avatar Avatar;
        readonly Transform?[] bones = new Transform?[(int)HumanBodyBones.LastBone];

        HumanoidRig(Animator animator)
        {
            Avatar = animator.avatar;
            for (int i = 0; i < bones.Length; i++) bones[i] = animator.GetBoneTransform((HumanBodyBones)i);
        }

        /// <summary>The rig the Animator uses now; null when the avatar is not humanoid.</summary>
        public static HumanoidRig? Read(GameObject avatarRoot)
            => avatarRoot.TryGetComponent<Animator>(out var animator) && animator.avatar != null && animator.isHuman ? new HumanoidRig(animator) : null;

        /// <summary>The bone, or null when the avatar has none or it was destroyed since.</summary>
        public Transform? GetBone(HumanBodyBones bone) => bones[(int)bone] is { } transform && transform != null ? transform : null;

        /// <summary>
        /// The avatar whose bones move the meshes: the Animator's, unless more bones of the meshes belong to the
        /// <paramref name="original"/> rig.
        /// </summary>
        public static Avatar? FindPosingAvatar(GameObject avatarRoot, IEnumerable<Renderer> renderers, HumanoidRig? original)
        {
            var current = Read(avatarRoot);
            if (original == null || original.Avatar == null || original.Avatar == current?.Avatar) return current?.Avatar;
            var used = renderers.OfType<SkinnedMeshRenderer>().SelectMany(r => r.bones).Where(bone => bone != null).ToHashSet();
            int CountUsed(HumanoidRig? rig) => rig == null ? 0 : rig.bones.Count(bone => bone != null && used.Contains(bone));
            return CountUsed(original) > CountUsed(current) ? original.Avatar : current?.Avatar;
        }
    }
}
