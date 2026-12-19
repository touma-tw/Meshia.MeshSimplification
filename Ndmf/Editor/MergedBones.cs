// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Predicts which avatar bone each outfit bone is merged into at upload, by Modular Avatar's Merge Armature or VRCFury's
    /// Armature Link.
    /// </summary>
    /// <remarks>
    /// Both run before the meshes are simplified, so in the build a ring or glove is weighted to the avatar's own finger
    /// bones and protected like them. Before the merge it only knows the outfit's copies of those bones; without this the
    /// preview reduces meshes the build does not, and the predicted triangle count is too low.
    /// </remarks>
    [InitializeOnLoad]
    internal static class MergedBones
    {
        internal sealed class Map
        {
            public readonly Dictionary<Transform, Transform> Targets = new();
            /// <summary>The components the map was read from.</summary>
            public readonly List<Component> Sources = new();

            /// <summary>The bone <paramref name="bone"/> is merged into, or itself.</summary>
            public Transform Resolve(Transform bone)
            {
                // Outfits can be merged into other outfits; the limit only guards against circular settings.
                for (int i = 0; i < 16 && bone != null && Targets.TryGetValue(bone, out var target); i++)
                {
                    bone = target;
                }
                return bone!;
            }
        }

        /// <summary>Seconds after which a map is read again even when no change was reported.</summary>
        const double MapLifetime = 30;

        static readonly Dictionary<GameObject, (Map Map, double Time)> Maps = new();

        static MergedBones()
        {
            ObjectChangeEvents.changesPublished += OnChanges;
            EditorApplication.hierarchyChanged += Maps.Clear;
            Undo.undoRedoPerformed += Maps.Clear;
        }

        static void OnChanges(ref ObjectChangeEventStream stream)
        {
            for (int i = 0; i < stream.length && Maps.Count > 0; i++)
            {
                if (stream.GetEventType(i) == ObjectChangeKind.ChangeGameObjectOrComponentProperties)
                {
                    stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var change);
                    // Dragging a slider of this tool or a blend shape does not affect the armatures.
                    if (EditorUtility.InstanceIDToObject(change.instanceId) is AvatarMeshSimplifierTouma or Renderer) continue;
                }
                Maps.Clear();
            }
        }

        /// <summary>As <see cref="Find"/>, kept until something on an object changes: reading all components takes a while.</summary>
        public static Map FindCached(GameObject avatarRoot)
        {
            var now = EditorApplication.timeSinceStartup;
            if (!Maps.TryGetValue(avatarRoot, out var cached) || now - cached.Time > MapLifetime)
            {
                Maps[avatarRoot] = cached = (Find(avatarRoot), now);
            }
            return cached.Map;
        }

        public static Map Find(GameObject avatarRoot)
        {
            var map = new Map();
            foreach (var merge in avatarRoot.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>(true))
            {
                map.Sources.Add(merge);
                if (merge.mergeTargetObject is { } target && target != null)
                {
                    AddMergeArmature(map.Targets, merge.transform, target.transform, merge.prefix ?? "", merge.suffix ?? "");
                }
            }
            if (map.Targets.Count > 0)
            {
                foreach (var retained in FindRetainedBones(avatarRoot, map.Targets))
                {
                    map.Targets.Remove(retained);
                }
            }
            foreach (var behaviour in avatarRoot.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (behaviour != null && behaviour.GetType().FullName == "VF.Model.VRCFury" && AddArmatureLink(map.Targets, avatarRoot, behaviour))
                {
                    map.Sources.Add(behaviour);
                }
            }
            return map;
        }

        // Follows MergeArmatureHook.RecursiveMerge.
        static void AddMergeArmature(Dictionary<Transform, Transform> targets, Transform source, Transform target, string prefix, string suffix)
        {
            if (source == target || source.GetComponent<IConstraint>() != null)
            {
                return;
            }
            targets[source] = target;
            foreach (Transform child in source)
            {
                var name = child.name;
                if (child.TryGetComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>(out _)
                    || !name.StartsWith(prefix) || !name.EndsWith(suffix) || name.Length <= prefix.Length + suffix.Length)
                {
                    continue;
                }
                var match = target.Find(name.Substring(prefix.Length, name.Length - prefix.Length - suffix.Length));
                if (match != null)
                {
                    AddMergeArmature(targets, child, match, prefix, suffix);
                }
            }
        }

        /// <summary>
        /// Modular Avatar keeps a bone (and the weights on it) that a PhysBone, collider, contact or constraint refers to, or
        /// that is a root bone offset from the bone it would be merged into.
        /// </summary>
        static HashSet<Transform> FindRetainedBones(GameObject avatarRoot, Dictionary<Transform, Transform> targets)
        {
            var retained = new HashSet<Transform>();
            foreach (var component in avatarRoot.GetComponentsInChildren<Component>(true))
            {
                if (component == null)
                {
                    continue;
                }
                if (component is SkinnedMeshRenderer skinned)
                {
                    if (skinned.rootBone != null && targets.TryGetValue(skinned.rootBone, out var parent)
                        && ((parent.position - skinned.rootBone.position).sqrMagnitude > 0.000001f
                            || Vector3.Dot(parent.localScale.normalized, skinned.rootBone.localScale.normalized) < 0.9999f))
                    {
                        retained.Add(skinned.rootBone);
                    }
                    continue;
                }
                var type = component.GetType();
                var isDynamics = IsDynamics(type, out var hasRoot);
                if (!isDynamics && component is not IConstraint)
                {
                    continue;
                }
                using var serialized = new SerializedObject(component);
                if (hasRoot && serialized.FindProperty("rootTransform") is { } root && root.objectReferenceValue == null)
                {
                    retained.Add(component.transform);
                }
                var property = serialized.GetIterator();
                var enterChildren = true;
                while (property.Next(enterChildren))
                {
                    enterChildren = property.propertyType != SerializedPropertyType.String;
                    if (property.propertyType != SerializedPropertyType.ObjectReference || property.name == "m_GameObject")
                    {
                        continue;
                    }
                    switch (property.objectReferenceValue)
                    {
                        case Transform transform:
                            retained.Add(transform);
                            break;
                        case GameObject gameObject:
                            retained.Add(gameObject.transform);
                            break;
                    }
                }
            }
            return retained;
        }

        static readonly Dictionary<Type, (bool IsDynamics, bool HasRoot)> DynamicsTypes = new();

        static bool IsDynamics(Type type, out bool hasRoot)
        {
            if (!DynamicsTypes.TryGetValue(type, out var result))
            {
                for (var current = type; current != null; current = current.BaseType)
                {
                    switch (current.FullName)
                    {
                        case "VRC.Dynamics.VRCPhysBoneBase":
                        case "VRC.Dynamics.VRCPhysBoneColliderBase":
                        case "VRC.Dynamics.ContactBase":
                            result = (true, true);
                            break;
                        case "VRC.Dynamics.VRCConstraintBase":
                            result = (true, false);
                            break;
                    }
                }
                DynamicsTypes[type] = result;
            }
            hasRoot = result.HasRoot;
            return result.IsDynamics;
        }

        // Follows ArmatureLinkService.GetLinks. VRCFury's model is internal, so it is read through its serialized form.
        static bool AddArmatureLink(Dictionary<Transform, Transform> targets, GameObject avatarRoot, MonoBehaviour component)
        {
            using var serialized = new SerializedObject(component);
            if (serialized.FindProperty("content") is not { propertyType: SerializedPropertyType.ManagedReference } content
                || !(content.managedReferenceFullTypename ?? "").EndsWith(".ArmatureLink"))
            {
                return false;
            }
            if (content.FindPropertyRelative("propBone")?.objectReferenceValue is not GameObject source || source == null
                || content.FindPropertyRelative("linkTo") is not { isArray: true } linkTo)
            {
                return true;
            }
            Transform? target = null;
            for (int i = 0; i < linkTo.arraySize && target == null; i++)
            {
                target = ResolveReference(linkTo.GetArrayElementAtIndex(i), avatarRoot);
            }
            if (target == null)
            {
                return true;
            }
            var removed = content.FindPropertyRelative("removeBoneSuffix")?.stringValue;
            if (string.IsNullOrWhiteSpace(removed))
            {
                removed = source.name.Contains(target.name) && source.name != target.name ? source.name.Replace(target.name, "") : "";
            }
            Link(source.transform, target, content.FindPropertyRelative("recursive")?.boolValue ?? false);
            return true;

            void Link(Transform from, Transform to, bool recursive)
            {
                targets[from] = to;
                if (!recursive) return;
                foreach (Transform child in from)
                {
                    var name = string.IsNullOrEmpty(removed) ? child.name : child.name.Replace(removed, "");
                    if (name.Length > 0 && to.Find(name) is { } match && match != null)
                    {
                        Link(child, match, true);
                    }
                }
            }
        }

        static Transform? ResolveReference(SerializedProperty reference, GameObject avatarRoot)
        {
            Transform? target;
            if (reference.FindPropertyRelative("useBone")?.boolValue ?? false)
            {
                target = avatarRoot.TryGetComponent<Animator>(out var animator) && animator.isHuman
                    && reference.FindPropertyRelative("bone")?.intValue is >= 0 and < (int)HumanBodyBones.LastBone and var bone
                    ? animator.GetBoneTransform((HumanBodyBones)bone)
                    : null;
            }
            else if (reference.FindPropertyRelative("useObj")?.boolValue ?? false)
            {
                target = reference.FindPropertyRelative("obj")?.objectReferenceValue is GameObject obj && obj != null ? obj.transform : null;
            }
            else
            {
                target = avatarRoot.transform;
            }
            var offset = reference.FindPropertyRelative("offset")?.stringValue;
            return target == null || string.IsNullOrWhiteSpace(offset) ? target : target.Find(offset);
        }
    }
}
#endif
