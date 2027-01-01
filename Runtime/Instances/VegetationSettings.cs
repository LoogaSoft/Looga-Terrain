using LoogaSoft.Instancing;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace LoogaSoft.Terrain.Instances
{
    /// <summary>Identifies a vegetation category without using a prototype index.</summary>
    public enum VegetationKind
    {
        /// <summary>Terrain detail prototypes.</summary>
        Detail,
        /// <summary>Terrain tree prototypes.</summary>
        Tree,
        /// <summary>Prefabs of individually placed instances that are not terrain data, in InstanceSets and InstanceContainers.</summary>
        Object
    }

    /// <summary>Selects fields that a source changes from its kind default.</summary>
    [Flags]
    public enum VegetationQualityFields
    {
        None = 0,
        Decorative = 1 << 0,
        Density = 1 << 1,
        MinimumPixels = 1 << 2,
        ShadowDistance = 1 << 3,
        ShadowFadeDistance = 1 << 4,
        MinimumShadowLod = 1 << 5,
        ShadowSplits = 1 << 6,
        ViewDistance = 1 << 7,
        ViewFadeDistance = 1 << 8,
        LodBias = 1 << 9,
        ShadowMode = 1 << 10,
        DensityFalloffDistance = 1 << 11,
        FarDensity = 1 << 12,
        /// <summary>Shadow motion and its freeze distance (InstanceQualitySettings.ShadowMotion, ShadowFreezeDistance).</summary>
        ShadowMotion = 1 << 13
    }

    /// <summary>Stores shared detail, tree and object policies and stable source overrides.</summary>
    /// <remarks>InstanceSets and InstanceContainers use the Object policies through IInstanceQualitySource.</remarks>
    [CreateAssetMenu(menuName = "Looga/Terrain/Vegetation Settings")]
    public sealed class VegetationSettings : ScriptableObject, IInstanceQualitySource
    {
        [Serializable]
        public sealed class OverrideEntry
        {
            [SerializeField] private VegetationKind _kind;
            [SerializeField] private UnityEngine.Object _source;
            [SerializeField] private VegetationQualityFields _fields;
            [SerializeField] private InstanceQualitySettings _quality = InstanceQualitySettings.Default;

            public VegetationKind Kind => _kind;
            public UnityEngine.Object Source => _source;
            public VegetationQualityFields Fields => _fields;
            public InstanceQualitySettings Quality => _quality;

            public OverrideEntry(VegetationKind kind, UnityEngine.Object source,
                VegetationQualityFields fields, InstanceQualitySettings quality)
            {
                _kind = kind;
                _source = source;
                _fields = fields;
                _quality = quality;
            }

            internal InstanceQualitySettings Apply(InstanceQualitySettings result)
            {
                if ((_fields & VegetationQualityFields.Decorative) != 0) result.Decorative = _quality.Decorative;
                if ((_fields & VegetationQualityFields.Density) != 0) result.Density = _quality.Density;
                if ((_fields & VegetationQualityFields.MinimumPixels) != 0) result.MinimumPixels = _quality.MinimumPixels;
                if ((_fields & VegetationQualityFields.DensityFalloffDistance) != 0) result.DensityFalloffDistance = _quality.DensityFalloffDistance;
                if ((_fields & VegetationQualityFields.FarDensity) != 0) result.FarDensity = _quality.FarDensity;
                if ((_fields & VegetationQualityFields.ShadowMotion) != 0)
                {
                    result.ShadowMotion = _quality.ShadowMotion;
                    result.ShadowFreezeDistance = _quality.ShadowFreezeDistance;
                }
                if ((_fields & VegetationQualityFields.ShadowDistance) != 0) result.ShadowDistance = _quality.ShadowDistance;
                if ((_fields & VegetationQualityFields.ShadowFadeDistance) != 0) result.ShadowFadeDistance = _quality.ShadowFadeDistance;
                if ((_fields & VegetationQualityFields.MinimumShadowLod) != 0) result.MinimumShadowLod = _quality.MinimumShadowLod;
                if ((_fields & VegetationQualityFields.ShadowSplits) != 0) result.ShadowSplits = _quality.ShadowSplits;
                if ((_fields & VegetationQualityFields.ViewDistance) != 0) result.ViewDistance = _quality.ViewDistance;
                if ((_fields & VegetationQualityFields.ViewFadeDistance) != 0) result.ViewFadeDistance = _quality.ViewFadeDistance;
                if ((_fields & VegetationQualityFields.LodBias) != 0) result.LodBias = _quality.LodBias;
                if ((_fields & VegetationQualityFields.ShadowMode) != 0) result.ShadowMode = _quality.ShadowMode;
                return result;
            }
        }

        [SerializeField] private InstanceQualitySettings _detailDefaults = InstanceQualitySettings.Default;
        [SerializeField] private InstanceQualitySettings _treeDefaults = InstanceQualitySettings.Default;
        [SerializeField] private InstanceQualitySettings _objectDefaults = InstanceQualitySettings.Default;
        [SerializeField] private List<OverrideEntry> _overrides = new();
        [Tooltip("Generate mesh detail placements on the GPU. Placement differs from native terrain details. " +
                 "Trees and explicit page sources keep the CPU path.")]
        [SerializeField] private bool _gpuResidentDetails;

        private static float s_detailDensityScale = 1f;
        private static float s_viewDistanceScale = 1f;

        /// <summary>
        /// Scales the density of all decorative details (0 to 1) as a graphics option. It is not saved. A lower scale keeps
        /// the same plants and leaves out others.
        /// </summary>
        public static float DetailDensityScale
        {
            get => s_detailDensityScale;
            set
            {
                float scale = Mathf.Clamp01(value);
                if (Mathf.Approximately(scale, s_detailDensityScale)) return;

                s_detailDensityScale = scale;
                NotifyAll();
            }
        }

        /// <summary>
        /// Scales the view distance of the details, trees and objects that have one (0.1 to 1) as a graphics option. It is not saved.
        /// Trees and objects without a view distance stay visible.
        /// </summary>
        public static float ViewDistanceScale
        {
            get => s_viewDistanceScale;
            set
            {
                float scale = Mathf.Clamp(value, 0.1f, 1f);
                if (Mathf.Approximately(scale, s_viewDistanceScale)) return;

                s_viewDistanceScale = scale;
                NotifyAll();
            }
        }

        private static void NotifyAll()
        {
            foreach (VegetationSettings settings in Resources.FindObjectsOfTypeAll<VegetationSettings>())
            {
                settings.NotifyChanged();
            }
        }

        /// <summary>Raised when a caller applies edited settings.</summary>
        public event Action Changed;

        /// <summary>True when streaming providers generate detail placements on the GPU.</summary>
        public bool GpuResidentDetails => _gpuResidentDetails;

        public InstanceQualitySettings DetailDefaults => _detailDefaults;
        public InstanceQualitySettings TreeDefaults => _treeDefaults;
        public InstanceQualitySettings ObjectDefaults => _objectDefaults;
        public IReadOnlyList<OverrideEntry> Overrides => _overrides ??= new List<OverrideEntry>();

        /// <summary>Returns the default policy of one category.</summary>
        public InstanceQualitySettings GetDefaults(VegetationKind kind)
        {
            switch (kind)
            {
                case VegetationKind.Detail:
                    return _detailDefaults;
                case VegetationKind.Tree:
                    return _treeDefaults;
                case VegetationKind.Object:
                    return _objectDefaults;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        /// <summary>Resolve defaults and enabled fields for a stable prefab or texture reference.</summary>
        public InstanceQualitySettings Resolve(VegetationKind kind, UnityEngine.Object source)
        {
            InstanceQualitySettings result = ResolveAuthored(kind, source);
            if (!result.Decorative)
            {
                // Only decorative sources can have fewer plants. The saved values stay for when it is on again.
                result.Density = 1f;
                result.MinimumPixels = 0f;
                result.DensityFalloffDistance = 0f;
            }
            else if (kind == VegetationKind.Detail)
            {
                result.Density *= s_detailDensityScale;
            }
            result.ViewDistance *= s_viewDistanceScale;
            result.ViewFadeDistance *= s_viewDistanceScale;
            result.DensityFalloffDistance *= s_viewDistanceScale;
            Validate(result);
            return result;
        }

        /// <summary>
        /// Resolves the saved values of a source, without the quality level of the player. Editor tools show and change these.
        /// </summary>
        public InstanceQualitySettings ResolveAuthored(VegetationKind kind, UnityEngine.Object source)
        {
            InstanceQualitySettings result = GetDefaults(kind);
            if (source && _overrides != null)
            {
                foreach (OverrideEntry entry in _overrides)
                {
                    if (entry != null && entry.Kind == kind && entry.Source == source)
                    {
                        result = entry.Apply(result);
                    }
                }
            }
            return result;
        }

        /// <summary>Resolve the Object policy of one InstanceSet or InstanceContainer prototype.</summary>
        public InstanceQualitySettings ResolveInstanceQuality(GameObject prototype)
        {
            return Resolve(VegetationKind.Object, prototype);
        }

        /// <summary>Set one kind default and notify active providers.</summary>
        public void SetDefaults(VegetationKind kind, InstanceQualitySettings quality)
        {
            Validate(quality);
            InstanceQualitySettings previous = GetDefaults(kind);
            StoreDefaults(kind, quality);
            try
            {
                if (_overrides != null)
                {
                    foreach (OverrideEntry entry in _overrides)
                    {
                        if (entry != null && entry.Kind == kind && entry.Source) Resolve(kind, entry.Source);
                    }
                }
            }
            catch
            {
                StoreDefaults(kind, previous);
                throw;
            }
            NotifyChanged();
        }

        private void StoreDefaults(VegetationKind kind, InstanceQualitySettings quality)
        {
            switch (kind)
            {
                case VegetationKind.Detail:
                    _detailDefaults = quality;
                    break;
                case VegetationKind.Tree:
                    _treeDefaults = quality;
                    break;
                case VegetationKind.Object:
                    _objectDefaults = quality;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        /// <summary>Replace one source override and notify active providers.</summary>
        public void SetOverride(VegetationKind kind, UnityEngine.Object source,
            VegetationQualityFields fields, InstanceQualitySettings quality)
        {
            ValidateSource(kind, source);
            const VegetationQualityFields allFields = VegetationQualityFields.Decorative |
                VegetationQualityFields.Density | VegetationQualityFields.MinimumPixels |
                VegetationQualityFields.ShadowDistance | VegetationQualityFields.ShadowFadeDistance |
                VegetationQualityFields.MinimumShadowLod | VegetationQualityFields.ShadowSplits |
                VegetationQualityFields.ViewDistance | VegetationQualityFields.ViewFadeDistance |
                VegetationQualityFields.LodBias | VegetationQualityFields.ShadowMode |
                VegetationQualityFields.DensityFalloffDistance | VegetationQualityFields.FarDensity |
                VegetationQualityFields.ShadowMotion;
            if ((fields & ~allFields) != 0) throw new ArgumentOutOfRangeException(nameof(fields));
            InstanceQualitySettings resolved = new OverrideEntry(kind, source, fields, quality).Apply(GetDefaults(kind));
            Validate(resolved);
            _overrides ??= new List<OverrideEntry>();
            _overrides.RemoveAll(entry => entry != null && entry.Kind == kind && entry.Source == source);
            _overrides.Add(new OverrideEntry(kind, source, fields, quality));
            NotifyChanged();
        }

        /// <summary>Remove a source override and notify active providers.</summary>
        public void RemoveOverride(VegetationKind kind, UnityEngine.Object source)
        {
            if (_overrides != null && _overrides.RemoveAll(entry => entry != null && entry.Kind == kind && entry.Source == source) > 0)
            {
                NotifyChanged();
            }
        }

        /// <summary>Select GPU or CPU detail placement. Active providers rebuild their streams.</summary>
        public void SetGpuResidentDetails(bool enabled)
        {
            if (_gpuResidentDetails == enabled) return;
            _gpuResidentDetails = enabled;
            NotifyChanged();
        }

        /// <summary>Notify active providers after serialized editor changes.</summary>
        public void NotifyChanged()
        {
            Changed?.Invoke();
        }

        private void OnValidate()
        {
            _overrides ??= new List<OverrideEntry>();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall -= NotifyAfterValidation;
            UnityEditor.EditorApplication.delayCall += NotifyAfterValidation;
#endif
        }

#if UNITY_EDITOR
        private void NotifyAfterValidation()
        {
            UnityEditor.EditorApplication.delayCall -= NotifyAfterValidation;
            if (this) NotifyChanged();
        }
#endif

        private static void ValidateSource(VegetationKind kind, UnityEngine.Object source)
        {
            if (kind != VegetationKind.Detail && kind != VegetationKind.Tree && kind != VegetationKind.Object)
                throw new ArgumentOutOfRangeException(nameof(kind));
            if (!source || (kind != VegetationKind.Detail && !(source is GameObject)) ||
                (kind == VegetationKind.Detail && !(source is GameObject) && !(source is Texture2D)))
            {
                throw new ArgumentException("Use a tree prefab, object prefab, detail prefab, or detail texture.",
                    nameof(source));
            }
        }

        private static void Validate(InstanceQualitySettings quality)
        {
            if (!float.IsFinite(quality.Density) || quality.Density < 0 || quality.Density > 1 ||
                !float.IsFinite(quality.MinimumPixels) || quality.MinimumPixels < 0 ||
                !float.IsFinite(quality.DensityFalloffDistance) || quality.DensityFalloffDistance < 0 ||
                !float.IsFinite(quality.FarDensity) || quality.FarDensity < 0 || quality.FarDensity > 1 ||
                !float.IsFinite(quality.ShadowDistance) || quality.ShadowDistance < 0 ||
                !float.IsFinite(quality.ShadowFadeDistance) || quality.ShadowFadeDistance < 0 ||
                !float.IsFinite(quality.ViewDistance) || quality.ViewDistance < 0 ||
                !float.IsFinite(quality.ViewFadeDistance) || quality.ViewFadeDistance < 0 ||
                !float.IsFinite(quality.LodBias) || quality.LodBias < 0 ||
                quality.MinimumShadowLod < 0 || quality.MinimumShadowLod > 7 ||
                quality.ShadowSplits < 0 || quality.ShadowSplits > 16 ||
                !Enum.IsDefined(typeof(InstanceShadowMode), quality.ShadowMode) ||
                !Enum.IsDefined(typeof(InstanceShadowMotion), quality.ShadowMotion) ||
                !float.IsFinite(quality.ShadowFreezeDistance) || quality.ShadowFreezeDistance < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(quality));
            }
        }
    }
}
