#nullable enable
// Development-only recorder for NDMF preview performance. Not part of the shipped package.
// Times this tool's and NDMF's preview entry points through Harmony (no package source is modified) and writes one
// JSON line per slow editor frame, preview node, simplification, invalidation and user edit to
// <Root>/perf/<time>.jsonl. Records only while <Root>/perf/ENABLED exists (checked on domain load and by the
// "perfstart" / "perfstop" commands). Analyse with _eval/perf.py.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Profiling;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace ToumaMeshEval
{
    [InitializeOnLoad]
    public static class ToumaPreviewProfiler
    {
        const string HarmonyId = "touma.preview-profiler";
        const double SlowFrameMilliseconds = 30;
        const double SummarySeconds = 10;

        static readonly string Folder = Path.Combine(ToumaMeshEvalServer.Root, "perf");
        static readonly string EnabledFile = Path.Combine(Folder, "ENABLED");

        sealed class Stat
        {
            public int Count;
            public double Inclusive;
            public double Exclusive;
        }

        sealed class Span
        {
            public string Label = "";
            public long Start;
            public long Children;
            public Span? Parent;
        }

        static readonly Dictionary<MethodBase, string> Labels = new();
        static readonly List<string> Patched = new();
        static readonly List<string> Failed = new();
        static readonly Dictionary<string, Stat> FrameStats = new();
        static readonly Dictionary<string, Stat> SummaryStats = new();
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static readonly object WriterLock = new();

        static Harmony? harmony;
        static StreamWriter? writer;
        static string outputPath = "";
        static int mainThread;
        static Span? current;
        static int simplifying;
        static int creating;

        static long lastTick;
        static double lastThreadCpu, lastProcessCpu;
        static int lastCollections;
        static long lastManaged;
        static double lastFlush, lastSummary;
        static int summaryFrames;
        static double summaryWall, summaryCpu, summaryProcess;
        static readonly Dictionary<string, int> Invalidated = new();
        static string lastUndoGroup = "";

        static ToumaPreviewProfiler()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // import workers load the domain too
            mainThread = Thread.CurrentThread.ManagedThreadId;
            ToumaMeshEvalServer.Commands["perfstart"] = (_, result, _) =>
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(EnabledFile, "");
                Start();
                Describe(result);
            };
            ToumaMeshEvalServer.Commands["perfstop"] = (_, result, _) =>
            {
                File.Delete(EnabledFile);
                Describe(result);
                Stop();
            };
            ToumaMeshEvalServer.Commands["perfinfo"] = (_, result, _) => Describe(result);
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            if (File.Exists(EnabledFile)) Start();
        }

        static void Describe(EvalResult result)
        {
            result.notes.Add("recording: " + (writer != null ? outputPath : "no"));
            result.notes.Add($"patched {Patched.Count}: {string.Join(", ", Patched)}");
            result.notes.Add($"failed {Failed.Count}: {string.Join(" | ", Failed)}");
        }

        // ------------------------------------------------------------------ setup

        static void Start()
        {
            if (writer != null) return;
            outputPath = Path.Combine(Folder, DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".jsonl");
            Directory.CreateDirectory(Folder);
            writer = new StreamWriter(outputPath, false, new UTF8Encoding(false));
            Patched.Clear();
            Failed.Clear();
            Labels.Clear();
            harmony = new Harmony(HarmonyId);

            const string touma = "Touma.MeshSimplification.";
            const string ndmf = "nadena.dev.ndmf.";
            // This tool, main thread work.
            Time(touma + "Ndmf.Editor.LayerProximityWeights", "ComputeConstraints", "touma.Layers");
            Time(touma + "Ndmf.Editor.Preview.ConstraintCache", "Get", "touma.Constraints");
            Time(touma + "Ndmf.Editor.LayerGeometry", "Create", "touma.LayerGeometry");
            Time(touma + "Ndmf.Editor.PoseSampler", "SkeletonSignature", "touma.SkeletonSignature");
            Time(touma + "Ndmf.Editor.PoseSampler", "Sample", "touma.Poses");
            Time(touma + "Ndmf.Editor.Preview.ConstraintCache", "GetPoses", "touma.Poses");
            Time(touma + "Ndmf.Editor.PoseSampler+PosedSkeleton", "Sample", "touma.PoseBake");
            Time(touma + "Ndmf.Editor.AaoMeshRemoval", "FindRemainingIndices", "touma.AaoRemaining");
            Time(touma + "Ndmf.Editor.AaoMeshRemoval", "CountRemainingTriangles", "touma.AaoCount");
            Time(touma + "Ndmf.Editor.InactiveRendererVisibility", "Create", "touma.Visibility");
            Time(touma + "Ndmf.Editor.Preview.AvatarMeshSimplifierToumaPreview", "GetTargetGroups", "touma.TargetGroups");
            Time(touma + "Ndmf.Editor.Preview.AvatarMeshSimplifierToumaPreview", "QueryInputs", "touma.QueryInputs");
            Time(touma + "Ndmf.Editor.Preview.NdmfMeshSimplifierPreviewNode", "OnFrame", "touma.OnFrame");
            Time(touma + "BlendShapeData", "GetMeshBlendShapes", "touma.ReadBlendShapes");
            Time(touma + "BlendShapeData", "SetBlendShapes", "touma.WriteBlendShapes");
            Time(touma + "MeshSimplifier", "ApplySimplifiedMesh", "touma.ApplyMesh");
            Time(touma + "MeshSimplifier", "FlattenPosePositions", "touma.FlattenPoses");
            Time(touma + "MeshSimplifier", "AcquireReadOnlyMeshData", "touma.AcquireMeshData");
            const string inspector = touma + "Ndmf.Editor.AvatarMeshSimplifierToumaEditor";
            Time(inspector, "RefreshEntries", "inspector.RefreshEntries");
            Time(inspector, "CreateInspectorGUI", "inspector.CreateGUI");
            Time(inspector, "UpdateEntryActualTriangleCount", "inspector.UpdateEntry");
            Time(inspector, "GetTotalSimplifiedTriangleCount", "inspector.TotalSimplified");
            Time(inspector, "GetTotalOriginalTriangleCount", "inspector.TotalOriginal");
            Time(inspector, "CountEntriesAwaitingPreview", "inspector.CountPending");
            Time(inspector, "AdjustQuality", "inspector.AdjustQuality");
            // NDMF, main thread work.
            Time(ndmf + "preview.ProxySession", "OnPreCull", "ndmf.OnPreCull");
            Time(ndmf + "preview.ProxyPipeline", "OnFrame", "ndmf.PipelineOnFrame");
            Time(ndmf + "preview.ProxyPipeline", "Build", "ndmf.PipelineBuild");
            Time(ndmf + "preview.NDMFSyncContext+Impl", "Turn", "ndmf.Turn");
            Time(ndmf + "preview.TargetSet", "ResolveActiveStages", "ndmf.ResolveStages");
            Time(ndmf + "cs.ChangeStreamMonitor", "OnChange", "ndmf.OnChange");
            // NDMF and simplifier, asynchronous work with a start and an end.
            Patch(ndmf + "preview.NodeController", "Create", nameof(CreatePrefix), nameof(NodePostfix), m => m.GetParameters().Length == 7);
            Patch(ndmf + "preview.NodeController", "Refresh", nameof(RefreshPrefix), nameof(NodePostfix), null);
            Patch(touma + "Editor.EditorMeshSimplifier", "SimplifyAsync", nameof(SimplifyPrefix), nameof(SimplifyPostfix),
                m => m.GetParameters().Any(p => p.Name == "constraints"));
            Patch(ndmf + "preview.ComputeContext", "DoInvalidate", nameof(InvalidatePrefix), null, null);

            lastTick = Clock.ElapsedTicks;
            (lastThreadCpu, lastProcessCpu) = CpuTimes();
            lastCollections = GC.CollectionCount(0);
            lastManaged = Profiler.GetMonoUsedSizeLong();
            lastFlush = lastSummary = Now();
            EditorApplication.update += Tick;
            ObjectChangeEvents.changesPublished += OnChanges;
            Selection.selectionChanged += OnSelection;

            Write("start", $"\"at\":{Quote(DateTime.Now.ToString("O"))},\"unity\":{Quote(Application.unityVersion)},\"optimization\":{Quote(UnityEditor.Compilation.CompilationPipeline.codeOptimization.ToString())},\"workers\":{Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount}"
                + $",\"patched\":[{string.Join(",", Patched.Select(Quote))}],\"failed\":[{string.Join(",", Failed.Select(Quote))}]");
        }

        static void Stop()
        {
            if (writer == null) return;
            EditorApplication.update -= Tick;
            ObjectChangeEvents.changesPublished -= OnChanges;
            Selection.selectionChanged -= OnSelection;
            harmony?.UnpatchAll(HarmonyId);
            WriteSummary();
            lock (WriterLock)
            {
                writer.Dispose();
                writer = null;
            }
            current = null;
        }

        static void Time(string type, string method, string label)
        {
            var target = AccessTools.TypeByName(type);
            var methods = target?.GetMethods(AccessTools.allDeclared).Where(m => m.Name == method && !m.IsAbstract && !m.IsGenericMethodDefinition).ToList();
            if (methods == null || methods.Count == 0)
            {
                Failed.Add($"{label}: not found");
                return;
            }
            foreach (var m in methods)
            {
                try
                {
                    Labels[m] = label;
                    harmony!.Patch(m, prefix: Own(nameof(TimePrefix)), finalizer: Own(nameof(TimeFinalizer)));
                    Patched.Add(label);
                }
                catch (Exception e)
                {
                    Failed.Add($"{label}: {e.GetType().Name} {e.Message}");
                }
            }
        }

        static void Patch(string type, string method, string prefix, string? postfix, Func<MethodInfo, bool>? filter)
        {
            var target = AccessTools.TypeByName(type);
            var m = target?.GetMethods(AccessTools.allDeclared).FirstOrDefault(m => m.Name == method && (filter == null || filter(m)));
            if (m == null)
            {
                Failed.Add($"{type}.{method}: not found");
                return;
            }
            try
            {
                harmony!.Patch(m, prefix: Own(prefix), postfix: postfix != null ? Own(postfix) : null);
                Patched.Add(target!.Name + "." + method);
            }
            catch (Exception e)
            {
                Failed.Add($"{type}.{method}: {e.GetType().Name} {e.Message}");
            }
        }

        static HarmonyMethod Own(string name) => new(typeof(ToumaPreviewProfiler).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));

        // ------------------------------------------------------------------ main thread spans

        static void TimePrefix(MethodBase __originalMethod, out Span? __state)
        {
            __state = null;
            if (Thread.CurrentThread.ManagedThreadId != mainThread || !Labels.TryGetValue(__originalMethod, out var label)) return;
            __state = current = new Span { Label = label, Parent = current, Start = Clock.ElapsedTicks };
        }

        static void TimeFinalizer(Span? __state)
        {
            if (__state == null) return;
            var elapsed = Clock.ElapsedTicks - __state.Start;
            current = __state.Parent;
            if (current != null) current.Children += elapsed;
            if (!FrameStats.TryGetValue(__state.Label, out var stat)) FrameStats[__state.Label] = stat = new Stat();
            stat.Count++;
            stat.Inclusive += Milliseconds(elapsed);
            stat.Exclusive += Milliseconds(elapsed - __state.Children);
        }

        // ------------------------------------------------------------------ asynchronous work

        sealed class Work
        {
            public string Fields = "";
            public long Start;
        }

        // Harmony 2.0.5 (VRCSDK) has no __args; parameters are injected by index.
        static void CreatePrefix(object __0, object __1, string __4, out Work? __state) => __state = BeginNode("create", __0, __1, __4, null);

        static readonly Func<object, object?> NodeFilter = Field("_filter");
        static readonly Func<object, object?> NodeGroup = Field("_group");

        static Func<object, object?> Field(string name)
        {
            var field = AccessTools.TypeByName("nadena.dev.ndmf.preview.NodeController")?.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            return o => field?.GetValue(o);
        }

        static void RefreshPrefix(object __instance, nadena.dev.ndmf.preview.RenderAspects __1, string __2, out Work? __state)
            => __state = BeginNode("refresh", NodeFilter(__instance), NodeGroup(__instance), __2, __1.ToString());

        static Work? BeginNode(string op, object? filter, object? group, string? trace, string? changes)
        {
            try
            {
                creating++;
                Activity++;
                var renderers = group is nadena.dev.ndmf.preview.RenderGroup g ? string.Join(",", g.Renderers.Select(r => r != null ? r.name : "?")) : "?";
                return new Work
                {
                    Fields = $"\"op\":{Quote(op)},\"filter\":{Quote(filter?.GetType().Name ?? "?")},\"on\":{Quote(renderers)},\"trace\":{Quote(trace ?? "")},\"changes\":{Quote(changes ?? "")}",
                    Start = Clock.ElapsedTicks,
                };
            }
            catch (Exception)
            {
                return null;
            }
        }

        static void NodePostfix(Task __result, Work? __state)
        {
            End("node", __result, __state, () => creating--);
        }

        static void SimplifyPrefix(Mesh mesh, Touma.MeshSimplification.MeshSimplificationTarget target, out Work? __state)
        {
            __state = null;
            try
            {
                simplifying++;
                long triangles = 0;
                for (int i = 0; i < mesh.subMeshCount; i++) triangles += mesh.GetIndexCount(i) / 3;
                __state = new Work
                {
                    Fields = $"\"mesh\":{Quote(mesh.name)},\"verts\":{mesh.vertexCount},\"tris\":{triangles},\"shapes\":{mesh.blendShapeCount},\"target\":{F(target.Value)},\"parallel\":{simplifying}",
                    Start = Clock.ElapsedTicks,
                };
            }
            catch (Exception)
            {
                // Timing only: never disturb the simplification.
            }
        }

        static void SimplifyPostfix(Task __result, Work? __state)
        {
            End("simplify", __result, __state, () => simplifying--);
        }

        static void End(string kind, Task task, Work? work, Action finished)
        {
            var synchronous = work != null ? Milliseconds(Clock.ElapsedTicks - work.Start) : 0;
            void Done(Task t)
            {
                finished();
                if (work == null) return;
                Write(kind, $"{work.Fields},\"start\":{F(Milliseconds(work.Start) / 1000)},\"sync\":{F(synchronous)},\"ms\":{F(Milliseconds(Clock.ElapsedTicks - work.Start))},\"ok\":{(t.IsCompletedSuccessfully ? "true" : "false")}");
            }
            if (task == null) finished();
            else if (task.IsCompleted) Done(task);
            else task.ContinueWith(Done, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        // ------------------------------------------------------------------ causes

        static readonly PropertyInfo? ContextDescription = typeof(nadena.dev.ndmf.preview.ComputeContext)
            .GetProperty("Description", BindingFlags.Instance | BindingFlags.NonPublic);

        static void InvalidatePrefix(nadena.dev.ndmf.preview.ComputeContext ctx)
        {
            if (ctx.IsInvalidated || Thread.CurrentThread.ManagedThreadId != mainThread) return;
            Activity++;
            var description = ContextDescription?.GetValue(ctx) as string ?? "?";
            Invalidated.TryGetValue(description, out var count);
            Invalidated[description] = count + 1;
        }

        static void OnChanges(ref ObjectChangeEventStream stream)
        {
            var changes = new List<string>();
            for (int i = 0; i < stream.length && changes.Count < 8; i++)
            {
                var kind = stream.GetEventType(i);
                int id = 0;
                switch (kind)
                {
                    case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                        stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var properties);
                        id = properties.instanceId;
                        break;
                    case ObjectChangeKind.ChangeAssetObjectProperties:
                        stream.GetChangeAssetObjectPropertiesEvent(i, out var asset);
                        id = asset.instanceId;
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructure:
                        stream.GetChangeGameObjectStructureEvent(i, out var structure);
                        id = structure.instanceId;
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                        stream.GetChangeGameObjectStructureHierarchyEvent(i, out var hierarchy);
                        id = hierarchy.instanceId;
                        break;
                }
                var target = id != 0 ? EditorUtility.InstanceIDToObject(id) : null;
                changes.Add(target != null ? $"{kind}:{target.name}({target.GetType().Name})" : kind.ToString());
            }
            Write("edit", $"\"count\":{stream.length},\"undo\":{Quote(Undo.GetCurrentGroupName())},\"changes\":[{string.Join(",", changes.Select(Quote))}]");
        }

        /// <summary>Marks a step of a scripted replay in the recording.</summary>
        public static void Mark(string name) => Write("step", $"\"name\":{Quote(name)}");

        /// <summary>Preview nodes currently being created or refreshed.</summary>
        public static int ActiveNodes => creating;

        /// <summary>Counts the preview nodes and invalidations seen so far, to tell when the preview has settled.</summary>
        public static long Activity { get; private set; }

        static void OnSelection() => Write("select", $"\"name\":{Quote(Selection.activeObject != null ? Selection.activeObject.name : "")}");

        // ------------------------------------------------------------------ frames

        static void Tick()
        {
            var now = Clock.ElapsedTicks;
            var wall = Milliseconds(now - lastTick);
            lastTick = now;
            var (threadCpu, processCpu) = CpuTimes();
            var cpu = threadCpu - lastThreadCpu;
            var process = processCpu - lastProcessCpu;
            lastThreadCpu = threadCpu;
            lastProcessCpu = processCpu;
            var collections = GC.CollectionCount(0);
            var managed = Profiler.GetMonoUsedSizeLong();

            var measured = FrameStats.Values.Sum(s => s.Exclusive);
            // wall: time since the previous update; cpu: how much of it the main thread was running (the rest is idle or
            // waiting); proc: CPU time of all threads, so worker load shows as proc > cpu.
            if ((wall >= SlowFrameMilliseconds && cpu >= 15) || measured >= 5 || Invalidated.Count > 0)
            {
                var fields = $"\"wall\":{F(wall)},\"cpu\":{F(cpu)},\"proc\":{F(process)},\"gc\":{collections - lastCollections},\"alloc\":{F((managed - lastManaged) / 1048576.0)}"
                    + $",\"active\":{(InternalEditorUtility.isApplicationActive ? "true" : "false")},\"window\":{Quote(EditorWindow.focusedWindow != null ? EditorWindow.focusedWindow.GetType().Name : "")}"
                    + $",\"simplifying\":{simplifying},\"nodes\":{creating},\"spans\":{Stats(FrameStats)}";
                if (Invalidated.Count > 0)
                {
                    fields += $",\"invalidated\":{{{string.Join(",", Invalidated.Select(p => $"{Quote(p.Key)}:{p.Value}"))}}}";
                    Invalidated.Clear();
                }
                Write("frame", fields);
            }
            foreach (var (label, stat) in FrameStats)
            {
                if (!SummaryStats.TryGetValue(label, out var total)) SummaryStats[label] = total = new Stat();
                total.Count += stat.Count;
                total.Inclusive += stat.Inclusive;
                total.Exclusive += stat.Exclusive;
            }
            FrameStats.Clear();
            summaryFrames++;
            summaryWall += wall;
            summaryCpu += cpu;
            summaryProcess += process;

            var undo = Undo.GetCurrentGroupName();
            if (undo != lastUndoGroup)
            {
                lastUndoGroup = undo;
                if (!string.IsNullOrEmpty(undo)) Write("undo", $"\"name\":{Quote(undo)}");
            }

            var seconds = Now();
            if (seconds - lastSummary >= SummarySeconds) WriteSummary();
            if (seconds - lastFlush >= 1)
            {
                lastFlush = seconds;
                lock (WriterLock) writer?.Flush();
            }
            lastCollections = GC.CollectionCount(0);
            lastManaged = Profiler.GetMonoUsedSizeLong();
        }

        static void WriteSummary()
        {
            lastSummary = Now();
            Write("summary", $"\"frames\":{summaryFrames},\"wall\":{F(summaryWall)},\"cpu\":{F(summaryCpu)},\"proc\":{F(summaryProcess)},\"active\":{(InternalEditorUtility.isApplicationActive ? "true" : "false")},\"spans\":{Stats(SummaryStats)}");
            SummaryStats.Clear();
            summaryFrames = 0;
            summaryWall = summaryCpu = summaryProcess = 0;
        }

        static string Stats(Dictionary<string, Stat> stats)
            => "{" + string.Join(",", stats.Where(p => p.Value.Inclusive >= 0.05 || p.Value.Count > 10)
                .Select(p => $"{Quote(p.Key)}:[{p.Value.Count},{F(p.Value.Inclusive)},{F(p.Value.Exclusive)}]")) + "}";

        // ------------------------------------------------------------------ output

        static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
        static double Now() => Clock.Elapsed.TotalSeconds;
        static string F(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

        static void Write(string kind, string fields)
        {
            lock (WriterLock)
            {
                writer?.Write($"{{\"t\":{Now().ToString("0.###", CultureInfo.InvariantCulture)},\"k\":\"{kind}\",{fields}}}\n");
            }
        }

        static string Quote(string text)
        {
            var builder = new StringBuilder("\"");
            foreach (var c in text)
            {
                if (c == '"' || c == '\\') builder.Append('\\').Append(c);
                else if (c < ' ') builder.Append(' ');
                else builder.Append(c);
            }
            return builder.Append('"').ToString();
        }

        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool GetThreadTimes(IntPtr thread, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);

        /// <summary>CPU milliseconds used so far by this thread and by the whole process (about 16 ms resolution).</summary>
        static (double thread, double process) CpuTimes()
        {
            GetThreadTimes(GetCurrentThread(), out _, out _, out var threadKernel, out var threadUser);
            GetProcessTimes(GetCurrentProcess(), out _, out _, out var processKernel, out var processUser);
            return ((threadKernel + threadUser) / 10000.0, (processKernel + processUser) / 10000.0);
        }
    }
}
