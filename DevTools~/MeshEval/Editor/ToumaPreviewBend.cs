#nullable enable
// Development-only: "bend" command. Simplifies renderers (comma separated) exactly like the preview, then skins source and
// result on a copy of the avatar at rest and with every PhysBone chain bent by args degrees per bone (random direction per chain).
// Writes bend.prx: "<renderer>|<rest/bent>|<source/result>" vertices (world), triangles.
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Touma.MeshSimplification;
using Touma.MeshSimplification.Ndmf;
using Touma.MeshSimplification.Ndmf.Editor;
using UnityEditor;
using UnityEngine;

namespace ToumaMeshEval
{
    [InitializeOnLoad]
    static class ToumaPreviewBend
    {
        static object? Call(string type, string method, params object?[] arguments)
            => typeof(LayerProximityWeights).Assembly.GetType("Touma.MeshSimplification.Ndmf.Editor." + type)
                .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).First(m => m.Name == method && m.GetParameters().Length == arguments.Length).Invoke(null, arguments);

        static ToumaPreviewBend() => ToumaMeshEvalServer.Commands["bend"] = (request, result, _) =>
        {
            var component = Object.FindObjectsOfType<AvatarMeshSimplifierTouma>(true).First(c => c.GetComponentInParent<Animator>(true)?.name == request.avatar);
            var root = component.GetComponentInParent<Animator>(true).gameObject;
            foreach (var entry in request.statics)
            {
                int colon = entry.LastIndexOf(':'), equals = entry.LastIndexOf('=');
                var field = System.Type.GetType(entry.Substring(0, colon), true)!.GetField(entry.Substring(colon + 1, equals - colon - 1), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
                field.SetValue(null, System.Convert.ChangeType(entry.Substring(equals + 1), field.FieldType, System.Globalization.CultureInfo.InvariantCulture));
            }
            var names = request.renderer.Split(',');
            var parts = request.args.Split(':');
            var angle = float.Parse(parts[0]);
            var hair = parts.Length > 1 && parts[1] == "hair";
            var scale = parts.Length > 2 ? float.Parse(parts[2]) : 1f;
            var layers = LayerProximityWeights.CollectLayers(root);
            var entries = component.Entries.Select(e => (Entry: e, Renderer: e.RendererObjectReference.Get(component)?.GetComponent<SkinnedMeshRenderer>())).Where(p => p.Renderer != null && names.Contains(p.Renderer.name)).ToList();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var poses = PoseSampler.Sample(root, entries.Select(e => (Renderer)e.Renderer!));
            var posesTime = clock.ElapsedMilliseconds;
            Call("PoseSampler", "SkeletonSignature", root);
            clock.Restart();
            for (int i = 0; i < 20; i++) Call("PoseSampler", "SkeletonSignature", root);
            result.notes.Add($"poses {posesTime} ms, signature {clock.Elapsed.TotalMilliseconds / 20:F2} ms");
            var clone = Object.Instantiate(root);
            clone.hideFlags = HideFlags.HideAndDontSave;
            using var w = new BinaryWriter(File.Create(Path.Combine(ToumaMeshEvalServer.Root, "bend.prx")));
            try
            {
                var from = root.GetComponentsInChildren<Transform>(true);
                var to = clone.GetComponentsInChildren<Transform>(true);
                var map = new Dictionary<Transform, Transform>();
                for (int i = 0; i < from.Length; i++) map[from[i]] = to[i];
                var meshes = new List<(SkinnedMeshRenderer Renderer, Mesh Source, Mesh Result)>();
                foreach (var (entry, renderer) in entries)
                {
                    var options = entry.Options;
                    if (hair) options.PreserveHairStrands = true;
                    if (parts.Length > 3)
                    {
                        object boxed = options;
                        foreach (var setting in parts[3].Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries)) // name=value
                        {
                            var field = typeof(MeshSimplifierOptions).GetField(setting.Split('=')[0]);
                            field.SetValue(boxed, System.Convert.ChangeType(setting.Split('=')[1], field.FieldType, System.Globalization.CultureInfo.InvariantCulture));
                        }
                        options = (MeshSimplifierOptions)boxed;
                    }
                    var constraints = component.AvoidLayerClipping ? LayerProximityWeights.ComputeConstraints(renderer!, layers) : null;
                    poses.TryGetValue(renderer!, out var posed);
                    constraints = PoseSampler.WithPoses(constraints, posed);
                    if (options.PreserveHairStrands) constraints = (VertexConstraints?)Call("HairConstraints", "Apply", options, constraints, renderer, layers);
                    if (constraints != null && parts.Length > 4 && parts[4].Contains("nolimit")) constraints.MaxDeviation = constraints.FallbackMaxDeviation = null;
                    if (constraints != null && parts.Length > 4 && parts[4].Contains("nopose")) constraints.PosePositions = null;
                    if (constraints?.MaxDeviation is { } limits) result.notes.Add($"limits {renderer!.name}: {limits.Count(l => l < float.MaxValue)} of {limits.Length} limited, median {limits.OrderBy(l => l).ElementAt(limits.Length / 2)}");
                    var remaining = (Mesh?)Call("AaoMeshRemoval", "CreateRemainingMesh", renderer, renderer!.sharedMesh) ?? renderer!.sharedMesh;
                    var output = new Mesh();
                    Touma.MeshSimplification.Editor.EditorMeshSimplifier.Simplify(remaining, new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = (int)(entry.TargetTriangleCount * scale) }, options, null, constraints, output);
                    meshes.Add((map[renderer.transform].GetComponent<SkinnedMeshRenderer>(), remaining, output));
                    result.notes.Add($"{renderer.name} {remaining.triangles.Length / 3} -> {output.triangles.Length / 3}");
                }
                void Write(string state)
                {
                    foreach (var (renderer, source, simplified) in meshes)
                        foreach (var (label, mesh) in new[] { ("source", source), ("result", simplified) })
                        {
                            var baked = new Mesh();
                            renderer.sharedMesh = mesh;
                            renderer.BakeMesh(baked, true);
                            var m = renderer.transform.localToWorldMatrix;
                            w.Write($"{renderer.name}|{state}|{label}");
                            w.Write(baked.vertexCount);
                            foreach (var v in baked.vertices) { var p = m.MultiplyPoint3x4(v); w.Write(p.x); w.Write(p.y); w.Write(p.z); }
                            var t = mesh.triangles;
                            w.Write(t.Length);
                            foreach (var i in t) w.Write(i);
                            Object.DestroyImmediate(baked);
                        }
                }
                Write("rest");
                Random.InitState(1);
                var done = new HashSet<Transform>();
                foreach (var behaviour in root.GetComponentsInChildren<MonoBehaviour>(true).Where(b => b != null && b.GetType().Name == "VRCPhysBone"))
                {
                    var chain = new SerializedObject(behaviour).FindProperty("rootTransform").objectReferenceValue as Transform;
                    var axis = Random.onUnitSphere;
                    foreach (var bone in (chain != null ? chain : behaviour.transform).GetComponentsInChildren<Transform>(true))
                        if (bone.childCount == 1 && done.Add(bone)) map[bone].rotation = Quaternion.AngleAxis(angle, axis) * map[bone].rotation;
                }
                result.notes.Add($"bones bent {done.Count}");
                Write("bent");
                foreach (var m in meshes) Object.DestroyImmediate(m.Result);
            }
            finally
            {
                Object.DestroyImmediate(clone);
            }
        };
    }
}
