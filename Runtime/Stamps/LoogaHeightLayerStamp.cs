using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Base of a height stamp that applies any number of generated height maps, for example all cliffs of a coast. A
    /// generator sets the layers with <see cref="SetLayers"/>. They apply in list order at the place of the stamp in the
    /// stamp order, with the same result as one <see cref="LoogaHeightStamp"/> for each layer.
    /// </summary>
    /// <remarks>
    /// The layers are not saved: the generator sets them again after a scene load. Until then the stamp world waits for
    /// the stamp. A script reload keeps them. The generator owns the maps.
    /// </remarks>
    public abstract class LoogaHeightLayerStamp : LoogaHeightModifier
    {
        // Unity keeps private fields over a script reload, but not in a scene.
        private List<HeightLayer> _layers = new();
        private bool _hasLayers;

        /// <summary>The layers in apply order.</summary>
        public IReadOnlyList<HeightLayer> Layers => _layers;

        /// <summary>False until the generator sets the layers, and when a map of a layer was destroyed.</summary>
        public override bool IsReady
        {
            get
            {
                if (!_hasLayers) return false;
                foreach (HeightLayer layer in _layers)
                {
                    if (layer.LostMap) return false;
                }
                return true;
            }
        }

        internal override bool ReportsChangedArea => true;

        /// <summary>
        /// Sets the layers. The editor updater updates only the ground of the layers that changed. An empty list is a
        /// stamp without an effect.
        /// </summary>
        /// <param name="changedRegion">
        /// World XZ area where the result changed, for example when only a part of one map changed. Outside the region, the
        /// layers must give the same result as before. Null = the stamp compares the lists and updates the complete area of
        /// each layer that is not the same.
        /// </param>
        public void SetLayers(IReadOnlyList<HeightLayer> layers, Rect? changedRegion = null)
        {
            Rect? changed = changedRegion ?? FindChangedArea(_layers, layers);
            _layers.Clear();
            _layers.AddRange(layers);
            if (!_hasLayers)
            {
                _hasLayers = true;
                MarkChanged();
            }
            else if (changed.HasValue)
            {
                MarkChanged(changed.Value);
            }
        }

        /// <summary>
        /// Replaces a map with a mask of the same content, for example after a read of a render texture. It marks no change.
        /// </summary>
        public void ReplaceSameContent(Object map, StampMask mask)
        {
            for (int index = 0; index < _layers.Count; index++)
            {
                _layers[index] = _layers[index].WithMap(map, mask);
            }
        }

        internal override Rect GetCullRect()
        {
            Rect? all = null;
            foreach (HeightLayer layer in _layers)
            {
                all = SplineGeometry.Union(all, layer.Area);
            }
            return all ?? new Rect(transform.position.x, transform.position.z, 0f, 0f);
        }

        internal override bool ReachesRegion(Rect region)
        {
            foreach (HeightLayer layer in _layers)
            {
                if (StampMapping.Touches(layer.Area, region)) return true;
            }
            return false;
        }

        // The area of all layers between the first and the last difference of two lists, or null for equal lists.
        private static Rect? FindChangedArea(IReadOnlyList<HeightLayer> previous, IReadOnlyList<HeightLayer> next)
        {
            int shorter = Mathf.Min(previous.Count, next.Count);
            int start = 0;
            while (start < shorter && previous[start].Equals(next[start])) start++;
            int end = 0;
            while (end < shorter - start && previous[previous.Count - 1 - end].Equals(next[next.Count - 1 - end])) end++;

            Rect? area = null;
            for (int index = start; index < previous.Count - end; index++)
            {
                area = SplineGeometry.Union(area, previous[index].Area);
            }
            for (int index = start; index < next.Count - end; index++)
            {
                area = SplineGeometry.Union(area, next[index].Area);
            }
            return area;
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.3f, 0.8f, 1f, 1f);
            foreach (HeightLayer layer in _layers)
            {
                float bottom = layer.Mode == HeightCombineMode.Add ? transform.position.y : layer.Bottom;
                Gizmos.DrawWireCube(new Vector3(layer.Area.center.x, bottom + 0.5f * layer.Range, layer.Area.center.y),
                    new Vector3(layer.Area.width, layer.Range, layer.Area.height));
            }
        }
    }

    /// <summary>One generated height map of a <see cref="LoogaHeightLayerStamp"/> over a world XZ rectangle.</summary>
    [Serializable]
    public struct HeightLayer : IEquatable<HeightLayer>
    {
        [SerializeField] private HeightCombineMode _mode;
        [SerializeField] private Rect _area;
        [SerializeField] private float _bottom;
        [SerializeField] private float _range;
        // Each one is a Texture or a StampMask.
        [SerializeField] private Object _height;
        [SerializeField] private Object _falloff;
        // An empty reference is not always null after a script reload.
        [SerializeField] private bool _hasFalloff;

        /// <param name="area">World XZ rectangle of the maps.</param>
        /// <param name="bottom">World height of map value 0. Add mode: the height that value 0 adds.</param>
        /// <param name="range">Height between map value 0 and 1, in metres.</param>
        /// <param name="height">Height map: a Texture or a <see cref="StampMask"/>.</param>
        /// <param name="falloff">Weight map: a Texture or a <see cref="StampMask"/>. Null = full weight.</param>
        public HeightLayer(HeightCombineMode mode, Rect area, float bottom, float range, Object height,
            Object falloff = null)
        {
            _mode = mode;
            _area = area;
            _bottom = bottom;
            _range = range;
            _height = height;
            _falloff = falloff;
            _hasFalloff = falloff;
        }

        public HeightCombineMode Mode => _mode;
        public Rect Area => _area;
        public float Bottom => _bottom;
        public float Range => _range;
        public Object Height => _height;
        public Object Falloff => _falloff;

        /// <summary>False for a layer with full weight.</summary>
        internal bool HasFalloff => _hasFalloff;

        /// <summary>True when the layer has no height map, or when a map was destroyed.</summary>
        internal bool LostMap => !_height || (_hasFalloff && !_falloff);

        /// <summary>True when both layers have the same mode, area, height range and kind of falloff, so only the content of
        /// their maps can differ.</summary>
        public bool SamePlacement(HeightLayer other)
        {
            return _mode == other._mode && _area == other._area && _bottom == other._bottom && _range == other._range &&
                _hasFalloff == other._hasFalloff;
        }

        public bool Equals(HeightLayer other)
        {
            return SamePlacement(other) && Same(_height, other._height) &&
                (!_hasFalloff || Same(_falloff, other._falloff));
        }

        public override bool Equals(object other) => other is HeightLayer layer && Equals(layer);

        public override int GetHashCode() => HashCode.Combine((int)_mode, _area, _bottom, _range);

        internal HeightLayer WithMap(Object map, StampMask mask)
        {
            HeightLayer layer = this;
            if (Same(_height, map)) layer._height = mask;
            if (_hasFalloff && Same(_falloff, map)) layer._falloff = mask;
            return layer;
        }

        // A destroyed map is equal to null for Unity, but it is a different map.
        private static bool Same(Object a, Object b)
        {
            return ReferenceEquals(a, b) || (a && b && a == b);
        }

        internal static Texture TextureOf(Object map)
        {
            return map is StampMask mask ? mask.Texture : map as Texture;
        }
    }
}
