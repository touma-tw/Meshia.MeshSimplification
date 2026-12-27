#nullable enable
// Development-only: "hands" command. Simplifies the renderers with protected bones like the preview does and skins the results
// at rest and with a fist. args = "renderer:target:mode[:option=value,...];..." with mode = real (what the preview shows), locked (never give the
// bones up, looser limits when the target is missed: 4.2.7) free (no protected bones)
// or nolimit (real without deviation limits). Writes hands.prx (world space):
// "<n>|uv" (UV0), "<n>|normal" and "<n>|<rest/fist>" per result, "<renderer>|<rest/fist>" for the sources and "<renderer>|locked" (x = 1 for protected vertices).
using System;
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
using Object = UnityEngine.Object;

namespace ToumaMeshEval
{
    [InitializeOnLoad]
    static class ToumaPreviewHands
    {
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        static object? Call(string type, string method, params object?[] arguments)
            => typeof(LayerProximityWeights).Assembly.GetType("Touma.MeshSimplification.Ndmf.Editor." + type)
                .GetMethods(Any).First(m => m.Name == method && m.GetParameters().Length == arguments.Length).Invoke(null, arguments);

        static long Triangles(Mesh mesh) => Enumerable.Range(0, mesh.subMeshCount).Sum(i => (long)mesh.GetIndexCount(i) / 3);

