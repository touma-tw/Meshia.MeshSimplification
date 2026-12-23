#nullable enable
using System;
using UnityEngine;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Collections.LowLevel.Unsafe;
using System.Runtime.CompilerServices;
namespace Touma.MeshSimplification
{
    [Serializable]
    public struct MeshSimplifierOptions : IEquatable<MeshSimplifierOptions>
    {
        public static MeshSimplifierOptions Default => new()
        {
            PreserveBorderEdges = false,
            PreserveSurfaceCurvature = false,
            UseBarycentricCoordinateInterpolation = false,
            MinNormalDot = 0.2f,
            // Smart Link welds nearby split vertices; measured to tear lips/mouth corners on faces, so it is off
            // (and ignored by the editor tools). Seams are kept welded by the simplifier itself.
            EnableSmartLink = false,
            VertexLinkDistance = 0.0001f,
            VertexLinkMinNormalDot = 0.95f,
            VertexLinkColorDistance = 0.01f,
            VertexLinkUvDistance = 0.001f,

            // Always on in the editor tools: merging across materials corrupts the per sub mesh vertex ranges.
            PreserveSubMeshBoundaries = true,
            // Superseded by seam welding; locking every seam wastes the budget and distorts the shape.
            PreserveUVSeams = false,
            ConstrainOptimalPosition = false,
            MaxCollapseDisplacementFactor = 2f,
            UseAttributeAwareError = true,
            UvErrorWeight = 1f,
            PreserveSmallParts = false,
        };

        /// <summary>
        /// The options as the editor tools (NDMF build, preview, bake) apply them: Smart Link and UV seam locking are
        /// retired (measured harmful; seams are welded by the simplifier itself) and material boundaries are always kept.
        /// </summary>
        internal readonly MeshSimplifierOptions ForEditorTools()
        {
            var options = this;
            options.EnableSmartLink = false;
            options.PreserveUVSeams = false;
            options.PreserveSubMeshBoundaries = true;
            return options;
        }

        /// <summary>
        /// If you want to suppress hole generation during simplification, enable this option.
        /// </summary>
        [Tooltip("If you want to suppress hole generation during simplification, enable this option.")]
        public bool PreserveBorderEdges;
        public bool PreserveSurfaceCurvature;
        /// <summary>
        /// If you find that the texture is distorted, try toggling this option.
        /// </summary>
        [Tooltip("If you find that the texture is distorted, try toggling this option.")]
        public bool UseBarycentricCoordinateInterpolation;
        /// <summary>
        /// If this option is enabled, vertices that are not originally connected but are close to each other will be included in the first merge candidates. <br/>
        /// Increases the initialization cost.
        /// </summary>
        [Tooltip("If this option is enabled, vertices that are not originally connected but are close to each other will be included in the first merge candidates. \n" +
            "Increases the initialization cost.")]
        public bool EnableSmartLink;
        [Range(-1, 1)]
        public float MinNormalDot;
        /// <summary>
        /// When smart link is enabled, this is used to select candidates for merging vertices that are not originally connected to each other. <br/>
        /// Increasing this value also increases the initialization cost.
        /// </summary>
        [Tooltip("When smart link is enabled, this is used to select candidates for merging vertices that are not originally connected to each other. \n" +
            "Increasing this value also increases the initialization cost.")]
        public float VertexLinkDistance;
        [Range(-1, 1)]
        public float VertexLinkMinNormalDot;
        // This could be HDR color, so there is no Range.
        public float VertexLinkColorDistance;
        [Range(0, 1.41421356237f)]
        public float VertexLinkUvDistance;

        /// <summary>
        /// Prevents merging vertices that belong to different sub meshes (materials). <br/>
        /// Keeps material boundaries crisp and avoids material bleeding when simplifying multi-material meshes (e.g. avatars).
        /// </summary>
        [Tooltip("Prevents merging vertices that belong to different sub meshes (materials).\n" +
            "Keeps material boundaries crisp and avoids material bleeding when simplifying multi-material meshes.")]
        public bool PreserveSubMeshBoundaries;
        /// <summary>
        /// Locks vertices that lie on a UV seam (coincident in position but discontinuous in UV) so textures are not torn apart.
        /// </summary>
        [Tooltip("Locks vertices that lie on a UV seam (coincident in position but discontinuous in UV) so textures are not torn apart.")]
        public bool PreserveUVSeams;
        /// <summary>
        /// Constrains the optimal collapse position to the neighborhood of the collapsed edge, suppressing spikes that poke through other surfaces (self-intersection).
        /// </summary>
        [Tooltip("Constrains the optimal collapse position to the neighborhood of the collapsed edge, suppressing spikes that poke through other surfaces.")]
        public bool ConstrainOptimalPosition;
        /// <summary>
        /// When <see cref="ConstrainOptimalPosition"/> is enabled, the optimal position is rejected if it is farther than this factor times the edge length from the edge midpoint.
        /// </summary>
        [Tooltip("When Constrain Optimal Position is enabled, the optimal position is rejected if it is farther than this factor times the edge length from the edge midpoint.")]
        [Min(0)]
        public float MaxCollapseDisplacementFactor;
        /// <summary>
        /// Includes UV coordinates in the error metric itself (attribute-aware quadric error). <br/>
        /// Greatly reduces texture distortion at high reduction ratios at the cost of extra initialization time and memory.
        /// </summary>
        [Tooltip("Includes UV coordinates in the error metric itself (attribute-aware quadric error).\n" +
            "Greatly reduces texture distortion at high reduction ratios at the cost of extra initialization time and memory.")]
        public bool UseAttributeAwareError;
        /// <summary>
        /// Relative importance of UV preservation versus geometric shape when <see cref="UseAttributeAwareError"/> is enabled. <br/>
        /// Larger values preserve the texture mapping more aggressively; smaller values favor geometric accuracy.
        /// </summary>
        [Tooltip("Relative importance of UV preservation versus geometric shape when Use Attribute Aware Error is enabled.\n" +
            "Larger values preserve the texture mapping more aggressively; smaller values favor geometric accuracy.")]
        [Min(0)]
        public float UvErrorWeight;

