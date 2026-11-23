using UnityEngine;

namespace LoogaSoft.Terrain.Surface
{
    /// <summary>
    /// The target of shader values: a material property block or a material. Code that fills both kinds of target
    /// writes its values once. A material is the target when a renderer cannot hold a property block, for example a
    /// virtual geometry instance (Looga Graphics Pro).
    /// </summary>
    internal readonly struct ShaderValues
    {
        private readonly MaterialPropertyBlock _block;
        private readonly Material _material;

        private ShaderValues(MaterialPropertyBlock block, Material material)
        {
            _block = block;
            _material = material;
        }

        public static implicit operator ShaderValues(MaterialPropertyBlock block) => new(block, null);
        public static implicit operator ShaderValues(Material material) => new(null, material);

        public void SetTexture(int id, Texture value)
        {
            if (_block != null) _block.SetTexture(id, value);
            else _material.SetTexture(id, value);
        }

        public void SetFloat(int id, float value)
        {
            if (_block != null) _block.SetFloat(id, value);
            else _material.SetFloat(id, value);
        }

        public void SetVector(int id, Vector4 value)
        {
            if (_block != null) _block.SetVector(id, value);
            else _material.SetVector(id, value);
        }
    }
}
