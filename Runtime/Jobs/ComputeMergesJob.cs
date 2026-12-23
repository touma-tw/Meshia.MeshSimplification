using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
namespace Touma.MeshSimplification
{
    [BurstCompile]
    struct ComputeMergesJob : IJobParallelForDefer
    {
        [ReadOnly]
        public NativeArray<float3> VertexPositionBuffer;
        [ReadOnly]
        public NativeArray<ErrorQuadric> VertexErrorQuadrics;
        [ReadOnly]
        public NativeArray<AttributeErrorQuadric> VertexAttributeErrorQuadrics;
        [ReadOnly]
        public NativeArray<float4> VertexTexCoord0Buffer;
        [ReadOnly]
        public NativeArray<float3> TriangleNormals;
        [ReadOnly]
        public NativeParallelMultiHashMap<int, int> VertexContainingTriangles;
        [ReadOnly]
        public NativeBitArray VertexIsBorderEdgeBits;
        [ReadOnly]
        public NativeBitArray VertexIsUVSeamBits;
        [ReadOnly]
        public NativeArray<int2> Edges;
        [ReadOnly]
        public NativeArray<uint> VertexBlendIndicesBuffer;
        [ReadOnly]
        public NativeArray<uint> VertexContainingSubMeshIndices;

        [ReadOnly]
        public NativeBitArray PreserveBorderEdgesBoneIndices;
        [WriteOnly]
        public NativeArray<VertexMerge> UnorderedDirtyVertexMerges;
        public bool PreserveBorderEdges;
        public bool PreserveSurfaceCurvature;
        public bool PreserveSubMeshBoundaries;
        public bool PreserveUVSeams;
        public bool ConstrainOptimalPosition;
        public float MaxCollapseDisplacementFactor;
        public bool UseAttributeAwareError;
        public float UvErrorWeight;
        [ReadOnly]
        public NativeParallelMultiHashMap<int, int> VertexSeamPartners;
        [ReadOnly]
        public NativeArray<int3> Triangles;
        [ReadOnly]
        public NativeArray<float> VertexMaxDeviation;
        [ReadOnly]
        public NativeArray<int> VertexPlaneCounts;
        [ReadOnly]
        public NativeArray<float3> VertexPosePositions;
        [ReadOnly]
        public NativeArray<ErrorQuadric> VertexPoseQuadrics;
        [ReadOnly]
        public NativeArray<float4> VertexNormalBuffer;
        [ReadOnly]
        public NativeArray<NormalQuadric> VertexNormalQuadrics;
        public float NormalErrorWeight;
        public bool MoveSeams;
        public int SeamCornerMode;
        [ReadOnly]
        public NativeArray<bool> VertexSwings;
        public void Execute(int index)
        {
            var mergeFactory = new MergeFactory
            {
                VertexPositionBuffer = VertexPositionBuffer,
                VertexErrorQuadrics = VertexErrorQuadrics,
                VertexAttributeErrorQuadrics = VertexAttributeErrorQuadrics,
                VertexTexCoord0Buffer = VertexTexCoord0Buffer,
                VertexContainingTriangles = VertexContainingTriangles,
                VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
                VertexIsUVSeamBits = VertexIsUVSeamBits,
                TriangleNormals = TriangleNormals,
                PreserveBorderEdges = PreserveBorderEdges,
                PreserveSurfaceCurvature = PreserveSurfaceCurvature,
                PreserveSubMeshBoundaries = PreserveSubMeshBoundaries,
                PreserveUVSeams = PreserveUVSeams,
                ConstrainOptimalPosition = ConstrainOptimalPosition,
                MaxCollapseDisplacementFactor = MaxCollapseDisplacementFactor,
                UseAttributeAwareError = UseAttributeAwareError,
                UvErrorWeight = UvErrorWeight,
                PreserveBorderEdgesBoneIndices = PreserveBorderEdgesBoneIndices,
                VertexBlendIndicesBuffer = VertexBlendIndicesBuffer,
                VertexContainingSubMeshIndices = VertexContainingSubMeshIndices,
                VertexSeamPartners = VertexSeamPartners,
                Triangles = Triangles,
                VertexMaxDeviation = VertexMaxDeviation,
                VertexPlaneCounts = VertexPlaneCounts,
                VertexPosePositions = VertexPosePositions,
                VertexPoseQuadrics = VertexPoseQuadrics,
                VertexNormalBuffer = VertexNormalBuffer,
                VertexNormalQuadrics = VertexNormalQuadrics,
                NormalErrorWeight = NormalErrorWeight,
                MoveSeams = MoveSeams,
                SeamCornerMode = SeamCornerMode,
                VertexSwings = VertexSwings,
            };
            var edge = Edges[index];
            if (!mergeFactory.TryCreateMerge(edge, 0, 0, out var merge))
            {

                merge = new()
                {
                    VertexAIndex = edge.x,
                    VertexBIndex = edge.y,
                    VertexAVersion = 0,
                    VertexBVersion = 0,
                    Position = float.NaN,
                    OptimalUv = float.NaN,
                    Cost = float.PositiveInfinity,
                };
            }
            UnorderedDirtyVertexMerges[index] = merge;

        }
    }
}


