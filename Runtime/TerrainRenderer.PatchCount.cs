using UnityEngine;

namespace LoogaSoft.Terrain
{
    // The number of patches along each tile edge. Terrains that touch share their border patches, and the shadows draw all
    // terrains together, so all terrains use the number that the finest heightmap needs.
    public sealed partial class TerrainRenderer
    {
        // 64 patches of 16 quads draw each point of a heightmap with 1025 points. More patches need four times the memory
        // for each step, so a finer heightmap also gets 64.
        private const int MaximumSharedPatchCount = 64;
        private static int _sharedPatchCount;
        private static bool _sharedPatchCountRaised;

        // The number does not fall while terrains draw, because each change builds the resources of all terrains again.
        private void RaiseSharedPatchCount(TerrainData data)
        {
            int needed = Mathf.NextPowerOfTwo((data.heightmapResolution - 1) / PatchResolution);
            needed = Mathf.Clamp(needed, 8, MaximumSharedPatchCount);
            if (_patchCount > 0 || needed <= _sharedPatchCount) return;

            _sharedPatchCount = needed;
            _sharedPatchCountRaised = true;
        }

        // Runs before a camera uses the terrains. Earlier terrains can have a lower number than a terrain that started later.
        private static void ApplySharedPatchCount()
        {
            if (!_sharedPatchCountRaised) return;

            _sharedPatchCountRaised = false;
            foreach (TerrainRenderer renderer in Active)
            {
                if (renderer._patchCount == 0 && renderer.IsReady && renderer._activePatchCount != _sharedPatchCount)
                {
                    renderer.Rebuild();
                }
            }
        }
    }
}
