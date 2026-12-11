using System.Collections.Generic;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// A biome: one area and one ground filter for the placement stamps under it (object, detail and clear stamps), like
    /// a MicroVerse falloff override. Each child keeps its own rules (prototypes, density, slope, field filters, pruning);
    /// only the area and the ground come from the biome. With a ground filter the biome follows the paint layers, like an
    /// Unreal biome bound to a landscape layer: a swamp biome places its plants wherever the swamp layer lies.
    /// </summary>
    /// <remarks>
    /// The area of a child is the biome area (<see cref="Area"/>). Box, range and texture areas use the child transform,
    /// so keep the children at the biome transform. The texture filter weight of a layer for a child is the biome weight
    /// times the child weight when the child has its own texture filter on, else the biome weight.
    /// </remarks>
    [AddComponentMenu("Looga/Stamps/Biome")]
    [DisallowMultipleComponent]
    public sealed class LoogaBiome : MonoBehaviour
    {
        [Tooltip("The area of the placement stamps under this biome. It replaces their own area. Global = every terrain.")]
        [SerializeField] private StampFalloff _area = new StampFalloff();
        [Tooltip("On: the stamps under this biome place only on these ground layers (the weight of each layer). Off: on " +
                 "every ground layer.")]
        [SerializeField] private bool _groundFilterEnabled = true;
        [Tooltip("Weight of the layers that the list does not contain.")]
        [SerializeField, Range(0f, 1f)] private float _otherGroundWeight;
        [SerializeField] private List<TextureFilterLayer> _groundLayers = new();

        [System.NonSerialized] private int _serializedHash;

        /// <summary>The area of the stamps under this biome.</summary>
        public StampFalloff Area => _area;

        /// <summary>True when the stamps under this biome place only on the ground layers of the list.</summary>
        public bool GroundFilterEnabled => _groundFilterEnabled;

        /// <summary>Weight of the layers that the ground list does not contain.</summary>
        public float OtherGroundWeight => _otherGroundWeight;

        /// <summary>The ground layers and their weights.</summary>
        public IReadOnlyList<TextureFilterLayer> GroundLayers => _groundLayers;

        /// <summary>The enabled biome that a stamp is under, or null.</summary>
        internal static LoogaBiome Of(Component stamp)
        {
            LoogaBiome biome = stamp ? stamp.GetComponentInParent<LoogaBiome>() : null;
            return biome && biome.isActiveAndEnabled ? biome : null;
        }

        /// <summary>Sets the ground filter. The stamps under the biome are marked as changed.</summary>
        public void SetGround(bool enabled, float otherWeight, IEnumerable<TextureFilterLayer> layers)
        {
            _groundFilterEnabled = enabled;
            _otherGroundWeight = Mathf.Clamp01(otherWeight);
            _groundLayers = new List<TextureFilterLayer>(layers);
            MarkChildrenChanged();
        }

        /// <summary>
        /// Marks the placement stamps under this biome as changed, so the editor updater places them again. Call it after
        /// a change of the area through its own setters.
        /// </summary>
        public void MarkChildrenChanged()
        {
            foreach (LoogaPlacementModifier modifier in GetComponentsInChildren<LoogaPlacementModifier>(true))
            {
                modifier.MarkChanged();
            }
        }

        // The ground weight of a layer: a later list entry for the same layer wins, as in TextureFilterLayer.GetWeights.
        private float GroundWeight(TerrainLayer layer)
        {
            float weight = _otherGroundWeight;
            foreach (TextureFilterLayer filter in _groundLayers)
            {
                if (ReferenceEquals(filter.Layer, layer)) weight = filter.Weight;
            }
            return weight;
        }

        /// <summary>
        /// The texture filter values of a child (see TextureFilterLayer.GetWeights) with the ground of this biome: own
        /// true multiplies the child weights in place, own false writes the biome ground weights.
        /// </summary>
        internal void ApplyGround(TerrainLayer[] layers, Vector4[] weights, bool own)
        {
            if (!_groundFilterEnabled) return;
            if (!own)
            {
                TextureFilterLayer.GetWeights(_groundLayers, _otherGroundWeight, layers, weights);
                return;
            }
            for (int i = 0; i < weights.Length; i++)
            {
                float ground = i < layers.Length ? GroundWeight(layers[i]) : _otherGroundWeight;
                float weight = (1f - weights[i].x) * ground;
                weights[i].x = 1f - weight;
            }
        }

        private void OnEnable()
        {
            MarkChildrenChanged();
        }

        private void OnDisable()
        {
            MarkChildrenChanged();
        }

        // A change of the serialized settings marks the children: they read the area and the ground at evaluation.
        private void OnValidate()
        {
            if (!SerializedState.Changed(this, ref _serializedHash)) return;
            MarkChildrenChanged();
        }
    }
}
