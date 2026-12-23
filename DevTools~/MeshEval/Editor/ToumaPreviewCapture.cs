#nullable enable
// Development-only. "buildcheck" with renderer = "Body,Layer1,..." captures what the upload hands to the simplifier for the first
// name and the displayed surface of the other names. "recap" simplifies the capture again: args = "option=value,...", statics as
// usual; writes recap.prx: source, result, layers (world, displayed shape).
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Touma.MeshSimplification;
using Touma.MeshSimplification.Ndmf.Editor;
using UnityEditor;
using UnityEngine;

namespace ToumaMeshEval
{
    [InitializeOnLoad]
    static class ToumaPreviewCapture
    {
        public static string[] Names = new string[0];
        static Mesh? mesh;
        static MeshSimplificationTarget target;
        static MeshSimplifierOptions options;
        static BitArray? bones;
        static VertexConstraints? constraints;
        /// <summary>The constraints without the smallest deviation: a quarter of the exact gaps.</summary>
        static VertexConstraints? exact;
        static Matrix4x4[] matrices = new Matrix4x4[0];
        static float[] shapes = new float[0];
        static readonly List<(string, Vector3[], int[])> Layers = new();
        static string result = "";

        static Vector3[] World(Mesh m, Matrix4x4[] matrices, float[] shapes)
        {
            var v = m.vertices;
            var d = new Vector3[v.Length];
            for (int s = 0; s < m.blendShapeCount && s < shapes.Length; s++)
            {
                if (shapes[s] == 0f) continue;
                m.GetBlendShapeFrameVertices(s, m.GetBlendShapeFrameCount(s) - 1, d, null, null);
                for (int i = 0; i < v.Length; i++) v[i] += d[i] * (shapes[s] / 100f);
            }
            var w = m.boneWeights;
            return v.Select((p, i) => matrices[w[i].boneIndex0].MultiplyPoint3x4(p) * w[i].weight0 + matrices[w[i].boneIndex1].MultiplyPoint3x4(p) * w[i].weight1
                + matrices[w[i].boneIndex2].MultiplyPoint3x4(p) * w[i].weight2 + matrices[w[i].boneIndex3].MultiplyPoint3x4(p) * w[i].weight3).ToArray();
        }

        static Matrix4x4[] Matrices(SkinnedMeshRenderer r) => r.sharedMesh.bindposes.Select((b, i) => i < r.bones.Length && r.bones[i] != null ? r.bones[i].localToWorldMatrix * b : Matrix4x4.identity).ToArray();
        static float[] Shapes(SkinnedMeshRenderer r) => Enumerable.Range(0, r.sharedMesh.blendShapeCount).Select(r.GetBlendShapeWeight).ToArray();

