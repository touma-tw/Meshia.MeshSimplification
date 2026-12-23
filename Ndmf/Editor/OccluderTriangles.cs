// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Collects the triangles nothing shows through. Hair is often drawn with cutout materials whose texture is solid nearly
    /// everywhere, so the alpha of such materials is looked up at every triangle.
    /// </summary>
    internal sealed class OccluderTriangles : IDisposable
    {
        const int AlphaResolution = 256;
        /// <summary>Alpha from which a blended (not cut out) surface hides what is behind it.</summary>
        const float BlendedOpacity = 0.95f;

        static readonly int MainTex = Shader.PropertyToID("_MainTex");
        static readonly int MainColor = Shader.PropertyToID("_Color");
        static readonly int Cutoff = Shader.PropertyToID("_Cutoff");
        static readonly int AlphaMask = Shader.PropertyToID("_AlphaMask");
        static readonly int AlphaMaskMode = Shader.PropertyToID("_AlphaMaskMode");
        static readonly int AlphaMaskScale = Shader.PropertyToID("_AlphaMaskScale");
        static readonly int AlphaMaskValue = Shader.PropertyToID("_AlphaMaskValue");

        public NativeList<float3x3> Triangles = new(Allocator.TempJob);
        readonly Dictionary<Texture, Color32[]> pixels = new();

        public void Dispose() => Triangles.Dispose();

        public void Add(Renderer renderer, LayerGeometry geometry)
        {
            var mesh = RendererUtility.GetMesh(renderer);
            if (mesh == null) return;
            var materials = renderer.sharedMaterials;
            Vector2[]? uvs = null;
            var start = 0;
            for (int subMesh = 0; subMesh < mesh.subMeshCount; subMesh++)
            {
                // Mesh.triangles, where the geometry's indices come from, only holds the triangle sub meshes.
                if (mesh.GetTopology(subMesh) != MeshTopology.Triangles) continue;
                var end = Mathf.Min(start + (int)mesh.GetIndexCount(subMesh), geometry.Triangles.Length);
                var material = materials.Length == 0 ? null : materials[Mathf.Min(subMesh, materials.Length - 1)];
                if (material != null)
                {
                    if (material.renderQueue < (int)RenderQueue.AlphaTest)
                    {
                        for (int i = start; i + 2 < end; i += 3) Add(geometry, i);
                    }
                    else if (AlphaOf(material) is { } alpha)
                    {
                        uvs ??= mesh.isReadable ? mesh.uv : Array.Empty<Vector2>();
                        for (int i = start; i + 2 < end && uvs.Length == geometry.Vertices.Length; i += 3)
                        {
                            if (alpha.IsSolid(uvs[geometry.Triangles[i]], uvs[geometry.Triangles[i + 1]], uvs[geometry.Triangles[i + 2]])) Add(geometry, i);
                        }
                    }
                }
                start = end;
            }
        }

        void Add(LayerGeometry geometry, int index)
        {
            var triangle = new float3x3(geometry.Vertices[geometry.Triangles[index]], geometry.Vertices[geometry.Triangles[index + 1]], geometry.Vertices[geometry.Triangles[index + 2]]);
            if (math.all(math.isfinite(triangle.c0 + triangle.c1 + triangle.c2))) Triangles.Add(triangle);
        }

        /// <summary>Everything <see cref="Add(Renderer, LayerGeometry)"/> reads from the materials.</summary>
        public static Hash128 Signature(Renderer renderer)
        {
            var signature = new Hash128();
            foreach (var material in renderer.sharedMaterials)
            {
                signature.Append(material != null ? material.GetInstanceID() : 0);
                if (material == null) continue;
                signature.Append(material.renderQueue);
                if (material.renderQueue < (int)RenderQueue.AlphaTest) continue;
                foreach (var texture in new[] { MainTex, AlphaMask })
                {
                    var value = material.HasTexture(texture) ? material.GetTexture(texture) : null;
                    signature.Append(value != null ? value.GetInstanceID() : 0);
                    signature.Append(value != null ? (int)value.updateCount : 0);
                }
                foreach (var number in new[] { Cutoff, AlphaMaskMode, AlphaMaskScale, AlphaMaskValue })
                {
                    signature.Append(material.HasFloat(number) ? material.GetFloat(number) : 0f);
                }
                signature.Append(material.HasColor(MainColor) ? material.GetColor(MainColor).a : 1f);
            }
            return signature;
        }

        /// <summary>The alpha of a cutout or transparent material; null when it is not understood (the material then hides nothing).</summary>
        Alpha? AlphaOf(Material material)
        {
            if (!material.HasTexture(MainTex)) return null;
            var alpha = new Alpha
            {
                Main = Read(material.GetTexture(MainTex)),
                MainScale = material.GetTextureScale(MainTex),
                MainOffset = material.GetTextureOffset(MainTex),
                Factor = material.HasColor(MainColor) ? material.GetColor(MainColor).a : 1f,
                Threshold = material.renderQueue == (int)RenderQueue.AlphaTest && material.HasFloat(Cutoff) ? material.GetFloat(Cutoff) : BlendedOpacity,
            };
            // lilToon: a second texture replaces (1) or multiplies (2) the alpha.
            var mode = material.HasFloat(AlphaMaskMode) ? Mathf.RoundToInt(material.GetFloat(AlphaMaskMode)) : 0;
            if (mode != 0)
            {
                if (mode > 2 || !material.HasTexture(AlphaMask)) return null;
                alpha.Mask = Read(material.GetTexture(AlphaMask));
                alpha.MaskScale = material.GetTextureScale(AlphaMask);
                alpha.MaskOffset = material.GetTextureOffset(AlphaMask);
                alpha.MaskFactor = material.HasFloat(AlphaMaskScale) ? material.GetFloat(AlphaMaskScale) : 1f;
                alpha.MaskValue = material.HasFloat(AlphaMaskValue) ? material.GetFloat(AlphaMaskValue) : 0f;
                alpha.MaskReplaces = mode == 1;
                alpha.HasMask = true;
            }
            return alpha;
        }

        /// <summary>A small copy of the texture as the shader samples it; null for no texture (white).</summary>
        Color32[]? Read(Texture? texture)
        {
            if (texture == null) return null;
            if (pixels.TryGetValue(texture, out var existing)) return existing;
            var target = RenderTexture.GetTemporary(AlphaResolution, AlphaResolution, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var active = RenderTexture.active;
            var copy = new Texture2D(AlphaResolution, AlphaResolution, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                Graphics.Blit(texture, target);
                RenderTexture.active = target;
                copy.ReadPixels(new Rect(0, 0, AlphaResolution, AlphaResolution), 0, 0, false);
                return pixels[texture] = copy.GetPixels32();
            }
            finally
            {
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(copy);
            }
        }

        struct Alpha
        {
            public Color32[]? Main;
            public Vector2 MainScale;
            public Vector2 MainOffset;
            public float Factor;
            public float Threshold;
            public bool HasMask;
            public Color32[]? Mask;
            public Vector2 MaskScale;
            public Vector2 MaskOffset;
            public float MaskFactor;
            public float MaskValue;
            public bool MaskReplaces;

            public readonly bool IsSolid(Vector2 a, Vector2 b, Vector2 c)
                => IsSolid(a) && IsSolid(b) && IsSolid(c) && IsSolid((a + b) / 2f) && IsSolid((b + c) / 2f) && IsSolid((c + a) / 2f) && IsSolid((a + b + c) / 3f);

            readonly bool IsSolid(Vector2 uv)
            {
                var alpha = Factor * (Main != null ? Main[Index(uv * MainScale + MainOffset)].a / 255f : 1f);
                if (HasMask)
                {
                    var mask = Mathf.Clamp01((Mask != null ? Mask[Index(uv * MaskScale + MaskOffset)].r / 255f : 1f) * MaskFactor + MaskValue);
                    alpha = MaskReplaces ? mask : alpha * mask;
                }
                return alpha >= Threshold;
            }

            static int Index(Vector2 uv)
            {
                var x = Mathf.Clamp((int)(Mathf.Repeat(uv.x, 1f) * AlphaResolution), 0, AlphaResolution - 1);
                var y = Mathf.Clamp((int)(Mathf.Repeat(uv.y, 1f) * AlphaResolution), 0, AlphaResolution - 1);
                return y * AlphaResolution + x;
            }
        }
    }
}
