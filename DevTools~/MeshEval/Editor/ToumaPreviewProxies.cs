#nullable enable
// Development-only: "proxies" command. Writes the displayed geometry of the NDMF preview proxies whose name contains
// request.renderer (all scene avatars; told apart by their position), as name, vertices, triangles. args = output name.
using System.IO;
using System.Linq;
using nadena.dev.ndmf.preview;
using UnityEditor;
using UnityEngine;

namespace ToumaMeshEval
{
    [InitializeOnLoad]
    static class ToumaPreviewProxies
    {
        static ToumaPreviewProxies() => ToumaMeshEvalServer.Commands["proxies"] = (request, result, _) =>
        {
            using var w = new BinaryWriter(File.Create(Path.Combine(ToumaMeshEvalServer.Root, request.args + ".prx")));
            var names = request.renderer.Split(',');
            foreach (var r in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
            {
                if (r.sharedMesh == null || !names.Any(n => r.name.Contains(n)) || EditorUtility.IsPersistent(r)) continue;
                var original = NDMFPreview.GetOriginalObjectForProxy(r.gameObject);
                var root = original != null ? original.transform.root.name : "(original) " + r.transform.root.name;
                if (!root.Contains(request.avatar)) continue;
                var baked = new Mesh();
                r.BakeMesh(baked, true);
                var m = r.transform.localToWorldMatrix;
                var vertices = baked.vertices.Select(v => m.MultiplyPoint3x4(v)).ToArray();
                var triangles = r.sharedMesh.triangles;
                w.Write(root + "|" + r.name);
                w.Write(vertices.Length);
                foreach (var v in vertices) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
                w.Write(triangles.Length);
                foreach (var t in triangles) w.Write(t);
                result.notes.Add($"{root}|{r.name}|{r.sharedMesh.name}|v={vertices.Length}|tris={triangles.Length / 3}|enabled={r.enabled}|active={r.gameObject.activeInHierarchy}");
                Object.DestroyImmediate(baked);
            }
        };
    }
}
