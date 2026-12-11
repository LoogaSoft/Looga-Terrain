using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain.Water
{
    /// <summary>
    /// A fine shore texture in a window around the camera, with the same channels as the shore texture of the body:
    /// R is the signed distance from the water edge in metres (positive in the water) and G the water depth (-1 outside
    /// the surface). The shore texture of a large body has texels of several metres, so the water edge, the shore waves
    /// and the shore foam that follow it show the texel polygons. This window reads the ground every half metre.
    /// The shader blends to the shore texture of the body at the border of the window.
    /// </summary>
    /// <remarks>
    /// As the water info texture of Unreal, the GPU builds the window from the terrain heightmaps, and a jump flood
    /// finds the distances. The window follows the camera one texel at a time, so its border moves smoothly. A window
    /// that moved in large steps changed the water edge and the shore foam at once (a visible pop).
    /// </remarks>
    internal sealed class WaterNearShoreField
    {
        private const string ComputeName = "LoogaWaterNearShore";
        // Texels along each side of the window and their size in metres.
        private const int Size = 256;
        private const float Texel = 0.5f;
        private const int MaximumTerrains = 4;
        // A heightmap value of 1 is this share of the terrain height (Unity stores heights up to 32766 / 65535).
        private const float HeightmapRange = 32766f / 65535f;

        private static readonly int WindowId = Shader.PropertyToID("_Window");
        private static readonly int SizeId = Shader.PropertyToID("_Size");
        private static readonly int CoarseId = Shader.PropertyToID("_Coarse");
        private static readonly int CoarseObstacleId = Shader.PropertyToID("_CoarseObstacle");
        private static readonly int CoarseRectId = Shader.PropertyToID("_CoarseRect");
        private static readonly int CoarseSizeId = Shader.PropertyToID("_CoarseSize");
        private static readonly int[] HeightIds =
        {
            Shader.PropertyToID("_Height0"), Shader.PropertyToID("_Height1"), Shader.PropertyToID("_Height2"),
            Shader.PropertyToID("_Height3")
        };
        private static readonly int TerrainRectId = Shader.PropertyToID("_TerrainRect");
        private static readonly int TerrainHeightId = Shader.PropertyToID("_TerrainHeight");
        private static readonly int TerrainCountId = Shader.PropertyToID("_TerrainCount");
        private static readonly int SeedsId = Shader.PropertyToID("_Seeds");
        private static readonly int SeedsInId = Shader.PropertyToID("_SeedsIn");
        private static readonly int StepId = Shader.PropertyToID("_Step");
        private static readonly int DepthId = Shader.PropertyToID("_Depth");
        private static readonly int DepthInId = Shader.PropertyToID("_DepthIn");
        private static readonly int ResultId = Shader.PropertyToID("_Result");
        // GPU time of a window build in the profiler.
        private static readonly CustomSampler BuildSampler = CustomSampler.Create("Looga Water.Near Shore", true);

        private static readonly List<UnityEngine.Terrain> ActiveTerrains = new();
        private static readonly List<UnityEngine.Terrain> WindowTerrains = new();
        private static readonly Vector4[] TerrainRects = new Vector4[MaximumTerrains];
        private static readonly Vector4[] TerrainHeights = new Vector4[MaximumTerrains];

        private static ComputeShader _compute;
        private static int _seedKernel;
        private static int _floodKernel;
        private static int _resolveKernel;

        // Two results, used in turn. A renderer that still has the rectangle of the last build then also still has the
        // texture of that build. The near grid of the ocean copies the property block of the surface before this build
        // in some frames.
        private readonly RenderTexture[] _results = new RenderTexture[2];
        private int _current;
        private RenderTexture _depth;
        private RenderTexture _seedsA;
        private RenderTexture _seedsB;
        private CommandBuffer _commands;
        // Obstacle texels of the shore texture of the body, and the shore texture that they belong to.
        private Texture2D _obstacles;
        private Texture _obstacleShore;
        private bool _obstaclesStale = true;
        private Vector2 _origin;
        private bool _stale = true;

        public Texture Texture => _results[_current];
        /// <summary>True when the texture holds a window.</summary>
        public bool IsBuilt { get; private set; }

        /// <summary>Maps world XZ to texture UV: uv = (world - xy) * zw. Zero when the window is not built.</summary>
        public Vector4 UVRect => IsBuilt
            ? new Vector4(_origin.x, _origin.y, 1f / (Size * Texel), 1f / (Size * Texel))
            : Vector4.zero;

        /// <summary>True when the window is old or the camera moved by a texel or more.</summary>
        public bool NeedsBuild(Vector3 camera)
        {
            return _stale || !IsBuilt || WindowOrigin(camera) != _origin;
        }

        /// <summary>The next camera builds the window again, for example after the shore changed.</summary>
        public void Invalidate()
        {
            _stale = true;
            _obstaclesStale = true;
        }

        /// <summary>Stops using the window. The textures stay for the next build.</summary>
        public void Clear()
        {
            IsBuilt = false;
            _stale = true;
        }

        /// <summary>
        /// Builds the window around a camera on the GPU from the terrain heightmaps and the shore texture of the body.
        /// The body has one water level (Area shape).
        /// </summary>
        /// <returns>False without the shore texture, the terrain or compute shader support.</returns>
        public bool Build(WaterShoreField shore, float level, Vector3 camera)
        {
            Texture2D coarse = shore.Texture;
            if (!shore.IsBuilt || !coarse || !Load()) return false;

            Vector2 origin = WindowOrigin(camera);
            if (!CollectTerrains(new Rect(origin, Vector2.one * (Size * Texel)))) return false;

            EnsureTextures();
            UpdateObstacles(shore);
            _commands ??= new CommandBuffer { name = "Looga Water Near Shore" };
            _commands.Clear();
            _commands.BeginSample(BuildSampler);
            int groups = Size / 8;
            _commands.SetComputeVectorParam(_compute, WindowId, new Vector4(origin.x, origin.y, Texel, level));
            _commands.SetComputeIntParam(_compute, SizeId, Size);
            _commands.SetComputeVectorParam(_compute, CoarseRectId,
                new Vector4(shore.Origin.x, shore.Origin.y, shore.TexelSize, 0f));
            _commands.SetComputeIntParams(_compute, CoarseSizeId, shore.Width, shore.Height);
            _commands.SetComputeVectorArrayParam(_compute, TerrainRectId, TerrainRects);
            _commands.SetComputeVectorArrayParam(_compute, TerrainHeightId, TerrainHeights);
            _commands.SetComputeIntParam(_compute, TerrainCountId, WindowTerrains.Count);
            for (int index = 0; index < MaximumTerrains; index++)
            {
                Texture heightmap = index < WindowTerrains.Count
                    ? WindowTerrains[index].terrainData.heightmapTexture
                    : Texture2D.blackTexture;
                _commands.SetComputeTextureParam(_compute, _seedKernel, HeightIds[index], heightmap);
            }
            _commands.SetComputeTextureParam(_compute, _seedKernel, CoarseId, coarse);
            _commands.SetComputeTextureParam(_compute, _seedKernel, CoarseObstacleId,
                _obstacles ? _obstacles : Texture2D.blackTexture);
            _commands.SetComputeTextureParam(_compute, _seedKernel, SeedsId, _seedsA);
            _commands.SetComputeTextureParam(_compute, _seedKernel, DepthId, _depth);
            _commands.DispatchCompute(_compute, _seedKernel, groups, groups, 1);

            // Steps of half the window down to one texel, then one more pass of one texel (JFA+1), which corrects most
            // of the errors of the jump flood.
            RenderTexture source = _seedsA;
            RenderTexture target = _seedsB;
            for (int step = Size / 2; step >= 1; step /= 2)
            {
                Flood(step, ref source, ref target);
            }
            Flood(1, ref source, ref target);

            _commands.SetComputeTextureParam(_compute, _resolveKernel, CoarseId, coarse);
            _commands.SetComputeTextureParam(_compute, _resolveKernel, SeedsInId, source);
            _commands.SetComputeTextureParam(_compute, _resolveKernel, DepthInId, _depth);
            int next = 1 - _current;
            _commands.SetComputeTextureParam(_compute, _resolveKernel, ResultId, _results[next]);
            _commands.DispatchCompute(_compute, _resolveKernel, groups, groups, 1);
            _commands.EndSample(BuildSampler);
            Graphics.ExecuteCommandBuffer(_commands);

            _current = next;
            _origin = origin;
            _stale = false;
            IsBuilt = true;
            return true;
        }

        /// <summary>Destroys the textures.</summary>
        public void Release()
        {
            IsBuilt = false;
            _stale = true;
            _obstaclesStale = true;
            _obstacleShore = null;
            ReleaseTextures();
            if (_obstacles)
            {
                DestroyObject(_obstacles);
                _obstacles = null;
            }
            _commands?.Release();
            _commands = null;
        }

        // The window origin snaps to the texel grid, so each texel stays on the same world point.
        private static Vector2 WindowOrigin(Vector3 camera)
        {
            float half = Size * Texel * 0.5f;
            return new Vector2(Mathf.Floor((camera.x - half) / Texel) * Texel,
                Mathf.Floor((camera.z - half) / Texel) * Texel);
        }

        private void Flood(int step, ref RenderTexture source, ref RenderTexture target)
        {
            int groups = Size / 8;
            _commands.SetComputeIntParam(_compute, StepId, step);
            _commands.SetComputeTextureParam(_compute, _floodKernel, SeedsInId, source);
            _commands.SetComputeTextureParam(_compute, _floodKernel, SeedsId, target);
            _commands.DispatchCompute(_compute, _floodKernel, groups, groups, 1);
            (source, target) = (target, source);
        }

        // The terrains that cover the window, smallest first, at most MaximumTerrains, with their heightmap mapping.
        private static bool CollectTerrains(Rect window)
        {
            WindowTerrains.Clear();
            UnityEngine.Terrain.GetActiveTerrains(ActiveTerrains);
            foreach (UnityEngine.Terrain terrain in ActiveTerrains)
            {
                if (!terrain || !terrain.terrainData || !terrain.terrainData.heightmapTexture) continue;
                Vector3 position = terrain.GetPosition();
                Vector3 size = terrain.terrainData.size;
                if (new Rect(position.x, position.z, size.x, size.z).Overlaps(window)) WindowTerrains.Add(terrain);
            }
            WindowTerrains.Sort((a, b) =>
            {
                Vector3 sizeA = a.terrainData.size;
                Vector3 sizeB = b.terrainData.size;
                return (sizeA.x * sizeA.z).CompareTo(sizeB.x * sizeB.z);
            });
            if (WindowTerrains.Count > MaximumTerrains)
            {
                WindowTerrains.RemoveRange(MaximumTerrains, WindowTerrains.Count - MaximumTerrains);
            }
            for (int index = 0; index < WindowTerrains.Count; index++)
            {
                TerrainData data = WindowTerrains[index].terrainData;
                Vector3 position = WindowTerrains[index].GetPosition();
                TerrainRects[index] = new Vector4(position.x, position.z, data.size.x, data.size.z);
                TerrainHeights[index] = new Vector4(data.size.y / HeightmapRange, position.y,
                    data.heightmapResolution, 0f);
            }
            return WindowTerrains.Count > 0;
        }

        // The obstacle texels of the shore texture as a texture, built again when the shore changed.
        private void UpdateObstacles(WaterShoreField shore)
        {
            if (!_obstaclesStale && _obstacleShore == shore.Texture) return;

            _obstaclesStale = false;
            _obstacleShore = shore.Texture;
            bool[] obstacles = shore.Obstacles;
            if (obstacles == null || obstacles.Length != shore.Width * shore.Height)
            {
                if (_obstacles) DestroyObject(_obstacles);
                _obstacles = null;
                return;
            }
            if (!_obstacles || _obstacles.width != shore.Width || _obstacles.height != shore.Height)
            {
                if (_obstacles) DestroyObject(_obstacles);
                _obstacles = new Texture2D(shore.Width, shore.Height, TextureFormat.R8, false, true)
                {
                    name = "Looga Water Near Shore Obstacles", hideFlags = HideFlags.DontSave,
                    wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point
                };
            }
            var bytes = new byte[obstacles.Length];
            for (int index = 0; index < obstacles.Length; index++)
            {
                bytes[index] = obstacles[index] ? (byte)255 : (byte)0;
            }
            _obstacles.SetPixelData(bytes, 0);
            _obstacles.Apply(false, false);
        }

        private void EnsureTextures()
        {
            if (_results[0] && _results[0].IsCreated() && _results[1] && _results[1].IsCreated()) return;

            ReleaseTextures();
            for (int index = 0; index < _results.Length; index++)
            {
                _results[index] = CreateTexture("Looga Water Near Shore " + index, GraphicsFormat.R16G16_SFloat,
                    FilterMode.Bilinear);
            }
            _depth = CreateTexture("Looga Water Near Shore Depth", GraphicsFormat.R16_SFloat, FilterMode.Point);
            _seedsA = CreateTexture("Looga Water Near Shore Seeds A", GraphicsFormat.R16G16B16A16_SInt,
                FilterMode.Point);
            _seedsB = CreateTexture("Looga Water Near Shore Seeds B", GraphicsFormat.R16G16B16A16_SInt,
                FilterMode.Point);
        }

        private void ReleaseTextures()
        {
            for (int index = 0; index < _results.Length; index++) Destroy(ref _results[index]);
            Destroy(ref _depth);
            Destroy(ref _seedsA);
            Destroy(ref _seedsB);
        }

        private static RenderTexture CreateTexture(string name, GraphicsFormat format, FilterMode filter)
        {
            var texture = new RenderTexture(new RenderTextureDescriptor(Size, Size, format, 0)
            {
                enableRandomWrite = true
            })
            {
                name = name,
                hideFlags = HideFlags.DontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = filter
            };
            texture.Create();
            return texture;
        }

        private static bool Load()
        {
            if (_compute) return true;
            if (!SystemInfo.supportsComputeShaders) return false;

            _compute = Resources.Load<ComputeShader>(ComputeName);
            if (!_compute) return false;
            _seedKernel = _compute.FindKernel("Seed");
            _floodKernel = _compute.FindKernel("Flood");
            _resolveKernel = _compute.FindKernel("Resolve");
            return true;
        }

        private static void Destroy(ref RenderTexture texture)
        {
            if (!texture) return;
            texture.Release();
            DestroyObject(texture);
            texture = null;
        }

        private static void DestroyObject(Object target)
        {
            if (Application.isPlaying)
            {
                Object.Destroy(target);
            }
            else
            {
                Object.DestroyImmediate(target);
            }
        }
    }
}
