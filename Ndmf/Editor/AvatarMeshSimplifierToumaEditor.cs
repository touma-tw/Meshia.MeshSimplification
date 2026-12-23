#nullable enable
#if ENABLE_MODULAR_AVATAR

using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using Touma.MeshSimplification.Ndmf.Editor.Preview;
using UnityEngine.UIElements;
using UnityEditor.UIElements;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    [CustomEditor(typeof(AvatarMeshSimplifierTouma))]
    internal class AvatarMeshSimplifierToumaEditor : UnityEditor.Editor
    {
        [SerializeField] VisualTreeAsset editorVisualTreeAsset = null!;
        [SerializeField] VisualTreeAsset entryEditorVisualTreeAsset = null!;
        private AvatarMeshSimplifierTouma Target => (AvatarMeshSimplifierTouma)target;

        private SerializedProperty AutoAdjustEnabledProperty => serializedObject.FindProperty(nameof(AvatarMeshSimplifierTouma.AutoAdjustEnabled));
        private SerializedProperty TargetTriangleCountProperty => serializedObject.FindProperty(nameof(AvatarMeshSimplifierTouma.TargetTriangleCount));
        private SerializedProperty EntriesProperty => serializedObject.FindProperty(nameof(AvatarMeshSimplifierTouma.Entries));


        [MenuItem("GameObject/Mesh Simplification/Avatar Mesh Simplification - Touma Fork", false, 0)]
        static void AddAvatarMeshSimplifierTouma()
        {
            var go = new GameObject("Avatar Mesh Simplification - Touma Fork");
            go.AddComponent<AvatarMeshSimplifierTouma>();
            go.transform.parent = Selection.activeGameObject.transform;
            Undo.RegisterCreatedObjectUndo(go, "Create Avatar Mesh Simplification - Touma Fork");
        }
        private void OnEnable()
        {
            RefreshEntries();
        }

        /// <summary>Whether a renderer ends up in the uploaded avatar; entries that do not are left out of the totals.</summary>
        private Func<Renderer, bool>? isUploaded;

        private void RefreshEntries()
        {
            if(Target.transform.parent == null)
            {
                return;
            }
            Undo.RecordObject(Target, "Get entries");
            try
            {
                isUploaded = InactiveRendererVisibility.Create(Target.gameObject);
                Target.RefreshEntries(isUploaded);
            }
            catch (InvalidOperationException e)
            {
                Debug.LogException(e, target);
                return;
            }

            serializedObject.Update();


        }

        public override VisualElement CreateInspectorGUI()
        {
            VisualElement root = new();
            editorVisualTreeAsset.CloneTree(root);

            serializedObject.Update();
            root.Insert(0, SettingsResetNotice.Create(serializedObject));
            
            root.Bind(serializedObject);
            var attachedToRootWarning = root.Q<HelpBox>("AttachedToRootWarning");
            var mainElement = root.Q<VisualElement>("MainElement");
            var targetTriangleCountField = root.Q<IntegerField>("TargetTriangleCountField");
            var targetTriangleCountPresetDropdownField = root.Q<DropdownField>("TargetTriangleCountPresetDropdownField");
            var adjustButton = root.Q<Button>("AdjustButton");
            var autoAdjustEnabledToggle = root.Q<Toggle>("AutoAdjustEnabledToggle");
            var triangleCountLabel = root.Q<IMGUIContainer>("TriangleCountLabel");

            var removeInvalidEntriesButton = root.Q<Button>("RemoveInvalidEntriesButton");
            var resetButton = root.Q<Button>("ResetButton");
            var entriesListView = root.Q<ListView>("EntriesListView");
            var ndmfPreviewToggle = root.Q<Toggle>("NdmfPreviewToggle");

            attachedToRootWarning.style.display = Target.transform.parent == null ? DisplayStyle.Flex : DisplayStyle.None;


            targetTriangleCountField.RegisterValueChangedCallback(changeEvent =>
            {
                if (!TargetTriangleCountPresetValueToName.TryGetValue(changeEvent.newValue, out var name))
                {
                    name = "Custom";
                }
                targetTriangleCountPresetDropdownField.SetValueWithoutNotify(name);
                if (AutoAdjustEnabledProperty.boolValue)
                {
                    AdjustQuality();
                    serializedObject.ApplyModifiedProperties();
                }
            });

            targetTriangleCountPresetDropdownField.choices = TargetTriangleCountPresetNameToValue.Keys.ToList();
            targetTriangleCountPresetDropdownField.RegisterValueChangedCallback(changeEvent =>
            {
                if(TargetTriangleCountPresetNameToValue.TryGetValue(changeEvent.newValue, out var value))
                {
                    TargetTriangleCountProperty.intValue = value;
                    serializedObject.ApplyModifiedProperties();
                }

            });

            adjustButton.clicked += () =>
            {
                AdjustQuality();
                serializedObject.ApplyModifiedProperties();
            };

            autoAdjustEnabledToggle.RegisterValueChangedCallback(changeEvent =>
            {
                var autoAdjustEnabled = AutoAdjustEnabledProperty.boolValue;

                if (autoAdjustEnabled)
                {
                    AdjustQuality();
                    serializedObject.ApplyModifiedProperties();
                }
            });


            triangleCountLabel.onGUIHandler = () =>
            {
                var current = GetTotalSimplifiedTriangleCount(true);
                var sum = GetTotalOriginalTriangleCount();
                var pending = CountEntriesAwaitingPreview();
                // Until the preview has simplified every entry, the total uses targets for the rest and can still move.
                var countLabel = pending > 0 ? $"Current: {current} / {sum} (preview pending: {pending})" : $"Current: {current} / {sum}";
                var labelWidth1 = 7f * countLabel.ToString().Count();
                var isOverflow = TargetTriangleCountProperty.intValue < current;
                if (isOverflow) EditorGUILayout.LabelField(countLabel + " - Overflow!", GUIStyleHelper.RedStyle, GUILayout.Width(labelWidth1));
                else EditorGUILayout.LabelField(countLabel, GUILayout.Width(labelWidth1));
            };
            removeInvalidEntriesButton.clicked += () =>
            {
                var target = Target;
                var entries = target.Entries;

                Undo.RecordObject(target, "Remove Invalid Entries");
                for (int i = 0; i < entries.Count;)
                {
                    var entry = entries[i];
                    if(entry.IsValid(target))
                    {
                        i++;
                    }
                    else
                    {
                        entries.RemoveAt(i);
                    }

                }
                serializedObject.Update();
            };
            resetButton.clicked += () =>
            {
                var originalTriangleCount = GetTotalOriginalTriangleCount();

                var quality = TargetTriangleCountProperty.intValue / (float)originalTriangleCount;

                var entriesProperty = EntriesProperty;
                var arraySize = entriesProperty.arraySize;
                for (int i = 0; i < arraySize; i++)
                {
                    var entryProperty = entriesProperty.GetArrayElementAtIndex(i);
                    entryProperty.FindPropertyRelative(nameof(AvatarMeshSimplifierToumaRendererEntry.Enabled)).boolValue = true;
                    entryProperty.FindPropertyRelative(nameof(AvatarMeshSimplifierToumaRendererEntry.Fixed)).boolValue = false;
                }

                SetQualityAll(quality);
                serializedObject.ApplyModifiedProperties();
            };
            entriesListView.bindItem = (itemElement, index) =>
            {
                var entry = Target.Entries[index];
                var entryProperty = EntriesProperty.GetArrayElementAtIndex(index);
                var itemRoot = (TemplateContainer)itemElement;
                var targetObjectField = itemRoot.Q<ObjectField>("TargetObjectField");
                var targetPathField = itemRoot.Q<TextField>("TargetPathField");
                var targetTriangleCountSlider = itemRoot.Q<SliderInt>("TargetTriangleCountSlider");
                var targetTriangleCountField = itemRoot.Q<IntegerField>("TargetTriangleCountField");
                var originalTriangleCountField = itemRoot.Q<IntegerField>("OriginalTriangleCountField");
                var unknownOriginalTriangleCountField = itemRoot.Q<TextField>("UnknownOriginalTriangleCountField");
                var preserveBorderEdgesBonesFoldout = itemRoot.Q<Foldout>("PreserveBorderEdgesBonesFoldout");
                itemRoot.BindProperty(entryProperty);
                itemRoot.userData = index;
                UpdateEntryActualTriangleCount(itemRoot);
                var targetRenderer = entry.GetTargetRenderer(Target);
                if (targetRenderer != null)
                {
                    targetObjectField.style.display = DisplayStyle.Flex;
                    targetObjectField.value = targetRenderer;
                    targetObjectField.EnableInClassList("editor-only", AvatarMeshSimplifierToumaRendererEntry.IsEditorOnlyInHierarchy(targetRenderer.gameObject));

                    targetPathField.style.display = DisplayStyle.None;
                }
                else
                {
                    targetPathField.style.display = DisplayStyle.Flex;
                    targetPathField.value = entry.RendererObjectReference.referencePath;
                    targetObjectField.style.display = DisplayStyle.None;
                }
                

                if(TryGetOriginalTriangleCount(entry, false, out var originalTriangleCount))
                {
                    targetTriangleCountSlider.highValue = originalTriangleCount;

                    originalTriangleCountField.style.display = DisplayStyle.Flex;
                    originalTriangleCountField.value = originalTriangleCount;

                    unknownOriginalTriangleCountField.style.display = DisplayStyle.None;
                }
                else
                {
                    targetTriangleCountSlider.visible = false;
                    
                    unknownOriginalTriangleCountField.style.display = DisplayStyle.Flex;


                    originalTriangleCountField.style.display = DisplayStyle.None;

                }

                var humanBodyBoneIndex = 0;
                var preserveBorderEdgesBonesProperty = EntriesProperty.GetArrayElementAtIndex(index).FindPropertyRelative(nameof(AvatarMeshSimplifierToumaRendererEntry.PreserveBorderEdgesBones));
                var preserveBorderEdgesBones = preserveBorderEdgesBonesProperty.ulongValue;
                foreach (var preserveBorderEdgesBoneToggle in preserveBorderEdgesBonesFoldout.Children().OfType<Toggle>())
                {
                    preserveBorderEdgesBoneToggle.value = (preserveBorderEdgesBones & (1ul << humanBodyBoneIndex)) != 0ul;

                    humanBodyBoneIndex++;
                }
            };


            entriesListView.makeItem = () =>
            {
                var itemRoot = entryEditorVisualTreeAsset.CloneTree();
                var enabledToggle = itemRoot.Q<Toggle>("EnabledToggle");
                var targetObjectField = itemRoot.Q<ObjectField>("TargetObjectField");
                var targetTriangleCountSlider = itemRoot.Q<SliderInt>("TargetTriangleCountSlider");
                var targetTriangleCountField = itemRoot.Q<IntegerField>("TargetTriangleCountField");
                var triangleCountDivider = itemRoot.Q<Label>("TriangleCountDivider");
                var optionsToggle = itemRoot.Q<Toggle>("OptionsToggle");
                var optionsField = itemRoot.Q<PropertyField>("OptionsField");
                var preserveBorderEdgesBonesFoldout = itemRoot.Q<Foldout>("PreserveBorderEdgesBonesFoldout");

                // The numeric field always shows the target, so a typed value stays as typed. When the preview result
                // differs (preserve options or deviation limits keep it above the target), the actual count is shown
                // next to it in orange. The field is driven manually (unbound) so it never fights the slider binding.
                targetTriangleCountField.bindingPath = null;
                targetTriangleCountField.isDelayed = true;
                var isEditingTargetTriangleCountField = false;

                targetTriangleCountField.RegisterCallback<FocusInEvent>(_ =>
                {
                    isEditingTargetTriangleCountField = true;
                    if (itemRoot.userData is int editingIndex && editingIndex >= 0 && editingIndex < Target.Entries.Count)
                    {
                        targetTriangleCountField.SetValueWithoutNotify(Target.Entries[editingIndex].TargetTriangleCount);
                    }
                });
                targetTriangleCountField.RegisterCallback<FocusOutEvent>(_ => isEditingTargetTriangleCountField = false);

                targetTriangleCountField.RegisterValueChangedCallback(changeEvent =>
                {
                    if (itemRoot.userData is not int editedIndex || editedIndex < 0 || editedIndex >= Target.Entries.Count)
                    {
                        return;
                    }
                    var editedEntry = Target.Entries[editedIndex];
                    var maxTriangleCount = TryGetOriginalTriangleCount(editedEntry, false, out var originalCount) ? originalCount : int.MaxValue;
                    var newTarget = Mathf.Clamp(changeEvent.newValue, 0, maxTriangleCount);

                    var editedEntryProperty = EntriesProperty.GetArrayElementAtIndex(editedIndex);
                    editedEntryProperty.FindPropertyRelative(nameof(AvatarMeshSimplifierToumaRendererEntry.TargetTriangleCount)).intValue = newTarget;
                    serializedObject.ApplyModifiedProperties();

                    if (AutoAdjustEnabledProperty.boolValue)
                    {
                        AdjustQuality(editedIndex);
                        serializedObject.ApplyModifiedProperties();
                    }
                });

                // Clicking the orange actual count sets the target to it (the lowest count the limits allow).
                if (itemRoot.Q<Label>("ActualTriangleCountLabel") is { } actualTriangleCountLabel)
                {
                    actualTriangleCountLabel.RegisterCallback<ClickEvent>(_ =>
                    {
                        if (itemRoot.userData is not int clickedIndex || clickedIndex < 0 || clickedIndex >= Target.Entries.Count
                            || actualTriangleCountLabel.userData is not int reachable)
                        {
                            return;
                        }
                        serializedObject.Update();
                        EntriesProperty.GetArrayElementAtIndex(clickedIndex)
                            .FindPropertyRelative(nameof(AvatarMeshSimplifierToumaRendererEntry.TargetTriangleCount)).intValue = reachable;
                        serializedObject.ApplyModifiedProperties();
                        if (AutoAdjustEnabledProperty.boolValue)
                        {
                            AdjustQuality(clickedIndex);
                            serializedObject.ApplyModifiedProperties();
                        }
                        UpdateEntryActualTriangleCount(itemRoot);
                    });
                }

                targetTriangleCountField.schedule.Execute(() =>
                {
                    if (!isEditingTargetTriangleCountField)
                    {
                        UpdateEntryActualTriangleCount(itemRoot);
                    }
                }).Every(250);

                enabledToggle.RegisterValueChangedCallback(changeEvent =>
                {
                    var enabled = changeEvent.newValue;

                    targetTriangleCountSlider.visible = enabled;
                    targetTriangleCountField.visible = enabled;
                    triangleCountDivider.visible = enabled;


                    if (AutoAdjustEnabledProperty.boolValue)
                    {
                        AdjustQuality();
                        serializedObject.ApplyModifiedProperties();
                    }
                });

                targetObjectField.SetEnabled(false);

                targetTriangleCountSlider.RegisterValueChangedCallback(changeEvent =>
                {
                    if (itemRoot.userData is int itemIndex && AutoAdjustEnabledProperty.boolValue)
                    {
                        AdjustQuality(itemIndex);
                        serializedObject.ApplyModifiedProperties();
                    }
                });

                optionsToggle.RegisterValueChangedCallback(changeEvent =>
                {
                    optionsField.style.display = preserveBorderEdgesBonesFoldout.style.display = changeEvent.newValue ? DisplayStyle.Flex : DisplayStyle.None;
                });



                for (HumanBodyBones bone = 0; bone < HumanBodyBones.LastBone; bone++)
                {
                    var humanBodyBoneIndex = (int)bone;
                    Toggle preserveBorderEdgesBoneToggle = new(bone.ToString());
                    preserveBorderEdgesBoneToggle.RegisterValueChangedCallback(changeEvent =>
                    {
                        if(itemRoot.userData is int itemIndex)
                        {
                            var preserveBorderEdgesBonesProperty = EntriesProperty.GetArrayElementAtIndex(itemIndex).FindPropertyRelative(nameof(AvatarMeshSimplifierToumaRendererEntry.PreserveBorderEdgesBones));
                            serializedObject.Update();
                            var currentMask = preserveBorderEdgesBonesProperty.ulongValue;
                            if (changeEvent.newValue)
                            {
                                currentMask |= (1ul << humanBodyBoneIndex);
                            }
                            else
                            {
                                currentMask &= ~(1ul << humanBodyBoneIndex);
                            }
                            preserveBorderEdgesBonesProperty.ulongValue = currentMask;

                            serializedObject.ApplyModifiedProperties();
                        }
                        
                    });
                    preserveBorderEdgesBonesFoldout.Add(preserveBorderEdgesBoneToggle);
                }

                return itemRoot;
            };

            ndmfPreviewToggle.SetValueWithoutNotify(AvatarMeshSimplifierToumaPreview.PreviewControlNode.IsEnabled.Value);
            ndmfPreviewToggle.RegisterValueChangedCallback(changeEvent =>
            {
                AvatarMeshSimplifierToumaPreview.PreviewControlNode.IsEnabled.Value = changeEvent.newValue;
            });

            Action<bool> onNdmfPreviewEnabledChanged = (newValue) =>
            {
                ndmfPreviewToggle.SetValueWithoutNotify(newValue);
            };
            AvatarMeshSimplifierToumaPreview.PreviewControlNode.IsEnabled.OnChange += onNdmfPreviewEnabledChanged;
            ndmfPreviewToggle.RegisterCallback<DetachFromPanelEvent>(detachFromPanelEvent =>
            {
                AvatarMeshSimplifierToumaPreview.PreviewControlNode.IsEnabled.OnChange -= onNdmfPreviewEnabledChanged;
            });


            return root;
        }

        static Dictionary<string, int> TargetTriangleCountPresetNameToValue { get; } = new()
        {
            ["PC-Poor-Medium-Good"] = 70000,
            ["PC-Excellent"] = 32000,
            ["Mobile-Poor"] = 20000,
            ["Mobile-Medium"] = 15000,
            ["Mobile-Good"] = 10000,
            ["Mobile-Excellent"] = 7500,
        };

        static Dictionary<int, string> TargetTriangleCountPresetValueToName { get; } = TargetTriangleCountPresetNameToValue.ToDictionary(keyValue => keyValue.Value, keyValue => keyValue.Key);


        // Updates a list entry's numeric field to show the actual resulting triangle count (from the NDMF
        // preview when available). Highlights it when the target cannot be reached because of preserve options.
        private void UpdateEntryActualTriangleCount(VisualElement itemRoot)
        {
            if (itemRoot.userData is not int index)
            {
                return;
            }
            var entries = Target.Entries;
            if (index < 0 || index >= entries.Count)
            {
                return;
            }
            if (itemRoot.Q<IntegerField>("TargetTriangleCountField") is not { } field)
            {
                return;
            }

            var entry = entries[index];
            if (!TryGetSimplifiedTriangleCount(entry, true, out var actualTriangleCount))
            {
                return;
            }

            field.SetValueWithoutNotify(entry.TargetTriangleCount);
            field.style.color = new StyleColor(StyleKeyword.Null);
            field.tooltip = "Target triangle count. Drag the slider or type a value.";

            if (itemRoot.Q<Label>("ActualTriangleCountLabel") is { } actualLabel)
            {
                var hasPreview = entry.GetTargetRenderer(Target) is { } renderer && AvatarMeshSimplifierToumaPreview.TriangleCountCache.ContainsKey(renderer);
                var isOverflow = entry.Enabled && hasPreview && actualTriangleCount > entry.TargetTriangleCount;
                actualLabel.style.display = isOverflow ? DisplayStyle.Flex : DisplayStyle.None;
                actualLabel.text = isOverflow ? $"<u>→ {actualTriangleCount}</u>" : "";
                actualLabel.enableRichText = true;
                actualLabel.userData = isOverflow ? actualTriangleCount : null;
                actualLabel.tooltip = isOverflow
                    ? $"The target ({entry.TargetTriangleCount:N0}) cannot be reached: preserve options and the limits that keep layers from clipping stop the preview at {actualTriangleCount:N0}. The total uses this count.\nClick to set the target to {actualTriangleCount:N0}."
                    : "";
            }
        }

        private int GetTotalSimplifiedTriangleCount(bool usePreview)
        {
            var totalCount = 0;
            var target = Target;
            foreach (var entry in target.Entries)
            {
                if (entry.IsValid(target) && IsUploaded(entry))
                {
                    totalCount += TryGetSimplifiedTriangleCount(entry, usePreview, out var triangleCount) ? triangleCount : 0;
                }
            }
            return totalCount;
        }

        private bool IsUploaded(AvatarMeshSimplifierToumaRendererEntry entry)
            => isUploaded == null || entry.GetTargetRenderer(Target) is not { } renderer || isUploaded(renderer);

        private int GetTotalOriginalTriangleCount()
        {
            var totalCount = 0;
            var target = Target;
            foreach (var entry in target.Entries)
            {
                if (entry.IsValid(target) && IsUploaded(entry))
                {
                    totalCount += TryGetOriginalTriangleCount(entry, false, out var triangleCount) ? triangleCount : 0;
                }
            }
            return totalCount;
        }
        private bool TryGetSimplifiedTriangleCount(AvatarMeshSimplifierToumaRendererEntry entry, bool preferPreview, out int triangleCount)
        {

            if (!entry.Enabled)
            {
                return TryGetOriginalTriangleCount(entry, preferPreview, out triangleCount);
            }
            if(entry.GetTargetRenderer(Target) is not { } targetRenderer)
            {
                triangleCount = -1;
                return false;
            }
            if (preferPreview && AvatarMeshSimplifierToumaPreview.TriangleCountCache.TryGetValue(targetRenderer, out var triCount))
            {
                triangleCount = triCount.simplified;
                return true;
            }
            else
            {
                
                if (RendererUtility.GetMesh(targetRenderer) is { } mesh)
                {
                    triangleCount = Math.Min(GetRemainingTriangleCount(targetRenderer, mesh), entry.TargetTriangleCount);
                    return true;
                }
                else
                {
                    triangleCount = -1;
                    return false;
                }
            }
        }
        private bool TryGetOriginalTriangleCount(AvatarMeshSimplifierToumaRendererEntry entry, bool preferPreview, out int triangleCount)
        {
            if (entry.GetTargetRenderer(Target) is not { } targetRenderer)
            {
                triangleCount = -1;
                return false;
            }
            // What remains after Avatar Optimizer's removals, computed from the renderer's own mesh: the same value every
            // time (the preview's proxy mesh depends on other previews and arrives late).
            {
                if (RendererUtility.GetMesh(targetRenderer) is { } mesh)
                {
                    triangleCount = GetRemainingTriangleCount(targetRenderer, mesh);
                    return true;
                }
                else
                {
                    triangleCount = -1;
                    return false;
                }
            }
        }

        private int CountEntriesAwaitingPreview()
        {
            if (!AvatarMeshSimplifierToumaPreview.IsEnabled()) return 0;
            var pending = 0;
            foreach (var entry in Target.Entries)
            {
                if (entry.Enabled && entry.IsValid(Target) && IsUploaded(entry)
                    && entry.GetTargetRenderer(Target) is { } renderer && renderer.gameObject.activeInHierarchy
                    && !AvatarMeshSimplifierToumaPreview.TriangleCountCache.ContainsKey(renderer))
                {
                    pending++;
                }
            }
            return pending;
        }

        readonly Dictionary<Renderer, (Mesh mesh, double time, int count)> remainingTriangleCounts = new();

        private int GetRemainingTriangleCount(Renderer renderer, Mesh mesh)
        {
            var now = EditorApplication.timeSinceStartup;
            if (remainingTriangleCounts.TryGetValue(renderer, out var cached) && cached.mesh == mesh && now - cached.time < 2.0)
            {
                return cached.count;
            }
            var count = AaoMeshRemoval.CountRemainingTriangles(renderer, mesh);
            remainingTriangleCounts[renderer] = (mesh, now, count);
            return count;
        }

        private void AdjustQuality(int fixedIndex = -1)
        {
            serializedObject.ApplyModifiedProperties();
            var targetTotalCount = TargetTriangleCountProperty.intValue;

            var target = Target;
            var entries = target.Entries;
            var entriesProperty = EntriesProperty;

            Undo.RecordObject(target, "Adjust Quality");

            // 比例配分で差分を分配（目標値に到達するまでループ）
            for (int iteration = 0; iteration < 5; iteration++)
            {
                var currentTotal = 0;
                var adjustableTotal = 0;
                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];

                    if (!entry.IsValid(target) || !IsUploaded(entry))
                    {
                        continue;
                    }
                    var entryProperty = entriesProperty.GetArrayElementAtIndex(i);

                    TryGetSimplifiedTriangleCount(entry, false, out var triangleCount);

                    currentTotal += triangleCount;

                    if (entry.Enabled && !entry.Fixed && i != fixedIndex)
                    {
                        adjustableTotal += triangleCount;
                    }
                }
                
                if (adjustableTotal == 0) { Debug.LogError("Adjustable total is 0"); break; }
                
                var adjustableTargetCount = targetTotalCount - (currentTotal - adjustableTotal);
                if (adjustableTargetCount <= 0) { Debug.LogError("Adjustable target count is 0"); break; }
                
                // 比例配分で調整
                var proportion = (float)adjustableTargetCount / adjustableTotal;
                for (int i = 0; i < entries.Count; i++)
                {
                    if (i == fixedIndex) continue;

                    var entry = entries[i];
                    if (!entry.IsValid(target) || !IsUploaded(entry))
                    {
                        continue;
                    }
                    var entryProperty = entriesProperty.GetArrayElementAtIndex(i);
                    
                    if (entry.Enabled && !entry.Fixed)
                    {

                        TryGetSimplifiedTriangleCount(entry, false, out var currentValue);
                        TryGetOriginalTriangleCount(entry, false, out var maxTriangleCount);
                        
                        var newValue = Mathf.Clamp((int)(currentValue * proportion), 0, maxTriangleCount);
                        entry.TargetTriangleCount = newValue;
                    }
                }
            }
            serializedObject.Update();
        }

        private void SetQualityAll(float ratio)
        {
            var target = Target;
            var entries = target.Entries;
            var entriesProperty = EntriesProperty;
            for (int i = 0; i < entries.Count; i++)
            {

                var entry = entries[i];
                if (!entry.IsValid(target))
                {
                    continue;
                }

                if (!entry.Fixed)
                {
                    var entryProperty = entriesProperty.GetArrayElementAtIndex(i);

                    TryGetOriginalTriangleCount(entry, true, out var originalTriangleCount);
                    var targetTriangleCountProperty = entryProperty.FindPropertyRelative(nameof(AvatarMeshSimplifierToumaRendererEntry.TargetTriangleCount));


                    targetTriangleCountProperty.intValue = (int)(originalTriangleCount * ratio);
                }
            }
        }

    }

    internal static class GUIStyleHelper
    {
        private static GUIStyle? m_iconButtonStyle;
        public static GUIStyle IconButtonStyle
        {
            get
            {
                if (m_iconButtonStyle == null) m_iconButtonStyle = InitIconButtonStyle();
                return m_iconButtonStyle;
            }
        }
        static GUIStyle InitIconButtonStyle()
        {
            var style = new GUIStyle();
            return style;
        }

        private static GUIStyle? m_redStyle;
        public static GUIStyle RedStyle
        {
            get
            {
                if (m_redStyle == null) m_redStyle = InitRedStyle();
                return m_redStyle;
            }
        }
        static GUIStyle InitRedStyle()
        {
            var style = new GUIStyle();
            style.normal = new GUIStyleState() { textColor = Color.red };
            return style;
        }
    }
}

#endif
