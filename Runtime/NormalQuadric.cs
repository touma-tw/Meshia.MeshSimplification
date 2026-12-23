// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
using Unity.Mathematics;

namespace Touma.MeshSimplification
{
    /// <summary>
    /// How far the normal field of a simplified surface is from the original one. The interpolated normal of each original
    /// triangle is a linear function of the position; the quadric sums the squared differences to those functions, weighted
    /// by area, so the error of many small merges adds up and flat or evenly curved areas cost nothing.
    /// (Hoppe, "New quadric metric for simplifying meshes with appearance attributes", 1999.)
    /// </summary>
    struct NormalQuadric
    {
        /// <summary>Sum of g gᵀ over the three gradients g of each triangle.</summary>
        double3x3 gradients;
        /// <summary>Sum of g d.</summary>
        double3 linear;
        /// <summary>Sum of d².</summary>
        double constant;
        /// <summary>The gradients of the normal's x, y and z in the columns, and the values at the origin.</summary>
        double3x3 gradient;
        double3 offset;
        double area;

        public readonly double Area => area;

        public static NormalQuadric FromTriangle(float3 p0, float3 p1, float3 p2, float3 n0, float3 n1, float3 n2)
        {
            double3 edge1 = p1 - p0;
            double3 edge2 = p2 - p0;
            var cross = math.cross(edge1, edge2);
            var lengthSq = math.lengthsq(cross);
            var result = new NormalQuadric();
            if (!(lengthSq > 1e-24))
            {
                return result;
            }
            // The gradient within the triangle's plane that gives the differences along both edges.
            var dual1 = math.cross(edge2, cross) / lengthSq;
            var dual2 = math.cross(cross, edge1) / lengthSq;
            var weight = math.sqrt(lengthSq) * 0.5;
            for (int i = 0; i < 3; i++)
            {
                var g = dual1 * (n1[i] - (double)n0[i]) + dual2 * (n2[i] - (double)n0[i]);
                var d = n0[i] - math.dot(g, (double3)p0);
                result.gradients += new double3x3(g * g.x, g * g.y, g * g.z) * weight;
                result.linear += g * (d * weight);
                result.constant += d * d * weight;
                result.gradient[i] = g * weight;
                result.offset[i] = d * weight;
            }
            result.area = weight;
            return result;
        }

        /// <summary>The normal that fits the original surface best at the position, or <paramref name="fallback"/>.</summary>
        public readonly float3 BestNormal(float3 position, float3 fallback)
        {
            var normal = math.normalizesafe(math.mul(math.transpose(gradient), (double3)position) + offset);
            return math.all(normal == double3.zero) ? fallback : (float3)normal;
        }

        /// <summary>Squared normal difference times area for a vertex with this position and normal.</summary>
        public readonly float ComputeError(float3 position, float3 normal)
        {
            double3 p = position;
            double3 n = normal;
            var error = math.dot(p, math.mul(gradients, p)) + 2.0 * math.dot(linear, p) + constant
                - 2.0 * math.dot(n, math.mul(math.transpose(gradient), p) + offset) + area * math.lengthsq(n);
            return (float)math.max(error, 0.0);
        }

        public static NormalQuadric operator +(NormalQuadric a, NormalQuadric b) => new()
        {
            gradients = a.gradients + b.gradients,
            linear = a.linear + b.linear,
            constant = a.constant + b.constant,
            gradient = a.gradient + b.gradient,
            offset = a.offset + b.offset,
            area = a.area + b.area,
        };
    }
}
