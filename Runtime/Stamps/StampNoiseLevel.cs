using System;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>One level of a noise after its first level. The levels of a noise add up.</summary>
    [Serializable]
    public sealed class StampNoiseLevel
    {
        [Tooltip("Pattern of the level. Only the weight noise of texture stamps supports other types than FBM.")]
        [SerializeField] private StampNoiseType _type = StampNoiseType.Fbm;
        [Tooltip("World space: cycles for each 1000 m. Stamp space: cycles across the stamp.")]
        [SerializeField] private float _frequency = 20f;
        [Tooltip("Strength of the level, in the unit of the first level.")]
        [SerializeField] private float _amplitude = 0.5f;
        [SerializeField] private float _offset;
        [SerializeField, Range(-0.5f, 0.5f)] private float _balance;

        public StampNoiseLevel()
        {
        }

        public StampNoiseLevel(StampNoiseType type, float frequency, float amplitude, float offset = 0f, float balance = 0f)
        {
            _type = type;
            _frequency = frequency;
            _amplitude = amplitude;
            _offset = offset;
            _balance = balance;
        }

        public StampNoiseType Type => StampNoise.TypeOf(_type);

        /// <summary>Frequency, amplitude, offset and balance as one vector for the shaders.</summary>
        internal Vector4 Parameters => new Vector4(_frequency, _amplitude, _offset, _balance);
    }

    /// <summary>Shader uniforms of a noise with levels (LOOGA_ADD_NOISE in StampNoise.hlsl).</summary>
    internal readonly struct StampNoiseUniforms
    {
        private static readonly Vector4[] Levels = new Vector4[StampNoise.MostLevels];

        private readonly int _countId;
        private readonly int _levelsId;

        /// <param name="prefix">Name of the noise in the shader, for example "_PathNoise".</param>
        internal StampNoiseUniforms(string prefix)
        {
            _countId = Shader.PropertyToID(prefix + "LevelCount");
            _levelsId = Shader.PropertyToID(prefix + "Levels");
        }

        internal void Set(HeightStampEvaluator.IParameterTarget target, StampNoiseSettings noise)
        {
            Set(target, noise.CollectLevels(Levels, 0));
        }

        internal void Set(HeightStampEvaluator.IParameterTarget target, StampFalloff falloff)
        {
            Set(target, falloff.CollectNoiseLevels(Levels));
        }

        internal void Set(ComputeShader compute, StampNoiseSettings noise)
        {
            compute.SetInt(_countId, noise.CollectLevels(Levels, 0));
            compute.SetVectorArray(_levelsId, Levels);
        }

        /// <param name="noise">The noise, or null for no noise.</param>
        internal void Set(Material material, StampNoiseSettings noise)
        {
            material.SetInteger(_countId, noise?.CollectLevels(Levels, 0) ?? 0);
            material.SetVectorArray(_levelsId, Levels);
        }

        private void Set(HeightStampEvaluator.IParameterTarget target, int count)
        {
            target.SetInt(_countId, count);
            target.SetVectorArray(_levelsId, Levels);
        }
    }
}
