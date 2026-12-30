using System;
using System.IO;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// One stored map of a stamp world: the base heights, the texture layers or the layer weights of a terrain. The map is
    /// in a render texture, in a file, or in both. Between edits the file is sufficient, so the map needs no GPU memory.
    /// <see cref="Load"/> gives the texture back with the same bytes.
    /// </summary>
    internal sealed class StampMap : IDisposable
    {
        /// <summary>What the next script domain needs to take a map: the texture, the file, or both.</summary>
        [Serializable]
        internal struct Kept
        {
            public ulong Texture;
            public string File;
            public bool OwnsFile;
        }

        /// <summary>The largest part of a file that is read or written in one call.</summary>
        internal const int PartBytes = 1 << 20;

        private static byte[] s_Part;
        private static Texture2D s_Upload;

        private readonly RenderTextureDescriptor _descriptor;
        private readonly string _name;
        // A pooled map uses the temporary render textures of the layer maps, the other maps have their own texture.
        private readonly bool _pooled;
        // The map deletes its own file. A file of a saved result stays, because the record of the save names it.
        private bool _ownsFile;

        /// <summary>Takes a texture with the content of the map. The map releases it.</summary>
        internal StampMap(RenderTexture texture, bool pooled)
        {
            Texture = texture;
            _descriptor = texture.descriptor;
            _name = texture.name;
            _pooled = pooled;
        }

        /// <summary>Takes a file with the content of the map.</summary>
        /// <param name="ownsFile">True when the map deletes the file.</param>
        internal StampMap(string file, bool ownsFile, RenderTextureDescriptor descriptor, string name, bool pooled)
        {
            FilePath = file;
            _ownsFile = ownsFile;
            _descriptor = descriptor;
            _name = name;
            _pooled = pooled;
        }

        /// <summary>The number of maps that were read from a file in this script domain.</summary>
        internal static int LoadCount { get; private set; }

        /// <summary>The texture, or null while the map is only in its file.</summary>
        internal RenderTexture Texture { get; private set; }

        /// <summary>The file with the current content, or null when there is none.</summary>
        internal string FilePath { get; private set; }

        /// <summary>Changes with the content. A file that was started for another version is out of date.</summary>
        internal int Version { get; private set; }

        internal int Width => _descriptor.width;
        internal int Height => _descriptor.height;
        internal GraphicsFormat Format => _descriptor.graphicsFormat;

        /// <summary>The size of the content in bytes, in the texture and in the file.</summary>
        internal int Bytes => BytesOf(_descriptor);

        /// <summary>True when the texture or the file has the content.</summary>
        internal bool HasContent => Texture || FilePath != null;

        internal static int BytesOf(RenderTextureDescriptor descriptor)
        {
            return descriptor.width * descriptor.height * (int)GraphicsFormatUtility.GetBlockSize(descriptor.graphicsFormat);
        }

        /// <summary>True when the file exists and has the size of a map of this descriptor.</summary>
        internal static bool IsFileComplete(string path, RenderTextureDescriptor descriptor)
        {
            if (string.IsNullOrEmpty(path)) return false;
            var file = new FileInfo(path);
            return file.Exists && file.Length == BytesOf(descriptor);
        }

        /// <summary>
        /// The texture with the content. Reads the file when the map has no texture. Null when the file is not readable:
        /// then the map has no content, and the world evaluates it again.
        /// </summary>
        internal RenderTexture Load()
        {
            if (Texture) return Texture;
            if (FilePath == null) return null;
            try
            {
                if (IsFileComplete(FilePath, _descriptor))
                {
                    ReadUpload();
                    Texture = CreateTexture();
                    Graphics.CopyTexture(s_Upload, Texture);
                    LoadCount++;
                    return Texture;
                }
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // Same as a missing file.
            }
            ForgetFile();
            return null;
        }

        /// <summary>Tells the map that something writes its texture, so its file is out of date.</summary>
        internal void MarkChanged()
        {
            Version++;
            ForgetFile();
        }

        /// <summary>Takes a file with the current content.</summary>
        /// <param name="ownsFile">True when the map deletes the file.</param>
        internal void SetFile(string path, bool ownsFile)
        {
            if (path != FilePath)
            {
                ForgetFile();
            }
            FilePath = path;
            _ownsFile = ownsFile;
        }

        /// <summary>
        /// Gives an own file of the map to a saved result: the file moves to the path and the map continues to use it.
        /// </summary>
        internal void MoveFile(string path)
        {
            File.Move(FilePath, path);
            FilePath = path;
            _ownsFile = false;
        }

        /// <summary>Releases the texture when the file has the content. Returns the GPU memory released, in bytes.</summary>
        internal long ReleaseTexture()
        {
            if (!Texture || FilePath == null) return 0;
            DestroyTexture();
            return Bytes;
        }

        /// <summary>Gives the texture away. The map has no content after it.</summary>
        internal RenderTexture Detach()
        {
            RenderTexture texture = Texture;
            Texture = null;
            ForgetFile();
            Version++;
            return texture;
        }

        /// <summary>Gives the texture and the file to the next script domain. The map has no content after it.</summary>
        internal Kept Keep()
        {
            var kept = new Kept
            {
                Texture = Texture ? Geology.GeneratedReloadHandover.Id(Texture) : 0, File = FilePath, OwnsFile = _ownsFile
            };
            if (Texture)
            {
                Texture.hideFlags = HideFlags.HideAndDontSave;
            }
            Texture = null;
            FilePath = null;
            Version++;
            return kept;
        }

        /// <summary>Takes a map of the last script domain, or null when it has no content of this descriptor.</summary>
        internal static StampMap Take(in Kept kept, RenderTextureDescriptor descriptor, string name, bool pooled)
        {
            RenderTexture texture = FindTexture(kept);
            bool hasTexture = texture && texture.IsCreated() && texture.width == descriptor.width &&
                texture.height == descriptor.height && texture.graphicsFormat == descriptor.graphicsFormat;
            bool hasFile = IsFileComplete(kept.File, descriptor);
            if (!hasTexture && !hasFile)
            {
                Release(kept, pooled);
                return null;
            }
            StampMap map = hasTexture ? new StampMap(texture, pooled) :
                new StampMap(kept.File, kept.OwnsFile, descriptor, name, pooled);
            if (hasTexture && hasFile)
            {
                map.SetFile(kept.File, kept.OwnsFile);
            }
            return map;
        }

        /// <summary>Releases what the last script domain kept of a map that nothing takes.</summary>
        internal static void Release(in Kept kept, bool pooled)
        {
            RenderTexture texture = FindTexture(kept);
            if (texture)
            {
                DestroyTexture(texture, pooled);
            }
            if (kept.OwnsFile && !string.IsNullOrEmpty(kept.File))
            {
                DeleteFile(kept.File);
            }
        }

        /// <summary>Releases the texture that the loads share. The next load makes a new one.</summary>
        internal static void ReleaseUpload()
        {
            if (s_Upload) UnityEngine.Object.DestroyImmediate(s_Upload);
            s_Upload = null;
        }

        /// <summary>Writes the content of a map in parts into a new file.</summary>
        /// <param name="part">The reused buffer. It is made when it is null.</param>
        internal static unsafe void WriteFile(string path, NativeArray<byte> content, ref byte[] part)
        {
            WriteFile(path, content.GetUnsafeReadOnlyPtr(), content.Length, ref part);
        }

        /// <summary>Same, for a thread that cannot use the array.</summary>
        /// <param name="part">The reused buffer. It is made when it is null.</param>
        internal static unsafe void WriteFile(string path, void* content, int bytes, ref byte[] part)
        {
            part ??= new byte[PartBytes];
            // A buffer of 1 byte turns the buffer of the stream off: the parts are large.
            using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1);
            for (int start = 0; start < bytes; start += PartBytes)
            {
                int count = Math.Min(PartBytes, bytes - start);
                System.Runtime.InteropServices.Marshal.Copy((IntPtr)((byte*)content + start), part, 0, count);
                file.Write(part, 0, count);
            }
        }

        public void Dispose()
        {
            if (Texture) DestroyTexture();
            Texture = null;
            ForgetFile();
            Version++;
        }

        private void ReadUpload()
        {
            if (!s_Upload || s_Upload.width != Width || s_Upload.height != Height || s_Upload.graphicsFormat != Format)
            {
                ReleaseUpload();
                s_Upload = new Texture2D(Width, Height, Format, TextureCreationFlags.None)
                {
                    name = "Looga Stamps Map Upload", hideFlags = HideFlags.HideAndDontSave
                };
            }
            NativeArray<byte> content = s_Upload.GetRawTextureData<byte>();
            s_Part ??= new byte[PartBytes];
            using (var file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1))
            {
                int start = 0;
                while (start < Bytes)
                {
                    int count = file.Read(s_Part, 0, Math.Min(PartBytes, Bytes - start));
                    if (count <= 0) throw new EndOfStreamException(FilePath);
                    NativeArray<byte>.Copy(s_Part, 0, content, start, count);
                    start += count;
                }
            }
            s_Upload.Apply(false, false);
        }

        private RenderTexture CreateTexture()
        {
            if (!_pooled) return HeightStampEvaluator.CreateOutput(_descriptor, _name);
            RenderTexture previous = RenderTexture.active;
            RenderTexture texture = TextureStampEvaluator.CreateMap(_descriptor, _name);
            RenderTexture.active = previous;
            return texture;
        }

        private void DestroyTexture()
        {
            DestroyTexture(Texture, _pooled);
            Texture = null;
        }

        private static void DestroyTexture(RenderTexture texture, bool pooled)
        {
            if (pooled)
            {
                RenderTexture.ReleaseTemporary(texture);
                return;
            }
            texture.Release();
            UnityEngine.Object.DestroyImmediate(texture);
        }

        private static RenderTexture FindTexture(in Kept kept)
        {
            return kept.Texture == 0 ? null : Geology.GeneratedReloadHandover.Find<RenderTexture>(kept.Texture);
        }

        private void ForgetFile()
        {
            if (FilePath != null && _ownsFile)
            {
                DeleteFile(FilePath);
            }
            FilePath = null;
            _ownsFile = false;
        }

        private static void DeleteFile(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // Unity empties the Temp folder at the next start.
            }
        }
    }
}
