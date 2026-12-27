#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using nadena.dev.ndmf.preview;

namespace Touma.MeshSimplification.Ndmf.Editor.Preview
{
    internal abstract class MeshSimplifierPreviewBase<TDerived> : IRenderFilter, ISimplificationInputSource
        where TDerived : MeshSimplifierPreviewBase<TDerived>
    {
        public static readonly Dictionary<Renderer, (int proxy, int simplified)> TriangleCountCache = new();

        public static TogglablePreviewNode PreviewControlNode { get; } = TogglablePreviewNode.Create(
                () => typeof(TDerived).Name,
                qualifiedName: typeof(TDerived).FullName
            );

        static TogglablePreviewNode[] PreviewControlNodes { get; } = { PreviewControlNode };

        public IEnumerable<TogglablePreviewNode> GetPreviewControlNodes() => PreviewControlNodes;

        public bool IsEnabled(ComputeContext context)
        {
            return context.Observe(PreviewControlNode.IsEnabled);
        }

        public static bool IsEnabled() => PreviewControlNode.IsEnabled.Value;

        public abstract ImmutableList<RenderGroup> GetTargetGroups(ComputeContext context);

        async Task<IRenderFilterNode> IRenderFilter.Instantiate(RenderGroup group, IEnumerable<(Renderer, Renderer)> proxyPairs, ComputeContext context)
        {
            var (original, proxy) = proxyPairs.First();
            var proxyMesh = RendererUtility.GetRequiredMesh(proxy);

            var inputs = QueryInputs(context, group, original);
            if (inputs == null)
            {
                // The settings of this renderer were removed after the groups were collected; a new pipeline follows.
                return new NdmfMeshSimplifierPreviewNode(this, group, proxyMesh, null, default, null);
            }

            // As in the build: geometry Avatar Optimizer removes later does not use up the target, and the counts
            // shown in the inspector match the built avatar.
            var remainingMesh = AaoMeshRemoval.CreateRemainingMeshWithSignature(original, proxyMesh, out var removalSignature);
            var inputMesh = remainingMesh != null ? remainingMesh : proxyMesh;
            var inputTriangleCount = inputMesh.GetTriangleCount();
            Mesh simplifiedMesh = new();
            try
            {
                await global::Touma.MeshSimplification.Editor.EditorMeshSimplifier.SimplifyAsync(inputMesh, inputs.Target, inputs.Options, inputs.PreserveBorderEdgesBoneIndices, inputs.Constraints, simplifiedMesh);
            }
            catch (Exception)
            {
                UnityEngine.Object.DestroyImmediate(simplifiedMesh);
                throw;
            }
            finally
            {
                if (remainingMesh != null) UnityEngine.Object.DestroyImmediate(remainingMesh);
            }

            TriangleCountCache[original] = (inputTriangleCount, simplifiedMesh.GetTriangleCount());

            return new NdmfMeshSimplifierPreviewNode(this, group, proxyMesh, inputs, removalSignature, simplifiedMesh);
        }

        /// <summary>
        /// Reads the settings of a previewed renderer, observing them on <paramref name="context"/>; null when it has none anymore.
        /// </summary>
        public abstract SimplificationInputs? QueryInputs(ComputeContext context, RenderGroup group, Renderer original);

        /// <summary>The pattern constraints, following edits of the materials they are read from.</summary>
        protected static VertexConstraints? GetPatterns(ComputeContext context, Renderer original, VertexConstraints? constraints)
        {
            foreach (var material in context.Observe(original, r => r.sharedMaterials, (a, b) => a.SequenceEqual(b)))
            {
                if (material != null) context.Observe(material);
            }
            return ConstraintCache.GetPatterns(original, constraints);
        }
    }

    internal interface ISimplificationInputSource
    {
        SimplificationInputs? QueryInputs(ComputeContext context, RenderGroup group, Renderer original);
    }

    internal class NdmfMeshSimplifierPreviewNode : IRenderFilterNode
    {
        public RenderAspects WhatChanged { get; private set; } = RenderAspects.Mesh;
        private readonly ISimplificationInputSource _source;
        private readonly RenderGroup _group;
        private readonly Mesh _inputMesh;
        private readonly SimplificationInputs? _inputs;
        private readonly Hash128 _removalSignature;
        private readonly Mesh? _simplifiedMesh;

        public NdmfMeshSimplifierPreviewNode(ISimplificationInputSource source, RenderGroup group, Mesh inputMesh, SimplificationInputs? inputs, Hash128 removalSignature, Mesh? simplifiedMesh)
        {
            _source = source;
            _group = group;
            _inputMesh = inputMesh;
            _inputs = inputs;
            _removalSignature = removalSignature;
            _simplifiedMesh = simplifiedMesh;
        }

        /// <summary>
        /// Keeps this node when the change does not affect the simplified mesh (materials, unrelated settings); otherwise
        /// returns null, and NDMF creates a new one.
        /// </summary>
        public Task<IRenderFilterNode> Refresh(IEnumerable<(Renderer, Renderer)> proxyPairs, ComputeContext context, RenderAspects updatedAspects)
            => Task.FromResult<IRenderFilterNode>(CanReuse(proxyPairs, context, updatedAspects) ? this : null!);

        private bool CanReuse(IEnumerable<(Renderer, Renderer)> proxyPairs, ComputeContext context, RenderAspects updatedAspects)
        {
            var (original, proxy) = proxyPairs.First();
            if (_inputs == null || _simplifiedMesh == null || (updatedAspects & RenderAspects.Mesh) != 0
                || _inputMesh == null || RendererUtility.GetMesh(proxy) != _inputMesh)
            {
                return false;
            }
            // Observed on the new context, which replaces the one this node was created with.
            if (_source.QueryInputs(context, _group, original) is not { } inputs || !inputs.IsSameAs(_inputs)
                || AaoMeshRemoval.GetSignature(original, _inputMesh) != _removalSignature)
            {
                return false;
            }
            WhatChanged = 0;
            return true;
        }

        public void OnFrame(Renderer original, Renderer proxy)
        {
            if (_simplifiedMesh != null) RendererUtility.SetMesh(proxy, _simplifiedMesh);
        }

        void IDisposable.Dispose()
        {
            if (_simplifiedMesh != null) UnityEngine.Object.DestroyImmediate(_simplifiedMesh);
        }
    }
}
