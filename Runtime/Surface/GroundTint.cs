using System;
using System.Collections.Generic;
using LoogaSoft.Instancing;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace LoogaSoft.Terrain.Surface
{
    /// <summary>
    /// Gives the terrain surfaces the color of the plants that grow on them: a world color map, and maps with the coverage
    /// and the color of the plants seen from above. Terrain, grass and other shaders read the same global values
    /// (LoogaTerrainSurfaceWorld.hlsl). The surface sets how strongly its layers take them.
    /// </summary>
    /// <remarks>
    /// The maps come from the asset of the settings. A live tool can replace them in memory with the SetLive methods.
    /// Live maps are not saved.
    /// </remarks>
    public sealed class GroundTint : WorldFeature<GroundTint>
    {
        /// <summary>
        /// A world color map in tiles: one array slice per square cell, and an index texture (RFloat) with the slice of
        /// each cell, or -1 for a cell without a slice.
        /// </summary>
        public struct ColorTiles
        {
            public Texture2DArray Tiles;
            public Texture2D Index;
            /// <summary>World X and Z of the minimum corner of the cell of index texel (0, 0).</summary>
            public Vector2 Minimum;
            /// <summary>Cell size in meters.</summary>
            public float CellSize;
            /// <summary>Border texels around the cell area of each slice.</summary>
            public int BorderTexels;
            /// <summary>Texels of the cell area of each slice, without the border.</summary>
            public int CellTexels;

            public bool IsValid => Tiles && Index && CellSize > 0f && CellTexels > 0;
        }

        private static readonly int WorldColorStateId = Shader.PropertyToID("_LoogaWorldColorState");
        private static readonly int WorldColorMapId = Shader.PropertyToID("_LoogaWorldColorMap");
        private static readonly int WorldColorAreaId = Shader.PropertyToID("_LoogaWorldColorArea");
        private static readonly int WorldColorTilesId = Shader.PropertyToID("_LoogaWorldColorTiles");
        private static readonly int WorldColorTileIndexId = Shader.PropertyToID("_LoogaWorldColorTileIndex");
        private static readonly int WorldColorTileGridId = Shader.PropertyToID("_LoogaWorldColorTileGrid");
        private static readonly int WorldColorTileSliceId = Shader.PropertyToID("_LoogaWorldColorTileSlice");
        private static readonly int GroundCoverStateId = Shader.PropertyToID("_LoogaGroundCoverState");
        private static readonly int GroundCoverMapId = Shader.PropertyToID("_LoogaGroundCoverMap");
        private static readonly int GroundCoverCanopyId = Shader.PropertyToID("_LoogaGroundCoverCanopy");
        private static readonly int GroundCoverAreaId = Shader.PropertyToID("_LoogaGroundCoverArea");
        private static readonly int GroundCoverMapShadeId = Shader.PropertyToID("_LoogaGroundCoverMapShade");
        private static readonly int GroundCoverBareId = Shader.PropertyToID("_LoogaGroundCoverBare");

        private ColorTiles _liveTiles;
        private Texture2D _liveColorMap;
        private Vector4 _liveColorArea;
        private Texture _liveCoverage;
        private Texture _liveCanopy;
        private Vector4 _liveCoverageArea;
        private ILoogaGroundCoverComposer _composer;
        // The slices of the saved maps in one array, built on the GPU from the slice textures.
        private ColorTiles _savedTiles;
        private LoogaGroundMaps _savedTilesSource;
        private int _savedTilesVersion;
        // The maps and colors of the last update. The stored ground pages hold them, so a change makes the pages again.
        private UnityEngine.Object _boundColor;
        private Vector4 _boundColorArea;
        private float _boundColorScale;
        private Vector4 _boundCoverageArea;
        private Vector4 _boundShade;
        // The plant color scale in W.
        private Vector4 _boundBareColor;

        /// <summary>The settings. A change applies in the next update.</summary>
        public GroundTintSettings Settings { get; set; } = new();

        /// <summary>The coverage map that the shaders read, with the plants of the composer, or null.</summary>
        public Texture BoundCoverage { get; private set; }

        /// <summary>The canopy map that the shaders read, with the plants of the composer, or null.</summary>
        public Texture BoundCanopy { get; private set; }

        /// <summary>
        /// Adds its plants to the coverage and canopy maps before the shaders read them. A composer that stops must set
        /// null here.
        /// </summary>
        public ILoogaGroundCoverComposer Composer
        {
            get => _composer;
            set
            {
                _composer = value;
                Update();
            }
        }

        #region Live maps
        /// <summary>Uses a tiled color map in place of the saved one. Tiles that are not valid return to the saved map.</summary>
        public void SetLiveColorTiles(ColorTiles tiles)
        {
            _liveTiles = tiles;
            Update();
        }

        /// <summary>Uses a color map over one area in place of the saved one. Null returns to the saved map.</summary>
        /// <param name="area">Minimum X, minimum Z, size X and size Z, in meters.</param>
        public void SetLiveColorMap(Texture2D map, Vector4 area)
        {
            _liveColorMap = map;
            _liveColorArea = area;
            Update();
        }

        /// <summary>
        /// Uses coverage and canopy maps in place of the saved ones. They must leave out the plants of the composer. Null
        /// coverage returns to the saved maps.
        /// </summary>
        /// <param name="area">Minimum X, minimum Z, size X and size Z, in meters.</param>
        public void SetLiveCoverage(Texture coverage, Texture canopy, Vector4 area)
        {
            _liveCoverage = coverage;
            _liveCanopy = canopy;
            _liveCoverageArea = area;
            Update();
        }

        /// <summary>Makes tiles with the layout of <see cref="GroundColorTiles"/>.</summary>
        /// <param name="minimum">The cell of index texel (0, 0).</param>
        public static ColorTiles ToTiles(Texture2DArray tiles, Texture2D index, Vector2Int minimum)
        {
            return new ColorTiles
            {
                Tiles = tiles, Index = index, Minimum = (Vector2)minimum * GroundColorTiles.CellSize,
                CellSize = GroundColorTiles.CellSize, BorderTexels = GroundColorTiles.Border,
                CellTexels = GroundColorTiles.CellTexels
            };
        }
        #endregion

        #region Feature
        protected override void OnStop()
        {
            ReleaseSavedTiles();
            Shader.SetGlobalVector(WorldColorStateId, Vector4.zero);
            Shader.SetGlobalVector(GroundCoverStateId, Vector4.zero);
            BoundCoverage = null;
            BoundCanopy = null;
        }

        protected override void Publish()
        {
            SyncSavedTiles();
            PublishColor();
            PublishCoverage();
        }

        // Live maps first, then the saved tiles, then the saved single map.
        private void PublishColor()
        {
            LoogaGroundMaps maps = Settings.Maps;
            ColorTiles tiles = _liveTiles.IsValid ? _liveTiles : _liveColorMap ? default : _savedTiles;
            Texture2D map = _liveColorMap ? _liveColorMap : maps ? maps.ColorMap : null;
            Vector4 area = _liveColorMap ? _liveColorArea : maps ? maps.ColorArea : Vector4.zero;
            float scale = Settings.ColorScale;
            UnityEngine.Object color = tiles.IsValid ? tiles.Tiles : map;
            if (color != _boundColor || area != _boundColorArea || !Mathf.Approximately(scale, _boundColorScale))
            {
                _boundColor = color;
                _boundColorArea = area;
                _boundColorScale = scale;
                TerrainVirtualTexture.InvalidateWorldArea(null);
            }
            if (tiles.IsValid)
            {
                float sliceSize = tiles.CellTexels + 2f * tiles.BorderTexels;
                Shader.SetGlobalTexture(WorldColorTilesId, tiles.Tiles);
                Shader.SetGlobalTexture(WorldColorTileIndexId, tiles.Index);
                Shader.SetGlobalVector(WorldColorTileGridId, new Vector4(tiles.Minimum.x, tiles.Minimum.y,
                    1f / tiles.CellSize, 0f));
                Shader.SetGlobalVector(WorldColorTileSliceId, new Vector4(tiles.BorderTexels / sliceSize,
                    tiles.CellTexels / sliceSize, tiles.Index.width, tiles.Index.height));
                Shader.SetGlobalVector(WorldColorStateId, new Vector4(2f, scale, 0f, 0f));
                return;
            }
            bool valid = map && area.z > 0f && area.w > 0f;
            if (valid)
            {
                Shader.SetGlobalTexture(WorldColorMapId, map);
                Shader.SetGlobalVector(WorldColorAreaId, InverseArea(area));
            }
            Shader.SetGlobalVector(WorldColorStateId, new Vector4(valid ? 1f : 0f, scale, 0f, 0f));
        }

        private void PublishCoverage()
        {
            LoogaGroundMaps maps = Settings.Maps;
            bool live = _liveCoverage;
            Texture coverage = live ? _liveCoverage : maps ? maps.Coverage : null;
            Texture canopy = live ? _liveCanopy : maps ? maps.Canopy : null;
            Vector4 area = live ? _liveCoverageArea : maps ? maps.CoverageArea : Vector4.zero;
            float scale = Settings.PlantColorScale;
            bool valid = coverage && area.z > 0f && area.w > 0f;
            // Older saved maps already hold the plants of the composer.
            bool compose = live || maps && maps.WithoutProceduralGrass;
            if (valid && compose && _composer != null && _composer.Compose(coverage, canopy, area, scale,
                    out Texture composedCoverage, out Texture composedCanopy))
            {
                coverage = composedCoverage;
                canopy = composedCanopy;
            }
            coverage = valid ? coverage : null;
            canopy = valid ? canopy : null;
            Vector4 shade = FarPlantShade(scale);
            Color bare = Settings.BareCanopyColor;
            var bareColor = new Vector4(bare.r, bare.g, bare.b, scale);
            if (coverage != BoundCoverage || canopy != BoundCanopy || area != _boundCoverageArea ||
                shade != _boundShade || bareColor != _boundBareColor)
            {
                _boundShade = shade;
                _boundBareColor = bareColor;
                BoundCoverage = coverage;
                BoundCanopy = canopy;
                _boundCoverageArea = area;
                TerrainVirtualTexture.InvalidateWorldArea(null);
            }
            if (valid)
            {
                Shader.SetGlobalTexture(GroundCoverMapId, coverage);
                // A black canopy map gives no plant its own color, so all plants take the world color map.
                Shader.SetGlobalTexture(GroundCoverCanopyId, canopy ? canopy : Texture2D.blackTexture);
                Shader.SetGlobalVector(GroundCoverAreaId, InverseArea(area));
            }
            Shader.SetGlobalVector(GroundCoverStateId, new Vector4(valid ? 1f : 0f, scale, 0f, 0f));
            Shader.SetGlobalVector(GroundCoverMapShadeId, shade);
            Shader.SetGlobalVector(GroundCoverBareId, new Vector4(bare.r, bare.g, bare.b, 1f));
        }

        // The plants of the composer shade the color map in their own way. The far plant color takes the same shade. The
        // surface multiplies the far plant color by the scale, so the shade leaves the scale out.
        private Vector4 FarPlantShade(float scale)
        {
            Vector3 factor = Settings.FarPlantTint;
            float saturation = Settings.FarPlantSaturation;
            if (_composer != null && _composer.TryGetColorMapShade(out Vector3 shade, out float shadeSaturation))
            {
                factor = Vector3.Scale(factor, shade / Mathf.Max(scale, 1e-4f));
                saturation *= shadeSaturation;
            }
            return new Vector4(factor.x, factor.y, factor.z, saturation);
        }

        private static Vector4 InverseArea(Vector4 area)
        {
            return new Vector4(area.x, area.y, 1f / area.z, 1f / area.w);
        }
        #endregion

        #region Saved Tiles
        // The saved slice array exists only while no live slices are bound, so the editor does not hold both arrays.
        // It is built again when the saved maps change.
        private void SyncSavedTiles()
        {
            if (_liveTiles.IsValid)
            {
                if (_savedTiles.IsValid)
                {
                    ReleaseSavedTiles();
                }
                return;
            }
            if (Settings.Maps == _savedTilesSource && (!Settings.Maps || Settings.Maps.Version == _savedTilesVersion)) return;
            ReleaseSavedTiles();
            BuildSavedTiles();
        }

        // Copies the saved slice textures into one array on the GPU. Slices with another size, format or mip count than
        // the first slice are left out.
        private void BuildSavedTiles()
        {
            _savedTilesSource = Settings.Maps;
            _savedTilesVersion = Settings.Maps ? Settings.Maps.Version : 0;
            if (!Settings.Maps || Settings.Maps.Cells.Length == 0 ||
                Settings.Maps.ColorTiles.Length != Settings.Maps.Cells.Length) return;
            Texture2D first = Array.Find(Settings.Maps.ColorTiles, tile => tile);
            if (!first) return;
            var cells = new List<Vector2Int>();
            var tiles = new List<Texture2D>();
            for (int slice = 0; slice < Settings.Maps.Cells.Length; slice++)
            {
                Texture2D tile = Settings.Maps.ColorTiles[slice];
                if (!tile || tile.width != GroundColorTiles.SliceSize || tile.height != GroundColorTiles.SliceSize ||
                    tile.graphicsFormat != first.graphicsFormat || tile.mipmapCount != first.mipmapCount)
                {
                    Debug.LogWarning("[Looga Terrain] The saved color slice of cell " + Settings.Maps.Cells[slice] +
                        " does not match the first slice. It is left out.", Settings.Maps);
                    continue;
                }
                cells.Add(Settings.Maps.Cells[slice]);
                tiles.Add(tile);
            }
            if (tiles.Count == 0) return;
            var array = new Texture2DArray(first.width, first.height, tiles.Count, first.graphicsFormat,
                TextureCreationFlags.MipChain, first.mipmapCount)
            {
                name = "Ground Color Tiles (saved)", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear,
                anisoLevel = first.anisoLevel, hideFlags = HideFlags.HideAndDontSave
            };
            array.Apply(false, true);
            for (int slice = 0; slice < tiles.Count; slice++)
            {
                Graphics.CopyTexture(tiles[slice], 0, array, slice);
                // The array holds the slice now. A later read loads the asset again.
                if (!Application.isEditor) Resources.UnloadAsset(tiles[slice]);
            }
            Texture2D index = GroundColorTiles.CreateIndex(cells.ToArray(), out Vector2Int minimum);
            index.hideFlags = HideFlags.HideAndDontSave;
            _savedTiles = ToTiles(array, index, minimum);
        }

        private void ReleaseSavedTiles()
        {
            DestroyRuntime(_savedTiles.Tiles);
            DestroyRuntime(_savedTiles.Index);
            _savedTiles = default;
            _savedTilesSource = null;
        }

        private static void DestroyRuntime(UnityEngine.Object texture)
        {
            if (!texture) return;
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(texture);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }
        #endregion

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetState()
        {
            ForgetCurrent();
        }
    }
}
