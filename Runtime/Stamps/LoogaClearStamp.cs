using System.Collections.Generic;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Removes the placements of earlier placement stamps in an area. The transform sets the area like a height stamp.
    /// The weights of all clear stamps that cover a point add up. An object is removed only where the sum reaches 1 and
    /// the last covering clear stamp comes after the object stamp. A smaller sum lowers the object weight.
    /// The weight noise and the texture filter shape the clear weight like the weight of a placement stamp. For example,
    /// a partial detail clear with the weight noise of an object stamp thins the grass where that stamp places.
    /// </summary>
    [AddComponentMenu("Looga/Stamps/Clear Stamp")]
    public sealed class LoogaClearStamp : LoogaPlacementModifier
    {
        [Header("Clear")]
        [Tooltip("Remove the placements of earlier object stamps.")]
        [SerializeField] private bool _clearObjects = true;
        [Tooltip("Remove the details of earlier detail stamps.")]
        [SerializeField] private bool _clearDetails = true;
        [Tooltip("Multiplies the clear weight.")]
        [SerializeField, Min(0f)] private float _weight = 1f;
        [Tooltip("Objects go from the whole soft edge of the clear, so they keep a margin while the details only get thinner " +
                 "there. Off: objects go only where the clears reach their full weight.")]
        [SerializeField] private bool _objectsOnWholeEdge;

        [Header("Falloff")]
        [SerializeField] private StampFalloff _falloff = new StampFalloff();
        [Tooltip("Texture falloff only. On: the edge pixels of the texture continue outside it. Off: the texture repeats.")]
        [SerializeField] private bool _clampFalloffTexture;

        [Header("Filters")]
        [Tooltip("The weight is 1 + this noise.")]
        [SerializeField] private StampWeightNoise _weightNoise = new StampWeightNoise();
        [Tooltip("Combines with the first weight noise by its operation.")]
        [SerializeField] private StampWeightNoise _weight2Noise = new StampWeightNoise();
        [Tooltip("Up to two more weight noises. Each combines with the noises before it by its operation.")]
        [SerializeField] private StampWeightNoise[] _moreWeightNoise = System.Array.Empty<StampWeightNoise>();
        [Tooltip("Slope of the ground in degrees: 0 = level, 90 = vertical.")]
        [SerializeField] private StampRangeFilter _slopeFilter = new StampRangeFilter();
        [Tooltip("Distance in metres, for objects only. The slope filter reads the steepest ground within it, so objects also " +
                 "go from the ground next to a steep face. The details stay there, because they need no room for a trunk.")]
        [SerializeField, Min(0f)] private float _slopeReach;
        [Tooltip("Terrain height in metres above the terrain position.")]
        [SerializeField] private StampRangeFilter _heightFilter = new StampRangeFilter();
        [Tooltip("Weight from the distance to the water edge and the height above the water of a water area.")]
        [SerializeField] private StampWaterFilter _waterFilter = new StampWaterFilter();

        [Header("Terrain Field Filters")]
        [Tooltip("Weight from a shape value of the ground, for example the distance behind a cliff rim.")]
        [SerializeField] private TerrainFieldFilter _fieldFilter = new TerrainFieldFilter();
        [Tooltip("A second field filter. The weight is the product of both filters.")]
        [SerializeField] private TerrainFieldFilter _fieldFilter2 = new TerrainFieldFilter();

        [Header("Texture Filter")]
        [SerializeField] private bool _textureFilterEnabled;
        [Tooltip("Weight of the layers that the list does not contain.")]
        [SerializeField, Range(0f, 1f)] private float _otherTextureWeight = 1f;
        [SerializeField] private List<TextureFilterLayer> _textureFilters = new();

        // 0 = saved before slopes were true angles. See StampUpgrade.
        [SerializeField, HideInInspector] private int _dataVersion;
        // Read only by the upgrade of old data: 1 = the slope filter already used the true angle.
        [SerializeField, HideInInspector] private int _slopeMeasure;

        public bool ClearObjects => _clearObjects;
        public bool ClearDetails => _clearDetails;
        public float Weight => _weight;
        /// <summary>True when objects go from the whole soft edge. One stamp then clears objects a little wider than details.
        /// </summary>
        public bool ObjectsOnWholeEdge => _objectsOnWholeEdge;
        /// <summary>The area of the stamp: the area of its biome (<see cref="LoogaBiome"/>) when it is under one.</summary>
        public StampFalloff Falloff => LoogaBiome.Of(this) is { } biome ? biome.Area : _falloff;
        public bool ClampFalloffTexture => _clampFalloffTexture;
        public StampWeightNoise WeightNoise => _weightNoise;
        public StampWeightNoise Weight2Noise => _weight2Noise;

        internal override StampWeightNoise GetWeightNoise(int level)
        {
            return StampWeightNoise.LevelOf(level, _weightNoise, _weight2Noise, _moreWeightNoise);
        }

        /// <summary>Sets the third and the fourth weight noise.</summary>
        public void SetMoreWeightNoise(params StampWeightNoise[] noises)
        {
            _moreWeightNoise = noises;
        }

        public StampRangeFilter SlopeFilter => _slopeFilter;
        /// <summary>Distance in metres within which the slope filter reads the steepest ground, for objects only.</summary>
        public float SlopeReach => _slopeReach;
        public StampRangeFilter HeightFilter => _heightFilter;
        public StampWaterFilter WaterFilter => _waterFilter;
        public TerrainFieldFilter FieldFilter => _fieldFilter;
        public TerrainFieldFilter FieldFilter2 => _fieldFilter2;
        /// <summary>True when the stamp's own texture filter is on, or its biome has a ground filter.</summary>
        public bool TextureFilterEnabled => _textureFilterEnabled || LoogaBiome.Of(this) is { GroundFilterEnabled: true };
        public float OtherTextureWeight => _otherTextureWeight;
        public IReadOnlyList<TextureFilterLayer> TextureFilters => _textureFilters;

        /// <summary>Sets the clear settings. Converters and tests use it.</summary>
        public void SetClear(bool clearObjects, bool clearDetails, float weight, bool clampFalloffTexture)
        {
            _clearObjects = clearObjects;
            _clearDetails = clearDetails;
            _weight = weight;
            _clampFalloffTexture = clampFalloffTexture;
            MarkChanged();
        }

        /// <summary>Sets if objects go from the whole soft edge of the clear.</summary>
        public void SetObjectsOnWholeEdge(bool wholeEdge)
        {
            _objectsOnWholeEdge = wholeEdge;
            MarkChanged();
        }

        /// <summary>
        /// Sets the distance in metres within which the slope filter reads the steepest ground, for objects only. 0 reads
        /// only the point.
        /// </summary>
        public void SetSlopeReach(float reach)
        {
            _slopeReach = Mathf.Max(0f, reach);
            MarkChanged();
        }

        /// <summary>Sets the texture filter. Layers that the list does not contain get the other texture weight.</summary>
        public void SetTextureFilter(bool enabled, float otherTextureWeight, IEnumerable<TextureFilterLayer> layers)
        {
            _textureFilterEnabled = enabled;
            _otherTextureWeight = otherTextureWeight;
            _textureFilters = new List<TextureFilterLayer>(layers);
            MarkChanged();
        }

        /// <summary>Texture filter values for the terrain layer list of a tile. See TextureFilterLayer.GetWeights.</summary>
        internal void GetTextureFilterWeights(TerrainLayer[] layers, Vector4[] weights)
        {
            TextureFilterLayer.GetWeights(_textureFilters, _otherTextureWeight, layers, weights);
            LoogaBiome.Of(this)?.ApplyGround(layers, weights, _textureFilterEnabled);
        }

        // Unity also calls it when the component is added in the editor.
        private void Reset()
        {
            _dataVersion = StampUpgrade.CurrentVersion;
        }

        internal override bool UpgradeData(in StampUpgrade upgrade)
        {
            if (_dataVersion >= StampUpgrade.CurrentVersion) return false;
            if (_slopeMeasure == 0) upgrade.Convert(_slopeFilter);
            _dataVersion = StampUpgrade.CurrentVersion;
            MarkChanged();
            return true;
        }

        internal override bool ReachesRegion(Rect region) => Falloff.ReachesRegion(region);

        internal override Rect GetCullRect()
        {
            return _waterFilter.Limit(FalloffCullRect(Falloff, transform));
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1f, 0.35f, 0.3f, 1f);
            Gizmos.matrix = Matrix4x4.TRS(transform.position, Quaternion.Euler(0f, transform.eulerAngles.y, 0f),
                Vector3.one);
            Vector3 scale = transform.lossyScale;
            Gizmos.DrawWireCube(new Vector3(0f, scale.y * 0.5f, 0f), scale);
        }
    }
}
