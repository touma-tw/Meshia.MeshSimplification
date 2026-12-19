// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Samples the vertex positions of avatar meshes in a few representative poses (bent elbows, knees, hips...),
    /// so the simplifier can measure how a merge looks when joints bend, not only in the rest pose.
    /// </summary>
    /// <remarks>
    /// The avatar is never touched: the Transform hierarchy is mirrored into hidden objects, posed with
    /// <see cref="HumanPoseHandler"/>, and the meshes are baked against the mirrored bones.
    /// </remarks>
    public static class PoseSampler
    {
        static readonly (string Muscle, float Value)[][] Poses =
        {
            // Bent: arms down with elbows and wrists bent, hips and knees bent, spine bent forward.
            Both(("Arm Down-Up", -0.6f), ("Arm Front-Back", 0.3f), ("Forearm Stretch", -0.9f), ("Hand Down-Up", 0.5f),
                 ("Upper Leg Front-Back", 0.6f), ("Lower Leg Stretch", -0.9f), ("Foot Up-Down", 0.5f))
                .Concat(Fingers(-0.8f))
                .Append(("Spine Front-Back", 0.4f)).ToArray(),
            // Reach: arms raised forward, legs spread and stepped back.
            Both(("Arm Down-Up", 0.5f), ("Arm Front-Back", 0.8f), ("Forearm Stretch", -0.3f), ("Forearm Twist In-Out", 0.6f),
                 ("Upper Leg In-Out", 0.6f), ("Upper Leg Front-Back", -0.5f), ("Lower Leg Stretch", -0.4f))
                .Append(("Spine Twist Left-Right", 0.4f)).ToArray(),
        };

        static IEnumerable<(string, float)> Fingers(float value)
        {
            foreach (var finger in new[] { "Thumb", "Index", "Middle", "Ring", "Little" })
            {
                for (int joint = 1; joint <= 3; joint++)
                {
                    yield return ($"Left {finger} {joint} Stretched", value);
                    yield return ($"Right {finger} {joint} Stretched", value);
                }
            }
        }

        static IEnumerable<(string, float)> Both(params (string Muscle, float Value)[] muscles)
        {
            foreach (var (muscle, value) in muscles)
            {
                yield return ("Left " + muscle, value);
                yield return ("Right " + muscle, value);
            }
        }

        /// <summary>
        /// Posed vertex positions of each skinned renderer, in its mesh's units (one array per pose).
        /// Renderers that cannot be sampled are left out.
        /// </summary>
        public static Dictionary<Renderer, Vector3[][]> Sample(GameObject avatarRoot, IEnumerable<Renderer> renderers)
        {
            var result = new Dictionary<Renderer, Vector3[][]>();
            var targets = renderers.OfType<SkinnedMeshRenderer>().Where(r => r != null && r.sharedMesh != null).ToList();
            if (targets.Count == 0
                || !avatarRoot.TryGetComponent<Animator>(out var animator)
                || animator.avatar == null
                || !animator.avatar.isHuman)
            {
                return result;
            }

            var mirror = new Dictionary<Transform, Transform>();
            var mirrorRoot = Mirror(avatarRoot.transform, null, mirror);
            try
            {
                var restPose = mirror.Values.ToDictionary(t => t, t => (t.localPosition, t.localRotation, t.localScale));
                var rest = Bake(targets, mirror);
                var posed = new List<Dictionary<SkinnedMeshRenderer, Vector3[]>>();
                foreach (var pose in Poses)
                {
                    foreach (var (t, (position, rotation, scale)) in restPose)
                    {
                        t.localPosition = position;
                        t.localRotation = rotation;
                        t.localScale = scale;
                    }
                    ApplyPose(avatarRoot, animator.avatar, mirrorRoot, mirror, pose);
                    posed.Add(Bake(targets, mirror));
                }

                foreach (var renderer in targets)
                {
                    if (!rest.TryGetValue(renderer, out var restVertices) || posed.Any(p => !p.ContainsKey(renderer)))
                    {
                        continue;
                    }
                    // Baked vertices are in the renderer's unscaled local space; express them in mesh units.
                    var bakedSize = BoundsOf(restVertices).size.magnitude;
                    var meshSize = renderer.sharedMesh.bounds.size.magnitude;
                    if (bakedSize <= 0f || meshSize <= 0f)
                    {
                        continue;
                    }
                    var scale = meshSize / bakedSize;
                    var samples = posed.Select(p => p[renderer]).ToList();
                    if (HasActiveBlendShapes(renderer))
                    {
                        // The shape actually displayed: blend shapes kept on (body fitting such as "slim legs") reshape the mesh,
                        // and the simplifier otherwise only measures the unshaped mesh.
                        samples.Add(restVertices);
                    }
                    result[renderer] = samples.Select(p => p.Select(v => v * scale).ToArray()).ToArray();
                }
            }
            finally
            {
                Object.DestroyImmediate(mirrorRoot.gameObject);
            }
            return result;
        }

        /// <summary>
        /// Adds posed positions to constraints (creating them when needed).
        /// </summary>
        public static VertexConstraints? WithPoses(VertexConstraints? constraints, Vector3[][]? poses)
        {
            if (poses == null || poses.Length == 0)
            {
                return constraints;
            }
            constraints ??= new VertexConstraints();
            constraints.PosePositions = poses;
            return constraints;
        }

        static Transform Mirror(Transform source, Transform? parent, Dictionary<Transform, Transform> mirror)
        {
            var copy = new GameObject(source.name) { hideFlags = HideFlags.HideAndDontSave }.transform;
            if (parent != null)
            {
                copy.SetParent(parent, false);
                copy.localPosition = source.localPosition;
                copy.localRotation = source.localRotation;
                copy.localScale = source.localScale;
            }
            else
            {
                copy.SetPositionAndRotation(source.position, source.rotation);
                copy.localScale = source.lossyScale;
            }
            mirror[source] = copy;
            foreach (Transform child in source)
            {
                Mirror(child, copy, mirror);
            }
            return copy;
        }

        static void ApplyPose(GameObject avatarRoot, Avatar avatar, Transform mirrorRoot, Dictionary<Transform, Transform> mirror, (string Muscle, float Value)[] muscles)
        {
            var rest = mirror.Values.ToDictionary(t => t, t => (t.position, t.rotation));
            using (var handler = new HumanPoseHandler(avatar, mirrorRoot))
            {
                var pose = new HumanPose();
                handler.GetHumanPose(ref pose);
                foreach (var (muscle, value) in muscles)
                {
                    var index = Array.IndexOf(HumanTrait.MuscleName, muscle);
                    if (index >= 0)
                    {
                        pose.muscles[index] = value;
                    }
                }
                handler.SetHumanPose(ref pose);
            }
            FollowMergeArmatures(avatarRoot, mirror, rest);
        }

        /// <summary>
        /// Before the build merges them, outfit bones added with MA Merge Armature are separate; move each one with the
        /// avatar bone it will be merged into (same name without prefix/suffix), keeping its rest offset.
        /// </summary>
        static void FollowMergeArmatures(GameObject avatarRoot, Dictionary<Transform, Transform> mirror, Dictionary<Transform, (Vector3 position, Quaternion rotation)> rest)
        {
#if ENABLE_MODULAR_AVATAR
            foreach (var merge in avatarRoot.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>(true))
            {
                var target = merge.mergeTargetObject;
                if (target == null || !mirror.TryGetValue(merge.transform, out var outfit) || !mirror.TryGetValue(target.transform, out var mergeTarget))
                {
                    continue;
                }
                Follow(outfit, mergeTarget, merge.prefix ?? "", merge.suffix ?? "", rest);
            }
#endif
        }

        static void Follow(Transform outfit, Transform target, string prefix, string suffix, Dictionary<Transform, (Vector3 position, Quaternion rotation)> rest)
        {
            foreach (Transform child in outfit)
            {
                var name = child.name;
                if (prefix.Length > 0 && name.StartsWith(prefix)) name = name.Substring(prefix.Length);
                if (suffix.Length > 0 && name.EndsWith(suffix)) name = name.Substring(0, name.Length - suffix.Length);
                var match = target.Find(name);
                if (match == null)
                {
                    continue;
                }
                if (rest.TryGetValue(match, out var targetRest) && rest.TryGetValue(child, out var childRest))
                {
                    var deltaRotation = match.rotation * Quaternion.Inverse(targetRest.rotation);
                    child.SetPositionAndRotation(
                        match.position + deltaRotation * (childRest.position - targetRest.position),
                        deltaRotation * childRest.rotation);
                }
                Follow(child, match, prefix, suffix, rest);
            }
        }

        static Dictionary<SkinnedMeshRenderer, Vector3[]> Bake(List<SkinnedMeshRenderer> targets, Dictionary<Transform, Transform> mirror)
        {
            var result = new Dictionary<SkinnedMeshRenderer, Vector3[]>();
            foreach (var source in targets)
            {
                if (!mirror.TryGetValue(source.transform, out var rendererCopy))
                {
                    continue;
                }
                var bones = source.bones;
                var mappedBones = new Transform?[bones.Length];
                var valid = true;
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] == null)
                    {
                        continue;
                    }
                    if (!mirror.TryGetValue(bones[i], out var mapped))
                    {
                        valid = false;
                        break;
                    }
                    mappedBones[i] = mapped;
                }
                if (!valid)
                {
                    continue;
                }
                var go = new GameObject("PoseSamplerBake") { hideFlags = HideFlags.HideAndDontSave };
                var baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    go.transform.SetPositionAndRotation(rendererCopy.position, rendererCopy.rotation);
                    go.transform.localScale = rendererCopy.lossyScale;
                    var smr = go.AddComponent<SkinnedMeshRenderer>();
                    smr.sharedMesh = source.sharedMesh;
                    smr.bones = mappedBones!;
                    smr.rootBone = source.rootBone != null && mirror.TryGetValue(source.rootBone, out var root) ? root : null;
                    for (int i = 0; i < source.sharedMesh.blendShapeCount; i++)
                    {
                        smr.SetBlendShapeWeight(i, source.GetBlendShapeWeight(i));
                    }
                    smr.BakeMesh(baked);
                    result[source] = baked.vertices;
                }
                catch (Exception)
                {
                    // Meshes that cannot be baked are not sampled.
                }
                finally
                {
                    Object.DestroyImmediate(baked);
                    Object.DestroyImmediate(go);
                }
            }
            return result;
        }

        static bool HasActiveBlendShapes(SkinnedMeshRenderer renderer)
        {
            for (int i = 0; i < renderer.sharedMesh.blendShapeCount; i++)
            {
                if (renderer.GetBlendShapeWeight(i) != 0f)
                {
                    return true;
                }
            }
            return false;
        }

        static Bounds BoundsOf(Vector3[] points)
        {
            if (points.Length == 0)
            {
                return default;
            }
            var bounds = new Bounds(points[0], Vector3.zero);
            foreach (var point in points)
            {
                bounds.Encapsulate(point);
            }
            return bounds;
        }
    }
}
