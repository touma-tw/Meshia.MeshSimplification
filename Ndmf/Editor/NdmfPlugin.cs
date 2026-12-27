#nullable enable
using Touma.MeshSimplification.Ndmf.Editor;
using Touma.MeshSimplification.Ndmf.Editor.Preview;
using nadena.dev.ndmf;
using nadena.dev.ndmf.preview;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Pool;


[assembly: ExportsPlugin(typeof(NdmfPlugin))]

namespace Touma.MeshSimplification.Ndmf.Editor
{
#if ENABLE_NDMF_PLATFORM
    [RunsOnAllPlatforms]
#endif
    class NdmfPlugin : Plugin<NdmfPlugin>
    {
        public override string DisplayName => "Mesh Simplifier";

        protected override void Configure()
        {
#if ENABLE_MODULAR_AVATAR

            InPhase(BuildPhase.Resolving)
                .Run("Resolve References", context =>
                {
                    context.GetState<HumanoidRig.Original>().Rig = HumanoidRig.Read(context.AvatarRootObject);
                    var meshiaCascadingMeshSimplifiers = context.AvatarRootObject.GetComponentsInChildren<AvatarMeshSimplifierTouma>(true);
                    foreach (var cascadingMeshSimplifier in meshiaCascadingMeshSimplifiers)
                    {
                        cascadingMeshSimplifier.ResolveReferences();
                    }
                });

#endif

            InPhase(BuildPhase.Optimizing)
                .BeforePlugin("com.anatawa12.avatar-optimizer")
                .Run("Simplify meshes", context =>
                {
                    var meshiaMeshSimplifiers = context.AvatarRootObject.GetComponentsInChildren<MeshSimplifier>(true);
#if ENABLE_MODULAR_AVATAR
                    
                    var meshiaCascadingMeshSimplifiers = context.AvatarRootObject.GetComponentsInChildren<AvatarMeshSimplifierTouma>(true);
#endif

                    using (ListPool<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? preserveBorderEdgesBoneIndices, Mesh Destination)>.Get(out var parameters))
                    using (ListPool<VertexConstraints?>.Get(out var vertexConstraints))
                    {
                        List<Renderer>? layers = null;
                        Dictionary<Renderer, Vector3[][]>? poseSamples = null;
#if ENABLE_MODULAR_AVATAR
                        var originalRig = context.GetState<HumanoidRig.Original>().Rig;
#endif
                        // Geometry Avatar Optimizer will remove later is removed first, so it does not use up the target.
                        var remainingMeshes = new List<Mesh>();
                        Mesh WithoutAaoRemovals(Renderer renderer, Mesh mesh)
                        {
                            if (AaoMeshRemoval.CreateRemainingMesh(renderer, mesh) is not { } remaining) return mesh;
                            remainingMeshes.Add(remaining);
                            return remaining;
                        }
                        foreach (var meshiaMeshSimplifier in meshiaMeshSimplifiers)
                        {
                            if(meshiaMeshSimplifier.enabled && meshiaMeshSimplifier.TryGetComponent<Renderer>(out var renderer))
                            {
                                var sourceMesh = WithoutAaoRemovals(renderer, RendererUtility.GetRequiredMesh(renderer));
                                Mesh simplifiedMesh = new();
                                parameters.Add((sourceMesh, meshiaMeshSimplifier.target, meshiaMeshSimplifier.options, null, simplifiedMesh));
                                if (meshiaMeshSimplifier.options.PreserveHairStrands) layers ??= LayerProximityWeights.CollectLayers(context.AvatarRootObject);
                                vertexConstraints.Add(PatternConstraints.Apply(meshiaMeshSimplifier.options, layers != null ? HairConstraints.Apply(meshiaMeshSimplifier.options, null, renderer, layers) : null, renderer));
                            }
                        }
#if ENABLE_MODULAR_AVATAR

                        foreach (var meshiaCascadingMeshSimplifier in meshiaCascadingMeshSimplifiers)
                        {
                            foreach (var entry in meshiaCascadingMeshSimplifier.Entries)
                            {
                                if (!entry.IsValid(meshiaCascadingMeshSimplifier) || !entry.Enabled) continue;
                                var mesh = WithoutAaoRemovals(entry.GetTargetRenderer(meshiaCascadingMeshSimplifier)!, RendererUtility.GetRequiredMesh(entry.GetTargetRenderer(meshiaCascadingMeshSimplifier)!));
                                var target = new MeshSimplificationTarget() { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = entry.TargetTriangleCount };
                                Mesh simplifiedMesh = new();

                                var preserveBorderEdgesBoneIndices = ProtectedBones.Get(context.AvatarRootObject, meshiaCascadingMeshSimplifier, entry, null, originalRig);

                                parameters.Add((mesh, target, entry.Options, preserveBorderEdgesBoneIndices, simplifiedMesh));
                                VertexConstraints? constraints = null;
                                if (meshiaCascadingMeshSimplifier.AvoidLayerClipping)
                                {
                                    layers ??= LayerProximityWeights.CollectLayers(context.AvatarRootObject);
                                    constraints = LayerProximityWeights.ComputeConstraints(entry.GetTargetRenderer(meshiaCascadingMeshSimplifier)!, layers);
                                }
                                poseSamples ??= PoseSampler.Sample(context.AvatarRootObject, meshiaCascadingMeshSimplifiers
                                    .SelectMany(c => c.Entries.Where(e => e.IsValid(c) && e.Enabled).Select(e => e.GetTargetRenderer(c)!)), originalRig);
                                poseSamples.TryGetValue(entry.GetTargetRenderer(meshiaCascadingMeshSimplifier)!, out var poses);
                                constraints = PoseSampler.WithPoses(constraints, poses);
                                if (entry.Options.PreserveHairStrands)
                                {
                                    layers ??= LayerProximityWeights.CollectLayers(context.AvatarRootObject);
                                    constraints = HairConstraints.Apply(entry.Options, constraints, entry.GetTargetRenderer(meshiaCascadingMeshSimplifier)!, layers);
                                }
                                constraints = PatternConstraints.Apply(entry.Options, constraints, entry.GetTargetRenderer(meshiaCascadingMeshSimplifier)!);
                                vertexConstraints.Add(constraints);
                            }
                        }

#endif

                        global::Touma.MeshSimplification.Editor.EditorMeshSimplifier.SimplifyBatch(parameters, vertexConstraints);
                        foreach (var remaining in remainingMeshes)
                        {
                            UnityEngine.Object.DestroyImmediate(remaining);
                        }
                        {
                            var i = 0;

                            foreach (var meshiaMeshSimplifier in meshiaMeshSimplifiers)
                            {
                                if(meshiaMeshSimplifier.enabled && meshiaMeshSimplifier.TryGetComponent<Renderer>(out var renderer))
                                {
                                    var (mesh, target, options, _, simplifiedMesh) = parameters[i++];
                                    if (context.AssetContainer != null)
                                    {
                                        AssetDatabase.AddObjectToAsset(simplifiedMesh, context.AssetContainer);
                                    }
                                    RendererUtility.SetMesh(renderer, simplifiedMesh);
                                }
                            }
                            foreach (var meshiaMeshSimplifier in meshiaMeshSimplifiers)
                            {
                                UnityEngine.Object.DestroyImmediate(meshiaMeshSimplifier);
                            }

#if ENABLE_MODULAR_AVATAR

                            foreach (var meshiaCascadingMeshSimplifier in meshiaCascadingMeshSimplifiers)
                            {
                                foreach (var cascadingTarget in meshiaCascadingMeshSimplifier.Entries)
                                {
                                    if (!cascadingTarget.IsValid(meshiaCascadingMeshSimplifier) || !cascadingTarget.Enabled) continue;
                                    var renderer = cascadingTarget.GetTargetRenderer(meshiaCascadingMeshSimplifier)!;
                                    var (mesh, target, options, _, simplifiedMesh) = parameters[i++];
                                    if (context.AssetContainer != null)
                                    {
                                        AssetDatabase.AddObjectToAsset(simplifiedMesh, context.AssetContainer);
                                    }
                                    RendererUtility.SetMesh(renderer, simplifiedMesh);

                                }
                            }

                            foreach (var meshiaCascadingMeshSimplifier in meshiaCascadingMeshSimplifiers)
                            {
                                UnityEngine.Object.DestroyImmediate(meshiaCascadingMeshSimplifier);
                            }
#endif

                        }
                    }
                }).PreviewingWith(new IRenderFilter[]
                {
                    new MeshSimplifierPreview(),
#if ENABLE_MODULAR_AVATAR
                    new AvatarMeshSimplifierToumaPreview(),
#endif
                })
            ;
        }
    }
}
