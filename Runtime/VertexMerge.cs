using System;
using Unity.Mathematics;
namespace Touma.MeshSimplification
{
    struct VertexMerge : IComparable<VertexMerge>
    {
        public int VertexAIndex, VertexBIndex;
        public int VertexAVersion, VertexBVersion;
        public float3 Position;
        /// <summary>
        /// Optimal merged UV0 from the attribute aware solve. Only meaningful when
        /// <see cref="MeshSimplifierOptions.UseAttributeAwareError"/> is enabled.
        /// </summary>
        public float2 OptimalUv;
        public float Cost;
        /// <summary>
        /// <see cref="VertexMergeFlags"/>.
        /// </summary>
        public int Flags;

        public int CompareTo(VertexMerge other)
        {
            return Cost.CompareTo(other.Cost);
        }
    }

    static class VertexMergeFlags
    {
        /// <summary>
        /// Vertex A stays where it is and keeps its attributes; vertex B moves onto it.
        /// </summary>
        public const int KeepA = 1;
        /// <summary>
        /// Vertex B is part of a seam group: every seam partner of B moves onto the partner of A it shares an edge with.
        /// </summary>
        public const int SeamGroup = 2;
        /// <summary>
        /// With <see cref="SeamGroup"/> and without <see cref="KeepA"/>: both seam groups pair up one to one and all
        /// pairs merge at <see cref="VertexMerge.Position"/>, so the seam moves as a whole and stays closed.
        /// </summary>
    }
}
