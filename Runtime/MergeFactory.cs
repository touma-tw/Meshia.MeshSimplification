using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using Unity.Profiling;
namespace Touma.MeshSimplification
{
    struct MergeFactory
    {
        public NativeArray<float3> VertexPositionBuffer;
        public NativeArray<uint> VertexBlendIndicesBuffer;
        public NativeArray<ErrorQuadric> VertexErrorQuadrics;
        public NativeArray<AttributeErrorQuadric> VertexAttributeErrorQuadrics;
        public NativeArray<float4> VertexTexCoord0Buffer;
        public NativeArray<float4> VertexNormalBuffer;
        /// <summary>Empty unless shading is preserved.</summary>
        public NativeArray<NormalQuadric> VertexNormalQuadrics;
        public float NormalErrorWeight;
        /// <summary>See <see cref="HairStrands.MoveSeams"/>.</summary>
        public bool MoveSeams;
        /// <summary>See <see cref="SeamCorners.Mode"/>.</summary>
        public int SeamCornerMode;
        /// <summary>See <see cref="VertexConstraints.SwingingVertices"/>; empty when unused.</summary>
        public NativeArray<bool> VertexSwings;
        public NativeParallelMultiHashMap<int, int> VertexContainingTriangles;
        public NativeBitArray VertexIsBorderEdgeBits;
        public NativeBitArray VertexIsUVSeamBits;
        public NativeBitArray PreserveBorderEdgesBoneIndices;
        public NativeArray<float3> TriangleNormals;
        /// <summary>
        /// Per vertex bit mask of the sub meshes (materials) the vertex belongs to.
        /// Empty when sub mesh boundary preservation is disabled.
        /// </summary>
        public NativeArray<uint> VertexContainingSubMeshIndices;
        public bool PreserveBorderEdges;
        public bool PreserveSurfaceCurvature;
        public bool PreserveSubMeshBoundaries;
        public bool PreserveUVSeams;
        public bool ConstrainOptimalPosition;
        public float MaxCollapseDisplacementFactor;
        public bool UseAttributeAwareError;
        public float UvErrorWeight;
        /// <summary>
        /// Vertices at exactly the same position (split by UV seams, hard normals...). See <see cref="CollectSeamPartnersJob"/>.
        /// </summary>
        public NativeParallelMultiHashMap<int, int> VertexSeamPartners;
        public NativeArray<int3> Triangles;
        /// <summary>
        /// Per vertex deviation limit (mesh units) and the number of planes accumulated in its quadric. Empty when unused.
        /// </summary>
        public NativeArray<float> VertexMaxDeviation;
        public NativeArray<int> VertexPlaneCounts;
        /// <summary>
        /// Posed positions and quadrics, pose-major. Empty when no poses were supplied.
        /// </summary>
        public NativeArray<float3> VertexPosePositions;
        public NativeArray<ErrorQuadric> VertexPoseQuadrics;

        PreservedVertexPredicator PreservedVertexPredicator => new()
        {
            VertexBlendIndicesBuffer = VertexBlendIndicesBuffer,
            VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
            VertexIsUVSeamBits = VertexIsUVSeamBits,
            PreserveBorderEdgesBoneIndices = PreserveBorderEdgesBoneIndices,
            VertexBoneCount = VertexBlendIndicesBuffer.Length / VertexPositionBuffer.Length,
            PreserveBorderEdges = PreserveBorderEdges,
            PreserveUVSeams = PreserveUVSeams,
            VertexSeamPartners = VertexSeamPartners,
        };

        [BurstCompile]
        static class ProfilerMarkers
        {
            public static readonly ProfilerMarker TryComputeMerge = new(nameof(TryComputeMerge));
            public static readonly ProfilerMarker ComputeCurvatureError = new(nameof(ComputeCurvatureError));
        }

