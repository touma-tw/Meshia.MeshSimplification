// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using System.Collections;

namespace Touma.MeshSimplification.Ndmf.Editor.Preview
{
    /// <summary>
    /// What a preview simplifies a renderer with, besides its mesh. Equal inputs give the same simplified mesh.
    /// </summary>
    internal sealed class SimplificationInputs
    {
        public MeshSimplificationTarget Target;
        public MeshSimplifierOptions Options;
        public BitArray? PreserveBorderEdgesBoneIndices;
        /// <summary>Compared by reference: <see cref="ConstraintCache"/> returns the same instance while nothing changed.</summary>
        public VertexConstraints? Constraints;

        public bool IsSameAs(SimplificationInputs other)
            => Target == other.Target
                && Options == other.Options
                && ReferenceEquals(Constraints, other.Constraints)
                && SameBits(PreserveBorderEdgesBoneIndices, other.PreserveBorderEdgesBoneIndices);

        static bool SameBits(BitArray? a, BitArray? b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }
    }
}
