#nullable enable
// Development-only: runs the VRChat upload preprocessing (VRCFury, NDMF, Avatar Optimizer) on a clone of an avatar and
// reports, per renderer, what the simplifier received and produced, next to the preview's count. Command "buildcheck".
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Touma.MeshSimplification;
using Touma.MeshSimplification.Ndmf;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ToumaMeshEval
{
    [InitializeOnLoad]
    public static class ToumaBuildCheck
    {
        static readonly List<string> Seen = new();

        static double repaintUntil;

        static ToumaBuildCheck()
        {
            ToumaMeshEvalServer.Commands["buildcheck"] = BuildCheck;
            ToumaMeshEvalServer.Commands["patterncache"] = PatternCache;
            // The preview only runs while a scene view is drawn, which does not happen by itself in the background.
            ToumaMeshEvalServer.Commands["repaint"] = (_, result, _) =>
            {
                repaintUntil = EditorApplication.timeSinceStartup + 5;
                result.notes.Add($"scene views {SceneView.sceneViews.Count}");
            };
            EditorApplication.update += () =>
            {
                // Rendering the camera directly also works while the editor window is minimized.
                if (EditorApplication.timeSinceStartup < repaintUntil && SceneView.lastActiveSceneView != null) SceneView.lastActiveSceneView.camera.Render();
            };
        }

        static void BuildCheck(EvalRequest request, EvalResult result, string outDir) 
        {
            var harmony = new Harmony("touma.build-check");
            var simplify = AccessTools.TypeByName("Touma.MeshSimplification.Editor.EditorMeshSimplifier").GetMethods(AccessTools.allDeclared)
                .First(m => m.Name == "SimplifyBatch" && m.GetParameters().Length == 2);
            harmony.Patch(simplify, prefix: new HarmonyMethod(typeof(ToumaBuildCheck).GetMethod(nameof(Before), BindingFlags.Static | BindingFlags.NonPublic)),
                postfix: new HarmonyMethod(typeof(ToumaBuildCheck).GetMethod(nameof(After), BindingFlags.Static | BindingFlags.NonPublic)));
            Seen.Clear();
            ToumaPreviewCapture.Names = (request.renderer ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            var source = Object.FindObjectsOfType<AvatarMeshSimplifierTouma>().Select(c => c.GetComponentInParent<Animator>().gameObject).First(o => string.IsNullOrEmpty(request.avatar) || o.name == request.avatar);
            clone = Object.Instantiate(source);
            clone.name = source.name + "(Clone)";
            try
            {
                if (request.args == "vrcfury") UseVrcFury(result);
                if (request.args == "border")
                    foreach (var entry in clone.GetComponentInChildren<AvatarMeshSimplifierTouma>(true).Entries) entry.Options.PreserveBorderEdges = true;
                // "hair:Back=8700,Front=5100": those entries with Preserve Hair Strands and the given targets.
                if (request.args.StartsWith("hair:"))
                    foreach (var pair in request.args.Substring(5).Split(',').Select(p => p.Split('=')))
                        foreach (var component2 in clone.GetComponentsInChildren<AvatarMeshSimplifierTouma>(true))
                            foreach (var entry in component2.Entries.Where(e => e.RendererObjectReference.Get(component2) is { } o && o.name == pair[0]))
                            {
                                entry.Options.PreserveHairStrands = true;
                                entry.TargetTriangleCount = int.Parse(pair[1]);
                            }
                // "pattern:Suit=9000": those entries with Preserve Patterns and the given targets; the preview's weights are compared.
                PreviewWeights.Clear();
                if (request.args.StartsWith("pattern:"))
                    foreach (var pair in request.args.Substring(8).Split(',').Select(p => p.Split('=')))
                    {
                        foreach (var component2 in clone.GetComponentsInChildren<AvatarMeshSimplifierTouma>(true))
                            foreach (var entry in component2.Entries.Where(e => e.RendererObjectReference.Get(component2) is { } o && o.name == pair[0]))
                            {
                                entry.Enabled = true;
                                entry.Options.PreservePatterns = true;
                                entry.TargetTriangleCount = int.Parse(pair[1]);
                            }
                        var original = source.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.name == pair[0]).OrderByDescending(r => r.gameObject.activeInHierarchy).First();
                        PreviewWeights[original.sharedMesh.vertexCount] = (pair[0], CachedPatterns(original, null)?.Weights);
                    }
                Predicted.Clear();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var component = clone.GetComponentInChildren<AvatarMeshSimplifierTouma>(true);
                var map = AccessTools.TypeByName("Touma.MeshSimplification.Ndmf.Editor.MergedBones")?.GetMethod("Find").Invoke(null, new object[] { clone });
                if (map != null)
                {
                    var first = clock.Elapsed.TotalMilliseconds;
                    clock.Restart();
                    AccessTools.TypeByName("Touma.MeshSimplification.Ndmf.Editor.MergedBones").GetMethod("Find").Invoke(null, new object[] { clone });
                    result.notes.Add($"map first {first:F1} ms, again {clock.Elapsed.TotalMilliseconds:F1} ms, {((IDictionary)map.GetType().GetField("Targets").GetValue(map)).Count} bones");
                    var resolve = (Func<Transform, Transform>)Delegate.CreateDelegate(typeof(Func<Transform, Transform>), map, "Resolve");
                    var get = AccessTools.TypeByName("Touma.MeshSimplification.Ndmf.Editor.ProtectedBones").GetMethod("Get");
                    foreach (var entry in component.Entries)
                    {
                        var target = entry.RendererObjectReference.Get(component);
                        if (target != null) Predicted[target.name] = Set((BitArray?)get.Invoke(null, new object?[] { clone, component, entry, resolve, null }));
                    }
                }
                PosesBefore.Clear();
                foreach (var (r, p) in Touma.MeshSimplification.Ndmf.Editor.PoseSampler.Sample(clone, clone.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => ToumaPreviewCapture.Names.Contains(r.name))))
                    PosesBefore[r.name] = p;
                var callbacks = AccessTools.TypeByName("VRC.SDKBase.Editor.BuildPipeline.VRCBuildPipelineCallbacks");
                var ok = callbacks.GetMethod("OnPreprocessAvatar", BindingFlags.Static | BindingFlags.Public).Invoke(null, new object[] { clone });
                result.notes.Add($"preprocess ok={ok}");
                result.notes.AddRange(Seen);
                long total = 0;
                foreach (var renderer in clone.GetComponentsInChildren<Renderer>(true))
                {
                    var count = Triangles(MeshOf(renderer));
                    if (count == 0) continue;
                    total += count;
                    result.notes.Add($"final|{renderer.name}|{count}|active={renderer.gameObject.activeInHierarchy}");
                }
                result.notes.Add($"final total|{total}");
            }
            finally
            {
                harmony.UnpatchAll("touma.build-check");
                if (clone != null) Object.DestroyImmediate(clone);
            }
        }

        static readonly Dictionary<int, (string Name, float[]? Weights)> PreviewWeights = new();

        static readonly Lazy<MethodInfo> getPatterns = new(() => AccessTools.TypeByName("Touma.MeshSimplification.Ndmf.Editor.Preview.ConstraintCache").GetMethod("GetPatterns"));

        /// <summary>The constraints as the preview gets them.</summary>
        static VertexConstraints? CachedPatterns(Renderer renderer, VertexConstraints? constraints)
            => (VertexConstraints?)getPatterns.Value.Invoke(null, new object?[] { renderer, constraints });

        /// <summary>"patterncache": cost of the preview's pattern constraints, and whether they follow the material (on a hidden copy).</summary>
        static void PatternCache(EvalRequest request, EvalResult result, string outDir)
        {
            var source = Object.FindObjectsOfType<Animator>(true).First(a => a.name == request.avatar).GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.name == request.renderer).OrderByDescending(r => r.gameObject.activeInHierarchy).First();
            var copy = new GameObject("ToumaPatternCopy") { hideFlags = HideFlags.HideAndDontSave };
            var material = new Material(source.sharedMaterial) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var renderer = copy.AddComponent<SkinnedMeshRenderer>();
                renderer.sharedMesh = source.sharedMesh;
                renderer.sharedMaterial = material;
                VertexConstraints? last = null;
                void Step(string name)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var now = CachedPatterns(renderer, null);
                    result.notes.Add($"{name}: {clock.Elapsed.TotalMilliseconds:F2} ms, same instance {ReferenceEquals(now, last)}, preferred {(now?.Weights == null ? "none" : now.Weights.Count(w => w > 1f).ToString())} of {source.sharedMesh.vertexCount}");
                    last = now;
                }
                void Time(string name, Action action) { var clock = System.Diagnostics.Stopwatch.StartNew(); action(); result.notes.Add($"  {name} {clock.Elapsed.TotalMilliseconds:F3} ms"); }
                var mesh = renderer.sharedMesh;
                Time("dirty count", () => EditorUtility.GetDirtyCount(mesh)); Time("bounds", () => _ = mesh.bounds); Time($"{mesh.blendShapeCount} shapes", () => { for (int i = 0; i < mesh.blendShapeCount; i++) renderer.GetBlendShapeWeight(i); });
                Time("texture hash", () => _ = material.mainTexture.imageContentsHash); Time("update count", () => _ = material.mainTexture.updateCount);
                _ = getPatterns.Value;
                Step("first"); Step("again"); Step("again");
                material.SetColor("_Color", Color.gray); Step("other color (not read)");
                material.SetTextureOffset("_MainTex", new Vector2(0.25f, 0f)); Step("moved texture");
                material.SetTexture("_MainTex", null); Step("no texture");
            }
            finally
            {
                Object.DestroyImmediate(copy);
                Object.DestroyImmediate(material);
            }
        }

        static GameObject? clone;
        static readonly Dictionary<string, int> Predicted = new();
        static readonly Dictionary<string, Vector3[][]> PosesBefore = new();

        static int Set(BitArray? bits) => bits == null ? 0 : bits.Cast<bool>().Count(b => b);

        /// <summary>Replaces every Merge Armature with the equivalent VRCFury Armature Link.</summary>
        static void UseVrcFury(EvalResult result)
        {
            var create = AccessTools.TypeByName("com.vrcfury.api.FuryComponents").GetMethod("CreateArmatureLink");
            foreach (var merge in clone!.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>(true))
            {
                var target = merge.mergeTargetObject;
                if (target == null || !merge.gameObject.activeInHierarchy) continue;
                foreach (Transform hips in merge.transform)
                {
                    if (!hips.name.Contains("Hips")) continue;
                    var link = create.Invoke(null, new object[] { hips.gameObject });
                    link.GetType().GetMethods().First(m => m.Name == "LinkTo" && m.GetParameters()[0].ParameterType == typeof(HumanBodyBones)).Invoke(link, new object[] { HumanBodyBones.Hips, "" });
                    var model = AccessTools.Field(link.GetType(), "c").GetValue(link);
                    foreach (var option in new[] { "recursive", "alignPosition", "alignRotation", "alignScale" }) AccessTools.Field(model.GetType(), option).SetValue(model, true);
                    result.notes.Add("linked " + merge.name + "/" + hips.name);
                }
                Object.DestroyImmediate(merge);
            }
        }

        static Mesh? MeshOf(Renderer renderer) => renderer is SkinnedMeshRenderer s ? s.sharedMesh : renderer.TryGetComponent<MeshFilter>(out var f) ? f.sharedMesh : null;

        static long Triangles(Mesh? mesh)
        {
            long count = 0;
            if (mesh != null) for (int i = 0; i < mesh.subMeshCount; i++) count += mesh.GetIndexCount(i) / 3;
            return count;
        }

        static void Before(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? Bones, Mesh Destination)> __0, IReadOnlyList<VertexConstraints?> __1)
        {
            ToumaPreviewCapture.Capture(clone!, __0, __1);
            for (int i = 0; i < __0.Count; i++)
                if (__0[i].Options.PreservePatterns)
                {
                    var weights = __1[i]?.Weights;
                    PreviewWeights.TryGetValue(__0[i].Mesh.vertexCount, out var preview);
                    Seen.Add($"pattern|{__0[i].Mesh.name}|preview entry={preview.Name}|preferred={weights?.Count(w => w > 1f) ?? 0} of {__0[i].Mesh.vertexCount}|same as preview={weights != null && preview.Weights != null && weights.SequenceEqual(preview.Weights)}|limits={__1[i]?.MaxDeviation != null}|poses={__1[i]?.PosePositions?.Length ?? 0}");
                }
            // Why protected bones could be missing in the build: what the Animator says about the hand, next to the bones of the meshes.
            var animator = clone!.GetComponent<Animator>();
            string PathOf(Transform? t) => t == null ? "null" : UnityEditor.AnimationUtility.CalculateTransformPath(t, clone.transform);
            Seen.Add($"animator|{animator != null}|avatar={(animator != null && animator.avatar != null ? animator.avatar.name + " human=" + animator.avatar.isHuman + " valid=" + animator.avatar.isValid : "null")}|isHuman={animator != null && animator.isHuman}|hips={PathOf(animator?.GetBoneTransform(HumanBodyBones.Hips))}|hand={PathOf(animator?.GetBoneTransform(HumanBodyBones.LeftHand))}|index={PathOf(animator?.GetBoneTransform(HumanBodyBones.LeftIndexProximal))}|active={clone.activeInHierarchy}|enabled={animator?.enabled}");
            foreach (var skinned in clone.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.name.StartsWith("BodySecondary") || r.name.ToLowerInvariant().StartsWith("glove")))
                Seen.Add($"hand bones|{skinned.name}|" + string.Join(";", skinned.bones.Where(b => b != null && (b.name.Contains("Hand") || b.name.Contains("Index"))).Select(PathOf)));
            foreach (var (r, now) in Touma.MeshSimplification.Ndmf.Editor.PoseSampler.Sample(clone, clone.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => PosesBefore.ContainsKey(r.name))))
            {
                var d = PosesBefore[r.name][0].Select((v, k) => (v - now[0][k]).magnitude * 1000f).ToArray();
                Seen.Add($"poses with the Animator's rig|{r.name}|0|mean {d.Average():F2}|max {d.Max():F2}");
            }
            // Largest and mean distance between the poses sampled in the build and before it (mm if the mesh is in meters).
            for (int i = 0; i < __0.Count; i++)
                foreach (var (name, before) in PosesBefore)
                    if (__0[i].Mesh.name.Contains(name) && __1[i]?.PosePositions is { } now)
                        for (int pose = 0; pose < Math.Min(before.Length, now.Length); pose++)
                            if (before[pose].Length == now[pose].Length)
                            {
                                var d = before[pose].Select((v, k) => (v - now[pose][k]).magnitude * 1000f).ToArray();
                                Seen.Add($"poses|{name}|{pose}|mean {d.Average():F2}|max {d.Max():F2}");
                            }
            foreach (var component in clone.GetComponentsInChildren<AvatarMeshSimplifierTouma>(true))
                foreach (var entry in component.Entries)
                    if (entry.RendererObjectReference.Get(component) is { } o && o.name.StartsWith("BodySecondary")) Seen.Add($"entry|{o.name}|bones=0x{entry.PreserveBorderEdgesBones:X}|pbe={entry.Options.PreserveBorderEdges}");
            var entries = clone!.GetComponentsInChildren<AvatarMeshSimplifierTouma>(true).SelectMany(c => c.Entries.Select(e => e.RendererObjectReference.Get(c))).ToHashSet();
            foreach (var renderer in clone.GetComponentsInChildren<Renderer>(true))
            {
                var count = Triangles(MeshOf(renderer));
                if (count > 0) Seen.Add($"before|{renderer.name}|predicted={(Predicted.TryGetValue(renderer.name, out var bits) ? bits : -1)}|{count}|active={renderer.gameObject.activeInHierarchy}|entry={entries.Contains(renderer.gameObject)}");
            }
        }

        static void After(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? Bones, Mesh Destination)> __0)
        {
            foreach (var p in __0) Seen.Add($"simplified|{p.Mesh.name}|{Triangles(p.Mesh)}|target={p.Target.Value}|{Triangles(p.Destination)}|protected={Set(p.Bones)}");
            // Vertices per bone, in the order of the bones: a chain without vertices in the middle cannot bend.
            foreach (var p in __0.Where(p => p.Mesh.name.EndsWith("Tail"))) Seen.Add($"bones|{p.Mesh.name}|" + string.Join(" ", p.Destination.boneWeights.GroupBy(w => w.boneIndex0).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}")));
        }
    }
}
