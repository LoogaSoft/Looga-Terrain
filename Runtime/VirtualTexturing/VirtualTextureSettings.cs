using System;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>The number of ground pages that the virtual texture keeps in GPU memory.</summary>
    public enum VirtualTextureCacheSize
    {
        /// <summary>From the number of screen pixels.</summary>
        Automatic = 0,
        [InspectorName("256 Pages")] Pages256 = 256,
        [InspectorName("512 Pages")] Pages512 = 512,
        [InspectorName("1024 Pages")] Pages1024 = 1024,
        [InspectorName("2048 Pages")] Pages2048 = 2048
    }

    /// <summary>
    /// The cache size and the shaders of the runtime virtual texture, for player builds. The setup makes this asset. Worlds
    /// with the same asset share one cache. All other values are fixed. Scripts can change some of them for tests. Those
    /// changes are not saved.
    /// </summary>
    public sealed class VirtualTextureSettings : ScriptableObject
    {
        /// <summary>The largest page count. A texture array has at most 2048 slices.</summary>
        public const int MaxResidentPages = 2048;
        /// <summary>The page count of a cache that the device cannot compress. Each page uses 5 times more memory.</summary>
        public const int UncompressedPages = 512;
        /// <summary>A camera with these pixels gets the full page count.</summary>
        public const long ReferencePixels = 2560L * 1440;
        /// <summary>The texels within a page, without its border.</summary>
        public const int PageSize = 128;
        /// <summary>The border width for filtered page sampling.</summary>
        public const int Border = 4;

        /// <summary>The feedback has one pixel for each square of this many screen pixels.</summary>
        internal const int FeedbackDownsample = 4;
        /// <summary>The largest number of frames between two feedback requests of a camera that does not move.</summary>
        internal const int StationaryFeedbackInterval = 120;
        /// <summary>A camera rotation of this many degrees requests new feedback.</summary>
        internal const float FeedbackRotationDegrees = 0.5f;
        /// <summary>
        /// The largest anisotropy of the mip selection. It keeps the ground sharp at low view angles.
        /// </summary>
        internal const int MaxAnisotropy = 4;
        /// <summary>
        /// A pixel without its page reads a page that is at most this many mips coarser. With 0 it shades directly, so a
        /// missing page does not show as blur.
        /// </summary>
        internal const int MaxFallbackMips = 0;
        /// <summary>
        /// A directly shaded pixel requests one page with texels of at most this size in meters. Other readers of the cache,
        /// such as plants, then find a page below close terrain.
        /// </summary>
        internal const float DirectShadingPageTexel = 0.15f;

        [Tooltip("How many pieces of finished ground stay in GPU memory. Automatic follows the screen size. A smaller cache " +
                 "uses less memory, but the ground gets less sharp when the view needs more pages. 2048 pages use about 110 MB, " +
                 "or about 5 times more on a device that cannot compress them.")]
        [SerializeField] private VirtualTextureCacheSize _cacheSize;
        [SerializeField] private Shader _feedbackShader;
        [SerializeField] private ComputeShader _compressionShader;
        [SerializeField] private ComputeShader _feedbackCompactionShader;

        [NonSerialized] private int _virtualResolution = 32768;
        // 0 = from the cache size.
        [NonSerialized] private int _fixedPages;
        [NonSerialized] private int _pageUpdatesPerFrame = 16;
        [NonSerialized] private int _feedbackInterval = 4;
        [NonSerialized] private bool _compressCache = true;
        [NonSerialized] private bool _parallelFeedback = true;

        internal int Revision { get; private set; }

        /// <summary>The cache size. A change makes the cache again.</summary>
        public VirtualTextureCacheSize CacheSize
        {
            get => _cacheSize;
            set
            {
                if (_cacheSize == value) return;
                _cacheSize = value;
                Revision++;
            }
        }
        /// <summary>The shader that finds the visible pages.</summary>
        public Shader FeedbackShader => _feedbackShader;
        /// <summary>The GPU encoder of the pages.</summary>
        public ComputeShader CompressionShader => _compressionShader;
        /// <summary>Optional. Without it, the CPU reads all feedback pixels.</summary>
        public ComputeShader FeedbackCompactionShader => _feedbackCompactionShader;
        /// <summary>True when the setup connected all shaders.</summary>
        public bool HasShaders => _feedbackShader && _compressionShader && _feedbackCompactionShader;

        /// <summary>The virtual texels of each terrain tile.</summary>
        public int VirtualResolution => Mathf.Clamp(Mathf.ClosestPowerOfTwo(_virtualResolution), 512, 32768);
        /// <summary>The largest number of page fills in one frame.</summary>
        public int PageUpdatesPerFrame => Mathf.Clamp(_pageUpdatesPerFrame, 1, 128);
        /// <summary>The smallest number of frames between two feedback requests.</summary>
        public int FeedbackInterval => Mathf.Clamp(_feedbackInterval, 1, 16);
        /// <summary>True when the pages are stored in BC3 blocks. It needs the encoder and support of the device.</summary>
        public bool CompressesPages => _compressCache && _compressionShader && VirtualTextureCompression.IsSupported;
        /// <summary>Uses worker jobs to decode and count the feedback.</summary>
        public bool ParallelFeedback => _parallelFeedback;

        private void OnValidate()
        {
            Revision++;
        }

        /// <summary>Gets the page count for a camera with the given pixels. Steps of 64 pages limit cache rebuilds.</summary>
        public int PagesForPixels(long pixels)
        {
            int pageCount = _fixedPages > 0 ? _fixedPages : (int)_cacheSize;
            if (pageCount > 0) return Mathf.Clamp(pageCount, 16, MaxResidentPages);

            int reference = CompressesPages ? MaxResidentPages : UncompressedPages;
            if (pixels <= 0) return reference;
            // The requested pages grow with about the square root of the pixels (KuberaWorld, 720p to 1440p: 2 to
            // 2.9 times the pages for 4 times the pixels), because a smaller view reads coarser mips of the same area.
            double pages = reference * Math.Sqrt((double)pixels / ReferencePixels);
            return Mathf.Clamp((int)Math.Ceiling(pages / 64.0) * 64, 64, MaxResidentPages);
        }

        /// <summary>Assigns the shaders. The setup calls this.</summary>
        public void SetShaders(Shader feedback, ComputeShader compression, ComputeShader feedbackCompaction)
        {
            _feedbackShader = feedback;
            _compressionShader = compression;
            _feedbackCompactionShader = feedbackCompaction;
            Revision++;
        }

        /// <summary>Changes the cache for tests. Call it before the terrains use the cache. The values are not saved.</summary>
        /// <param name="residentPages">The page count. 0 = from the cache size.</param>
        public void Configure(int virtualResolution, int residentPages, int pageUpdatesPerFrame = 16, int feedbackInterval = 4,
            bool compressCache = true, bool parallelFeedback = true)
        {
            _virtualResolution = virtualResolution;
            _fixedPages = residentPages;
            _pageUpdatesPerFrame = pageUpdatesPerFrame;
            _feedbackInterval = feedbackInterval;
            _compressCache = compressCache;
            _parallelFeedback = parallelFeedback;
            Revision++;
        }
    }
}
