using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>Scene view helpers of the stamp inspectors.</summary>
    internal static class StampSceneView
    {
        /// <summary>The point that the Scene view looks at, on the terrain below or above it.</summary>
        internal static Vector3 GroundAtCentre()
        {
            SceneView view = SceneView.lastActiveSceneView;
            Vector3 point = view ? view.pivot : Vector3.zero;
            foreach (UnityEngine.Terrain terrain in UnityEngine.Terrain.activeTerrains)
            {
                Vector3 local = point - terrain.transform.position;
                Vector3 size = terrain.terrainData ? terrain.terrainData.size : Vector3.zero;
                if (local.x < 0f || local.z < 0f || local.x > size.x || local.z > size.z) continue;
                point.y = terrain.SampleHeight(point) + terrain.transform.position.y;
                break;
            }
            return point;
        }
    }
}
