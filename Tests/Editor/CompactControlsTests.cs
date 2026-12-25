using LoogaSoft.Terrain.Surface;
using NUnit.Framework;
using UnityEngine;

namespace LoogaSoft.Terrain.Tests
{
    /// <summary>The compact control map keeps the layers and the weights of the packed control maps.</summary>
    internal sealed class CompactControlsTests
    {
        [Test]
        public void KeepsThreeLayersExactly()
        {
            var random = new System.Random(1);
            for (int count = 0; count < 20000; count++)
            {
                (Color32 indices, Color32 weights) = Texel(random, 3);
                Color32 texel = LoogaPackedControls.EncodeCompact(indices, weights);
                LoogaPackedControls.DecodeCompact(texel, out Color32 layers, out Vector4 decoded);
                LoogaPackedControls.Sort(ref indices, ref weights);
                for (int slot = 0; slot < 3; slot++)
                {
                    Assert.AreEqual(indices[slot], layers[slot]);
                    Assert.AreEqual(weights[slot] / 255f, decoded[slot], 0.0045f);
                }
                Assert.AreEqual(0f, decoded.w);
            }
        }

        [Test]
        public void KeepsFourLayersNearly()
        {
            var random = new System.Random(2);
            for (int count = 0; count < 20000; count++)
            {
                (Color32 indices, Color32 weights) = Texel(random, 4);
                Color32 texel = LoogaPackedControls.EncodeCompact(indices, weights);
                LoogaPackedControls.DecodeCompact(texel, out Color32 layers, out Vector4 decoded);
                LoogaPackedControls.Sort(ref indices, ref weights);
                for (int slot = 0; slot < 4; slot++)
                {
                    if (decoded[slot] > 0f) Assert.AreEqual(indices[slot], layers[slot]);
                    Assert.AreEqual(weights[slot] / 255f, decoded[slot], 0.05f);
                }
                Assert.AreEqual(1f, decoded.x + decoded.y + decoded.z + decoded.w, 0.001f);
            }
        }

        // Different layers in the first slots, with weights that have a sum of 255.
        private static (Color32, Color32) Texel(System.Random random, int layers)
        {
            var indices = new Color32();
            var weights = new Color32();
            int left = 255;
            int first = random.Next(32);
            for (int slot = 0; slot < layers; slot++)
            {
                int weight = slot == layers - 1 ? left : random.Next(left + 1);
                indices[slot] = (byte)((first + slot * 5) % 32);
                weights[slot] = (byte)weight;
                left -= weight;
            }
            return (indices, weights);
        }
    }
}
