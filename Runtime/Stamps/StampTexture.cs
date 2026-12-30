using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Reads and writes the texture of a stamp setting. The editor loads the texture at the first read of its property,
    /// not with the scene. With direct references, each script reload loaded all textures of all stamps from disk, although
    /// a stamp needs them only when it evaluates (Kubera World: 138 textures, 4.4 GB). A player loads them with the scene.
    /// </summary>
    internal static class StampTexture
    {
        /// <summary>The texture. This read loads it.</summary>
        internal static Texture2D Read(LazyLoadReference<Texture2D> saved, Texture2D unsaved)
        {
            return unsaved ? unsaved : saved.asset;
        }

        /// <summary>True when the setting has an existing texture. It does not load the texture.</summary>
        internal static bool IsSet(LazyLoadReference<Texture2D> saved, Texture2D unsaved)
        {
            return unsaved || saved.isSet && !saved.isBroken;
        }

        /// <summary>The entity ID of the texture, or the default ID. It does not load the texture.</summary>
        internal static EntityId IdOf(LazyLoadReference<Texture2D> saved, Texture2D unsaved)
        {
            return unsaved ? unsaved.GetEntityId() : saved.entityId;
        }

        /// <summary>
        /// Sets the texture. A lazy reference holds only assets, so a texture that a test or a tool makes in memory goes
        /// into the other field, which is not saved.
        /// </summary>
        internal static void Write(Texture2D texture, out LazyLoadReference<Texture2D> saved, out Texture2D unsaved)
        {
            saved = default;
            unsaved = null;
            if (!texture) return;
#if UNITY_EDITOR
            if (!UnityEditor.EditorUtility.IsPersistent(texture))
            {
                unsaved = texture;
                return;
            }
#endif
            saved = texture;
        }
    }
}
