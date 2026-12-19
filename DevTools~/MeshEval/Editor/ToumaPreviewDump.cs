#nullable enable
// Development-only: writes the simplification inputs (deviation limits, posed positions) and results of every renderer of
// the active avatar with an AvatarMeshSimplifierTouma, to check that performance work does not change the output.
// Command "dump", args = output name; compare two dumps with _eval/dumpcmp.py.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Touma.MeshSimplification;
using Touma.MeshSimplification.Editor;
using Touma.MeshSimplification.Ndmf;
using Touma.MeshSimplification.Ndmf.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ToumaMeshEval
{
    [InitializeOnLoad]
    public static class ToumaPreviewDump
    {
        static ToumaPreviewDump() => ToumaMeshEvalServer.Commands["dump"] = Dump;

        static void Dump(EvalRequest request, EvalResult result, string outDir)
        {
            var folder = Path.Combine(ToumaMeshEvalServer.Root, "dump");
            Directory.CreateDirectory(folder);
            using var writer = new BinaryWriter(File.Create(Path.Combine(folder, request.args + ".bin")));
            foreach (var component in Object.FindObjectsOfType<AvatarMeshSimplifierTouma>())
            {
                var root = component.GetComponentInParent<Animator>()?.gameObject;
                if (root == null) continue;
                var entries = new Dictionary<Renderer, AvatarMeshSimplifierToumaRendererEntry>();
                foreach (var entry in component.Entries)
                {
                    var target = entry.RendererObjectReference.Get(component);
                    if (entry.Enabled && target != null && target.TryGetComponent<Renderer>(out var r)) entries[r] = entry;
                }
                var layers = LayerProximityWeights.CollectLayers(root);
                var clock = Stopwatch.StartNew();
                var poses = PoseSampler.Sample(root, layers);
                result.notes.Add($"{root.name}: {layers.Count} renderers, {entries.Count} entries, poses {clock.Elapsed.TotalMilliseconds:F0} ms");
                double layerTotal = 0;
                foreach (var renderer in layers)
                {
                    var mesh = renderer is SkinnedMeshRenderer s ? s.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                    if (mesh == null) continue;
                    clock.Restart();
                    var constraints = LayerProximityWeights.ComputeConstraints(renderer, layers);
                    var milliseconds = clock.Elapsed.TotalMilliseconds;
                    layerTotal += milliseconds;
                    result.notes.Add($"{renderer.name}|verts={mesh.vertexCount}|layers={milliseconds:F1}ms");
                    writer.Write(renderer.name);
                    Write(writer, constraints?.MaxDeviation);
                    Write(writer, constraints?.FallbackMaxDeviation);
                    poses.TryGetValue(renderer, out var posed);
                    writer.Write(posed?.Length ?? 0);
                    foreach (var pose in posed ?? Array.Empty<Vector3[]>()) Write(writer, pose);

                    if (!entries.TryGetValue(renderer, out var settings))
                    {
                        writer.Write(false);
                        continue;
                    }
                    writer.Write(true);
                    var remaining = (Mesh?)typeof(LayerProximityWeights).Assembly.GetType("Touma.MeshSimplification.Ndmf.Editor.AaoMeshRemoval")
                        .GetMethod("CreateRemainingMesh", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Invoke(null, new object[] { renderer, mesh });
                    var destination = new Mesh();
                    EditorMeshSimplifier.Simplify(remaining != null ? remaining : mesh,
                        new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = settings.TargetTriangleCount },
                        settings.Options, AvatarMeshSimplifierTouma.GetPreserveBorderEdgesBoneIndices(root, component, settings),
                        PoseSampler.WithPoses(component.AvoidLayerClipping ? constraints : null, posed), destination);
                    Write(writer, destination.vertices);
                    Write(writer, destination.normals);
                    var triangles = destination.triangles;
                    writer.Write(triangles.Length);
                    foreach (var index in triangles) writer.Write(index);
                    Object.DestroyImmediate(destination);
                    if (remaining != null) Object.DestroyImmediate(remaining);
                }
                result.notes.Add($"layers total {layerTotal:F0} ms");
            }
        }

        static void Write(BinaryWriter writer, float[]? values)
        {
            writer.Write(values?.Length ?? -1);
            foreach (var value in values ?? Array.Empty<float>()) writer.Write(value);
        }

        static void Write(BinaryWriter writer, Vector3[] values)
        {
            writer.Write(values.Length);
            foreach (var value in values)
            {
                writer.Write(value.x);
                writer.Write(value.y);
                writer.Write(value.z);
            }
        }
    }
}
