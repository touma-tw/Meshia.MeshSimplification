#nullable enable

using System.Collections.Immutable;
using System.Linq;
using nadena.dev.ndmf.preview;
using UnityEngine;

namespace Touma.MeshSimplification.Ndmf.Editor.Preview
{
    internal class MeshSimplifierPreview : MeshSimplifierPreviewBase<MeshSimplifierPreview>
    {
        public override ImmutableList<RenderGroup> GetTargetGroups(ComputeContext context)
        {
            return context.GetComponentsByType<MeshSimplifier>()
            .Where(meshiaMeshSimplifier => context.ActiveAndEnabled(meshiaMeshSimplifier))
            .Select(meshiaMeshSimplifier => context.GetComponent<Renderer>(meshiaMeshSimplifier.gameObject))
            .Where(renderer => renderer is MeshRenderer or SkinnedMeshRenderer)
            .Select(renderer => RenderGroup.For(renderer))
            .ToImmutableList();
        }

        public override SimplificationInputs? QueryInputs(ComputeContext context, RenderGroup group, Renderer original)
        {
            if (original == null || !original.TryGetComponent<MeshSimplifier>(out var ndmfMeshSimplifier)) return null;
            var options = context.Observe(ndmfMeshSimplifier, ndmfMeshSimplifier => ndmfMeshSimplifier.options, (x, y) => x == y);
            var avatarRoot = options.PreserveHairStrands ? context.GetAvatarRoot(original.gameObject) : null;
            var constraints = avatarRoot != null ? ConstraintCache.GetHair(avatarRoot, original, null) : null;
            if (options.PreservePatterns) constraints = GetPatterns(context, original, constraints);
            return new SimplificationInputs
            {
                Target = context.Observe(ndmfMeshSimplifier, ndmfMeshSimplifier => ndmfMeshSimplifier.target, (x, y) => x == y),
                Options = options,
                Constraints = constraints,
            };
        }
    }
}
