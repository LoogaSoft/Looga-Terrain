using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Supplies textures to the stamp on the same object at evaluation time, in place of its serialized textures: the
    /// height texture of a <see cref="LoogaHeightStamp"/>, the falloff texture (Texture falloff shape) of a height,
    /// texture, clear, object or detail stamp, and the two weight noise textures (Texture noise type) of an object or
    /// detail stamp. A generator can keep its results on the GPU or in memory, for example
    /// textures that it rebuilds when its inputs change. A <see cref="StampMask"/> in place of a texture needs graphics
    /// memory only during an evaluation. The textures are not saved: the generator sets them again
    /// after a scene load. A null texture keeps the serialized one. A stamp that has neither a serialized nor a supplied
    /// texture is left out of the evaluation until its source has one.
    /// </summary>
    [AddComponentMenu("Looga/Stamps/Stamp Texture Source")]
    [DisallowMultipleComponent]
    public sealed class LoogaStampTextureSource : MonoBehaviour
    {
        // Each one is a Texture or a StampMask.
        private Object _heightTexture;
        private Object _falloffTexture;
        private Object _weightNoiseTexture;
        private Object _weight2NoiseTexture;
        private Rect? _changedRegion;
        // True after the owner supplied the texture. Unity keeps private fields over a script reload, but not in a scene.
        private bool _hasFalloff;
        private bool _hasWeightNoise;
        private bool _hasWeight2Noise;

        /// <summary>
        /// True when a supplied falloff or noise texture is destroyed and its owner did not set it to null. The stamp then
        /// uses its serialized texture, which can be out of date.
        /// </summary>
        internal bool LostTexture => (_hasFalloff && !_falloffTexture) || (_hasWeightNoise && !_weightNoiseTexture) ||
            (_hasWeight2Noise && !_weight2NoiseTexture);

        private bool SuppliesTexture => _heightTexture || _falloffTexture || _weightNoiseTexture || _weight2NoiseTexture;

        /// <summary>Height texture, 0 = bottom and 1 = top of the stamp. Null keeps the stamp texture.</summary>
        public Texture HeightTexture => TextureOf(_heightTexture);

        /// <summary>Falloff texture for the Texture falloff shape. Null keeps the falloff texture.</summary>
        public Texture FalloffTexture => TextureOf(_falloffTexture);

        /// <summary>Texture of the first weight noise (Texture noise type). Null keeps the noise texture.</summary>
        public Texture WeightNoiseTexture => TextureOf(_weightNoiseTexture);

        /// <summary>Texture of the second weight noise (Texture noise type). Null keeps the noise texture.</summary>
        public Texture Weight2NoiseTexture => TextureOf(_weight2NoiseTexture);

        /// <summary>The supplied height: a Texture or a <see cref="StampMask"/>. The read makes no texture.</summary>
        public Object HeightSource => _heightTexture;

        /// <summary>The supplied falloff: a Texture or a <see cref="StampMask"/>. The read makes no texture.</summary>
        public Object FalloffSource => _falloffTexture;

        /// <summary>The supplied first weight noise: a Texture or a <see cref="StampMask"/>.</summary>
        public Object WeightNoiseSource => _weightNoiseTexture;

        /// <summary>The supplied second weight noise: a Texture or a <see cref="StampMask"/>.</summary>
        public Object Weight2NoiseSource => _weight2NoiseTexture;

        /// <summary>
        /// Sets the textures and marks the stamp as changed, so the editor updater applies them over the whole stamp
        /// area.
        /// </summary>
        public void SetTextures(Texture heightTexture, Texture falloffTexture)
        {
            _heightTexture = heightTexture;
            _falloffTexture = falloffTexture;
            _hasFalloff = falloffTexture;
            MarkStampChanged();
        }

        /// <summary>
        /// Sets the height and the falloff texture. Call it also after the contents of the same textures changed.
        /// </summary>
        /// <param name="changedRegion">
        /// World XZ area where the textures changed. The editor updater then updates only this area, for example when
        /// one knot of a long generated cliff moved. Null updates the whole stamp area. Outside the region, the new
        /// textures must give the same result as the previous ones.
        /// </param>
        public void SetTextures(Texture heightTexture, Texture falloffTexture, Rect? changedRegion)
        {
            SetSources(heightTexture, falloffTexture, changedRegion);
        }

        /// <summary>Same as <see cref="SetTextures(Texture, Texture, Rect?)"/>, with masks.</summary>
        public void SetMasks(StampMask height, StampMask falloff, Rect? changedRegion = null)
        {
            SetSources(height, falloff, changedRegion);
        }

        /// <summary>
        /// Replaces the height and the falloff with others of the same content, for example with masks after a read of the
        /// render textures. It marks no change. Null keeps the current one.
        /// </summary>
        public void ReplaceSameContent(StampMask height, StampMask falloff)
        {
            if (height) _heightTexture = height;
            if (!falloff) return;
            _falloffTexture = falloff;
            _hasFalloff = true;
        }

        /// <summary>
        /// Sets the falloff texture. Call it also after the contents of the same texture changed.
        /// </summary>
        /// <param name="changedRegion">
        /// World XZ area where the texture changed. The editor updater then updates only this area, not the whole
        /// stamp, for example when one road of a mask over a large road network moved. Null updates the whole stamp
        /// area. Outside the region, the new texture must give the same falloff as the previous one.
        /// </param>
        public void SetFalloffTexture(Texture falloffTexture, Rect? changedRegion = null)
        {
            SetFalloffSource(falloffTexture, changedRegion);
        }

        /// <summary>Same as <see cref="SetFalloffTexture"/>, with a mask.</summary>
        public void SetFalloffMask(StampMask falloff, Rect? changedRegion = null)
        {
            SetFalloffSource(falloff, changedRegion);
        }

        /// <summary>
        /// Sets the texture of the first or the second weight noise. Call it also after the contents of the same
        /// texture changed.
        /// </summary>
        /// <param name="second">True for the second weight noise.</param>
        /// <param name="changedRegion">World XZ area where the texture changed, as for SetFalloffTexture.</param>
        public void SetWeightNoiseTexture(bool second, Texture texture, Rect? changedRegion = null)
        {
            SetWeightNoiseSource(second, texture, changedRegion);
        }

        /// <summary>Same as <see cref="SetWeightNoiseTexture"/>, with a mask.</summary>
        public void SetWeightNoiseMask(bool second, StampMask mask, Rect? changedRegion = null)
        {
            SetWeightNoiseSource(second, mask, changedRegion);
        }

        private void SetSources(Object height, Object falloff, Rect? changedRegion)
        {
            _heightTexture = height;
            _falloffTexture = falloff;
            _hasFalloff = falloff;
            MarkChanged(changedRegion);
        }

        private void SetFalloffSource(Object falloff, Rect? changedRegion)
        {
            _falloffTexture = falloff;
            _hasFalloff = falloff;
            MarkChanged(changedRegion);
        }

        private void SetWeightNoiseSource(bool second, Object texture, Rect? changedRegion)
        {
            if (second)
            {
                _weight2NoiseTexture = texture;
                _hasWeight2Noise = texture;
            }
            else
            {
                _weightNoiseTexture = texture;
                _hasWeightNoise = texture;
            }
            MarkChanged(changedRegion);
        }

        // Marks the stamp as changed over the region, or over its whole area without a region.
        private void MarkChanged(Rect? changedRegion)
        {
            if (!changedRegion.HasValue)
            {
                MarkStampChanged();
                return;
            }
            Rect region = changedRegion.Value;
            _changedRegion = _changedRegion.HasValue
                ? Rect.MinMaxRect(Mathf.Min(_changedRegion.Value.xMin, region.xMin),
                    Mathf.Min(_changedRegion.Value.yMin, region.yMin), Mathf.Max(_changedRegion.Value.xMax, region.xMax),
                    Mathf.Max(_changedRegion.Value.yMax, region.yMax))
                : region;
            LoogaStampWorld.RevisionChanges++;
        }

        /// <summary>Takes the area of the texture changes since the last call. The editor updater calls it.</summary>
        internal bool TakeChangedRegion(out Rect region)
        {
            region = _changedRegion ?? default;
            bool changed = _changedRegion.HasValue;
            _changedRegion = null;
            return changed;
        }

        /// <summary>The falloff texture that the evaluation uses: from an active source, else the falloff settings.</summary>
        internal static Texture FalloffTextureOf(Component stamp, StampFalloff falloff)
        {
            return TryGetActive(stamp, out LoogaStampTextureSource source) && source._falloffTexture
                ? source.FalloffTexture
                : falloff.Texture;
        }

        /// <summary>The weight noise texture that the evaluation uses: from an active source, else the noise.</summary>
        /// <param name="second">True for the second weight noise.</param>
        internal static Texture WeightNoiseTextureOf(Component stamp, StampWeightNoise noise, bool second)
        {
            Texture supplied = !TryGetActive(stamp, out LoogaStampTextureSource source) ? null
                : second ? source.Weight2NoiseTexture : source.WeightNoiseTexture;
            return supplied ? supplied : noise.Texture;
        }

        /// <summary>
        /// True when the stamp has an active source but no texture yet: no height texture for a height stamp, no
        /// falloff texture for a Texture falloff shape, or no texture for a Texture weight noise. A stamp without its
        /// texture would apply over its whole box.
        /// </summary>
        internal static bool Waits(Component stamp)
        {
            if (!TryGetActive(stamp, out LoogaStampTextureSource source)) return false;
            if (stamp is LoogaHeightStamp height && !height.HasTexture && !source._heightTexture) return true;
            StampFalloff falloff = FalloffOf(stamp);
            if (falloff != null && falloff.Shape == FalloffShape.Texture && !falloff.HasTexture && !source._falloffTexture)
            {
                return true;
            }
            (StampWeightNoise first, StampWeightNoise second) = NoisesOf(stamp);
            return WaitsForNoise(first, source._weightNoiseTexture) ||
                WaitsForNoise(second, source._weight2NoiseTexture);
        }

        /// <summary>
        /// True when a write now does not show the texture of the source: the stamp waits, its source lost a texture, or the
        /// stamp uses its serialized texture because its source supplied none since the scene load.
        /// </summary>
        internal static bool LacksTexture(Component stamp)
        {
            if (!stamp.TryGetComponent(out LoogaStampTextureSource source)) return false;
            return source.LostTexture || Waits(stamp) ||
                (source.isActiveAndEnabled && !source.SuppliesTexture && UsesSerializedTexture(stamp));
        }

        private static bool UsesSerializedTexture(Component stamp)
        {
            StampFalloff falloff = FalloffOf(stamp);
            if (falloff != null && falloff.Shape == FalloffShape.Texture && falloff.HasTexture) return true;
            (StampWeightNoise first, StampWeightNoise second) = NoisesOf(stamp);
            return UsesSerializedNoise(first) || UsesSerializedNoise(second);
        }

        private static bool UsesSerializedNoise(StampWeightNoise noise)
        {
            return noise != null && noise.Type == StampNoiseType.Texture && noise.HasTexture;
        }

        private static StampFalloff FalloffOf(Component stamp)
        {
            return stamp switch
            {
                LoogaHeightStamp s => s.Falloff,
                LoogaTextureStamp s => s.Falloff,
                LoogaClearStamp s => s.Falloff,
                LoogaObjectStamp s => s.Falloff,
                LoogaDetailStamp s => s.Falloff,
                _ => null
            };
        }

        private static (StampWeightNoise first, StampWeightNoise second) NoisesOf(Component stamp)
        {
            return stamp switch
            {
                LoogaObjectStamp s => (s.WeightNoise, s.Weight2Noise),
                LoogaDetailStamp s => (s.WeightNoise, s.Weight2Noise),
                LoogaClearStamp s => (s.WeightNoise, s.Weight2Noise),
                _ => (null, null)
            };
        }

        private static bool WaitsForNoise(StampWeightNoise noise, Object supplied)
        {
            return noise != null && noise.Type == StampNoiseType.Texture && !noise.HasTexture && !supplied;
        }

        private static Texture TextureOf(Object source)
        {
            return source is StampMask mask ? mask ? mask.Texture : null : source as Texture;
        }

        private static bool TryGetActive(Component stamp, out LoogaStampTextureSource source)
        {
            return stamp.TryGetComponent(out source) && source.isActiveAndEnabled;
        }

        private void MarkStampChanged()
        {
            if (TryGetComponent(out LoogaHeightModifier height)) height.MarkChanged();
            if (TryGetComponent(out LoogaTextureModifier texture)) texture.MarkChanged();
            if (TryGetComponent(out LoogaPlacementModifier placement)) placement.MarkChanged();
        }
    }
}