        /// <summary>
        /// Computes the best merge of the given edge, keeping seam groups welded:
        /// vertices without seam partners merge freely to the optimal position; a seam vertex only moves onto a
        /// neighbor when every one of its seam partners can move onto a partner of that neighbor along an edge,
        /// so both sides of the seam stay together and the surface never cracks.
        /// </summary>
        public bool TryCreateMerge(int2 vertices, int versionX, int versionY, out VertexMerge merge)
        {
            merge = default;
            var x = vertices.x;
            var y = vertices.y;
            var seamX = IsSeamVertex(x);
            var seamY = IsSeamVertex(y);

            if (!seamX && !seamY)
            {
                if (!TryComputeMerge(vertices, out var position, out var optimalUv, out var cost))
                {
                    return false;
                }
                if (ExceedsDeviationLimit(x, y, position))
                {
                    return false;
                }
                cost += PoseError(x, y, position) + ShadingError(x, y, position);
                if (VertexNormalQuadrics.Length != 0)
                {
                    // The position above only suits the shape: staying at an endpoint can be better for the normals.
                    TryEndpoint(x, y, ref position, ref optimalUv, ref cost);
                    TryEndpoint(y, x, ref position, ref optimalUv, ref cost);
                }
                merge = new VertexMerge
                {
                    VertexAIndex = x,
                    VertexBIndex = y,
                    VertexAVersion = versionX,
                    VertexBVersion = versionY,
                    Position = position,
                    OptimalUv = optimalUv,
                    Cost = cost,
                };
                return true;
            }

            if (PreserveSubMeshBoundaries
                && VertexContainingSubMeshIndices.Length != 0
                && VertexContainingSubMeshIndices[x] != VertexContainingSubMeshIndices[y])
            {
                return false;
            }

            var preservedVertexPredicator = PreservedVertexPredicator;
            var costXOntoY = preservedVertexPredicator.IsPreserved(x) ? float.PositiveInfinity : GroupCollapseCost(x, y);
            var costYOntoX = preservedVertexPredicator.IsPreserved(y) ? float.PositiveInfinity : GroupCollapseCost(y, x);
            if (float.IsPositiveInfinity(costXOntoY) && float.IsPositiveInfinity(costYOntoX))
            {
                return false;
            }

            if (ExceedsDeviationLimit(x, y, VertexPositionBuffer[x]))
            {
                costYOntoX = float.PositiveInfinity;
            }
            if (ExceedsDeviationLimit(x, y, VertexPositionBuffer[y]))
            {
                costXOntoY = float.PositiveInfinity;
            }
            if (float.IsPositiveInfinity(costXOntoY) && float.IsPositiveInfinity(costYOntoX))
            {
                return false;
            }

            if (MoveSeams && TryCreateSeamMove(x, y, versionX, versionY, math.min(costXOntoY, costYOntoX), out merge))
            {
                return true;
            }

            int stay, move, stayVersion, moveVersion;
            float groupCost;
            if (costYOntoX <= costXOntoY)
            {
                (stay, move, stayVersion, moveVersion, groupCost) = (x, y, versionX, versionY, costYOntoX);
            }
            else
            {
                (stay, move, stayVersion, moveVersion, groupCost) = (y, x, versionY, versionX, costXOntoY);
            }

            merge = new VertexMerge
            {
                VertexAIndex = stay,
                VertexBIndex = move,
                VertexAVersion = stayVersion,
                VertexBVersion = moveVersion,
                Position = VertexPositionBuffer[stay],
                OptimalUv = VertexTexCoord0Buffer.Length != 0 ? VertexTexCoord0Buffer[stay].xy : float2.zero,
                Cost = groupCost + CurvatureError(vertices),
                Flags = VertexMergeFlags.KeepA | (IsSeamVertex(move) ? VertexMergeFlags.SeamGroup : 0),
            };
            return true;
        }

        void TryEndpoint(int move, int stay, ref float3 position, ref float2 uv, ref float cost)
        {
            if (PreservedVertexPredicator.IsPreserved(move))
            {
                return;
            }
            var endpointCost = PairCost(move, stay) + CurvatureError(new int2(move, stay));
            if (endpointCost < cost && !ExceedsDeviationLimit(move, stay, VertexPositionBuffer[stay]))
            {
                cost = endpointCost;
                position = VertexPositionBuffer[stay];
                uv = VertexTexCoord0Buffer.Length != 0 ? VertexTexCoord0Buffer[stay].xy : float2.zero;
            }
        }

