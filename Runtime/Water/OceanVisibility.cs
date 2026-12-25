using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain.Water
{
    /// <summary>
    /// Keeps which cameras see the ocean surface. <see cref="LoogaWaterReflectionFeature"/> counts the ocean pixels of each
    /// camera on the GPU and the result comes back some frames later. <see cref="LoogaOceanWaves"/> simulates only while a
    /// camera sees the ocean, or while a camera has no new result.
    /// </summary>
    internal static class OceanVisibility
    {
        // A camera that saw the ocean keeps the simulation for this time, so a short cover does not stop it.
        private const float KeepSeconds = 0.5f;
        // The ocean counts from this share of the tested pixels (about 400 pixels of the screen at 4K). The simulation is as
        // expensive for a few far pixels as for a full screen, and standing waves are not visible in so few pixels.
        private const float MinimumShare = 1f / 20000f;
        // An older result does not count.
        private const float MaximumAge = 1f;

        /// <summary>The result of one camera. It owns its callback, so a readback makes no garbage.</summary>
        internal sealed class CameraResult
        {
            internal readonly Action<AsyncGPUReadbackRequest> Callback;
            private float _reported = float.NegativeInfinity;
            private float _seen = float.NegativeInfinity;

            internal CameraResult()
            {
                Callback = Read;
            }

            /// <summary>The ocean grid pixels of the last result.</summary>
            internal uint Pixels { get; private set; }

            /// <summary>The grid pixels that one result tests.</summary>
            internal int TestedPixels { get; set; }

            internal bool NeedsOcean
            {
                get
                {
                    float now = Time.realtimeSinceStartup;
                    return now - _reported > MaximumAge || now - _seen < KeepSeconds;
                }
            }

            private void Read(AsyncGPUReadbackRequest request)
            {
                if (request.hasError) return;

                NativeArray<uint> data = request.GetData<uint>();
                Pixels = data[0];
                _reported = Time.realtimeSinceStartup;
                if (Pixels > 0 && Pixels >= TestedPixels * MinimumShare) _seen = _reported;
            }
        }

        private static readonly Dictionary<Camera, CameraResult> s_Results = new();
        private static readonly List<Camera> s_Removed = new();

        /// <summary>World height under which an opaque surface counts as behind the ocean surface. NaN = no ocean.</summary>
        internal static float Level { get; set; } = float.NaN;

        internal static CameraResult Get(Camera camera)
        {
            if (s_Results.TryGetValue(camera, out CameraResult result)) return result;

            RemoveDestroyed();
            result = new CameraResult();
            s_Results.Add(camera, result);
            return result;
        }

        /// <summary>True when one of the cameras sees the ocean, can be under its level, or has no new result.</summary>
        internal static bool IsNeeded(List<Camera> cameras)
        {
            foreach (Camera camera in cameras)
            {
                if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView) continue;

                // Under the level a view ray goes up through the surface: the depth test does not find it.
                if (camera.transform.position.y < Level || Get(camera).NeedsOcean) return true;
            }
            return false;
        }

        private static void RemoveDestroyed()
        {
            s_Removed.Clear();
            foreach (Camera camera in s_Results.Keys)
            {
                if (!camera) s_Removed.Add(camera);
            }
            foreach (Camera camera in s_Removed) s_Results.Remove(camera);
        }
    }
}
