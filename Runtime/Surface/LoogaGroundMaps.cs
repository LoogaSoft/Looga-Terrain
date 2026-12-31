using System;
using UnityEngine;

namespace LoogaSoft.Terrain.Surface
{
    /// <summary>
    /// The saved maps of <see cref="GroundTint"/>: a world color map, and the coverage and color of the plants seen from
    /// above. A tool of the project writes them. The content hashes let the tool write only the maps that changed. A
    /// change of this asset does not change the scene.
    /// </summary>
    [CreateAssetMenu(menuName = "Looga/Terrain/Ground Maps")]
    public sealed class LoogaGroundMaps : ScriptableObject
    {
        [Header("Color Map")]
        [Tooltip("One color map in linear RGB over one area. The color tiles replace it.")]
        [SerializeField] private Texture2D _colorMap;
        [Tooltip("World area of the color map: minimum X, minimum Z, size X, size Z, in meters.")]
        [SerializeField] private Vector4 _colorArea;
        [Tooltip("The 1 km cell of each color slice, in slice order.")]
        [SerializeField] private Vector2Int[] _cells = Array.Empty<Vector2Int>();
        [Tooltip("One color slice for each cell, with the layout of GroundColorTiles.")]
        [SerializeField] private Texture2D[] _colorTiles = Array.Empty<Texture2D>();
        [SerializeField, HideInInspector] private ulong[] _colorHashes = Array.Empty<ulong>();

        [Header("Coverage")]
        [Tooltip("World area of the coverage and canopy maps: minimum X, minimum Z, size X, size Z, in meters.")]
        [SerializeField] private Vector4 _coverageArea;
        [Tooltip("R: plant coverage seen from above. G: share of the ground that takes a plant color cast where it is bare.")]
        [SerializeField] private Texture2D _coverage;
        [Tooltip("Optional. A: share of the plants with their own color. RGB: their linear color times that share. The other " +
                 "plants take the color map.")]
        [SerializeField] private Texture2D _canopy;
        [SerializeField, HideInInspector] private ulong _coverageHash;
        [SerializeField, HideInInspector] private ulong _canopyHash;
        // True when the coverage and canopy maps leave out the procedural grass (since 2026-11-03).
        [SerializeField, HideInInspector] private bool _withoutProceduralGrass;
        [SerializeField, HideInInspector] private ulong _regionMaskHash;

        // Not saved. After a change, the ground tint builds its slice array again.
        private int _version;

        public Texture2D ColorMap => _colorMap;
        public Vector4 ColorArea => _colorArea;
        public Vector2Int[] Cells => _cells;
        public Texture2D[] ColorTiles => _colorTiles;
        public Texture2D Coverage => _coverage;
        public Texture2D Canopy => _canopy;
        /// <summary>World area of the coverage and canopy maps: minimum X, minimum Z, size X and size Z.</summary>
        public Vector4 CoverageArea => _coverageArea;
        public ulong CoverageHash => _coverageHash;
        public ulong CanopyHash => _canopyHash;
        /// <summary>
        /// True when the coverage and canopy maps leave out the procedural grass. The grass renderer adds it on the GPU.
        /// </summary>
        public bool WithoutProceduralGrass => _withoutProceduralGrass;
        public ulong RegionMaskHash => _regionMaskHash;
        /// <summary>Changes when the color slices change.</summary>
        public int Version => _version;

        /// <summary>The content hash of the color slice of a cell, or 0 when the cell has no slice.</summary>
        public ulong ColorHash(Vector2Int cell)
        {
            int index = Array.IndexOf(_cells, cell);
            return index >= 0 && index < _colorHashes.Length && _colorTiles[index] ? _colorHashes[index] : 0;
        }

        /// <summary>Replaces the color slices. The three arrays have one entry for each cell.</summary>
        public void SetColorTiles(Vector2Int[] cells, Texture2D[] tiles, ulong[] hashes)
        {
            _cells = cells;
            _colorTiles = tiles;
            _colorHashes = hashes;
            _version++;
        }

        /// <summary>
        /// Replaces the coverage and canopy maps, their world area and their content hashes. withoutProceduralGrass tells
        /// whether the maps leave out the procedural grass.
        /// </summary>
        public void SetCoverage(Texture2D coverage, ulong coverageHash, Texture2D canopy, ulong canopyHash,
            Vector4 area, bool withoutProceduralGrass)
        {
            _coverageArea = area;
            _coverage = coverage;
            _coverageHash = coverageHash;
            _canopy = canopy;
            _canopyHash = canopyHash;
            _withoutProceduralGrass = withoutProceduralGrass;
        }

        /// <summary>Sets one color map over one area. Color tiles replace it.</summary>
        /// <param name="area">Minimum X, minimum Z, size X and size Z, in meters.</param>
        public void SetColorMap(Texture2D map, Vector4 area)
        {
            _colorMap = map;
            _colorArea = area;
            _version++;
        }

        /// <summary>Sets the world area of the coverage and canopy maps.</summary>
        public void SetCoverageArea(Vector4 area)
        {
            _coverageArea = area;
        }

        /// <summary>Keeps the content hash of the saved covering region mask.</summary>
        public void SetRegionMaskHash(ulong hash)
        {
            _regionMaskHash = hash;
        }

        #region Built-in
        private void OnValidate()
        {
            _version++;
        }
        #endregion
    }
}
