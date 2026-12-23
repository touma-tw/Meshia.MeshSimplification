#nullable enable
// Development-only: "skin" command. Bones, weights and components of a renderer before and after simplification with its entry.
using System.Linq;
using Touma.MeshSimplification;
using Touma.MeshSimplification.Ndmf;
using UnityEditor;
using UnityEngine;

namespace ToumaMeshEval
{
    [InitializeOnLoad]
    static class ToumaPreviewSkin
    {
        static string Path(Transform? t, Transform root) => t == null ? "(none)" : t == root ? "" : Path(t.parent, root) + "/" + t.name;

        static void Describe(EvalResult result, string label, Mesh m, Transform?[] bones)
        {
            var per = m.GetBonesPerVertex();
            var all = m.GetAllBoneWeights();
            float minSum = 9, maxSum = 0; int bad = 0, k = 0;
            var use = new float[Mathf.Max(bones.Length, 1)];
            for (int v = 0; v < per.Length; v++)
            {
                float sum = 0;
                for (int i = 0; i < per[v]; i++, k++)
                {
                    sum += all[k].weight;
                    if (all[k].boneIndex < 0 || all[k].boneIndex >= bones.Length) bad++; else use[all[k].boneIndex] += all[k].weight;
                }
                minSum = Mathf.Min(minSum, sum); maxSum = Mathf.Max(maxSum, sum);
            }
            result.notes.Add($"{label}: verts {m.vertexCount} tris {m.triangles.Length / 3} subMeshes {m.subMeshCount} shapes {m.blendShapeCount} bones {bones.Length} bindposes {m.bindposes.Length} per vertex {string.Join(",", per.GroupBy(b => (int)b).OrderBy(g => g.Key).Select(g => g.Key + "x" + g.Count()))} weight sum {minSum:F3}..{maxSum:F3} bad indices {bad} bounds {m.bounds}");
            result.notes.Add("  use: " + string.Join(" ", use.Select((u, i) => (u, i)).Where(p => p.u > 0).Select(p => $"{(bones.Length > p.i && bones[p.i] != null ? bones[p.i]!.name : "null")}={p.u / m.vertexCount:P1}")));
        }

        static ToumaPreviewSkin() => ToumaMeshEvalServer.Commands["skin"] = (request, result, _) =>
        {
            foreach (var component in Object.FindObjectsOfType<AvatarMeshSimplifierTouma>(true))
            {
                var root = component.GetComponentInParent<Animator>(true)?.transform;
                if (root == null || root.name != request.avatar) continue;
                foreach (var entry in component.Entries)
                {
                    if (entry.RendererObjectReference.Get(component) is not { } target || target.name != request.renderer || !target.TryGetComponent<SkinnedMeshRenderer>(out var r)) continue;
                    result.notes.Add($"{Path(target.transform, root)} rootBone {Path(r.rootBone, root)} quality {r.quality} readable {r.sharedMesh.isReadable} materials {string.Join(",", r.sharedMaterials.Select(m => m == null ? "null" : m.name + ":" + m.shader.name))} components {string.Join(",", target.GetComponents<Component>().Select(c => c == null ? "missing" : c.GetType().Name))}");
                    Describe(result, "source", r.sharedMesh, r.bones);
                    var output = new Mesh();
                    Touma.MeshSimplification.Editor.EditorMeshSimplifier.Simplify(r.sharedMesh, new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = entry.TargetTriangleCount }, entry.Options, output);
                    Describe(result, "simplified " + entry.TargetTriangleCount, output, r.bones);
                    Object.DestroyImmediate(output);
                    foreach (var b in r.bones.Where(b => b != null).Take(40)) result.notes.Add($"  bone {Path(b, root)} scale {b.lossyScale} [{string.Join(",", b.GetComponents<Component>().Skip(1).Select(c => c == null ? "missing" : c.GetType().Name))}]");
                }
            }
        };
    }
}
