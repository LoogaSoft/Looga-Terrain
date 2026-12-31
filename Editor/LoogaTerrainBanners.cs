using LoogaSoft.Inspector.Editor;
using UnityEditor;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>Registers the LoogaSoft inspector banner for the main Looga Terrain components.</summary>
    [InitializeOnLoad]
    internal static class LoogaTerrainBanners
    {
        static LoogaTerrainBanners()
        {
            LoogaBanner.Register(typeof(LoogaTerrain));
            LoogaBanner.Register(typeof(LoogaTerrainTile));
        }
    }
}
