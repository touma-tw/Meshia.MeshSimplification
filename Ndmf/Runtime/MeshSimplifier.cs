using UnityEngine;


namespace Touma.MeshSimplification.Ndmf
{
    [AddComponentMenu("Mesh Simplification/Mesh Simplifier")]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Renderer))]
    public class MeshSimplifier : MonoBehaviour, ISerializationCallbackReceiver
#if ENABLE_VRCHAT_BASE
    , VRC.SDKBase.IEditorOnly
#endif
    {
        public MeshSimplificationTarget target = new()
        {
            Kind = MeshSimplificationTargetKind.RelativeVertexCount,
            Value = 0.5f,
        };
        public MeshSimplifierOptions options = MeshSimplifierOptions.Default;

        /// <summary>See <see cref="SavedSettings.CurrentVersion"/>; 0 when saved by an older version.</summary>
        [SerializeField, HideInInspector] int settingsVersion;
        /// <summary>Options that were turned off because an older version had saved them, shown until the user confirms.</summary>
        [SerializeField, HideInInspector] internal string settingsResetNotice = "";

        void ISerializationCallbackReceiver.OnBeforeSerialize() => settingsVersion = SavedSettings.CurrentVersion;

        void ISerializationCallbackReceiver.OnAfterDeserialize()
        {
            if (settingsVersion >= SavedSettings.CurrentVersion) return;
            var lost = SavedSettings.Update(ref options, settingsVersion);
            settingsVersion = SavedSettings.CurrentVersion;
            if (lost.Length > 0) settingsResetNotice = lost;
        }

        void Start() { } // To show enabled checkbox in inspector
    }

}