        /// <summary>
        /// Merges two seam groups that pair up one to one at the position that suits all pairs best, when that is
        /// cheaper than <paramref name="limit"/>.
        /// </summary>
        bool TryCreateSeamMove(int x, int y, int versionX, int versionY, float limit, out VertexMerge merge)
        {
            merge = default;
            var pairs = new FixedList512Bytes<int2>();
            pairs.Add(new int2(x, y));
            foreach (var partner in VertexSeamPartners.GetValuesForKey(x))
            {
                var target = partner == y ? -1 : FindAdjacentInGroup(partner, y);
                if (target < 0 || pairs.Length == pairs.Capacity)
                {
                    return false;
                }
                foreach (var pair in pairs)
                {
                    if (pair.y == target)
                    {
                        return false;
                    }
                }
                pairs.Add(new int2(partner, target));
            }
            var partnersOfY = 0;
            foreach (var _ in VertexSeamPartners.GetValuesForKey(y))
            {
                partnersOfY++;
            }
            if (partnersOfY != pairs.Length - 1)
            {
                return false;
            }

            var preserved = PreservedVertexPredicator;
            var quadric = new ErrorQuadric();
            foreach (var pair in pairs)
            {
                if (preserved.IsPreserved(pair.x) || preserved.IsPreserved(pair.y))
                {
                    return false;
                }
                quadric += VertexErrorQuadrics[pair.x] + VertexErrorQuadrics[pair.y];
            }
            var positionX = VertexPositionBuffer[x];
            var positionY = VertexPositionBuffer[y];
            var middle = (positionX + positionY) * 0.5f;
            var position = quadric.SolveNear(middle);
            var length = math.distance(positionX, positionY);
            if (!math.all(math.isfinite(position)) || math.distance(position, middle) > length)
            {
                return false;
            }
            var t = LerpFactor(x, y, position);
            var useUv = UseAttributeAwareError && UvErrorWeight > 0f && VertexAttributeErrorQuadrics.Length != 0;
            var hasUv = VertexTexCoord0Buffer.Length != 0;
            var poseOffset = PoseOffset.Create(VertexPositionBuffer, Triangles, VertexContainingTriangles, x, y, t, position, VertexSwings);
            var cost = 0f;
            foreach (var pair in pairs)
            {
                if (useUv)
                {
                    var uv = hasUv ? math.lerp(VertexTexCoord0Buffer[pair.x].xy, VertexTexCoord0Buffer[pair.y].xy, t) : float2.zero;
                    cost += (VertexAttributeErrorQuadrics[pair.x] + VertexAttributeErrorQuadrics[pair.y]).ComputeError(position, uv * UvErrorWeight);
                }
                else
                {
                    cost += (VertexErrorQuadrics[pair.x] + VertexErrorQuadrics[pair.y]).ComputeError(position);
                }
                cost += PoseError(pair.x, pair.y, t, poseOffset) + ShadingError(pair.x, pair.y, position);
                if (ExceedsDeviationLimit(pair.x, pair.y, position))
                {
                    return false;
                }
            }
            if (!(cost < limit))
            {
                return false;
            }
            merge = new VertexMerge
            {
                VertexAIndex = x,
                VertexBIndex = y,
                VertexAVersion = versionX,
                VertexBVersion = versionY,
                Position = position,
                OptimalUv = hasUv ? math.lerp(VertexTexCoord0Buffer[x].xy, VertexTexCoord0Buffer[y].xy, t) : float2.zero,
                Cost = cost + CurvatureError(new int2(x, y)),
                Flags = VertexMergeFlags.SeamGroup,
            };
            return true;
        }

        /// <summary>
        /// Whether merging <paramref name="a"/> and <paramref name="b"/> at <paramref name="position"/> deviates from the
        /// original surface more than either vertex allows (RMS distance to the planes accumulated in their quadrics).
        /// </summary>
        readonly bool ExceedsDeviationLimit(int a, int b, float3 position)
        {
            if (VertexMaxDeviation.Length == 0)
            {
                return false;
            }
            var limit = math.min(VertexMaxDeviation[a], VertexMaxDeviation[b]);
            if (limit >= float.MaxValue)
            {
                return false;
            }
            var error = math.max((VertexErrorQuadrics[a] + VertexErrorQuadrics[b]).ComputeError(position), 0f);
            var planes = math.max(VertexPlaneCounts[a] + VertexPlaneCounts[b], 1);
            return error / planes > limit * limit;
        }

