using System;
using UnityEngine;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// The terrain heights without the ground that rises around rocks. Generated rock reads them, so a rock does not stand
    /// on the ground that it raises.
    /// </summary>
    internal static class TerrainBaseHeights
    {
        /// <summary>
        /// Gives the heights of a terrain without the raised ground, in the size and the format of its heightmap, or null
        /// when the heightmap has no raised ground. The texture stays valid until the heights change.
        /// </summary>
        internal static Func<UnityEngine.Terrain, RenderTexture> Source;

        /// <summary>
        /// False while the heights are incomplete, for example while stamps wait for their textures after a scene load.
        /// </summary>
        internal static Func<bool> Settled;

        internal static bool AreSettled => Settled == null || Settled();

        /// <summary>Raised in edit mode after the heights of a world XZ region are written.</summary>
        internal static event Action<Rect> Changed;

        internal static void RaiseChanged(Rect worldRegion)
        {
            Changed?.Invoke(worldRegion);
        }
    }
}
