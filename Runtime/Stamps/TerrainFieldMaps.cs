using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Measures the <see cref="TerrainField"/> maps of one tile on the GPU from the heights of the tile and its eight
    /// neighbours. The maps of the last tile stay until another tile is measured or until <see cref="Release"/>, so the
    /// texture and the placement passes of one tile measure it once. The flow map of each tile stays in a cache until
    /// heights change within <see cref="FlowReach"/> of the tile.
    /// </summary>
    internal sealed class TerrainFieldMaps : IDisposable
    {
        private const string ComputeName = "LoogaTerrainFields";

        /// <summary>Largest distance of the face search, in metres. Height changes affect the fields this far.</summary>
        internal const float Reach = 48f;

        /// <summary>
        /// Distance past the tile from which the flow fields collect water, in metres. Height changes affect the flow
        /// fields this far. Upstream areas that start farther away are cut.
        /// </summary>
        internal const float FlowReach = 512f;
        // Flow cells are about this size, in whole heightmap samples.
        private const float FlowCell = 2f;
        // Flow maps that are measured at the same time. Each takes about 45 MB until it is ready.
        private const int MaximumFlowBuilds = 12;

        // Soil slopes can stand at about 50 degrees, so only steeper ground counts as a rock face.
        private const float FaceAngle = 58f;
        private const float MinimumRise = 1f;
        private const float SmallRadius = 4f;
        private const float LargeRadius = 20f;
        private const float ReliefRadius = 8f;
        // Field texels are about this size, in whole heightmap samples.
        private const float TargetCell = 1f;

        private static readonly int FieldSizeId = Shader.PropertyToID("_FieldSize");
        private static readonly int ApronId = Shader.PropertyToID("_Apron");
        private static readonly int GroundSizeId = Shader.PropertyToID("_GroundSize");
        private static readonly int CellId = Shader.PropertyToID("_Cell");
        private static readonly int TexelOriginId = Shader.PropertyToID("_TexelOrigin");
        private static readonly int FacesInId = Shader.PropertyToID("_FacesIn");
        private static readonly int SlotsId = Shader.PropertyToID("_Slots");
        private static readonly int GroundHeightsId = Shader.PropertyToID("_GroundHeights");
        private static readonly int GroundHeightsInId = Shader.PropertyToID("_GroundHeightsIn");
        private static readonly int GroundId = Shader.PropertyToID("_Ground");
        private static readonly int GroundInId = Shader.PropertyToID("_GroundIn");
        private static readonly int ShapeId = Shader.PropertyToID("_Shape");
        private static readonly int FacesId = Shader.PropertyToID("_Faces");
        private static readonly int FaceAngleId = Shader.PropertyToID("_FaceAngle");
        private static readonly int MinimumRiseId = Shader.PropertyToID("_MinimumRise");
        private static readonly int ReachId = Shader.PropertyToID("_Reach");
        private static readonly int SmallRadiusId = Shader.PropertyToID("_SmallRadius");
        private static readonly int LargeRadiusId = Shader.PropertyToID("_LargeRadius");
        private static readonly int ReliefRadiusId = Shader.PropertyToID("_ReliefRadius");
        private static readonly int ReliefId = Shader.PropertyToID("_Relief");
        private static readonly int SurfaceId = Shader.PropertyToID("_Surface");
        private static readonly int WaterInId = Shader.PropertyToID("_WaterIn");
        private static readonly int SurfaceSizeId = Shader.PropertyToID("_SurfaceSize");
        private static readonly int SurfaceOriginId = Shader.PropertyToID("_SurfaceOrigin");
        private static readonly int SurfaceEndId = Shader.PropertyToID("_SurfaceEnd");
        private static readonly int SteepnessOutId = Shader.PropertyToID("_SteepnessOut");
        private static readonly int SteepnessSizeId = Shader.PropertyToID("_SteepnessSize");
        private static readonly int SteepnessTileSizeId = Shader.PropertyToID("_SteepnessTileSize");
        private static readonly int[] HeightsIds =
        {
            Shader.PropertyToID("_Heights0"), Shader.PropertyToID("_Heights1"), Shader.PropertyToID("_Heights2"),
            Shader.PropertyToID("_Heights3"), Shader.PropertyToID("_Heights4"), Shader.PropertyToID("_Heights5"),
            Shader.PropertyToID("_Heights6"), Shader.PropertyToID("_Heights7"), Shader.PropertyToID("_Heights8")
        };

        // Filter uniforms of the raster passes (TerrainFieldFilter.hlsl).
        private static readonly int FieldShapeId = Shader.PropertyToID("_TerrainFieldShape");
        private static readonly int FieldFacesId = Shader.PropertyToID("_TerrainFieldFaces");
        private static readonly int FieldWaterId = Shader.PropertyToID("_TerrainFieldWater");
        private static readonly int FieldWaterSmoothId = Shader.PropertyToID("_TerrainFieldWaterSmooth");
        private static readonly int FieldReliefId = Shader.PropertyToID("_TerrainFieldRelief");
        private static readonly int FieldPlacementsId = Shader.PropertyToID("_TerrainFieldPlacements");
        private static readonly int FieldFilterSettingsId = Shader.PropertyToID("_FieldFilterSettings");
        private static readonly int FieldFilterRangesId = Shader.PropertyToID("_FieldFilterRanges");
        private static readonly int FieldFilterNoiseLevelsId = Shader.PropertyToID("_FieldFilterNoiseLevels");

        /// <summary>The field maps of one tile. See TerrainField for the channels.</summary>
        internal sealed class TileFields
        {
            internal UnityEngine.Terrain Terrain;
            /// <summary>R steepness, G relative height 4 m, B relative height 20 m, A northness.</summary>
            internal RenderTexture Shape;
            /// <summary>R face above distance, G face above angle, B face below distance, A face below drop.</summary>
            internal RenderTexture Faces;
            /// <summary>R height difference of the ground within 8 m.</summary>
            internal RenderTexture Relief;
            /// <summary>R log10 upstream area, G wetness index. Null until a flow field is used.</summary>
            internal Texture2D Water;
            /// <summary>R smooth log10 upstream area. It exists together with Water.</summary>
            internal Texture2D WaterSmooth;

            internal void Release()
            {
                RenderTexture.ReleaseTemporary(Shape);
                RenderTexture.ReleaseTemporary(Faces);
                RenderTexture.ReleaseTemporary(Relief);
                Shape = null;
                Faces = null;
                Relief = null;
                Water = null;
                WaterSmooth = null;
            }
        }

        private sealed class WaterEntry
        {
            internal Texture2D Texture;
            internal Texture2D Smooth;
            // World XZ area whose heights the flow read.
            internal Rect Window;
        }

        // A flow map in work: the ground heights come from the GPU, then a job routes the water.
        private sealed class FlowBuild : IDisposable
        {
            internal StampTile Tile;
            internal int FlowSize;
            internal int Apron;
            internal int GroundSize;
            internal float Cell;
            internal RenderTexture Ground;
            internal AsyncGPUReadbackRequest Request;
            internal JobHandle Job;
            internal NativeArray<float> GroundHeights;
            internal NativeArray<float> Levels;
            internal NativeArray<ushort> Output;
            internal NativeArray<ushort> Smooth;
            // Set by the callback of the readback: the request itself loses its status one frame later.
            internal bool IsRead;
            internal bool HasFailed;
            internal bool IsStarted;
            // The ground or the water changed after the start, so the result is dropped.
            internal bool IsStale;

            public void Dispose()
            {
                // The readback and the job write into the arrays.
                if (!IsRead) Request.WaitForCompletion();
                Job.Complete();
                RenderTexture.ReleaseTemporary(Ground);
                GroundHeights.Dispose();
                Levels.Dispose();
                Output.Dispose();
                Smooth.Dispose();
            }
        }

        private readonly ComputeShader _compute;
        private readonly int _gatherKernel;
        private readonly int _steepnessKernel;
        private readonly int _fieldsKernel;
        private readonly int _blurKernel;
        private readonly int _surfaceKernel;
        private readonly int _tileSteepnessKernel;
        private readonly Vector4[] _slots = new Vector4[9];
        // Filter uniforms. Only the main thread binds filters.
        private static readonly Vector4[] FilterSettings = new Vector4[2];
        private static readonly Vector4[] FilterRanges = new Vector4[2];
        private static readonly Vector4[] FilterNoiseLevels = new Vector4[2 * StampNoise.MostLevels];
        private TileFields _current;
        // Steepness map of the last tile and its terrain.
        private RenderTexture _steepness;
        private UnityEngine.Terrain _steepnessTerrain;
        private readonly Dictionary<UnityEngine.Terrain, WaterEntry> _water = new();
        // Standing water ends the flow. A change of a water surface measures all flow maps again.
        private readonly FlowWaterLevels _waterLevels = new();
        private readonly List<UnityEngine.Terrain> _stale = new();
        private readonly List<StampTile> _flowTiles = new();
        private readonly List<FlowBuild> _flowBuilds = new();

        internal TerrainFieldMaps()
        {
            _compute = Resources.Load<ComputeShader>(ComputeName);
            if (!_compute || !SystemInfo.supportsComputeShaders)
            {
                throw new NotSupportedException("Looga terrain fields require compute shaders and " + ComputeName + ".");
            }
            _gatherKernel = _compute.FindKernel("Gather");
            _steepnessKernel = _compute.FindKernel("Steepness");
            _fieldsKernel = _compute.FindKernel("Fields");
            _blurKernel = _compute.FindKernel("BlurFaces");
            _surfaceKernel = _compute.FindKernel("SurfaceFields");
            _tileSteepnessKernel = _compute.FindKernel("TileSteepness");
        }

        /// <summary>CPU time of the last measurement, in milliseconds. Timing checks read it.</summary>
        internal static double LastMeasureMilliseconds { get; private set; }

        /// <summary>
        /// CPU time of the last flow measurement, with the GPU readback, in milliseconds. It covers all tiles that were
        /// measured together.
        /// </summary>
        internal static double LastFlowMilliseconds { get; private set; }

        public void Dispose()
        {
            Release();
            ClearFlow();
            DisposeFlowBuilds();
            _waterLevels.Dispose();
        }

        /// <summary>The field maps of a tile. The maps stay valid until another tile is measured or Release.</summary>
        /// <param name="heights">Current heights of a terrain of the world, or null for other terrains.</param>
        /// <param name="flow">Also gives the flow map of the tile.</param>
        internal TileFields Get(in StampTile tile, Func<UnityEngine.Terrain, RenderTexture> heights, bool flow = false)
        {
            if (_current == null || _current.Terrain != tile.Terrain)
            {
                _current?.Release();
                _current = null;
                _current = Measure(tile, heights);
            }
            if (flow && _current != null && !_current.Water)
            {
                WaterEntry entry = GetFlow(tile, heights);
                _current.Water = entry?.Texture;
                _current.WaterSmooth = entry?.Smooth;
            }
            return _current;
        }

        /// <summary>
        /// The steepness of the ground in radians, on the heightmap samples of a tile. It reads the neighbour tiles at the
        /// edges, so two tiles have the same steepness on their shared edge. Null when the tile has no heights. The map
        /// stays valid until another tile is measured or Release.
        /// </summary>
        /// <param name="heights">Current heights of a terrain of the world, or null for other terrains.</param>
        internal RenderTexture GetSteepness(in StampTile tile, Func<UnityEngine.Terrain, RenderTexture> heights)
        {
            if (_steepness && _steepnessTerrain == tile.Terrain) return _steepness;
            ReleaseSteepness();
            RenderTexture own = heights(tile.Terrain);
            if (!own) return null;
            BindNeighbours(tile.Terrain, heights, own, _tileSteepnessKernel);
            _steepness = CreateMap(tile.Resolution, GraphicsFormat.R16_SFloat, "Looga Stamps Steepness");
            _steepnessTerrain = tile.Terrain;
            _compute.SetInt(SteepnessSizeId, tile.Resolution);
            _compute.SetVector(SteepnessTileSizeId, new Vector2(tile.Size.x, tile.Size.z));
            _compute.SetTexture(_tileSteepnessKernel, SteepnessOutId, _steepness);
            int groups = Mathf.CeilToInt(tile.Resolution / 8f);
            _compute.Dispatch(_tileSteepnessKernel, groups, groups, 1);
            return _steepness;
        }

        /// <summary>Drops the cached flow maps of the tiles whose flow read heights in the world XZ region.</summary>
        internal void InvalidateFlow(Rect region)
        {
            foreach (FlowBuild build in _flowBuilds)
            {
                build.IsStale |= FlowWindow(build.Tile).Overlaps(region);
            }
            _stale.Clear();
            foreach (KeyValuePair<UnityEngine.Terrain, WaterEntry> pair in _water)
            {
                if (!pair.Key || pair.Value.Window.Overlaps(region))
                {
                    _stale.Add(pair.Key);
                }
            }
            foreach (UnityEngine.Terrain terrain in _stale)
            {
                WaterEntry entry = _water[terrain];
                if (_current != null && _current.Water == entry.Texture)
                {
                    _current.Water = null;
                    _current.WaterSmooth = null;
                }
                DestroyTexture(entry.Texture);
                DestroyTexture(entry.Smooth);
                _water.Remove(terrain);
            }
        }

        /// <summary>Drops all cached flow maps.</summary>
        internal void ClearFlow()
        {
            foreach (FlowBuild build in _flowBuilds)
            {
                build.IsStale = true;
            }
            foreach (WaterEntry entry in _water.Values)
            {
                DestroyTexture(entry.Texture);
                DestroyTexture(entry.Smooth);
            }
            _water.Clear();
            if (_current != null)
            {
                _current.Water = null;
                _current.WaterSmooth = null;
            }
        }

        /// <summary>Releases the maps of the last tile.</summary>
        internal void Release()
        {
            _current?.Release();
            _current = null;
            ReleaseSteepness();
        }

        private void ReleaseSteepness()
        {
            if (_steepness) RenderTexture.ReleaseTemporary(_steepness);
            _steepness = null;
            _steepnessTerrain = null;
        }

        /// <summary>Measures new maps of a tile. The caller releases them with TileFields.Release.</summary>
        internal TileFields Measure(in StampTile tile, Func<UnityEngine.Terrain, RenderTexture> heights)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            RenderTexture own = heights(tile.Terrain);
            if (!own) return null;
            int step = Mathf.Max(1, Mathf.RoundToInt(TargetCell * (tile.Resolution - 1) / tile.Size.x));
            int fieldSize = (tile.Resolution - 1) / step + 1;
            float cell = tile.Size.x / fieldSize;
            int apron = Mathf.CeilToInt(Reach / cell) + 2;
            int groundSize = fieldSize + 2 * apron;

            BindNeighbours(tile.Terrain, heights, own, _gatherKernel);
            _compute.SetInt(FieldSizeId, fieldSize);
            _compute.SetInt(ApronId, apron);
            _compute.SetInt(GroundSizeId, groundSize);
            _compute.SetFloat(CellId, cell);
            _compute.SetInts(TexelOriginId, Mathf.RoundToInt(tile.Position.x / cell),
                Mathf.RoundToInt(tile.Position.z / cell));
            _compute.SetFloat(FaceAngleId, FaceAngle);
            _compute.SetFloat(MinimumRiseId, MinimumRise);
            _compute.SetFloat(ReachId, Reach);
            _compute.SetFloat(SmallRadiusId, SmallRadius);
            _compute.SetFloat(LargeRadiusId, LargeRadius);
            _compute.SetFloat(ReliefRadiusId, ReliefRadius);

            RenderTexture groundHeights = CreateMap(groundSize, GraphicsFormat.R32_SFloat, "Looga Fields Ground Heights");
            RenderTexture ground = CreateMap(groundSize, GraphicsFormat.R32G32_SFloat, "Looga Fields Ground");
            RenderTexture rawFaces = CreateMap(fieldSize, GraphicsFormat.R16G16B16A16_SFloat, "Looga Fields Raw Faces");
            var fields = new TileFields
            {
                Terrain = tile.Terrain,
                Shape = CreateMap(fieldSize, GraphicsFormat.R16G16B16A16_SFloat, "Looga Fields Shape"),
                Faces = CreateMap(fieldSize, GraphicsFormat.R16G16B16A16_SFloat, "Looga Fields Faces"),
                Relief = CreateMap(fieldSize, GraphicsFormat.R16_SFloat, "Looga Fields Relief")
            };
            try
            {
                int groundGroups = Mathf.CeilToInt(groundSize / 8f);
                _compute.SetTexture(_gatherKernel, GroundHeightsId, groundHeights);
                _compute.Dispatch(_gatherKernel, groundGroups, groundGroups, 1);

                _compute.SetTexture(_steepnessKernel, GroundHeightsInId, groundHeights);
                _compute.SetTexture(_steepnessKernel, GroundId, ground);
                _compute.Dispatch(_steepnessKernel, groundGroups, groundGroups, 1);

                int fieldGroups = Mathf.CeilToInt(fieldSize / 8f);
                _compute.SetTexture(_fieldsKernel, GroundInId, ground);
                _compute.SetTexture(_fieldsKernel, ShapeId, fields.Shape);
                _compute.SetTexture(_fieldsKernel, FacesId, rawFaces);
                _compute.SetTexture(_fieldsKernel, ReliefId, fields.Relief);
                _compute.Dispatch(_fieldsKernel, fieldGroups, fieldGroups, 1);

                _compute.SetTexture(_blurKernel, FacesInId, rawFaces);
                _compute.SetTexture(_blurKernel, FacesId, fields.Faces);
                _compute.Dispatch(_blurKernel, fieldGroups, fieldGroups, 1);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(groundHeights);
                RenderTexture.ReleaseTemporary(ground);
                RenderTexture.ReleaseTemporary(rawFaces);
            }
            LastMeasureMilliseconds = timer.Elapsed.TotalMilliseconds;
            return fields;
        }

        /// <summary>
        /// Writes texels of the surface field map of a tile. It measures the relative heights directly, without the
        /// face search of <see cref="Measure"/>.
        /// </summary>
        /// <returns>False when the tile has no heights.</returns>
        internal bool WriteSurfaceFields(in StampTile tile, Func<UnityEngine.Terrain, RenderTexture> heights,
            RenderTexture target, RectInt texels)
        {
            RenderTexture own = heights(tile.Terrain);
            Texture2D water = GetFlow(tile, heights)?.Texture;
            if (!own || !water) return false;
            int step = Mathf.Max(1, Mathf.RoundToInt(TargetCell * (tile.Resolution - 1) / tile.Size.x));
            int fieldSize = (tile.Resolution - 1) / step + 1;
            float cell = tile.Size.x / fieldSize;
            int apron = Mathf.CeilToInt(LargeRadius / cell) + 2;
            int groundSize = fieldSize + 2 * apron;

            BindNeighbours(tile.Terrain, heights, own, _gatherKernel);
            _compute.SetInt(FieldSizeId, fieldSize);
            _compute.SetInt(ApronId, apron);
            _compute.SetInt(GroundSizeId, groundSize);
            _compute.SetFloat(CellId, cell);
            _compute.SetFloat(SmallRadiusId, SmallRadius);
            _compute.SetFloat(LargeRadiusId, LargeRadius);
            _compute.SetInt(SurfaceSizeId, target.width);
            _compute.SetInts(SurfaceOriginId, texels.xMin, texels.yMin);
            _compute.SetInts(SurfaceEndId, texels.xMax, texels.yMax);

            RenderTexture groundHeights = CreateMap(groundSize, GraphicsFormat.R32_SFloat, "Looga Fields Ground Heights");
            RenderTexture ground = CreateMap(groundSize, GraphicsFormat.R32G32_SFloat, "Looga Fields Ground");
            try
            {
                int groundGroups = Mathf.CeilToInt(groundSize / 8f);
                _compute.SetTexture(_gatherKernel, GroundHeightsId, groundHeights);
                _compute.Dispatch(_gatherKernel, groundGroups, groundGroups, 1);

                _compute.SetTexture(_steepnessKernel, GroundHeightsInId, groundHeights);
                _compute.SetTexture(_steepnessKernel, GroundId, ground);
                _compute.Dispatch(_steepnessKernel, groundGroups, groundGroups, 1);

                _compute.SetTexture(_surfaceKernel, GroundInId, ground);
                _compute.SetTexture(_surfaceKernel, WaterInId, water);
                _compute.SetTexture(_surfaceKernel, SurfaceId, target, 0);
                _compute.Dispatch(_surfaceKernel, Mathf.CeilToInt(texels.width / 8f),
                    Mathf.CeilToInt(texels.height / 8f), 1);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(groundHeights);
                RenderTexture.ReleaseTemporary(ground);
            }
            return true;
        }

        /// <summary>
        /// Measures the missing flow maps of several tiles at the same time. One tile after the other gives the same
        /// maps, but takes much longer.
        /// </summary>
        internal void PrepareFlow(IReadOnlyList<StampTile> tiles, Func<UnityEngine.Terrain, RenderTexture> heights)
        {
            FindMissingFlow(tiles);
            MeasureFlow(heights);
        }

        /// <summary>
        /// Continues the flow maps that <see cref="StartFlow(IReadOnlyList{StampTile}, Func{UnityEngine.Terrain, RenderTexture})"/>
        /// started. It does not wait. True when no flow map is in work.
        /// </summary>
        internal bool StepFlow()
        {
            if (_flowBuilds.Count == 0) return true;
            foreach (FlowBuild build in _flowBuilds)
            {
                if (!build.IsRead) return false;
            }
            try
            {
                bool isComplete = true;
                foreach (FlowBuild build in _flowBuilds)
                {
                    if (!build.IsStarted) StartFlow(build);
                    isComplete &= build.Job.IsCompleted;
                }
                if (!isComplete) return false;
                foreach (FlowBuild build in _flowBuilds)
                {
                    StoreFlow(build);
                }
            }
            catch
            {
                DisposeFlowBuilds();
                throw;
            }
            DisposeFlowBuilds();
            return true;
        }

        /// <summary>
        /// Starts the missing flow maps of the tiles without a wait, after <see cref="StepFlow"/> returned true. True when
        /// no flow map is missing.
        /// </summary>
        internal bool StartFlow(IReadOnlyList<StampTile> tiles, Func<UnityEngine.Terrain, RenderTexture> heights)
        {
            FindMissingFlow(tiles);
            for (int i = 0; i < Mathf.Min(_flowTiles.Count, MaximumFlowBuilds); i++)
            {
                RequestFlowHeights(_flowTiles[i], heights);
            }
            return _flowBuilds.Count == 0;
        }

        // Puts the tiles without a flow map into _flowTiles.
        private void FindMissingFlow(IReadOnlyList<StampTile> tiles)
        {
            CompleteFlowBuilds();
            if (_waterLevels.Refresh()) ClearFlow();
            _flowTiles.Clear();
            foreach (StampTile tile in tiles)
            {
                if (FindFlow(tile) == null) _flowTiles.Add(tile);
            }
        }

        // Waits for the flow maps in work. Their jobs read the water surfaces, which a refresh releases.
        private void CompleteFlowBuilds()
        {
            try
            {
                foreach (FlowBuild build in _flowBuilds)
                {
                    if (!build.IsStarted) StartFlow(build);
                }
                foreach (FlowBuild build in _flowBuilds)
                {
                    StoreFlow(build);
                }
            }
            finally
            {
                DisposeFlowBuilds();
            }
        }

        private void DisposeFlowBuilds()
        {
            foreach (FlowBuild build in _flowBuilds)
            {
                build.Dispose();
            }
            _flowBuilds.Clear();
        }

        // The flow maps of a tile from the cache, or new ones. Null when the tile has no heights.
        private WaterEntry GetFlow(in StampTile tile, Func<UnityEngine.Terrain, RenderTexture> heights)
        {
            CompleteFlowBuilds();
            if (_waterLevels.Refresh()) ClearFlow();
            WaterEntry entry = FindFlow(tile);
            if (entry != null) return entry;
            _flowTiles.Clear();
            _flowTiles.Add(tile);
            MeasureFlow(heights);
            return FindFlow(tile);
        }

        private WaterEntry FindFlow(in StampTile tile)
        {
            return _water.TryGetValue(tile.Terrain, out WaterEntry entry) && entry.Texture && entry.Smooth ? entry : null;
        }

        // Measures the flow maps of the tiles in _flowTiles: the heights of a tile and the flow reach around it go to
        // the CPU on a coarser grid, and TerrainFlow routes the water, one job for each tile.
        private void MeasureFlow(Func<UnityEngine.Terrain, RenderTexture> heights)
        {
            if (_flowTiles.Count == 0) return;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int start = 0; start < _flowTiles.Count; start += MaximumFlowBuilds)
            {
                try
                {
                    int end = Mathf.Min(_flowTiles.Count, start + MaximumFlowBuilds);
                    for (int i = start; i < end; i++)
                    {
                        RequestFlowHeights(_flowTiles[i], heights);
                    }
                }
                finally
                {
                    CompleteFlowBuilds();
                }
            }
            LastFlowMilliseconds = timer.Elapsed.TotalMilliseconds;
        }

        // Adds the flow build of a tile that has heights, and starts the readback of its ground heights.
        private void RequestFlowHeights(in StampTile tile, Func<UnityEngine.Terrain, RenderTexture> heights)
        {
            RenderTexture own = heights(tile.Terrain);
            if (!own) return;
            int step = Mathf.Max(1, Mathf.RoundToInt(FlowCell * (tile.Resolution - 1) / tile.Size.x));
            int flowSize = (tile.Resolution - 1) / step + 1;
            float cell = tile.Size.x / flowSize;
            int apron = Mathf.CeilToInt(FlowReach / cell) + 1;
            int groundSize = flowSize + 2 * apron;

            BindNeighbours(tile.Terrain, heights, own, _gatherKernel);
            _compute.SetInt(FieldSizeId, flowSize);
            _compute.SetInt(ApronId, apron);
            _compute.SetInt(GroundSizeId, groundSize);
            RenderTexture ground = CreateMap(groundSize, GraphicsFormat.R32_SFloat, "Looga Fields Flow Ground");
            int groups = Mathf.CeilToInt(groundSize / 8f);
            _compute.SetTexture(_gatherKernel, GroundHeightsId, ground);
            _compute.Dispatch(_gatherKernel, groups, groups, 1);
            var build = new FlowBuild
            {
                Tile = tile,
                FlowSize = flowSize,
                Apron = apron,
                GroundSize = groundSize,
                Cell = cell,
                Ground = ground,
                GroundHeights = CreateFlowArray<float>(groundSize * groundSize),
                Levels = CreateFlowArray<float>(groundSize * groundSize),
                Output = CreateFlowArray<ushort>(flowSize * flowSize * 2),
                Smooth = CreateFlowArray<ushort>(flowSize * flowSize)
            };
            build.Request = AsyncGPUReadback.RequestIntoNativeArray(ref build.GroundHeights, ground, 0, request =>
            {
                build.IsRead = true;
                build.HasFailed = request.hasError;
            });
            _flowBuilds.Add(build);
        }

        private void StartFlow(FlowBuild build)
        {
            // The callback of the readback runs in WaitForCompletion.
            if (!build.IsRead) build.Request.WaitForCompletion();
            build.IsStarted = true;
            if (build.HasFailed)
            {
                throw new InvalidOperationException("GPU readback of the flow heights failed for " +
                    build.Tile.Terrain.name + ".");
            }
            // Ground cell g lies at tile UV (g - apron + 0.5) / flow size, as in the Gather kernel.
            Vector2 origin = build.Tile.WorldRect.min + Vector2.one * ((0.5f - build.Apron) * build.Cell);
            JobHandle levels = _waterLevels.Fill(build.Levels, build.GroundSize, origin, build.Cell);
            build.Job = TerrainFlow.Schedule(build.GroundHeights, build.GroundSize, build.Apron, build.Cell, build.Output,
                build.Smooth, build.Levels, levels);
            JobHandle.ScheduleBatchedJobs();
        }

        private void StoreFlow(FlowBuild build)
        {
            build.Job.Complete();
            if (build.IsStale || !build.Tile.Terrain) return;
            string terrainName = build.Tile.Terrain.name;
            _water[build.Tile.Terrain] = new WaterEntry
            {
                Texture = CreateFlowTexture(build.FlowSize, TextureFormat.RGHalf, "Looga Fields Flow " + terrainName,
                    build.Output),
                Smooth = CreateFlowTexture(build.FlowSize, TextureFormat.RHalf,
                    "Looga Fields Smooth Flow " + terrainName, build.Smooth),
                Window = FlowWindow(build.Tile)
            };
        }

        private static Rect FlowWindow(in StampTile tile)
        {
            Rect rect = tile.WorldRect;
            return Rect.MinMaxRect(rect.xMin - FlowReach, rect.yMin - FlowReach, rect.xMax + FlowReach,
                rect.yMax + FlowReach);
        }

        private static NativeArray<T> CreateFlowArray<T>(int length) where T : struct
        {
            return new NativeArray<T>(length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        }

        private static Texture2D CreateFlowTexture(int size, TextureFormat format, string name, NativeArray<ushort> data)
        {
            var texture = new Texture2D(size, size, format, false, true)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            texture.SetPixelData(data, 0);
            texture.Apply(false, true);
            return texture;
        }

        private static void DestroyTexture(Texture2D texture)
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

        /// <summary>
        /// Sets the field filter uniforms of a raster pass. A filter whose map is missing is off: null fields turn the
        /// shape and flow filters off, a null placement map the placement filters. Every pass that shares the material
        /// must call it.
        /// </summary>
        internal static void SetFilters(Material material, TerrainFieldFilter first, TerrainFieldFilter second,
            TileFields fields, Texture placements = null)
        {
            SetFilter(0, Available(first, fields, placements) ? first : null);
            SetFilter(1, Available(second, fields, placements) ? second : null);
            material.SetVectorArray(FieldFilterSettingsId, FilterSettings);
            material.SetVectorArray(FieldFilterRangesId, FilterRanges);
            material.SetVectorArray(FieldFilterNoiseLevelsId, FilterNoiseLevels);
            material.SetTexture(FieldShapeId, fields != null && fields.Shape ? fields.Shape : Texture2D.blackTexture);
            material.SetTexture(FieldFacesId, fields != null && fields.Faces ? fields.Faces : Texture2D.blackTexture);
            material.SetTexture(FieldWaterId, fields != null && fields.Water ? fields.Water : Texture2D.blackTexture);
            material.SetTexture(FieldWaterSmoothId,
                fields != null && fields.WaterSmooth ? fields.WaterSmooth : Texture2D.blackTexture);
            material.SetTexture(FieldReliefId, fields != null && fields.Relief ? fields.Relief : Texture2D.blackTexture);
            material.SetTexture(FieldPlacementsId, placements ? placements : Texture2D.blackTexture);
        }

        private static bool Available(TerrainFieldFilter filter, TileFields fields, Texture placements)
        {
            if (filter is not { Enabled: true }) return false;
            return IsPlacementField(filter.Field) ? (bool)placements : fields != null;
        }

        /// <summary>True for the fields that come from placements, not from the heights.</summary>
        internal static bool IsPlacementField(TerrainField field)
        {
            return field is TerrainField.Canopy or TerrainField.ObjectFootDistance or TerrainField.Undergrowth;
        }

        /// <summary>True when one of the filters reads a field that the heights give.</summary>
        internal static bool Uses(TerrainFieldFilter first, TerrainFieldFilter second)
        {
            return IsHeightField(first) || IsHeightField(second);
        }

        /// <summary>True when one of the filters reads a placement field.</summary>
        internal static bool UsesPlacements(TerrainFieldFilter first, TerrainFieldFilter second)
        {
            return IsPlacement(first) || IsPlacement(second);
        }

        private static bool IsHeightField(TerrainFieldFilter filter)
        {
            return filter is { Enabled: true } && !IsPlacementField(filter.Field);
        }

        private static bool IsPlacement(TerrainFieldFilter filter)
        {
            return filter is { Enabled: true } && IsPlacementField(filter.Field);
        }

        /// <summary>True when an enabled filter reads a flow field.</summary>
        internal static bool UsesFlow(TerrainFieldFilter first, TerrainFieldFilter second)
        {
            return IsFlow(first) || IsFlow(second);
        }

        /// <summary>Distance in metres over which height changes move the fields of the filters, or 0.</summary>
        internal static float ReachOf(TerrainFieldFilter first, TerrainFieldFilter second)
        {
            if (UsesFlow(first, second)) return FlowReach;
            return Uses(first, second) ? Reach : 0f;
        }

        private static bool IsFlow(TerrainFieldFilter filter)
        {
            return filter is { Enabled: true } && filter.Field is TerrainField.FlowArea or TerrainField.Wetness or
                TerrainField.FlowAreaSmooth;
        }

        // Settings: x = 1 if enabled, y = field index, z = weight, w = noise levels. Ranges: xy range, zw smoothness.
        private static void SetFilter(int index, TerrainFieldFilter filter)
        {
            bool enabled = filter is { Enabled: true };
            int levels = enabled ? filter.Noise.CollectLevels(FilterNoiseLevels, index * StampNoise.MostLevels) : 0;
            FilterSettings[index] = enabled
                ? new Vector4(1f, (int)filter.Field, filter.Weight, levels)
                : Vector4.zero;
            FilterRanges[index] = enabled
                ? new Vector4(filter.Range.x, filter.Range.y, filter.Smoothness.x, filter.Smoothness.y)
                : Vector4.zero;
        }

        // Slots row by row from the bottom left: slot 4 is the tile, slot 5 its right neighbour, slot 7 its top one.
        private void BindNeighbours(UnityEngine.Terrain terrain, Func<UnityEngine.Terrain, RenderTexture> heights,
            RenderTexture own, int kernel)
        {
            UnityEngine.Terrain left = terrain.leftNeighbor;
            UnityEngine.Terrain right = terrain.rightNeighbor;
            UnityEngine.Terrain bottom = terrain.bottomNeighbor;
            UnityEngine.Terrain top = terrain.topNeighbor;
            UnityEngine.Terrain[] slots =
            {
                Diagonal(bottom, left, false), bottom, Diagonal(bottom, right, false),
                left, terrain, right,
                Diagonal(top, left, true), top, Diagonal(top, right, true)
            };
            for (int i = 0; i < slots.Length; i++)
            {
                RenderTexture slotHeights = slots[i] ? heights(slots[i]) : null;
                bool has = slotHeights;
                TerrainData data = has ? slots[i].terrainData : terrain.terrainData;
                Vector3 position = has ? slots[i].transform.position : terrain.transform.position;
                _compute.SetTexture(kernel, HeightsIds[i], has ? slotHeights : own);
                _slots[i] = new Vector4(position.y, data.heightmapScale.y * 2f, data.heightmapResolution, has ? 1f : 0f);
            }
            _compute.SetVectorArray(SlotsId, _slots);

            // The corner tile through the vertical neighbour, else through the side neighbour.
            UnityEngine.Terrain Diagonal(UnityEngine.Terrain vertical, UnityEngine.Terrain side, bool above)
            {
                if (vertical)
                {
                    UnityEngine.Terrain corner = side == left ? vertical.leftNeighbor : vertical.rightNeighbor;
                    if (corner) return corner;
                }
                if (!side) return null;
                return above ? side.topNeighbor : side.bottomNeighbor;
            }
        }

        private static RenderTexture CreateMap(int size, GraphicsFormat format, string name)
        {
            var descriptor = new RenderTextureDescriptor(size, size, format, 0) { enableRandomWrite = true };
            RenderTexture map = RenderTexture.GetTemporary(descriptor);
            map.name = name;
            map.filterMode = FilterMode.Bilinear;
            map.wrapMode = TextureWrapMode.Clamp;
            return map;
        }
    }
}
