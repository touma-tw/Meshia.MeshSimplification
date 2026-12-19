// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Avatar Optimizer removes geometry after this tool runs (Remove Mesh In Box / By BlendShape / By Mask).
    /// Simplifying first wastes the triangle budget on geometry that is removed later, and the final count ends up
    /// below the target (the editor estimate no longer matches the build). Removing those triangles before simplifying,
    /// as AAO predicts them through its public <c>MeshRemovalProvider</c> API, fixes both.
    /// </summary>
    internal static class AaoMeshRemoval
    {
        /// <summary>
        /// Returns a copy of <paramref name="mesh"/> without the triangles AAO will remove from <paramref name="renderer"/>,
        /// or null when AAO is not installed, removes nothing, or <paramref name="mesh"/> does not match the renderer's mesh layout.
        /// All vertices are kept (unreferenced ones are dropped by the simplifier), so per vertex data stays aligned.
        /// </summary>
        /// <summary>
        /// Triangle count of <paramref name="renderer"/>'s own mesh once AAO has removed what it will remove: the most a
        /// target can usefully ask for. Deterministic (no preview involved), so the inspector shows the same value every time.
        /// </summary>
        public static int CountRemainingTriangles(Renderer renderer, Mesh mesh)
        {
            var total = mesh.GetTriangleCount();
#if ENABLE_AAO_MESH_REMOVAL
            if (renderer is not SkinnedMeshRenderer skinned || skinned.sharedMesh != mesh || !mesh.isReadable) return total;
            using var provider = Anatawa12.AvatarOptimizer.API.MeshRemovalProvider.GetForRenderer(skinned);
            if (provider == null) return total;
            var remaining = 0;
            Span<int> triangle = stackalloc int[3];
            for (var subMesh = 0; subMesh < mesh.subMeshCount; subMesh++)
            {
                if (mesh.GetTopology(subMesh) != MeshTopology.Triangles) return total;
                var indices = mesh.GetIndices(subMesh);
                for (var i = 0; i + 2 < indices.Length; i += 3)
                {
                    triangle[0] = indices[i];
                    triangle[1] = indices[i + 1];
                    triangle[2] = indices[i + 2];
                    if (!provider.WillRemovePrimitive(MeshTopology.Triangles, subMesh, triangle)) remaining++;
                }
            }
            return remaining;
#else
            return total;
#endif
        }

        public static Mesh? CreateRemainingMesh(Renderer renderer, Mesh mesh) => CreateRemainingMeshWithSignature(renderer, mesh, out _);

        /// <param name="signature">Identifies which triangles are kept (default when nothing is removed).</param>
        public static Mesh? CreateRemainingMeshWithSignature(Renderer renderer, Mesh mesh, out Hash128 signature)
        {
            if (FindRemainingIndices(renderer, mesh, out signature) is not { } kept) return null;
            var remaining = UnityEngine.Object.Instantiate(mesh);
            remaining.name = mesh.name;
            for (var subMesh = 0; subMesh < kept.Length; subMesh++)
            {
                // GetIndices returned absolute vertex indices (base vertex applied), so no base vertex here.
                remaining.SetIndices(kept[subMesh], MeshTopology.Triangles, subMesh, false, 0);
            }
            return remaining;
        }

        /// <summary>The signature <see cref="CreateRemainingMeshWithSignature"/> would return now.</summary>
        public static Hash128 GetSignature(Renderer renderer, Mesh mesh)
        {
            FindRemainingIndices(renderer, mesh, out var signature);
            return signature;
        }

        static List<int>[]? FindRemainingIndices(Renderer renderer, Mesh mesh, out Hash128 signature)
        {
            signature = default;
#if ENABLE_AAO_MESH_REMOVAL
            if (renderer is not SkinnedMeshRenderer skinned || skinned.sharedMesh == null || !mesh.isReadable) return null;
            if (skinned.sharedMesh.vertexCount != mesh.vertexCount || skinned.sharedMesh.subMeshCount != mesh.subMeshCount) return null;
            using var provider = Anatawa12.AvatarOptimizer.API.MeshRemovalProvider.GetForRenderer(skinned);
            if (provider == null) return null;

            var kept = new List<int>[mesh.subMeshCount];
            var removed = 0;
            Span<int> triangle = stackalloc int[3];
            for (var subMesh = 0; subMesh < mesh.subMeshCount; subMesh++)
            {
                if (mesh.GetTopology(subMesh) != MeshTopology.Triangles) return null;
                var indices = mesh.GetIndices(subMesh);
                var list = new List<int>(indices.Length);
                for (var i = 0; i + 2 < indices.Length; i += 3)
                {
                    triangle[0] = indices[i];
                    triangle[1] = indices[i + 1];
                    triangle[2] = indices[i + 2];
                    if (provider.WillRemovePrimitive(MeshTopology.Triangles, subMesh, triangle))
                    {
                        removed++;
                        continue;
                    }
                    list.Add(indices[i]);
                    list.Add(indices[i + 1]);
                    list.Add(indices[i + 2]);
                }
                kept[subMesh] = list;
            }
            if (removed == 0) return null;
            foreach (var list in kept)
            {
                signature.Append(list.Count);
                signature.Append(list);
            }
            return kept;
#else
            return null;
#endif
        }
    }
}
