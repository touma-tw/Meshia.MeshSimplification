using System;
using Unity.Burst;
using Unity.Burst.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Mathematics.Geometry;
using Unity.Profiling;
using UnityEngine;
namespace Touma.MeshSimplification
{
    [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
    struct SimplifyJob : IJob
    {
        [BurstCompile]
        internal static class ProfilerMarkers
        {
            public static readonly ProfilerMarker MergeVertexAttributeData = new(nameof(MergeVertexAttributeData));
            public static readonly ProfilerMarker ResolveMergedVertexReferences = new(nameof(ResolveMergedVertexReferences));
            public static readonly ProfilerMarker CollectMergedVertexContainingTriangles = new(nameof(CollectMergedVertexContainingTriangles));
            public static readonly ProfilerMarker RecomputeMerges = new(nameof(RecomputeMerges));
            public static readonly ProfilerMarker ApplyMerge = new(nameof(ApplyMerge));
            public static readonly ProfilerMarker DiscardNonReferencedVertices = new(nameof(DiscardNonReferencedVertices));
        }
        public NativeArray<float3> VertexPositionBuffer;
        public NativeArray<float4> VertexNormalBuffer;
        public NativeArray<float4> VertexTangentBuffer;
        public NativeArray<float4> VertexColorBuffer;
        public NativeArray<float4> VertexTexCoord0Buffer;
        public NativeArray<float4> VertexTexCoord1Buffer;
        public NativeArray<float4> VertexTexCoord2Buffer;
        public NativeArray<float4> VertexTexCoord3Buffer;
        public NativeArray<float4> VertexTexCoord4Buffer;
        public NativeArray<float4> VertexTexCoord5Buffer;
        public NativeArray<float4> VertexTexCoord6Buffer;
        public NativeArray<float4> VertexTexCoord7Buffer;

        public NativeArray<float> VertexBlendWeightBuffer;
        public NativeArray<uint> VertexBlendIndicesBuffer;

        public NativeArray<uint> VertexContainingSubMeshIndices;


        public NativeList<BlendShapeData> BlendShapes;

        public NativeArray<int3> Triangles;
        public NativeArray<int> VertexVersions;
        public NativeArray<ErrorQuadric> VertexErrorQuadrics;
        public NativeArray<AttributeErrorQuadric> VertexAttributeErrorQuadrics;
        public NativeParallelMultiHashMap<int, int> VertexContainingTriangles;
        public NativeParallelMultiHashMap<int, int> VertexMergeOpponentVertices;
        public NativeBitArray VertexIsBorderEdgeBits;
        public NativeBitArray VertexIsUVSeamBits;
        public NativeMinPriorityQueue<VertexMerge> VertexMerges;
        public MeshSimplifierOptions Options;

        public NativeBitArray DiscardedVertex;

        public NativeBitArray DiscardedTriangle;
        public NativeBitArray PreserveBorderEdgesBoneIndices;

        public NativeArray<float3> TriangleNormals;
        public NativeHashSet<int2> SmartLinks;
        /// <summary>
        /// Vertices at exactly the same position; kept welded while merging. See <see cref="CollectSeamPartnersJob"/>.
        /// </summary>
        public NativeParallelMultiHashMap<int, int> VertexSeamPartners;
        public NativeArray<float> VertexMaxDeviation;
        public NativeArray<int> VertexPlaneCounts;
        /// <summary>See <see cref="VertexConstraints.CoveredGap"/>; empty when unused.</summary>
        public NativeArray<float> VertexCoveredGap;
        /// <summary>See <see cref="CoveredSurface.GapShare"/>.</summary>
        public float CoveredGapShare;
        /// <summary>Per vertex: how far the surface around it has moved already (see <see cref="TryGetDrift"/>).</summary>
        UnsafeList<float> VertexDrift;
        public NativeArray<float3> VertexPosePositions;
        public NativeArray<ErrorQuadric> VertexPoseQuadrics;
        /// <summary>Per vertex small part id, or -1; empty when small parts are not preserved.</summary>
        public NativeArray<int> VertexPartIds;
        /// <summary>Per part id: remaining triangles (maintained here).</summary>
        public NativeArray<int> PartTriangleCounts;
        public float SmallPartFloorExponent;
        [ReadOnly]

        public Mesh.MeshData Mesh;

        public MeshSimplificationTarget SimplificationTarget;
        private int VertexCount;
        private int TriangleCount;
        MergeFactory MergeFactory => new()
        {
            VertexPositionBuffer = VertexPositionBuffer,
            VertexBlendIndicesBuffer = VertexBlendIndicesBuffer,
            VertexErrorQuadrics = VertexErrorQuadrics,
            VertexAttributeErrorQuadrics = VertexAttributeErrorQuadrics,
            VertexTexCoord0Buffer = VertexTexCoord0Buffer,
            TriangleNormals = TriangleNormals,
            VertexContainingTriangles = VertexContainingTriangles,

            VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
            VertexIsUVSeamBits = VertexIsUVSeamBits,
            PreserveBorderEdgesBoneIndices = PreserveBorderEdgesBoneIndices,
            VertexContainingSubMeshIndices = Options.PreserveSubMeshBoundaries ? VertexContainingSubMeshIndices : default,
            PreserveBorderEdges = Options.PreserveBorderEdges,
            PreserveSurfaceCurvature = Options.PreserveSurfaceCurvature,
            PreserveSubMeshBoundaries = Options.PreserveSubMeshBoundaries,
            PreserveUVSeams = Options.PreserveUVSeams,
            ConstrainOptimalPosition = Options.ConstrainOptimalPosition,
            MaxCollapseDisplacementFactor = Options.MaxCollapseDisplacementFactor,
            UseAttributeAwareError = Options.UseAttributeAwareError,
            UvErrorWeight = Options.UvErrorWeight,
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

        /// <summary>See <see cref="NormalError"/>.</summary>
        public float NormalErrorWeight;
        /// <summary>Empty unless shading is preserved.</summary>
        public NativeArray<NormalQuadric> VertexNormalQuadrics;
        /// <summary>See <see cref="HairStrands.MoveSeams"/>.</summary>
        public bool MoveSeams;
        /// <summary>See <see cref="SeamCorners.Mode"/>.</summary>
        public int SeamCornerMode;
        /// <summary>See <see cref="VertexConstraints.SwingingVertices"/>; empty when unused.</summary>
        public NativeArray<bool> VertexSwings;

        /// <summary>
        /// Per vertex: whether the strand it belongs to must stay whole (<see cref="MeshSimplifierOptions.PreserveHairStrands"/>).
        /// Empty when unused.
        /// </summary>
        public NativeArray<bool> VertexStrandGuards;
        /// <summary>See <see cref="HairStrands.SwingRange"/>.</summary>
        public float StrandSwingRange;
        /// <summary>Per vertex: the vertex behind it on the other side of its strand, or -1 (see <see cref="FindOppositeVertices"/>); not created when unused.</summary>
        UnsafeList<int> VertexOpposites;
        /// <summary>Per vertex: the vertex it was merged into, or -1; created with <see cref="VertexOpposites"/>.</summary>
        UnsafeList<int> VertexMergedInto;
        /// <summary>Per vertex and per triangle: the last search that found it (see <see cref="CollectStrandAround"/>); created with <see cref="VertexOpposites"/>.</summary>
        UnsafeList<int> VertexVisits, TriangleVisits;
        int VisitCount;

        PreservedVertexPredicator PreservedVertexPredicator => new()
        {
            VertexBlendIndicesBuffer = VertexBlendIndicesBuffer,
            VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
            VertexIsUVSeamBits = VertexIsUVSeamBits,
            PreserveBorderEdgesBoneIndices = PreserveBorderEdgesBoneIndices,
            VertexBoneCount = VertexBlendIndicesBuffer.Length / VertexPositionBuffer.Length,
            PreserveBorderEdges = Options.PreserveBorderEdges,
            PreserveUVSeams = Options.PreserveUVSeams,
            VertexSeamPartners = VertexSeamPartners,
        };

        public void Execute()
        {
            if (VertexCoveredGap.Length != 0 && CoveredGapShare > 0f)
            {
                VertexDrift = new UnsafeList<float>(VertexPositionBuffer.Length, Allocator.Temp);
                VertexDrift.Resize(VertexPositionBuffer.Length, NativeArrayOptions.ClearMemory);
            }
            if (VertexStrandGuards.Length != 0 && StrandSwingRange > 0f)
            {
                FindOppositeVertices();
            }
            VertexCount = DiscardedVertex.Length - DiscardedVertex.CountBits(0, DiscardedVertex.Length);
            TriangleCount = DiscardedTriangle.Length - DiscardedTriangle.CountBits(0, DiscardedTriangle.Length);
            switch (SimplificationTarget.Kind)
            {
                case MeshSimplificationTargetKind.RelativeVertexCount:
                    {
                        var targetVertexCount = (int)(Mesh.vertexCount * SimplificationTarget.Value);
                        while (targetVertexCount < VertexCount && VertexMerges.TryDequeue(out var merge))
                        {
                            if (IsValidMerge(merge))
                            {
                                ApplyMerge(merge);
                            }
                        }
                    }
                    break;
                case MeshSimplificationTargetKind.AbsoluteVertexCount:
                    {
                        var targetVertexCount = (int)SimplificationTarget.Value;
                        while (targetVertexCount < VertexCount && VertexMerges.TryDequeue(out var merge))
                        {
                            if (IsValidMerge(merge))
                            {
                                ApplyMerge(merge);
                            }
                        }
                    }
                    break;
                case MeshSimplificationTargetKind.ScaledTotalError:
                    {

                        var vertexPositions = Mesh.GetVertexPositions();

                        MinMaxAABB bounds = new()
                        {
                            Max = float.NegativeInfinity,
                            Min = float.PositiveInfinity,
                        };

                        for (int vertexIndex = 0; vertexIndex < vertexPositions.Length; vertexIndex++)
                        {
                            if (DiscardedVertex.IsSet(vertexIndex))
                            {
                                continue;
                            }
                            bounds.Encapsulate(vertexPositions[vertexIndex]);
                        }

                        if (!bounds.IsValid)
                        {
                            return;
                        }

                        var boundsScale = math.lengthsq(bounds.Extents);
                        var vertexCountScale = Mesh.vertexCount;
                        var maxTotalError = SimplificationTarget.Value * boundsScale * vertexCountScale;
                        var totalError = 0f;

                        while (VertexMerges.TryPeek(out var merge) && totalError + merge.Cost < maxTotalError)
                        {
                            VertexMerges.Dequeue();
                            if (IsValidMerge(merge))
                            {
                                ApplyMerge(merge);
                                totalError += merge.Cost;
                            }
                        }
                    }
                    break;
                case MeshSimplificationTargetKind.AbsoluteTotalError:
                    {
                        var maxTotalError = SimplificationTarget.Value;
                        var totalError = 0f;

                        while (VertexMerges.TryPeek(out var merge) && totalError + merge.Cost < maxTotalError)
                        {
                            VertexMerges.Dequeue();
                            if (IsValidMerge(merge))
                            {
                                ApplyMerge(merge);
                                totalError += merge.Cost;
                            }
                        }
                    }
                    break;

                case MeshSimplificationTargetKind.RelativeTriangleCount:
                    SimplifyToTriangleCount((int)(Triangles.Length * SimplificationTarget.Value));
                    break;
                case MeshSimplificationTargetKind.AbsoluteTriangleCount:
                    SimplifyToTriangleCount((int)SimplificationTarget.Value);
                    break;
            }
        }

        /// <summary>
        /// Collapses the cheapest merges until <paramref name="targetTriangleCount"/> is reached. With small parts preserved,
        /// a small part is not reduced below its floor (its share of the whole reduction) while other parts can still be
        /// reduced; its merges are set aside and only used, cheapest first, when the target cannot be reached otherwise.
        /// </summary>
        void SimplifyToTriangleCount(int targetTriangleCount)
        {
            // Per part id: the triangle count a small part is not reduced below while the floors are active.
            var floors = CreatePartFloors(targetTriangleCount);
            var partFloorsActive = floors.IsCreated;
            var guardStrands = VertexStrandGuards.Length != 0;
            var deferred = new NativeList<VertexMerge>(partFloorsActive || guardStrands ? 1024 : 0, Allocator.Temp);
            while (targetTriangleCount < TriangleCount && VertexMerges.TryDequeue(out var merge))
            {
                if (!IsValidMerge(merge))
                {
                    continue;
                }
                if (partFloorsActive && IsPartAtFloor(merge.VertexAIndex, floors))
                {
                    deferred.Add(merge);
                    continue;
                }
                if (guardStrands && (WouldBreakStrand(merge.VertexAIndex, merge.VertexBIndex) || WouldTurnStrandInsideOut(merge)))
                {
                    deferred.Add(merge);
                    continue;
                }
                ApplyMerge(merge);
            }
            if (targetTriangleCount < TriangleCount && deferred.Length != 0)
            {
                partFloorsActive = false;
                foreach (var merge in deferred)
                {
                    VertexMerges.Enqueue(merge);
                }
                while (targetTriangleCount < TriangleCount && VertexMerges.TryDequeue(out var merge))
                {
                    if (IsValidMerge(merge))
                    {
                        ApplyMerge(merge);
                    }
                }
            }
            deferred.Dispose();
            if (floors.IsCreated)
            {
                floors.Dispose();
            }
        }

        NativeArray<int> CreatePartFloors(int targetTriangleCount)
        {
            if (VertexPartIds.Length == 0 || PartTriangleCounts.Length != VertexPartIds.Length || TriangleCount <= 0)
            {
                return default;
            }
            for (int i = 0; i < PartTriangleCounts.Length; i++)
            {
                PartTriangleCounts[i] = 0;
            }
            var any = false;
            for (int triangleIndex = 0; triangleIndex < Triangles.Length; triangleIndex++)
            {
                if (IsDiscardedTriangle(triangleIndex))
                {
                    continue;
                }
                var part = VertexPartIds[Triangles[triangleIndex].x];
                if (part >= 0)
                {
                    PartTriangleCounts[part]++;
                    any = true;
                }
            }
            if (!any)
            {
                return default;
            }
            var keep = math.pow(math.saturate(targetTriangleCount / (double)TriangleCount), SmallPartFloorExponent);
            var floors = new NativeArray<int>(PartTriangleCounts.Length, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < PartTriangleCounts.Length; i++)
            {
                floors[i] = (int)math.ceil(PartTriangleCounts[i] * keep);
            }
            return floors;
        }

        readonly bool IsPartAtFloor(int vertex, NativeArray<int> floors)
        {
            var part = VertexPartIds[vertex];
            return part >= 0 && PartTriangleCounts[part] <= floors[part];
        }

        /// <summary>
        /// Whether merging the two vertices makes a guarded strand narrower than a triangle or erases a vertex they do not own:
        /// thin strands are so narrow that the error of closing them is tiny, but they would turn into dashes or lose their tips.
        /// Vertices of a seam group count as one.
        /// </summary>
        bool WouldBreakStrand(int vertexA, int vertexB)
        {
            if (!VertexStrandGuards[vertexA] && !VertexStrandGuards[vertexB])
            {
                return false;
            }
            var a = SeamGroupId(vertexA);
            var b = SeamGroupId(vertexB);
            var opposite = new NativeList<int>(8, Allocator.Temp);
            var neighborsOfA = new NativeList<int>(32, Allocator.Temp);
            var neighborsOfB = new NativeList<int>(32, Allocator.Temp);
            var sharedTriangles = CollectNeighbors(vertexA, a, b, neighborsOfA, opposite);
            CollectNeighbors(vertexB, b, a, neighborsOfB, default);

            // An edge across an open strip joins its two borders.
            var breaks = sharedTriangles > 1 && VertexIsBorderEdgeBits.IsSet(vertexA) && VertexIsBorderEdgeBits.IsSet(vertexB);
            // A vertex next to both that is not across a shared triangle: the edge closes a ring around the strand.
            for (int i = 0; i < neighborsOfA.Length && !breaks; i++)
            {
                breaks = neighborsOfB.Contains(neighborsOfA[i]) && !opposite.Contains(neighborsOfA[i]);
            }
            // A vertex all of whose triangles vanish, such as the tip.
            for (int i = 0; i < opposite.Length && !breaks; i++)
            {
                breaks = !HasTriangleWithout(opposite[i], a, b);
            }
            opposite.Dispose();
            neighborsOfA.Dispose();
            neighborsOfB.Dispose();
            return breaks;
        }

        /// <summary>
        /// Whether the merge lets the two sides of a flat strand pass through each other, at once or when it swings. Without a ring that the
        /// other side still has, one side runs straight where the other one bends, and the strand shows its inside.
        /// </summary>
        bool WouldTurnStrandInsideOut(in VertexMerge merge)
        {
            if (!VertexOpposites.IsCreated)
            {
                return false;
            }
            var a = SeamGroupId(merge.VertexAIndex);
            var b = SeamGroupId(merge.VertexBIndex);
            var triangles = new NativeList<int>(64, Allocator.Temp);
            var vertices = new NativeList<int>(64, Allocator.Temp);
            // The seam groups of the triangles' corners.
            var corners = new NativeList<int3>(64, Allocator.Temp);
            CollectStrandAround(a, b, triangles, corners, vertices);
            var crosses = false;
            // The vertices, then the three edges of each triangle.
            var count = vertices.Length + triangles.Length * 3;
            var after = new NativeArray<float>(count, Allocator.Temp);
            if (FindStrandCrossings(merge, a, b, true, triangles, corners, vertices, after))
            {
                // Strands that would cross by themselves must only not get closer to it.
                var before = new NativeArray<float>(count, Allocator.Temp);
                FindStrandCrossings(merge, a, b, false, triangles, corners, vertices, before);
                before[0] = math.max(before[0], before[1]);
                for (int i = 0; i < count; i++)
                {
                    crosses |= after[i] * StrandSwingRange > 1f && after[i] > before[i];
                }
                before.Dispose();
            }
            after.Dispose();
            triangles.Dispose();
            corners.Dispose();
            vertices.Dispose();
            return crosses;
        }

        /// <summary>
        /// Finds the nearest vertex behind each vertex that belongs to the same strand and faces the other way. Around the rim of a wide
        /// strand the way to the other side is long, although it is only the strand's thickness away.
        /// </summary>
        void FindOppositeVertices()
        {
            var vertexCount = VertexPositionBuffer.Length;
            VertexOpposites = new UnsafeList<int>(vertexCount, Allocator.Temp);
            VertexMergedInto = new UnsafeList<int>(vertexCount, Allocator.Temp);
            VertexOpposites.Resize(vertexCount);
            VertexMergedInto.Resize(vertexCount);
            VertexVisits = new UnsafeList<int>(vertexCount, Allocator.Temp);
            TriangleVisits = new UnsafeList<int>(Triangles.Length, Allocator.Temp);
            VertexVisits.Resize(vertexCount, NativeArrayOptions.ClearMemory);
            TriangleVisits.Resize(Triangles.Length, NativeArrayOptions.ClearMemory);
            var strands = new NativeArray<int>(vertexCount, Allocator.Temp);
            var normals = new NativeArray<float3>(vertexCount, Allocator.Temp);
            for (int i = 0; i < vertexCount; i++)
            {
                VertexOpposites[i] = VertexMergedInto[i] = -1;
                strands[i] = i;
            }
            var length = 0.0;
            var triangleCount = 0;
            for (int triangleIndex = 0; triangleIndex < Triangles.Length; triangleIndex++)
            {
                if (IsDiscardedTriangle(triangleIndex))
                {
                    continue;
                }
                var triangle = Triangles[triangleIndex];
                var groups = new int3(SeamGroupId(triangle.x), SeamGroupId(triangle.y), SeamGroupId(triangle.z));
                for (int i = 0; i < 3; i++)
                {
                    normals[groups[i]] += TriangleNormals[triangleIndex];
                    length += math.distance(VertexPositionBuffer[groups[i]], VertexPositionBuffer[groups[(i + 1) % 3]]);
                }
                strands[FindStrand(strands, groups.y)] = FindStrand(strands, groups.x);
                strands[FindStrand(strands, groups.z)] = FindStrand(strands, groups.x);
                triangleCount++;
            }
            var reach = (float)(length / math.max(triangleCount * 3, 1));
            if (reach > 0f)
            {
                var cells = new NativeParallelMultiHashMap<int3, int>(vertexCount, Allocator.Temp);
                for (int vertex = 0; vertex < vertexCount; vertex++)
                {
                    normals[vertex] = math.normalizesafe(normals[vertex]);
                    if (!math.all(normals[vertex] == float3.zero))
                    {
                        cells.Add((int3)math.floor(VertexPositionBuffer[vertex] / reach), vertex);
                    }
                }
                for (int vertex = 0; vertex < vertexCount; vertex++)
                {
                    if (math.all(normals[vertex] == float3.zero))
                    {
                        continue;
                    }
                    var position = VertexPositionBuffer[vertex];
                    var strand = FindStrand(strands, vertex);
                    var nearest = reach * reach;
                    for (int i = 0; i < 27; i++)
                    {
                        var cell = (int3)math.floor(position / reach) + new int3(i % 3, i / 3 % 3, i / 9) - 1;
                        foreach (var other in cells.GetValuesForKey(cell))
                        {
                            var difference = VertexPositionBuffer[other] - position;
                            var distance = math.lengthsq(difference);
                            if (distance < nearest && math.dot(difference, normals[vertex]) < 0f && math.dot(normals[vertex], normals[other]) < 0f && FindStrand(strands, other) == strand)
                            {
                                nearest = distance;
                                VertexOpposites[vertex] = other;
                            }
                        }
                    }
                }
                cells.Dispose();
            }
            strands.Dispose();
            normals.Dispose();
        }

        static int FindStrand(NativeArray<int> strands, int vertex)
        {
            while (strands[vertex] != vertex)
            {
                vertex = strands[vertex] = strands[strands[vertex]];
            }
            return vertex;
        }

        void AddOpposite(int vertex, NativeList<int> vertices)
        {
            var opposite = VertexOpposites[vertex];
            while (opposite >= 0 && VertexMergedInto[opposite] >= 0)
            {
                opposite = VertexMergedInto[opposite];
            }
            if (opposite >= 0 && !IsDiscardedVertex(opposite))
            {
                opposite = SeamGroupId(opposite);
                if (VertexVisits[opposite] != VisitCount)
                {
                    VertexVisits[opposite] = VisitCount;
                    vertices.Add(opposite);
                }
            }
        }

        /// <summary>The triangles and vertices (one per seam group) within a few edges on both sides of a strand.</summary>
        void CollectStrandAround(int a, int b, NativeList<int> triangles, NativeList<int3> corners, NativeList<int> vertices)
        {
            const int Steps = 2, MaxVertices = 64;
            VisitCount++;
            vertices.Add(a);
            vertices.Add(b);
            VertexVisits[a] = VertexVisits[b] = VisitCount;
            AddOpposite(a, vertices);
            AddOpposite(b, vertices);
            var first = 0;
            for (int step = 0; step < Steps; step++)
            {
                var end = vertices.Length;
                for (; first < end; first++)
                {
                    CollectTrianglesOf(vertices[first], triangles, corners, vertices, MaxVertices);
                    foreach (var partner in VertexSeamPartners.GetValuesForKey(vertices[first]))
                    {
                        CollectTrianglesOf(partner, triangles, corners, vertices, MaxVertices);
                    }
                }
            }
        }

        void CollectTrianglesOf(int vertex, NativeList<int> triangles, NativeList<int3> corners, NativeList<int> vertices, int maxVertices)
        {
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (TriangleVisits[triangleIndex] == VisitCount)
                {
                    continue;
                }
                TriangleVisits[triangleIndex] = VisitCount;
                triangles.Add(triangleIndex);
                var triangle = Triangles[triangleIndex];
                var groups = new int3(SeamGroupId(triangle.x), SeamGroupId(triangle.y), SeamGroupId(triangle.z));
                corners.Add(groups);
                for (int i = 0; i < 3; i++)
                {
                    var group = groups[i];
                    if (vertices.Length < maxVertices && VertexVisits[group] != VisitCount)
                    {
                        VertexVisits[group] = VisitCount;
                        vertices.Add(group);
                    }
                }
            }
        }

        /// <summary>
        /// How near each vertex and each edge is to coming through the opposite side of the strand around the merged vertices, before or
        /// <paramref name="after"/> the merge (the merged vertex is the first one): the share of the distance between the sides that the
        /// sampled poses use up. Returns whether any comes through within <see cref="StrandSwingRange"/>.
        /// </summary>
        readonly bool FindStrandCrossings(in VertexMerge merge, int a, int b, bool after, NativeList<int> triangles, NativeList<int3> triangleGroups, NativeList<int> vertices, NativeArray<float> crossings)
        {
            // Vertices are often right across an edge between two triangles, where rounding could put them outside of both.
            const float Tolerance = 0.02f;
            const float Through = 1e6f;
            var vertexCount = VertexPositionBuffer.Length;
            var keepA = (merge.Flags & VertexMergeFlags.KeepA) != 0;
            var t = keepA ? 0f : ComputeLerpFactor(merge.VertexAIndex, merge.VertexBIndex, merge.Position);
            var poseOffset = keepA ? default : PoseOffset.Create(VertexPositionBuffer, Triangles, VertexContainingTriangles, merge.VertexAIndex, merge.VertexBIndex, t, merge.Position, VertexSwings);
            var limit = math.distance(VertexPositionBuffer[merge.VertexAIndex], VertexPositionBuffer[merge.VertexBIndex]);
            var any = false;
            for (int local = 0; local < triangles.Length; local++)
            {
                var triangle = Triangles[triangles[local]];
                var groups = triangleGroups[local];
                var isMoved = groups == a | groups == b;
                var movedCorners = math.csum(math.select(int3.zero, 1, isMoved));
                if (after && movedCorners > 1)
                {
                    // Vanishes.
                    continue;
                }
                var corners = new float3x3();
                for (int i = 0; i < 3; i++)
                {
                    corners[i] = after && isMoved[i] ? merge.Position : VertexPositionBuffer[triangle[i]];
                }
                var normal = math.cross(corners.c1 - corners.c0, corners.c2 - corners.c0);
                var lengthSq = math.lengthsq(normal);
                if (!(lengthSq > 0f))
                {
                    continue;
                }
                // Triangles that stay where they are can only be crossed by the merged vertex.
                var count = movedCorners > 0 ? vertices.Length : after ? 1 : 2;
                for (int k = 0; k < count; k++)
                {
                    var vertex = vertices[k];
                    var vertexMoves = after && k < 2;
                    if (math.any(groups == vertex) || (vertexMoves && (k == 1 || movedCorners > 0)))
                    {
                        continue;
                    }
                    var position = vertexMoves ? merge.Position : VertexPositionBuffer[vertex];
                    var toVertex = position - corners.c0;
                    var v = math.dot(math.cross(toVertex, corners.c2 - corners.c0), normal) / lengthSq;
                    var w = math.dot(math.cross(corners.c1 - corners.c0, toVertex), normal) / lengthSq;
                    if (v < -Tolerance || w < -Tolerance || v + w > 1f + Tolerance)
                    {
                        continue;
                    }
                    var height = math.dot(toVertex, normal) * math.rsqrt(lengthSq);
                    // A merge moves the surface less than its length: whatever lies higher is not the other side of this strand.
                    if (height > limit || !HasTriangleFacing(vertex, -normal))
                    {
                        continue;
                    }
                    var moves = 0f;
                    for (int offset = 0; offset < VertexPosePositions.Length; offset += vertexCount)
                    {
                        var merged = math.lerp(VertexPosePositions[offset + merge.VertexAIndex], VertexPosePositions[offset + merge.VertexBIndex], t) + poseOffset.InPose(VertexPosePositions, offset);
                        var posed = new float3x3();
                        for (int i = 0; i < 3; i++)
                        {
                            posed[i] = after && isMoved[i] ? merged : VertexPosePositions[offset + triangle[i]];
                        }
                        var foot = posed.c0 + (posed.c1 - posed.c0) * v + (posed.c2 - posed.c0) * w;
                        var posedNormal = math.normalizesafe(math.cross(posed.c1 - posed.c0, posed.c2 - posed.c0));
                        var posedHeight = math.dot((vertexMoves ? merged : VertexPosePositions[offset + vertex]) - foot, posedNormal);
                        moves = math.max(moves, math.abs(posedHeight - height));
                    }
                    var crossing = height < 0f ? math.min(moves / -height, Through) : Through;
                    if (crossing * StrandSwingRange > (after ? 1f : 0f))
                    {
                        crossings[k] = math.max(crossings[k], crossing);
                        any = true;
                    }
                }
                if (movedCorners != 1)
                {
                    continue;
                }
                // The edges can cross although no vertex comes through. Every edge of the merged vertex starts there in one triangle.
                var center = isMoved.x ? 0 : isMoved.y ? 1 : 2;
                var start = corners[center];
                var edge = corners[(center + 1) % 3] - start;
                normal *= math.rsqrt(lengthSq);
                var side = math.cross(normal, edge);
                for (int k = 0; k < triangles.Length; k++)
                {
                    if (math.dot(TriangleNormals[triangles[k]], normal) >= 0f)
                    {
                        continue;
                    }
                    var other = Triangles[triangles[k]];
                    var otherGroups = triangleGroups[k];
                    if (math.any(otherGroups == a | otherGroups == b))
                    {
                        continue;
                    }
                    for (int i = 0; i < 3; i++)
                    {
                        var from = i;
                        var to = (i + 1) % 3;
                        var end = groups[(center + 1) % 3];
                        if (otherGroups[from] == end || otherGroups[to] == end)
                        {
                            continue;
                        }
                        var otherStart = VertexPositionBuffer[other[from]] - start;
                        var otherEnd = VertexPositionBuffer[other[to]] - start;
                        // Where the two edges cover each other, seen along the normal.
                        var sideStart = math.dot(otherStart, side);
                        var sideEnd = math.dot(otherEnd, side);
                        if (sideStart * sideEnd >= 0f)
                        {
                            continue;
                        }
                        var u = sideStart / (sideStart - sideEnd);
                        var point = math.lerp(otherStart, otherEnd, u);
                        var along = math.dot(point, edge) / math.lengthsq(edge);
                        if (along <= 0f || along >= 1f)
                        {
                            continue;
                        }
                        var height = math.dot(point, normal);
                        if (height > limit)
                        {
                            continue;
                        }
                        var moves = 0f;
                        for (int offset = 0; offset < VertexPosePositions.Length; offset += vertexCount)
                        {
                            var merged = after ? math.lerp(VertexPosePositions[offset + merge.VertexAIndex], VertexPosePositions[offset + merge.VertexBIndex], t) + poseOffset.InPose(VertexPosePositions, offset) : VertexPosePositions[offset + triangle[center]];
                            var next = VertexPosePositions[offset + triangle[(center + 1) % 3]];
                            var last = VertexPosePositions[offset + triangle[(center + 2) % 3]];
                            var posedNormal = math.normalizesafe(math.cross(next - merged, last - merged));
                            var posedPoint = math.lerp(VertexPosePositions[offset + other[from]], VertexPosePositions[offset + other[to]], u);
                            var posedHeight = math.dot(posedPoint - math.lerp(merged, next, along), posedNormal);
                            moves = math.max(moves, math.abs(posedHeight - height));
                        }
                        var crossing = height < 0f ? math.min(moves / -height, Through) : Through;
                        if (crossing * StrandSwingRange > (after ? 1f : 0f))
                        {
                            var index = vertices.Length + k * 3 + i;
                            crossings[index] = math.max(crossings[index], crossing);
                            any = true;
                        }
                    }
                }
            }
            return any;
        }

        readonly bool HasTriangleFacing(int vertex, float3 direction)
        {
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (math.dot(TriangleNormals[triangleIndex], direction) > 0f)
                {
                    return true;
                }
            }
            foreach (var partner in VertexSeamPartners.GetValuesForKey(vertex))
            {
                foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(partner))
                {
                    if (math.dot(TriangleNormals[triangleIndex], direction) > 0f)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>The same number for all vertices of a seam group.</summary>
        readonly int SeamGroupId(int vertex)
        {
            var id = vertex;
            foreach (var partner in VertexSeamPartners.GetValuesForKey(vertex))
            {
                id = math.min(id, partner);
            }
            return id;
        }

        /// <summary>
        /// Adds the seam groups next to <paramref name="vertex"/>'s group (besides <paramref name="other"/>), and those that form a
        /// triangle with both groups to <paramref name="opposite"/> when given. Returns the number of such triangles.
        /// </summary>
        readonly int CollectNeighbors(int vertex, int group, int other, NativeList<int> neighbors, NativeList<int> opposite)
        {
            var shared = CollectNeighborsOfVertex(vertex, group, other, neighbors, opposite);
            foreach (var partner in VertexSeamPartners.GetValuesForKey(vertex))
            {
                shared += CollectNeighborsOfVertex(partner, group, other, neighbors, opposite);
            }
            return shared;
        }

        readonly int CollectNeighborsOfVertex(int vertex, int group, int other, NativeList<int> neighbors, NativeList<int> opposite)
        {
            var shared = 0;
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                var triangle = Triangles[triangleIndex];
                var groups = new int3(SeamGroupId(triangle.x), SeamGroupId(triangle.y), SeamGroupId(triangle.z));
                var isShared = math.any(groups == other);
                if (isShared)
                {
                    shared++;
                }
                for (int i = 0; i < 3; i++)
                {
                    if (groups[i] == group || groups[i] == other)
                    {
                        continue;
                    }
                    neighbors.Add(groups[i]);
                    if (isShared && opposite.IsCreated)
                    {
                        opposite.Add(groups[i]);
                    }
                }
            }
            return shared;
        }

        readonly bool HasTriangleWithout(int vertex, int groupA, int groupB)
        {
            if (VertexHasTriangleWithout(vertex, groupA, groupB))
            {
                return true;
            }
            foreach (var partner in VertexSeamPartners.GetValuesForKey(vertex))
            {
                if (VertexHasTriangleWithout(partner, groupA, groupB))
                {
                    return true;
                }
            }
            return false;
        }

        readonly bool VertexHasTriangleWithout(int vertex, int groupA, int groupB)
        {
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                var triangle = Triangles[triangleIndex];
                var groups = new int3(SeamGroupId(triangle.x), SeamGroupId(triangle.y), SeamGroupId(triangle.z));
                if (!(math.any(groups == groupA) && math.any(groups == groupB)))
                {
                    return true;
                }
            }
            return false;
        }

        readonly bool IsValidMerge(VertexMerge merge)
        {
            var vertexA = merge.VertexAIndex;
            var vertexB = merge.VertexBIndex;
            bool versionCheck = HasValidVersion(merge);
            if (!versionCheck)
            {
                return false;
            }
            if (WillMakeContainingTriangleFlipped(merge, vertexA, vertexB))
            {
                return false;
            }
            if (WillMakeContainingTriangleFlipped(merge, vertexB, vertexA))
            {
                return false;
            }
            return !LeavesSurface(merge);
        }

        /// <summary>
        /// Whether the surface moves too far under another layer. The deviation limit alone bounds the average over all planes around a
        /// vertex, in which a single fold hides: skin came through stockings that lie a twentieth of a millimeter above it.
        /// </summary>
        readonly bool LeavesSurface(VertexMerge merge) => VertexDrift.IsCreated && !TryGetDrift(merge, out _);

        /// <summary>
        /// How far the surface around a merge is from the original one afterwards, at the vertices that move and the middle of their
        /// edges, including what earlier merges there have moved it. False when that uses up too much of the gap to the layer.
        /// </summary>
        readonly bool TryGetDrift(VertexMerge merge, out float drift)
        {
            var a = merge.VertexAIndex;
            var b = merge.VertexBIndex;
            drift = math.max(VertexDrift[a], VertexDrift[b]);
            var gap = math.min(VertexCoveredGap[a], VertexCoveredGap[b]);
            return gap >= float.MaxValue
                || (TryAddDrift(b, gap, merge, ref drift) && ((merge.Flags & VertexMergeFlags.KeepA) != 0 || TryAddDrift(a, gap, merge, ref drift)));
        }

        readonly bool TryAddDrift(int vertex, float gap, VertexMerge merge, ref float drift)
        {
            var from = VertexPositionBuffer[vertex];
            if (!TryAddDrift(from, VertexDrift[vertex], gap, merge, ref drift))
            {
                return false;
            }
            if (!TryAddDriftOfEdges(vertex, from, gap, merge, ref drift))
            {
                return false;
            }
            // The other side of a seam moves along.
            foreach (var partner in VertexSeamPartners.GetValuesForKey(vertex))
            {
                if (!TryAddDriftOfEdges(partner, from, gap, merge, ref drift))
                {
                    return false;
                }
            }
            return true;
        }

        readonly bool TryAddDriftOfEdges(int vertex, float3 from, float gap, VertexMerge merge, ref float drift)
        {
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                var triangle = Triangles[triangleIndex];
                for (int i = 0; i < 3; i++)
                {
                    var other = triangle[i];
                    // The other end may lie much closer to the layer.
                    if (other != vertex && !TryAddDrift((from + VertexPositionBuffer[other]) * 0.5f, math.max(VertexDrift[vertex], VertexDrift[other]), math.min(gap, VertexCoveredGap[other]), merge, ref drift))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        readonly bool TryAddDrift(float3 point, float before, float gap, VertexMerge merge, ref float drift)
        {
            var after = before + math.sqrt(DistanceToMergedSurface(point, merge.VertexAIndex, merge.VertexBIndex, merge.Position));
            drift = math.max(drift, after);
            return after <= gap * CoveredGapShare;
        }

        /// <summary>
        /// Squared distance of a point to the triangles around <paramref name="a"/> and <paramref name="b"/> (and their seam partners)
        /// after both have moved to <paramref name="position"/>.
        /// </summary>
        readonly float DistanceToMergedSurface(float3 point, int a, int b, float3 position)
        {
            var best = float.MaxValue;
            for (int side = 0; side < 2; side++)
            {
                var first = side == 0 ? a : b;
                best = math.min(best, DistanceToTrianglesAround(first, point, a, b, position));
                foreach (var partner in VertexSeamPartners.GetValuesForKey(first))
                {
                    best = math.min(best, DistanceToTrianglesAround(partner, point, a, b, position));
                }
            }
            return best;
        }

        readonly float DistanceToTrianglesAround(int vertex, float3 point, int a, int b, float3 position)
        {
            var nearest = float.MaxValue;
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                var triangle = Triangles[triangleIndex];
                var moved = 0;
                var corners = new float3x3();
                for (int i = 0; i < 3; i++)
                {
                    var corner = VertexPositionBuffer[triangle[i]];
                    // Seam partners are at exactly the same position.
                    if (math.all(corner == VertexPositionBuffer[a]) || math.all(corner == VertexPositionBuffer[b]))
                    {
                        corner = position;
                        moved++;
                    }
                    corners[i] = corner;
                }
                // Triangles along the edge vanish.
                if (moved == 1)
                {
                    nearest = math.min(nearest, PointTriangleDistanceSq(point, corners.c0, corners.c1, corners.c2));
                }
            }
            return nearest;
        }

        static float PointTriangleDistanceSq(float3 p, float3 a, float3 b, float3 c)
        {
            var ab = b - a;
            var ac = c - a;
            var normal = math.cross(ab, ac);
            var ap = p - a;
            var lengthSq = math.lengthsq(normal);
            if (lengthSq > 0f)
            {
                var v = math.dot(math.cross(ap, ac), normal) / lengthSq;
                var w = math.dot(math.cross(ab, ap), normal) / lengthSq;
                if (v >= 0f && w >= 0f && v + w <= 1f)
                {
                    var height = math.dot(ap, normal);
                    return height * height / lengthSq;
                }
            }
            return math.min(PointSegmentDistanceSq(p, a, b), math.min(PointSegmentDistanceSq(p, b, c), PointSegmentDistanceSq(p, c, a)));
        }

        static float PointSegmentDistanceSq(float3 p, float3 a, float3 b)
        {
            var ab = b - a;
            var lengthSq = math.lengthsq(ab);
            var t = lengthSq > 0f ? math.saturate(math.dot(p - a, ab) / lengthSq) : 0f;
            return math.distancesq(p, a + ab * t);
        }

        private readonly bool HasValidVersion(VertexMerge merge)
        {
            return merge.VertexAVersion == VertexVersions[merge.VertexAIndex] & merge.VertexBVersion == VertexVersions[merge.VertexBIndex];
        }

        readonly bool WillMakeContainingTriangleFlipped(VertexMerge merge, int vertex, int opponentVertex)
        {
            foreach (var vertexAContainingTriangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                var triangle = Triangles[vertexAContainingTriangleIndex];

                if (math.any(triangle == opponentVertex))
                {
                    continue;
                }
                int vertex1, vertex2;

                if (triangle.x == vertex)
                {
                    vertex1 = triangle.y;
                    vertex2 = triangle.z;
                }
                else if (triangle.y == vertex)
                {
                    vertex1 = triangle.z;
                    vertex2 = triangle.x;
                }
                else
                {
                    vertex1 = triangle.x;
                    vertex2 = triangle.y;
                }
                var triangleVertexPositions = new float3x3
                {
                    c0 = merge.Position,
                    c1 = VertexPositionBuffer[vertex1],
                    c2 = VertexPositionBuffer[vertex2],
                };


                var originalTriangleNormal = TriangleNormals[vertexAContainingTriangleIndex];
                var crossAfterMerge = math.cross(triangleVertexPositions.c1 - triangleVertexPositions.c0, triangleVertexPositions.c2 - triangleVertexPositions.c0);

                // Anti self-intersection: reject collapses that nearly flatten a triangle into a sliver
                // (its area shrinks toward zero). Such near degenerate triangles render as visible
                // cracks / self-intersection and produce unstable normals.
                if (Options.ConstrainOptimalPosition)
                {
                    var crossBeforeMerge = math.cross(triangleVertexPositions.c1 - VertexPositionBuffer[vertex], triangleVertexPositions.c2 - VertexPositionBuffer[vertex]);
                    const float degenerateAreaRatioSq = 1e-3f * 1e-3f;
                    if (math.lengthsq(crossAfterMerge) < math.lengthsq(crossBeforeMerge) * degenerateAreaRatioSq)
                    {
                        return true;
                    }
                }

                var triangleNormalAfterMerge = math.normalize(crossAfterMerge);
                var dot = math.dot(originalTriangleNormal, triangleNormalAfterMerge);

                if (dot < Options.MinNormalDot)
                {
                    return true;
                }
            }
            return false;
        }

        readonly bool IsDiscardedVertex(int vertex) => DiscardedVertex.IsSet(vertex);
        
        /// <summary>
        /// A vertex whose triangles have all vanished leaves its shape error to a seam partner. When a facet of a gem is gone, only its
        /// vertices know where it was: without this, every facet lost would make losing the next one cheaper.
        /// </summary>
        void HandOverShape(int vertex)
        {
            var heir = -1;
            foreach (var partner in VertexSeamPartners.GetValuesForKey(vertex))
            {
                if (!IsDiscardedVertex(partner) && VertexContainingTriangles.ContainsKey(partner) && (heir < 0 || partner < heir))
                {
                    heir = partner;
                }
            }
            if (heir < 0)
            {
                return;
            }
            var shape = VertexErrorQuadrics[vertex];
            VertexErrorQuadrics.ElementAt(heir) += shape;
            if (Options.UseAttributeAwareError && VertexAttributeErrorQuadrics.Length != 0)
            {
                VertexAttributeErrorQuadrics.ElementAt(heir) += shape.ToAttributeQuadric();
            }
            if (VertexMaxDeviation.Length != 0)
            {
                VertexMaxDeviation[heir] = math.min(VertexMaxDeviation[heir], VertexMaxDeviation[vertex]);
                VertexPlaneCounts[heir] += VertexPlaneCounts[vertex];
            }
            for (int offset = 0; offset < VertexPoseQuadrics.Length; offset += VertexPositionBuffer.Length)
            {
                VertexPoseQuadrics.ElementAt(offset + heir) += VertexPoseQuadrics[offset + vertex];
            }
            RefreshMerges(heir);
        }

        void DiscardVertex(int vertex)
        {
            if (!IsDiscardedVertex(vertex))
            {
                DiscardedVertex.Set(vertex, true);
                VertexCount--;
                VertexVersions[vertex]++;
                RemoveFromSeamGroup(vertex);
            }

        }
        void RemoveFromSeamGroup(int vertex)
        {
            if (!VertexSeamPartners.IsCreated || !VertexSeamPartners.ContainsKey(vertex))
            {
                return;
            }
            using var partners = new UnsafeList<int>(4, Allocator.Temp);
            foreach (var partner in VertexSeamPartners.GetValuesForKey(vertex))
            {
                partners.Add(partner);
            }
            foreach (var partner in partners)
            {
                VertexSeamPartners.Remove(partner, vertex);
            }
            VertexSeamPartners.Remove(vertex);
        }

        readonly bool IsDiscardedTriangle(int triangleIndex) => DiscardedTriangle.IsSet(triangleIndex);
        void DiscardTriangle(int triangleIndex)
        {
            if (!IsDiscardedTriangle(triangleIndex))
            {
                DiscardedTriangle.Set(triangleIndex, true);
                TriangleCount--;
                if (VertexPartIds.Length != 0)
                {
                    var part = VertexPartIds[Triangles[triangleIndex].x];
                    if (part >= 0)
                    {
                        PartTriangleCounts[part]--;
                    }
                }
            }

        }
        public void ApplyMerge(VertexMerge merge)
        {
            if (!VertexDrift.IsCreated)
            {
                ApplySmoothMerge(merge);
                return;
            }
            TryGetDrift(merge, out var drift);
            var versionBefore = VertexVersions[merge.VertexBIndex];
            ApplySmoothMerge(merge);
            if (VertexVersions[merge.VertexBIndex] == versionBefore)
            {
                return; // a partner could not follow
            }
            var gap = math.min(VertexCoveredGap[merge.VertexAIndex], VertexCoveredGap[merge.VertexBIndex]);
            VertexDrift[merge.VertexAIndex] = drift;
            VertexCoveredGap[merge.VertexAIndex] = gap;
            foreach (var partner in VertexSeamPartners.GetValuesForKey(merge.VertexAIndex))
            {
                VertexDrift[partner] = math.max(VertexDrift[partner], drift);
                VertexCoveredGap[partner] = math.min(VertexCoveredGap[partner], gap);
            }
        }

        void ApplySmoothMerge(VertexMerge merge)
        {
            if (VertexNormalQuadrics.Length == 0)
            {
                ApplyGroupMerge(merge);
                return;
            }
            // Partners on the other side of a UV seam that share the normal have to keep sharing it.
            using var smoothPartners = new UnsafeList<int>(4, Allocator.Temp);
            var normal = VertexNormalBuffer[merge.VertexAIndex].xyz;
            foreach (var partner in VertexSeamPartners.GetValuesForKey(merge.VertexAIndex))
            {
                if (math.dot(normal, VertexNormalBuffer[partner].xyz) >= ComputeVertexNormalQuadricsJob.SmoothDot)
                {
                    smoothPartners.Add(partner);
                }
            }
            ApplyGroupMerge(merge);
            foreach (var partner in smoothPartners)
            {
                VertexNormalQuadrics[partner] = VertexNormalQuadrics[merge.VertexAIndex];
                VertexNormalBuffer[partner] = new float4(VertexNormalBuffer[merge.VertexAIndex].xyz, VertexNormalBuffer[partner].w);
            }
        }

        void ApplyGroupMerge(VertexMerge merge)
        {
            if ((merge.Flags & VertexMergeFlags.SeamGroup) == 0)
            {
                ApplySingleMerge(merge);
                return;
            }

            // Seam group: every seam partner of B must move onto the partner of A it shares an edge with,
            // all to A's position, or nothing moves (otherwise the seam would crack open).
            var mergeFactory = MergeFactory;
            var keepA = (merge.Flags & VertexMergeFlags.KeepA) != 0;
            var lerpFactor = keepA ? 0f : ComputeLerpFactor(merge.VertexAIndex, merge.VertexBIndex, merge.Position);
            using var partnerMerges = new UnsafeList<VertexMerge>(4, Allocator.Temp);
            using var corners = new UnsafeList<int>(4, Allocator.Temp);
            foreach (var partner in VertexSeamPartners.GetValuesForKey(merge.VertexBIndex))
            {
                if (partner == merge.VertexAIndex)
                {
                    continue;
                }
                var target = mergeFactory.FindAdjacentInGroup(partner, merge.VertexAIndex);
                if (target < 0)
                {
                    if (!keepA || float.IsPositiveInfinity(mergeFactory.CarryCost(partner, merge.VertexAIndex))
                        || WillMakeContainingTriangleFlipped(new VertexMerge { Position = VertexPositionBuffer[merge.VertexAIndex] }, partner, -1))
                    {
                        return;
                    }
                    corners.Add(partner);
                    continue;
                }
                var partnerMerge = new VertexMerge
                {
                    VertexAIndex = target,
                    VertexBIndex = partner,
                    VertexAVersion = VertexVersions[target],
                    VertexBVersion = VertexVersions[partner],
                    Position = keepA ? VertexPositionBuffer[target] : merge.Position,
                    OptimalUv = keepA || VertexTexCoord0Buffer.Length == 0 ? merge.OptimalUv : math.lerp(VertexTexCoord0Buffer[target].xy, VertexTexCoord0Buffer[partner].xy, lerpFactor),
                    Cost = merge.Cost,
                    Flags = merge.Flags & VertexMergeFlags.KeepA,
                };
                if (WillMakeContainingTriangleFlipped(partnerMerge, partner, target) || WillMakeContainingTriangleFlipped(partnerMerge, target, partner))
                {
                    return;
                }
                partnerMerges.Add(partnerMerge);
            }
            using var group = new UnsafeList<int>(8, Allocator.Temp);
            if (corners.Length != 0)
            {
                group.Add(merge.VertexAIndex);
                foreach (var partner in VertexSeamPartners.GetValuesForKey(merge.VertexAIndex))
                {
                    group.Add(partner);
                }
            }
            ApplySingleMerge(merge);
            foreach (var partnerMerge in partnerMerges)
            {
                if (!IsDiscardedVertex(partnerMerge.VertexAIndex) && !IsDiscardedVertex(partnerMerge.VertexBIndex))
                {
                    ApplySingleMerge(partnerMerge);
                }
            }
            if (corners.Length != 0)
            {
                foreach (var corner in corners)
                {
                    CarryCorner(corner, merge.VertexAIndex, group);
                }
                foreach (var corner in corners)
                {
                    RefreshMerges(corner);
                }
                foreach (var member in group)
                {
                    RefreshMerges(member);
                }
            }
            if (!keepA)
            {
                // One place in every pose too, whichever triangle carried the offset.
                for (int offset = 0; VertexSwings.Length != 0 && offset < VertexPosePositions.Length; offset += VertexPositionBuffer.Length)
                {
                    foreach (var partnerMerge in partnerMerges)
                    {
                        VertexPosePositions[offset + partnerMerge.VertexAIndex] = VertexPosePositions[offset + merge.VertexAIndex];
                    }
                }
                // The merges of each vertex were recomputed before its partners had moved.
                RefreshMerges(merge.VertexAIndex);
                foreach (var partnerMerge in partnerMerges)
                {
                    RefreshMerges(partnerMerge.VertexAIndex);
                }
            }
        }

        /// <summary>
        /// Moves a corner to <paramref name="stay"/>'s place, in every pose and blend shape, and into its seam group
        /// (see <see cref="SeamCorners"/>).
        /// </summary>
        void CarryCorner(int corner, int stay, UnsafeList<int> group)
        {
            VertexPositionBuffer[corner] = VertexPositionBuffer[stay];
            for (int offset = 0; offset < VertexPosePositions.Length; offset += VertexPositionBuffer.Length)
            {
                VertexPosePositions[offset + corner] = VertexPosePositions[offset + stay];
            }
            MergeBlendWeightAndIndices(corner, stay, 1f);
            for (int shapeIndex = 0; shapeIndex < BlendShapes.Length; shapeIndex++)
            {
                var frames = BlendShapes[shapeIndex].Frames;
                for (int frameIndex = 0; frameIndex < frames.Length; frameIndex++)
                {
                    var deltaVertices = frames[frameIndex].DeltaVertices;
                    deltaVertices[corner] = deltaVertices[stay];
                }
            }
            foreach (var member in group)
            {
                if (!IsDiscardedVertex(member))
                {
                    VertexSeamPartners.Add(corner, member);
                    VertexSeamPartners.Add(member, corner);
                }
            }
        }

        void RefreshMerges(int vertex)
        {
            if (IsDiscardedVertex(vertex))
            {
                return;
            }
            VertexVersions[vertex]++;
            foreach (var opponent in VertexMergeOpponentVertices.GetValuesForKey(vertex))
            {
                if (MergeFactory.TryCreateMerge(new(vertex, opponent), VertexVersions[vertex], VertexVersions[opponent], out var merge))
                {
                    VertexMerges.Enqueue(merge);
                }
            }
        }

        void ApplySingleMerge(VertexMerge merge)
        {
            using (ProfilerMarkers.ApplyMerge.Auto())
            {

                var vertexA = merge.VertexAIndex;
                var vertexB = merge.VertexBIndex;
                int2 vertexPair = new(math.min(vertexA, vertexB), math.max(vertexA, vertexB));

                var isSmartLink = SmartLinks.Contains(vertexPair);

                var vertexAIsBorderEdge = VertexIsBorderEdgeBits.IsSet(vertexA);
                var vertexBIsBorderEdge = VertexIsBorderEdgeBits.IsSet(vertexB);

                var containsBorderEdge = vertexAIsBorderEdge | vertexBIsBorderEdge;

                var preservedVertexPredicator = PreservedVertexPredicator;

                var keepA = (merge.Flags & VertexMergeFlags.KeepA) != 0;

                var shouldPreserveVertexA = keepA || preservedVertexPredicator.IsPreserved(vertexA);

                var shouldPreserveVertexB = !keepA && preservedVertexPredicator.IsPreserved(vertexB);

                if (shouldPreserveVertexB)
                {
                    (vertexA, vertexB) = (vertexB, vertexA);
                }

                // Where the merged vertex sits between A and B (0 = at A), before A's position is overwritten.
                var poseLerpFactor = (shouldPreserveVertexA | shouldPreserveVertexB) ? 0f : ComputeLerpFactor(vertexA, vertexB, merge.Position);

                var poseOffset = VertexPosePositions.Length == 0 || (shouldPreserveVertexA | shouldPreserveVertexB) ? default
                    : PoseOffset.Create(VertexPositionBuffer, Triangles, VertexContainingTriangles, vertexA, vertexB, poseLerpFactor, merge.Position, VertexSwings);

                if (!(shouldPreserveVertexA | shouldPreserveVertexB))
                {
                    MergeVertexAttributeData(vertexA, vertexB, merge.Position);

                    // Attribute aware solve already produced the UV that minimizes texture distortion;
                    // use it instead of the linear/barycentric blend.
                    if (Options.UseAttributeAwareError && Options.UvErrorWeight > 0f && VertexTexCoord0Buffer.Length != 0)
                    {
                        var mergedTexCoord0 = VertexTexCoord0Buffer[vertexA];
                        mergedTexCoord0.xy = merge.OptimalUv;
                        VertexTexCoord0Buffer[vertexA] = mergedTexCoord0;
                    }
                }

                VertexIsBorderEdgeBits.Set(vertexA, containsBorderEdge);
                VertexIsBorderEdgeBits.Set(vertexB, containsBorderEdge);



                VertexErrorQuadrics.ElementAt(vertexA) += VertexErrorQuadrics[vertexB];
                if (VertexNormalQuadrics.Length != 0)
                {
                    var normalQuadric = VertexNormalQuadrics[vertexA] + VertexNormalQuadrics[vertexB];
                    VertexNormalQuadrics[vertexA] = normalQuadric;
                    var normal = VertexNormalBuffer[vertexA];
                    normal.xyz = normalQuadric.BestNormal(VertexPositionBuffer[vertexA], normal.xyz);
                    VertexNormalBuffer[vertexA] = normal;
                }
                if (VertexMaxDeviation.Length != 0)
                {
                    VertexMaxDeviation[vertexA] = math.min(VertexMaxDeviation[vertexA], VertexMaxDeviation[vertexB]);
                    VertexPlaneCounts[vertexA] += VertexPlaneCounts[vertexB];
                }
                if (VertexSwings.Length != 0)
                {
                    VertexSwings[vertexA] |= VertexSwings[vertexB];
                }
                if (VertexStrandGuards.Length != 0)
                {
                    VertexStrandGuards[vertexA] |= VertexStrandGuards[vertexB];
                }
                if (VertexPoseQuadrics.Length != 0)
                {
                    var vertexCount = VertexPositionBuffer.Length;
                    for (int offset = 0; offset < VertexPoseQuadrics.Length; offset += vertexCount)
                    {
                        VertexPoseQuadrics.ElementAt(offset + vertexA) += VertexPoseQuadrics[offset + vertexB];
                        VertexPosePositions[offset + vertexA] = math.lerp(VertexPosePositions[offset + vertexA], VertexPosePositions[offset + vertexB], poseLerpFactor) + poseOffset.InPose(VertexPosePositions, offset);
                    }
                }
                if (Options.UseAttributeAwareError && VertexAttributeErrorQuadrics.Length != 0)
                {
                    VertexAttributeErrorQuadrics.ElementAt(vertexA) += VertexAttributeErrorQuadrics[vertexB];
                }

                VertexVersions.ElementAt(vertexA)++;

                using var nonReferencedVertices = new UnsafeList<int>(16, Allocator.Temp);

                using var vertexBContainingTriangles = new UnsafeList<int>(16, Allocator.Temp);
                foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertexB))
                {
                    vertexBContainingTriangles.Add(triangleIndex);
                }

                VertexContainingTriangles.Remove(vertexB);
                nonReferencedVertices.Add(vertexB);
                if (VertexMergedInto.IsCreated)
                {
                    VertexMergedInto[vertexB] = vertexA;
                }

                // Replace reference to vertexB in triangles to vertexA.
                using (ProfilerMarkers.ResolveMergedVertexReferences.Auto())
                {
                    using var discardingTriangles = new UnsafeList<int>(vertexBContainingTriangles.Length, Allocator.Temp);
                    using (ProfilerMarkers.CollectMergedVertexContainingTriangles.Auto())
                    {
                        foreach (var triangleIndex in vertexBContainingTriangles)
                        {
                            ref var triangleVertices = ref GetTriangleVertices(triangleIndex);


                            // Replace vertexB in triangle to vertexA.
                            if (math.any(triangleVertices == vertexA))
                            {
                                // Triangle vertices (a, b, ?) => (a, a, ?)
                                // The triangle has only 2 vertices... discarding it
                                discardingTriangles.Add(triangleIndex);
                            }
                            else
                            {
                                // Triangle vertices (b, ?, ?) => (a, ?, ?)
                                triangleVertices = math.select(triangleVertices, vertexA, triangleVertices == vertexB);
                                VertexContainingTriangles.Add(vertexA, triangleIndex);
                            }
                        }
                    }


                    foreach (var triangleIndex in discardingTriangles)
                    {
                        // Discard vertex which doesn't belong to any triangle.

                        // We need to collect them to discardingTriangles temporary
                        // because the vertex potentially gets new belonging triangle
                        // while iterating.
                        var triangleVertices = GetTriangleVertices(triangleIndex);
                        for (int i = 0; i < 3; i++)
                        {
                            var vertex = triangleVertices[i];
                            if (vertex == vertexB)
                            {
                                continue;
                            }
                            VertexContainingTriangles.Remove(vertex, triangleIndex);
                            if (!VertexContainingTriangles.ContainsKey(vertex))
                            {

                                nonReferencedVertices.Add(vertex);
                            }
                        }
                        DiscardTriangle(triangleIndex);
                    }
                }


                // Replace all reference to vertexB in merge opponents lookup.
                // Also, we need to recompute merges.

                if (!nonReferencedVertices.Contains(vertexA))
                {
                    using (ProfilerMarkers.RecomputeMerges.Auto())
                    {
                        foreach (var vertexAOpponentVertex in VertexMergeOpponentVertices.GetValuesForKey(vertexA))
                        {
                            if (MergeFactory.TryCreateMerge(new(vertexA, vertexAOpponentVertex), VertexVersions[vertexA], VertexVersions[vertexAOpponentVertex], out var newMerge))
                            {
                                VertexMerges.Enqueue(newMerge);
                            }

                        }

                        // Recompute merge with vertexB since it was merged into vertexA
                        {
                            using var vertexBOpponentVertices = new UnsafeList<int>(16, Allocator.Temp);
                            foreach (var vertexBOpponentVertex in VertexMergeOpponentVertices.GetValuesForKey(vertexB))
                            {
                                vertexBOpponentVertices.Add(vertexBOpponentVertex);
                            }
                            foreach (var vertexBOpponentVertex in vertexBOpponentVertices)
                            {
                                if (vertexBOpponentVertex == vertexA)
                                {
                                    continue;
                                }

                                foreach (var vertexAOpponentVertex in VertexMergeOpponentVertices.GetValuesForKey(vertexA))
                                {
                                    if (vertexBOpponentVertex == vertexAOpponentVertex)
                                    {
                                        goto NextVertexBOpponent;
                                    }
                                }

                                if (MergeFactory.TryCreateMerge(new(vertexA, vertexBOpponentVertex), VertexVersions[vertexA], VertexVersions[vertexBOpponentVertex], out var newMerge))
                                {
                                    VertexMerges.Enqueue(newMerge);
                                    VertexMergeOpponentVertices.Add(vertexA, vertexBOpponentVertex);
                                    VertexMergeOpponentVertices.Add(vertexBOpponentVertex, vertexA);
                                }
                            NextVertexBOpponent:;
                            }
                        }
                    }

                }
                using (ProfilerMarkers.DiscardNonReferencedVertices.Auto())
                {

                    foreach (var nonReferencedVertex in nonReferencedVertices)
                    {
                        if (IsDiscardedVertex(nonReferencedVertex))
                        {
                            continue;
                        }
                        using var opponentVertices = new UnsafeList<int>(16, Allocator.Temp);
                        foreach (var opponentVertex in VertexMergeOpponentVertices.GetValuesForKey(nonReferencedVertex))
                        {
                            opponentVertices.Add(opponentVertex);
                        }
                        VertexMergeOpponentVertices.Remove(nonReferencedVertex);
                        foreach (var opponentVertex in opponentVertices)
                        {

                            VertexMergeOpponentVertices.Remove(opponentVertex, nonReferencedVertex);
                        }
                        if (SeamCornerMode != 0 && nonReferencedVertex != vertexB)
                        {
                            HandOverShape(nonReferencedVertex);
                        }
                        DiscardVertex(nonReferencedVertex);
                    }
                }
            }
        }
        readonly ref int3 GetTriangleVertices(int triangleIndex)
        {
            return ref Triangles.ElementAt(triangleIndex);
        }
        void MergeVertexAttributeData(int vertexA, int vertexB, float3 mergePosition)
        {
            using (ProfilerMarkers.MergeVertexAttributeData.Auto())
            {
                if (Options.UseBarycentricCoordinateInterpolation)
                {

                    foreach (var vertexAContainingTriangleIndex in VertexContainingTriangles.GetValuesForKey(vertexA))
                    {
                        var triangle = Triangles[vertexAContainingTriangleIndex];
                        if (math.any(triangle == vertexB))
                        {
                            float3x3 triangleVertexPositions = new()
                            {
                                c0 = VertexPositionBuffer[triangle.x],
                                c1 = VertexPositionBuffer[triangle.y],
                                c2 = VertexPositionBuffer[triangle.z],
                            };


                            float lerpFactor = ComputeLerpFactor(vertexA, vertexB, mergePosition);
                            var barycentricCoordinate = ComputeBarycentricCoordinate(triangleVertexPositions, mergePosition);


                            VertexPositionBuffer[vertexA] = mergePosition;
                            MergeNormalVertexAttribute(VertexNormalBuffer, triangle, vertexA, barycentricCoordinate);
                            MergeNormalVertexAttribute(VertexTangentBuffer, triangle, vertexA, barycentricCoordinate);

                            MergeVectorVertexAttribute(VertexColorBuffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord0Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord1Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord2Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord3Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord4Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord5Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord6Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord7Buffer, triangle, vertexA, barycentricCoordinate);


                            MergeBlendWeightAndIndices(vertexA, vertexB, lerpFactor);

                            MergeBlendShapes(triangle, vertexA, barycentricCoordinate);
                            return;
                        }
                    }
                }
                else
                {
                    float lerpFactor = ComputeLerpFactor(vertexA, vertexB, mergePosition);

                    VertexPositionBuffer[vertexA] = mergePosition;

                    MergeNormalVertexAttribute(VertexNormalBuffer, vertexA, vertexB, lerpFactor);
                    MergeNormalVertexAttribute(VertexTangentBuffer, vertexA, vertexB, lerpFactor);

                    MergeVectorVertexAttribute(VertexColorBuffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord0Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord1Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord2Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord3Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord4Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord5Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord6Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord7Buffer, vertexA, vertexB, lerpFactor);

                    MergeBlendWeightAndIndices(vertexA, vertexB, lerpFactor);

                    MergeBlendShapes(vertexA, vertexB, lerpFactor);
                }
            }



        }
        readonly float ComputeLerpFactor(int vertexA, int vertexB, float3 mergePosition)
        {
            var a = VertexPositionBuffer[vertexA];
            var b = VertexPositionBuffer[vertexB];
            var c = mergePosition;
            var ab = b - a;
            var ac = c - a;
            return math.saturate(math.dot(ab, ac) / math.lengthsq(ab));
        }

