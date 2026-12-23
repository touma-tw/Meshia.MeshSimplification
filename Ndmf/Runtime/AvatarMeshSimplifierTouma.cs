#nullable enable

#if ENABLE_MODULAR_AVATAR

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using nadena.dev.modular_avatar.core;
using UnityEngine.Pool;
using System.Diagnostics.CodeAnalysis;
using System.Collections;
using Unity.Mathematics;

namespace Touma.MeshSimplification.Ndmf
{
    [AddComponentMenu("Mesh Simplification/Avatar Mesh Simplification - Touma Fork")]
    public class AvatarMeshSimplifierTouma : MonoBehaviour, ISerializationCallbackReceiver
#if ENABLE_VRCHAT_BASE
    , VRC.SDKBase.IEditorOnly
#endif
    {
        public List<AvatarMeshSimplifierToumaRendererEntry> Entries = new();
        public int TargetTriangleCount = 70000;
        public bool AutoAdjustEnabled = false;
        /// <summary>
        /// Keeps more detail where a mesh lies within a few millimeters of another layer of the avatar
        /// (skin under a tight top...), so simplification does not make one layer poke through the other.
        /// </summary>
        [Tooltip("Keeps more detail where a mesh lies within a few millimeters of another layer, so simplification does not make skin or inner clothes poke through.")]
        public bool AvoidLayerClipping = true;

        /// <summary>See <see cref="SavedSettings.CurrentVersion"/>; 0 when saved by an older version.</summary>
        [SerializeField, HideInInspector] int settingsVersion;
        /// <summary>Options that were turned off because an older version had saved them, shown until the user confirms.</summary>
        [SerializeField, HideInInspector] internal string settingsResetNotice = "";

        void ISerializationCallbackReceiver.OnBeforeSerialize() => settingsVersion = SavedSettings.CurrentVersion;

        void ISerializationCallbackReceiver.OnAfterDeserialize()
        {
            if (settingsVersion >= SavedSettings.CurrentVersion) return;
            var version = settingsVersion;
            settingsVersion = SavedSettings.CurrentVersion;
            var lines = new List<string>();
            foreach (var entry in Entries)
            {
                var lost = SavedSettings.Update(ref entry.Options, version);
                if (lost.Length > 0) lines.Add($"{entry.RendererObjectReference?.referencePath?.Split('/')[^1]}: {lost}");
            }
            if (lines.Count > 0) settingsResetNotice = string.Join("\n", lines);
        }
        
        /// <param name="isUploaded">
        /// Decides whether a renderer ends up in the uploaded avatar (VRChat counts inactive renderers that a toggle can show,
        /// while never shown or deleted ones are removed at upload). Null keeps the renderers of active GameObjects.
        /// </param>
        public void RefreshEntries(Func<Renderer, bool>? isUploaded = null)
        {
            using (ListPool<Renderer>.Get(out var ownedRenderers))
            {
                GetOwnedRenderers(ownedRenderers, isUploaded);
                var currentEntries = Entries.Select(t => t.GetTargetRenderer(this));
                var addedEntries = ownedRenderers.Except(currentEntries).Where(AvatarMeshSimplifierToumaRendererEntry.IsValidTarget).Select(renderer => new AvatarMeshSimplifierToumaRendererEntry(renderer!)).ToArray();

                Entries.AddRange(addedEntries);
            }

            
        }

        private void GetOwnedRenderers(List<Renderer> ownedRenderers, Func<Renderer, bool>? isUploaded)
        {
            var myScopeOrigin = transform.parent;

            if(myScopeOrigin == null)
            {
                throw new InvalidOperationException($"{nameof(AvatarMeshSimplifierTouma)} should not be attached to root GameObject.");
            }
            using (ListPool<AvatarMeshSimplifierTouma>.Get(out var childSimplifiers))
            using (HashSetPool<Transform>.Get(out var otherScopeOrigins))
            {
                myScopeOrigin.gameObject.GetComponentsInChildren(childSimplifiers);
                foreach (var childSimplifier in childSimplifiers)
                {
                    if (childSimplifier != this)
                    {
                        var otherScopeOrigin = childSimplifier.transform.parent;
                        if(otherScopeOrigin == myScopeOrigin)
                        {
                            throw new InvalidOperationException($"Multiple {nameof(AvatarMeshSimplifierTouma)} is attached to direct children of GameObject. This is not allowed.");
                        }
                        otherScopeOrigins.Add(otherScopeOrigin);

                    }
                }

                using (ListPool<Renderer>.Get(out var childRenderers))
                {
                    myScopeOrigin.gameObject.GetComponentsInChildren(true, childRenderers);
                    for (int i = 0; i < childRenderers.Count;)
                    {
                        Renderer? childRenderer = childRenderers[i];

                        if (childRenderer is MeshRenderer or SkinnedMeshRenderer
                            && (isUploaded?.Invoke(childRenderer) ?? childRenderer.gameObject.activeInHierarchy))
                        {
                            i++;
                        }
                        else
                        {
                            childRenderers[i] = childRenderers[^1];
                            childRenderers.RemoveAt(childRenderers.Count - 1);
                        }
                    }
                    if (otherScopeOrigins.Count != 0)
                    {
                        for (int i = 0; i < childRenderers.Count;)
                        {
                            Renderer? childRenderer = childRenderers[i];
                            if (IsOwnedByThis(childRenderer))
                            {
                                i++;
                            }
                            else
                            {
                                childRenderers[i] = childRenderers[^1];
                                childRenderers.RemoveAt(childRenderers.Count - 1);
                            }
                            bool IsOwnedByThis(Renderer childRenderer)
                            {
                                var currentTransform = childRenderer.transform;
                                while (currentTransform != myScopeOrigin)
                                {
                                    if (otherScopeOrigins.Contains(currentTransform))
                                    {
                                        return false;
                                    }
                                    else
                                    {
                                        currentTransform = currentTransform.parent;
                                    }

                                }
                                return true;
                            }
                        }
                    }
                    ownedRenderers.AddRange(childRenderers);
                }
            }

            
        }

        public void ResolveReferences()
        {
            foreach (var target in Entries)
            {
                target.ResolveReference(this);
            }
        }
        public static BitArray? GetPreserveBorderEdgesBoneIndices(GameObject avatarRoot, AvatarMeshSimplifierTouma avatarMeshSimplifier, AvatarMeshSimplifierToumaRendererEntry entry)
            => GetPreserveBorderEdgesBoneIndices(avatarRoot, avatarMeshSimplifier, entry, null, null);

        /// <param name="mergedInto">
        /// Returns the avatar bone an outfit bone will be merged into at upload (or the bone itself). Null when the armatures
        /// are already merged, as in the build.
        /// </param>
        /// <param name="originalBone">
        /// Returns a humanoid bone as it was before other build plugins changed the avatar's rig; counts in addition to the
        /// Animator's. May be null.
        /// </param>
        internal static BitArray? GetPreserveBorderEdgesBoneIndices(GameObject avatarRoot, AvatarMeshSimplifierTouma avatarMeshSimplifier, AvatarMeshSimplifierToumaRendererEntry entry, Func<Transform, Transform>? mergedInto, Func<HumanBodyBones, Transform?>? originalBone)
        {
            if (avatarRoot.TryGetComponent(out Animator avatarAnimator) && entry.GetTargetRenderer(avatarMeshSimplifier) is SkinnedMeshRenderer skinnedMeshRenderer)
            {
                var bones = skinnedMeshRenderer.bones;
                if (mergedInto != null)
                {
                    for (int i = 0; i < bones.Length; i++)
                    {
                        if (bones[i] != null) bones[i] = mergedInto(bones[i]);
                    }
                }
                var preserveBorderEdgeBoneIndices = new BitArray(bones.Length);

                for (ulong boneMask = entry.PreserveBorderEdgesBones; boneMask != 0ul; boneMask &= boneMask - 1)
                {
                    var bone = (HumanBodyBones)math.tzcnt(boneMask);
                    Preserve(avatarAnimator.GetBoneTransform(bone));
                    Preserve(originalBone?.Invoke(bone));
                }
                return preserveBorderEdgeBoneIndices;

                void Preserve(Transform? boneTransform)
                {
                    var boneIndex = boneTransform != null ? Array.IndexOf(bones, boneTransform) : -1;
                    if (boneIndex != -1) preserveBorderEdgeBoneIndices.Set(boneIndex, true);
                }
            }
            else
            {
                return null;
            }


        }
    }

