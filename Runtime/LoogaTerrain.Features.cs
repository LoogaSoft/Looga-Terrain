using LoogaSoft.Instancing;
using LoogaSoft.Lighting;
using LoogaSoft.Terrain.Surface;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    // The features of the whole world. Each one has its settings here and a part that sends them to the shaders.
    public sealed partial class LoogaTerrain
    {
        [Header("World")]
        [SerializeField] private bool _useGroundTint;
        [SerializeField] private GroundTintSettings _groundTint = new();
        [SerializeField] private bool _useWind;
        [SerializeField] private VegetationWindSettings _wind = new();
        [SerializeField] private bool _useGrades;
        [SerializeField] private VegetationGradeSettings _grades = new();
        [SerializeField] private bool _useCovering;
        [SerializeField] private VegetationCoveringSettings _covering = new();
        [SerializeField] private bool _useCanopyShade;
        [SerializeField] private CanopySkySettings _canopyShade = new();
        // False until the setup or the upgrade moved the features of separate components here.
        [SerializeField, HideInInspector] private bool _ownsFeatures;

        private readonly GroundTint _groundTintPart = new();
        private readonly VegetationWind _windPart = new();
        private readonly VegetationGrades _gradesPart = new();
        private readonly VegetationCovering _coveringPart = new();
        private readonly CanopySkyVisibility _canopyShadePart = new();

        /// <summary>The ground takes the color of its plants.</summary>
        public bool UseGroundTint
        {
            get => _useGroundTint;
            set => _useGroundTint = value;
        }

        /// <summary>The settings of the ground tint. A change applies in the next frame.</summary>
        public GroundTintSettings GroundTint => _groundTint;

        /// <summary>The wind moves the plants.</summary>
        public bool UseWind
        {
            get => _useWind;
            set => _useWind = value;
        }

        /// <summary>The settings of the wind. A change applies in the next frame.</summary>
        public VegetationWindSettings Wind => _wind;

        /// <summary>The plants take the color grades of their group or region.</summary>
        public bool UseGrades
        {
            get => _useGrades;
            set => _useGrades = value;
        }

        /// <summary>The settings of the color grades. A change applies in the next frame.</summary>
        public VegetationGradeSettings Grades => _grades;

        /// <summary>Moss, snow or another covering grows on plants and rocks.</summary>
        public bool UseCovering
        {
            get => _useCovering;
            set => _useCovering = value;
        }

        /// <summary>The settings of the coverings. A change applies in the next frame.</summary>
        public VegetationCoveringSettings Covering => _covering;

        /// <summary>Tree crowns take the sky light away from the ground below them.</summary>
        public bool UseCanopyShade
        {
            get => _useCanopyShade;
            set => _useCanopyShade = value;
        }

        /// <summary>The settings of the canopy shade. A change applies in the next frame.</summary>
        public CanopySkySettings CanopyShade => _canopyShade;

        /// <summary>The ground tint that runs. A tool gives it maps that it keeps up to date in memory.</summary>
        public GroundTint GroundTintPart => _groundTintPart;

        /// <summary>The covering that runs. A tool gives it a region mask that it keeps up to date in memory.</summary>
        public VegetationCovering CoveringPart => _coveringPart;

        internal bool OwnsFeatures
        {
            get => _ownsFeatures;
            set => _ownsFeatures = value;
        }

        // The parts do not clear their live maps when they stop, so a tool does not make them again.
        private void ApplyFeatures(bool enabled)
        {
            AssignSettings();
            Switch(_groundTintPart, enabled && _useGroundTint);
            Switch(_windPart, enabled && _useWind);
            Switch(_gradesPart, enabled && _useGrades);
            Switch(_coveringPart, enabled && _useCovering);
            Switch(_canopyShadePart, enabled && _useCanopyShade);
        }

        private void UpdateFeatures()
        {
            AssignSettings();
            _groundTintPart.Update();
            _windPart.Update();
            _gradesPart.Update();
            _coveringPart.Update();
            _canopyShadePart.Update();
        }

        // Unity can replace the settings objects when it loads or changes the component.
        private void AssignSettings()
        {
            _groundTintPart.Settings = _groundTint;
            _windPart.Settings = _wind;
            _gradesPart.Settings = _grades;
            _coveringPart.Settings = _covering;
            _canopyShadePart.Settings = _canopyShade;
        }

        private void Switch<T>(WorldFeature<T> feature, bool enabled) where T : WorldFeature<T>
        {
            if (enabled)
            {
                feature.Start(this);
            }
            else
            {
                feature.Stop();
            }
        }
    }
}
