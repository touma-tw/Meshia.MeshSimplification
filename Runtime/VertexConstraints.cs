// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable

namespace Touma.MeshSimplification
{
    /// <summary>
    /// Optional per vertex constraints for one mesh, indexed like the mesh's vertices.
    /// </summary>
    public sealed class VertexConstraints
    {
        /// <summary>
        /// Multiplies the error of each vertex (1 = normal, larger = kept longer). May be null.
        /// </summary>
        public float[]? Weights;

        /// <summary>
        /// Largest allowed deviation from the original surface around each vertex, in mesh units
        /// (<see cref="float.MaxValue"/> = unlimited). A merge whose estimated deviation exceeds the limit of either vertex
        /// is never applied, so the mesh may keep more triangles than requested. May be null.
        /// </summary>
        public float[]? MaxDeviation;

        /// <summary>
        /// Distance of each vertex to a layer lying on top of it (skin under stockings), in mesh units (<see cref="float.MaxValue"/> =
        /// uncovered). Unlike <see cref="MaxDeviation"/>, which bounds an average, the surface is kept from coming through anywhere.
        /// Dropped first when an absolute triangle target cannot be reached (editor entry points only). May be null.
        /// </summary>
        public float[]? CoveredGap;

        /// <summary>
        /// Looser deviation limits used instead of <see cref="MaxDeviation"/> when the mesh cannot reach an absolute triangle
        /// target under them (editor entry points only): the target wins over best-effort limits. May be null (no retry).
        /// </summary>
        public float[]? FallbackMaxDeviation;

        /// <summary>
        /// Vertex positions of the mesh in a few deformed poses (bent elbows, knees...), in mesh units, one array per pose.
        /// The error of a merge is also measured in each pose, so joints keep the rings they need to bend. May be null.
        /// </summary>
        public UnityEngine.Vector3[][]? PosePositions;

        /// <summary>
        /// Vertices on bones that physics bends far (tails, ribbons), where the poses also follow merged vertices that do not lie on
        /// their edge (see <see cref="PoseOffset"/>). May be null (none).
        /// </summary>
        public bool[]? SwingingVertices;

        /// <summary>
        /// Blend shape weights (0-100, one per blend shape of the mesh) of the shape to simplify: errors are measured on the mesh
        /// as these weights display it instead of its base shape. The result is still written in the base shape. May be null.
        /// </summary>
        public float[]? BlendShapeWeights;
    }
}