        /// <summary>
        /// Keeps small separate parts (metal eyelets, rings, buttons, rivets) round. <br/>
        /// A separate part whose size is at most a quarter of the largest part is never reduced by a larger share than
        /// the whole mesh (a 6500 / 8788 target keeps at least 74% of every eyelet); the rest of the reduction is chosen
        /// freely by the error metric. When the target cannot be reached otherwise (for example most of the mesh is locked),
        /// small parts are reduced further rather than missing the target.
        /// Use it for garments with small hardware; on meshes whose small parts do not matter (teeth inside a face) it spends triangles there.
        /// </summary>
        [Tooltip("Keeps small separate parts such as metal eyelets, rings, buttons and rivets round:\n" +
            "they are never reduced more than the mesh as a whole. Use it for garments with small hardware.")]
        public bool PreserveSmallParts;

        /// <summary>
        /// Keeps the shading (vertex normals) of low poly parts that smooth normals make look round, such as metal straps and
        /// trims whose reflections show every lost vertex. The error of a merge then also counts how far the normals turn.
        /// It costs geometric accuracy, so leave it off for faces, bodies and hair, and for parts carrying small metal
        /// hardware (a leather corset's eyelets turned octagonal with it on).
        /// </summary>
        [Tooltip("Keeps the reflections and highlights of glossy or metallic parts (straps, trims) by also preserving their normals.\n" +
            "It costs shape accuracy, so leave it off for faces, bodies and hair.")]
        public bool PreserveShading;

        /// <summary>
        /// For hair: keeps the pointed tips of strands where they are and spends the triangles where they are seen. In the NDMF build and
        /// preview it also simplifies the shape displayed with the current blend shape weights, and reduces strands hidden under
        /// others first.
        /// </summary>
        [Tooltip("For hair: keeps the pointed tips and the lines of strands, and reduces strands hidden under others first.")]
        public bool PreserveHairStrands;

        /// <summary>Extra error scaling of small parts, <c>(largest / part)^exponent</c>; 0 = none (the triangle floor alone).</summary>
        internal static float SmallPartExponent = 0f;
        /// <summary>A part is small when its bounds diagonal is at most this fraction of the largest part's.</summary>
        internal static float SmallPartSizeRatio = 0.25f;
        /// <summary>
        /// A small part keeps at least <c>(target / source triangles)^exponent</c> of its triangles: 1 = the same share as the
        /// whole mesh, smaller values protect small parts more.
        /// </summary>
        internal static float SmallPartFloorExponent = 1f;


        public readonly override bool Equals(object obj)
        {
            return obj is MeshSimplifierOptions options && Equals(options);
        }

        public readonly bool Equals(MeshSimplifierOptions other)
        {
            return PreserveBorderEdges == other.PreserveBorderEdges &&
                   PreserveSurfaceCurvature == other.PreserveSurfaceCurvature &&
                   UseBarycentricCoordinateInterpolation == other.UseBarycentricCoordinateInterpolation &&
                   EnableSmartLink == other.EnableSmartLink &&
                   MinNormalDot == other.MinNormalDot &&
                   VertexLinkDistance == other.VertexLinkDistance &&
                   VertexLinkMinNormalDot == other.VertexLinkMinNormalDot &&
                   VertexLinkColorDistance == other.VertexLinkColorDistance &&
                   VertexLinkUvDistance == other.VertexLinkUvDistance &&
                   PreserveSubMeshBoundaries == other.PreserveSubMeshBoundaries &&
                   PreserveUVSeams == other.PreserveUVSeams &&
                   ConstrainOptimalPosition == other.ConstrainOptimalPosition &&
                   MaxCollapseDisplacementFactor == other.MaxCollapseDisplacementFactor &&
                   UseAttributeAwareError == other.UseAttributeAwareError &&
                   UvErrorWeight == other.UvErrorWeight &&
                   PreserveSmallParts == other.PreserveSmallParts &&
                   PreserveShading == other.PreserveShading &&
                   PreserveHairStrands == other.PreserveHairStrands;
        }

        public readonly override int GetHashCode()
        {
            var hashCode = new HashCode();
            hashCode.Add(PreserveBorderEdges);
            hashCode.Add(PreserveSurfaceCurvature);
            hashCode.Add(UseBarycentricCoordinateInterpolation);
            hashCode.Add(EnableSmartLink);
            hashCode.Add(MinNormalDot);
            hashCode.Add(VertexLinkDistance);
            hashCode.Add(VertexLinkMinNormalDot);
            hashCode.Add(VertexLinkColorDistance);
            hashCode.Add(VertexLinkUvDistance);
            hashCode.Add(PreserveSubMeshBoundaries);
            hashCode.Add(PreserveUVSeams);
            hashCode.Add(ConstrainOptimalPosition);
            hashCode.Add(MaxCollapseDisplacementFactor);
            hashCode.Add(UseAttributeAwareError);
            hashCode.Add(UvErrorWeight);
            hashCode.Add(PreserveSmallParts);
            hashCode.Add(PreserveShading);
            hashCode.Add(PreserveHairStrands);
            return hashCode.ToHashCode();
        }

        public static bool operator ==(MeshSimplifierOptions left, MeshSimplifierOptions right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(MeshSimplifierOptions left, MeshSimplifierOptions right)
        {
            return !(left == right);
        }
    }
}
