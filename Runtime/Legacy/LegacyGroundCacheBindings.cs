using System;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Saved data of the former TerrainGroundCacheBindings component. LoogaTerrainUpgrade moves it to <see cref="LoogaTerrain"/>
    /// and removes the component. The script file keeps the GUID of the former script.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class LegacyGroundCacheBindings : MonoBehaviour
    {
        public LegacyVirtualTexture[] _sources = Array.Empty<LegacyVirtualTexture>();
    }
}
