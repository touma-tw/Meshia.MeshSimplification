// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// The bones physics moves (VRChat PhysBones, Dynamic Bones): tails, ribbons, skirts, hair. They bend like joints do, but only once
    /// the avatar runs. A straight tail looks like a plain tube at rest, whose rings all seem superfluous; without them it cannot
    /// bend and turns into a flat strip.
    /// </summary>
    /// <remarks>Read by reflection, as neither the SDK nor Dynamic Bone is a dependency.</remarks>
    internal static class SwingingBones
    {
        /// <summary>How far each bone turns against its parent in the sampled poses, in degrees.</summary>
        internal static float BendAngle = 20f;

        sealed class Fields
        {
            public FieldInfo? Root;
            public FieldInfo? Ignored;
        }

        static readonly Dictionary<Type, Fields?> FieldsByType = new();

        static Fields? GetFields(Type type)
        {
            if (!FieldsByType.TryGetValue(type, out var fields))
            {
                for (var t = type; t != null && fields == null; t = t.BaseType)
                {
                    fields = t.Name switch
                    {
                        "VRCPhysBoneBase" => new Fields { Root = t.GetField("rootTransform"), Ignored = t.GetField("ignoreTransforms") },
                        "DynamicBone" => new Fields { Root = t.GetField("m_Root"), Ignored = t.GetField("m_Exclusions") },
                        _ => null,
                    };
                }
                FieldsByType[type] = fields;
            }
            return fields;
        }

        static IEnumerable<(Transform Root, IList? Ignored)> FindChains(GameObject avatarRoot)
        {
            foreach (var component in avatarRoot.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (component == null || GetFields(component.GetType()) is not { } fields) continue;
                var root = fields.Root?.GetValue(component) as Transform;
                yield return (root != null ? root : component.transform, fields.Ignored?.GetValue(component) as IList);
            }
        }

        /// <summary>Adds everything <see cref="Bend"/> reads besides the transforms.</summary>
        public static void AppendSignature(GameObject avatarRoot, ref Hash128 signature)
        {
            foreach (var (root, ignored) in FindChains(avatarRoot))
            {
                signature.Append(root.GetInstanceID());
                for (int i = 0; ignored != null && i < ignored.Count; i++)
                {
                    signature.Append(ignored[i] is Transform t && t != null ? t.GetInstanceID() : 0);
                }
            }
        }

        /// <summary>
        /// Curls every chain in the copy of the skeleton, each bone by <see cref="BendAngle"/>. Two poses with different
        /// <paramref name="sideways"/> bend it in perpendicular directions.
        /// </summary>
        /// <returns>The bones of all chains (of the avatar, not the copy).</returns>
        public static HashSet<Transform> Bend(GameObject avatarRoot, Dictionary<Transform, Transform> mirror, bool sideways)
        {
            var done = new HashSet<Transform>();
            foreach (var (root, ignored) in FindChains(avatarRoot))
            {
                Bend(root, Vector3.zero, ignored);
            }
            return done;

            void Bend(Transform bone, Vector3 axis, IList? ignored)
            {
                if ((ignored != null && ignored.Contains(bone)) || !mirror.TryGetValue(bone, out var copy) || !done.Add(bone))
                {
                    return;
                }
                // The root of several chains (a skirt, bangs) stays; every other bone turns along with its chain.
                if (bone.childCount == 1 || (bone.childCount > 1 && axis != Vector3.zero))
                {
                    var direction = (mirror[bone.GetChild(0)].position - copy.position).normalized;
                    // The axis stays the same along a chain, so it curls up.
                    if (direction != Vector3.zero && (axis == Vector3.zero || Mathf.Abs(Vector3.Dot(axis, direction)) > 0.7f))
                    {
                        var reference = Mathf.Abs(Vector3.Dot(direction, avatarRoot.transform.forward)) < 0.9f ? avatarRoot.transform.forward : avatarRoot.transform.up;
                        axis = Vector3.Cross(direction, reference).normalized;
                        if (sideways) axis = Vector3.Cross(direction, axis);
                    }
                    if (axis != Vector3.zero)
                    {
                        copy.rotation = Quaternion.AngleAxis(BendAngle, axis) * copy.rotation;
                    }
                }
                foreach (Transform child in bone)
                {
                    Bend(child, axis, ignored);
                }
            }
        }
    }
}