        readonly float3 ComputeBarycentricCoordinate(float3x3 triangleVertexPositions, float3 position)
        {
            var AB = triangleVertexPositions.c1 - triangleVertexPositions.c0;
            var AC = triangleVertexPositions.c2 - triangleVertexPositions.c0;
            var AP = position - triangleVertexPositions.c0;

            var dotABAB = math.dot(AB, AB);
            var dotABAC = math.dot(AB, AC);
            var dotACAC = math.dot(AC, AC);
            var dotAPAB = math.dot(AP, AB);
            var dotAPAC = math.dot(AP, AC);
            var denom = dotABAB * dotACAC - dotABAC * dotABAC;

            // Make sure the denominator is not too small to cause math problems
            const float DenomEpilson = 0.00000001f;
            if (math.abs(denom) < DenomEpilson)
            {
                denom = DenomEpilson;
            }

            var y = (dotACAC * dotAPAB - dotABAC * dotAPAC) / denom;
            var z = (dotABAB * dotAPAC - dotABAC * dotAPAB) / denom;
            var x = 1 - y - z;
            return new(x, y, z);
        }

        static void MergeVectorVertexAttribute(Span<float4> vertexAttributeData, int vertexA, int vertexB, float lerpFactor)
        {
            if (!vertexAttributeData.IsEmpty)
            {
                vertexAttributeData[vertexA] = math.lerp(vertexAttributeData[vertexA], vertexAttributeData[vertexB], lerpFactor);
            }
        }
        static void MergeVectorVertexAttribute(Span<float4> vertexAttributeData, int3 triangle, int destinationVertex, float3 barycentricCoordinate)
        {
            if (!vertexAttributeData.IsEmpty)
            {
                vertexAttributeData[destinationVertex] = vertexAttributeData[triangle.x] * barycentricCoordinate.x + vertexAttributeData[triangle.y] * barycentricCoordinate.y + vertexAttributeData[triangle.z] * barycentricCoordinate.z;
            }
        }
        static void MergeNormalVertexAttribute(Span<float4> vertexAttributeData, int vertexA, int vertexB, float lerpFactor)
        {
            if (!vertexAttributeData.IsEmpty)
            {
                vertexAttributeData[vertexA].xyz = math.normalizesafe(math.lerp(vertexAttributeData[vertexA].xyz, vertexAttributeData[vertexB].xyz, lerpFactor));
            }
        }
        static void MergeNormalVertexAttribute(Span<float4> vertexAttributeData, int3 triangle, int destinationVertex, float3 barycentricCoordinate)
        {
            if (!vertexAttributeData.IsEmpty)
            {
                vertexAttributeData[destinationVertex].xyz = math.normalizesafe(vertexAttributeData[triangle.x].xyz * barycentricCoordinate.x + vertexAttributeData[triangle.y].xyz * barycentricCoordinate.y + vertexAttributeData[triangle.z].xyz * barycentricCoordinate.z);
            }
        }

