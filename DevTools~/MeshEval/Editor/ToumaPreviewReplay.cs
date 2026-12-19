#nullable enable
// Development-only: performs typical edits on the previewed avatar, waits for the NDMF preview after each, and puts every
// value back. Command "replay" (args "verify" also checks every step against a computation from scratch).
// Record with ToumaPreviewProfiler and analyse with _eval/replay.py.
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
    public static class ToumaPreviewReplay
    {
        static IEnumerator? running;
        static double lastActivityTime;
        static long lastActivity;
        static readonly List<string> Log = new();

        static ToumaPreviewReplay()
        {
            ToumaMeshEvalServer.Commands["replay"] = (request, result, _) =>
            {
                if (running != null) throw new InvalidOperationException("already running");
                Log.Clear();
                File.Delete(LogPath);
                running = Run(request.args == "verify");
                EditorApplication.update += Step;
                result.notes.Add("started");
            };
        }

        static string LogPath => Path.Combine(ToumaMeshEvalServer.Root, "replay.txt");

        static void Step()
        {
            SceneView.RepaintAll();
            if (SceneView.lastActiveSceneView != null) SceneView.lastActiveSceneView.camera.Render(); // also while minimized
            var now = EditorApplication.timeSinceStartup;
            if (ToumaPreviewProfiler.Activity != lastActivity || ToumaPreviewProfiler.ActiveNodes > 0)
            {
                lastActivity = ToumaPreviewProfiler.Activity;
                lastActivityTime = now;
            }
            if (now - lastActivityTime < 1) return;
            lastActivityTime = now;
            var more = false;
            try
            {
                more = running!.MoveNext();
            }
            catch (Exception e)
            {
                Log.Add("FAILED " + e);
            }
            if (more) return;
            Log.Add("finished");
            running = null;
            EditorApplication.update -= Step;
            File.WriteAllLines(LogPath, Log);
        }

        static IEnumerator Run(bool verify)
        {
            var component = Object.FindObjectsOfType<AvatarMeshSimplifierTouma>().First();
            var root = component.GetComponentInParent<Animator>().gameObject;
            var serialized = new SerializedObject(component);
            var original = EditorJsonUtility.ToJson(component);
            SkinnedMeshRenderer Find(string name) => root.GetComponentsInChildren<SkinnedMeshRenderer>().First(r => r.name == name);
            SerializedProperty Entry(string name)
            {
                serialized.Update();
                for (int i = 0; i < component.Entries.Count; i++)
                {
                    var target = component.Entries[i].RendererObjectReference.Get(component);
                    if (target != null && target.name == name) return serialized.FindProperty("Entries").GetArrayElementAtIndex(i);
                }
                throw new InvalidOperationException(name);
            }
            void Do(string name, Action action)
            {
                ToumaPreviewProfiler.Mark(name);
                Log.Add(name);
                action();
            }
            IEnumerable Check()
            {
                if (verify) foreach (var _ in Verify(component, root)) yield return null;
            }

            yield return null;
            foreach (var _ in Check()) yield return null;

            var gloveTarget = Entry("glove").FindPropertyRelative("TargetTriangleCount").intValue;
            foreach (var target in new[] { gloveTarget - 200, gloveTarget - 400, gloveTarget })
            {
                Do("slider", () => { Entry("glove").FindPropertyRelative("TargetTriangleCount").intValue = target; serialized.ApplyModifiedProperties(); });
                yield return null;
                foreach (var _ in Check()) yield return null;
            }
            foreach (var option in new[] { "UseAttributeAwareError", "PreserveBorderEdges" })
            {
                for (int i = 0; i < 2; i++)
                {
                    Do("option", () => { var p = Entry("PrilBlouse_GEO").FindPropertyRelative("Options." + option); p.boolValue = !p.boolValue; serialized.ApplyModifiedProperties(); });
                    yield return null;
                    foreach (var _ in Check()) yield return null;
                }
            }
            for (int i = 0; i < 2; i++)
            {
                Do("fixed", () => { var p = Entry("PrilBlouse_GEO").FindPropertyRelative("Fixed"); p.boolValue = !p.boolValue; serialized.ApplyModifiedProperties(); });
                yield return null;
                foreach (var _ in Check()) yield return null;
            }
            for (int i = 0; i < 2; i++)
            {
                Do(component.AvoidLayerClipping ? "avoid clipping off" : "avoid clipping on",
                    () => { serialized.Update(); var p = serialized.FindProperty("AvoidLayerClipping"); p.boolValue = !p.boolValue; serialized.ApplyModifiedProperties(); });
                yield return null;
                foreach (var _ in Check()) yield return null;
            }

            var entries = component.Entries.ToList();
            Do("remove entry", () => { Undo.RecordObject(component, "replay"); component.Entries.RemoveAt(1); EditorUtility.SetDirty(component); });
            yield return null;
            foreach (var _ in Check()) yield return null;
            Do("restore entry", () => { Undo.RecordObject(component, "replay"); component.Entries = entries; EditorUtility.SetDirty(component); });
            yield return null;
            foreach (var _ in Check()) yield return null;

            var body = Find("BodySecondary");
            var weight = body.GetBlendShapeWeight(29);
            foreach (var value in new[] { weight > 50 ? weight - 20 : weight + 20, weight > 50 ? weight - 40 : weight + 40, weight })
            {
                Do("blend shape", () => { Undo.RecordObject(body, "replay"); body.SetBlendShapeWeight(29, value); });
                yield return null;
                foreach (var _ in Check()) yield return null;
            }

            var shoes = Find("Shoes_GEO");
            var materials = shoes.sharedMaterials;
            var other = materials.ToArray();
            other[0] = Find("glove").sharedMaterial;
            foreach (var set in new[] { other, materials })
            {
                Do("material", () => { Undo.RecordObject(shoes, "replay"); shoes.sharedMaterials = set; });
                yield return null;
                foreach (var _ in Check()) yield return null;
            }

            var hat = Find("Hat_GEO").gameObject;
            foreach (var active in new[] { false, true })
            {
                Do(active ? "show hat" : "hide hat", () => { Undo.RecordObject(hat, "replay"); hat.SetActive(active); });
                yield return null;
                foreach (var _ in Check()) yield return null;
            }

            Do("idle 8 s", () => { });
            for (int i = 0; i < 8; i++) yield return null;

            EditorType("Preview.ConstraintCache")?.GetMethod("Clear", Any).Invoke(null, null);
            foreach (var _ in TogglePreview("cold ")) yield return null;
            foreach (var _ in TogglePreview()) yield return null;
            foreach (var _ in Check()) yield return null;
            Log.Add(EditorJsonUtility.ToJson(component) == original ? "component restored" : "COMPONENT CHANGED");
        }

        static Type EditorType(string name) => typeof(LayerProximityWeights).Assembly.GetType("Touma.MeshSimplification.Ndmf.Editor." + name);
        static Type PreviewType => EditorType("Preview.AvatarMeshSimplifierToumaPreview");
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy;

        static IEnumerable TogglePreview(string prefix = "")
        {
            var node = (nadena.dev.ndmf.preview.TogglablePreviewNode)PreviewType.GetProperty("PreviewControlNode", Any).GetValue(null);
            foreach (var enabled in new[] { false, true })
            {
                ToumaPreviewProfiler.Mark(prefix + (enabled ? "preview on" : "preview off"));
                Log.Add(enabled ? "preview on" : "preview off");
                node.IsEnabled.Value = enabled;
                yield return null;
            }
        }

        static Dictionary<Renderer, string> Counts()
        {
            var result = new Dictionary<Renderer, string>();
            foreach (DictionaryEntry pair in (IDictionary)PreviewType.GetField("TriangleCountCache", Any).GetValue(null))
            {
                if (pair.Key is Renderer r && r != null) result[r] = pair.Value.ToString();
            }
            return result;
        }

        /// <summary>
        /// Compares the cached constraints with fresh ones, and the preview's triangle counts with a preview rebuilt from nothing.
        /// </summary>
        static IEnumerable Verify(AvatarMeshSimplifierTouma component, GameObject root)
        {
            var layers = LayerProximityWeights.CollectLayers(root);
            var get = EditorType("Preview.ConstraintCache")?.GetMethod("Get", Any);
            if (get != null)
            {
                var targets = layers.Where(r => component.Entries.Any(e => e.RendererObjectReference.Get(component) == r.gameObject)).ToList();
                var poses = PoseSampler.Sample(root, targets);
                var differences = 0;
                foreach (var target in targets)
                {
                    var cached = (VertexConstraints?)get.Invoke(null, new object[] { root, target, true, (Func<IEnumerable<Renderer>>)(() => targets) });
                    var fresh = LayerProximityWeights.ComputeConstraints(target, layers);
                    poses.TryGetValue(target, out var posed);
                    var same = Same(cached?.MaxDeviation, fresh?.MaxDeviation) && Same(cached?.FallbackMaxDeviation, fresh?.FallbackMaxDeviation)
                        && (cached?.PosePositions?.Length ?? 0) == (posed?.Length ?? 0)
                        && Enumerable.Range(0, posed?.Length ?? 0).All(i => cached!.PosePositions![i].SequenceEqual(posed![i]));
                    if (!same)
                    {
                        differences++;
                        Log.Add("   CONSTRAINTS DIFFER " + target.name);
                    }
                }
                Log.Add($"   constraints checked: {targets.Count}, different: {differences}");
            }

            var before = Counts();
            EditorType("Preview.ConstraintCache")?.GetMethod("Clear", Any).Invoke(null, null);
            foreach (var _ in TogglePreview()) yield return null;
            var after = Counts();
            var changed = after.Where(p => before.TryGetValue(p.Key, out var b) && b != p.Value).ToList();
            Log.Add($"   rebuilt from nothing: {after.Count} counts, {changed.Count} different " + string.Join(", ", changed.Select(p => $"{p.Key.name} {before[p.Key]}->{p.Value}")));
        }

        static bool Same(float[]? a, float[]? b) => a == null || b == null ? a == b : a.AsSpan().SequenceEqual(b);
    }
}
