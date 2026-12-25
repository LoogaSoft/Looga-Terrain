using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>
    /// Measures the slope statistics of the normal map of a Looga/Water material for its footprint filter.
    /// </summary>
    /// <remarks>
    /// The result goes to _DetailVariance: x = mean square slope of the texels, y = correlation length in tiles.
    /// The shader gives the slope variance that a pixel averages away to the GGX lobe, as
    /// x * (1 - exp(-footprint / y)). This curve fits the variance that the box mip levels lose.
    /// </remarks>
    public static class LoogaWaterNormalVariance
    {
        private const string VarianceProperty = "_DetailVariance";
        private const string NormalMapProperty = "_NormalMap";
        // The same limit as DetailSlope in LoogaWaterFlow.hlsl.
        private const float MinimumNormalZ = 0.2f;
        // Mip levels that lost less or more than these shares of the variance do not fit the length well.
        private const float MinimumLostShare = 0.05f;
        private const float MaximumLostShare = 0.95f;

        private static readonly Dictionary<(EntityId, Hash128), Vector4> Measured = new();

        /// <summary>
        /// Sets _DetailVariance of the material from its normal map. Materials without these properties stay as they are.
        /// </summary>
        public static void Apply(Material material)
        {
            if (material == null || !material.HasProperty(VarianceProperty) || !material.HasProperty(NormalMapProperty))
            {
                return;
            }

            Vector4 value = Measure(material.GetTexture(NormalMapProperty));
            if (material.GetVector(VarianceProperty) != value)
            {
                material.SetVector(VarianceProperty, value);
            }
        }

        /// <summary>
        /// Slope variance (x) and correlation length in tiles (y) of a tangent space normal map. Zero for no texture.
        /// </summary>
        public static Vector4 Measure(Texture texture)
        {
            if (texture == null) return Vector4.zero;

            var key = (texture.GetEntityId(), texture.imageContentsHash);
            if (Measured.TryGetValue(key, out Vector4 value)) return value;

            value = MeasureTexture(texture);
            Measured[key] = value;
            return value;
        }

        private static Vector4 MeasureTexture(Texture texture)
        {
            int width = texture.width;
            int height = texture.height;
            if (width < 2 || height < 2) return Vector4.zero;

            // A blit reads the texture on the GPU, so the texture does not need Read/Write.
            RenderTexture target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.Linear);
            Graphics.Blit(texture, target);
            var readback = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;
            readback.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);

            NativeArray<Color32> pixels = readback.GetPixelData<Color32>(0);
            // Level 1 is filled while level 0 is read, so the full size slopes are never stored.
            int levelWidth = width / 2;
            int levelHeight = height / 2;
            var slopeX = new float[levelWidth * levelHeight];
            var slopeY = new float[levelWidth * levelHeight];
            double fullVariance = 0;
            for (int y = 0; y < levelHeight * 2; y++)
            {
                for (int x = 0; x < levelWidth * 2; x++)
                {
                    Vector2 slope = Slope(pixels[y * width + x]);
                    fullVariance += slope.sqrMagnitude;
                    int index = (y / 2) * levelWidth + x / 2;
                    slopeX[index] += 0.25f * slope.x;
                    slopeY[index] += 0.25f * slope.y;
                }
            }
            Object.DestroyImmediate(readback);
            fullVariance /= levelWidth * levelHeight * 4;
            if (fullVariance < 1e-6) return Vector4.zero;

            // Each level averages 2^level texels per side. The share of the variance that it lost gives one estimate of
            // the correlation length: 2^level / -ln(1 - share). The estimates are averaged in log space.
            double logLengthSum = 0;
            int estimates = 0;
            for (int level = 1; levelWidth >= 1 && levelHeight >= 1; level++)
            {
                double retained = 0;
                for (int i = 0; i < levelWidth * levelHeight; i++)
                {
                    retained += slopeX[i] * slopeX[i] + slopeY[i] * slopeY[i];
                }
                retained /= levelWidth * levelHeight;
                double lostShare = 1 - retained / fullVariance;
                if (lostShare > MinimumLostShare && lostShare < MaximumLostShare)
                {
                    logLengthSum += System.Math.Log((1 << level) / -System.Math.Log(1 - lostShare));
                    estimates++;
                }
                Downsample(slopeX, slopeY, ref levelWidth, ref levelHeight);
            }
            if (estimates == 0) return Vector4.zero;

            double lengthTexels = System.Math.Exp(logLengthSum / estimates);
            float lengthTiles = (float)(lengthTexels / System.Math.Sqrt((double)width * height));
            return new Vector4((float)fullVariance, lengthTiles, 0, 0);
        }

        // The slope (dx / dz, dy / dz) of a texel. The a x r term reads both the BC5 (RG) and the DXT5nm (AG) layout,
        // the same as UnpackNormal.
        private static Vector2 Slope(Color32 pixel)
        {
            float x = pixel.a / 255f * (pixel.r / 255f) * 2 - 1;
            float y = pixel.g / 255f * 2 - 1;
            float z = Mathf.Sqrt(Mathf.Clamp01(1 - x * x - y * y));
            float scale = 1 / Mathf.Max(z, MinimumNormalZ);
            return new Vector2(x * scale, y * scale);
        }

        // Box filter to the next level, in place. A level of one texel ends the chain.
        private static void Downsample(float[] slopeX, float[] slopeY, ref int width, ref int height)
        {
            int nextWidth = width / 2;
            int nextHeight = height / 2;
            for (int y = 0; y < nextHeight; y++)
            {
                for (int x = 0; x < nextWidth; x++)
                {
                    int a = 2 * y * width + 2 * x;
                    int b = a + width;
                    slopeX[y * nextWidth + x] = 0.25f * (slopeX[a] + slopeX[a + 1] + slopeX[b] + slopeX[b + 1]);
                    slopeY[y * nextWidth + x] = 0.25f * (slopeY[a] + slopeY[a + 1] + slopeY[b] + slopeY[b + 1]);
                }
            }
            width = nextWidth;
            height = nextHeight;
        }
    }
}
