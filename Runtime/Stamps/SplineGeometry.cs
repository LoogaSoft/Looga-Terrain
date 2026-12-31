using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>World-space Bézier control points of one spline curve, in the layout of the distance shader.</summary>
    internal struct WorldCurve
    {
        internal Vector3 P0;
        internal Vector3 P1;
        internal Vector3 P2;
        internal Vector3 P3;

        internal const int Stride = 48;
    }

    /// <summary>Spline helpers shared by spline areas and spline paths.</summary>
    internal static class SplineGeometry
    {
        /// <summary>
        /// Gets the world-space curves of one spline. An open spline also gets a last curve of zero length at its last
        /// knot, as Unity GetCurve gives one, so the end has a round cap.
        /// </summary>
        internal static void GetWorldCurves(Spline spline, Matrix4x4 localToWorld, List<WorldCurve> curves)
        {
            curves.Clear();
            for (int i = 0; i < spline.Count; i++)
            {
                BezierCurve curve = spline.GetCurve(i);
                // Unity bends the last curve of an open spline by the out handle of the last knot and the in handle of the
                // first knot, so it loops past the end. A road end with a 32 m handle got road paint 13 m past the road.
                // The curve is a point at the last knot.
                if (!spline.Closed && i == spline.Count - 1)
                {
                    Vector3 end = localToWorld.MultiplyPoint(curve.P0);
                    curves.Add(new WorldCurve { P0 = end, P1 = end, P2 = end, P3 = end });
                    continue;
                }
                curves.Add(new WorldCurve
                {
                    P0 = localToWorld.MultiplyPoint(curve.P0),
                    P1 = localToWorld.MultiplyPoint(curve.P1),
                    P2 = localToWorld.MultiplyPoint(curve.P2),
                    P3 = localToWorld.MultiplyPoint(curve.P3)
                });
            }
        }

        /// <summary>The rectangle around two rectangles. Null counts as nothing.</summary>
        internal static Rect Union(Rect? a, Rect b)
        {
            if (!a.HasValue) return b;
            Rect first = a.Value;
            return Rect.MinMaxRect(Mathf.Min(first.xMin, b.xMin), Mathf.Min(first.yMin, b.yMin),
                Mathf.Max(first.xMax, b.xMax), Mathf.Max(first.yMax, b.yMax));
        }

        /// <summary>World XZ rectangle around all splines of a container, with the padding on each side.</summary>
        internal static Rect CullRect(SplineContainer container, float padding)
        {
            if (!container || container.Splines.Count == 0)
            {
                return new Rect(-1e9f, -1e9f, 0f, 0f);
            }
            Matrix4x4 localToWorld = container.transform.localToWorldMatrix;
            IReadOnlyList<Spline> splines = container.Splines;
            Bounds bounds = splines[0].GetBounds((float4x4)localToWorld);
            for (int i = 1; i < splines.Count; i++)
            {
                bounds.Encapsulate(splines[i].GetBounds((float4x4)localToWorld));
            }
            return Rect.MinMaxRect(bounds.min.x - padding, bounds.min.z - padding, bounds.max.x + padding,
                bounds.max.z + padding);
        }
    }
}
