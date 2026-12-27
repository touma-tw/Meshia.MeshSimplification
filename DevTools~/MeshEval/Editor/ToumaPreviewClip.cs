#nullable enable
// Development-only: "clip" command. Simplifies one renderer exactly like the preview, puts the source and the results on a hidden copy of
// the avatar in the first frame of an animation clip (e.g. a pose of Avatar Pose Library) and draws them with the real materials.
// args (JSON): clip = asset path ("" = rest), sag = degrees each PhysBone turns towards "towards" (avatar space, down by default), views = yaw/pitch/distance/x/y/z
// swings = more sag/towards pairs, only written ("<renderer>|swing<n>|..."); statics = development knobs per variant (; separated),
// poseFrom = scene object whose bones give the pose (instead of clip),
// merged = simplify as the upload does, with MA Bone Proxies already attached (else as the preview does)
// (relative to the head, avatar space), size, hide = renderers left out. request.variants = options and targets on top of the entry's own.
// Writes out/<id>/<view>_<variant>.png and clip.prx: "<renderer>|<rest/posed>|<variant>" for the renderer, "<renderer>|<rest/posed>" for the others.
using System;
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
    static class ToumaPreviewClip
    {
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const int Layer = 31;

        [Serializable] class View { public string name = ""; public float yaw, pitch, distance = .6f, x, y, z, fov = 40; }
        [Serializable] class Swing { public float sag; public Vector3 towards; public int seed; }
        [Serializable] class Arguments { public string poseFrom = ""; public List<Swing> swings = new(); public List<string> statics = new(); public string clip = ""; public float sag; public Vector3 towards = Vector3.down; public bool merged; public int size = 700; public List<View> views = new(); public List<string> hide = new(); }

        static object? Call(string type, string method, params object?[] arguments)
            => typeof(LayerProximityWeights).Assembly.GetType("Touma.MeshSimplification.Ndmf.Editor." + type)
                .GetMethods(Any).First(m => m.Name == method && m.GetParameters().Length == arguments.Length).Invoke(null, arguments);

        static object? Server(string method, params object?[] arguments) => typeof(ToumaMeshEvalServer).GetMethod(method, Any)!.Invoke(null, arguments);

        static string MuscleName(string attribute)
        {
            // Clips name finger muscles "LeftHand.Index.1 Stretched", HumanTrait "Left Index 1 Stretched".
            foreach (var side in new[] { "Left", "Right" })
                if (attribute.StartsWith(side + "Hand.")) return side + " " + attribute.Substring(side.Length + 5).Replace('.', ' ');
            return attribute;
        }

        static void Pose(GameObject avatar, AnimationClip clip)
        {
            var rest = avatar.GetComponentsInChildren<Transform>(true).ToDictionary(t => t, t => (t.position, t.rotation));
            using (var handler = new HumanPoseHandler(avatar.GetComponent<Animator>().avatar, avatar.transform))
            {
                var pose = new HumanPose();
                handler.GetHumanPose(ref pose);
                var q = pose.bodyRotation;
                foreach (var binding in AnimationUtility.GetCurveBindings(clip).Where(b => b.type == typeof(Animator)))
                {
                    var value = AnimationUtility.GetEditorCurve(clip, binding).Evaluate(0);
                    var index = Array.IndexOf(HumanTrait.MuscleName, MuscleName(binding.propertyName));
                    if (index >= 0) pose.muscles[index] = value;
                    else if (binding.propertyName.StartsWith("RootQ.")) q["xyzw".IndexOf(binding.propertyName[6])] = value;
                }
                pose.bodyRotation = q;
                handler.SetHumanPose(ref pose);
            }
            Server("FollowMergeArmatures", avatar, rest);
        }

        static void Sag(GameObject avatar, float degrees, Vector3 towards, int seed = 0)
        {
            UnityEngine.Random.InitState(seed);
            var turns = new Dictionary<Transform, (Vector3 Towards, float Degrees)>();
            var done = new HashSet<Transform>();
            foreach (var behaviour in avatar.GetComponentsInChildren<MonoBehaviour>(true).Where(b => b != null && b.GetType().Name == "VRCPhysBone"))
            {
                var chain = new SerializedObject(behaviour).FindProperty("rootTransform").objectReferenceValue as Transform;
                foreach (var bone in (chain != null ? chain : behaviour.transform).GetComponentsInChildren<Transform>(true))
                    if (bone.childCount == 1 && done.Add(bone))
                    {
                        var direction = bone.GetChild(0).position - bone.position;
                        // With a seed every strand goes its own way: another direction and up to the full angle.
                        if (!turns.TryGetValue(bone.parent, out var turn))
                            turn = seed == 0 ? (towards, degrees) : (towards.normalized + UnityEngine.Random.insideUnitSphere * .8f, degrees * UnityEngine.Random.Range(.3f, 1f));
                        turns[bone] = turn;
                        bone.rotation = Quaternion.RotateTowards(Quaternion.identity, Quaternion.FromToRotation(direction, turn.Towards), turn.Degrees) * bone.rotation;
                    }
            }
        }

        static void AttachBoneProxies(GameObject avatar)
        {
            foreach (var proxy in avatar.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarBoneProxy>(true).Select(p => (p.transform, p.target)).ToList())
                if (proxy.target != null) proxy.transform.SetParent(proxy.target, true);
        }

        static void Write(BinaryWriter w, string label, SkinnedMeshRenderer renderer)
        {
            var baked = new Mesh();
            renderer.BakeMesh(baked, true);
            var m = renderer.transform.localToWorldMatrix;
            w.Write(label);
            w.Write(baked.vertexCount);
            foreach (var v in baked.vertices) { var p = m.MultiplyPoint3x4(v); w.Write(p.x); w.Write(p.y); w.Write(p.z); }
            var t = renderer.sharedMesh.triangles;
            w.Write(t.Length);
            foreach (var i in t) w.Write(i);
            Object.DestroyImmediate(baked);
        }

        static ToumaPreviewClip() => ToumaMeshEvalServer.Commands["clip"] = (request, result, outDir) =>
        {
            Server("ApplyStatics", request, result);
            var arguments = JsonUtility.FromJson<Arguments>(request.args);
            var component = Object.FindObjectsOfType<AvatarMeshSimplifierTouma>(true).First(c => c.GetComponentInParent<Animator>(true)?.name == request.avatar);
            var root = component.GetComponentInParent<Animator>(true).gameObject;
            result.notes.Add($"playing {Application.isPlaying}");
            var (entry, renderer) = component.Entries.Select(e => (e, e.RendererObjectReference.Get(component)?.GetComponent<SkinnedMeshRenderer>())).First(p => p.Item2 != null && p.Item2.name == request.renderer);
            var clone = Object.Instantiate(root);
            clone.hideFlags = HideFlags.HideAndDontSave;
            clone.SetActive(true);
            var from = root.GetComponentsInChildren<Transform>(true);
            var to = clone.GetComponentsInChildren<Transform>(true);
            var copy = to[Array.IndexOf(from, renderer!.transform)].GetComponent<SkinnedMeshRenderer>();
            AttachBoneProxies(clone);
            var original = renderer;
            if (arguments.merged) { root = clone; renderer = copy; }
            var layers = LayerProximityWeights.CollectLayers(root);
            PoseSampler.Sample(root, new[] { (Renderer)renderer! }).TryGetValue(renderer!, out var posed);
            var source = (Mesh?)Call("AaoMeshRemoval", "CreateRemainingMesh", renderer, renderer!.sharedMesh) ?? renderer!.sharedMesh;
            var meshes = new List<(string Name, Mesh Mesh)> { ("source", source) };
            for (int n = 0; n < request.variants.Count; n++)
            {
                var variant = request.variants[n];
                if (n < arguments.statics.Count) Server("ApplyStatics", new EvalRequest { statics = arguments.statics[n].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).ToList() }, result);
                var options = (MeshSimplifierOptions)Server("ApplyOverrides", entry.Options, variant.options)!;
                var constraints = PoseSampler.WithPoses(component.AvoidLayerClipping ? LayerProximityWeights.ComputeConstraints(renderer!, layers) : null, posed);
                if (options.PreserveHairStrands) constraints = (VertexConstraints?)Call("HairConstraints", "Apply", options, constraints, renderer, layers);
                var output = new Mesh();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Touma.MeshSimplification.Editor.EditorMeshSimplifier.Simplify(source, new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = variant.targetTriangles > 0 ? variant.targetTriangles : entry.TargetTriangleCount }, options, null, constraints, output);
                meshes.Add((variant.name, output));
                result.notes.Add($"{variant.name} {source.triangles.Length / 3} -> {output.triangles.Length / 3} in {clock.ElapsedMilliseconds} ms");
            }
            var camera = new GameObject("ToumaClipCamera") { hideFlags = HideFlags.HideAndDontSave }.AddComponent<Camera>();
            var target = new RenderTexture(arguments.size, arguments.size, 24) { antiAliasing = 4 };
            using var w = new BinaryWriter(File.Create(Path.Combine(ToumaMeshEvalServer.Root, "clip.prx")));
            try
            {
                foreach (var t in to) t.gameObject.layer = Layer;
                var others = clone.GetComponentsInChildren<SkinnedMeshRenderer>().Where(r => r != copy && r.enabled && r.sharedMesh != null).ToList();
                foreach (var r in clone.GetComponentsInChildren<Renderer>(true)) if (arguments.hide.Contains(r.name)) r.enabled = false;
                void WriteAll(string state)
                {
                    foreach (var (name, mesh) in meshes) { copy.sharedMesh = mesh; Write(w, $"{copy.name}|{state}|{name}", copy); }
                    foreach (var r in others) Write(w, $"{r.name}|{state}", r);
                }
                WriteAll("rest");
                foreach (var (name, mesh) in meshes)
                {
                    // Bone and weight of the two strongest influences as "vertices" (bone 0, bone 1, weight 0).
                    w.Write($"{copy.name}|bones|{name}");
                    w.Write(mesh.vertexCount);
                    foreach (var b in mesh.boneWeights) { w.Write((float)b.boneIndex0); w.Write(b.weight1 > 0f ? b.boneIndex1 : -1f); w.Write(b.weight0); }
                    w.Write(0);
                }
                if (arguments.poseFrom != "")
                {
                    // The bones as they are now in another object of the scene, such as a finished build that was posed; matched by name.
                    var other = Resources.FindObjectsOfTypeAll<Transform>().First(t => t.name == arguments.poseFrom && t.gameObject.scene.IsValid() && t.parent == null);
                    var byName = other.GetComponentsInChildren<Transform>(true).GroupBy(t => t.name.Split('$')[^1] is var last && int.TryParse(last, out _) ? t.name.Split('$')[^2] : t.name).ToDictionary(g => g.Key, g => g.First());
                    int moved = 0, turned = 0;
                    foreach (var bone in copy.bones.Where(b => b != null).Distinct().OrderBy(b => b.GetComponentsInParent<Transform>(true).Length))
                    {
                        if (!byName.TryGetValue(bone.name, out var match)) { result.notes.Add("no match " + bone.name); continue; }
                        if (Quaternion.Angle(bone.localRotation, match.localRotation) > 1f) turned++;
                        bone.SetPositionAndRotation(match.position, match.rotation);
                        moved++;
                    }
                    result.notes.Add($"pose from {other.name} at {other.position:F2} (avatar at {clone.transform.position:F2}): {moved} bones, {turned} turned locally");
                }
                if (arguments.clip != "")
                {
                    var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(arguments.clip) ?? throw new FileNotFoundException(arguments.clip);
                    Pose(clone, clip);
                }
                var still = to.Select(t => (t.localPosition, t.localRotation)).ToArray();
                for (int n = 0; n < arguments.swings.Count; n++)
                {
                    if (arguments.swings[n].sag > 0f) Sag(clone, arguments.swings[n].sag, clone.transform.rotation * arguments.swings[n].towards, arguments.swings[n].seed);
                    WriteAll("swing" + n);
                    for (int i = 0; i < to.Length; i++) { to[i].localPosition = still[i].localPosition; to[i].localRotation = still[i].localRotation; }
                }
                if (arguments.sag > 0f) Sag(clone, arguments.sag, clone.transform.rotation * arguments.towards);
                WriteAll("posed");
                var head = clone.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
                result.notes.Add($"head {head.position:F3} rotation {head.rotation.eulerAngles:F0}");
                camera.enabled = false;
                camera.cullingMask = 1 << Layer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.28f, .28f, .28f);
                camera.nearClipPlane = .01f;
                camera.targetTexture = target;
                // A renderer is skinned once per frame, so each result needs a mesh of its own.
                var drawn = new GameObject("drawn") { layer = Layer };
                drawn.transform.SetParent(clone.transform, false);
                drawn.transform.SetPositionAndRotation(copy.transform.position, copy.transform.rotation);
                var filter = drawn.AddComponent<MeshFilter>();
                drawn.AddComponent<MeshRenderer>().sharedMaterials = copy.sharedMaterials;
                var baked = meshes.Select(m => { copy.sharedMesh = m.Mesh; var b = new Mesh(); copy.BakeMesh(b); return b; }).ToList();
                copy.enabled = false;
                foreach (var view in arguments.views)
                {
                    var center = head.position + clone.transform.rotation * new Vector3(view.x, view.y, view.z);
                    camera.fieldOfView = view.fov;
                    camera.transform.rotation = clone.transform.rotation * Quaternion.Euler(view.pitch, view.yaw + 180, 0);
                    camera.transform.position = center - camera.transform.forward * view.distance;
                    for (int i = 0; i < meshes.Count; i++)
                    {
                        var name = meshes[i].Name;
                        filter.sharedMesh = baked[i];
                        camera.Render();
                        RenderTexture.active = target;
                        var image = new Texture2D(arguments.size, arguments.size, TextureFormat.RGB24, false);
                        image.ReadPixels(new Rect(0, 0, arguments.size, arguments.size), 0, 0);
                        RenderTexture.active = null;
                        var path = Path.Combine(outDir, $"{view.name}_{name}.png");
                        File.WriteAllBytes(path, image.EncodeToPNG());
                        result.images.Add(path);
                        Object.DestroyImmediate(image);
                    }
                }
                foreach (var b in baked) Object.DestroyImmediate(b);
            }
            finally
            {
                camera.targetTexture = null;
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(clone);
                Object.DestroyImmediate(target);
                foreach (var (name, mesh) in meshes) if (name != "source") Object.DestroyImmediate(mesh);
            }
        };
    }
}
