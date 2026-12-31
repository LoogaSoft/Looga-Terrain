using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LoogaSoft.Terrain.Geology;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Supplies the falloff mask of a stamp: a texture, limited by spline areas. Inside a protected area the stamp has no
    /// effect, except inside an open area. A baked mask, for example from an erosion tool, can then follow outlines that
    /// change later.
    /// </summary>
    /// <remarks>
    /// Editor only. The result is not saved. It builds again when an area or a setting changes.
    /// </remarks>
    [ExecuteAlways]
    [AddComponentMenu("Looga/Stamps/Area Mask")]
    [RequireComponent(typeof(LoogaStampTextureSource))]
    [DisallowMultipleComponent]
    public sealed class LoogaAreaMask : MonoBehaviour
#if UNITY_EDITOR
        , ILiveWork
#endif
    {
        [Tooltip("Mask over the stamp box. It takes the place of the falloff texture of the stamp.")]
        [SerializeField] private Texture2D _mask;
        [Tooltip("The stamp has no effect inside these closed spline areas.")]
        [SerializeField] private List<LoogaSplineArea> _protectedAreas = new();
#pragma warning disable 0414 // Only the editor reads them.
        [Tooltip("Distance inside a protected area over which the stamp fades out, in meters.")]
        [SerializeField, Min(0f)] private float _protectedFade = 60f;
        [Tooltip("The protection has no effect inside these closed spline areas.")]
        [SerializeField] private List<LoogaSplineArea> _openAreas = new();
        [Tooltip("Distance inside an open area over which the stamp fades in, in meters.")]
        [SerializeField, Min(0f)] private float _openFade = 12f;
        [Tooltip("Size of a texel of the area weights, in meters.")]
        [SerializeField, Range(0.5f, 8f)] private float _texelSize = 2f;
#pragma warning restore 0414

#if UNITY_EDITOR
        // Seconds between two checks of the areas.
        private const double CheckInterval = 1.0;
        private const int CurveSteps = 8;

        private StampMask _result;
        // Survives a script reload with the private fields, so an unchanged mask updates no terrain.
        private Hash128 _resultKey;
        private Hash128 _key;
        private Task<byte[]> _task;
        private double _nextCheck;

        string ILiveWork.WorkName => LiveWork.AreaMasks;

        // A failed mask has no work until its settings change.
        bool ILiveWork.HasPendingWork => _task != null || _mask && !_result && _nextCheck < double.MaxValue;

        #region Built-in
        private void OnEnable()
        {
            if (Application.isPlaying) return;
            // A second OnEnable without OnDisable must not add a second Tick, which OnDisable would leave behind.
            UnityEditor.EditorApplication.update -= Tick;
            UnityEditor.EditorApplication.update += Tick;
            LiveWork.Add(this);
        }

        private void OnDisable()
        {
            UnityEditor.EditorApplication.update -= Tick;
            LiveWork.Remove(this);
            // The worker uses no Unity objects. Its result is not used.
            _task = null;
            _nextCheck = 0;
        }

        private void OnDestroy()
        {
            if (_result && !Application.isPlaying) DestroyImmediate(_result);
        }

        private void OnValidate()
        {
            _nextCheck = 0;
        }
        #endregion

        private void Tick()
        {
            // A scene close can destroy the mask without OnDisable for every subscription.
            if (!this)
            {
                UnityEditor.EditorApplication.update -= Tick;
                return;
            }
            if (_task != null)
            {
                if (_task.IsCompleted) Finish();
                return;
            }
            if (!_mask || UnityEditor.EditorApplication.timeSinceStartup < _nextCheck) return;
            _nextCheck = UnityEditor.EditorApplication.timeSinceStartup + CheckInterval;

            // The key comes from the area curves: the outlines are built only for a new key (each build allocates).
            Hash128 key = Key();
            var source = GetComponent<LoogaStampTextureSource>();
            if (key == _resultKey && _result && source.FalloffSource == _result) return;

            _key = key;
            Vector2[][] protectedLines = Lines(_protectedAreas);
            Vector2[][] openLines = Lines(_openAreas);
            byte[] texels = ReadMask(out int width, out int height);
            Rect box = Box();
            float protectedFade = _protectedFade;
            float openFade = _openFade;
            float texel = _texelSize;
            _task = Task.Run(() =>
            {
                Apply(texels, width, height, box, protectedLines, protectedFade, openLines, openFade, texel);
                return texels;
            });
        }

        private void Finish()
        {
            Task<byte[]> task = _task;
            _task = null;
            if (task.IsFaulted)
            {
                // The next check starts only after a change.
                _nextCheck = double.MaxValue;
                Debug.LogException(task.Exception, this);
                return;
            }
            if (_result) DestroyImmediate(_result);
            _result = StampMask.Create(_mask.name + " (areas)", _mask.width, _mask.height, GraphicsFormat.R8_UNorm);
            _result.Pixels.CopyFrom(task.Result);
            _resultKey = _key;
            GetComponent<LoogaStampTextureSource>().SetFalloffMask(_result);
        }

        private Rect Box()
        {
            Vector3 center = transform.position;
            Vector3 size = transform.lossyScale;
            return new Rect(center.x - size.x * 0.5f, center.z - size.z * 0.5f, size.x, size.z);
        }

        private Hash128 Key()
        {
            var key = new Hash128();
            Hash128 mask = _mask.imageContentsHash;
            key.Append(ref mask);
            Rect box = Box();
            key.Append(ref box);
            key.Append(_protectedFade);
            key.Append(_openFade);
            key.Append(_texelSize);
            // The end of the protected areas: the count of their outlines.
            key.Append(AppendAreas(ref key, _protectedAreas));
            AppendAreas(ref key, _openAreas);
            return key;
        }

        // The curves of the outlines that Lines builds, without the outlines. Returns the outline count.
        private static int AppendAreas(ref Hash128 key, List<LoogaSplineArea> areas)
        {
            int outlines = 0;
            foreach (LoogaSplineArea area in areas)
            {
                if (!area || !area.isActiveAndEnabled) continue;
                area.GetOutlines(Containers);
                foreach (SplineContainer container in Containers)
                {
                    // An index loop: a foreach over the IReadOnlyList allocates its enumerator.
                    IReadOnlyList<Spline> splines = container.Splines;
                    for (int index = 0; index < splines.Count; index++)
                    {
                        Spline spline = splines[index];
                        if (!spline.Closed || spline.Count < 3) continue;
                        SplineGeometry.GetWorldCurves(spline, container.transform.localToWorldMatrix, Curves);
                        for (int curve = 0; curve < Curves.Count; curve++)
                        {
                            WorldCurve value = Curves[curve];
                            key.Append(ref value);
                        }
                        key.Append(Curves.Count);
                        outlines++;
                    }
                }
            }
            return outlines;
        }

        // The curves of one spline (editor main thread).
        private static readonly List<WorldCurve> Curves = new();
        private static readonly List<SplineContainer> Containers = new();

        // The outlines of the areas as closed polylines.
        private static Vector2[][] Lines(List<LoogaSplineArea> areas)
        {
            var lines = new List<Vector2[]>();
            List<WorldCurve> curves = Curves;
            foreach (LoogaSplineArea area in areas)
            {
                if (!area || !area.isActiveAndEnabled) continue;
                area.GetOutlines(Containers);
                foreach (SplineContainer container in Containers)
                {
                    foreach (Spline spline in container.Splines)
                    {
                        if (!spline.Closed || spline.Count < 3) continue;
                        SplineGeometry.GetWorldCurves(spline, container.transform.localToWorldMatrix, curves);
                        var line = new Vector2[curves.Count * CurveSteps];
                        for (int curve = 0; curve < curves.Count; curve++)
                        {
                            for (int step = 0; step < CurveSteps; step++)
                            {
                                line[curve * CurveSteps + step] = Evaluate(curves[curve], step / (float)CurveSteps);
                            }
                        }
                        lines.Add(line);
                    }
                }
            }
            return lines.ToArray();
        }

        private static Vector2 Evaluate(WorldCurve curve, float t)
        {
            float s = 1f - t;
            Vector3 point = s * s * s * curve.P0 + 3f * s * s * t * curve.P1 + 3f * s * t * t * curve.P2 +
                t * t * t * curve.P3;
            return new Vector2(point.x, point.z);
        }

        // The mask can be without a CPU copy, so the GPU copy is read.
        private byte[] ReadMask(out int width, out int height)
        {
            width = _mask.width;
            height = _mask.height;
            RenderTexture target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.R8,
                RenderTextureReadWrite.Linear);
            RenderTexture previous = RenderTexture.active;
            Graphics.Blit(_mask, target);
            RenderTexture.active = target;
            var copy = new Texture2D(width, height, TextureFormat.R8, false, true);
            copy.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            byte[] texels = copy.GetPixelData<byte>(0).ToArray();
            DestroyImmediate(copy);
            return texels;
        }

        #region Worker
        private static void Apply(byte[] texels, int width, int height, Rect box, Vector2[][] protectedLines,
            float protectedFade, Vector2[][] openLines, float openFade, float texelSize)
        {
            int columns = Mathf.Max(2, Mathf.CeilToInt(box.width / texelSize));
            int rows = Mathf.Max(2, Mathf.CeilToInt(box.height / texelSize));
            float[] weights = Weights(protectedLines, protectedFade, box, columns, rows);
            float[] open = Weights(openLines, openFade, box, columns, rows);
            for (int index = 0; index < weights.Length; index++)
            {
                weights[index] = 1f - weights[index] * (1f - open[index]);
            }
            for (int y = 0; y < height; y++)
            {
                float row = Mathf.Clamp((y + 0.5f) / height * rows - 0.5f, 0f, rows - 1.001f);
                for (int x = 0; x < width; x++)
                {
                    byte value = texels[x + y * width];
                    if (value == 0) continue;
                    float column = Mathf.Clamp((x + 0.5f) / width * columns - 0.5f, 0f, columns - 1.001f);
                    int cell = (int)column + (int)row * columns;
                    float u = column - (int)column;
                    float v = row - (int)row;
                    float weight = Mathf.Lerp(Mathf.Lerp(weights[cell], weights[cell + 1], u),
                        Mathf.Lerp(weights[cell + columns], weights[cell + columns + 1], u), v);
                    texels[x + y * width] = (byte)(value * weight + 0.5f);
                }
            }
        }

        // 1 inside the outlines, 0 outside, with a fade inside each outline.
        private static float[] Weights(Vector2[][] lines, float fade, Rect box, int columns, int rows)
        {
            var weights = new float[columns * rows];
            var distances = new float[columns * rows];
            var cell = new Vector2(box.width / columns, box.height / rows);
            var crossings = new List<float>();
            foreach (Vector2[] line in lines)
            {
                Array.Fill(distances, fade);
                AddDistances(distances, line, fade, box, cell, columns, rows);
                for (int y = 0; y < rows; y++)
                {
                    FindCrossings(line, box.yMin + (y + 0.5f) * cell.y, crossings);
                    for (int pair = 0; pair + 1 < crossings.Count; pair += 2)
                    {
                        int first = Mathf.Max(0, Mathf.CeilToInt((crossings[pair] - box.xMin) / cell.x - 0.5f));
                        int last = Mathf.Min(columns - 1,
                            Mathf.FloorToInt((crossings[pair + 1] - box.xMin) / cell.x - 0.5f));
                        for (int x = first; x <= last; x++)
                        {
                            int index = x + y * columns;
                            float weight = fade > 0f ? distances[index] / fade : 1f;
                            weights[index] = Mathf.Max(weights[index], weight);
                        }
                    }
                }
            }
            return weights;
        }

        private static void FindCrossings(Vector2[] line, float z, List<float> crossings)
        {
            crossings.Clear();
            for (int index = 0; index < line.Length; index++)
            {
                Vector2 a = line[index];
                Vector2 b = line[(index + 1) % line.Length];
                if (a.y > z == b.y > z) continue;
                crossings.Add(a.x + (z - a.y) / (b.y - a.y) * (b.x - a.x));
            }
            crossings.Sort();
        }

        private static void AddDistances(float[] distances, Vector2[] line, float reach, Rect box, Vector2 cell,
            int columns, int rows)
        {
            for (int index = 0; index < line.Length; index++)
            {
                Vector2 a = line[index];
                Vector2 b = line[(index + 1) % line.Length];
                int x0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(a.x, b.x) - reach - box.xMin) / cell.x));
                int x1 = Mathf.Min(columns - 1, Mathf.CeilToInt((Mathf.Max(a.x, b.x) + reach - box.xMin) / cell.x));
                int y0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(a.y, b.y) - reach - box.yMin) / cell.y));
                int y1 = Mathf.Min(rows - 1, Mathf.CeilToInt((Mathf.Max(a.y, b.y) + reach - box.yMin) / cell.y));
                Vector2 side = b - a;
                float square = Mathf.Max(1e-6f, side.sqrMagnitude);
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        var point = new Vector2(box.xMin + (x + 0.5f) * cell.x, box.yMin + (y + 0.5f) * cell.y);
                        float t = Mathf.Clamp01(Vector2.Dot(point - a, side) / square);
                        float distance = (point - a - side * t).magnitude;
                        int texel = x + y * columns;
                        if (distance < distances[texel]) distances[texel] = distance;
                    }
                }
            }
        }
        #endregion
#endif
    }
}
