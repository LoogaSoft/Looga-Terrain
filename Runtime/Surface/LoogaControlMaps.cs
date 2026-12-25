using UnityEngine;

namespace LoogaSoft.Terrain.Surface
{
    /// <summary>
    /// The stored packed control maps of one terrain (see <see cref="LoogaPackedControls"/> for the encoding): an index
    /// map and a weight map with a full mip chain, as sub-assets of this asset. A terrain whose
    /// <see cref="LoogaTerrainSurfaceBinding"/> references one keeps its texture layers here, and only small alphamaps in
    /// its terrain data.
    /// </summary>
    /// <remarks>
    /// Unity loads the alphamaps of a terrain data readable and with mips, and its terrain code loads them for each camera
    /// render (Kubera World: 1.9 GB GPU and 1.9 GB CPU memory for 49 terrains with 32 layers). The packed maps hold the 4
    /// strongest layers of each texel in a quarter of that GPU memory and keep no CPU copy. A stamp world writes them in
    /// the editor (LoogaStampWorld); a scene save stores them here (editor code, LoogaControlMapsStorage).
    /// The asset file is binary in all serialization modes. As text, each texel byte took two characters, and the save
    /// and import of the large maps took seconds for each file.
    /// </remarks>
    [PreferBinarySerialization]
    public sealed class LoogaControlMaps : ScriptableObject
    {
        [SerializeField] private Texture2D _index;
        [SerializeField] private Texture2D _weight;
        // The hash of the data of both stored maps. The editor does not store the same maps again.
        [SerializeField, HideInInspector] private Hash128 _contentHash;

        /// <summary>The index map: the layer indices / 255 of the 4 strongest layers, sorted by weight.</summary>
        public Texture2D Index => _index;
        /// <summary>The weight map: the weights of the layers in the index map, with a sum of 1.</summary>
        public Texture2D Weight => _weight;
        /// <summary>True when both maps exist.</summary>
        public bool IsValid => _index && _weight;

#if UNITY_EDITOR
        /// <summary>Editor only: the hash of the stored map data. It is not set before the first store.</summary>
        internal Hash128 ContentHash => _contentHash;

        /// <summary>Editor only: sets the stored maps. The editor storage code makes them sub-assets.</summary>
        internal void SetMaps(Texture2D index, Texture2D weight, Hash128 contentHash)
        {
            _index = index;
            _weight = weight;
            _contentHash = contentHash;
        }
#endif
    }
}
