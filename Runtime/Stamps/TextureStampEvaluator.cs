using System;
using System.Collections.Generic;
using LoogaSoft.Terrain.Surface;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Runs texture modifiers on the GPU, one tile at a time, at the alphamap resolution of the tile. Each modifier is a
    /// full-screen pass from one pair of 8-bit layer and weight maps into another, last modifier first.
    /// The edge copy then makes shared tile edges equal, and the alphamap pass divides the four weights by their sum.
    /// </summary>
    internal sealed class TextureStampEvaluator : IDisposable
    {
        private const string RasterName = "LoogaTextureStampRaster";
        private const string ComputeName = "LoogaTextureStamps";
        // Eight alphamaps hold 32 terrain layers, the layer index range of the layer maps.
        private const int MaximumAlphamaps = 8;
        private const int StampPass = 0;
        private const int PathPass = 1;

        private static readonly int LayerMapId = Shader.PropertyToID("_LayerMap");
        private static readonly int WeightMapId = Shader.PropertyToID("_WeightMap");
        private static readonly int AlphamapSizeId = Shader.PropertyToID("_AlphamapSize");
        private static readonly int LayerId = Shader.PropertyToID("_Layer");
        private static readonly int TileLayersId = Shader.PropertyToID("_TileLayers");
        private static readonly int TileWeightsId = Shader.PropertyToID("_TileWeights");
        private static readonly int NeighborLayersId = Shader.PropertyToID("_NeighborLayers");
        private static readonly int NeighborWeightsId = Shader.PropertyToID("_NeighborWeights");
        private static readonly int LayerRemapId = Shader.PropertyToID("_LayerRemap");
        private static readonly int SideId = Shader.PropertyToID("_Side");
        private static readonly int WidthId = Shader.PropertyToID("_Width");
        private static readonly int HeightId = Shader.PropertyToID("_Height");
        private static readonly int AlphamapCountId = Shader.PropertyToID("_AlphamapCount");
        private static readonly int NewAlphamapId = Shader.PropertyToID("_NewAlphamap");
        private static readonly int OldAlphamapId = Shader.PropertyToID("_OldAlphamap");
        private static readonly int AlphamapChangesId = Shader.PropertyToID("_AlphamapChanges");
        private static readonly int AlphamapCheckSizeId = Shader.PropertyToID("_AlphamapCheckSize");
        private static readonly int AlphamapCheckIndexId = Shader.PropertyToID("_AlphamapCheckIndex");
        private static readonly int AlphamapIndexId = Shader.PropertyToID("_AlphamapIndex");
        // The levels of the weight noise. They are in world space and add up, which are the default values of the shader.
        private static readonly int[] WeightNoiseTypeIds =
        {
            Shader.PropertyToID("_WeightNoiseType"), Shader.PropertyToID("_Weight2NoiseType"),
            Shader.PropertyToID("_Weight3NoiseType"), Shader.PropertyToID("_Weight4NoiseType")
        };
        private static readonly int[] WeightNoiseParamsIds =
        {
            Shader.PropertyToID("_WeightNoiseParams"), Shader.PropertyToID("_Weight2NoiseParams"),
            Shader.PropertyToID("_Weight3NoiseParams"), Shader.PropertyToID("_Weight4NoiseParams")
        };
        private static readonly int PathDistanceId = Shader.PropertyToID("_PathDistance");
        private static readonly int PathTextureWidthId = Shader.PropertyToID("_PathTextureWidth");
        private static readonly int PathTextureSmoothnessId = Shader.PropertyToID("_PathTextureSmoothness");
        private static readonly int PathTextureWeightId = Shader.PropertyToID("_PathTextureWeight");
        private static readonly int[] AlphamapIds =
        {
            Shader.PropertyToID("_Alphamap0"), Shader.PropertyToID("_Alphamap1"), Shader.PropertyToID("_Alphamap2"),
            Shader.PropertyToID("_Alphamap3"), Shader.PropertyToID("_Alphamap4"), Shader.PropertyToID("_Alphamap5"),
            Shader.PropertyToID("_Alphamap6"), Shader.PropertyToID("_Alphamap7")
        };

        /// <summary>Layer and weight maps of one tile: the four strongest layers of each texel.</summary>
        internal sealed class TileLayers : IDisposable
        {
            internal const string LayersName = "Looga Stamps Layers";
            internal const string WeightsName = "Looga Stamps Weights";

            internal readonly UnityEngine.Terrain Terrain;
            internal readonly StampMap LayersMap;
            internal readonly StampMap WeightsMap;

            internal TileLayers(UnityEngine.Terrain terrain, StampMap layers, StampMap weights)
            {
                Terrain = terrain;
                LayersMap = layers;
                WeightsMap = weights;
            }

            internal TileLayers(UnityEngine.Terrain terrain, RenderTexture layers, RenderTexture weights) :
                this(terrain, new StampMap(layers, true), new StampMap(weights, true))
            {
            }

            /// <summary>The layer map, or null while the map is only in its file (<see cref="Load"/>).</summary>
            internal RenderTexture Layers => LayersMap.Texture;

            /// <summary>The weight map, or null while the map is only in its file (<see cref="Load"/>).</summary>
            internal RenderTexture Weights => WeightsMap.Texture;

            internal int Width => LayersMap.Width;

            /// <summary>True when the maps are in textures or in files.</summary>
            internal bool HasContent => LayersMap.HasContent && WeightsMap.HasContent;

            /// <summary>Reads the maps that are only in their files. False when a file is not readable.</summary>
            internal bool Load()
            {
                return LayersMap.Load() && WeightsMap.Load();
            }

            // The outer texels of the maps before the edge copy: the bottom and top rows and the left and right columns,
            // first of the layers and then of the weights. KeepStoredBorders writes up to two texels deep.
            private const int BorderTexels = 2;
            private RenderTexture _rawRows;
            private RenderTexture _rawColumns;

            /// <summary>True when <see cref="CopyRaw"/> can give the maps before the edge copy.</summary>
            internal bool HasRawMaps => HasRawBorders && Layers && Weights;

            /// <summary>True when the map keeps its border texels from before the edge copy.</summary>
            internal bool HasRawBorders => _rawRows && _rawColumns;

            /// <summary>
            /// Keeps the border texels, which the edge copy changes. Call it before the edge copy, and only for maps
            /// without stamps that read placement fields: the placements do not read these stamps.
            /// </summary>
            internal void KeepRawBorders()
            {
                ReleaseRawBorders();
                RenderTextureDescriptor descriptor = Layers.descriptor;
                descriptor.enableRandomWrite = false;
                int width = descriptor.width;
                int height = descriptor.height;
                descriptor.height = 4 * BorderTexels;
                _rawRows = RenderTexture.GetTemporary(descriptor);
                descriptor.width = 4 * BorderTexels;
                descriptor.height = height;
                _rawColumns = RenderTexture.GetTemporary(descriptor);
                for (int part = 0; part < 4; part++)
                {
                    RenderTexture map = part < 2 ? Layers : Weights;
                    bool far = part % 2 == 1;
                    Graphics.CopyTexture(map, 0, 0, 0, far ? height - BorderTexels : 0, width, BorderTexels, _rawRows, 0, 0,
                        0, part * BorderTexels);
                    Graphics.CopyTexture(map, 0, 0, far ? width - BorderTexels : 0, 0, BorderTexels, height, _rawColumns, 0,
                        0, part * BorderTexels, 0);
                }
            }

            /// <summary>A copy of the maps as they were before the edge copy. The caller disposes it.</summary>
            internal TileLayers CopyRaw()
            {
                RenderTexture previous = RenderTexture.active;
                var copy = new TileLayers(Terrain, CreateMap(Layers.descriptor, LayersName),
                    CreateMap(Weights.descriptor, WeightsName));
                RenderTexture.active = previous;
                Graphics.CopyTexture(Layers, copy.Layers);
                Graphics.CopyTexture(Weights, copy.Weights);
                int width = Layers.width;
                int height = Layers.height;
                for (int part = 0; part < 4; part++)
                {
                    RenderTexture map = part < 2 ? copy.Layers : copy.Weights;
                    bool far = part % 2 == 1;
                    Graphics.CopyTexture(_rawRows, 0, 0, 0, part * BorderTexels, width, BorderTexels, map, 0, 0, 0,
                        far ? height - BorderTexels : 0);
                    Graphics.CopyTexture(_rawColumns, 0, 0, part * BorderTexels, 0, BorderTexels, height, map, 0, 0,
                        far ? width - BorderTexels : 0, 0);
                }
                return copy;
            }

            /// <summary>Releases the border texels. The maps stay.</summary>
            internal void ReleaseRawBorders()
            {
                if (_rawRows) RenderTexture.ReleaseTemporary(_rawRows);
                if (_rawColumns) RenderTexture.ReleaseTemporary(_rawColumns);
                _rawRows = null;
                _rawColumns = null;
            }

            public void Dispose()
            {
                ReleaseRawBorders();
                LayersMap.Dispose();
                WeightsMap.Dispose();
            }
        }

        private readonly Material _material;
        private readonly HeightStampEvaluator.MaterialTarget _target;
        private readonly ComputeShader _compute;
        private readonly int _copyEdgeKernel;
        private readonly int _writeKernel;
        private readonly int _writeOneKernel;
        private readonly int _checkKernel;
        private readonly SplineDistanceField _distanceFields;
        private readonly List<LoogaPathSpline> _pathPlaces = new();
        private readonly WaterDistanceField _waterFields;
        private readonly RenderBuffer[] _renderTargets = new RenderBuffer[2];
        private readonly float[] _remap = new float[256];
        private GraphicsBuffer _remapBuffer;
        private RenderTexture _unusedAlphamap;

        /// <param name="distanceFields">Spline distance field cache, shared with the height passes.</param>
        /// <param name="waterFields">Water field cache, shared with the height passes.</param>
        internal TextureStampEvaluator(SplineDistanceField distanceFields, WaterDistanceField waterFields)
        {
            var shader = Resources.Load<Shader>(RasterName);
            _compute = Resources.Load<ComputeShader>(ComputeName);
            if (!shader || !_compute || !SystemInfo.supportsComputeShaders)
            {
                throw new NotSupportedException("Looga texture stamps require compute shaders and the " + RasterName +
                    " shader.");
            }
            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _target = new HeightStampEvaluator.MaterialTarget(_material);
            _copyEdgeKernel = _compute.FindKernel("CopyEdge");
            _writeKernel = _compute.FindKernel("WriteAlphamaps");
            _writeOneKernel = _compute.FindKernel("WriteAlphamap");
            _checkKernel = _compute.FindKernel("CountAlphamapChanges");
            _distanceFields = distanceFields;
            _waterFields = waterFields;
        }

        /// <summary>Texture passes applied by the last <see cref="EvaluateTile"/> call.</summary>
        internal int LastPassCount { get; private set; }

        public void Dispose()
        {
            if (_material) UnityEngine.Object.DestroyImmediate(_material);
            _remapBuffer?.Release();
            _remapBuffer = null;
            if (_unusedAlphamap)
            {
                _unusedAlphamap.Release();
                UnityEngine.Object.DestroyImmediate(_unusedAlphamap);
            }
        }

        /// <summary>True when a texture stamp on the tile reads the water flow of the ground.</summary>
        internal static bool ReadsFlow(in StampTile tile, IReadOnlyList<LoogaTextureModifier> modifiers)
        {
            foreach (LoogaTextureModifier modifier in modifiers)
            {
                if (modifier is LoogaTextureStamp stamp &&
                    TerrainFieldMaps.UsesFlow(stamp.FieldFilter, stamp.FieldFilter2) &&
                    stamp.Touches(tile.WorldRect)) return true;
            }
            return false;
        }

        /// <summary>Applies the modifiers to one tile, last modifier first. The caller disposes the result.</summary>
        /// <param name="heights">
        /// Current heights with anisoLevel 0 for a terrain of the world, or null for other terrains. Height and slope
        /// filters read the tile, and the slope filter also reads its neighbors.
        /// </param>
        /// <param name="fields">Measures the terrain fields and the steepness of the filters.</param>
        /// <param name="placementFields">
        /// Placement field map of the tile (PlacementFieldMaps). Null skips the stamps that read placement fields.
        /// </param>
        internal TileLayers EvaluateTile(in StampTile tile, IReadOnlyList<LoogaTextureModifier> modifiers,
            Func<UnityEngine.Terrain, RenderTexture> heights, TerrainFieldMaps fields,
            Texture placementFields = null)
        {
            TerrainData data = tile.Terrain.terrainData;
            int controlResolution = ControlResolution(tile.Terrain);
            RenderTextureDescriptor descriptor = MapDescriptor(controlResolution);
            RenderTexture layers = CreateMap(descriptor, TileLayers.LayersName);
            RenderTexture weights = CreateMap(descriptor, TileLayers.WeightsName);
            RenderTexture nextLayers = CreateMap(descriptor, "Looga Stamps Layers B");
            RenderTexture nextWeights = CreateMap(descriptor, "Looga Stamps Weights B");
            TerrainLayer[] terrainLayers = data.terrainLayers;
            Rect tileRect = tile.WorldRect;
            RenderTexture previous = RenderTexture.active;
            LastPassCount = 0;
            try
            {
                _material.SetVector(AlphamapSizeId, new Vector2(descriptor.width, descriptor.height));
                bool readsHeights = false;
                bool readsSlope = false;
                foreach (LoogaTextureModifier modifier in modifiers)
                {
                    if (modifier is not LoogaTextureStamp stamp || !stamp.Touches(tileRect))
                    {
                        continue;
                    }
                    readsHeights |= stamp.HeightFilter.Enabled || stamp.WaterFilter.ReadsHeights;
                    readsSlope |= stamp.SlopeFilter.Enabled;
                }
                RenderTexture height = readsHeights ? heights(tile.Terrain) : null;
                RenderTexture steepness = readsSlope ? fields.GetSteepness(tile, heights) : null;
                StampFilterBinding.SetTile(_material, tile, height, steepness);
                float step = 1f / Mathf.Max(1, descriptor.width - 1);
                StampFilterBinding.SetSampleStep(_material, step, step);
                for (int i = modifiers.Count - 1; i >= 0; i--)
                {
                    LoogaTextureModifier modifier = modifiers[i];
                    if (!modifier.Touches(tileRect)) continue;
                    int layer = Array.IndexOf(terrainLayers, modifier.Layer);
                    if (layer < 0) continue;
                    if (modifier is LoogaTextureStamp stamp)
                    {
                        if (stamp.ReadsPlacementFields && !placementFields) continue;
                        SetStamp(tile, stamp, layer, height, steepness);
                        bool flow = TerrainFieldMaps.UsesFlow(stamp.FieldFilter, stamp.FieldFilter2);
                        TerrainFieldMaps.TileFields tileFields =
                            stamp.UsesTerrainFields ? fields.Get(tile, heights, flow) : null;
                        TerrainFieldMaps.SetFilters(_material, stamp.FieldFilter, stamp.FieldFilter2, tileFields,
                            placementFields);
                        Apply(StampPass);
                    }
                    else if (modifier is LoogaPathTexture pathTexture && pathTexture.Path)
                    {
                        pathTexture.Path.GetPlaces(tileRect, _pathPlaces);
                        foreach (LoogaPathSpline place in _pathPlaces)
                        {
                            SetPathTexture(tile, pathTexture, place, layer);
                            Apply(PathPass);
                        }
                    }
                }

                void Apply(int pass)
                {
                    _material.SetTexture(LayerMapId, layers);
                    _material.SetTexture(WeightMapId, weights);
                    _renderTargets[0] = nextLayers.colorBuffer;
                    _renderTargets[1] = nextWeights.colorBuffer;
                    Graphics.SetRenderTarget(_renderTargets, nextLayers.depthBuffer);
                    Graphics.Blit(null, _material, pass);
                    (layers, nextLayers) = (nextLayers, layers);
                    (weights, nextWeights) = (nextWeights, weights);
                    LastPassCount++;
                }
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(nextLayers);
                RenderTexture.ReleaseTemporary(nextWeights);
            }
            // The passes swap the textures, so the names can be those of the other pair.
            layers.name = TileLayers.LayersName;
            weights.name = TileLayers.WeightsName;
            return new TileLayers(tile.Terrain, layers, weights);
        }

        private void SetStamp(in StampTile tile, LoogaTextureStamp stamp, int layer, bool hasHeights, bool hasSteepness)
        {
            StampFilterBinding.SetStamp(_material, tile, stamp.transform, stamp.Weight, stamp.ClampFalloffTexture,
                stamp.BreakTextureRepeat);
            _material.SetFloat(LayerId, layer);
            HeightStampEvaluator.SetFalloff(_target, tile, stamp.Falloff, _distanceFields, _waterFields,
                LoogaStampTextureSource.FalloffTextureOf(stamp, stamp.Falloff));

            StampNoiseSettings weightNoise = stamp.WeightNoise;
            SetWeightNoise(0, weightNoise.Type, weightNoise.Parameters);
            IReadOnlyList<StampNoiseLevel> levels = weightNoise.MoreLevels;
            for (int level = 1; level < WeightNoiseTypeIds.Length; level++)
            {
                StampNoiseLevel noise = level <= levels.Count ? levels[level - 1] : null;
                SetWeightNoise(level, noise?.Type ?? StampNoiseType.None, noise?.Parameters ?? Vector4.zero);
            }

            StampFilterBinding.SetHeightFilter(_material, tile, stamp.HeightFilter, hasHeights);
            StampFilterBinding.SetSlopeFilter(_material, stamp.SlopeFilter, hasSteepness);
            HeightStampEvaluator.SetWaterFilter(_target, tile, stamp.WaterFilter, _waterFields);
        }

        private void SetWeightNoise(int level, StampNoiseType type, Vector4 parameters)
        {
            _material.SetInteger(WeightNoiseTypeIds[level], type == StampNoiseType.Texture ? 0 : (int)type);
            _material.SetVector(WeightNoiseParamsIds[level], parameters);
        }

        private void SetPathTexture(in StampTile tile, LoogaPathTexture pathTexture, LoogaPathSpline place, int layer)
        {
            Texture distance = _distanceFields.GetPath(tile, pathTexture.Path, place);
            _material.SetTexture(PathDistanceId, distance);
            _material.SetFloat(LayerId, layer);
            _material.SetFloat(PathTextureWidthId, pathTexture.Width);
            _material.SetFloat(PathTextureSmoothnessId, pathTexture.Smoothness);
            _material.SetFloat(PathTextureWeightId, pathTexture.Weight);
        }

        /// <summary>A cleared layer or weight map for <see cref="TileLayers"/>. Release it with ReleaseTemporary.</summary>
        /// <summary>The layer and weight maps of a terrain. Random write: the edge copy writes into the maps.</summary>
        internal static RenderTextureDescriptor MapDescriptor(int resolution)
        {
            return new RenderTextureDescriptor(resolution, resolution, GraphicsFormat.R8G8B8A8_UNorm, 0)
            {
                enableRandomWrite = true
            };
        }

        internal static RenderTexture CreateMap(RenderTextureDescriptor descriptor, string name)
        {
            RenderTexture map = RenderTexture.GetTemporary(descriptor);
            map.name = name;
            map.filterMode = FilterMode.Point;
            map.wrapMode = TextureWrapMode.Clamp;
            RenderTexture.active = map;
            GL.Clear(false, true, Color.clear);
            return map;
        }

        #region Edges and alphamaps
        /// <summary>
        /// Copies the shared edges of neighbor tiles in the list, in list order. Each
        /// tile takes the edge of its left, right, top and bottom neighbor in turn.
        /// </summary>
        internal void CopyEdges(IReadOnlyList<TileLayers> tiles)
        {
            var byTerrain = new Dictionary<UnityEngine.Terrain, TileLayers>(tiles.Count);
            foreach (TileLayers tile in tiles)
            {
                byTerrain[tile.Terrain] = tile;
            }
            _remapBuffer ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, _remap.Length, sizeof(float));
            foreach (TileLayers tile in tiles)
            {
                UnityEngine.Terrain terrain = tile.Terrain;
                CopyEdge(tile, terrain.leftNeighbor, 0, byTerrain);
                CopyEdge(tile, terrain.rightNeighbor, 1, byTerrain);
                CopyEdge(tile, terrain.topNeighbor, 2, byTerrain);
                CopyEdge(tile, terrain.bottomNeighbor, 3, byTerrain);
            }
        }

        /// <summary>
        /// After the edge copy of a region update, gives each tile its stored texels where the copy depends on terrains
        /// that the update did not evaluate: every edge against such a terrain, and two by two texels at every corner
        /// that touches one. The copy order decides these texels in a full update, and a neighbor with another
        /// resolution maps the texel next to a corner to its own corner. The region must stay away from these texels.
        /// </summary>
        /// <param name="stored">Maps of the last write for all terrains of the world.</param>
        internal static void KeepStoredBorders(IReadOnlyList<TileLayers> tiles,
            IReadOnlyDictionary<UnityEngine.Terrain, TileLayers> stored)
        {
            var evaluated = new HashSet<UnityEngine.Terrain>();
            foreach (TileLayers tile in tiles)
            {
                evaluated.Add(tile.Terrain);
            }
            foreach (TileLayers tile in tiles)
            {
                if (!stored.TryGetValue(tile.Terrain, out TileLayers previous)) continue;
                if (previous.Layers.width != tile.Layers.width || previous.Layers.height != tile.Layers.height) continue;
                UnityEngine.Terrain terrain = tile.Terrain;
                int width = tile.Layers.width;
                int height = tile.Layers.height;
                if (IsOutside(terrain.leftNeighbor)) Keep(0, 0, 1, height);
                if (IsOutside(terrain.rightNeighbor)) Keep(width - 1, 0, 1, height);
                if (IsOutside(terrain.topNeighbor)) Keep(0, height - 1, width, 1);
                if (IsOutside(terrain.bottomNeighbor)) Keep(0, 0, width, 1);
                KeepCorner(0, 0, terrain.leftNeighbor, terrain.bottomNeighbor, false, false);
                KeepCorner(width - 2, 0, terrain.rightNeighbor, terrain.bottomNeighbor, true, false);
                KeepCorner(0, height - 2, terrain.leftNeighbor, terrain.topNeighbor, false, true);
                KeepCorner(width - 2, height - 2, terrain.rightNeighbor, terrain.topNeighbor, true, true);

                void KeepCorner(int x, int y, UnityEngine.Terrain side, UnityEngine.Terrain vertical, bool toRight,
                    bool toTop)
                {
                    UnityEngine.Terrain diagonal = side ? (toTop ? side.topNeighbor : side.bottomNeighbor) : null;
                    if (!diagonal && vertical)
                    {
                        diagonal = toRight ? vertical.rightNeighbor : vertical.leftNeighbor;
                    }
                    if (IsOutside(side) || IsOutside(vertical) || IsOutside(diagonal))
                    {
                        Keep(x, y, 2, 2);
                    }
                }

                void Keep(int x, int y, int blockWidth, int blockHeight)
                {
                    Graphics.CopyTexture(previous.Layers, 0, 0, x, y, blockWidth, blockHeight, tile.Layers, 0, 0, x, y);
                    Graphics.CopyTexture(previous.Weights, 0, 0, x, y, blockWidth, blockHeight, tile.Weights, 0, 0, x,
                        y);
                }
            }

            // A terrain of the world that the update did not evaluate. Other terrains take no part in the edge copy.
            bool IsOutside(UnityEngine.Terrain neighbor)
            {
                return neighbor && !evaluated.Contains(neighbor) && stored.ContainsKey(neighbor);
            }
        }

        private void CopyEdge(TileLayers tile, UnityEngine.Terrain neighbor, int side,
            Dictionary<UnityEngine.Terrain, TileLayers> byTerrain)
        {
            if (!neighbor || !byTerrain.TryGetValue(neighbor, out TileLayers other)) return;
            TerrainLayer[] own = tile.Terrain.terrainData.terrainLayers;
            TerrainLayer[] theirs = neighbor.terrainData.terrainLayers;
            Array.Clear(_remap, 0, _remap.Length);
            for (int i = 0; i < theirs.Length && i < _remap.Length; i++)
            {
                _remap[i] = Array.IndexOf(own, theirs[i]);
            }
            _remapBuffer.SetData(_remap);
            int width = tile.Layers.width - 1;
            int height = tile.Layers.height - 1;
            _compute.SetBuffer(_copyEdgeKernel, LayerRemapId, _remapBuffer);
            _compute.SetTexture(_copyEdgeKernel, TileLayersId, tile.Layers);
            _compute.SetTexture(_copyEdgeKernel, TileWeightsId, tile.Weights);
            _compute.SetTexture(_copyEdgeKernel, NeighborLayersId, other.Layers);
            _compute.SetTexture(_copyEdgeKernel, NeighborWeightsId, other.Weights);
            _compute.SetInt(SideId, side);
            _compute.SetInt(WidthId, width);
            _compute.SetInt(HeightId, height);
            int length = (side <= 1 ? height : width) + 1;
            _compute.Dispatch(_copyEdgeKernel, Mathf.CeilToInt(length / 64f), 1, 1);
        }

        /// <summary>
        /// Writes the alphamaps of one tile: one RGBA texture for each four terrain layers, in the alphamap format of
        /// the terrain. The caller releases the textures with RenderTexture.ReleaseTemporary.
        /// </summary>
        internal RenderTexture[] WriteAlphamaps(TileLayers tile)
        {
            TerrainData data = tile.Terrain.terrainData;
            int count = AlphamapCount(data);
            int resolution = ControlResolution(tile.Terrain);
            var descriptor = new RenderTextureDescriptor(resolution, resolution, GraphicsFormat.R8G8B8A8_UNorm, 0)
            {
                enableRandomWrite = true
            };
            var alphamaps = new RenderTexture[count];
            for (int i = 0; i < MaximumAlphamaps; i++)
            {
                RenderTexture target;
                if (i < count)
                {
                    alphamaps[i] = RenderTexture.GetTemporary(descriptor);
                    alphamaps[i].name = "Looga Stamps Alphamap " + i;
                    target = alphamaps[i];
                }
                else
                {
                    target = GetUnusedAlphamap();
                }
                _compute.SetTexture(_writeKernel, AlphamapIds[i], target);
            }
            _compute.SetTexture(_writeKernel, LayerMapId, tile.Layers);
            _compute.SetTexture(_writeKernel, WeightMapId, tile.Weights);
            _compute.SetInt(AlphamapCountId, count);
            _compute.SetInts(AlphamapSizeId, descriptor.width, descriptor.height);
            _compute.Dispatch(_writeKernel, Mathf.CeilToInt(descriptor.width / 8f),
                Mathf.CeilToInt(descriptor.height / 8f), 1);
            return alphamaps;
        }

        /// <summary>
        /// Writes one alphamap of a tile into a target with the alphamap size and format of the terrain. One target can
        /// stage all alphamaps of a tile in turn.
        /// </summary>
        internal void WriteAlphamap(TileLayers tile, int index, RenderTexture target)
        {
            _compute.SetTexture(_writeOneKernel, AlphamapIds[0], target);
            _compute.SetTexture(_writeOneKernel, LayerMapId, tile.Layers);
            _compute.SetTexture(_writeOneKernel, WeightMapId, tile.Weights);
            _compute.SetInt(AlphamapIndexId, index);
            _compute.SetInts(AlphamapSizeId, target.width, target.height);
            _compute.Dispatch(_writeOneKernel, Mathf.CeilToInt(target.width / 8f), Mathf.CeilToInt(target.height / 8f),
                1);
        }

        /// <summary>Number of alphamaps that the passes write for a terrain (32 layers at most).</summary>
        internal static int AlphamapCount(TerrainData data)
        {
            return Mathf.Min(data.alphamapTextureCount, MaximumAlphamaps);
        }

        /// <summary>
        /// The size of the texture layer maps of a terrain: the size of its stored packed maps in packed storage
        /// (<see cref="LoogaTerrainSurfaceBinding.ControlResolution"/>), else its alphamap resolution.
        /// </summary>
        internal static int ControlResolution(UnityEngine.Terrain terrain)
        {
            return StoresPacked(terrain, out LoogaTerrainSurfaceBinding binding) ? binding.ControlResolution
                : terrain.terrainData.alphamapResolution;
        }

        /// <summary>True when the terrain keeps its texture layers in packed storage (a LoogaControlMaps asset).</summary>
        internal static bool StoresPacked(UnityEngine.Terrain terrain, out LoogaTerrainSurfaceBinding binding)
        {
            return LoogaTerrainTile.TryGet(terrain, out binding) && binding.StoresPackedControls;
        }

        /// <summary>
        /// Writes the alphamaps of one tile with mips made as a terrain data makes them: the GPU writes mip 0, and
        /// Texture2D.Apply makes the mips on the CPU. The packed maps of these textures equal the packed maps of the same
        /// alphamaps in a terrain data, byte for byte (GPU mip generation rounds differently). The caller destroys the
        /// textures.
        /// </summary>
        internal Texture2D[] WriteAlphamapsWithMips(TileLayers tile)
        {
            RenderTexture[] alphamaps = WriteAlphamaps(tile);
            try
            {
                return WithCpuMips(alphamaps);
            }
            finally
            {
                foreach (RenderTexture alphamap in alphamaps)
                {
                    RenderTexture.ReleaseTemporary(alphamap);
                }
            }
        }

        /// <summary>
        /// Reads mip 0 of alphamap render textures and makes textures with the mips that a terrain data makes
        /// (Texture2D.Apply on linear RGBA32). The caller destroys the textures.
        /// </summary>
        internal static Texture2D[] WithCpuMips(IReadOnlyList<RenderTexture> alphamaps)
        {
            var requests = new AsyncGPUReadbackRequest[alphamaps.Count];
            for (int i = 0; i < alphamaps.Count; i++)
            {
                requests[i] = AsyncGPUReadback.Request(alphamaps[i], 0, TextureFormat.RGBA32);
            }
            AsyncGPUReadback.WaitAllRequests();
            var textures = new Texture2D[alphamaps.Count];
            for (int i = 0; i < alphamaps.Count; i++)
            {
                if (requests[i].hasError)
                {
                    foreach (Texture2D texture in textures)
                    {
                        if (texture) UnityEngine.Object.DestroyImmediate(texture);
                    }
                    throw new InvalidOperationException("Looga Stamps: the GPU readback of an alphamap failed.");
                }
                textures[i] = new Texture2D(alphamaps[i].width, alphamaps[i].height, TextureFormat.RGBA32, true, true)
                {
                    name = "Looga Stamps Alphamap Mips " + i,
                    hideFlags = HideFlags.HideAndDontSave
                };
                textures[i].SetPixelData(requests[i].GetData<byte>(), 0);
                textures[i].Apply(true, false);
            }
            return textures;
        }

        /// <summary>
        /// Writes the alphamaps of evaluated tiles and compares them with the current terrain alphamaps on the GPU.
        /// Nothing is written to the terrains. The caller reads the result when <see cref="AlphamapCheck.IsDone"/> is
        /// true, and disposes the check. The tiles stay with the caller.
        /// </summary>
        internal AlphamapCheck StartAlphamapCheck(IReadOnlyList<TileLayers> tiles)
        {
            var check = new AlphamapCheck(tiles);
            if (tiles.Count == 0) return check;

            // For each tile: count, x min, y min, x max, y max of the changed texels. See CountAlphamapChanges.
            var values = new uint[tiles.Count * 5];
            for (int i = 0; i < tiles.Count; i++)
            {
                values[i * 5 + 1] = uint.MaxValue;
                values[i * 5 + 2] = uint.MaxValue;
            }
            check.Buffer = new ComputeBuffer(values.Length, sizeof(uint));
            check.Buffer.SetData(values);
            _compute.SetBuffer(_checkKernel, AlphamapChangesId, check.Buffer);
            for (int i = 0; i < tiles.Count; i++)
            {
                TerrainData data = tiles[i].Terrain.terrainData;
                RenderTexture[] alphamaps = WriteAlphamaps(tiles[i]);
                LoogaPackedControls evaluated = null;
                try
                {
                    int resolution = ControlResolution(tiles[i].Terrain);
                    _compute.SetInts(AlphamapCheckSizeId, resolution, resolution);
                    _compute.SetInt(AlphamapCheckIndexId, i);
                    if (StoresPacked(tiles[i].Terrain, out LoogaTerrainSurfaceBinding binding))
                    {
                        // Packed storage: mip 0 of the packed maps decides; their mips follow from it.
                        evaluated = new LoogaPackedControls();
                        evaluated.Pack(alphamaps);
                        LoogaPackedControls current = binding.PackedControls;
                        Dispatch(evaluated.Index, current != null ? current.Index : Texture2D.blackTexture, resolution);
                        Dispatch(evaluated.Weight, current != null ? current.Weight : Texture2D.blackTexture, resolution);
                        continue;
                    }
                    for (int m = 0; m < alphamaps.Length; m++)
                    {
                        Dispatch(alphamaps[m], data.GetAlphamapTexture(m), resolution);
                    }
                }
                finally
                {
                    evaluated?.Release();
                    foreach (RenderTexture alphamap in alphamaps)
                    {
                        RenderTexture.ReleaseTemporary(alphamap);
                    }
                }
            }
            check.Start();
            return check;
        }

        // One texture pair of an alphamap check. A texel where the two differ counts as changed.
        private void Dispatch(Texture evaluated, Texture current, int resolution)
        {
            _compute.SetTexture(_checkKernel, NewAlphamapId, evaluated);
            _compute.SetTexture(_checkKernel, OldAlphamapId, current);
            _compute.Dispatch(_checkKernel, Mathf.CeilToInt(resolution / 8f), Mathf.CeilToInt(resolution / 8f), 1);
        }

        /// <summary>A comparison of evaluated alphamaps with the terrain alphamaps that runs on the GPU.</summary>
        internal sealed class AlphamapCheck : IDisposable
        {
            internal ComputeBuffer Buffer;
            private readonly UnityEngine.Terrain[] _terrains;
            private bool _done;
            private uint[] _values;

            internal AlphamapCheck(IReadOnlyList<TileLayers> tiles)
            {
                _terrains = new UnityEngine.Terrain[tiles.Count];
                for (int i = 0; i < tiles.Count; i++)
                {
                    _terrains[i] = tiles[i].Terrain;
                }
            }

            /// <summary>True when <see cref="ReadChangedAreas"/> gives the result without a wait.</summary>
            internal bool IsDone => Buffer == null || _done;

            internal void Start()
            {
                AsyncGPUReadback.Request(Buffer, OnComplete);
            }

            // Unity disposes a done request and its data after its frame, so the callback copies the result.
            private void OnComplete(AsyncGPUReadbackRequest request)
            {
                _done = true;
                _values = request.hasError ? null : request.GetData<uint>().ToArray();
            }

            /// <summary>
            /// The world XZ rectangles of the changed texels of each changed terrain. Null when the readback failed:
            /// the caller must then update all terrains.
            /// </summary>
            internal List<Rect> ReadChangedAreas()
            {
                if (Buffer != null && _values == null) return null;

                var areas = new List<Rect>();
                for (int i = 0; i < _terrains.Length; i++)
                {
                    int first = i * 5;
                    if (_values == null || _values[first] == 0 || !_terrains[i]) continue;
                    TerrainData data = _terrains[i].terrainData;
                    Vector3 position = _terrains[i].GetPosition();
                    int resolution = ControlResolution(_terrains[i]);
                    float texelX = data.size.x / (resolution - 1);
                    float texelZ = data.size.z / (resolution - 1);
                    areas.Add(Rect.MinMaxRect(position.x + (_values[first + 1] - 0.5f) * texelX,
                        position.z + (_values[first + 2] - 0.5f) * texelZ,
                        position.x + (_values[first + 3] + 0.5f) * texelX,
                        position.z + (_values[first + 4] + 0.5f) * texelZ));
                }
                return areas;
            }

            public void Dispose()
            {
                Buffer?.Release();
                Buffer = null;
            }
        }

        /// <summary>Staging texture for <see cref="WriteAlphamap"/>. Release it with ReleaseTemporary.</summary>
        internal static RenderTexture CreateAlphamapTarget(TerrainData data)
        {
            var descriptor = new RenderTextureDescriptor(data.alphamapWidth, data.alphamapHeight,
                GraphicsFormat.R8G8B8A8_UNorm, 0)
            {
                enableRandomWrite = true
            };
            RenderTexture target = RenderTexture.GetTemporary(descriptor);
            target.name = "Looga Stamps Alphamap Staging";
            return target;
        }

        // Binding for alphamap slots that the terrain does not have. The kernel does not write it.
        private RenderTexture GetUnusedAlphamap()
        {
            if (_unusedAlphamap) return _unusedAlphamap;
            var descriptor = new RenderTextureDescriptor(1, 1, GraphicsFormat.R8G8B8A8_UNorm, 0)
            {
                enableRandomWrite = true
            };
            _unusedAlphamap = new RenderTexture(descriptor) { name = "Looga Stamps Unused Alphamap" };
            _unusedAlphamap.Create();
            return _unusedAlphamap;
        }
        #endregion
    }
}
