#nullable enable
// Development-only: "bonecheck" command. For every entry with protected bones: how many triangles are locked and what each
// stage reaches (limits + bones, fallback limits + bones, limits without bones). With args = "T1,T2,..." (and a
// renderer) it writes the source and, per target, the protected and the free result to bones.prx instead (mesh space).
using System.Collections;
using System.Linq;
using System.Reflection;
using Touma.MeshSimplification;
using Touma.MeshSimplification.Ndmf;
using Touma.MeshSimplification.Ndmf.Editor;
using UnityEditor;
using UnityEngine;
using System.IO;

namespace ToumaMeshEval
{
    [InitializeOnLoad]
    static class ToumaBoneProtection
    {
        static object? Call(string type, string method, params object?[] arguments)
            => typeof(LayerProximityWeights).Assembly.GetType("Touma.MeshSimplification.Ndmf.Editor." + type)
                .GetMethod(method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Invoke(null, arguments);

        static BitArray? Bones(GameObject root, AvatarMeshSimplifierTouma component, AvatarMeshSimplifierToumaRendererEntry entry)
        {
            var merged = Call("MergedBones", "FindCached", root)!;
            var resolve = merged.GetType().GetMethod("Resolve", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return (BitArray?)Call("ProtectedBones", "Get", root, component, entry, System.Delegate.CreateDelegate(typeof(System.Func<Transform, Transform>), merged, resolve), null);
        }

        static ToumaBoneProtection() => ToumaMeshEvalServer.Commands["bonecheck"] = (request, result, _) =>
        {
            foreach (var component in Object.FindObjectsOfType<AvatarMeshSimplifierTouma>(true))
            {
                var root = component.GetComponentInParent<Animator>(true)?.gameObject;
                if (root == null || !root.name.Contains(request.avatar)) continue;
                var layers = LayerProximityWeights.CollectLayers(root);
                var poses = PoseSampler.Sample(root, layers);
                foreach (var entry in component.Entries)
                {
                    if (!entry.Enabled || entry.RendererObjectReference.Get(component) is not { } target || !target.TryGetComponent<SkinnedMeshRenderer>(out var renderer) || renderer.sharedMesh == null) continue;
                    var bones = Bones(root, component, entry);
                    if (bones == null || !bones.Cast<bool>().Any(b => b)) continue;
                    var mesh = (Mesh?)Call("AaoMeshRemoval", "CreateRemainingMesh", renderer, renderer.sharedMesh) ?? renderer.sharedMesh;
                    var weights = mesh.boneWeights;
                    var triangles = mesh.triangles;
                    var locked = Enumerable.Range(0, triangles.Length / 3).Count(t => Enumerable.Range(0, 3).All(k => bones[weights[triangles[t * 3 + k]].boneIndex0]));
                    if (locked == 0 || entry.TargetTriangleCount >= triangles.Length / 3) continue;
                    poses.TryGetValue(renderer, out var posed);
                    var constraints = PoseSampler.WithPoses(component.AvoidLayerClipping ? LayerProximityWeights.ComputeConstraints(renderer, layers) : null, posed);
                    if (!string.IsNullOrEmpty(request.args))
                    {
                        if (renderer.name != request.renderer) continue;
                        using var w = new BinaryWriter(File.Create(Path.Combine(ToumaMeshEvalServer.Root, "bones.prx")));
                        void Write(string name, Mesh m)
                        {
                            w.Write(name);
                            w.Write(m.vertexCount);
                            foreach (var v in m.vertices) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
                            var t = m.triangles;
                            w.Write(t.Length);
                            foreach (var i in t) w.Write(i);
                        }
                        Write("source", mesh);
                        w.Write("locked"); w.Write(mesh.vertexCount);
                        foreach (var b in weights) { w.Write(bones[b.boneIndex0] ? 1f : 0f); w.Write(0f); w.Write(0f); }
                        w.Write(0);
                        foreach (var target2 in request.args.Split(',').Select(int.Parse))
                            foreach (var free in new[] { false, true })
                            {
                                var output = new Mesh();
                                Touma.MeshSimplification.Editor.EditorMeshSimplifier.Simplify(mesh, new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = target2 }, entry.Options, free ? null : bones, constraints, output);
                                Write($"{target2} {(free ? "free" : "kept")}", output);
                                Object.DestroyImmediate(output);
                            }
                        continue;
                    }
                    int Run(BitArray? b, bool fallback)
                    {
                        var output = new Mesh();
                        var c = constraints == null ? null : new VertexConstraints { Weights = constraints.Weights, MaxDeviation = fallback ? constraints.FallbackMaxDeviation : constraints.MaxDeviation, PosePositions = constraints.PosePositions, BlendShapeWeights = constraints.BlendShapeWeights };
                        Touma.MeshSimplification.Editor.EditorMeshSimplifier.Simplify(mesh, new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = entry.TargetTriangleCount }, entry.Options, b, c, output);
                        var count = output.triangles.Length / 3;
                        Object.DestroyImmediate(output);
                        return count;
                    }
                    result.notes.Add($"{root.name}|{renderer.name}|tris={triangles.Length / 3}|locked={locked}|target={entry.TargetTriangleCount}|limits={(constraints?.FallbackMaxDeviation != null)}|bones={Run(bones, false)}|fallback+bones={Run(bones, true)}|free={Run(null, false)}|free+fallback={Run(null, true)}");
                    if (mesh != renderer.sharedMesh) Object.DestroyImmediate(mesh);
                }
            }
        };
    }
}