        static float LerpFactorOf(float3 a, float3 b, float3 position)
        {
            var ab = b - a;
            var lengthSq = math.lengthsq(ab);
            return lengthSq > 0f ? math.saturate(math.dot(position - a, ab) / lengthSq) : 0f;
        }

        readonly float LerpFactor(int a, int b, float3 position) => LerpFactorOf(VertexPositionBuffer[a], VertexPositionBuffer[b], position);

        /// <summary>
        /// Error of the merge in the sample poses: the merged vertex sits between the posed positions of the endpoints
        /// (at <paramref name="t"/> from <paramref name="a"/> to <paramref name="b"/>) and is measured against both endpoints' posed quadrics.
        /// </summary>
        readonly float PoseError(int a, int b, float3 position)
        {
            if (VertexPoseQuadrics.Length == 0)
            {
                return 0f;
            }
            var t = LerpFactor(a, b, position);
            return PoseError(a, b, t, PoseOffset.Create(VertexPositionBuffer, Triangles, VertexContainingTriangles, a, b, t, position, VertexSwings));
        }

        readonly float PoseError(int a, int b, float t, PoseOffset poseOffset = default)
        {
            var vertexCount = VertexPositionBuffer.Length;
            if (VertexPoseQuadrics.Length == 0 || vertexCount == 0)
            {
                return 0f;
            }
            var poseCount = VertexPoseQuadrics.Length / vertexCount;
            var error = 0f;
            for (int pose = 0; pose < poseCount; pose++)
            {
                var offset = pose * vertexCount;
                var position = math.lerp(VertexPosePositions[offset + a], VertexPosePositions[offset + b], t) + poseOffset.InPose(VertexPosePositions, offset);
                error += math.max((VertexPoseQuadrics[offset + a] + VertexPoseQuadrics[offset + b]).ComputeError(position), 0f);
            }
            return error;
        }

        public readonly bool IsSeamVertex(int vertex) => VertexSeamPartners.IsCreated && VertexSeamPartners.ContainsKey(vertex);

        /// <summary>
        /// Finds the vertex of <paramref name="stay"/>'s seam group (including itself) that shares an edge with <paramref name="vertex"/>.
        /// </summary>
        public readonly int FindAdjacentInGroup(int vertex, int stay)
        {
            if (ShareTriangle(vertex, stay))
            {
                return stay;
            }
            if (VertexSeamPartners.IsCreated)
            {
                foreach (var partner in VertexSeamPartners.GetValuesForKey(stay))
                {
                    if (partner != vertex && ShareTriangle(vertex, partner))
                    {
                        return partner;
                    }
                }
            }
            return -1;
        }

