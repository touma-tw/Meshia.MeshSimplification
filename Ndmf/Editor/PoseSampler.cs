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
            => Sample(avatarRoot, renderers, null);

        /// <param name="original">The rig before other build plugins changed it, when known.</param>
        internal static Dictionary<Renderer, Vector3[][]> Sample(GameObject avatarRoot, IEnumerable<Renderer> renderers, HumanoidRig? original)
        {
            var targets = renderers.ToList();
            if (!CanSample(avatarRoot, targets))
            {
                return new Dictionary<Renderer, Vector3[][]>();
            }
            using var skeleton = CreateSkeleton(avatarRoot, HumanoidRig.FindPosingAvatar(avatarRoot, targets, original));
            return skeleton.Sample(targets);
        }

        static PosedSkeleton CreateSkeleton(GameObject avatarRoot, Avatar? posingAvatar)
        {
            try
            {
                return new PosedSkeleton(avatarRoot, posingAvatar);
            }
            catch (Exception) when (posingAvatar != null && posingAvatar != avatarRoot.GetComponent<Animator>().avatar)
            {
                // The original rig no longer fits the hierarchy (bones renamed or moved).
                return new PosedSkeleton(avatarRoot);
            }
        }

        /// <summary>The <see cref="VertexConstraints.SwingingVertices"/> that belong to sampled poses.</summary>
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vector3[][], bool[]> SwingingVertices = new();

        internal static bool[]? GetSwingingVertices(Vector3[][]? poses)
            => poses != null && SwingingVertices.TryGetValue(poses, out var vertices) ? vertices : null;

        internal static bool CanSample(GameObject avatarRoot, IEnumerable<Renderer> renderers)
            => renderers.Any(r => r is SkinnedMeshRenderer skinned && skinned.sharedMesh != null)
                && avatarRoot.TryGetComponent<Animator>(out var animator)
                && animator.avatar != null
                && animator.avatar.isHuman;

        /// <summary>
        /// Hidden copies of an avatar's Transform hierarchy, one at rest and one in each of the sampled poses. Creating them is
        /// most of the cost of sampling, so the preview keeps them while <see cref="SkeletonSignature"/> stays the same.
        /// </summary>
        /// <remarks>
        /// A copy is posed once and then left alone: writing a pose back from stored values would round it differently.
        /// </remarks>
        internal sealed class PosedSkeleton : IDisposable
        {
            readonly List<Dictionary<Transform, Transform>> mirrors = new();
            readonly List<Transform> mirrorRoots = new();
            HashSet<Transform> swinging = new();

            /// <summary>False once something else destroyed the hidden objects.</summary>
            public bool IsAlive => mirrorRoots.All(root => root != null);

            /// <param name="posingAvatar">See <see cref="HumanoidRig.FindPosingAvatar"/>; the Animator's when null.</param>
            public PosedSkeleton(GameObject avatarRoot, Avatar? posingAvatar = null)
            {
                try
                {
                    var avatar = posingAvatar != null ? posingAvatar : avatarRoot.GetComponent<Animator>().avatar;
                    AddMirror(avatarRoot);
                    foreach (var pose in Poses)
                    {
                        var mirror = AddMirror(avatarRoot);
                        foreach (var t in mirror.Values)
                        {
                            // The setters normalize, so the pose starts from clean rotations.
                            t.localPosition = t.localPosition;
                            t.localRotation = t.localRotation;
                            t.localScale = t.localScale;
                        }
                        swinging = ApplyPose(avatarRoot, avatar, mirrorRoots[^1], mirror, pose, sideways: mirrors.Count > 2);
                    }
                }
                catch (Exception)
                {
                    Dispose();
                    throw;
                }
            }

            Dictionary<Transform, Transform> AddMirror(GameObject avatarRoot)
            {
                var mirror = new Dictionary<Transform, Transform>();
                mirrorRoots.Add(Mirror(avatarRoot.transform, null, mirror));
                AttachBoneProxies(avatarRoot, mirror);
                mirrors.Add(mirror);
                return mirror;
            }

            public Dictionary<Renderer, Vector3[][]> Sample(IEnumerable<Renderer> renderers)
            {
                var result = new Dictionary<Renderer, Vector3[][]>();
                var targets = renderers.OfType<SkinnedMeshRenderer>().Where(r => r != null && r.sharedMesh != null).ToList();
                var baked = mirrors.Select(mirror => Bake(targets, mirror)).ToList();
                var rest = baked[0];
                var posed = baked.Skip(1).ToList();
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
                    var poses = samples.Select(p => p.Select(v => v * scale).ToArray()).ToArray();
                    if (FindSwingingVertices(renderer) is { } vertices) SwingingVertices.Add(poses, vertices);
                    result[renderer] = poses;
                }
                return result;
            }

            bool[]? FindSwingingVertices(SkinnedMeshRenderer renderer)
            {
                var swings = renderer.bones.Select(bone => bone != null && swinging.Contains(bone)).ToArray();
                if (!swings.Contains(true)) return null;
                var vertices = renderer.sharedMesh.boneWeights.Select(w => w.boneIndex0 < swings.Length && swings[w.boneIndex0]).ToArray();
                return vertices.Contains(true) ? vertices : null;
            }

            public void Dispose()
            {
                foreach (var root in mirrorRoots)
                {
                    if (root != null) Object.DestroyImmediate(root.gameObject);
                }
                mirrorRoots.Clear();
                mirrors.Clear();
            }

            List<Transform>? remaining;

            /// <summary>
            /// Destroys part of the hidden objects and returns true when none are left. The editor takes about 0.1 ms to destroy
            /// any object, so a whole skeleton at once would be a visible hitch.
            /// </summary>
            public bool DisposeGradually(double milliseconds)
            {
                // Children come after their parents, so destroying from the end removes one object at a time.
                remaining ??= mirrors.SelectMany(mirror => mirror.Values).ToList();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (remaining.Count > 0 && clock.Elapsed.TotalMilliseconds < milliseconds)
                {
                    var last = remaining[^1];
                    remaining.RemoveAt(remaining.Count - 1);
                    if (last != null) Object.DestroyImmediate(last.gameObject);
                }
                return remaining.Count == 0;
            }
        }

        /// <summary>
        /// Identifies everything <see cref="Sample"/> reads from the avatar besides the sampled renderers themselves.
        /// </summary>
        internal static Hash128 SkeletonSignature(GameObject avatarRoot)
        {
            var signature = new Hash128();
            var animator = avatarRoot.GetComponent<Animator>();
            signature.Append(animator != null && animator.avatar != null ? animator.avatar.GetInstanceID() : 0);
            var root = avatarRoot.transform;
            foreach (var transform in avatarRoot.GetComponentsInChildren<Transform>(true))
            {
                signature.Append(transform.GetInstanceID());
                // Bones are matched by name.
                signature.Append(transform.name);
                var isRoot = transform == root;
                var position = isRoot ? transform.position : transform.localPosition;
                var rotation = isRoot ? transform.rotation : transform.localRotation;
                var scale = isRoot ? transform.lossyScale : transform.localScale;
                signature.Append(ref position);
                signature.Append(ref rotation);
                signature.Append(ref scale);
            }
#if ENABLE_MODULAR_AVATAR
            foreach (var merge in avatarRoot.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>(true))
            {
                var target = merge.mergeTargetObject;
                signature.Append(merge.transform.GetInstanceID());
                signature.Append(target != null ? target.transform.GetInstanceID() : 0);
                signature.Append(merge.prefix ?? "");
                signature.Append("|");
                signature.Append(merge.suffix ?? "");
            }
            foreach (var proxy in avatarRoot.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarBoneProxy>(true))
            {
                var target = proxy.target;
                signature.Append(proxy.transform.GetInstanceID());
                signature.Append(target != null ? target.GetInstanceID() : 0);
            }
#endif
            SwingingBones.AppendSignature(avatarRoot, ref signature);
            return signature;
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
            constraints.SwingingVertices = GetSwingingVertices(poses);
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

        /// <summary>
        /// Before the build moves them, objects with MA Bone Proxy (hair on the head) are elsewhere in the hierarchy; attach the copies to
        /// their bones like the build does, or a mesh that also follows the bone itself is torn apart in the poses.
        /// </summary>
        static void AttachBoneProxies(GameObject avatarRoot, Dictionary<Transform, Transform> mirror)
        {
#if ENABLE_MODULAR_AVATAR
            foreach (var proxy in avatarRoot.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarBoneProxy>(true))
            {
                var target = proxy.target;
                if (target != null && mirror.TryGetValue(proxy.transform, out var copy) && mirror.TryGetValue(target, out var bone) && !bone.IsChildOf(copy))
                {
                    copy.SetParent(bone, true);
                }
            }
#endif
        }

        static HashSet<Transform> ApplyPose(GameObject avatarRoot, Avatar avatar, Transform mirrorRoot, Dictionary<Transform, Transform> mirror, (string Muscle, float Value)[] muscles, bool sideways)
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
            var swinging = SwingingBones.Bend(avatarRoot, mirror, sideways);
            FollowMergeArmatures(avatarRoot, mirror, rest);
            return swinging;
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
