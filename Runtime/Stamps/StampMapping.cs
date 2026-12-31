using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>One terrain tile of the stamp world, with the values that the height pass needs.</summary>
    internal readonly struct StampTile
    {
        internal readonly UnityEngine.Terrain Terrain;
        internal readonly int Resolution;
        internal readonly Vector3 Position;
        internal readonly Vector3 Size;
        internal readonly Matrix4x4 WorldToLocal;
        // Height of one heightmap texture unit, in metres (twice the terrain height).
        internal readonly float RealHeight;

        internal StampTile(UnityEngine.Terrain terrain)
        {
            TerrainData data = terrain.terrainData;
            Terrain = terrain;
            Resolution = data.heightmapResolution;
            Position = terrain.transform.position;
            Size = data.size;
            WorldToLocal = terrain.transform.worldToLocalMatrix;
            RealHeight = data.heightmapScale.y * 2f;
        }

        internal Rect WorldRect => new Rect(Position.x, Position.z, Size.x, Size.z);
    }

    /// <summary>Maps tile positions to stamp UV and finds the tiles that a stamp changes.</summary>
    /// <remarks>
    /// All passes use the tile position, 0 to 1 over the terrain size (Shaders/TileGrid.hlsl), so heights, textures and
    /// placements of a stamp are at the same world position.
    /// </remarks>
    internal static class StampMapping
    {
        /// <summary>Metres for one unit of the noise UV.</summary>
        internal const float NoiseUnit = 1000f;

        /// <summary>Matrix from the tile position to stamp UV.</summary>
        internal static Matrix4x4 TileToStamp(in StampTile tile, Transform stamp)
        {
            Vector3 local = tile.WorldToLocal.MultiplyPoint3x4(stamp.position);
            Vector3 scale = stamp.lossyScale;
            Matrix4x4 turn = Matrix4x4.Rotate(Quaternion.AngleAxis(stamp.rotation.eulerAngles.y, Vector3.forward));
            return Matrix4x4.Translate(new Vector3(0.5f, 0.5f, 0f)) *
                Matrix4x4.Scale(new Vector3(1f / scale.x, 1f / scale.z, 0f)) * turn *
                Matrix4x4.Translate(new Vector3(-local.x, -local.z, 0f)) *
                Matrix4x4.Scale(new Vector3(tile.Size.x, tile.Size.z, 1f));
        }

        /// <summary>Matrix from the tile position to the UV of a world XZ rectangle.</summary>
        internal static Matrix4x4 TileToArea(in StampTile tile, Rect area)
        {
            return Matrix4x4.Translate(new Vector3(0.5f, 0.5f, 0f)) *
                Matrix4x4.Scale(new Vector3(1f / area.width, 1f / area.height, 0f)) *
                Matrix4x4.Translate(new Vector3(tile.Position.x - area.center.x, tile.Position.z - area.center.y, 0f)) *
                Matrix4x4.Scale(new Vector3(tile.Size.x, tile.Size.z, 1f));
        }

        /// <summary>
        /// Noise UV of a tile position: position * zw + xy. It is the world position in units of
        /// <see cref="NoiseUnit"/>, so the noise continues over tiles of all sizes.
        /// </summary>
        internal static Vector4 NoiseTransform(in StampTile tile)
        {
            return new Vector4(tile.Position.x, tile.Position.z, tile.Size.x, tile.Size.z) / NoiseUnit;
        }

        /// <summary>World XZ rectangle of a stamp.</summary>
        internal static Rect CullRect(Transform stamp)
        {
            Vector3 scale = stamp.lossyScale;
            Vector3 position = stamp.position;
            Quaternion yaw = Quaternion.Euler(0f, stamp.rotation.eulerAngles.y, 0f);
            Vector3 x = yaw * new Vector3(scale.x * 0.5f, 0f, 0f);
            Vector3 z = yaw * new Vector3(0f, 0f, scale.z * 0.5f);
            float halfX = Mathf.Abs(x.x) + Mathf.Abs(z.x);
            float halfZ = Mathf.Abs(x.z) + Mathf.Abs(z.z);
            return Rect.MinMaxRect(position.x - halfX, position.z - halfZ, position.x + halfX, position.z + halfZ);
        }

        /// <summary>Draws the box of a stamp in the Scene view. Gizmo methods call it.</summary>
        internal static void DrawBox(Transform stamp)
        {
            Vector3 scale = stamp.lossyScale;
            Gizmos.color = new Color(0.3f, 0.8f, 1f, 1f);
            Gizmos.matrix = Matrix4x4.TRS(stamp.position, Quaternion.Euler(0f, stamp.eulerAngles.y, 0f), Vector3.one);
            Gizmos.DrawWireCube(new Vector3(0f, scale.y * 0.5f, 0f), scale);
        }

        /// <summary>True when two rectangles overlap or touch (Bounds.Intersects rule).</summary>
        internal static bool Touches(Rect a, Rect b)
        {
            return a.xMin <= b.xMax && a.xMax >= b.xMin && a.yMin <= b.yMax && a.yMax >= b.yMin;
        }

        /// <summary>
        /// Overlap of two rectangles. Without an overlap it is an empty rectangle at the point of a that is nearest to
        /// the centre of b, so it touches at most one point.
        /// </summary>
        internal static Rect Intersect(Rect a, Rect b)
        {
            float xMin = Mathf.Max(a.xMin, b.xMin), yMin = Mathf.Max(a.yMin, b.yMin);
            float xMax = Mathf.Min(a.xMax, b.xMax), yMax = Mathf.Min(a.yMax, b.yMax);
            if (xMax < xMin || yMax < yMin)
            {
                return new Rect(Mathf.Clamp(b.center.x, a.xMin, a.xMax), Mathf.Clamp(b.center.y, a.yMin, a.yMax), 0f, 0f);
            }
            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }

        /// <summary>Rectangle of the heightmap samples that can contain stamp UV 0 to 1.</summary>
        internal static RectInt StampTexels(Matrix4x4 tileToStamp, int resolution)
        {
            // Invert the 2D affine part: stamp UV = A * tile position + t.
            float a = tileToStamp.m00, b = tileToStamp.m01, c = tileToStamp.m10, d = tileToStamp.m11;
            float determinant = a * d - b * c;
            if (Mathf.Abs(determinant) < 1e-20f) return new RectInt(0, 0, resolution, resolution);
            var translation = new Vector2(tileToStamp.m03, tileToStamp.m13);
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            for (int corner = 0; corner < 4; corner++)
            {
                Vector2 uv = new Vector2(corner & 1, corner >> 1) - translation;
                float x = (d * uv.x - b * uv.y) / determinant * (resolution - 1);
                float z = (a * uv.y - c * uv.x) / determinant * (resolution - 1);
                minX = Mathf.Min(minX, x);
                maxX = Mathf.Max(maxX, x);
                minZ = Mathf.Min(minZ, z);
                maxZ = Mathf.Max(maxZ, z);
            }
            // One sample of margin covers float error at the stamp edge.
            int x0 = Mathf.Clamp(Mathf.FloorToInt(minX) - 1, 0, resolution);
            int z0 = Mathf.Clamp(Mathf.FloorToInt(minZ) - 1, 0, resolution);
            int x1 = Mathf.Clamp(Mathf.CeilToInt(maxX) + 2, 0, resolution);
            int z1 = Mathf.Clamp(Mathf.CeilToInt(maxZ) + 2, 0, resolution);
            return new RectInt(x0, z0, x1 - x0, z1 - z0);
        }
    }
}