        public static void Capture(GameObject root, IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? Bones, Mesh Destination)> parameters, IReadOnlyList<VertexConstraints?> all)
        {
            if (Names.Length == 0) return;
            Layers.Clear();
            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).ToList();
            var body = renderers.First(r => r.name == Names[0]);
            // The build adds one item per enabled entry, in order (after those of single components).
            var entries = root.GetComponentsInChildren<Touma.MeshSimplification.Ndmf.AvatarMeshSimplifierTouma>(true).SelectMany(c => c.Entries.Where(e => e.Enabled && e.RendererObjectReference.Get(c) is { } o && o.GetComponent<Renderer>() != null).Select(e => e.RendererObjectReference.Get(c))).ToList();
            var index = entries.FindIndex(o => o == body.gameObject) + parameters.Count - entries.Count;
            (mesh, target, options, bones, constraints) = (Object.Instantiate(parameters[index].Mesh), parameters[index].Target, parameters[index].Options, parameters[index].Bones, all[index]);
            mesh.hideFlags = HideFlags.HideAndDontSave;
            var smallest = LayerProximityWeights.MinimumDeviation;
            LayerProximityWeights.MinimumDeviation = 1e-7f;
            exact = LayerProximityWeights.ComputeConstraints(body, LayerProximityWeights.CollectLayers(root));
            LayerProximityWeights.MinimumDeviation = smallest;
            result = $"exact {exact?.MaxDeviation?.Length} vertices {mesh.vertexCount} body {body.sharedMesh.vertexCount}";
            matrices = Matrices(body);
            shapes = Shapes(body);
            var remove = typeof(LayerProximityWeights).Assembly.GetType("Touma.MeshSimplification.Ndmf.Editor.AaoMeshRemoval").GetMethod("CreateRemainingMesh", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var name in Names.Skip(1))
            {
                var r = renderers.First(x => x.name == name);
                var m = (Mesh?)remove.Invoke(null, new object[] { r, r.sharedMesh }) ?? r.sharedMesh;
                Layers.Add((name, World(m, Matrices(r), Shapes(r)), m.triangles));
            }
        }

        static ToumaPreviewCapture() => ToumaMeshEvalServer.Commands["recap"] = (request, answer, _) =>
        {
            foreach (var entry in request.statics)
            {
                int colon = entry.LastIndexOf(':'), equals = entry.LastIndexOf('=');
                var field = System.Type.GetType(entry.Substring(0, colon), true)!.GetField(entry.Substring(colon + 1, equals - colon - 1), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
                field.SetValue(null, System.Convert.ChangeType(entry.Substring(equals + 1), field.FieldType, System.Globalization.CultureInfo.InvariantCulture));
            }
            object boxed = options;
            var t = target;
            // floor: smallest deviation (mm); share: but no more than this share of the gap.
            float floor = -1f, share = float.MaxValue;
            var noPoses = false;
            foreach (var setting in request.args.Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = setting.Split('=');
                if (pair[0] == "target") { t.Value = float.Parse(pair[1]); continue; }
                if (pair[0] == "noposes") { noPoses = true; continue; }
                if (pair[0] == "floor" || pair[0] == "share") { (pair[0] == "floor" ? ref floor : ref share) = float.Parse(pair[1], System.Globalization.CultureInfo.InvariantCulture); continue; }
                var field = typeof(MeshSimplifierOptions).GetField(pair[0]);
                field.SetValue(boxed, System.Convert.ChangeType(pair[1], field.FieldType, System.Globalization.CultureInfo.InvariantCulture));
            }
            var limitsNow = constraints;
            if (floor >= 0f && constraints != null && exact != null)
            {
                float[]? With(float[]? quarter) => quarter?.Select(q => q >= 1e6f ? float.MaxValue : Mathf.Max(q, Mathf.Min(floor / 1000f, q / LayerProximityWeights.GapRatio * share))).ToArray();
                limitsNow = new VertexConstraints { Weights = constraints.Weights, MaxDeviation = With(exact.MaxDeviation), FallbackMaxDeviation = With(exact.FallbackMaxDeviation), PosePositions = constraints.PosePositions, SwingingVertices = constraints.SwingingVertices, BlendShapeWeights = constraints.BlendShapeWeights, CoveredGap = constraints.CoveredGap };
            }
            if (noPoses && limitsNow != null) limitsNow = new VertexConstraints { MaxDeviation = limitsNow.MaxDeviation, FallbackMaxDeviation = limitsNow.FallbackMaxDeviation, CoveredGap = limitsNow.CoveredGap };
            var output = new Mesh();
            Touma.MeshSimplification.Editor.EditorMeshSimplifier.Simplify(mesh!, t, (MeshSimplifierOptions)boxed, bones, limitsNow, output);
            using var w = new BinaryWriter(File.Create(Path.Combine(ToumaMeshEvalServer.Root, "recap.prx")));
            void Write(string name, Vector3[] v, int[] triangles)
            {
                w.Write(name);
                w.Write(v.Length);
                foreach (var p in v) { w.Write(p.x); w.Write(p.y); w.Write(p.z); }
                w.Write(triangles.Length);
                foreach (var i in triangles) w.Write(i);
            }
            Write("source", World(mesh!, matrices, shapes), mesh!.triangles);
            Write("result", World(output, matrices, shapes), output.triangles);
            foreach (var (name, v, triangles) in Layers) Write(name, v, triangles);
            if (constraints?.MaxDeviation is { } limits) Write("limits", limits.Select(l => new Vector3(Mathf.Min(l, 1e6f), Mathf.Min(constraints.FallbackMaxDeviation?[0] ?? -1f, 1e6f), 0f)).ToArray(), new int[0]);
            answer.notes.Add(result);
            answer.notes.Add($"{mesh.triangles.Length / 3} -> {output.triangles.Length / 3} (target {t.Value}) bones {(bones == null ? 0 : bones.Cast<bool>().Count(b => b))} poses {constraints?.PosePositions?.Length} limited {constraints?.MaxDeviation?.Count(l => l < float.MaxValue)} fallback {constraints?.FallbackMaxDeviation != null}");
            Object.DestroyImmediate(output);
        };
    }
}
