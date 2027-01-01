using System;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace LoogaSoft.Terrain
{
    /// <summary>Finds the cameras that plants load around: all enabled game cameras that draw the terrains.</summary>
    internal static class TerrainCameras
    {
        private static Camera[] _cameras = new Camera[8];
        private static Transform[] _observers = Array.Empty<Transform>();
        private static int _frame = -1;

        /// <summary>
        /// Gets the cameras of this frame. While no camera draws the terrains, the result has the last cameras, which can be
        /// destroyed. The array changes only with the cameras.
        /// </summary>
        internal static Transform[] GetObservers()
        {
            if (_frame != Time.frameCount)
            {
                _frame = Time.frameCount;
                FindObservers();
            }
            return _observers;
        }

        /// <summary>Finds the cameras again in the same frame.</summary>
        internal static Transform[] FindObservers()
        {
            if (_cameras.Length < Camera.allCamerasCount)
            {
                _cameras = new Camera[Camera.allCamerasCount];
            }
            int found = Camera.GetAllCameras(_cameras);
            int layers = GetTerrainLayers();
            int count = 0;
            for (int index = 0; index < found; index++)
            {
                if (DrawsTerrain(_cameras[index], layers))
                {
                    _cameras[count++] = _cameras[index];
                }
            }
            if (count > 0 && !HasObservers(count))
            {
                _observers = new Transform[count];
                for (int index = 0; index < count; index++)
                {
                    _observers[index] = _cameras[index].transform;
                }
            }
            Array.Clear(_cameras, 0, found);
            return _observers;
        }

        private static bool DrawsTerrain(Camera camera, int layers)
        {
            return camera.cameraType == CameraType.Game && (camera.cullingMask & layers) != 0 &&
                (!camera.TryGetComponent(out UniversalAdditionalCameraData data) || data.renderType == CameraRenderType.Base);
        }

        private static int GetTerrainLayers()
        {
            int layers = 0;
            foreach (LoogaTerrainTile tile in LoogaTerrainTile.ActiveTiles)
            {
                layers |= 1 << tile.gameObject.layer;
            }
            return layers;
        }

        private static bool HasObservers(int count)
        {
            bool same = _observers.Length == count;
            for (int index = 0; same && index < count; index++)
            {
                same = _observers[index] == _cameras[index].transform;
            }
            return same;
        }
    }
}
