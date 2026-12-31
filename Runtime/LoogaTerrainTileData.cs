using System;
using LoogaSoft.Terrain.Surface;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>The saved values that belong to one terrain only. All settings are on <see cref="LoogaTerrain"/>.</summary>
    [Serializable]
    internal sealed class LoogaTerrainTileData
    {
        [Tooltip("The texture layers of this terrain. Empty: the terrain data holds them.")]
        public LoogaControlMaps ControlMaps;
        // Control maps of a player build (LoogaPackedControlsPlayerBuild). Null in the editor.
        [HideInInspector] public Texture2D ShippedControls;
        [Tooltip("Exported surface material of this terrain, for example from MicroSplat. A Looga surface replaces it.")]
        public Material SurfaceMaterial;
        [Tooltip("Material that draws the stored ground pages of the exported surface.")]
        public Material PageProducer;
        // Native base map distance before the surface changed it. A negative value means that nothing is changed.
        [HideInInspector] public float NativeBasemapDistance = -1f;
        // Identity of the plant placements of this terrain.
        [HideInInspector] public string WorldSourceId = Guid.NewGuid().ToString("N");
    }
}
