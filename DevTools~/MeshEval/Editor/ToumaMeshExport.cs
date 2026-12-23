#nullable enable
// Development-only: "export" command. Writes a renderer's mesh (rest + displayed shape), the simplification constraints and
// the displayed geometry of every other active renderer, for offline experiments. args = output name.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Touma.MeshSimplification.Ndmf.Editor;
using UnityEditor;
using UnityEngine;

namespace ToumaMeshEval
{
    [InitializeOnLoad]
    static class ToumaMeshExport
    {
        static ToumaMeshExport()
        {
            ToumaMeshEvalServer.Commands["export"] = Export;
            ToumaMeshEvalServer.Commands["simp"] = Simplify;
            // The preview's cached hair constraints against the ones the build computes, and their cost.
            ToumaMeshEvalServer.Commands["haircache"] = (request, result, outDir) =>
            {
                var root = Object.FindObjectsOfType<Animator>().First(a => a.name == request.avatar).gameObject;
                var target = root.GetComponentsInChildren<SkinnedMeshRenderer>().First(r => r.name == request.renderer);
                var cache = typeof(HairConstraints).Assembly.GetType("Touma.MeshSimplification.Ndmf.Editor.Preview.ConstraintCache");
                const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var options = Touma.MeshSimplification.MeshSimplifierOptions.Default; options.PreserveHairStrands = true;
                var layers = LayerProximityWeights.CollectLayers(root);
                Touma.MeshSimplification.VertexConstraints Cached()
                {
                    var constraints = cache.GetMethod("Get", any)!.Invoke(null, new object[] { root, target, true, (System.Func<IEnumerable<Renderer>>)(() => new Renderer[] { target }) });
                    return (Touma.MeshSimplification.VertexConstraints)cache.GetMethod("GetHair", any)!.Invoke(null, new object?[] { root, target, constraints });
                }
                cache.GetMethod("Clear", any)!.Invoke(null, null);
                var clock = System.Diagnostics.Stopwatch.StartNew(); var first = Cached(); var cold = clock.Elapsed.TotalMilliseconds;
                clock.Restart(); var second = Cached(); var warm = clock.Elapsed.TotalMilliseconds;
                clock.Restart(); var fresh = HairConstraints.Apply(options, LayerProximityWeights.ComputeConstraints(target, layers), target, layers)!; var build = clock.Elapsed.TotalMilliseconds;
                static bool Same(float[]? a, float[]? b) => a == null || b == null ? a == b : a.SequenceEqual(b);
                result.notes.Add($"cold {cold:F0} ms, cached {warm:F2} ms (same instance {ReferenceEquals(first, second)}), build path {build:F0} ms; weights {Same(first.Weights, fresh.Weights)} limits {Same(first.MaxDeviation, fresh.MaxDeviation)} shape {Same(first.BlendShapeWeights, fresh.BlendShapeWeights)}");
            };
            ToumaMeshEvalServer.Commands["hairs"] = (request, result, outDir) =>
            {
                foreach (var r in Object.FindObjectsOfType<SkinnedMeshRenderer>(true))
                {
                    var animator = r.GetComponentsInParent<Animator>(true).LastOrDefault();
                    if (r.sharedMesh == null || animator == null || r.sharedMesh.triangles.Length < 3000) continue;
                    var path = r.name; for (var t = r.transform.parent; t != null && t != animator.transform; t = t.parent) path = t.name + "/" + path;
                    if (path.ToLowerInvariant().Contains("hair") || r.sharedMaterials.Any(m => m != null && m.name.ToLowerInvariant().Contains("hair")))
                        result.notes.Add($"{animator.name}|{animator.gameObject.activeInHierarchy}|{path}|active={r.gameObject.activeSelf}|{r.sharedMesh.triangles.Length / 3}|{r.sharedMesh.name}|{r.sharedMesh.GetInstanceID()}");
                }
            };
        }

