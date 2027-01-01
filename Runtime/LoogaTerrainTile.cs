using System;
using System.Collections.Generic;
using LoogaSoft.Instancing;
using LoogaSoft.Terrain.Instances;
using LoogaSoft.Terrain.Surface;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Connects one Unity terrain to the <see cref="LoogaTerrain"/> of the world, which holds all settings. The tile keeps
    /// only the saved data of its own terrain.
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(UnityEngine.Terrain))]
    [AddComponentMenu("Looga/Terrain/Looga Terrain Tile")]
    public sealed class LoogaTerrainTile : MonoBehaviour, IAdaptiveQualityTarget
    {
        private static readonly List<LoogaTerrainTile> Active = new();

        [SerializeField] private LoogaTerrainTileData _data = new();

        [NonSerialized] private TerrainRenderer _renderer;
        [NonSerialized] private TerrainVirtualTexture _virtualTexture;
        [NonSerialized] private LoogaTerrainSurfaceBinding _surface;
        [NonSerialized] private TerrainVegetationProvider _plants;
        [NonSerialized] private LoogaTerrain _world;

        /// <summary>The enabled tiles of all loaded scenes.</summary>
        public static IReadOnlyList<LoogaTerrainTile> ActiveTiles => Active;

        /// <summary>The component that supplies the settings, or null.</summary>
        public LoogaTerrain World => _world;

        /// <summary>Draws the terrain with detail that follows the camera.</summary>
        public TerrainRenderer Renderer
        {
            get
            {
                CreateParts();
                return _renderer;
            }
        }

        /// <summary>Stores shaded ground pages.</summary>
        public TerrainVirtualTexture VirtualTexture
        {
            get
            {
                CreateParts();
                return _virtualTexture;
            }
        }

        /// <summary>Applies the terrain surface and holds the texture layers.</summary>
        public LoogaTerrainSurfaceBinding Surface
        {
            get
            {
                CreateParts();
                return _surface;
            }
        }

        /// <summary>Draws the trees and details of the terrain.</summary>
        public TerrainVegetationProvider Plants
        {
            get
            {
                CreateParts();
                return _plants;
            }
        }

        internal LoogaTerrainTileData Data => _data;

        #region Lookup
        /// <summary>Gets the tile of a terrain object. Adds one when it has none.</summary>
        public static LoogaTerrainTile GetOrAdd(GameObject terrain)
        {
            return terrain.TryGetComponent(out LoogaTerrainTile tile) ? tile : terrain.AddComponent<LoogaTerrainTile>();
        }

        /// <summary>Gets the renderer of a terrain. It can be off.</summary>
        public static bool TryGet(Component terrain, out TerrainRenderer renderer)
        {
            renderer = terrain.TryGetComponent(out LoogaTerrainTile tile) ? tile.Renderer : null;
            return renderer != null;
        }

        /// <summary>Gets the ground page cache of a terrain. It can be off.</summary>
        public static bool TryGet(Component terrain, out TerrainVirtualTexture virtualTexture)
        {
            virtualTexture = terrain.TryGetComponent(out LoogaTerrainTile tile) ? tile.VirtualTexture : null;
            return virtualTexture != null;
        }

        /// <summary>Gets the surface binding of a terrain. It can be off.</summary>
        public static bool TryGet(Component terrain, out LoogaTerrainSurfaceBinding surface)
        {
            surface = terrain.TryGetComponent(out LoogaTerrainTile tile) ? tile.Surface : null;
            return surface != null;
        }

        /// <summary>Gets the plants of a terrain. They can be off.</summary>
        public static bool TryGet(Component terrain, out TerrainVegetationProvider plants)
        {
            plants = terrain.TryGetComponent(out LoogaTerrainTile tile) ? tile.Plants : null;
            return plants != null;
        }
        #endregion

        #region Built-in
        private void OnEnable()
        {
            CreateParts();
            Active.Add(this);
            Connect();
            AttachParts();
        }

        private void OnDisable()
        {
            DetachParts();
            Active.Remove(this);
        }

        private void OnValidate()
        {
            if (!isActiveAndEnabled || _surface == null) return;

            _surface.QueueApply();
            if (_world)
            {
                _world.QueueApply();
            }
        }

        private void LateUpdate()
        {
            if (_world)
            {
                _plants.SetObservers(TerrainCameras.GetObservers());
            }
            _plants.Update();
        }

        private void OnTransformParentChanged()
        {
            if (isActiveAndEnabled)
            {
                Connect();
            }
        }

        // The Terrain sends this message after TerrainData setters.
        private void OnTerrainChanged(TerrainChangedFlags flags)
        {
            _plants?.OnTerrainChanged();
        }
        #endregion

        /// <summary>Applies derived quality to the renderer and the plants. The settings do not change.</summary>
        public void ApplyAdaptiveQuality(AdaptiveQualityState state)
        {
            Renderer.ApplyAdaptiveQuality(state);
            Plants.ApplyAdaptiveQuality(state);
        }

        // Replaces the saved data and starts the parts again with it.
        internal void SetData(LoogaTerrainTileData data)
        {
            bool active = _renderer != null && isActiveAndEnabled;
            if (active)
            {
                DetachParts();
            }
            _data = data;
            _renderer = null;
            if (!active) return;

            CreateParts();
            Connect();
            AttachParts();
        }

        // Takes the settings of the world that owns this terrain. Without a world, scripts control the parts.
        internal void Connect()
        {
            LoogaTerrain previous = _world;
            _world = LoogaTerrain.Find(transform);
            if (_world)
            {
                _world.Apply(this);
            }
            else if (previous is not null)
            {
                _plants.Enabled = false;
                _virtualTexture.Enabled = false;
                _renderer.Enabled = false;
                _surface.Enabled = false;
            }
        }

        private void AttachParts()
        {
            // The renderer takes the material of the surface when it starts, and the page cache needs the renderer.
            _surface.Attach();
            _renderer.Attach();
            _virtualTexture.Attach();
            _plants.Attach();
        }

        private void DetachParts()
        {
            _plants.Detach();
            _virtualTexture.Detach();
            _renderer.Detach();
            _surface.Detach();
        }

        private void CreateParts()
        {
            if (_renderer != null) return;

            _renderer = new TerrainRenderer(this);
            _virtualTexture = new TerrainVirtualTexture(_renderer);
            _surface = new LoogaTerrainSurfaceBinding(this, _renderer, _virtualTexture);
            _plants = new TerrainVegetationProvider(this, _data.WorldSourceId);
        }
    }
}