    [Serializable]
    public record AvatarMeshSimplifierToumaRendererEntry
    {
        public AvatarObjectReference RendererObjectReference;
        public int TargetTriangleCount;
        public MeshSimplifierOptions Options = MeshSimplifierOptions.Default;
        public ulong PreserveBorderEdgesBones =
            (1ul << (int)HumanBodyBones.LeftHand) |
            (1ul << (int)HumanBodyBones.RightHand) |
            (1ul << (int)HumanBodyBones.LeftThumbProximal) |
            (1ul << (int)HumanBodyBones.LeftThumbIntermediate) |
            (1ul << (int)HumanBodyBones.LeftThumbDistal) |
            (1ul << (int)HumanBodyBones.LeftIndexProximal) |
            (1ul << (int)HumanBodyBones.LeftIndexIntermediate) |
            (1ul << (int)HumanBodyBones.LeftIndexDistal) |
            (1ul << (int)HumanBodyBones.LeftMiddleProximal) |
            (1ul << (int)HumanBodyBones.LeftMiddleIntermediate) |
            (1ul << (int)HumanBodyBones.LeftMiddleDistal) |
            (1ul << (int)HumanBodyBones.LeftRingProximal) |
            (1ul << (int)HumanBodyBones.LeftRingIntermediate) |
            (1ul << (int)HumanBodyBones.LeftRingDistal) |
            (1ul << (int)HumanBodyBones.LeftLittleProximal) |
            (1ul << (int)HumanBodyBones.LeftLittleIntermediate) |
            (1ul << (int)HumanBodyBones.LeftLittleDistal) |
            (1ul << (int)HumanBodyBones.RightThumbProximal) |
            (1ul << (int)HumanBodyBones.RightThumbIntermediate) |
            (1ul << (int)HumanBodyBones.RightThumbDistal) |
            (1ul << (int)HumanBodyBones.RightIndexProximal) |
            (1ul << (int)HumanBodyBones.RightIndexIntermediate) |
            (1ul << (int)HumanBodyBones.RightIndexDistal) |
            (1ul << (int)HumanBodyBones.RightMiddleProximal) |
            (1ul << (int)HumanBodyBones.RightMiddleIntermediate) |
            (1ul << (int)HumanBodyBones.RightMiddleDistal) |
            (1ul << (int)HumanBodyBones.RightRingProximal) |
            (1ul << (int)HumanBodyBones.RightRingIntermediate) |
            (1ul << (int)HumanBodyBones.RightRingDistal) |
            (1ul << (int)HumanBodyBones.RightLittleProximal) |
            (1ul << (int)HumanBodyBones.RightLittleIntermediate) |
            (1ul << (int)HumanBodyBones.RightLittleDistal);
        public bool Enabled = true;
        public bool Fixed = false;

        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        [Obsolete("For serialization only", true)]
#pragma warning disable CS8618
        private AvatarMeshSimplifierToumaRendererEntry()
#pragma warning restore CS8618
        {
        }
        public AvatarMeshSimplifierToumaRendererEntry(Renderer renderer)
        {
            RendererObjectReference = new AvatarObjectReference();
            RendererObjectReference.Set(renderer.gameObject);
            TargetTriangleCount = RendererUtility.GetMesh(renderer)?.GetTriangleCount() ?? 0;
        }