        /// <summary>Simplifies with every variant as the build does and writes the displayed result: args = output name.</summary>
        static void Simplify(EvalRequest request, EvalResult result, string outDir)
        {
            foreach (var entry in request.statics)
            {
                var colon = entry.LastIndexOf(':'); var equals = entry.LastIndexOf('=');
                var field = System.Type.GetType(entry.Substring(0, colon), true)!.GetField(entry.Substring(colon + 1, equals - colon - 1), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                field.SetValue(null, System.Convert.ChangeType(entry.Substring(equals + 1), field.FieldType, System.Globalization.CultureInfo.InvariantCulture));
            }
            Animator? animator = null;
            foreach (var a in Object.FindObjectsOfType<Animator>(true)) if (a.name == request.avatar) animator = a;
            var root = animator!.gameObject;
            var target = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.name == request.renderer && r.sharedMesh != null).OrderByDescending(r => r.gameObject.activeInHierarchy).First();
            var layers = LayerProximityWeights.CollectLayers(root);
            var constraints = LayerProximityWeights.ComputeConstraints(target, layers);
            PoseSampler.Sample(root, new List<Renderer> { target }).TryGetValue(target, out var poses);
            constraints = PoseSampler.WithPoses(constraints, poses);
            using var w = new BinaryWriter(File.Create(Path.Combine(ToumaMeshEvalServer.Root, request.args + ".sim")));
            var original = target.sharedMesh;
            var weights = Enumerable.Range(0, original.blendShapeCount).Select(target.GetBlendShapeWeight).ToArray();
            var copy = new GameObject("ToumaMeshExportCopy") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                copy.transform.SetPositionAndRotation(target.transform.position, target.transform.rotation);
                copy.transform.localScale = target.transform.lossyScale;
                var skinned = copy.AddComponent<SkinnedMeshRenderer>();
                skinned.bones = target.bones; skinned.rootBone = target.rootBone;
                foreach (var variant in request.variants)
                {
                    var options = JsonUtility.FromJson<Box>("{\"o\":" + variant.options + "}").o;
                    var mesh = new Mesh();
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    Touma.MeshSimplification.Editor.EditorMeshSimplifier.Simplify(original, new Touma.MeshSimplification.MeshSimplificationTarget { Kind = Touma.MeshSimplification.MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = variant.targetTriangles },
                        options, null, HairConstraints.Apply(options, constraints, target, layers), mesh);
                    result.notes.Add($"{variant.name} {mesh.triangles.Length / 3} {clock.Elapsed.TotalMilliseconds:F0} ms");
                    skinned.sharedMesh = mesh;
                    for (int i = 0; i < weights.Length; i++) skinned.SetBlendShapeWeight(i, weights[i]);
                    W(w, World(skinned)); W(w, mesh.triangles); W(w, WorldNormals(skinned));
                    Object.DestroyImmediate(mesh);
                }
            }
            finally { Object.DestroyImmediate(copy); }
        }

        [System.Serializable] class Box { public Touma.MeshSimplification.MeshSimplifierOptions o; }

        static void W(BinaryWriter w, IReadOnlyList<Vector3> a) { w.Write(a.Count); foreach (var v in a) { w.Write(v.x); w.Write(v.y); w.Write(v.z); } }
        static void W(BinaryWriter w, IReadOnlyList<Vector2> a) { w.Write(a.Count); foreach (var v in a) { w.Write(v.x); w.Write(v.y); } }
        static void W(BinaryWriter w, float[]? a) { w.Write(a?.Length ?? 0); foreach (var v in a ?? new float[0]) w.Write(v); }
        static void W(BinaryWriter w, int[] a) { w.Write(a.Length); foreach (var v in a) w.Write(v); }

        static Vector3[] World(SkinnedMeshRenderer s)
        {
            var baked = new Mesh();
            s.BakeMesh(baked, true);
            var m = s.transform.localToWorldMatrix;
            var r = baked.vertices.Select(v => m.MultiplyPoint3x4(v)).ToArray();
            Object.DestroyImmediate(baked);
            return r;
        }

        static Vector3[] WorldNormals(SkinnedMeshRenderer s)
        {
            var baked = new Mesh();
            s.BakeMesh(baked, true);
            var r = baked.normals.Select(n => (s.transform.rotation * n).normalized).ToArray();
            Object.DestroyImmediate(baked);
            return r;
        }

        static void Export(EvalRequest request, EvalResult result, string outDir)
        {
            Animator? animator = null;
            foreach (var a in Object.FindObjectsOfType<Animator>(true)) if (a.name == request.avatar) animator = a;
            var root = animator!.gameObject;
            var all = root.GetComponentsInChildren<SkinnedMeshRenderer>(false).Where(r => r.enabled && r.sharedMesh != null).ToList();
            var target = all.FirstOrDefault(r => r.name == request.renderer) ?? root.GetComponentsInChildren<SkinnedMeshRenderer>(true).First(r => r.name == request.renderer);
            var layers = LayerProximityWeights.CollectLayers(root);
            var constraints = LayerProximityWeights.ComputeConstraints(target, layers);
            PoseSampler.Sample(root, new List<Renderer> { target }).TryGetValue(target, out var poses);
            var mesh = target.sharedMesh;
            using var w = new BinaryWriter(File.Create(Path.Combine(ToumaMeshEvalServer.Root, request.args + ".exp")));
            W(w, mesh.vertices); W(w, World(target)); W(w, mesh.normals); W(w, mesh.uv); W(w, mesh.triangles);
            W(w, constraints?.MaxDeviation); W(w, constraints?.FallbackMaxDeviation);
            w.Write(poses?.Length ?? 0);
            foreach (var p in poses ?? new Vector3[0][]) W(w, p);
            var others = all.Where(r => r != target).ToList();
            w.Write(others.Count);
            foreach (var o in others) { W(w, World(o)); W(w, o.sharedMesh.triangles); result.notes.Add(o.name); }
            W(w, new[] { root.transform.forward, root.transform.up }); W(w, WorldNormals(target));
            result.notes.Add($"poses={poses?.Length}");
        }
    }
}