        /// <summary>The main texture as pattern_&lt;renderer&gt;.png, for measuring which colours moved.</summary>
        static void WriteTexture(Renderer renderer)
        {
            const int size = 2048;
            var texture = renderer.sharedMaterials[0] != null && renderer.sharedMaterials[0].HasTexture("_MainTex") ? renderer.sharedMaterials[0].GetTexture("_MainTex") : null;
            if (texture == null) return;
            var target = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            Graphics.Blit(texture, target);
            RenderTexture.active = target;
            var copy = new Texture2D(size, size, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            File.WriteAllBytes(Path.Combine(ToumaMeshEvalServer.Root, "pattern_" + renderer.name + ".png"), copy.EncodeToPNG());
            Object.DestroyImmediate(copy);
        }

        static ToumaPreviewHands() => ToumaMeshEvalServer.Commands["hands"] = (request, result, _) =>
        {
            typeof(ToumaMeshEvalServer).GetMethod("ApplyStatics", Any)!.Invoke(null, new object[] { request, result });
            var component = Object.FindObjectsOfType<AvatarMeshSimplifierTouma>(true).First(c => c.GetComponentInParent<Animator>(true)?.name == request.avatar);
            var root = component.GetComponentInParent<Animator>(true).gameObject;
            var runs = request.args.Split(';').Select(r => r.Split(':')).ToList();
            var names = runs.Select(r => r[0]).Distinct().ToList();
            var layers = LayerProximityWeights.CollectLayers(root);
            var merged = Call("MergedBones", "FindCached", root)!;
            var resolve = (Func<Transform, Transform>)Delegate.CreateDelegate(typeof(Func<Transform, Transform>), merged, merged.GetType().GetMethod("Resolve", Any)!);
            var internalSimplify = typeof(Touma.MeshSimplification.MeshSimplifier).GetMethods(Any).First(m => m.Name == "Simplify" && m.GetParameters().Length == 7);
            var forEditor = typeof(MeshSimplifierOptions).GetMethod("ForEditorTools", Any)!;

            var clone = Object.Instantiate(root);
            clone.hideFlags = HideFlags.HideAndDontSave;
            var meshes = new List<(string Label, SkinnedMeshRenderer Renderer, Mesh Mesh, bool Owned)>();
            using var w = new BinaryWriter(File.Create(Path.Combine(ToumaMeshEvalServer.Root, "hands.prx")));
            try
            {
                var from = root.GetComponentsInChildren<Transform>(true);
                var to = clone.GetComponentsInChildren<Transform>(true);
                foreach (var name in names)
                {
                    var (entry, renderer) = component.Entries.Select(e => (e, e.RendererObjectReference.Get(component)?.GetComponent<SkinnedMeshRenderer>())).First(p => p.Item2 != null && p.Item2.name == name);
                    var copy = to[Array.IndexOf(from, renderer!.transform)].GetComponent<SkinnedMeshRenderer>();
                    var bones = (BitArray?)Call("ProtectedBones", "Get", root, component, entry, resolve, null);
                    var source = (Mesh?)Call("AaoMeshRemoval", "CreateRemainingMesh", renderer, renderer.sharedMesh) ?? renderer.sharedMesh;
                    PoseSampler.Sample(root, new[] { (Renderer)renderer }).TryGetValue(renderer, out var posed);
                    var constraints = PoseSampler.WithPoses(component.AvoidLayerClipping ? LayerProximityWeights.ComputeConstraints(renderer, layers) : null, posed);
                    meshes.Add((name, copy, source, false));
                    WriteTexture(renderer);
                    w.Write(name + "|locked");
                    w.Write(source.vertexCount);
                    foreach (var b in source.boneWeights) { w.Write(bones != null && bones[b.boneIndex0] ? 1f : 0f); w.Write(0f); w.Write(0f); }
                    w.Write(0);
                    for (int i = 0; i < runs.Count; i++)
                    {
                        if (runs[i][0] != name) continue;
                        var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = int.Parse(runs[i][1]) };
                        var output = new Mesh();
                        object boxed = entry.Options;
                        foreach (var setting in runs[i].Length > 3 ? runs[i][3].Split(',') : Array.Empty<string>()) // name=value
                        {
                            var field = typeof(MeshSimplifierOptions).GetField(setting.Split('=')[0]);
                            field.SetValue(boxed, Convert.ChangeType(setting.Split('=')[1], field.FieldType, System.Globalization.CultureInfo.InvariantCulture));
                        }
                        var options = (MeshSimplifierOptions)boxed;
                        void Locked(VertexConstraints? c) => internalSimplify.Invoke(null, new object?[] { source, target, forEditor.Invoke(options, null), bones, output, true, c });
                        if (runs[i][2] == "locked")
                        {
                            VertexConstraints? With(float[]? limits) => constraints == null ? null : new VertexConstraints { Weights = constraints.Weights, MaxDeviation = limits, PosePositions = constraints.PosePositions, SwingingVertices = constraints.SwingingVertices, BlendShapeWeights = constraints.BlendShapeWeights };
                            Locked(With(constraints?.MaxDeviation));
                            var strict = Triangles(output);
                            if (strict > target.Value * 1.01f && constraints?.FallbackMaxDeviation != null) Locked(With(constraints.FallbackMaxDeviation));
                            result.notes.Add($"{i}|locked with strict limits {strict}");
                        }
                        else
                        {
                            Touma.MeshSimplification.Editor.EditorMeshSimplifier.Simplify(source, target, options, runs[i][2] == "free" ? null : bones, runs[i][2] == "nolimit" ? PoseSampler.WithPoses(null, posed) : PatternConstraints.Apply(options, constraints, renderer), output);
                        }
                        meshes.Add((i.ToString(), copy, output, true));
                        result.notes.Add($"{i}|{string.Join(":", runs[i])} -> {Triangles(output)} of {Triangles(source)}");
                    }
                }
                void Write(string state)
                {
                    foreach (var (label, renderer, mesh, _) in meshes)
                    {
                        var baked = new Mesh();
                        renderer.sharedMesh = mesh;
                        renderer.BakeMesh(baked, true);
                        var m = renderer.transform.localToWorldMatrix;
                        w.Write(label + "|" + state);
                        w.Write(baked.vertexCount);
                        foreach (var v in baked.vertices) { var p = m.MultiplyPoint3x4(v); w.Write(p.x); w.Write(p.y); w.Write(p.z); }
                        var t = mesh.triangles;
                        w.Write(t.Length);
                        foreach (var i in t) w.Write(i);
                        Object.DestroyImmediate(baked);
                    }
                }
                foreach (var (label, _, mesh, _) in meshes) // x, y = UV0
                {
                    w.Write(label + "|uv");
                    w.Write(mesh.vertexCount);
                    var uvs = mesh.uv;
                    for (int i = 0; i < mesh.vertexCount; i++) { w.Write(i < uvs.Length ? uvs[i].x : 0f); w.Write(i < uvs.Length ? uvs[i].y : 0f); w.Write(0f); }
                    w.Write(0);
                    var normals = mesh.normals;
                    w.Write(label + "|normal");
                    w.Write(normals.Length);
                    foreach (var n in normals) { w.Write(n.x); w.Write(n.y); w.Write(n.z); }
                    w.Write(0);
                }
                Write("rest");
                typeof(ToumaMeshEvalServer).GetMethod("ApplyMuscles", Any)!.Invoke(null, new object[] { clone, request.muscles });
                Write("fist");
            }
            finally
            {
                foreach (var m in meshes) if (m.Owned) Object.DestroyImmediate(m.Mesh);
                Object.DestroyImmediate(clone);
            }
        };
    }
}
