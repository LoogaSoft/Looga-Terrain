using UnityEngine;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// Gives a direction to spline samples that have no tangent.
    /// </summary>
    internal static class SplineTangents
    {
        private const float SmallestSquareLength = 1e-4f;

        /// <summary>
        /// The spline has no tangent at a knot without handles. Such a sample gets the unit direction between its
        /// neighbours. The other tangents do not change.
        /// </summary>
        public static void FillMissing(Vector3[] points, Vector3[] tangents, int first, int last)
        {
            for (int index = first; index <= last; index++)
            {
                if (tangents[index].sqrMagnitude > SmallestSquareLength) continue;
                tangents[index] = (points[Mathf.Min(index + 1, last)] - points[Mathf.Max(index - 1, first)]).normalized;
            }
        }
    }
}
