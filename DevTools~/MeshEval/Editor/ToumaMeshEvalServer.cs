// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
// Development-only evaluation server for Touma Mesh Simplification.
// Watches <Root>/request.json, simplifies a renderer of an avatar in the open scene with the requested
// option variants, renders original vs. simplified from fixed views and writes PNGs + metrics.
// Not part of the shipped package (lives in a "~" folder that Unity ignores); copy into a project's Assets to use.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace ToumaMeshEval
{
    [Serializable]
    public class EvalView
    {
        public string name = "front";
        public float yaw;
        public float pitch;
        public float zoom = 1f;
        public Vector2 offset;
    }

    [Serializable]
    public class EvalVariant
    {
        public string name = "";
        public bool original;
        public string options = "";
        public int targetTriangles = -1;
        // Optional: evaluate a mesh asset produced elsewhere (e.g. a full-avatar build) instead of simplifying here.
        public string meshAsset = "";
    }

    [Serializable]
    public class EvalBlend
    {
        public string name = "";
        public float weight;
    }

    [Serializable]
    public class EvalMuscle
    {
        public string name = "";
        public float value;
    }

    [Serializable]
    public class EvalRequest
    {
        public string id = "";
        public string command = "eval";
        public string avatar = "";
        public string renderer = "";
        public int targetTriangles;
        public int size = 512;
        public bool wireframe = true;
        public string framing = "head";
        // setEntry
        public int setTarget = -1;
        public string setOptions = "";
        public int setEnabled = -1;
        public List<EvalVariant> variants = new();
        public List<EvalView> views = new();
        public List<EvalBlend> blendShapes = new();
        public List<EvalMuscle> muscles = new();
        public List<string> extraRenderers = new();
        // Optional, parallel to extraRenderers: mesh assets to render in place of each extra renderer's mesh.
        public List<string> extraMeshAssets = new();
        // Free-form arguments for commands registered through ToumaMeshEvalServer.Commands.
        public string args = "";
        // Development knobs: "Namespace.Type, Assembly:Field=value" static fields set (via reflection) before evaluating.
        public List<string> statics = new();
        public bool clipCheck;
        public bool simplifyExtras;
        public bool layerWeights;
        public bool poseSamples;
        public float gapRatio = 0.25f;
        public float searchDistance = 0.004f;
        public float minimumDeviation = 0.0001f;
        public string extraOptions = "";
    }

    [Serializable]
    public class EvalViewMetric
    {
        public string view = "";
        public float meanAbsDiff;
        public float p99AbsDiff;
        public float changedPixelRatio;
        public int newlyExposedInnerPixels;
    }

    [Serializable]
    public class EvalVariantResult
    {
        public string name = "";
        public int targetTriangles;
        public int triangles;
        public int vertices;
        public double milliseconds;
        public string options = "";
        public List<EvalViewMetric> metrics = new();
    }

    [Serializable]
    public class EvalResult
    {
        public string id = "";
        public string state = "";
        public string error = "";
        public string avatar = "";
        public string renderer = "";
        public string baseOptionsSource = "";
        public string baseOptions = "";
        public int sourceTriangles;
        public int sourceVertices;
        public int componentTargetTriangles;
        public List<string> blendShapeNames = new();
        public List<string> renderers = new();
        public List<string> entries = new();
        public List<string> notes = new();
        public int entriesTotalTarget;
        public List<string> images = new();
        public List<EvalVariantResult> variants = new();
    }

    [InitializeOnLoad]
    public static class ToumaMeshEvalServer
    {
        public static readonly string Root = Environment.GetEnvironmentVariable("TOUMA_MESH_EVAL_ROOT") ?? DefaultRoot();

        /// <summary>The shared eval folder, or its subfolder named after this Unity project when one exists (several projects open at once).</summary>
        static string DefaultRoot()
        {
            const string shared = "D:/VR/MeshSimplification/_eval";
            var project = Path.GetFileName(Path.GetDirectoryName(Application.dataPath));
            var own = Path.Combine(shared, "projects", project);
            return Directory.Exists(own) ? own.Replace('\\', '/') : shared;
        }
        /// <summary>Additional request commands registered by project-local tools.</summary>
        public static readonly Dictionary<string, Action<EvalRequest, EvalResult, string>> Commands = new();
        static double nextPoll;
        static double nextHeartbeat;

        static ToumaMeshEvalServer()
        {
            Directory.CreateDirectory(Root);
            EditorApplication.update += Tick;
            CompilationPipeline.assemblyCompilationFinished += OnAssemblyCompiled;
            CompilationPipeline.compilationStarted += _ => File.AppendAllText(Path.Combine(Root, "compile.log"), $"[{DateTime.Now:HH:mm:ss}] compilation started\n");
            File.AppendAllText(Path.Combine(Root, "compile.log"), $"[{DateTime.Now:HH:mm:ss}] domain loaded\n");
            WriteHeartbeat();
        }

        static void OnAssemblyCompiled(string assemblyPath, CompilerMessage[] messages)
        {
            var builder = new StringBuilder();
            foreach (var message in messages)
            {
                if (message.type == CompilerMessageType.Error)
                {
                    builder.Append($"[{DateTime.Now:HH:mm:ss}] ERROR {Path.GetFileName(assemblyPath)}: {message.message}\n");
                }
            }
            if (builder.Length > 0)
            {
                File.AppendAllText(Path.Combine(Root, "compile.log"), builder.ToString());
            }
        }

        static void WriteHeartbeat()
        {
            File.WriteAllText(Path.Combine(Root, "heartbeat.txt"), $"{DateTime.Now:O}\ncompiling={EditorApplication.isCompiling}\n");
        }

        static void Tick()
        {
            var now = EditorApplication.timeSinceStartup;
            if (now >= nextHeartbeat)
            {
                nextHeartbeat = now + 5;
                WriteHeartbeat();
            }
            if (now < nextPoll) return;
            nextPoll = now + 0.5;

            var requestPath = Path.Combine(Root, "request.json");
            if (!File.Exists(requestPath)) return;
            string json;
            try
            {
                json = File.ReadAllText(requestPath);
                File.Delete(requestPath);
            }
            catch (IOException)
            {
                return;
            }

            var request = JsonUtility.FromJson<EvalRequest>(json);
            if (string.IsNullOrEmpty(request.id)) request.id = DateTime.Now.ToString("HHmmss");
            var outDir = Path.Combine(Root, "out", request.id);
            Directory.CreateDirectory(outDir);
            var result = new EvalResult { id = request.id };
            try
            {
                switch (request.command)
                {
                    case "refresh":
                        result.state = "refreshing";
                        WriteResult(outDir, result);
                        AssetDatabase.Refresh();
                        return;
                    case "info":
                        Info(request, result);
                        break;
                    case "entries":
                        Entries(request, result);
                        break;
                    case "setEntry":
                        SetEntry(request, result);
                        Entries(request, result);
                        break;
                    case var name when Commands.TryGetValue(name, out var command):
                        command(request, result, outDir);
                        break;
                    default:
                        Evaluate(request, result, outDir);
                        break;
                }
                result.state = "done";
            }
            catch (Exception exception)
            {
                result.state = "error";
                result.error = exception.ToString();
                Debug.LogException(exception);
            }
            WriteResult(outDir, result);
        }

        static void WriteResult(string outDir, EvalResult result)
        {
            File.WriteAllText(Path.Combine(outDir, "result.json"), JsonUtility.ToJson(result, true));
            File.WriteAllText(Path.Combine(Root, "status.json"), JsonUtility.ToJson(new EvalResult { id = result.id, state = result.state, error = result.error }, true));
        }

        static IEnumerable<GameObject> AllSceneObjects()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var transform in root.GetComponentsInChildren<Transform>(true))
                    {
                        yield return transform.gameObject;
                    }
                }
            }
        }

        static (GameObject avatar, Renderer renderer) Resolve(EvalRequest request)
        {
            GameObject? avatar = null;
            if (!string.IsNullOrEmpty(request.avatar))
            {
                avatar = AllSceneObjects().FirstOrDefault(o => o.name == request.avatar && o.TryGetComponent<Animator>(out _))
                    ?? AllSceneObjects().FirstOrDefault(o => o.name == request.avatar);
            }
            else if (Selection.activeGameObject != null)
            {
                var animator = Selection.activeGameObject.GetComponentInParent<Animator>(true);
                avatar = animator != null ? animator.gameObject : Selection.activeGameObject.transform.root.gameObject;
            }
            if (avatar == null) throw new InvalidOperationException($"Avatar '{request.avatar}' not found.");

            Renderer? renderer = null;
            if (!string.IsNullOrEmpty(request.renderer))
            {
                renderer = avatar.GetComponentsInChildren<Renderer>(true).Where(r => r.name == request.renderer).OrderByDescending(r => r.gameObject.activeInHierarchy).FirstOrDefault();
            }
            else if (Selection.activeGameObject != null)
            {
                Selection.activeGameObject.TryGetComponent(out renderer);
            }
            if (renderer == null) throw new InvalidOperationException($"Renderer '{request.renderer}' not found under '{avatar.name}'.");
            return (avatar, renderer);
        }

        static Mesh LoadMeshAsset(string path)
        {
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (mesh == null) throw new InvalidOperationException($"Mesh asset '{path}' not found.");
            return mesh;
        }

        static Mesh GetMesh(Renderer renderer)
        {
            return renderer switch
            {
                SkinnedMeshRenderer skinned => skinned.sharedMesh,
                MeshRenderer => renderer.GetComponent<MeshFilter>().sharedMesh,
                _ => throw new InvalidOperationException("Unsupported renderer"),
            };
        }

        static int CountTriangles(Mesh mesh)
        {
            long count = 0;
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                if (mesh.GetTopology(i) == MeshTopology.Triangles) count += mesh.GetIndexCount(i) / 3;
            }
            return (int)count;
        }

        static (Touma.MeshSimplification.MeshSimplifierOptions options, int target, System.Collections.BitArray? bones, string source) GetBase(GameObject avatar, Renderer renderer)
        {
            foreach (var cascading in avatar.GetComponentsInChildren<Touma.MeshSimplification.Ndmf.AvatarMeshSimplifierTouma>(true))
            {
                foreach (var entry in cascading.Entries)
                {
                    var targetObject = entry.RendererObjectReference.Get(cascading);
                    if (targetObject != null && targetObject == renderer.gameObject)
                    {
                        var bones = Touma.MeshSimplification.Ndmf.AvatarMeshSimplifierTouma.GetPreserveBorderEdgesBoneIndices(avatar, cascading, entry);
                        return (entry.Options, entry.TargetTriangleCount, bones, $"cascading:{cascading.name}");
                    }
                }
            }
            if (renderer.TryGetComponent<Touma.MeshSimplification.Ndmf.MeshSimplifier>(out var single))
            {
                return (single.options, single.target.Kind == Touma.MeshSimplification.MeshSimplificationTargetKind.AbsoluteTriangleCount ? (int)single.target.Value : -1, null, "component");
            }
            return (Touma.MeshSimplification.MeshSimplifierOptions.Default, -1, null, "default");
        }

        [Serializable]
        class OptionsBox
        {
            public Touma.MeshSimplification.MeshSimplifierOptions o;
        }

        static string OptionsToJson(Touma.MeshSimplification.MeshSimplifierOptions options)
        {
            var json = JsonUtility.ToJson(new OptionsBox { o = options });
            // {"o":{...}} -> {...}
            return json.Substring(5, json.Length - 6);
        }

        static Touma.MeshSimplification.MeshSimplifierOptions ApplyOverrides(Touma.MeshSimplification.MeshSimplifierOptions baseOptions, string overrides)
        {
            var json = OptionsToJson(baseOptions);
            if (!string.IsNullOrWhiteSpace(overrides))
            {
                foreach (Match match in Regex.Matches(overrides, "\"(\\w+)\"\\s*:\\s*([^,}\\s]+)"))
                {
                    var key = match.Groups[1].Value;
                    var value = match.Groups[2].Value;
                    var pattern = "\"" + key + "\":[^,}]+";
                    if (!Regex.IsMatch(json, pattern)) throw new ArgumentException($"Unknown option '{key}'.");
                    json = Regex.Replace(json, pattern, "\"" + key + "\":" + value);
                }
            }
            var box = new OptionsBox();
            JsonUtility.FromJsonOverwrite("{\"o\":" + json + "}", box);
            return box.o;
        }

        static GameObject ResolveAvatar(EvalRequest request)
        {
            var avatar = AllSceneObjects().FirstOrDefault(o => o.name == request.avatar && o.TryGetComponent<Animator>(out _));
            if (avatar == null) throw new InvalidOperationException($"Avatar '{request.avatar}' not found.");
            return avatar;
        }

        static void Entries(EvalRequest request, EvalResult result)
        {
            var avatar = ResolveAvatar(request);
            result.avatar = avatar.name;
            result.entries.Clear();
            result.entriesTotalTarget = 0;
            foreach (var cascading in avatar.GetComponentsInChildren<Touma.MeshSimplification.Ndmf.AvatarMeshSimplifierTouma>(true))
            {
                result.entries.Add($"# component {cascading.name} budget={cascading.TargetTriangleCount} autoAdjust={cascading.AutoAdjustEnabled}");
                foreach (var entry in cascading.Entries)
                {
                    var target = entry.RendererObjectReference.Get(cascading);
                    var renderer = target != null ? target.GetComponent<Renderer>() : null;
                    var mesh = renderer != null ? GetMesh(renderer) : null;
                    var source = mesh != null ? CountTriangles(mesh) : 0;
                    var active = target != null && ActiveWithin(target.transform, avatar.transform);
                    var effective = entry.Enabled ? entry.TargetTriangleCount : source;
                    if (active) result.entriesTotalTarget += effective;
                    result.entries.Add($"{(target != null ? target.name : "<missing>")}\tenabled={entry.Enabled}\tactive={active}\ttarget={entry.TargetTriangleCount}\tsource={source}\tfixed={entry.Fixed}\toptions={OptionsToJson(entry.Options)}");
                }
            }
        }

        /// <summary>Active relative to the avatar root (ignores whether the avatar itself is enabled).</summary>
        static bool ActiveWithin(Transform t, Transform root)
        {
            for (var current = t; current != null && current != root; current = current.parent)
            {
                if (!current.gameObject.activeSelf) return false;
            }
            return true;
        }

        static void SetEntry(EvalRequest request, EvalResult result)
        {
            var avatar = ResolveAvatar(request);
            var found = false;
            foreach (var cascading in avatar.GetComponentsInChildren<Touma.MeshSimplification.Ndmf.AvatarMeshSimplifierTouma>(true))
            {
                foreach (var entry in cascading.Entries)
                {
                    var target = entry.RendererObjectReference.Get(cascading);
                    if (target == null || target.name != request.renderer || !ActiveWithin(target.transform, avatar.transform)) continue;
                    Undo.RecordObject(cascading, "Touma Mesh Eval: set entry");
                    if (request.setTarget >= 0) entry.TargetTriangleCount = request.setTarget;
                    if (!string.IsNullOrWhiteSpace(request.setOptions)) entry.Options = ApplyOverrides(entry.Options, request.setOptions);
                    if (request.setEnabled >= 0) entry.Enabled = request.setEnabled != 0;
                    EditorUtility.SetDirty(cascading);
                    found = true;
                }
            }
            if (!found) throw new InvalidOperationException($"No cascading entry for '{request.renderer}'.");
        }

        static void Info(EvalRequest request, EvalResult result)
        {
            var (avatar, renderer) = Resolve(request);
            result.avatar = avatar.name;
            result.renderer = renderer.name;
            foreach (var r in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (r is SkinnedMeshRenderer || r is MeshRenderer)
                {
                    var m = GetMesh(r);
                    if (m != null) result.renderers.Add($"{r.name}: {CountTriangles(m)} tris, readable={m.isReadable}, active={r.gameObject.activeInHierarchy}");
                }
            }
            var mesh = GetMesh(renderer);
            result.sourceTriangles = CountTriangles(mesh);
            result.sourceVertices = mesh.vertexCount;
            for (int i = 0; i < mesh.blendShapeCount; i++) result.blendShapeNames.Add(mesh.GetBlendShapeName(i));
            var (options, target, _, source) = GetBase(avatar, renderer);
            result.baseOptionsSource = source;
            result.baseOptions = OptionsToJson(options);
            result.componentTargetTriangles = target;
        }

        sealed class Framing
        {
            public Vector3 center;
            public Vector3 forward;
            public Vector3 up;
            public float height;
        }

        static Framing ComputeFraming(GameObject avatar, SkinnedMeshRenderer source, Mesh bakedOriginal, Transform bakeTransform, string framingMode)
        {
            var inverseRotation = Quaternion.Inverse(bakeTransform.rotation);
            var framing = new Framing
            {
                forward = (inverseRotation * avatar.transform.forward).normalized,
                up = (inverseRotation * avatar.transform.up).normalized,
            };

            var vertices = bakedOriginal.vertices;
            var mask = new bool[vertices.Length];
            var mesh = source.sharedMesh;
            var animator = avatar.GetComponent<Animator>();
            var headOnly = framingMode != "mesh";
            var focusBone = framingMode.StartsWith("bone:") ? (HumanBodyBones)Enum.Parse(typeof(HumanBodyBones), framingMode.Substring(5)) : HumanBodyBones.Head;
            var head = animator != null && animator.isHuman ? animator.GetBoneTransform(focusBone) : null;
            var any = false;
            if (headOnly && head != null && mesh.isReadable)
            {
                var bones = source.bones;
                var isHeadBone = bones.Select(b => b != null && (b == head || b.IsChildOf(head))).ToArray();
                var bonesPerVertex = mesh.GetBonesPerVertex();
                var weights = mesh.GetAllBoneWeights();
                var offset = 0;
                for (int v = 0; v < bonesPerVertex.Length && v < mask.Length; v++)
                {
                    float sum = 0;
                    for (int k = 0; k < bonesPerVertex[v]; k++)
                    {
                        var w = weights[offset + k];
                        if (w.boneIndex < isHeadBone.Length && isHeadBone[w.boneIndex]) sum += w.weight;
                    }
                    offset += bonesPerVertex[v];
                    if (sum >= 0.5f)
                    {
                        mask[v] = true;
                        any = true;
                    }
                }
            }
            if (!any)
            {
                for (int i = 0; i < mask.Length; i++) mask[i] = true;
            }

            // Head region bounds expressed in the (forward, up, right) frame.
            var right = Vector3.Cross(framing.up, framing.forward).normalized;
            Vector3 min = new(float.MaxValue, float.MaxValue, float.MaxValue), max = -min;
            for (int i = 0; i < vertices.Length; i++)
            {
                if (!mask[i]) continue;
                var p = vertices[i];
                var q = new Vector3(Vector3.Dot(p, right), Vector3.Dot(p, framing.up), Vector3.Dot(p, framing.forward));
                min = Vector3.Min(min, q);
                max = Vector3.Max(max, q);
            }
            var c = (min + max) * 0.5f;
            framing.center = right * c.x + framing.up * c.y + framing.forward * c.z;
            framing.height = Mathf.Max(max.y - min.y, max.x - min.x) * (headOnly ? 1.1f : 1.04f);
            return framing;
        }

        static string DescribeWeights(string name, float[]? weights)
        {
            if (weights == null) return $"{name}: no limits";
            var limited = weights.Where(w => w < float.MaxValue).ToArray();
            return $"{name}: n={weights.Length} limited={limited.Length} min={(limited.Length > 0 ? limited.Min() : 0):G3} median={(limited.Length > 0 ? limited.OrderBy(w => w).ElementAt(limited.Length / 2) : 0):G3}";
        }

        static void ApplyMuscles(GameObject avatar, List<EvalMuscle> muscles)
        {
            var animator = avatar.GetComponent<Animator>();
            if (animator == null || !animator.isHuman || animator.avatar == null) throw new InvalidOperationException("Posing needs a humanoid Animator.");
            // Rest pose world transforms, to keep Modular Avatar outfit bones attached to the avatar bones.
            var rest = avatar.GetComponentsInChildren<Transform>(true).ToDictionary(t => t, t => (t.position, t.rotation));
            using var handler = new HumanPoseHandler(animator.avatar, avatar.transform);
            var pose = new HumanPose();
            handler.GetHumanPose(ref pose);
            foreach (var muscle in muscles)
            {
                var index = Array.IndexOf(HumanTrait.MuscleName, muscle.name);
                if (index < 0) throw new ArgumentException($"Unknown muscle '{muscle.name}'.");
                pose.muscles[index] = muscle.value;
            }
            handler.SetHumanPose(ref pose);
            FollowMergeArmatures(avatar, rest);
        }

        /// <summary>
        /// In edit mode an outfit merged with MA Merge Armature still has its own bones; move each one with the avatar
        /// bone it will be merged into (matched by name without the prefix/suffix), keeping the rest pose offset.
        /// </summary>
        static void FollowMergeArmatures(GameObject avatar, Dictionary<Transform, (Vector3 position, Quaternion rotation)> rest)
        {
            foreach (var merge in avatar.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>(true))
            {
                var target = merge.mergeTargetObject;
                if (target == null) continue;
                Follow(merge.transform, target.transform, merge.prefix ?? "", merge.suffix ?? "", rest);
            }
        }

        static void Follow(Transform outfit, Transform target, string prefix, string suffix, Dictionary<Transform, (Vector3 position, Quaternion rotation)> rest)
        {
            foreach (Transform child in outfit)
            {
                var name = child.name;
                if (prefix.Length > 0 && name.StartsWith(prefix)) name = name.Substring(prefix.Length);
                if (suffix.Length > 0 && name.EndsWith(suffix)) name = name.Substring(0, name.Length - suffix.Length);
                var match = target.Find(name);
                if (match == null) continue;
                if (rest.TryGetValue(match, out var targetRest) && rest.TryGetValue(child, out var childRest))
                {
                    // child_world = target_posed * inverse(target_rest) * child_rest
                    var deltaRotation = match.rotation * Quaternion.Inverse(targetRest.rotation);
                    child.SetPositionAndRotation(
                        match.position + deltaRotation * (childRest.position - targetRest.position),
                        deltaRotation * childRest.rotation);
                }
                Follow(child, match, prefix, suffix, rest);
            }
        }

        static Mesh Bake(SkinnedMeshRenderer source, Mesh mesh, Transform bakeTransform, List<EvalBlend> blends)
        {
            var go = new GameObject("ToumaMeshEvalBake") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                go.transform.SetPositionAndRotation(bakeTransform.position, bakeTransform.rotation);
                go.transform.localScale = bakeTransform.lossyScale;
                var smr = go.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = mesh;
                smr.bones = source.bones;
                smr.rootBone = source.rootBone;
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    var name = mesh.GetBlendShapeName(i);
                    var sourceIndex = source.sharedMesh.GetBlendShapeIndex(name);
                    var weight = sourceIndex >= 0 ? source.GetBlendShapeWeight(sourceIndex) : 0f;
                    smr.SetBlendShapeWeight(i, weight);
                }
                foreach (var blend in blends)
                {
                    var index = mesh.GetBlendShapeIndex(blend.name);
                    if (index >= 0) smr.SetBlendShapeWeight(index, blend.weight);
                }
                var baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                smr.BakeMesh(baked);
                return baked;
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        static Texture2D RenderView(PreviewRenderUtility pru, Mesh mesh, Material[] materials, Framing framing, EvalView view, int size, Material? wireMaterial, bool mask = false, List<(Mesh mesh, Matrix4x4 matrix, Material[] materials)>? extras = null)
        {
            var rotation = Quaternion.AngleAxis(view.yaw, framing.up) * Quaternion.AngleAxis(-view.pitch, Vector3.Cross(framing.up, framing.forward).normalized);
            var direction = rotation * framing.forward;
            var right = Vector3.Cross(framing.up, direction).normalized;
            var height = framing.height / Mathf.Max(view.zoom, 0.01f);
            var target = framing.center + right * (view.offset.x * framing.height) + framing.up * (view.offset.y * framing.height);
            const float fov = 15f;
            var distance = height * 0.5f / Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);

            var camera = pru.camera;
            camera.fieldOfView = fov;
            camera.nearClipPlane = distance * 0.05f;
            camera.farClipPlane = distance * 10f;
            camera.transform.position = target + direction * distance;
            camera.transform.LookAt(target, framing.up);
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = mask ? Color.black : wireMaterial != null ? Color.white : new Color(0.32f, 0.33f, 0.36f, 1f);

            pru.lights[0].intensity = 1.0f;
            pru.lights[0].color = Color.white;
            pru.lights[0].transform.rotation = camera.transform.rotation * Quaternion.Euler(25f, -25f, 0f);
            pru.lights[1].intensity = 0.4f;
            pru.ambientColor = new Color(0.45f, 0.45f, 0.45f, 1f);

            pru.BeginStaticPreview(new Rect(0, 0, size, size));
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                var material = wireMaterial != null ? wireMaterial : materials.Length == 0 ? null : materials[Mathf.Min(i, materials.Length - 1)];
                if (material == null) continue;
                pru.DrawMesh(mesh, Matrix4x4.identity, material, i);
            }
            if (extras != null && (wireMaterial == null || mask))
            {
                foreach (var extra in extras)
                {
                    for (int i = 0; i < extra.mesh.subMeshCount; i++)
                    {
                        var material = mask ? wireMaterial : extra.materials.Length == 0 ? null : extra.materials[Mathf.Min(i, extra.materials.Length - 1)];
                        if (material == null) continue;
                        pru.DrawMesh(extra.mesh, extra.matrix, material, i);
                    }
                }
            }
            var oldWire = GL.wireframe;
            GL.wireframe = wireMaterial != null && !mask;
            try
            {
                pru.Render(false, false);
            }
            finally
            {
                GL.wireframe = oldWire;
            }
            return pru.EndStaticPreview();
        }

        /// <summary>
        /// Pixels where the original shows the target (red) and the variant shows an inner layer (green): new clipping.
        /// Marks them white in the heat map.
        /// </summary>
        static int CountNewlyExposed(Texture2D original, Texture2D variant, Texture2D heat)
        {
            var a = original.GetPixels32();
            var b = variant.GetPixels32();
            var count = 0;
            for (int i = 0; i < a.Length && i < b.Length; i++)
            {
                if (a[i].r > 200 && a[i].g < 60 && b[i].g > 200 && b[i].r < 60)
                {
                    count++;
                    heat.SetPixel(i % original.width, i / original.width, Color.white);
                }
            }
            return count;
        }

        static EvalViewMetric Compare(Texture2D a, Texture2D b, Texture2D maskA, Texture2D maskB, string viewName, Texture2D? heat)
        {
            var pa = a.GetPixels32();
            var pb = b.GetPixels32();
            var ma = maskA.GetPixels32();
            var mb = maskB.GetPixels32();
            var diffs = new List<float>(pa.Length);
            int changed = 0;
            for (int i = 0; i < pa.Length && i < pb.Length; i++)
            {
                bool aBg = ma[i].r < 128, bBg = mb[i].r < 128;
                if (aBg && bBg)
                {
                    heat?.SetPixel(i % a.width, i / a.width, Color.black);
                    continue;
                }
                float d = (Mathf.Abs(pa[i].r - pb[i].r) + Mathf.Abs(pa[i].g - pb[i].g) + Mathf.Abs(pa[i].b - pb[i].b)) / 3f;
                diffs.Add(d);
                if (d > 16) changed++;
                if (heat != null)
                {
                    var t = Mathf.Clamp01(d / 64f);
                    heat.SetPixel(i % a.width, i / a.width, new Color(t, t * 0.3f, 0.15f * (1 - t) + 0.1f));
                }
            }
            diffs.Sort();
            return new EvalViewMetric
            {
                view = viewName,
                meanAbsDiff = diffs.Count == 0 ? 0 : diffs.Average(),
                p99AbsDiff = diffs.Count == 0 ? 0 : diffs[(int)(diffs.Count * 0.99f)],
                changedPixelRatio = diffs.Count == 0 ? 0 : changed / (float)diffs.Count,
            };

        }

        static void ApplyStatics(EvalRequest request, EvalResult result)
        {
            foreach (var entry in request.statics)
            {
                var colon = entry.LastIndexOf(':');
                var equals = entry.LastIndexOf('=');
                var type = Type.GetType(entry.Substring(0, colon), true)!;
                var field = type.GetField(entry.Substring(colon + 1, equals - colon - 1), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException($"Static field not found: {entry}");
                field.SetValue(null, Convert.ChangeType(entry.Substring(equals + 1), field.FieldType, System.Globalization.CultureInfo.InvariantCulture));
                result.notes.Add($"static {entry}");
            }
        }

        static void Evaluate(EvalRequest request, EvalResult result, string outDir)
        {
            ApplyStatics(request, result);
            var (avatar, renderer) = Resolve(request);
            if (renderer is not SkinnedMeshRenderer skinned) throw new InvalidOperationException("Only SkinnedMeshRenderer is supported.");
            result.avatar = avatar.name;
            result.renderer = renderer.name;
            var sourceMesh = skinned.sharedMesh;
            result.sourceTriangles = CountTriangles(sourceMesh);
            result.sourceVertices = sourceMesh.vertexCount;
            var (baseOptions, componentTarget, bones, source) = GetBase(avatar, renderer);
            result.baseOptionsSource = source;
            result.baseOptions = OptionsToJson(baseOptions);
            result.componentTargetTriangles = componentTarget;

            if (request.views.Count == 0)
            {
                request.views.Add(new EvalView { name = "front" });
                request.views.Add(new EvalView { name = "three_quarter", yaw = 35 });
                request.views.Add(new EvalView { name = "side", yaw = 90 });
                request.views.Add(new EvalView { name = "eyes", zoom = 2.5f, offset = new Vector2(0, 0.05f) });
            }
            if (!request.variants.Any(v => v.original)) request.variants.Insert(0, new EvalVariant { name = "original", original = true });
            var size = request.size <= 0 ? 512 : request.size;

            var materials = renderer.sharedMaterials;
            var wireMaterial = new Material(Shader.Find("Hidden/ToumaMeshEval/Flat")) { hideFlags = HideFlags.HideAndDontSave };
            wireMaterial.SetColor("_Color", new Color(0.1f, 0.1f, 0.15f, 1f));
            var maskMaterial = new Material(Shader.Find("Hidden/ToumaMeshEval/Flat")) { hideFlags = HideFlags.HideAndDontSave };
            maskMaterial.SetColor("_Color", Color.white);

            if (request.clipCheck)
            {
                var red = new Material(Shader.Find("Hidden/ToumaMeshEval/Flat")) { hideFlags = HideFlags.HideAndDontSave };
                red.SetColor("_Color", Color.red);
                materials = new[] { red };
            }
            var green = new Material(Shader.Find("Hidden/ToumaMeshEval/Flat")) { hideFlags = HideFlags.HideAndDontSave };
            green.SetColor("_Color", Color.green);
            var meshes = new List<(EvalVariant variant, Mesh baked, Mesh? simplified)>();
            var extras = new List<(Mesh mesh, Matrix4x4 matrix, Material[] materials)>();
            var snapshot = avatar.GetComponentsInChildren<Transform>(true).Select(t => (t, t.localPosition, t.localRotation, t.localScale)).ToList();
            var pru = new PreviewRenderUtility();
            // Layer proximity weights are computed in the scene pose, as the NDMF build does.
            Touma.MeshSimplification.Ndmf.Editor.LayerProximityWeights.GapRatio = request.gapRatio;
            Touma.MeshSimplification.Ndmf.Editor.LayerProximityWeights.SearchDistance = request.searchDistance;
            Touma.MeshSimplification.Ndmf.Editor.LayerProximityWeights.MinimumDeviation = request.minimumDeviation;
            var layers = request.layerWeights ? Touma.MeshSimplification.Ndmf.Editor.LayerProximityWeights.CollectLayers(avatar) : null;
            var targetWeights = layers != null ? Touma.MeshSimplification.Ndmf.Editor.LayerProximityWeights.ComputeConstraints(renderer, layers) : null;
            if (layers != null) result.notes.Add(DescribeWeights(renderer.name, targetWeights?.MaxDeviation));
            Dictionary<Renderer, Vector3[][]>? sampledPoses = null;
            if (request.poseSamples)
            {
                var sampleTargets = new List<Renderer> { renderer };
                foreach (var extraName in request.extraRenderers)
                {
                    var extraRenderer = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.name == extraName).OrderByDescending(r => r.gameObject.activeInHierarchy).FirstOrDefault();
                    if (extraRenderer != null) sampleTargets.Add(extraRenderer);
                }
                sampledPoses = Touma.MeshSimplification.Ndmf.Editor.PoseSampler.Sample(avatar, sampleTargets);
                sampledPoses.TryGetValue(renderer, out var targetPoses);
                targetWeights = Touma.MeshSimplification.Ndmf.Editor.PoseSampler.WithPoses(targetWeights, targetPoses);
                result.notes.Add($"pose samples: {sampledPoses.Count} renderers");
            }
            var extraWeightsByName = new Dictionary<string, Touma.MeshSimplification.VertexConstraints?>();
            if (layers != null && request.simplifyExtras)
            {
                foreach (var extraName in request.extraRenderers)
                {
                    var extraRenderer = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.name == extraName).OrderByDescending(r => r.gameObject.activeInHierarchy).FirstOrDefault();
                    if (extraRenderer != null)
                    {
                        extraWeightsByName[extraName] = Touma.MeshSimplification.Ndmf.Editor.LayerProximityWeights.ComputeConstraints(extraRenderer, layers);
                        result.notes.Add(DescribeWeights(extraName, extraWeightsByName[extraName]?.MaxDeviation));
                    }
                }
            }
            try
            {
                if (request.muscles.Count > 0)
                {
                    ApplyMuscles(avatar, request.muscles);
                }
                var targetSpace = Matrix4x4.TRS(renderer.transform.position, renderer.transform.rotation, Vector3.one).inverse;
                for (var extraIndex = 0; extraIndex < request.extraRenderers.Count; extraIndex++)
                {
                    var extraName = request.extraRenderers[extraIndex];
                    var extraRenderer = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.name == extraName).OrderByDescending(r => r.gameObject.activeInHierarchy).FirstOrDefault();
                    if (extraRenderer == null) throw new InvalidOperationException($"Extra renderer '{extraName}' not found.");
                    var extraMesh = extraRenderer.sharedMesh;
                    var extraAsset = extraIndex < request.extraMeshAssets.Count ? request.extraMeshAssets[extraIndex] : "";
                    if (!string.IsNullOrEmpty(extraAsset)) extraMesh = LoadMeshAsset(extraAsset);
                    extraWeightsByName.TryGetValue(extraName, out var extraWeights);
                    if (sampledPoses != null && sampledPoses.TryGetValue(extraRenderer, out var extraPoses))
                    {
                        extraWeights = Touma.MeshSimplification.Ndmf.Editor.PoseSampler.WithPoses(extraWeights, extraPoses);
                    }
                    Mesh? simplifiedExtra = null;
                    if (request.simplifyExtras)
                    {
                        var (extraOptions, extraTarget, extraBones, _) = GetBase(avatar, extraRenderer);
                        if (!string.IsNullOrWhiteSpace(request.extraOptions)) extraOptions = ApplyOverrides(extraOptions, request.extraOptions);
                        if (extraTarget > 0)
                        {
                            simplifiedExtra = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                            Touma.MeshSimplification.Editor.EditorMeshSimplifier.Simplify(
                                extraMesh,
                                new Touma.MeshSimplification.MeshSimplificationTarget { Kind = Touma.MeshSimplification.MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = extraTarget },
                                extraOptions, extraBones, extraWeights, simplifiedExtra);
                            extraMesh = simplifiedExtra;
                        }
                    }
                    var bakedExtra = Bake(extraRenderer, extraMesh, extraRenderer.transform, request.blendShapes);
                    if (simplifiedExtra != null) Object.DestroyImmediate(simplifiedExtra);
                    var matrix = targetSpace * Matrix4x4.TRS(extraRenderer.transform.position, extraRenderer.transform.rotation, Vector3.one);
                    extras.Add((bakedExtra, matrix, request.clipCheck ? new[] { green } : extraRenderer.sharedMaterials));
                }

                foreach (var variant in request.variants)
                {
                    var variantResult = new EvalVariantResult { name = variant.name };
                    Mesh? simplified = null;
                    Mesh meshToBake = sourceMesh;
                    if (!variant.original && !string.IsNullOrEmpty(variant.meshAsset))
                    {
                        meshToBake = LoadMeshAsset(variant.meshAsset);
                        variantResult.options = variant.meshAsset;
                    }
                    else if (!variant.original)
                    {
                        var options = ApplyOverrides(baseOptions, variant.options);
                        var target = variant.targetTriangles > 0 ? variant.targetTriangles : request.targetTriangles > 0 ? request.targetTriangles : componentTarget;
                        if (target <= 0) throw new InvalidOperationException("No target triangle count.");
                        variantResult.targetTriangles = target;
                        variantResult.options = OptionsToJson(options);
                        simplified = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                        var stopwatch = Stopwatch.StartNew();
                        Touma.MeshSimplification.Editor.EditorMeshSimplifier.Simplify(
                            sourceMesh,
                            new Touma.MeshSimplification.MeshSimplificationTarget { Kind = Touma.MeshSimplification.MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = target },
                            options, bones, Touma.MeshSimplification.Ndmf.Editor.HairConstraints.Apply(options, targetWeights, renderer, Touma.MeshSimplification.Ndmf.Editor.LayerProximityWeights.CollectLayers(avatar)), simplified);
                        variantResult.milliseconds = stopwatch.Elapsed.TotalMilliseconds;
                        meshToBake = simplified;
                    }
                    variantResult.triangles = CountTriangles(meshToBake);
                    variantResult.vertices = meshToBake.vertexCount;
                    meshes.Add((variant, Bake(skinned, meshToBake, renderer.transform, request.blendShapes), simplified));
                    result.variants.Add(variantResult);
                }

                var framing = ComputeFraming(avatar, skinned, meshes[0].baked, renderer.transform, request.framing);

                foreach (var view in request.views)
                {
                    if (view.zoom <= 0) view.zoom = 1;
                    var shaded = meshes.Select(m => RenderView(pru, m.baked, materials, framing, view, size, null, false, extras)).ToList();
                    var wires = request.wireframe ? meshes.Select(m => RenderView(pru, m.baked, materials, framing, view, size, wireMaterial)).ToList() : null;
                    var masks = meshes.Select(m => RenderView(pru, m.baked, materials, framing, view, size, maskMaterial, true, extras)).ToList();
                    var heats = new List<Texture2D>();
                    for (int i = 0; i < meshes.Count; i++)
                    {
                        var heat = new Texture2D(size, size, TextureFormat.RGBA32, false);
                        var metric = Compare(shaded[0], shaded[i], masks[0], masks[i], view.name, heat);
                        if (request.clipCheck)
                        {
                            metric.newlyExposedInnerPixels = CountNewlyExposed(shaded[0], shaded[i], heat);
                        }
                        heat.Apply();
                        heats.Add(heat);
                        result.variants[i].metrics.Add(metric);
                    }

                    var rows = wires != null ? 3 : 2;
                    var montage = new Texture2D(size * meshes.Count + 4 * (meshes.Count - 1), size * rows + 4 * (rows - 1), TextureFormat.RGBA32, false);
                    var fill = Enumerable.Repeat((Color32)Color.black, montage.width * montage.height).ToArray();
                    montage.SetPixels32(fill);
                    for (int i = 0; i < meshes.Count; i++)
                    {
                        var x = i * (size + 4);
                        // Texture rows are bottom-up: put shaded on top.
                        montage.SetPixels(x, (rows - 1) * (size + 4), size, size, shaded[i].GetPixels());
                        if (wires != null) montage.SetPixels(x, (rows - 2) * (size + 4), size, size, wires[i].GetPixels());
                        montage.SetPixels(x, 0, size, size, heats[i].GetPixels());
                    }
                    montage.Apply();
                    var file = Path.Combine(outDir, $"{view.name}.png");
                    File.WriteAllBytes(file, montage.EncodeToPNG());
                    result.images.Add(file);
                    foreach (var t in shaded) Object.DestroyImmediate(t);
                    if (wires != null) foreach (var t in wires) Object.DestroyImmediate(t);
                    foreach (var t in heats) Object.DestroyImmediate(t);
                    foreach (var t in masks) Object.DestroyImmediate(t);
                    Object.DestroyImmediate(montage);
                }
            }
            finally
            {
                pru.Cleanup();
                foreach (var (t, position, rotation, scale) in snapshot)
                {
                    if (t == null) continue;
                    t.localPosition = position;
                    t.localRotation = rotation;
                    t.localScale = scale;
                }
                foreach (var extra in extras) Object.DestroyImmediate(extra.mesh);
                foreach (var (_, baked, simplified) in meshes)
                {
                    Object.DestroyImmediate(baked);
                    if (simplified != null) Object.DestroyImmediate(simplified);
                }
                Object.DestroyImmediate(wireMaterial);
                Object.DestroyImmediate(maskMaterial);
                Object.DestroyImmediate(green);
            }
        }
    }
}
