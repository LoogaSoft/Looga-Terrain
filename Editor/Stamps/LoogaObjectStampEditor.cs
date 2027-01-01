using System.Collections.Generic;
using LoogaSoft.Terrain.Geology;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Warns when the placement of an object stamp can show the inside of an open mesh. A prototype is a problem when
    /// its prefab has a main opening and the rotation and slope ranges can turn that opening out of the ground.
    /// </summary>
    [CustomEditor(typeof(LoogaObjectStamp))]
    [CanEditMultipleObjects]
    internal sealed class LoogaObjectStampEditor : LoogaPlacementModifierEditor
    {
        private readonly List<string> _exposed = new();

        protected override bool IsShown(string name)
        {
            return name switch
            {
                // DrawSetting draws the surface with the spawning settings, before the filters.
                "_surface" => false,
                "_fieldRadiusScale" => Has("_fieldSource", source => source.intValue != (int)PlacementFieldSource.None),
                "_pruningScale" or "_pruneSelfOnly" =>
                    Has("_pruning", pruning => pruning.intValue != (int)PlacementPruning.None),
                "_raiseWidth" or "_raiseRadius" or "_raiseLift" => IsAboveZero("_raiseHeight"),
                _ => base.IsShown(name)
            };
        }

        protected override void DrawSetting(string name)
        {
            base.DrawSetting(name);
            if (name == "_weight")
            {
                base.DrawSetting("_surface");
            }
        }

        protected override void DrawBeforeProperties()
        {
            base.DrawBeforeProperties();
            var stamp = (LoogaObjectStamp)target;
            if (stamp && stamp.FieldSource != PlacementFieldSource.None &&
                TerrainFieldMaps.UsesPlacements(stamp.FieldFilter, stamp.FieldFilter2))
            {
                EditorGUILayout.HelpBox("This stamp is a placement field source, so its Canopy, Object Foot Distance " +
                    "and Undergrowth filters have no effect.", MessageType.Warning);
            }
            if (stamp && stamp.Surface == PlacementSurface.Water && !stamp.WaterFilter.Enabled)
            {
                EditorGUILayout.HelpBox("The Water surface needs a Water Filter with an area and an enabled range. Without " +
                    "it the placements stand on the ground.", MessageType.Warning);
            }
            ObjectStampOpenings.FindExposedPrefabs(stamp, _exposed);
            if (_exposed.Count == 0) return;
            EditorGUILayout.HelpBox("The rotation of these prefabs can show the inside of an open mesh: " +
                string.Join(", ", _exposed) + ". Select the prefabs and use Assets > Looga > Close Open Rock Meshes, " +
                "or keep the copies upright.", MessageType.Warning);
        }
    }

    /// <summary>Checks the prototypes of an object stamp against the openings of their meshes.</summary>
    public static class ObjectStampOpenings
    {
        // Slope that slope alignment can follow when the stamp has no slope filter, in degrees.
        private const float UnfilteredSlope = 45f;

        /// <summary>Adds the names of the prefabs whose placement can show an opening of their meshes.</summary>
        public static void FindExposedPrefabs(LoogaObjectStamp stamp, List<string> names)
        {
            names.Clear();
            if (!stamp) return;
            StampRangeFilter slope = stamp.SlopeFilter;
            float maxSlope = slope.Enabled ? slope.Range.y + slope.Smoothness.y : UnfilteredSlope;
            foreach (ObjectPrototype prototype in stamp.Prototypes)
            {
                if (prototype == null || !prototype.Enabled || !prototype.Prefab) continue;
                if (names.Contains(prototype.Prefab.name)) continue;
                float tilt = Mathf.Max(MaxAbs(prototype.RotationX), MaxAbs(prototype.RotationZ)) +
                    (prototype.LayOnGround ? 1f : prototype.SlopeAlignment) * maxSlope;
                foreach (MeshFilter filter in prototype.Prefab.GetComponentsInChildren<MeshFilter>(true))
                {
                    // Collider proxies and other meshes without an enabled renderer are not visible.
                    if (!filter.TryGetComponent(out MeshRenderer renderer) || !renderer.enabled) continue;
                    if (!RockMeshOpenings.CanShowOpening(filter.sharedMesh, tilt)) continue;
                    names.Add(prototype.Prefab.name);
                    break;
                }
            }
        }

        private static float MaxAbs(Vector2 range)
        {
            return Mathf.Max(Mathf.Abs(range.x), Mathf.Abs(range.y));
        }
    }
}
