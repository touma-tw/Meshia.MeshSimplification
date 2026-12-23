using Unity.Mathematics;
using Plane = Unity.Mathematics.Geometry.Plane;
namespace Touma.MeshSimplification
{
    struct ErrorQuadric
    {
        public ErrorQuadric(Plane plane)
        {
            // Stored in double precision: avatar meshes sit ~1 m from their origin, so evaluating the expanded
            // quadratic form in single precision cancels catastrophically and the error becomes rounding noise.
            double4 normalAndDistance = plane.NormalAndDistance;
            m0 = normalAndDistance.x * normalAndDistance.x;
            m1 = normalAndDistance.x * normalAndDistance.y;
            m2 = normalAndDistance.x * normalAndDistance.z;
            m3 = normalAndDistance.x * normalAndDistance.w;

            m4 = normalAndDistance.y * normalAndDistance.y;
            m5 = normalAndDistance.y * normalAndDistance.z;
            m6 = normalAndDistance.y * normalAndDistance.w;

            m7 = normalAndDistance.z * normalAndDistance.z;
            m8 = normalAndDistance.z * normalAndDistance.w;

            m9 = normalAndDistance.w * normalAndDistance.w;

        }
        double m0;
        double m1;
        double m2;
        double m3;

        double m4;
        double m5;
        double m6;

        double m7;
        double m8;

        double m9;

        public static ErrorQuadric operator *(ErrorQuadric q, double s) => new()
        {
            m0 = q.m0 * s,
            m1 = q.m1 * s,
            m2 = q.m2 * s,
            m3 = q.m3 * s,
            m4 = q.m4 * s,
            m5 = q.m5 * s,
            m6 = q.m6 * s,
            m7 = q.m7 * s,
            m8 = q.m8 * s,
            m9 = q.m9 * s,
        };
        public static ErrorQuadric operator +(ErrorQuadric left, ErrorQuadric right) => new()
        {
            m0 = left.m0 + right.m0,
            m1 = left.m1 + right.m1,
            m2 = left.m2 + right.m2,
            m3 = left.m3 + right.m3,
            m4 = left.m4 + right.m4,
            m5 = left.m5 + right.m5,
            m6 = left.m6 + right.m6,
            m7 = left.m7 + right.m7,
            m8 = left.m8 + right.m8,
            m9 = left.m9 + right.m9
        };


        /// <summary>
        /// Determinant(0, 1, 2, 1, 4, 5, 2, 5, 7)
        /// </summary>
        /// <returns></returns>
        public readonly double Determinant1()
        {
            var det =
                m0 * m4 * m7 +
                m2 * m1 * m5 +
                m1 * m5 * m2 -
                m2 * m4 * m2 -
                m0 * m5 * m5 -
                m1 * m1 * m7;
            return det;
        }

        /// <summary>
        /// Determinant(1, 2, 3, 4, 5, 6, 5, 7, 8)
        /// </summary>
        /// <returns></returns>
        public readonly double Determinant2()
        {
            var det =
                m1 * m5 * m8 +
                m3 * m4 * m7 +
                m2 * m6 * m5 -
                m3 * m5 * m5 -
                m1 * m6 * m7 -
                m2 * m4 * m8;
            return det;
        }

        /// <summary>
        /// Determinant(0, 2, 3, 1, 5, 6, 2, 7, 8)
        /// </summary>
        /// <returns></returns>
        public readonly double Determinant3()
        {
            var det =
                m0 * m5 * m8 +
                m3 * m1 * m7 +
                m2 * m6 * m2 -
                m3 * m5 * m2 -
                m0 * m6 * m7 -
                m2 * m1 * m8;
            return det;
        }

        /// <summary>
        /// Determinant(0, 1, 3, 1, 4, 6, 2, 5, 8)
        /// </summary>
        /// <returns></returns>
        public readonly double Determinant4()
        {
            var det =
                m0 * m4 * m8 +
                m3 * m1 * m5 +
                m1 * m6 * m2 -
                m3 * m4 * m2 -
                m0 * m6 * m5 -
                m1 * m1 * m8;
            return det;
        }

        /// <summary>
        /// The position of least error, pulled towards <paramref name="anchor"/> in the directions the planes leave open.
        /// </summary>
        public readonly float3 SolveNear(float3 anchor)
        {
            var pull = (m0 + m4 + m7) * 1e-3 + 1e-12;
            var a = new double3x3(m0 + pull, m1, m2, m1, m4 + pull, m5, m2, m5, m7 + pull);
            return (float3)math.mul(math.inverse(a), pull * (double3)anchor - new double3(m3, m6, m8));
        }

        /// <summary>The same error as a function of position and UV that ignores the UV.</summary>
        public readonly AttributeErrorQuadric ToAttributeQuadric()
            => AttributeErrorQuadric.FromPositionQuadric(new double3x3(m0, m1, m2, m1, m4, m5, m2, m5, m7), new double3(m3, m6, m8), m9);

        public readonly float ComputeError(float3 position)
        {
            double x = position.x;
            double y = position.y;
            double z = position.z;

            return (float)(m0 * x * x
                + 2 * m1 * x * y
                + 2 * m2 * x * z
                + 2 * m3 * x
                + m4 * y * y
                + 2 * m5 * y * z
                + 2 * m6 * y
                + m7 * z * z
                + 2 * m8 * z + m9);
        }
    }
}

