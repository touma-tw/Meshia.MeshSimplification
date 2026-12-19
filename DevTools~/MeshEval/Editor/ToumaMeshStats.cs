// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
// Project-local analysis command: topology statistics of a renderer's mesh (dev only).
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ToumaMeshEval
{
    [InitializeOnLoad]
    static class ToumaMeshStats
    {
        static ToumaMeshStats()
        {
            ToumaMeshEvalServer.Commands["meshstats"] = (request, result, outDir) =>
            {
                Renderer renderer = null;
                for (int s = 0; s < SceneManager.sceneCount; s++)
                    foreach (var root in SceneManager.GetSceneAt(s).GetRootGameObjects())
                        if (root.name == request.avatar)
                            renderer = root.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r.name == request.renderer);
                var mesh = renderer is SkinnedMeshRenderer smr ? smr.sharedMesh : renderer.GetComponent<MeshFilter>().sharedMesh;
                var v = mesh.vertices;
                var tris = mesh.triangles;
                var exact = new Dictionary<Vector3, int>();
                var weld = new int[v.Length];
                for (int i = 0; i < v.Length; i++)
                {
                    if (!exact.TryGetValue(v[i], out var id)) exact[v[i]] = id = exact.Count;
                    weld[i] = id;
                }
                result.notes.Add($"vertices={v.Length} exactPositions={exact.Count} triangles={tris.Length / 3} submeshes={mesh.subMeshCount} bounds={mesh.bounds.size.ToString("F4")}");
                // near-coincident but not exact
                foreach (var tol in new[] { 1e-6f, 1e-5f, 1e-4f, 5e-4f })
                {
                    var cell = new Dictionary<Vector3Int, List<int>>();
                    var positions = exact.Keys.ToArray();
                    for (int i = 0; i < positions.Length; i++)
                    {
                        var c = Vector3Int.FloorToInt(positions[i] / tol);
                        if (!cell.TryGetValue(c, out var l)) cell[c] = l = new List<int>();
                        l.Add(i);
                    }
                    int pairs = 0;
                    var near = new HashSet<int>();
                    for (int i = 0; i < positions.Length; i++)
                    {
                        var c = Vector3Int.FloorToInt(positions[i] / tol);
                        for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
                            if (cell.TryGetValue(c + new Vector3Int(x, y, z), out var l))
                                foreach (var j in l)
                                    if (j > i && (positions[j] - positions[i]).sqrMagnitude <= tol * tol) { pairs++; near.Add(i); near.Add(j); }
                    }
                    result.notes.Add($"tol={tol}: nearPairs={pairs} positionsInvolved={near.Count}");
                }
                // border edges on the exactly welded mesh
                var edges = new Dictionary<(int, int), int>();
                for (int t = 0; t < tris.Length; t += 3)
                    for (int e = 0; e < 3; e++)
                    {
                        int a = weld[tris[t + e]], b = weld[tris[t + (e + 1) % 3]];
                        var key = a < b ? (a, b) : (b, a);
                        edges[key] = edges.TryGetValue(key, out var n) ? n + 1 : 1;
                    }
                int border = edges.Values.Count(n => n == 1), manifold = edges.Values.Count(n => n == 2), over = edges.Values.Count(n => n > 2);
                result.notes.Add($"weldedEdges={edges.Count} border={border} manifold={manifold} nonManifold={over}");
                // degenerate / tiny triangles
                int degenerate = 0;
                var areas = new List<float>();
                for (int t = 0; t < tris.Length; t += 3)
                {
                    var area = Vector3.Cross(v[tris[t + 1]] - v[tris[t]], v[tris[t + 2]] - v[tris[t]]).magnitude * 0.5f;
                    if (area < 1e-12f) degenerate++;
                    areas.Add(area);
                }
                areas.Sort();
                result.notes.Add($"degenerate={degenerate} areaP10={areas[areas.Count / 10]:E2} median={areas[areas.Count / 2]:E2} p90={areas[areas.Count * 9 / 10]:E2}");
                // connected components on welded mesh
                var parent = Enumerable.Range(0, exact.Count).ToArray();
                int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
                for (int t = 0; t < tris.Length; t += 3) { parent[Find(weld[tris[t]])] = Find(weld[tris[t + 1]]); parent[Find(weld[tris[t]])] = Find(weld[tris[t + 2]]); }
                var comp = new Dictionary<int, int>();
                for (int t = 0; t < tris.Length; t += 3) { var r = Find(weld[tris[t]]); comp[r] = comp.TryGetValue(r, out var n) ? n + 1 : 1; }
                var sizes = comp.Values.OrderByDescending(x => x).ToList();
                result.notes.Add($"components={sizes.Count} largest=[{string.Join(",", sizes.Take(15))}] singles<=12tris={sizes.Count(x => x <= 12)}");
                result.state = "done";
            };
            ToumaMeshEvalServer.Commands["components"] = (request, result, outDir) =>
            {
                for (int s = 0; s < SceneManager.sceneCount; s++)
                    foreach (var root in SceneManager.GetSceneAt(s).GetRootGameObjects())
                        if (root.name == request.avatar)
                        {
                            foreach (var c in root.GetComponentsInChildren<Component>(true))
                            {
                                if (c == null) continue;
                                var t = c.GetType().FullName;
                                if (c is SkinnedMeshRenderer smr0 && c.gameObject.name == request.renderer)
                                    for (int k = 0; k < smr0.sharedMesh.blendShapeCount; k++)
                                        result.notes.Add($"  shape {smr0.sharedMesh.GetBlendShapeName(k)} = {smr0.GetBlendShapeWeight(k)}");
                                if (c.gameObject.name == request.renderer || t.Contains("Remove") || t.Contains("Removal") || t.Contains("Shrink") || t.Contains("Mask"))
                                    result.notes.Add($"{c.gameObject.name} ({(c.gameObject.activeInHierarchy ? "active" : "inactive")}): {t} enabled={(c is Behaviour b ? b.enabled.ToString() : "-")}");
                            }
                        }
                result.state = "done";
            };
            ToumaMeshEvalServer.Commands["refreshEntries"] = (request, result, outDir) =>
            {
                var type = System.Type.GetType("Touma.MeshSimplification.Ndmf.Editor.InactiveRendererVisibility, Touma.MeshSimplification.Ndmf.Editor", true);
                for (int s = 0; s < SceneManager.sceneCount; s++)
                    foreach (var root in SceneManager.GetSceneAt(s).GetRootGameObjects())
                        if (root.name == request.avatar)
                            foreach (var component in root.GetComponentsInChildren<Touma.MeshSimplification.Ndmf.AvatarMeshSimplifierTouma>(true))
                            {
                                var predicate = (System.Func<Renderer, bool>)type.GetMethod("Create").Invoke(null, new object[] { component.gameObject });
                                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                                    if (!r.gameObject.activeInHierarchy && (r is SkinnedMeshRenderer || r is MeshRenderer))
                                    {
                                        var chain = new List<string>();
                                        for (var t = r.transform; t != null && t != root.transform; t = t.parent) if (!t.gameObject.activeSelf) chain.Add("'" + t.name + "'");
                                        result.notes.Add($"inactive {r.GetType().Name} '{r.name}' tris={(r is SkinnedMeshRenderer sm ? sm.sharedMesh?.triangles.Length / 3 : r.GetComponent<MeshFilter>()?.sharedMesh?.triangles.Length / 3)}: showable={predicate(r)} inactiveChain={string.Join(",", chain)}");
                                        foreach (var c in root.GetComponentsInChildren<Component>(true))
                                        {
                                            if (c == null || c is Transform) continue;
                                            using var so = new SerializedObject(c); var it = so.GetIterator();
                                            while (it.Next(true))
                                                if (it.propertyType == SerializedPropertyType.ObjectReference && it.objectReferenceValue != null
                                                    && (it.objectReferenceValue == r.gameObject || (it.objectReferenceValue is Component oc && oc != null && oc.gameObject == r.gameObject))
                                                    && !c.transform.IsChildOf(r.transform))
                                                { result.notes.Add($"   ref by {c.gameObject.name}/{c.GetType().Name}.{it.propertyPath}"); break; }
                                        }
                                    }
                                if (request.args == "apply") { Undo.RecordObject(component, "Refresh entries"); component.RefreshEntries(predicate); }
                            }
                result.state = "done";
            };
            ToumaMeshEvalServer.Commands["buildcount"] = (request, result, outDir) =>
            {
                GameObject source = null;
                for (int s = 0; s < SceneManager.sceneCount; s++)
                    foreach (var root in SceneManager.GetSceneAt(s).GetRootGameObjects())
                        if (root.name == request.avatar) source = root;
                foreach (var mb in source.GetComponentsInChildren<MonoBehaviour>(true))
                    if (mb != null && mb.GetType().FullName.Contains("VRCFury")) { result.notes.Add($"vrcfury|{mb.name}|{mb.GetType().Name}"); }
                var built = nadena.dev.ndmf.AvatarProcessor.ManualProcessAvatar(source);
                try
                {
                    long total = 0;
                    foreach (var r in built.GetComponentsInChildren<Renderer>(true))
                    {
                        if (!(r is SkinnedMeshRenderer || r is MeshRenderer)) continue;
                        var mesh = r is SkinnedMeshRenderer sm ? sm.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
                        long tris = 0;
                        if (mesh != null) for (int i = 0; i < mesh.subMeshCount; i++) if (mesh.GetTopology(i) == MeshTopology.Triangles) tris += mesh.GetIndexCount(i) / 3;
                        total += tris;
                        result.notes.Add($"built|{r.name}|active={(r.gameObject.activeInHierarchy ? 1 : 0)}|{tris}");
                    }
                    result.notes.Add($"total|{total}");
                }
                finally { Object.DestroyImmediate(built); }
                result.state = "done";
            };
            ToumaMeshEvalServer.Commands["vrcfury"] = (request, result, outDir) =>
            {
                for (int s = 0; s < SceneManager.sceneCount; s++)
                    foreach (var root in SceneManager.GetSceneAt(s).GetRootGameObjects())
                        if (root.name == request.avatar)
                            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                            {
                                if (mb == null || !mb.GetType().FullName.Contains("VRCFury")) continue;
                                var path = new List<string>(); for (var t = mb.transform; t != null && t != root.transform; t = t.parent) path.Insert(0, (t.gameObject.activeSelf ? "" : "!") + t.name);
                                using var so = new SerializedObject(mb); var it = so.GetIterator(); var types = new List<string>(); var refs = new List<string>();
                                while (it.Next(true))
                                {
                                    if (it.propertyType == SerializedPropertyType.ManagedReference && !string.IsNullOrEmpty(it.managedReferenceFullTypename)) types.Add(it.managedReferenceFullTypename.Split(' ').Last().Split('.').Last());
                                    if (it.propertyType == SerializedPropertyType.ObjectReference && it.objectReferenceValue is GameObject g) refs.Add(g.name);
                                    if (it.propertyType == SerializedPropertyType.String && it.name.ToLower().Contains("path") && it.stringValue != "") refs.Add("path:" + it.stringValue);
                                    if (it.propertyType == SerializedPropertyType.Boolean && (it.name.Contains("default") || it.name.Contains("Default"))) refs.Add(it.name + "=" + it.boolValue);
                                }
                                result.notes.Add($"{string.Join("/", path)} :: {string.Join(",", types.Distinct())} :: {string.Join(",", refs.Distinct().Take(8))}");
                            }
                result.state = "done";
            };
            ToumaMeshEvalServer.Commands["previewcache"] = (request, result, outDir) =>
            {
                var asm = System.AppDomain.CurrentDomain.GetAssemblies().First(x => x.GetName().Name == "Touma.MeshSimplification.Ndmf.Editor");
                var cache = (System.Collections.IDictionary)asm.GetType("Touma.MeshSimplification.Ndmf.Editor.Preview.AvatarMeshSimplifierToumaPreview")
                    .GetField("TriangleCountCache", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.FlattenHierarchy).GetValue(null);
                var removal = asm.GetType("Touma.MeshSimplification.Ndmf.Editor.AaoMeshRemoval").GetMethod("CreateRemainingMesh");
                for (int s = 0; s < SceneManager.sceneCount; s++)
                    foreach (var root in SceneManager.GetSceneAt(s).GetRootGameObjects())
                        if (root.name == request.avatar)
                            foreach (var component in root.GetComponentsInChildren<Touma.MeshSimplification.Ndmf.AvatarMeshSimplifierTouma>(true))
                                foreach (var entry in component.Entries)
                                {
                                    var go = entry.RendererObjectReference.Get(component);
                                    if (go == null || !go.TryGetComponent<Renderer>(out var r)) continue;
                                    var mesh = r is SkinnedMeshRenderer sm ? sm.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
                                    if (mesh == null) continue;
                                    int Tri(Mesh m) { long t = 0; for (int i = 0; i < m.subMeshCount; i++) t += m.GetIndexCount(i) / 3; return (int)t; }
                                    var remaining = (Mesh)removal.Invoke(null, new object[] { r, mesh });
                                    var aao = remaining != null ? Tri(remaining) : Tri(mesh);
                                    if (remaining != null) Object.DestroyImmediate(remaining);
                                    var cached = cache.Contains(r) ? cache[r].ToString() : "-";
                                    result.notes.Add($"{r.name}|src={Tri(mesh)}|aaoRemaining={aao}|target={entry.TargetTriangleCount}|cache={cached}");
                                }
                result.state = "done";
            };
            ToumaMeshEvalServer.Commands["migratetest"] = (request, result, outDir) =>
            {
                // args: "" = list avatars with an old cascading component; "<avatar>" = migrate a clone and compare.
                var oldType = System.AppDomain.CurrentDomain.GetAssemblies().SelectMany(x => { try { return x.GetTypes(); } catch { return new System.Type[0]; } })
                    .First(t => t.Name == "MeshiaCascadingAvatarMeshSimplifier");
                for (int s = 0; s < SceneManager.sceneCount; s++)
                    foreach (var root in SceneManager.GetSceneAt(s).GetRootGameObjects())
                    {
                        var olds = root.GetComponentsInChildren(oldType, true);
                        if (olds.Length == 0) continue;
                        if (string.IsNullOrEmpty(request.args)) { result.notes.Add($"{root.name}: old={olds.Length}"); continue; }
                        if (root.name != request.args) continue;
                        var clone = Object.Instantiate(root);
                        clone.name = root.name + "__migratetest";
                        try
                        {
                            var old = clone.GetComponentsInChildren(oldType, true)[0];
                            var so = new SerializedObject(old);
                            var entries = so.FindProperty("Entries");
                            var before = new Dictionary<string, int>();
                            var extra = new Dictionary<string, string>();
                            var oldBudget = so.FindProperty("TargetTriangleCount").intValue;
                            for (int i = 0; i < entries.arraySize; i++)
                            {
                                var e = entries.GetArrayElementAtIndex(i);
                                before[e.FindPropertyRelative("RendererObjectReference.referencePath").stringValue] = e.FindPropertyRelative("TargetTriangleCount").intValue;
                                extra[e.FindPropertyRelative("RendererObjectReference.referencePath").stringValue] =
                                    $"{e.FindPropertyRelative("Enabled").boolValue}|{e.FindPropertyRelative("Fixed").boolValue}|{e.FindPropertyRelative("PreserveBorderEdgesBones").ulongValue}|{e.FindPropertyRelative("Options.PreserveBorderEdges").boolValue}|{e.FindPropertyRelative("Options.UseAttributeAwareError").boolValue}|{e.FindPropertyRelative("Options.MinNormalDot").floatValue}";
                            }
                            var tool = System.Type.GetType("Touma.MeshSimplification.Ndmf.Editor.SettingsMigrationTool, Touma.MeshSimplification.Ndmf.Editor", true);
                            var migrate = tool.GetMethod("MigrateOne", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                            var report = new System.Text.StringBuilder(); object[] args = { old, report, 0 };
                            migrate.Invoke(null, args);
                            var dst = clone.GetComponentInChildren<Touma.MeshSimplification.Ndmf.AvatarMeshSimplifierTouma>(true);
                            int same = 0, diff = 0, missing = 0;
                            foreach (var kv in before)
                            {
                                var entry = dst.Entries.FirstOrDefault(x => x.RendererObjectReference.referencePath == kv.Key);
                                if (entry == null) { missing++; result.notes.Add($"  missing {kv.Key}"); continue; }
                                var got = $"{entry.Enabled}|{entry.Fixed}|{entry.PreserveBorderEdgesBones}|{entry.Options.PreserveBorderEdges}|{entry.Options.UseAttributeAwareError}|{entry.Options.MinNormalDot}";
                                if (got != extra[kv.Key]) result.notes.Add($"  fields {kv.Key}: old={extra[kv.Key]} new={got}");
                                if (entry.TargetTriangleCount == kv.Value) same++; else { diff++; if (diff <= 8) result.notes.Add($"  diff {kv.Key}: old={kv.Value} new={entry.TargetTriangleCount}"); }
                            }
                            result.notes.Add($"budget old={oldBudget} new={dst.TargetTriangleCount}");
                            result.notes.Add($"{root.name}: oldEntries={before.Count} newEntries={dst.Entries.Count} same={same} diff={diff} missing={missing}");
                        }
                        finally { Object.DestroyImmediate(clone); }
                    }
                result.state = "done";
            };
            ToumaMeshEvalServer.Commands["migrationcheck"] = (request, result, outDir) =>
            {
                // For scene avatars that now carry the Touma component: does their prefab source still hold the old
                // component with settings? args "restore:<avatar>" copies the old settings onto the scene component.
                var oldType = System.AppDomain.CurrentDomain.GetAssemblies().SelectMany(x => { try { return x.GetTypes(); } catch { return new System.Type[0]; } })
                    .First(t => t.Name == "MeshiaCascadingAvatarMeshSimplifier");
                var tool = System.Type.GetType("Touma.MeshSimplification.Ndmf.Editor.SettingsMigrationTool, Touma.MeshSimplification.Ndmf.Editor", true);
                var copy = tool.GetMethod("CopyFields", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                for (int s = 0; s < SceneManager.sceneCount; s++)
                    foreach (var root in SceneManager.GetSceneAt(s).GetRootGameObjects())
                    {
                        var dst = root.GetComponentInChildren<Touma.MeshSimplification.Ndmf.AvatarMeshSimplifierTouma>(true);
                        if (dst == null || root.GetComponentsInChildren(oldType, true).Length > 0) continue;
                        var sourceRoot = PrefabUtility.GetCorrespondingObjectFromSource(root);
                        if (sourceRoot == null) continue;
                        var olds = sourceRoot.GetComponentsInChildren(oldType, true);
                        if (olds.Length == 0) continue;
                        var oldSo = new SerializedObject(olds[0]);
                        var entries = oldSo.FindProperty("Entries");
                        int diff = 0, fresh = 0, total = entries.arraySize;
                        for (int i = 0; i < total; i++)
                        {
                            var e = entries.GetArrayElementAtIndex(i);
                            var path = e.FindPropertyRelative("RendererObjectReference.referencePath").stringValue;
                            var t = e.FindPropertyRelative("TargetTriangleCount").intValue;
                            var n = dst.Entries.FirstOrDefault(x => x.RendererObjectReference.referencePath == path);
                            if (n == null || n.TargetTriangleCount != t) diff++;
                        }
                        foreach (var n in dst.Entries) { var go = n.RendererObjectReference.Get(dst); var r = go != null ? go.GetComponent<Renderer>() : null; var m = r is SkinnedMeshRenderer sm ? sm.sharedMesh : r != null ? r.GetComponent<MeshFilter>()?.sharedMesh : null; if (m != null && n.TargetTriangleCount == m.triangles.Length / 3) fresh++; }
                        result.notes.Add($"{root.name}: prefab={AssetDatabase.GetAssetPath(sourceRoot)} oldEntries={total} newEntries={dst.Entries.Count} differ={diff} newAtFullCount={fresh}");
                        if (request.args == "restore:" + root.name)
                        {
                            // Only entries the inspector recreated at full count take the old settings; values changed since stay.
                            var copyByName = tool.GetMethod("CopyByName", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                            var dstSo = new SerializedObject(dst);
                            var dstEntries = dstSo.FindProperty("Entries");
                            for (int i = 0; i < dstEntries.arraySize; i++)
                            {
                                var ne = dstEntries.GetArrayElementAtIndex(i);
                                var path = ne.FindPropertyRelative("RendererObjectReference.referencePath").stringValue;
                                var go = dst.Entries[i].RendererObjectReference.Get(dst);
                                var r = go != null ? go.GetComponent<Renderer>() : null;
                                var m = r is SkinnedMeshRenderer sm2 ? sm2.sharedMesh : r != null ? r.GetComponent<MeshFilter>()?.sharedMesh : null;
                                var full = m != null ? m.triangles.Length / 3 : -1;
                                var current = ne.FindPropertyRelative("TargetTriangleCount").intValue;
                                SerializedProperty match = null;
                                for (int j = 0; j < entries.arraySize; j++)
                                    if (entries.GetArrayElementAtIndex(j).FindPropertyRelative("RendererObjectReference.referencePath").stringValue == path) match = entries.GetArrayElementAtIndex(j);
                                if (match == null) { result.notes.Add($"  keep {path}: {current} (not in the old settings)"); continue; }
                                var oldTarget = match.FindPropertyRelative("TargetTriangleCount").intValue;
                                if (current != full) { result.notes.Add($"  keep {path}: {current} (changed after migration; old was {oldTarget})"); continue; }
                                copyByName.Invoke(null, new object[] { match, ne });
                                result.notes.Add($"  restore {path}: {current} -> {oldTarget}");
                            }
                            dstSo.ApplyModifiedProperties();
                        }
                    }
                result.state = "done";
            };
            ToumaMeshEvalServer.Commands["deviation"] = (request, result, outDir) =>
            {
                Renderer renderer = null;
                for (int s = 0; s < SceneManager.sceneCount; s++)
                    foreach (var root in SceneManager.GetSceneAt(s).GetRootGameObjects())
                        if (root.name == request.avatar)
                            renderer = root.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r.name == request.renderer);
                var mesh = ((SkinnedMeshRenderer)renderer).sharedMesh;
                foreach (var variant in request.variants)
                {
                    var options = Touma.MeshSimplification.MeshSimplifierOptions.Default;
                    var box = new OptBox { o = options };
                    JsonUtility.FromJsonOverwrite("{\"o\":" + variant.options + "}", box);
                    var simplified = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                    Touma.MeshSimplification.Editor.EditorMeshSimplifier.Simplify(mesh,
                        new Touma.MeshSimplification.MeshSimplificationTarget { Kind = Touma.MeshSimplification.MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = request.targetTriangles },
                        box.o, simplified);
                    Report(result, variant.name, mesh, simplified);
                    Report(result, variant.name + "+shapes", WithShapes(mesh, (SkinnedMeshRenderer)renderer), WithShapes(simplified, (SkinnedMeshRenderer)renderer));
                    Object.DestroyImmediate(simplified);
                }
                result.state = "done";
            };
        }

        static Mesh WithShapes(Mesh mesh, SkinnedMeshRenderer source)
        {
            var copy = Object.Instantiate(mesh);
            var v = mesh.vertices; var delta = new Vector3[v.Length]; var dn = new Vector3[v.Length]; var dt = new Vector3[v.Length];
            for (int k = 0; k < mesh.blendShapeCount; k++)
            {
                var si = source.sharedMesh.GetBlendShapeIndex(mesh.GetBlendShapeName(k));
                var w = si >= 0 ? source.GetBlendShapeWeight(si) / 100f : 0f;
                if (w == 0) continue;
                mesh.GetBlendShapeFrameVertices(k, mesh.GetBlendShapeFrameCount(k) - 1, delta, dn, dt);
                for (int i = 0; i < v.Length; i++) v[i] += delta[i] * w;
            }
            copy.vertices = v;
            return copy;
        }

        [System.Serializable] class OptBox { public Touma.MeshSimplification.MeshSimplifierOptions o; }

        static float PointTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            var ab = b - a; var ac = c - a; var ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return (p - a).magnitude;
            var bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return (p - b).magnitude;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return (p - (a + ab * (d1 / (d1 - d3)))).magnitude;
            var cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return (p - c).magnitude;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return (p - (a + ac * (d2 / (d2 - d6)))).magnitude;
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return (p - (b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6))))).magnitude;
            float denom = 1f / (va + vb + vc);
            return (p - (a + ab * (vb * denom) + ac * (vc * denom))).magnitude;
        }

        static float[] Distances(Vector3[] points, Vector3[] v, int[] t, float cellSize)
        {
            var grid = new Dictionary<Vector3Int, List<int>>();
            for (int i = 0; i < t.Length; i += 3)
            {
                var min = Vector3.Min(Vector3.Min(v[t[i]], v[t[i + 1]]), v[t[i + 2]]);
                var max = Vector3.Max(Vector3.Max(v[t[i]], v[t[i + 1]]), v[t[i + 2]]);
                var lo = Vector3Int.FloorToInt(min / cellSize); var hi = Vector3Int.FloorToInt(max / cellSize);
                for (int x = lo.x; x <= hi.x; x++) for (int y = lo.y; y <= hi.y; y++) for (int z = lo.z; z <= hi.z; z++)
                {
                    var k = new Vector3Int(x, y, z);
                    if (!grid.TryGetValue(k, out var l)) grid[k] = l = new List<int>();
                    l.Add(i);
                }
            }
            var result = new float[points.Length];
            for (int p = 0; p < points.Length; p++)
            {
                var c = Vector3Int.FloorToInt(points[p] / cellSize);
                float best = float.MaxValue;
                for (int r = 0; r < 6 && best > (r - 1) * cellSize; r++)
                    for (int x = -r; x <= r; x++) for (int y = -r; y <= r; y++) for (int z = -r; z <= r; z++)
                    {
                        if (Mathf.Max(Mathf.Abs(x), Mathf.Max(Mathf.Abs(y), Mathf.Abs(z))) != r) continue;
                        if (!grid.TryGetValue(c + new Vector3Int(x, y, z), out var l)) continue;
                        foreach (var i in l) best = Mathf.Min(best, PointTriangle(points[p], v[t[i]], v[t[i + 1]], v[t[i + 2]]));
                    }
                result[p] = best;
            }
            return result;
        }

        static void Report(EvalResult result, string name, Mesh original, Mesh simplified)
        {
            var ov = original.vertices; var ot = original.triangles;
            var sv = simplified.vertices; var st = simplified.triangles;
            var d = Distances(ov, sv, st, 0.004f);
            // components on exactly welded original
            var exact = new Dictionary<Vector3, int>(); var weld = new int[ov.Length];
            for (int i = 0; i < ov.Length; i++) { if (!exact.TryGetValue(ov[i], out var id)) exact[ov[i]] = id = exact.Count; weld[i] = id; }
            var parent = Enumerable.Range(0, exact.Count).ToArray();
            int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
            for (int i = 0; i < ot.Length; i += 3) { parent[Find(weld[ot[i]])] = Find(weld[ot[i + 1]]); parent[Find(weld[ot[i]])] = Find(weld[ot[i + 2]]); }
            var groups = Enumerable.Range(0, ov.Length).GroupBy(i => Find(weld[i]));
            var sorted = d.OrderBy(x => x).ToArray();
            var back = Distances(sv, ov, ot, 0.004f).OrderBy(x => x).ToArray();
            result.notes.Add($"[{name}] simp->orig p99={back[back.Length * 99 / 100] * 1000:F3} max={back[^1] * 1000:F3}mm");
            var sn = simplified.normals; var on = original.normals;
            // normal deviation: for each original vertex, nearest simplified vertex normal (rough)
            result.notes.Add($"[{name}] tris={st.Length / 3} orig->simp mean={d.Average() * 1000:F3}mm p95={sorted[sorted.Length * 95 / 100] * 1000:F3} p99={sorted[sorted.Length * 99 / 100] * 1000:F3} max={sorted[^1] * 1000:F3}");
            var comps = new List<(float score, string text)>();
            foreach (var g in groups)
            {
                var idx = g.ToArray();
                var b = new Bounds(ov[idx[0]], Vector3.zero); foreach (var i in idx) b.Encapsulate(ov[i]);
                var ds = idx.Select(i => d[i]).OrderBy(x => x).ToArray();
                var worst = idx.OrderByDescending(i => d[i]).First();
                comps.Add((ds.Sum(), $"  comp verts={idx.Length} size={b.size.magnitude * 1000:F0}mm center={b.center.ToString("F3")} mean={ds.Average() * 1000:F3} p95={ds[ds.Length * 95 / 100] * 1000:F3} max={ds[^1] * 1000:F3} worstAt={ov[worst].ToString("F3")}"));
            }
            foreach (var c in comps.OrderByDescending(c => c.score).Take(12)) result.notes.Add(c.text);
        }
    }
}
