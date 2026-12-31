using System;
using LoogaSoft.Instancing;
using UnityEngine;
using UnityEngine.Serialization;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Painted weight mask over a box. The transform sets the box: x and z scale give the size, the y rotation turns it.
    /// Stamps that refer to it multiply their falloff with the mask. Outside the box the mask keeps its edge value.
    /// In a saved scene the mask is in a binary scene data asset (ISceneDataOwner), not in the scene file.
    /// </summary>
    [AddComponentMenu("Looga/Stamps/Painted Area")]
    public sealed class LoogaPaintedArea : MonoBehaviour, ISceneDataOwner, ISerializationCallbackReceiver
    {
        [Tooltip("Limit Global stamps that use this area to the box.")]
        [SerializeField] private bool _limitToBounds;
        [SerializeField, HideInInspector] private int _size;
        // Serialized copy of the mask: empty while the scene data asset holds it.
        [SerializeField, HideInInspector, FormerlySerializedAs("_mask")] private byte[] _storedMask;
        [SerializeField, HideInInspector] private SceneDataAsset _sceneData;
        // Raw 16-bit mask values, row by row from the box corner at local -0.5, -0.5.
        [NonSerialized] private byte[] _mask;
        // True when the mask differs from the scene data asset.
        [NonSerialized] private bool _sceneDataChanged;
        // True after a load that left the mask in the scene data asset: LoadSceneData reads it.
        [NonSerialized] private bool _sceneDataPending;

        private Texture2D _texture;
        private bool _textureChanged;
        // The settings at the last OnValidate, and true when the component held the mask.
        [NonSerialized] private (bool, int, SceneDataAsset, bool)? _validated;

        public bool LimitToBounds => _limitToBounds;
        public int Size => _size;
        public SceneDataAsset SceneData => _sceneData;
        public bool SceneDataChanged => _sceneDataChanged || (!_sceneData && _mask != null && _mask.Length > 0);

        /// <summary>Changes after each settings or mask change. Change tracking compares it.</summary>
        internal int Revision { get; private set; }

        /// <summary>Sets the mask from raw 16-bit data (two bytes for each sample, little endian).</summary>
        public void SetMask(byte[] data, int size, bool limitToBounds)
        {
            _mask = data;
            _size = size;
            _limitToBounds = limitToBounds;
            _sceneDataPending = false;
            _sceneDataChanged = true;
            ReleaseTexture();
            Revision++;
            LoogaStampWorld.RevisionChanges++;
        }

        /// <summary>The mask as a texture, created on first use. An empty mask gives full weight.</summary>
        internal Texture2D GetTexture()
        {
            if (_textureChanged)
            {
                ReleaseTexture();
                _textureChanged = false;
            }
            if (_texture) return _texture;
            LoadSceneData();
            if (_mask == null || _size <= 0 || _mask.Length != _size * _size * 2) return Texture2D.whiteTexture;
            _texture = new Texture2D(_size, _size, TextureFormat.R16, false, true)
            {
                name = "Looga Painted Area " + name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave
            };
            _texture.LoadRawTextureData(_mask);
            _texture.Apply(false, false);
            return _texture;
        }

        public byte[] WriteSceneData()
        {
            LoadSceneData();
            return _mask ?? Array.Empty<byte>();
        }

        public void OnSceneDataSaved(SceneDataAsset asset)
        {
            _sceneData = asset;
            _sceneDataChanged = false;
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize()
        {
            // Unity may call this off the main thread, so only managed references are compared here.
            bool inAsset = _sceneDataPending || (!ReferenceEquals(_sceneData, null) && !_sceneDataChanged);
            _storedMask = inAsset ? null : _mask;
        }

        void ISerializationCallbackReceiver.OnAfterDeserialize()
        {
            // A stored mask is newer than the asset, and the next save writes it there. Assets cannot be read during
            // deserialization: LoadSceneData reads the asset.
            bool stored = _storedMask != null && _storedMask.Length > 0;
            _mask = stored ? _storedMask : null;
            _sceneDataChanged = stored;
            _sceneDataPending = !stored && !ReferenceEquals(_sceneData, null);
        }

        private void LoadSceneData()
        {
            if (!_sceneDataPending) return;
            _sceneDataPending = false;
            if (!_sceneData)
            {
                Debug.LogError($"Painted area '{name}': the scene data asset with its mask is missing. " +
                    "The area has full weight until the mask is painted again.", this);
                return;
            }
            _mask = _sceneData.Data;
        }

        // Unity also calls OnValidate after an undo of another object in the same hierarchy. A mask in the component can
        // come from an undo, so it always counts as changed. Unity does not allow object destruction during OnValidate.
        // GetTexture rebuilds the texture later.
        private void OnValidate()
        {
            bool stored = _storedMask != null && _storedMask.Length > 0;
            (bool, int, SceneDataAsset, bool)? settings = (_limitToBounds, _size, _sceneData, stored);
            if (!stored && settings.Equals(_validated)) return;
            _validated = settings;
            _textureChanged = true;
            Revision++;
            LoogaStampWorld.RevisionChanges++;
        }

        private void OnDestroy()
        {
            ReleaseTexture();
        }

        private void ReleaseTexture()
        {
            if (_texture)
            {
                DestroyImmediate(_texture);
            }
            _texture = null;
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1f, 0.6f, 0.2f, 1f);
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.DrawWireCube(new Vector3(0f, 0.5f, 0f), Vector3.one);
        }
    }
}
