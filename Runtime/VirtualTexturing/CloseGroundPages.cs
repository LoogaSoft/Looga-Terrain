using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Ground pages finer than the virtual resolution of the tiles, for the ground near the camera (the idea of the adaptive
    /// virtual textures of Unreal and Far Cry 4). Without them each pixel within about 60 m evaluates the whole ground
    /// material in each frame. Five levels go from half to 1/32 of the finest tile texel (Kubera World: 15 mm to 1 mm).
    /// A level is used only up to a distance, so it needs about the same number of pages as every other level.
    /// </summary>
    /// <remarks>
    /// One table of <see cref="Window"/> x <see cref="Window"/> entries for each level serves all tiles: a page uses the entry
    /// of its page coordinates modulo the window, and the entry holds a tag of the exact page. A pixel whose page is not
    /// there shades directly, as without these pages, so a late page is never visible as blur.
    /// </remarks>
    internal sealed class CloseGroundPages : IDisposable
    {
        /// <summary>The finer levels (LOOGA_VT_CLOSE_LEVELS).</summary>
        internal const int Levels = 5;
        /// <summary>The pages of a level along one side of its table (LOOGA_VT_CLOSE_WINDOW).</summary>
        internal const int Window = 128;
        /// <summary>The tile identifier of the close page requests in the feedback.</summary>
        internal const uint FeedbackTile = 1;
        /// <summary>The feedback values of the close pages. The tile tables must have at least as many entries.</summary>
        internal const int FeedbackValues = Levels * Window * Window;

        private const int WindowShift = 7;
        // The page size of the finest level divides that of the coarsest one by this.
        private const int LevelSpan = 1 << (Levels - 1);
        private const int SlotBits = 12;
        // Pages at the reference resolution (VirtualTextureSettings.ReferencePixels). The number grows with the square root of
        // the screen pixels.
        private const int ReferencePages = 1366;
        // A page that pixels read in one of the last readbacks keeps its slot: the feedback moves its sample position. With a
        // moving camera only the newest readbacks show the present view.
        private const int ProtectedReadbacks = 24;
        private const int MovingProtectedReadbacks = 4;
        // A request that waits longer than this is old: the camera has moved on.
        private const int RequestReadbacks = 3;
        private const int FillBatch = 16;
        private const int FillsPerFrame = 48;
        // A secondary camera (the Scene view beside a game camera) takes pages only up to this share of the store.
        private const float SecondaryLoad = 0.75f;

        private static readonly int TableId = Shader.PropertyToID("_LoogaVTCloseTable");
        private static readonly int AlbedoId = Shader.PropertyToID("_LoogaVTCloseAlbedo");
        private static readonly int NormalId = Shader.PropertyToID("_LoogaVTCloseNormal");
        private static readonly int CoverId = Shader.PropertyToID("_LoogaVTCloseCover");
        private static readonly int TileId = Shader.PropertyToID("_LoogaVTCloseTile");
        private static readonly int PageRectId = Shader.PropertyToID("_LoogaVTPageRect");
        private static readonly UnityEngine.Profiling.CustomSampler FillGpuSample =
            UnityEngine.Profiling.CustomSampler.Create("Looga Close Ground Fill", true);

        private struct Page
        {
            public VirtualSurfaceCache.Tile Tile;
            public int Level;
            public int X;
            public int Y;
        }

        private struct Request
        {
            public Page Page;
            public int Pixels;
            public int Readback;
        }

        private readonly int _basePages;
        private readonly VirtualTextureCompression _compression;
        private readonly GraphicsBuffer _table;
        private readonly uint[] _entries = new uint[FeedbackValues];
        private readonly uint[] _oneEntry = new uint[1];
        private readonly CommandBuffer _commands = new() { name = "Looga Close Ground Pages" };
        private readonly RenderTargetIdentifier[] _targets = new RenderTargetIdentifier[3];
        // The resident pages: the slot of each page key, and the page, key and last readback of each slot.
        private readonly Dictionary<ulong, int> _slots = new();
        private readonly Page[] _pages;
        private readonly ulong[] _keys;
        private readonly int[] _used;
        private readonly bool[] _occupied;
        private readonly Dictionary<ulong, Request> _requests = new();
        private readonly List<KeyValuePair<ulong, Request>> _sorted = new();
        private readonly int[] _batchSlots = new int[FillBatch];
        private int _batchCount;
        private int _readback = ProtectedReadbacks;
        private int _protected = ProtectedReadbacks;
        private bool _addsPages;

        /// <summary>The resident pages.</summary>
        internal int Count => _slots.Count;
        /// <summary>The most resident pages.</summary>
        internal int Capacity => _pages.Length;
        /// <summary>The pages that wait for their fill.</summary>
        internal int Waiting => _requests.Count;
        /// <summary>The pages filled so far.</summary>
        internal long Fills { get; private set; }
        /// <summary>The GPU memory of the pages in bytes.</summary>
        internal long Bytes => _compression.CacheBytes;

        /// <summary>The page capacity for a camera with the given pixels.</summary>
        internal static int CapacityForPixels(long pixels)
        {
            int capacity = Mathf.CeilToInt(ReferencePages * Mathf.Sqrt((float)Math.Max(pixels, 1) /
                VirtualTextureSettings.ReferencePixels) / 64f) * 64;
            return Mathf.Clamp(capacity, 256, VirtualTextureSettings.MaxResidentPages);
        }

        /// <summary>basePages: the pages of the finest tile level along one side of a tile.</summary>
        internal CloseGroundPages(ComputeShader encoder, int basePages, int capacity)
        {
            _basePages = basePages;
            _compression = new VirtualTextureCompression(encoder, capacity, GraphicsFormat.R8G8B8A8_UNorm, true, FillBatch);
            _table = new GraphicsBuffer(GraphicsBuffer.Target.Structured, FeedbackValues, 4) { name = "Looga Close Ground Table" };
            _table.SetData(_entries);
            _pages = new Page[capacity];
            _keys = new ulong[capacity];
            _used = new int[capacity];
            _occupied = new bool[capacity];
        }

        #region Coordinates
        /// <summary>
        /// The place of a tile in one page grid over all tiles, in pages of the finest level. A multiple of the finest pages in
        /// a page of the tile tables, so each coarser level divides it.
        /// </summary>
        internal Vector2Int TileOrigin(TerrainRenderer renderer)
        {
            Vector3 origin = renderer.Source.transform.position;
            Vector3 size = renderer.Source.terrainData.size;
            return new Vector2Int(Mathf.RoundToInt(origin.x / size.x * _basePages), Mathf.RoundToInt(origin.z / size.z * _basePages))
                * (1 << Levels);
        }

        /// <summary>The page of the finest level under a camera, in the grid of all tiles.</summary>
        internal Vector2Int CameraPage(Vector3 camera, TerrainRenderer reference)
        {
            Vector3 origin = reference.Source.transform.position;
            Vector3 size = reference.Source.terrainData.size;
            int pages = _basePages << Levels;
            return TileOrigin(reference) + new Vector2Int(Mathf.FloorToInt((camera.x - origin.x) / size.x * pages),
                Mathf.FloorToInt((camera.z - origin.z) / size.z * pages));
        }

        private static ulong Key(in Page page)
        {
            return ((ulong)page.Tile.Id << 32) | ((ulong)page.Level << 28) | ((ulong)page.Y << 14) | (uint)page.X;
        }

        private int TableIndex(in Page page)
        {
            Vector2Int origin = page.Tile.CloseOrigin;
            int shift = Levels - page.Level;
            int x = (page.X + (origin.x >> shift)) & (Window - 1);
            int y = (page.Y + (origin.y >> shift)) & (Window - 1);
            return ((page.Level - 1) << (2 * WindowShift)) | y << WindowShift | x;
        }

        // LoogaVTCloseTag: the tile and the page coordinates above the window.
        private static uint Tag(in Page page)
        {
            return (page.Tile.Id & 255u) << 12 | (uint)(page.Y >> WindowShift) << 6 | (uint)(page.X >> WindowShift);
        }

        /// <summary>The rectangle of the page in tile UV, with the page border.</summary>
        private Vector4 PageRect(in Page page)
        {
            double scale = 1.0 / ((double)(_basePages << page.Level) * VirtualTextureSettings.PageSize);
            const int border = VirtualTextureSettings.Border;
            const int size = VirtualTextureSettings.PageSize + 2 * border;
            return new Vector4((float)((page.X * VirtualTextureSettings.PageSize - border) * scale),
                (float)((page.Y * VirtualTextureSettings.PageSize - border) * scale), (float)(size * scale), (float)(size * scale));
        }
        #endregion

        #region Requests
        /// <summary>Starts the requests of one feedback readback.</summary>
        internal void BeginReadback(bool cameraMoves, bool secondary)
        {
            _readback++;
            _protected = cameraMoves ? MovingProtectedReadbacks : ProtectedReadbacks;
            _addsPages = !secondary || _slots.Count + _requests.Count < Capacity * SecondaryLoad;
        }

        /// <summary>Requests the page of one feedback value and its next coarser page, which the read blends with.</summary>
        internal void AddRequest(int value, int pixels, Vector2Int cameraPage, Dictionary<uint, VirtualSurfaceCache.Tile> tiles)
        {
            if (value < 0 || value >= FeedbackValues) return;

            int level = (value >> (2 * WindowShift)) + 1;
            int shift = Levels - level;
            // LoogaVTCloseFeedback: the page relative to the camera page.
            int x = (value & (Window - 1)) - Window / 2 - (-cameraPage.x >> shift);
            int y = ((value >> WindowShift) & (Window - 1)) - Window / 2 - (-cameraPage.y >> shift);
            int pages = _basePages << level;
            foreach (VirtualSurfaceCache.Tile tile in tiles.Values)
            {
                int localX = x - (tile.CloseOrigin.x >> shift);
                int localY = y - (tile.CloseOrigin.y >> shift);
                if (localX < 0 || localY < 0 || localX >= pages || localY >= pages) continue;

                Add(new Page { Tile = tile, Level = level, X = localX, Y = localY }, pixels);
                if (level > 1)
                {
                    Add(new Page { Tile = tile, Level = level - 1, X = localX >> 1, Y = localY >> 1 }, pixels);
                }
                return;
            }
        }

        private void Add(in Page page, int pixels)
        {
            ulong key = Key(page);
            if (_slots.TryGetValue(key, out int slot))
            {
                _used[slot] = _readback;
                return;
            }
            if (!_addsPages) return;

            _requests.TryGetValue(key, out Request request);
            request.Page = page;
            request.Pixels = request.Readback == _readback ? request.Pixels + pixels : pixels;
            request.Readback = _readback;
            _requests[key] = request;
        }
        #endregion

        #region Fills
        /// <summary>Fills the requested pages, the page with the most pixels first.</summary>
        internal void Fill()
        {
            if (_requests.Count == 0) return;

            _sorted.Clear();
            foreach (KeyValuePair<ulong, Request> request in _requests)
            {
                _sorted.Add(request);
            }
            _sorted.Sort((a, b) => b.Value.Pixels != a.Value.Pixels
                ? b.Value.Pixels.CompareTo(a.Value.Pixels) : a.Key.CompareTo(b.Key));
            int fills = 0;
            _commands.Clear();
            foreach (KeyValuePair<ulong, Request> request in _sorted)
            {
                if (_readback - request.Value.Readback > RequestReadbacks)
                {
                    _requests.Remove(request.Key);
                    continue;
                }
                if (fills == FillsPerFrame) continue;

                Page page = request.Value.Page;
                VirtualSurfaceCache.Tile tile = page.Tile;
                // As VirtualSurfaceCache.FillPages: a changed terrain first needs its producer binding.
                if (!tile.Renderer || tile.SourceVersion < 0 || tile.SourceVersion != tile.Renderer.SurfaceVersion) continue;

                int bakePass = tile.Producer.FindPass("LoogaVTBake");
#if UNITY_EDITOR
                if (!UnityEditor.ShaderUtil.IsPassCompiled(tile.Producer, bakePass))
                {
                    UnityEditor.ShaderUtil.CompilePass(tile.Producer, bakePass, false);
                    break;
                }
#endif
                int slot = Acquire(request.Key, page);
                // Every page is in use: the pixels of this page stay with direct shading.
                if (slot < 0) break;

                _requests.Remove(request.Key);
                Draw(tile, bakePass, page, slot);
                fills++;
                if (_batchCount == FillBatch) Submit();
            }
            Submit();
        }

        private int Acquire(ulong key, in Page page)
        {
            int candidate = -1;
            int oldest = _readback - _protected;
            for (int slot = 0; slot < _pages.Length; slot++)
            {
                if (!_occupied[slot])
                {
                    candidate = slot;
                    break;
                }
                if (_used[slot] < oldest)
                {
                    oldest = _used[slot];
                    candidate = slot;
                }
            }
            if (candidate < 0) return -1;

            if (_occupied[candidate]) Release(candidate);
            _occupied[candidate] = true;
            _pages[candidate] = page;
            _keys[candidate] = key;
            _used[candidate] = _readback;
            _slots.Add(key, candidate);
            return candidate;
        }

        private void Draw(VirtualSurfaceCache.Tile tile, int bakePass, in Page page, int slot)
        {
            if (_batchCount == 0)
            {
                _commands.BeginSample(FillGpuSample);
#if UNITY_EDITOR
                UnityEditor.ShaderUtil.SetAsyncCompilation(_commands, false);
#endif
            }
            tile.Properties.SetVector(PageRectId, PageRect(page));
            for (int target = 0; target < 3; target++)
            {
                _targets[target] = new RenderTargetIdentifier(_compression.Staging(target), 0, CubemapFace.Unknown, _batchCount);
            }
            _commands.SetRenderTarget(_targets, BuiltinRenderTextureType.None, 0, CubemapFace.Unknown, _batchCount);
            const int size = VirtualTextureSettings.PageSize + 2 * VirtualTextureSettings.Border;
            _commands.SetViewport(new Rect(0, 0, size, size));
            _commands.DrawProcedural(Matrix4x4.identity, tile.Producer, bakePass, MeshTopology.Triangles, 3, 1, tile.Properties);
            _batchSlots[_batchCount++] = slot;
        }

        // The pages of a batch are visible only after their fill and encode are in the queue.
        private void Submit()
        {
            if (_batchCount == 0) return;

#if UNITY_EDITOR
            UnityEditor.ShaderUtil.RestoreAsyncCompilation(_commands);
#endif
            _compression.Encode(_commands, _batchSlots, _batchCount);
            _commands.EndSample(FillGpuSample);
            Graphics.ExecuteCommandBuffer(_commands);
            _commands.Clear();
            for (int index = 0; index < _batchCount; index++)
            {
                int slot = _batchSlots[index];
                Publish(TableIndex(_pages[slot]), Tag(_pages[slot]) << SlotBits | (uint)(slot + 1));
            }
            Fills += _batchCount;
            _batchCount = 0;
        }

        private void Publish(int index, uint value)
        {
            _entries[index] = value;
            _oneEntry[0] = value;
            _table.SetData(_oneEntry, 0, index, 1);
        }

        private void Release(int slot)
        {
            int index = TableIndex(_pages[slot]);
            // Another page can already have the entry.
            if ((_entries[index] & ((1u << SlotBits) - 1u)) == (uint)(slot + 1)) Publish(index, 0u);
            _slots.Remove(_keys[slot]);
            _occupied[slot] = false;
            _pages[slot] = default;
        }
        #endregion

        #region Changes
        /// <summary>Releases the pages of a tile, or only those in a region of the tile (tile UV).</summary>
        internal void Invalidate(VirtualSurfaceCache.Tile tile, Rect? region = null)
        {
            for (int slot = 0; slot < _pages.Length; slot++)
            {
                if (!_occupied[slot] || _pages[slot].Tile != tile) continue;

                if (region.HasValue)
                {
                    Vector4 rect = PageRect(_pages[slot]);
                    if (rect.x > region.Value.xMax || rect.y > region.Value.yMax || rect.x + rect.z < region.Value.xMin ||
                        rect.y + rect.w < region.Value.yMin) continue;
                }
                Release(slot);
            }
            if (region.HasValue) return;

            _sorted.Clear();
            foreach (KeyValuePair<ulong, Request> request in _requests)
            {
                if (request.Value.Page.Tile == tile) _sorted.Add(request);
            }
            foreach (KeyValuePair<ulong, Request> request in _sorted)
            {
                _requests.Remove(request.Key);
            }
        }

        /// <summary>Binds the pages for the ground of a tile.</summary>
        internal void Bind(VirtualSurfaceCache.Tile tile, MaterialPropertyBlock properties)
        {
            properties.SetBuffer(TableId, _table);
            properties.SetTexture(AlbedoId, _compression.Texture(0));
            properties.SetTexture(NormalId, _compression.Texture(1));
            properties.SetTexture(CoverId, _compression.Texture(2));
            properties.SetVector(TileId, new Vector4(tile.CloseOrigin.x, tile.CloseOrigin.y, tile.Id & 255u, 1f));
        }

        /// <summary>Binds valid resources for a tile without close pages.</summary>
        internal static void BindFallback(MaterialPropertyBlock properties, GraphicsBuffer table, Texture texture)
        {
            properties.SetBuffer(TableId, table);
            properties.SetTexture(AlbedoId, texture);
            properties.SetTexture(NormalId, texture);
            properties.SetTexture(CoverId, texture);
            properties.SetVector(TileId, Vector4.zero);
        }

        public void Dispose()
        {
            _compression.Dispose();
            _table.Dispose();
            _commands.Dispose();
        }
        #endregion
    }
}
