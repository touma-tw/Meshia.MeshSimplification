// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System.Collections.Generic;

namespace Touma.MeshSimplification.Ndmf
{
    /// <summary>
    /// Settings saved by older versions keep the target of each mesh and the features this fork added (Preserve Texture Mapping,
    /// Small Parts, Shading, Hair Strands). The options that come from before them start from the defaults again: they were
    /// tuned for an older algorithm and work against the current one (Preserve Surface Curvature, Smart Link, constrained
    /// positions), and some are no longer even shown.
    /// </summary>
    internal static class SavedSettings
    {
        /// <summary>
        /// Written with the components since 4.2.8. Nothing older says which version saved it: a scene that went through 4.2.4 to
        /// 4.2.7 looks the same whether its options were chosen there or years before, so everything without it is reset once.
        /// </summary>
        public const int CurrentVersion = 1;

        /// <summary>
        /// Resets options saved by an older version. Returns the names of the options that were on and no longer are.
        /// Safe outside the main thread (called while deserializing).
        /// </summary>
        public static string Reset(ref MeshSimplifierOptions options)
        {
            var old = options;
            options = MeshSimplifierOptions.Default;
            options.UseAttributeAwareError = old.UseAttributeAwareError;
            options.PreserveSmallParts = old.PreserveSmallParts;
            options.PreserveShading = old.PreserveShading;
            options.PreserveHairStrands = old.PreserveHairStrands;

            var lost = new List<string>();
            if (old.PreserveBorderEdges) lost.Add("Preserve Border Edges");
            if (old.PreserveSurfaceCurvature) lost.Add("Preserve Surface Curvature");
            if (old.UseBarycentricCoordinateInterpolation) lost.Add("Use Barycentric Coordinate Interpolation");
            if (old.ConstrainOptimalPosition) lost.Add("Constrain Optimal Position");
            return string.Join(", ", lost);
        }
    }
}