        void MergeBlendShapes(int vertexA, int vertexB, float lerpFactor)
        {
            for (int shapeIndex = 0; shapeIndex < BlendShapes.Length; shapeIndex++)
            {
                var frames = BlendShapes[shapeIndex].Frames;
                for (int frameIndex = 0; frameIndex < frames.Length; frameIndex++)
                {
                    var frame = frames[frameIndex];
                    var deltaVertices = frame.DeltaVertices;
                    var deltaNormals = frame.DeltaNormals;
                    var deltaTangents = frame.DeltaTangents;
                    deltaVertices[vertexA] = math.lerp(deltaVertices[vertexA], deltaVertices[vertexB], lerpFactor);


                    // Blend shape normals/tangents are deltas, not unit vectors: interpolate without normalizing.
                    deltaNormals[vertexA] = math.lerp(deltaNormals[vertexA], deltaNormals[vertexB], lerpFactor);

                    deltaTangents[vertexA] = math.lerp(deltaTangents[vertexA], deltaTangents[vertexB], lerpFactor);
                }
            }
        }


        void MergeBlendShapes(int3 triangle, int destinationVertex, float3 barycentricCoordinate)
        {
            for (int shapeIndex = 0; shapeIndex < BlendShapes.Length; shapeIndex++)
            {
                var frames = BlendShapes[shapeIndex].Frames;
                for (int frameIndex = 0; frameIndex < frames.Length; frameIndex++)
                {
                    var frame = frames[frameIndex];
                    var deltaVertices = frame.DeltaVertices;
                    var deltaNormals = frame.DeltaNormals;
                    var deltaTangents = frame.DeltaTangents;
                    deltaVertices[destinationVertex] = deltaVertices[triangle.x] * barycentricCoordinate.x + deltaVertices[triangle.y] * barycentricCoordinate.y + deltaVertices[triangle.z] * barycentricCoordinate.z;
                    deltaNormals[destinationVertex] = deltaNormals[triangle.x] * barycentricCoordinate.x + deltaNormals[triangle.y] * barycentricCoordinate.y + deltaNormals[triangle.z] * barycentricCoordinate.z;
                    deltaTangents[destinationVertex] = deltaTangents[triangle.x] * barycentricCoordinate.x + deltaTangents[triangle.y] * barycentricCoordinate.y + deltaTangents[triangle.z] * barycentricCoordinate.z;


                }
            }
        }

