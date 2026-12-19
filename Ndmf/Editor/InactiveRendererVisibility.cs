// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System;
using System.Collections.Generic;
using nadena.dev.ndmf.runtime;
using UnityEditor;
using UnityEngine;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Guesses which renderers end up in the uploaded avatar, and so count against VRChat's triangle budget.
    /// </summary>
    /// <remarks>
    /// VRChat counts the triangles of every uploaded renderer, active or not, so a toggleable accessory that starts hidden
    /// still counts against the budget. A GameObject that nothing ever turns on (an alternate outfit left disabled) is
    /// removed by optimizers such as Avatar Optimizer and does not. An inactive GameObject is treated as showable when an
    /// animation clip used by the avatar animates <c>m_IsActive</c> or a renderer's <c>m_Enabled</c> on an object of its
    /// name, when a toggle component (VRCFury, Modular Avatar Object Toggle) references it, or when it carries a VRCFury
    /// component itself (VRCFury processes inactive objects at upload). Other references, such as an Avatar Optimizer
    /// Merge Skinned Mesh listing a disabled outfit, do not count. Anything under a VRCFury "Delete During Upload" is not
    /// uploaded at all, active or not.
    /// </remarks>
    static class InactiveRendererVisibility
    {
        /// <summary>Returns a predicate telling whether a renderer under the avatar of <paramref name="component"/> is uploaded.</summary>
        public static Func<Renderer, bool> Create(GameObject component)
        {
            var avatarRoot = RuntimeUtil.FindAvatarInParents(component.transform);
            if (avatarRoot == null)
            {
                return _ => false;
            }

            var animatedNames = new HashSet<string>();
            var referenced = new HashSet<GameObject>();
            var clips = new HashSet<AnimationClip>();
            var vrcFuryHosts = new HashSet<GameObject>();
            var deleted = new HashSet<GameObject>();
            foreach (var source in avatarRoot.GetComponentsInChildren<Component>(true))
            {
                if (source == null || source is Transform || source is Renderer || source is MeshFilter)
                {
                    continue;
                }
                var typeName = source.GetType().FullName ?? "";
                var isVrcFury = typeName.Contains("VRCFury");
                var isToggle = isVrcFury || typeName.Contains("ObjectToggle");
                using var serialized = new SerializedObject(source);
                var property = serialized.GetIterator();
                var deletes = false;
                while (property.Next(true))
                {
                    if (isVrcFury && property.propertyType == SerializedPropertyType.ManagedReference
                        && (property.managedReferenceFullTypename ?? "").EndsWith("DeleteDuringUpload"))
                    {
                        deletes = true;
                    }
                    if (property.propertyType != SerializedPropertyType.ObjectReference || property.objectReferenceValue == null)
                    {
                        continue;
                    }
                    switch (property.objectReferenceValue)
                    {
                        case AnimationClip clip:
                            clips.Add(clip);
                            break;
                        case RuntimeAnimatorController controller:
                            clips.UnionWith(controller.animationClips);
                            break;
                        case GameObject gameObject when isToggle:
                            referenced.Add(gameObject);
                            break;
                        case Component other when isToggle && other != null:
                            referenced.Add(other.gameObject);
                            break;
                    }
                }
                if (deletes)
                {
                    deleted.Add(source.gameObject);
                }
                else if (isVrcFury)
                {
                    vrcFuryHosts.Add(source.gameObject);
                }
            }
            foreach (var clip in clips)
            {
                if (clip == null)
                {
                    continue;
                }
                foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                {
                    var toggles = binding.propertyName == "m_IsActive"
                        || (binding.propertyName == "m_Enabled" && typeof(Renderer).IsAssignableFrom(binding.type));
                    if (toggles)
                    {
                        var slash = binding.path.LastIndexOf('/');
                        animatedNames.Add(slash < 0 ? binding.path : binding.path.Substring(slash + 1));
                    }
                }
            }

            // An inactive object holding a VRCFury component (on itself or below) is set up by VRCFury at upload.
            foreach (var host in vrcFuryHosts)
            {
                for (var current = host.transform; current != null && current != avatarRoot; current = current.parent)
                {
                    referenced.Add(current.gameObject);
                }
            }

            return renderer =>
            {
                for (var current = renderer.transform; current != null && current != avatarRoot; current = current.parent)
                {
                    if (deleted.Contains(current.gameObject) || current.CompareTag("EditorOnly"))
                    {
                        return false;
                    }
                    if (!current.gameObject.activeSelf && !referenced.Contains(current.gameObject) && !animatedNames.Contains(current.name))
                    {
                        return false;
                    }
                }
                return true;
            };
        }
    }
}
