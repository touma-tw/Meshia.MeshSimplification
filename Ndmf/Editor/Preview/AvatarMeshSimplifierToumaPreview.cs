#nullable enable
#if ENABLE_MODULAR_AVATAR

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using nadena.dev.ndmf.preview;
using UnityEngine;

namespace Touma.MeshSimplification.Ndmf.Editor.Preview
{
    internal class AvatarMeshSimplifierToumaPreview : MeshSimplifierPreviewBase<AvatarMeshSimplifierToumaPreview>
    {
        public override ImmutableList<RenderGroup> GetTargetGroups(ComputeContext context)
        {
            var groups = new List<RenderGroup>();
            foreach (var root in context.GetAvatarRoots())
            {
                if (context.ActiveInHierarchy(root) is false) continue;
                foreach (var component in context.GetComponentsInChildren<AvatarMeshSimplifierTouma>(root, true))
                {
                    var componentEnabled = context.Observe(component.gameObject, g => g.activeInHierarchy);
                    if (!componentEnabled) continue;

                    // Identified by renderer, not by position in the list: removing or reordering entries keeps the others.
                    foreach (var renderer in context.Observe(component, GetEnabledRenderers, (a, b) => a.SequenceEqual(b)))
                    {
                        groups.Add(RenderGroup.For(renderer).WithData(component, (a, b) => a == b));
                    }
                }
            }
            return groups.ToImmutableList();
        }

        static List<Renderer> GetEnabledRenderers(AvatarMeshSimplifierTouma component)
            => component.Entries.Where(entry => entry.Enabled && entry.IsValid(component)).Select(entry => entry.GetTargetRenderer(component)!).ToList();

        /// <param name="index">Where the entry was last time; updated when it moved.</param>
        static AvatarMeshSimplifierToumaRendererEntry? FindEntry(AvatarMeshSimplifierTouma component, Renderer renderer, ref int index)
        {
            var entries = component.Entries;
            if (index < 0 || index >= entries.Count || entries[index].GetTargetRenderer(component) != renderer)
            {
                index = entries.FindIndex(entry => entry.GetTargetRenderer(component) == renderer);
            }
            return index >= 0 ? entries[index] : null;
        }

        /// <summary>Whether two states of an entry simplify the same way (others, such as Fixed, only matter to the inspector).</summary>
        static bool IsSameSimplification(AvatarMeshSimplifierToumaRendererEntry? a, AvatarMeshSimplifierToumaRendererEntry? b)
            => a == null || b == null
                ? a is null && b is null
                : a.TargetTriangleCount == b.TargetTriangleCount && a.Options == b.Options && a.PreserveBorderEdgesBones == b.PreserveBorderEdgesBones;

        public override SimplificationInputs? QueryInputs(ComputeContext context, RenderGroup group, Renderer original)
        {
            var component = group.GetData<AvatarMeshSimplifierTouma>();
            if (original == null || component == null) return null;

            var index = -1;
            // A copy, so later edits of the entry are seen as a difference.
            var entry = context.Observe(component, c => FindEntry(c, original, ref index) is { } found ? found with { } : null, IsSameSimplification);
            if (entry == null) return null;

            var avatarRoot = context.GetAvatarRoot(original.gameObject);
            if (avatarRoot == null) return null;
            var avoidLayerClipping = context.Observe(component, c => c.AvoidLayerClipping);
            var mergedBones = MergedBones.FindCached(avatarRoot);
            foreach (var source in mergedBones.Sources)
            {
                context.Observe(source);
            }
            var constraints = ConstraintCache.Get(avatarRoot, original, avoidLayerClipping, () => GetEnabledRenderers(component).Where(r => r.gameObject.activeInHierarchy));
            if (entry.Options.PreserveHairStrands) constraints = ConstraintCache.GetHair(avatarRoot, original, constraints);
            if (entry.Options.PreservePatterns) constraints = GetPatterns(context, original, constraints);
            return new SimplificationInputs
            {
                Target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = entry.TargetTriangleCount },
                Options = entry.Options,
                PreserveBorderEdgesBoneIndices = ProtectedBones.Get(avatarRoot, component, entry, mergedBones.Resolve),
                Constraints = constraints,
            };
        }
    }
}

#endif