        [SkipLocalsInit]
        private void MergeBlendWeightAndIndices(int vertexA, int vertexB, float lerpFactor)
        {
            if (VertexBlendWeightBuffer.Length != 0 && VertexBlendIndicesBuffer.Length != 0)
            {
                var vertexBlendWeights = VertexBlendWeightBuffer.AsSpan();
                var vertexBlendIndices = VertexBlendIndicesBuffer.AsSpan();

                var dimension = VertexBlendIndicesBuffer.Length / VertexPositionBuffer.Length;

                Span<float> blendWeightsAB = stackalloc float[dimension * 2];
                Span<uint> blendIndicesAB = stackalloc uint[dimension * 2];

                var blendWeightsA = blendWeightsAB[..dimension];
                vertexBlendWeights.Slice(vertexA * dimension, dimension).CopyTo(blendWeightsA);
                var blendWeightsB = blendWeightsAB.Slice(dimension, dimension);
                vertexBlendWeights.Slice(vertexB * dimension, dimension).CopyTo(blendWeightsB);

                var blendIndicesA = blendIndicesAB[..dimension];
                vertexBlendIndices.Slice(vertexA * dimension, dimension).CopyTo(blendIndicesA);
                var blendIndicesB = blendIndicesAB.Slice(dimension, dimension);
                vertexBlendIndices.Slice(vertexB * dimension, dimension).CopyTo(blendIndicesB);

                foreach (ref var weightA in blendWeightsA)
                {
                    weightA *= 1 - lerpFactor;
                }
                foreach (ref var weightB in blendWeightsB)
                {
                    weightB *= lerpFactor;
                }

                for (int a = 0; a < blendIndicesA.Length; a++)
                {
                    var indexA = blendIndicesA[a];

                    for (int b = 0; b < blendIndicesB.Length; b++)
                    {
                        var indexB = blendIndicesB[b];

                        if (indexA == indexB)
                        {
                            ref var weightB = ref blendWeightsB[b];

                            blendWeightsA[a] += weightB;
                            weightB = float.NegativeInfinity;

                            break;
                        }
                    }
                }

                var mergedBlendWeights = vertexBlendWeights.Slice(vertexA * dimension, dimension);
                var mergedBlendIndices = vertexBlendIndices.Slice(vertexA * dimension, dimension);

                for (int mergedBlendWeightIndex = 0; mergedBlendWeightIndex < dimension; mergedBlendWeightIndex++)
                {
                    var maxBlendWeightIndex = 0;
                    var maxBlendWeight = blendWeightsAB[maxBlendWeightIndex];
                    for (int i = 1; i < blendWeightsAB.Length; i++)
                    {
                        var blendWeight = blendWeightsAB[i];

                        if (blendWeight > maxBlendWeight)
                        {
                            maxBlendWeight = blendWeight;
                            maxBlendWeightIndex = i;
                        }
                    }
                    mergedBlendWeights[mergedBlendWeightIndex] = maxBlendWeight;
                    mergedBlendIndices[mergedBlendWeightIndex] = blendIndicesAB[maxBlendWeightIndex];

                    blendWeightsAB[maxBlendWeightIndex] = float.NegativeInfinity;
                }

                var mergedBlendWeightSum = 0f;
                foreach (var weight in mergedBlendWeights)
                {
                    mergedBlendWeightSum += weight;
                }

                var mergedBlendWeightNormalizer = math.rcp(mergedBlendWeightSum);

                foreach (ref var weight in mergedBlendWeights)
                {
                    weight *= mergedBlendWeightNormalizer;
                }
            }
        }
    }


    struct PreservedVertexPredicator
    {
        public NativeArray<uint> VertexBlendIndicesBuffer;
        public NativeBitArray VertexIsBorderEdgeBits;
        public NativeBitArray VertexIsUVSeamBits;
        public NativeBitArray PreserveBorderEdgesBoneIndices;
        public int VertexBoneCount;
        public bool PreserveBorderEdges;
        public bool PreserveUVSeams;
        public NativeParallelMultiHashMap<int, int> VertexSeamPartners;
        public readonly bool IsPreserved(int vertexIndex)
        {
            // UV seam vertices are duplicated at texture seams; collapsing across them smears the texture.
            if (PreserveUVSeams && VertexIsUVSeamBits.Length != 0 && VertexIsUVSeamBits.IsSet(vertexIndex))
            {
                return true;
            }
            var isBorder = VertexIsBorderEdgeBits.IsSet(vertexIndex);
            if (isBorder && PreserveBorderEdges)
            {
                return true;
            }
            if (VertexBlendIndicesBuffer.Length > 0 && PreserveBorderEdgesBoneIndices.Length > 0 && VertexBoneCount > 0)
            {
                // Per bone preservation (hands and fingers by default) keeps every vertex mainly driven by a listed bone:
                // fingers look round in the rest pose even when simplified, but turn into polygons once they curl.
                // Blend indices are sorted by weight, so the first one is the dominant bone.
                var dominantBone = (int)VertexBlendIndicesBuffer[vertexIndex * VertexBoneCount];
                if (dominantBone < PreserveBorderEdgesBoneIndices.Length && PreserveBorderEdgesBoneIndices.IsSet(dominantBone))
                {
                    return true;
                }
            }
            // It also covers border and seam vertices touched by a listed bone, as it did when seams counted as borders.
            if (isBorder || (VertexSeamPartners.IsCreated && VertexSeamPartners.ContainsKey(vertexIndex)))
            {
                if (VertexBlendIndicesBuffer.Length > 0 && PreserveBorderEdgesBoneIndices.Length > 0)
                {
                    var vertexBlendIndices = VertexBlendIndicesBuffer.GetSubArray(vertexIndex * VertexBoneCount, VertexBoneCount);
                    for (int i = 0; i < vertexBlendIndices.Length; i++)
                    {
                        if (vertexBlendIndices[i] < PreserveBorderEdgesBoneIndices.Length && PreserveBorderEdgesBoneIndices.IsSet((int)vertexBlendIndices[i]))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }
    }
}


