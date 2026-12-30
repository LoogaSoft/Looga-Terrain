using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// A generated mask or height map of a stamp in normal memory. It has a texture on the graphics card only while the
    /// stamps need it: <see cref="Texture"/> makes it, and the stamp tools release it after a time without work.
    /// </summary>
    /// <remarks>
    /// A readable Texture2D always needs graphics memory too, also when nothing uploads it. The mask is a Unity object with
    /// its own memory, so it stays over a script reload like a texture. Its owner destroys it. Main thread, except
    /// <see cref="Pixels"/>, which a worker can use while its owner keeps the mask.
    /// </remarks>
    public sealed unsafe class StampMask : ScriptableObject
    {
        private static readonly List<StampMask> s_WithTexture = new();

        // Unity keeps private fields over a script reload. The address stays valid, because nothing frees the memory.
        private long _address;
        private int _width;
        private int _height;
        private GraphicsFormat _format;
        private FilterMode _filter;
        private bool _mips;
        private Texture2D _texture;

        [NonSerialized] private NativeArray<byte> _pixels;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
        [NonSerialized] private AtomicSafetyHandle _safety;
#endif

        /// <summary>The number of textures that were made in this script domain.</summary>
        internal static int LoadCount { get; private set; }

        /// <summary>The number of masks that have a texture now.</summary>
        internal static int TextureCount => s_WithTexture.Count;

        public int Width => _width;
        public int Height => _height;
        public GraphicsFormat Format => _format;

        /// <summary>True while the mask has a texture on the graphics card.</summary>
        internal bool HasTexture => _texture;

        /// <summary>
        /// The texels, row 0 at the south edge. Call <see cref="MarkChanged"/> after a write. The array is not valid after
        /// a script reload or after the end of the mask.
        /// </summary>
        public NativeArray<byte> Pixels
        {
            get
            {
                if (_pixels.IsCreated) return _pixels;
                if (_address == 0) throw new ObjectDisposedException(name);

                _pixels = NativeArrayUnsafeUtility.ConvertExistingDataToNativeArray<byte>((void*)_address, Bytes,
                    Allocator.None);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                _safety = AtomicSafetyHandle.Create();
                NativeArrayUnsafeUtility.SetAtomicSafetyHandle(ref _pixels, _safety);
#endif
                return _pixels;
            }
        }

        /// <summary>
        /// The texture with the current texels. It has no CPU copy. Do not keep it: the stamp tools release it.
        /// </summary>
        public Texture2D Texture
        {
            get
            {
                if (_texture) return _texture;

                _texture = CreateTexture(true);
                s_WithTexture.Add(this);
                LoadCount++;
                return _texture;
            }
        }

        private int Bytes => checked(_width * _height * (int)GraphicsFormatUtility.GetBlockSize(_format));

        /// <summary>Makes a mask with all texels 0.</summary>
        /// <param name="mips">True = the texture gets box-filtered mips.</param>
        public static StampMask Create(string name, int width, int height, GraphicsFormat format,
            FilterMode filter = FilterMode.Bilinear, bool mips = false)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));

            var mask = CreateInstance<StampMask>();
            mask.name = name;
            mask.hideFlags = HideFlags.HideAndDontSave;
            mask._width = width;
            mask._height = height;
            mask._format = format;
            mask._filter = filter;
            mask._mips = mips;
            void* memory = UnsafeUtility.Malloc(mask.Bytes, 16, Allocator.Persistent);
            if (memory == null) throw new OutOfMemoryException($"No memory for the mask {name}.");

            UnsafeUtility.MemClear(memory, mask.Bytes);
            mask._address = (long)memory;
            return mask;
        }

        /// <summary>
        /// Makes a mask with the content of a render texture without mips. The editor does not wait for the graphics card.
        /// </summary>
        /// <param name="done">Gets the mask, or null when the read failed. The receiver owns the mask.</param>
        public static void Read(RenderTexture source, Action<StampMask> done)
        {
            string sourceName = source.name;
            int width = source.width;
            int height = source.height;
            GraphicsFormat format = source.graphicsFormat;
            FilterMode filter = source.filterMode;
            AsyncGPUReadback.Request(source, 0, request =>
            {
                if (request.hasError)
                {
                    done(null);
                    return;
                }
                StampMask mask = Create(sourceName, width, height, format, filter);
                mask.Pixels.CopyFrom(request.GetData<byte>());
                done(mask);
            });
        }

        /// <summary>Tells the mask that its texels changed. The next use makes a new texture.</summary>
        public void MarkChanged()
        {
            ReleaseTexture();
        }

        /// <summary>Makes a texture with a CPU copy, for example to sample it in scripts. The caller destroys it.</summary>
        public Texture2D CreateReadableCopy()
        {
            return CreateTexture(false);
        }

        /// <summary>Releases the textures of all masks. The next use of a mask makes its texture again.</summary>
        internal static void ReleaseTextures()
        {
            for (int index = s_WithTexture.Count - 1; index >= 0; index--)
            {
                if (s_WithTexture[index]) s_WithTexture[index].DestroyTexture();
            }
            s_WithTexture.Clear();
        }

        private void OnEnable()
        {
            // After a script reload.
            if (_texture) s_WithTexture.Add(this);
        }

        private void OnDisable()
        {
            ReleaseView();
        }

        private void OnDestroy()
        {
            ReleaseTexture();
            ReleaseView();
            if (_address != 0) UnsafeUtility.Free((void*)_address, Allocator.Persistent);
            _address = 0;
        }

        private Texture2D CreateTexture(bool onlyOnCard)
        {
            TextureCreationFlags flags = TextureCreationFlags.DontUploadUponCreate |
                (_mips ? TextureCreationFlags.MipChain : TextureCreationFlags.None);
            var texture = new Texture2D(_width, _height, _format, flags)
            {
                name = name, filterMode = _filter, wrapMode = TextureWrapMode.Clamp, anisoLevel = 1,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.GetPixelData<byte>(0).CopyFrom(Pixels);
            texture.Apply(_mips, onlyOnCard);
            return texture;
        }

        private void ReleaseTexture()
        {
            if (!_texture) return;

            s_WithTexture.Remove(this);
            DestroyTexture();
        }

        private void DestroyTexture()
        {
            if (_texture) DestroyImmediate(_texture);
            _texture = null;
        }

        // The view belongs to one script domain. The memory stays.
        private void ReleaseView()
        {
            if (!_pixels.IsCreated) return;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            AtomicSafetyHandle.Release(_safety);
#endif
            _pixels = default;
        }
    }
}