        readonly bool ShareTriangle(int vertexA, int vertexB)
        {
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertexA))
            {
                if (math.any(Triangles[triangleIndex] == vertexB))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Cost of moving <paramref name="move"/> and all its seam partners onto <paramref name="stay"/>'s position,
        /// or infinity when a partner has no neighbor in <paramref name="stay"/>'s seam group to move onto.
        /// </summary>
        readonly float GroupCollapseCost(int move, int stay)
        {
            var cost = PairCost(move, stay);
            if (VertexSeamPartners.IsCreated)
            {
                foreach (var partner in VertexSeamPartners.GetValuesForKey(move))
                {
                    if (partner == stay)
                    {
                        continue;
                    }
                    var target = FindAdjacentInGroup(partner, stay);
                    cost += target >= 0 ? PairCost(partner, target) : CarryCost(partner, stay);
                }
            }
            return cost;
        }

        /// <summary>
        /// Error of moving <paramref name="corner"/> to <paramref name="stay"/>'s position as a vertex of its own (see
        /// <see cref="SeamCorners"/>), or infinity when it must not.
        /// </summary>
        public readonly float CarryCost(int corner, int stay)
        {
            if (SeamCornerMode == 0 || (SeamCornerMode == 1 && !IsSeamVertex(stay)) || PreservedVertexPredicator.IsPreserved(corner))
            {
                return float.PositiveInfinity;
            }
            var size = 1;
            foreach (var _ in VertexSeamPartners.GetValuesForKey(stay))
            {
                if (++size > SeamCorners.MaxGroupSize)
                {
                    return float.PositiveInfinity;
                }
            }
            var position = VertexPositionBuffer[stay];
            if (VertexMaxDeviation.Length != 0)
            {
                var limit = math.min(VertexMaxDeviation[corner], VertexMaxDeviation[stay]);
                if (limit < float.MaxValue && math.max(VertexErrorQuadrics[corner].ComputeError(position), 0f) > limit * limit * math.max(VertexPlaneCounts[corner], 1))
                {
                    return float.PositiveInfinity;
                }
            }
            float cost;
            if (UseAttributeAwareError && UvErrorWeight > 0f && VertexAttributeErrorQuadrics.Length != 0)
            {
                var uv = VertexTexCoord0Buffer.Length != 0 ? VertexTexCoord0Buffer[corner].xy : float2.zero;
                cost = VertexAttributeErrorQuadrics[corner].ComputeError(position, uv * UvErrorWeight);
            }
            else
            {
                cost = VertexErrorQuadrics[corner].ComputeError(position);
            }
            var vertexCount = VertexPositionBuffer.Length;
            for (int offset = 0; offset < VertexPoseQuadrics.Length; offset += vertexCount)
            {
                cost += math.max(VertexPoseQuadrics[offset + corner].ComputeError(VertexPosePositions[offset + stay]), 0f);
            }
            if (VertexNormalQuadrics.Length != 0)
            {
                cost += NormalErrorWeight * VertexNormalQuadrics[corner].ComputeError(position, VertexNormalBuffer[corner].xyz);
            }
            return cost;
        }

        /// <summary>
        /// Error of collapsing <paramref name="move"/> onto <paramref name="stay"/> at <paramref name="stay"/>'s position and UV.
        /// </summary>
        readonly float PairCost(int move, int stay) => PairRestCost(move, stay) + PoseError(move, stay, 1f) + ShadingError(move, stay, VertexPositionBuffer[stay]);

        /// <summary>
        /// Error of the normals when <paramref name="a"/> and <paramref name="b"/> merge at <paramref name="position"/> with the
        /// normal that fits best there. See <see cref="NormalQuadric"/>.
        /// </summary>
        readonly float ShadingError(int a, int b, float3 position)
        {
            if (VertexNormalQuadrics.Length == 0)
            {
                return 0f;
            }
            var quadric = VertexNormalQuadrics[a] + VertexNormalQuadrics[b];
            return NormalErrorWeight * quadric.ComputeError(position, quadric.BestNormal(position, VertexNormalBuffer[a].xyz));
        }

        readonly float PairRestCost(int move, int stay)
        {
            var position = VertexPositionBuffer[stay];
            if (UseAttributeAwareError && UvErrorWeight > 0f && VertexAttributeErrorQuadrics.Length != 0)
            {
                var uv = VertexTexCoord0Buffer.Length != 0 ? VertexTexCoord0Buffer[stay].xy : float2.zero;
                return (VertexAttributeErrorQuadrics[move] + VertexAttributeErrorQuadrics[stay]).ComputeError(position, uv * UvErrorWeight);
            }
            return (VertexErrorQuadrics[move] + VertexErrorQuadrics[stay]).ComputeError(position);
        }

        public bool TryComputeMerge(int2 vertices, out float3 position, out float2 optimalUv, out float cost)
        {
            using (ProfilerMarkers.TryComputeMerge.Auto())
            {
                optimalUv = default;

                // Material boundary lock: never merge vertices that belong to a different set of
                // sub meshes (materials). Merging across a material boundary corrupts the per sub mesh
                // vertex ranges reconstructed in WriteToMeshDataJob (the bit mask is not updated after a merge)
                // and bleeds materials across their boundary.
                if (PreserveSubMeshBoundaries
                    && VertexContainingSubMeshIndices.Length != 0
                    && VertexContainingSubMeshIndices[vertices.x] != VertexContainingSubMeshIndices[vertices.y])
                {
                    position = float.NaN;
                    optimalUv = float.NaN;
                    cost = float.PositiveInfinity;
                    return false;
                }

                // Attribute aware path: include UV0 in the error metric and solve position + UV together.
                if (UseAttributeAwareError && UvErrorWeight > 0f && VertexAttributeErrorQuadrics.Length != 0)
                {
                    return TryComputeMergeAttributeAware(vertices, out position, out optimalUv, out cost);
                }

                var q = VertexErrorQuadrics[vertices.x] + VertexErrorQuadrics[vertices.y];

                var positionX = VertexPositionBuffer[vertices.x];
                var positionY = VertexPositionBuffer[vertices.y];

                float vertexError;

                var preservedVertexPredicator = PreservedVertexPredicator;

                var preserveX = preservedVertexPredicator.IsPreserved(vertices.x);
                var preserveY = preservedVertexPredicator.IsPreserved(vertices.y);
                if (preserveX && preserveY)
                {
                    position = float.NaN;
                    cost = float.PositiveInfinity;
                    return false;
                }
                else if (preserveX)
                {
                    position = positionX;
                    goto ComputeVertexError;
                }
                else if (preserveY)
                {
                    position = positionY;
                    goto ComputeVertexError;
                }

                var determinant = q.Determinant1();
                var hasOptimalPosition = determinant != 0;
                if (hasOptimalPosition)
                {
                    var optimalPosition = new float3
                    {
                        x = (float)(-1 / determinant * q.Determinant2()),
                        y = (float)(1 / determinant * q.Determinant3()),
                        z = (float)(-1 / determinant * q.Determinant4()),
                    };

                    // Anti self-intersection: the unconstrained quadric optimum can fly far away from the
                    // collapsed edge (especially on flat or near singular regions), producing spikes that poke
                    // through other surfaces. Reject it when it lands outside the local neighborhood of the edge
                    // and fall back to the endpoint/midpoint candidates instead.
                    if (ConstrainOptimalPosition)
                    {
                        var edgeMidpoint = (positionX + positionY) * 0.5f;
                        var maxDisplacement = MaxCollapseDisplacementFactor * math.distance(positionX, positionY);
                        if (math.distance(optimalPosition, edgeMidpoint) > maxDisplacement)
                        {
                            hasOptimalPosition = false;
                        }
                    }

                    if (hasOptimalPosition)
                    {
                        position = optimalPosition;
                        goto ComputeVertexError;
                    }
                }

                {
                    var positionZ = (positionX + positionY) * 0.5f;
                    var errorX = q.ComputeError(positionX);
                    var errorY = q.ComputeError(positionY);
                    var errorZ = q.ComputeError(positionZ);

                    if (errorX < errorY)
                    {
                        if (errorX < errorZ)
                        {
                            position = positionX;
                            vertexError = errorX;

                        }
                        else
                        {
                            position = positionZ;
                            vertexError = errorZ;
                        }
                    }
                    else
                    {
                        if (errorY < errorZ)
                        {
                            position = positionY;
                            vertexError = errorY;
                        }
                        else
                        {
                            position = positionZ;
                            vertexError = errorZ;
                        }
                    }

                    goto ApplyCurvatureError;
                }


            ComputeVertexError:
                vertexError = q.ComputeError(position);

            ApplyCurvatureError:
                var curvatureError = PreserveSurfaceCurvature ? ComputeCurvatureError(vertices) : 0;

                cost = vertexError + curvatureError;
                return true;
            }

        }
        bool TryComputeMergeAttributeAware(int2 vertices, out float3 position, out float2 optimalUv, out float cost)
        {
            var q = VertexAttributeErrorQuadrics[vertices.x] + VertexAttributeErrorQuadrics[vertices.y];
            var weight = UvErrorWeight;

            var positionX = VertexPositionBuffer[vertices.x];
            var positionY = VertexPositionBuffer[vertices.y];
            var uvX = VertexTexCoord0Buffer.Length != 0 ? VertexTexCoord0Buffer[vertices.x].xy : float2.zero;
            var uvY = VertexTexCoord0Buffer.Length != 0 ? VertexTexCoord0Buffer[vertices.y].xy : float2.zero;

            var preservedVertexPredicator = PreservedVertexPredicator;
            var preserveX = preservedVertexPredicator.IsPreserved(vertices.x);
            var preserveY = preservedVertexPredicator.IsPreserved(vertices.y);

            if (preserveX && preserveY)
            {
                position = float.NaN;
                optimalUv = float.NaN;
                cost = float.PositiveInfinity;
                return false;
            }
            else if (preserveX)
            {
                position = positionX;
                optimalUv = uvX;
                cost = q.ComputeError(positionX, uvX * weight) + CurvatureError(vertices);
                return true;
            }
            else if (preserveY)
            {
                position = positionY;
                optimalUv = uvY;
                cost = q.ComputeError(positionY, uvY * weight) + CurvatureError(vertices);
                return true;
            }

            var solved = q.TrySolveOptimal(out var solvedPosition, out var solvedWeightedUv);

            // Anti self-intersection: reject the optimum if it flies away from the collapsed edge.
            if (solved && ConstrainOptimalPosition)
            {
                var edgeMidpoint = (positionX + positionY) * 0.5f;
                var maxDisplacement = MaxCollapseDisplacementFactor * math.distance(positionX, positionY);
                if (math.distance(solvedPosition, edgeMidpoint) > maxDisplacement)
                {
                    solved = false;
                }
            }

            if (solved)
            {
                position = solvedPosition;
                optimalUv = solvedWeightedUv / weight;
                cost = q.ComputeError(solvedPosition, solvedWeightedUv);
            }
            else
            {
                // Fall back to the endpoint / midpoint candidates evaluated with their own UVs.
                var midpoint = (positionX + positionY) * 0.5f;
                var uvMid = (uvX + uvY) * 0.5f;

                var errorX = q.ComputeError(positionX, uvX * weight);
                var errorY = q.ComputeError(positionY, uvY * weight);
                var errorMid = q.ComputeError(midpoint, uvMid * weight);

                if (errorX <= errorY && errorX <= errorMid)
                {
                    position = positionX;
                    optimalUv = uvX;
                    cost = errorX;
                }
                else if (errorY <= errorMid)
                {
                    position = positionY;
                    optimalUv = uvY;
                    cost = errorY;
                }
                else
                {
                    position = midpoint;
                    optimalUv = uvMid;
                    cost = errorMid;
                }
            }

            cost += CurvatureError(vertices);
            return true;
        }

        float CurvatureError(int2 vertices) => PreserveSurfaceCurvature ? ComputeCurvatureError(vertices) : 0f;

        float ComputeCurvatureError(int2 vertices)
        {

            using (ProfilerMarkers.ComputeCurvatureError.Auto())
            {
                var distance = math.distance(VertexPositionBuffer[vertices.x], VertexPositionBuffer[vertices.y]);
                using UnsafeHashSet<int> vertexXContainingTriangles = new(8, Allocator.Temp);

                using UnsafeList<int> vertexXOrYContainingTriangles = new(16, Allocator.Temp);


                foreach (var vertexXContainingTriangle in VertexContainingTriangles.GetValuesForKey(vertices.x))
                {
                    vertexXContainingTriangles.Add(vertexXContainingTriangle);
                    vertexXOrYContainingTriangles.Add(vertexXContainingTriangle);
                }


                using UnsafeList<int> vertexXAndYContainingTriangles = new(8, Allocator.Temp);

                foreach (var vertexYContainingTriangle in VertexContainingTriangles.GetValuesForKey(vertices.y))
                {
                    if (vertexXContainingTriangles.Contains(vertexYContainingTriangle))
                    {
                        vertexXAndYContainingTriangles.Add(vertexYContainingTriangle);
                    }
                    else
                    {
                        vertexXOrYContainingTriangles.Add(vertexYContainingTriangle);
                    }
                }

                vertexXContainingTriangles.Dispose();

                var maxDot = 0f;

                foreach (var vertexXOrYContainingTriangle in vertexXOrYContainingTriangles)
                {
                    var vertexXOrYContainingTriangleNormal = TriangleNormals[vertexXOrYContainingTriangle];

                    foreach (var vertexXAndYContainingTriangle in vertexXAndYContainingTriangles)
                    {
                        var vertexXAndYContainingTriangleNormal = TriangleNormals[vertexXAndYContainingTriangle];
                        var dot = math.dot(vertexXOrYContainingTriangleNormal, vertexXAndYContainingTriangleNormal);
                        maxDot = math.max(dot, maxDot);
                    }
                }
                return distance * maxDot;
            }
        }
    }
}


