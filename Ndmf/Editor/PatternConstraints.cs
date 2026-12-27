// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Constraints of meshes with <see cref="MeshSimplifierOptions.PreservePatterns"/>: reads the main textures of a renderer and lets
    /// <see cref="PatternBorders"/> find where their colours change.
    /// </summary>
    public static class PatternConstraints
    {
        /// <summary>Textures are read at this size: fine enough for thin printed lines, and noise in the fabric is averaged away.</summary>
        const int Resolution = 1024;

        static readonly int MainTex = Shader.PropertyToID("_MainTex");
        static readonly int BaseMap = Shader.PropertyToID("_BaseMap");

        /// <summary><paramref name="constraints"/> with what <paramref name="options"/> asks for.</summary>
        public static VertexConstraints? Apply(MeshSimplifierOptions options, VertexConstraints? constraints, Renderer target)
            => options.PreservePatterns ? Create(constraints, target) : constraints;

        internal static VertexConstraints? Create(VertexConstraints? constraints, Renderer target)
        {
            var mesh = RendererUtility.GetMesh(target);
            if (mesh == null || mesh.vertexCount == 0 || !mesh.HasVertexAttribute(VertexAttribute.TexCoord0)) return constraints;
            using var meshes = MeshUtility.AcquireReadOnlyMeshData(mesh);
            var data = meshes[0];
            using var uvs = new NativeArray<Vector2>(data.vertexCount, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            data.GetUVs(0, uvs);
            using var borders = new NativeArray<bool>(data.vertexCount, Allocator.TempJob);
            var materials = target.sharedMaterials;
            var pixels = new Dictionary<Texture, NativeArray<Color32>>();
            try
            {
                for (int subMesh = 0; subMesh < data.subMeshCount; subMesh++)
                {
                    var descriptor = data.GetSubMesh(subMesh);
                    var material = materials.Length == 0 ? null : materials[Mathf.Min(subMesh, materials.Length - 1)];
                    if (descriptor.topology != MeshTopology.Triangles || descriptor.indexCount == 0 || MainTextureOf(material, out var property) is not { } texture) continue;
                    if (!pixels.TryGetValue(texture, out var read)) pixels[texture] = read = Read(texture);
                    using var triangles = new NativeArray<int>(descriptor.indexCount, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                    data.GetIndices(triangles, subMesh);
                    PatternBorders.Mark(uvs, triangles, new()
                    {
                        Pixels = read,
                        Size = Resolution,
                        Scale = material!.GetTextureScale(property),
                        Offset = material.GetTextureOffset(property),
                        HasAlpha = ShowsAlpha(material),
                    }, borders);
                }
            }
            finally
            {
                foreach (var read in pixels.Values) read.Dispose();
            }
            return PatternBorders.Prefer(constraints, borders);
        }

        /// <summary>Everything <see cref="Create"/> reads from the materials.</summary>
        internal static Hash128 Signature(Renderer target)
        {
            var signature = new Hash128();
            foreach (var material in target.sharedMaterials)
            {
                var texture = MainTextureOf(material, out var property);
                signature.Append(texture != null ? texture.GetInstanceID() : 0);
                if (texture == null) continue;
                signature.Append((int)texture.updateCount);
                var content = texture.imageContentsHash;
                signature.Append(ref content);
                var placement = new Vector4();
                (placement.x, placement.y) = (material!.GetTextureScale(property).x, material.GetTextureScale(property).y);
                (placement.z, placement.w) = (material.GetTextureOffset(property).x, material.GetTextureOffset(property).y);
                signature.Append(ref placement);
                signature.Append(ShowsAlpha(material) ? 1 : 0);
            }
            return signature;
        }

        static bool ShowsAlpha(Material material) => material.renderQueue >= (int)RenderQueue.AlphaTest;

        static Texture? MainTextureOf(Material? material, out int property)
        {
            property = MainTex;
            if (material == null) return null;
            if (!material.HasTexture(MainTex)) property = BaseMap;
            var texture = material.HasTexture(property) ? material.GetTexture(property) : null;
            return texture != null && texture.dimension == TextureDimension.Tex2D ? texture : null;
        }

        static NativeArray<Color32> Read(Texture texture)
        {
            var target = RenderTexture.GetTemporary(Resolution, Resolution, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var active = RenderTexture.active;
            var copy = new Texture2D(Resolution, Resolution, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                Graphics.Blit(texture, target);
                RenderTexture.active = target;
                copy.ReadPixels(new Rect(0, 0, Resolution, Resolution), 0, 0, false);
                return new NativeArray<Color32>(copy.GetRawTextureData<Color32>(), Allocator.TempJob);
            }
            finally
            {
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(copy);
            }
        }
    }
}
