using System;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    // Values must agree with Shaders/StampFilters.hlsl.
    public enum StampNoiseOperation
    {
        Add = 0,
        Subtract = 1,
        Multiply = 2,
        /// <summary>Multiplies by 1 + noise.</summary>
        MultiplyOnePlus = 3,
        Min = 4,
        Max = 5
    }

    /// <summary>
    /// Weight noise of a placement stamp. FBM noise gives (FBM(position * frequency + offset) - balance) * amplitude.
    /// Texture noise gives the texture channel * amplitude + balance, at position * scale + offset.
    /// </summary>
    [Serializable]
    public sealed class StampWeightNoise
    {
        [SerializeField] private StampNoiseType _type = StampNoiseType.None;
        [Tooltip("World: the position is the terrain UV in units of 1000 m. Stamp: the position is the stamp UV.")]
        [SerializeField] private StampNoiseSpace _space = StampNoiseSpace.World;
        [SerializeField] private float _frequency = 10f;
        [SerializeField] private float _amplitude = 1f;
        [SerializeField] private float _offset;
        [SerializeField] private float _balance;

        [Header("Texture")]
        [SerializeField] private LazyLoadReference<Texture2D> _texture;
        [NonSerialized] private Texture2D _unsavedTexture;
        [Tooltip("x, y scale and z, w offset of the texture UV.")]
        [SerializeField] private Vector4 _textureScaleOffset = new Vector4(1f, 1f, 0f, 0f);
        [SerializeField, Range(0, 3)] private int _textureChannel;

        [Header("Combine")]
        [Tooltip("How the noise combines with the noises before it. The first weight noise ignores it.")]
        [SerializeField] private StampNoiseOperation _operation = StampNoiseOperation.Add;

        /// <summary>The weight noise of a level from 0 to 3, or null without that level.</summary>
        internal static StampWeightNoise LevelOf(int level, StampWeightNoise first, StampWeightNoise second,
            StampWeightNoise[] more)
        {
            return level switch
            {
                0 => first,
                1 => second,
                _ => level - 2 < more.Length ? more[level - 2] : null
            };
        }

        public StampNoiseType Type => StampNoise.TypeOf(_type);
        public StampNoiseSpace Space => _space;
        public float Frequency => _frequency;
        public float Amplitude => _amplitude;
        public float Offset => _offset;
        public float Balance => _balance;
        /// <summary>The noise texture. The first read loads it in the editor.</summary>
        public Texture2D Texture => StampTexture.Read(_texture, _unsavedTexture);

        /// <summary>True when the noise has an existing texture. It does not load the texture.</summary>
        public bool HasTexture => StampTexture.IsSet(_texture, _unsavedTexture);

        /// <summary>The entity ID of the noise texture. It does not load the texture.</summary>
        internal EntityId TextureId => StampTexture.IdOf(_texture, _unsavedTexture);
        public Vector4 TextureScaleOffset => _textureScaleOffset;
        public int TextureChannel => _textureChannel;
        public StampNoiseOperation Operation => _operation;

        /// <summary>Frequency, amplitude, offset and balance as one vector for the shaders.</summary>
        internal Vector4 Parameters => new Vector4(_frequency, _amplitude, _offset, _balance);

        public void Set(StampNoiseType type, StampNoiseSpace space, float frequency, float amplitude, float offset,
            float balance)
        {
            _type = type;
            _space = space;
            _frequency = frequency;
            _amplitude = amplitude;
            _offset = offset;
            _balance = balance;
        }

        public void SetTexture(Texture2D texture, Vector4 scaleOffset, int channel)
        {
            StampTexture.Write(texture, out _texture, out _unsavedTexture);
            _textureScaleOffset = scaleOffset;
            _textureChannel = Mathf.Clamp(channel, 0, 3);
        }

        public void SetOperation(StampNoiseOperation operation)
        {
            _operation = operation;
        }
    }
}
