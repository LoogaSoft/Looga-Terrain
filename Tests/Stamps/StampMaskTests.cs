using System.Collections;
using LoogaSoft.Instancing;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // Masks in normal memory: the same result as a texture, no texture between two uses, and the same content after a
    // script reload.
    public sealed class StampMaskTests
    {
        private const int Width = 96;
        private const int Height = 64;
        private const string KeptKey = "StampMaskTests.Kept";

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("The stamps require compute shaders.");
        }

        // All mip levels: the rock ground masks and the road masks are read with mips.
        [TestCase(GraphicsFormat.R8_UNorm, false)]
        [TestCase(GraphicsFormat.R8_UNorm, true)]
        [TestCase(GraphicsFormat.R16_UNorm, false)]
        [TestCase(GraphicsFormat.R32_SFloat, false)]
        public void TextureHasTheTexelsOfAReadableTexture(GraphicsFormat format, bool mips)
        {
            StampMask mask = CreateMask(format, mips);
            var expected = new Texture2D(Width, Height, format, mips ? TextureCreationFlags.MipChain :
                TextureCreationFlags.None);
            try
            {
                expected.GetPixelData<byte>(0).CopyFrom(mask.Pixels);
                expected.Apply(mips, false);
                Texture2D texture = mask.Texture;
                Assert.That(texture.mipmapCount, Is.EqualTo(expected.mipmapCount));
                Assert.That(texture.isReadable, Is.False, "No CPU copy");
                for (int level = 0; level < expected.mipmapCount; level++)
                {
                    Assert.That(Read(texture, level), Is.EqualTo(Read(expected, level)), "Level " + level);
                }
            }
            finally
            {
                Object.DestroyImmediate(expected);
                Object.DestroyImmediate(mask);
            }
        }

        [Test]
        public void ReleasedTextureComesBackWithTheCurrentTexels()
        {
            StampMask mask = CreateMask(GraphicsFormat.R8_UNorm, false);
            try
            {
                Assert.That(mask.HasTexture, Is.False, "New mask");
                Texture2D first = mask.Texture;
                byte[] before = Read(first, 0);
                Assert.That(mask.Texture, Is.SameAs(first), "One texture for all uses");
                StampMask.ReleaseTextures();
                Assert.That(mask.HasTexture || first, Is.False, "Released");
                Assert.That(Read(mask.Texture, 0), Is.EqualTo(before));

                NativeArray<byte> pixels = mask.Pixels;
                pixels[5] = (byte)(pixels[5] + 1);
                mask.MarkChanged();
                before[5]++;
                Assert.That(Read(mask.Texture, 0), Is.EqualTo(before), "After a change");
            }
            finally
            {
                Object.DestroyImmediate(mask);
            }
            Assert.That(StampMask.TextureCount, Is.Zero, "The mask releases its texture");
        }

        [Test]
        public void SourceSuppliesTheMask()
        {
            var stampObject = new GameObject("Stamp");
            StampMask mask = CreateMask(GraphicsFormat.R8_UNorm, false);
            try
            {
                var stamp = stampObject.AddComponent<LoogaTextureStamp>();
                stamp.Falloff.SetShape(FalloffShape.Texture, new Vector2(0f, 1f), stamp.Falloff.Easing);
                var source = stampObject.AddComponent<LoogaStampTextureSource>();
                Assert.That(LoogaStampTextureSource.Waits(stamp), Is.True, "Empty source");
                source.SetFalloffMask(mask);
                int revision = stamp.Revision;
                Assert.That(LoogaStampTextureSource.Waits(stamp), Is.False);
                Assert.That(LoogaStampTextureSource.LacksTexture(stamp), Is.False);
                Assert.That(source.FalloffSource, Is.SameAs(mask));
                Assert.That(mask.HasTexture, Is.False, "Only an evaluation makes the texture");
                Assert.That(LoogaStampTextureSource.FalloffTextureOf(stamp, stamp.Falloff), Is.SameAs(mask.Texture));

                source.SetFalloffMask(mask, new Rect(1f, 2f, 3f, 4f));
                Assert.That(source.TakeChangedRegion(out Rect region), Is.True);
                Assert.That(region, Is.EqualTo(new Rect(1f, 2f, 3f, 4f)));
                source.ReplaceSameContent(null, mask);
                Assert.That(source.TakeChangedRegion(out _), Is.False, "The same content is no change");
                Assert.That(stamp.Revision, Is.EqualTo(revision));

                Object.DestroyImmediate(mask);
                Assert.That(source.LostTexture, Is.True, "Destroyed mask");
            }
            finally
            {
                Object.DestroyImmediate(stampObject);
                if (mask) Object.DestroyImmediate(mask);
            }
        }

        // Heights and falloff of a cliff: render textures first, masks after the read, the same terrain.
        [Test]
        public void MasksOfRenderTexturesGiveTheSameHeights()
        {
            Scene scene = EditorSceneManager.NewPreviewScene();
            var data = new TerrainData { heightmapResolution = 129, size = new Vector3(100f, 200f, 100f) };
            StampMask heightTexels = CreateMask(GraphicsFormat.R16_UNorm, false);
            StampMask falloffTexels = CreateMask(GraphicsFormat.R16_UNorm, false);
            RenderTexture height = CreateTarget(heightTexels), falloff = CreateTarget(falloffTexels);
            StampMask heightMask = null, falloffMask = null;
            try
            {
                GameObject tile = UnityEngine.Terrain.CreateTerrainGameObject(data);
                SceneManager.MoveGameObjectToScene(tile, scene);
                var root = new GameObject("Stamp World");
                SceneManager.MoveGameObjectToScene(root, scene);
                var world = root.AddComponent<LoogaStampWorld>();
                world.SetTerrains(new[] { tile.GetComponent<UnityEngine.Terrain>() });
                var stampObject = new GameObject("Cliff");
                stampObject.transform.SetParent(root.transform);
                stampObject.transform.position = new Vector3(50f, 10f, 50f);
                stampObject.transform.localScale = new Vector3(80f, 40f, 80f);
                var stamp = stampObject.AddComponent<LoogaHeightStamp>();
                stamp.SetHeight(HeightCombineMode.Max, null, 0f, 1f, Vector2.zero);
                stamp.Falloff.SetShape(FalloffShape.Texture, new Vector2(0f, 1f), stamp.Falloff.Easing);
                var source = stampObject.AddComponent<LoogaStampTextureSource>();
                source.SetTextures(height, falloff);
                world.RebuildHeights();
                float[,] expected = data.GetHeights(0, 0, 129, 129);
                Assert.That(expected[64, 64], Is.GreaterThan(0f), "The stamp raises the tile");

                StampMask.Read(height, result => heightMask = result);
                StampMask.Read(falloff, result => falloffMask = result);
                AsyncGPUReadback.WaitAllRequests();
                Assert.That(heightMask.Pixels.ToArray(), Is.EqualTo(heightTexels.Pixels.ToArray()));
                source.ReplaceSameContent(heightMask, falloffMask);
                height.Release();
                falloff.Release();
                world.RebuildHeights();
                Assert.That(data.GetHeights(0, 0, 129, 129), Is.EqualTo(expected));
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                Object.DestroyImmediate(data);
                foreach (Object item in new Object[] { heightTexels, falloffTexels, heightMask, falloffMask, height, falloff })
                {
                    if (item) Object.DestroyImmediate(item);
                }
            }
        }

        [UnityTest]
        public IEnumerator MaskStaysOverAScriptReload()
        {
            StampMask mask = CreateMask(GraphicsFormat.R8_UNorm, true);
            Assert.That((bool)mask.Texture, Is.True);
            SessionState.SetString(KeptKey, EntityIdValues.ToValue(mask).ToString());
            EditorUtility.RequestScriptReload();
            yield return new WaitForDomainReload();

            var kept = EntityIdValues.ToObject(ulong.Parse(SessionState.GetString(KeptKey, "0"))) as StampMask;
            SessionState.EraseString(KeptKey);
            Assert.That((bool)kept, Is.True, "The mask stays");
            StampMask same = CreateMask(GraphicsFormat.R8_UNorm, true);
            Assert.That(kept.Pixels.ToArray(), Is.EqualTo(same.Pixels.ToArray()));
            Assert.That(kept.HasTexture, Is.True, "The texture stays until the next release");
            StampMask.ReleaseTextures();
            Assert.That(kept.HasTexture, Is.False, "The new scripts release it");
            Assert.That(Read(kept.Texture, 1), Is.EqualTo(Read(same.Texture, 1)));
            Object.DestroyImmediate(kept);
            Object.DestroyImmediate(same);
        }

        private static StampMask CreateMask(GraphicsFormat format, bool mips)
        {
            StampMask mask = StampMask.Create("Test mask", Width, Height, format, FilterMode.Bilinear, mips);
            NativeArray<byte> pixels = mask.Pixels;
            uint value = 7;
            for (int index = 0; index < pixels.Length; index++)
            {
                value = value * 1664525u + 1013904223u;
                pixels[index] = (byte)(value >> 24);
            }
            return mask;
        }

        private static RenderTexture CreateTarget(StampMask texels)
        {
            var target = new RenderTexture(new RenderTextureDescriptor(texels.Width, texels.Height, texels.Format, 0)
            {
                enableRandomWrite = true, useMipMap = false
            }) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            target.Create();
            Graphics.CopyTexture(texels.Texture, target);
            return target;
        }

        private static byte[] Read(Texture texture, int level)
        {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, level);
            request.WaitForCompletion();
            Assert.That(request.hasError, Is.False, "Readback");
            return request.GetData<byte>().ToArray();
        }
    }
}
