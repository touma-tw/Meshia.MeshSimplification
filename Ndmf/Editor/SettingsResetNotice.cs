// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// SPDX-License-Identifier: MIT
#nullable enable
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Touma.MeshSimplification.Ndmf.Editor
{
    /// <summary>Tells once which options <see cref="SavedSettings"/> turned off after an update.</summary>
    static class SettingsResetNotice
    {
        const string PropertyName = "settingsResetNotice";

        public static VisualElement Create(SerializedObject serializedObject)
        {
            var root = new VisualElement();
            var notice = serializedObject.FindProperty(PropertyName);
            if (notice == null || (string.IsNullOrEmpty(notice.stringValue) && !notice.hasMultipleDifferentValues))
            {
                return root;
            }
            var text = Application.systemLanguage switch
            {
                SystemLanguage.Japanese => "以前のバージョンで保存された設定です。現在のアルゴリズムと相性の悪い古いオプションを既定値に戻しました(目標の三角形数、Texture Mapping / Small Parts / Hair Strands はそのままで、Shading はオンになりました)。オフにしたオプション:",
                SystemLanguage.ChineseTraditional => "這是舊版本儲存的設定。會影響目前演算法的舊選項已回到預設值(目標面數,以及 Texture Mapping / Small Parts / Hair Strands 維持原設定,Shading 已開啟)。已關閉的選項:",
                _ => "These settings were saved by an older version. Old options that work against the current algorithm are back to their defaults (triangle targets and Texture Mapping / Small Parts / Hair Strands are kept, Shading is now on). Turned off:",
            };
            root.Add(new HelpBox(text + "\n" + notice.stringValue, HelpBoxMessageType.Info));
            root.Add(new Button(() =>
            {
                serializedObject.Update();
                serializedObject.FindProperty(PropertyName).stringValue = "";
                serializedObject.ApplyModifiedProperties();
                root.Clear();
            }) { text = "OK" });
            return root;
        }
    }
}