        internal static bool IsValidTarget([NotNullWhen(true)] Renderer? renderer)
        {
            if (renderer == null) return false;
            if (IsEditorOnlyInHierarchy(renderer.gameObject)) return false;
            if (renderer is not SkinnedMeshRenderer and not MeshRenderer) return false;
            var mesh = RendererUtility.GetMesh(renderer);
            if (mesh == null || mesh.GetTriangleCount() == 0) return false;
            return true;
        }

        internal Renderer? GetTargetRenderer(Component container)
        {
            var obj = RendererObjectReference.Get(container);
            if (obj == null) return null;
            return obj.TryGetComponent<Renderer>(out var renderer) && renderer is (MeshRenderer or SkinnedMeshRenderer) ? renderer : null;
        }

        internal bool IsValid(AvatarMeshSimplifierTouma container) => IsValidTarget(GetTargetRenderer(container));

        internal static bool IsEditorOnlyInHierarchy(GameObject gameObject)
        {
            if (gameObject == null) return false;
            Transform current = gameObject.transform;
            while (current != null)
            {
                if (current.CompareTag("EditorOnly"))
                {
                    return true;
                }
                current = current.parent;
            }
            return false;
        }

        internal void ResolveReference(Component container)
        {
            RendererObjectReference.Get(container);
        }
    }

}

#endif