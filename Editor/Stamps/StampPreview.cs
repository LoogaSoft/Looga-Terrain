using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Draws the previews of the stamp inspectors: falloff, noise, filters and height. White is full weight and black is no
    /// weight. The shader draws directly into the inspector, so a preview needs no texture of its own. A click on a falloff or
    /// on a noise shows it on the ground (<see cref="StampFlash"/>).
    /// </summary>
    internal static class StampPreview
    {
        // Values must agree with StampPreview.shader.
        private enum Mode
        {
            Falloff = 0,
            Edge = 1,
            Noise = 2,
            WeightNoise = 3,
            Range = 4,
            Height = 5,
            Variation = 6,
            Hardness = 7
        }

        private const string ShaderPath = "Packages/com.loogasoft.loogaterrain/Editor/Stamps/StampPreview.shader";
        /// <summary>Width of the preview of one noise level in points.</summary>
        internal const float LevelSize = 104f;

        private const float SquareSize = 128f;
        private const float StripHeight = 36f;
        private const float LayerSize = 64f;
        private const float LeastSide = 16f;
        // Noise cells across a noise preview, and up a filter preview.
        private const float NoiseCells = 8f;
        private const float StripNoiseCells = 3f;
        private const float TextureTiles = 2f;
        private const float MostMetres = 20000f;
        // A filter limit past this value means no limit.
        private const float OpenLimit = 10000f;
        private const int PerlinPixels = 96;
        private static readonly Color EdgeColor = new Color(1f, 0.55f, 0.15f);

        private static readonly int ModeId = Shader.PropertyToID("_PreviewMode");
        private static readonly int PixelsId = Shader.PropertyToID("_PreviewPixels");
        private static readonly int OriginId = Shader.PropertyToID("_PreviewOrigin");
        private static readonly int RightId = Shader.PropertyToID("_PreviewRight");
        private static readonly int UpId = Shader.PropertyToID("_PreviewUp");
        private static readonly int SpanId = Shader.PropertyToID("_PreviewSpan");
        private static readonly int RangeId = Shader.PropertyToID("_PreviewRange");
        private static readonly int SmoothnessId = Shader.PropertyToID("_PreviewSmoothness");
        private static readonly int HeightId = Shader.PropertyToID("_PreviewHeight");
        private static readonly int PowerId = Shader.PropertyToID("_PreviewPower");
        private static readonly int TiltId = Shader.PropertyToID("_PreviewTilt");
        private static readonly int SinkId = Shader.PropertyToID("_PreviewSink");
        private static readonly int SizeId = Shader.PropertyToID("_PreviewSize");
        private static readonly int ContrastId = Shader.PropertyToID("_PreviewContrast");
        private static readonly int SeedId = Shader.PropertyToID("_PreviewSeed");
        private static readonly int WorldHeightId = Shader.PropertyToID("_PreviewWorldHeight");
        // Uniforms of StampFalloff.hlsl and StampFilters.hlsl.
        private static readonly int FalloffShapeId = Shader.PropertyToID("_FalloffShape");
        private static readonly int FalloffRangeId = Shader.PropertyToID("_FalloffRange");
        private static readonly int FalloffEasingId = Shader.PropertyToID("_FalloffEasing");
        private static readonly int FalloffTextureId = Shader.PropertyToID("_FalloffTexture");
        private static readonly int FalloffTextureChannelId = Shader.PropertyToID("_FalloffTextureChannel");
        private static readonly int FalloffTextureParamsId = Shader.PropertyToID("_FalloffTextureParams");
        private static readonly int FalloffTextureTransformId = Shader.PropertyToID("_FalloffTextureTransform");
        private static readonly int ClampFalloffTextureId = Shader.PropertyToID("_ClampFalloffTexture");
        private static readonly int BreakTextureRepeatId = Shader.PropertyToID("_BreakTextureRepeat");
        private static readonly int AreaRangeId = Shader.PropertyToID("_AreaRange");
        private static readonly int AreaBoostId = Shader.PropertyToID("_AreaBoost");
        private static readonly int AreaSideId = Shader.PropertyToID("_AreaSide");
        private static readonly int UsePaintedAreaId = Shader.PropertyToID("_UsePaintedArea");
        private static readonly int PaintedAreaId = Shader.PropertyToID("_PaintedArea");
        private static readonly int PaintedAreaWorldToLocalId = Shader.PropertyToID("_PaintedAreaWorldToLocal");
        private static readonly int TileToStampId = Shader.PropertyToID("_TileToStamp");
        private static readonly int TerrainSizeId = Shader.PropertyToID("_TerrainSizeXZ");
        private static readonly int NoiseTransformId = Shader.PropertyToID("_NoiseTransform");
        private static readonly int SampleStepId = Shader.PropertyToID("_SampleStep");
        private static readonly int WeightId = Shader.PropertyToID("_Weight");
        private static readonly int NoiseCountId = Shader.PropertyToID("_NoiseLevelCount");
        private static readonly int NoiseSpaceId = Shader.PropertyToID("_NoiseSpace");
        private static readonly int NoiseLevelsId = Shader.PropertyToID("_NoiseLevels");
        private static readonly WeightNoiseIds[] WeightNoises =
        {
            new WeightNoiseIds("_WeightNoise"), new WeightNoiseIds("_Weight2Noise"), new WeightNoiseIds("_Weight3Noise"),
            new WeightNoiseIds("_Weight4Noise")
        };

        // The levels of the noise that the preview shows.
        private static readonly Vector4[] Levels = new Vector4[StampNoise.MostLevels];

        private static readonly List<LoogaStampPlace> Places = new();
        private static Material _material;
        private static Texture2D _perlin;
        private static Vector3 _perlinKey;
        private static GUIStyle _captionStyle;
        private static readonly GUIContent ClickHint = new("", "Click to show this on the ground for a few seconds.");

        private static GUIStyle CaptionStyle => _captionStyle ??= new GUIStyle(EditorStyles.miniLabel)
        {
            wordWrap = true, alignment = TextAnchor.UpperLeft, padding = EditorStyles.label.padding
        };

        static StampPreview()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Release;
        }

        private readonly struct WeightNoiseIds
        {
            internal readonly int Type;
            internal readonly int Space;
            internal readonly int Params;
            internal readonly int Texture;
            internal readonly int ScaleOffset;
            internal readonly int Channel;
            internal readonly int Operation;

            internal WeightNoiseIds(string prefix)
            {
                Type = Shader.PropertyToID(prefix + "Type");
                Space = Shader.PropertyToID(prefix + "Space");
                Params = Shader.PropertyToID(prefix + "Params");
                Texture = Shader.PropertyToID(prefix + "Texture");
                ScaleOffset = Shader.PropertyToID(prefix + "ScaleOffset");
                Channel = Shader.PropertyToID(prefix + "Channel");
                Operation = Shader.PropertyToID(prefix + "Operation");
            }
        }

        // A square on the ground, seen from above.
        private readonly struct Area
        {
            internal readonly Vector2 Origin;
            internal readonly Vector2 Right;
            internal readonly Vector2 Up;

            internal Area(Vector2 origin, Vector2 right, Vector2 up)
            {
                Origin = origin;
                Right = right;
                Up = up;
            }

            internal Vector2 Size => new Vector2(Mathf.Max(0.01f, Right.magnitude), Mathf.Max(0.01f, Up.magnitude));

            internal static Area Of(Transform transform)
            {
                Quaternion yaw = Quaternion.Euler(0f, transform.rotation.eulerAngles.y, 0f);
                Vector3 right = yaw * new Vector3(transform.lossyScale.x, 0f, 0f);
                Vector3 up = yaw * new Vector3(0f, 0f, transform.lossyScale.z);
                Vector3 origin = transform.position - 0.5f * (right + up);
                return new Area(new Vector2(origin.x, origin.z), new Vector2(right.x, right.z), new Vector2(up.x, up.z));
            }

            internal static Area Around(Transform transform, float metres)
            {
                var centre = new Vector2(transform.position.x, transform.position.z);
                return new Area(centre - 0.5f * metres * Vector2.one, new Vector2(metres, 0f), new Vector2(0f, metres));
            }
        }

        #region Falloff
        /// <summary>
        /// Shows the weight across the stamp. For a spline area or a water area it shows the weight across the edge of the
        /// area, because these areas are too large and too thin for a small map.
        /// </summary>
        internal static void DrawFalloff(Component stamp, SerializedProperty falloff, bool clampTexture, bool breakRepeat)
        {
            var shape = (FalloffShape)falloff.FindPropertyRelative("_shape").intValue;
            if (shape == FalloffShape.SplineArea || shape == FalloffShape.WaterArea)
            {
                DrawEdge(stamp, falloff, shape);
                return;
            }

            var painted = falloff.FindPropertyRelative("_paintedArea").objectReferenceValue as LoogaPaintedArea;
            if (shape == FalloffShape.Global && !painted) return;

            LoogaStampPlace place = FirstPlace(stamp);
            Area area = Area.Of(shape == FalloffShape.Global ? painted.transform : place ? place.transform : stamp.transform);
            Vector2 size = area.Size;
            if (!Begin(Square(size), Metres(size.x) + " × " + Metres(size.y), Mode.Falloff, area, out Rect rect))
            {
                ShowFalloffOnClick(stamp, rect);
                return;
            }


            SetFalloff(stamp, place, falloff, shape, size);
            _material.SetInteger(ClampFalloffTextureId, clampTexture ? 1 : 0);
            _material.SetInteger(BreakTextureRepeatId, breakRepeat ? 1 : 0);
            End(rect);
            DrawClickHint(rect);
        }

        private static void ShowFalloffOnClick(Component stamp, Rect rect)
        {
            if (!TakeClick(rect)) return;
            StampFlash.ShowFalloff(stamp);
        }

        private static void DrawEdge(Component stamp, SerializedProperty falloff, FalloffShape shape)
        {
            bool isSpline = shape == FalloffShape.SplineArea;
            string prefix = isSpline ? "_splineArea" : "_waterArea";
            float range = Float(falloff, prefix + "Range");
            float boost = Float(falloff, prefix + "Boost");
            int side = !isSpline ? 0 : falloff.FindPropertyRelative("_splineAreaEdge").boolValue ? 2
                : falloff.FindPropertyRelative("_splineAreaOutside").boolValue ? 1 : 0;
            float full = side == 1 ? boost + range : boost - range;
            float low = Mathf.Min(0f, boost, full);
            float high = Mathf.Max(0f, boost, full);
            if (side == 2)
            {
                high = Mathf.Max(Mathf.Abs(low), high);
                low = -high;
            }
            float margin = Mathf.Max(0.25f * (high - low), 0.5f);
            low -= margin;
            high += margin;

            Vector2 pixels = Strip();
            var centre = new Vector2(stamp.transform.position.x, stamp.transform.position.z);
            float metres = high - low;
            var area = new Area(centre, new Vector2(metres, 0f), new Vector2(0f, metres * pixels.y / pixels.x));
            if (!Begin(pixels, Metres(-low) + " inside to\n" + Metres(high) + " outside", Mode.Edge, area, out Rect rect))
            {
                ShowFalloffOnClick(stamp, rect);
                return;
            }

            SetFalloff(stamp, null, falloff, shape, area.Size);
            _material.SetFloat(AreaRangeId, range);
            _material.SetFloat(AreaBoostId, boost);
            _material.SetInteger(AreaSideId, side);
            _material.SetVector(SpanId, new Vector2(low, high));
            End(rect);
            EditorGUI.DrawRect(new Rect(rect.x + rect.width * -low / metres, rect.y, 2f, rect.height), EdgeColor);
            DrawClickHint(rect);
        }

        private static void SetFalloff(Component stamp, LoogaStampPlace place, SerializedProperty falloff, FalloffShape shape,
            Vector2 size)
        {
            _material.SetInteger(FalloffShapeId, (int)shape);
            _material.SetVector(FalloffRangeId, falloff.FindPropertyRelative("_range").vector2Value);
            _material.SetInteger(FalloffEasingId, falloff.FindPropertyRelative("_easing").intValue);
            _material.SetMatrix(TileToStampId, Matrix4x4.identity);
            _material.SetVector(TerrainSizeId, size);

            Texture texture = null;
            if (shape == FalloffShape.Texture)
            {
                texture = place && place.HasFalloffTexture ? place.FalloffTexture
                    : stamp.TryGetComponent(out LoogaStampTextureSource source) && source.isActiveAndEnabled && source.FalloffTexture
                        ? source.FalloffTexture
                        : falloff.FindPropertyRelative("_texture").objectReferenceValue as Texture;
            }
            _material.SetTexture(FalloffTextureId, texture ? texture : Texture2D.whiteTexture);
            _material.SetVector(FalloffTextureChannelId, Channel(falloff.FindPropertyRelative("_textureChannel").intValue));
            _material.SetVector(FalloffTextureParamsId, falloff.FindPropertyRelative("_textureAmplitudeBalance").vector2Value);
            Vector2 offset = falloff.FindPropertyRelative("_textureOffset").vector2Value;
            _material.SetVector(FalloffTextureTransformId,
                new Vector4(Float(falloff, "_textureRotation"), Float(falloff, "_textureScale"), offset.x, offset.y));

            var painted = falloff.FindPropertyRelative("_paintedArea").objectReferenceValue as LoogaPaintedArea;
            if (place && place.PaintedArea)
            {
                painted = place.PaintedArea;
            }
            _material.SetInteger(UsePaintedAreaId, painted ? 1 : 0);
            _material.SetTexture(PaintedAreaId, painted ? painted.GetTexture() : Texture2D.whiteTexture);
            _material.SetMatrix(PaintedAreaWorldToLocalId, painted ? painted.transform.worldToLocalMatrix : Matrix4x4.identity);
            _material.SetInteger(NoiseSpaceId, falloff.FindPropertyRelative("_noiseSpace").intValue);
            var noiseType = (StampNoiseType)falloff.FindPropertyRelative("_noiseType").intValue;
            SetNoise(CollectLevels(noiseType, FalloffNoiseParameters(falloff), falloff.FindPropertyRelative("_moreNoiseLevels")));
        }
        #endregion

        #region Noise
        /// <summary>Shows one noise level that adds to a value.</summary>
        internal static void DrawNoiseLevel(Component stamp, SerializedProperty level, string unit)
        {
            DrawNoise(stamp, CollectLevels(TypeOf(level), NoiseParameters(level), null), unit, false, true);
        }

        /// <summary>Shows the first level of the noise that moves the edge of a falloff.</summary>
        internal static void DrawEdgeNoise(Component stamp, SerializedProperty falloff)
        {
            var type = (StampNoiseType)falloff.FindPropertyRelative("_noiseType").intValue;
            DrawNoise(stamp, CollectLevels(type, FalloffNoiseParameters(falloff), null), " m", IsEdgeInStampSpace(falloff), true);
        }

        /// <summary>Shows another level of the noise that moves the edge of a falloff.</summary>
        internal static void DrawEdgeNoiseLevel(Component stamp, SerializedProperty falloff, SerializedProperty level)
        {
            DrawNoise(stamp, CollectLevels(TypeOf(level), NoiseParameters(level), null), " m", IsEdgeInStampSpace(falloff), true);
        }

        /// <summary>Shows noise with one level that adds to a value.</summary>
        /// <param name="parameters">Frequency, amplitude, offset and balance.</param>
        internal static void DrawNoise(Component stamp, Vector4 parameters, string unit)
        {
            DrawNoise(stamp, CollectLevels(StampNoiseType.Fbm, parameters, null), unit, false, false);
        }

        /// <summary>Shows the sum of the levels of a noise that adds to a value.</summary>
        internal static void DrawNoise(Component stamp, SerializedProperty noise, string unit)
        {
            DrawNoise(stamp, CollectLevels(noise), unit, false, false);
        }

        // Draws the first levels of the Levels array.
        private static void DrawNoise(Component stamp, int count, string unit, bool isStampSpace, bool isLevel)
        {
            Vector2 span = Vector2.zero;
            for (int level = 0; level < count; level++)
            {
                Vector4 parameters = Levels[level];
                float middle = -parameters.w * parameters.y;
                float half = 0.5f * Mathf.Abs(parameters.y);
                span += new Vector2(middle - half, middle + half);
            }
            float metres = NoiseMetres(LowestFrequency(count), NoiseCells);
            // In stamp space, one noise unit is the whole stamp.
            Area area = isStampSpace
                ? new Area(Vector2.zero, new Vector2(StampMapping.NoiseUnit, 0f), new Vector2(0f, StampMapping.NoiseUnit))
                : Area.Around(stamp.transform, metres);
            string caption = (isStampSpace ? "Whole stamp" : Metres(metres) + " across") + "\n" + span.x.ToString("0.##") +
                " to " + span.y.ToString("0.##") + unit;
            if (count > 1)
            {
                caption += "\nAll levels";
            }
            if (!Begin(Square(Vector2.one), caption, Mode.Noise, area, out Rect rect, isLevel))
            {
                if (TakeClick(rect))
                {
                    StampFlash.ShowNoise(stamp, Levels, count, isStampSpace, Mathf.Max(Mathf.Abs(span.x), Mathf.Abs(span.y)));
                }
                return;
            }

            SetNoise(count);
            _material.SetVector(SpanId, span);
            End(rect);
            DrawClickHint(rect);
        }

        // Writes the levels that have an effect to the Levels array and returns their count, like StampNoise.Collect.
        private static int CollectLevels(StampNoiseType type, Vector4 first, SerializedProperty more)
        {
            int count = 0;
            if (StampNoise.TypeOf(type) == StampNoiseType.Fbm)
            {
                Levels[count++] = first;
            }
            for (int index = 0; more != null && index < more.arraySize && count < Levels.Length; index++)
            {
                SerializedProperty level = more.GetArrayElementAtIndex(index);
                if (TypeOf(level) == StampNoiseType.Fbm)
                {
                    Levels[count++] = NoiseParameters(level);
                }
            }
            return count;
        }

        private static int CollectLevels(SerializedProperty noise)
        {
            return CollectLevels(TypeOf(noise), NoiseParameters(noise), noise.FindPropertyRelative("_moreLevels"));
        }

        private static void SetNoise(int count)
        {
            _material.SetInteger(NoiseCountId, count);
            _material.SetVectorArray(NoiseLevelsId, Levels);
        }

        private static float LowestFrequency(int count)
        {
            float frequency = count > 0 ? Mathf.Abs(Levels[0].x) : 0f;
            for (int level = 1; level < count; level++)
            {
                frequency = Mathf.Min(frequency, Mathf.Abs(Levels[level].x));
            }
            return frequency;
        }

        private static bool IsEdgeInStampSpace(SerializedProperty falloff)
        {
            return falloff.FindPropertyRelative("_noiseSpace").intValue == (int)StampNoiseSpace.Stamp;
        }

        /// <summary>Shows the weight that all levels of a weight noise give together.</summary>
        internal static void DrawWeightNoise(Component stamp, IReadOnlyList<SerializedProperty> levels)
        {
            DrawWeightNoise(stamp, levels, false);
        }

        /// <summary>Shows the weight that one level of the weight noise gives without the other levels.</summary>
        internal static void DrawWeightLevel(Component stamp, SerializedProperty noise, int index)
        {
            var levels = new SerializedProperty[index + 1];
            levels[index] = noise;
            DrawWeightNoise(stamp, levels, true);
        }

        private static void DrawWeightNoise(Component stamp, IReadOnlyList<SerializedProperty> levels, bool isLevel)
        {
            // Noise in stamp space shows the whole stamp.
            bool isStampSpace = levels.Any(IsStampSpace);
            float metres = levels.Max(WeightNoiseMetres);
            Area area = isStampSpace ? Area.Of(stamp.transform) : Area.Around(stamp.transform, metres);
            Vector2 size = area.Size;
            string caption = isStampSpace ? "Whole stamp" : Metres(metres) + " across";
            if (!isLevel)
            {
                caption += "\nAll levels\nWhite = full weight";
            }
            if (!Begin(Square(size), caption, Mode.WeightNoise, area, out Rect rect, isLevel))
            {
                if (TakeClick(rect))
                {
                    StampFlash.ShowWeightNoise(stamp, target => SetWeightNoises(target, stamp, levels, isLevel));
                }
                return;
            }

            _material.SetVector(NoiseTransformId, new Vector4(0f, 0f, size.x, size.y) / StampMapping.NoiseUnit);
            SetWeightNoises(new HeightStampEvaluator.MaterialTarget(_material), stamp, levels, isLevel);
            End(rect);
            DrawClickHint(rect);
        }

        private static void SetWeightNoises(HeightStampEvaluator.IParameterTarget target, Component stamp,
            IReadOnlyList<SerializedProperty> levels, bool isLevel)
        {
            for (int index = 0; index < WeightNoises.Length; index++)
            {
                SetWeightNoise(target, stamp, index < levels.Count ? levels[index] : null, index, isLevel);
            }
        }

        private static void SetWeightNoise(HeightStampEvaluator.IParameterTarget target, Component stamp,
            SerializedProperty noise, int index, bool isLevel)
        {
            WeightNoiseIds ids = WeightNoises[index];
            StampNoiseType type = TypeOf(noise);
            target.SetInt(ids.Type, (int)type);
            if (type == StampNoiseType.None) return;

            int operation = noise.FindPropertyRelative("_operation")?.intValue ?? (int)StampNoiseOperation.Add;
            // Without the other levels the weight is 1, so the maximum of both would always be white.
            bool isMaximum = isLevel && operation == (int)StampNoiseOperation.Max;
            target.SetInt(ids.Operation, isMaximum ? (int)StampNoiseOperation.Multiply : operation);
            target.SetVector(ids.Params, NoiseParameters(noise));
            target.SetInt(ids.Space, IsStampSpace(noise) ? 1 : 0);
            if (type != StampNoiseType.Texture) return;

            Texture texture = null;
            // A texture source supplies only the textures of the first two levels.
            if (index < 2 && stamp.TryGetComponent(out LoogaStampTextureSource source) && source.isActiveAndEnabled)
            {
                texture = index == 1 ? source.Weight2NoiseTexture : source.WeightNoiseTexture;
            }
            if (!texture)
            {
                texture = noise.FindPropertyRelative("_texture").objectReferenceValue as Texture;
            }
            target.SetTexture(ids.Texture, texture ? texture : Texture2D.whiteTexture);
            target.SetVector(ids.ScaleOffset, noise.FindPropertyRelative("_textureScaleOffset").vector4Value);
            target.SetVector(ids.Channel, Channel(noise.FindPropertyRelative("_textureChannel").intValue));
        }

        // Only a noise with a texture can have the Texture type.
        private static StampNoiseType TypeOf(SerializedProperty noise)
        {
            if (noise == null) return StampNoiseType.None;
            StampNoiseType type = StampNoise.TypeOf((StampNoiseType)noise.FindPropertyRelative("_type").intValue);
            return type == StampNoiseType.Texture && noise.FindPropertyRelative("_texture") == null ? StampNoiseType.None : type;
        }

        private static bool IsStampSpace(SerializedProperty noise)
        {
            return noise?.FindPropertyRelative("_space") is { } space && noise.FindPropertyRelative("_type").intValue != 0 &&
                space.intValue == (int)StampNoiseSpace.Stamp;
        }

        private static float WeightNoiseMetres(SerializedProperty noise)
        {
            return TypeOf(noise) switch
            {
                StampNoiseType.None => 0f,
                StampNoiseType.Texture => NoiseMetres(noise.FindPropertyRelative("_textureScaleOffset").vector4Value.x, TextureTiles),
                _ => NoiseMetres(Float(noise, "_frequency"), NoiseCells)
            };
        }

        /// <summary>Shows the size variation of a talus or contact ramp.</summary>
        internal static void DrawVariation(Component stamp, float size)
        {
            float metres = Mathf.Min(NoiseCells * size, MostMetres);
            if (!Begin(Square(Vector2.one), Metres(metres) + " across\nWhite = larger", Mode.Variation,
                    Area.Around(stamp.transform, metres), out Rect rect)) return;

            _material.SetFloat(SizeId, Mathf.Max(0.01f, size));
            End(rect);
        }

        /// <summary>Shows the rock hardness of an erosion stamp at the height of the stamp.</summary>
        internal static void DrawHardness(Component stamp, float size, float contrast, int seed)
        {
            float metres = Mathf.Min(0.5f * NoiseCells * size, MostMetres);
            if (!Begin(Square(Vector2.one), Metres(metres) + " across\nWhite = hard rock", Mode.Hardness,
                    Area.Around(stamp.transform, metres), out Rect rect)) return;

            _material.SetFloat(SizeId, Mathf.Max(0.1f, size));
            _material.SetFloat(ContrastId, contrast);
            _material.SetFloat(SeedId, seed);
            _material.SetFloat(WorldHeightId, stamp.transform.position.y);
            End(rect);
        }

        /// <summary>Shows the size variation of the ground around rocks (GroundRiseMap and RockGroundMask).</summary>
        internal static void DrawRockVariation(Component stamp, float size)
        {
            size = Mathf.Max(1f, size);
            float metres = Mathf.Min(NoiseCells * size, MostMetres);
            Rect rect = GetRect(Square(Vector2.one), Metres(metres) + " across\nWhite = larger");
            if (Event.current.type != EventType.Repaint) return;

            Vector3 position = stamp.transform.position;
            var key = new Vector3(position.x, position.z, size);
            if (!_perlin)
            {
                _perlin = new Texture2D(PerlinPixels, PerlinPixels, TextureFormat.RGB24, false, true)
                {
                    name = "Looga Stamp Preview", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp
                };
                _perlinKey = Vector3.positiveInfinity;
            }
            if (key != _perlinKey)
            {
                FillPerlin(key, metres);
                _perlinKey = key;
            }
            EditorGUI.DrawPreviewTexture(rect, _perlin, null, ScaleMode.StretchToFill, 0f, -1f,
                UnityEngine.Rendering.ColorWriteMask.All);
        }

        private static void FillPerlin(Vector3 key, float metres)
        {
            // Values of GroundRiseMap and RockGroundMask.
            const float fineShare = 0.35f;
            const float fineFrequency = 2.7f;
            var pixels = new Color32[PerlinPixels * PerlinPixels];
            for (int index = 0; index < pixels.Length; index++)
            {
                float x = (key.x + metres * ((index % PerlinPixels + 0.5f) / PerlinPixels - 0.5f)) / key.z;
                float z = (key.y + metres * ((index / PerlinPixels + 0.5f) / PerlinPixels - 0.5f)) / key.z;
                float noise = (1f - fineShare) * Mathf.PerlinNoise(x, z) +
                    fineShare * Mathf.PerlinNoise(x * fineFrequency + 37.7f, z * fineFrequency + 11.3f);
                byte value = (byte)(255f * Mathf.Clamp01((noise - 0.2f) / 0.6f));
                pixels[index] = new Color32(value, value, value, 255);
            }
            _perlin.SetPixels32(pixels);
            _perlin.Apply(false);
        }
        #endregion

        #region Filters
        /// <summary>Shows the weight of a range filter over the filtered value. The noise moves the edges of the range.</summary>
        /// <param name="limits">Lowest and highest value of the strip, or null to fit the range.</param>
        internal static void DrawRange(Component stamp, SerializedProperty filter, Vector2? limits, string unit)
        {
            Vector2 range = filter.FindPropertyRelative("_range").vector2Value;
            Vector2 smoothness = filter.FindPropertyRelative("_smoothness").vector2Value;
            SerializedProperty noise = filter.FindPropertyRelative("_noise");
            int levels = CollectLevels(noise);
            float low = range.x - smoothness.x;
            float high = range.y + smoothness.y;
            // A range without a limit on one side shows the other side.
            const float leastLength = 10f;
            if (range.y > OpenLimit && range.x > -OpenLimit)
            {
                high = range.x + Mathf.Max(2f * smoothness.x, leastLength);
            }
            else if (range.x < -OpenLimit && range.y < OpenLimit)
            {
                low = range.y - Mathf.Max(2f * smoothness.y, leastLength);
            }
            float margin = Mathf.Max(0.15f * Mathf.Abs(high - low), 0.01f);
            float strength = 0f;
            for (int level = 0; level < levels; level++)
            {
                strength += Mathf.Abs(Levels[level].y);
            }
            margin = Mathf.Max(margin, 0.5f * strength);
            Vector2 span = limits ?? new Vector2(low - margin, high + margin);

            float metres = NoiseMetres(LowestFrequency(levels), StripNoiseCells);
            Vector3 position = stamp.transform.position;
            var area = new Area(new Vector2(position.x, position.z), Vector2.zero, new Vector2(0f, metres));
            string caption = span.x.ToString("0.##") + " to " + span.y.ToString("0.##") + unit;
            if (!Begin(Strip(), caption, Mode.Range, area, out Rect rect)) return;

            _material.SetVector(RangeId, range);
            _material.SetVector(SmoothnessId, smoothness);
            _material.SetFloat(WeightId, Float(filter, "_weight"));
            SetNoise(levels);
            _material.SetVector(SpanId, span);
            End(rect);
        }
        #endregion

        #region Textures
        /// <summary>Shows the shape of a height stamp with its falloff, as a relief.</summary>
        internal static void DrawHeight(LoogaHeightStamp stamp, SerializedObject values)
        {
            LoogaStampPlace place = FirstPlace(stamp);
            Texture texture = place ? stamp.EvaluatedTextureOf(place) : stamp.EvaluatedTexture;
            if (!texture) return;

            Area area = Area.Of(place ? place.transform : stamp.transform);
            Vector2 size = area.Size;
            string caption = Metres(size.x) + " × " + Metres(size.y) + "\n" +
                Metres(Mathf.Abs((place ? place.transform : stamp.transform).lossyScale.y)) + " high";
            if (!Begin(Square(size), caption, Mode.Height, area, out Rect rect)) return;

            SerializedProperty falloff = values.FindProperty("_falloff");
            var shape = (FalloffShape)falloff.FindPropertyRelative("_shape").intValue;
            // The distance to an area is not known here, so the shape shows without that falloff.
            bool isArea = shape == FalloffShape.SplineArea || shape == FalloffShape.WaterArea;
            SetFalloff(stamp, place, falloff, isArea ? FalloffShape.Global : shape, size);
            _material.SetInteger(ClampFalloffTextureId, 0);
            _material.SetInteger(BreakTextureRepeatId, 0);
            bool sinks = values.FindProperty("_falloffApply").intValue == (int)FalloffApply.Sink &&
                values.FindProperty("_mode").intValue != (int)HeightCombineMode.Override;
            _material.SetTexture(HeightId, texture);
            _material.SetFloat(PowerId, values.FindProperty("_power").floatValue);
            _material.SetVector(TiltId, values.FindProperty("_tilt").vector2Value);
            _material.SetFloat(SinkId, sinks ? values.FindProperty("_sinkDepth").floatValue : 0f);
            End(rect);
        }

        /// <summary>Shows the color texture of a terrain layer.</summary>
        internal static void DrawLayer(TerrainLayer layer)
        {
            if (!layer || !layer.diffuseTexture) return;
            Rect rect = GetRect(new Vector2(LayerSize, LayerSize),
                Metres(layer.tileSize.x) + " × " + Metres(layer.tileSize.y));
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawPreviewTexture(rect, layer.diffuseTexture);
        }
        #endregion

        #region Drawing
        // Reserves the row and prepares the material. False when this event draws nothing.
        private static bool Begin(Vector2 size, string caption, Mode mode, in Area area, out Rect rect,
            bool isLevel = false)
        {
            rect = isLevel ? GetLevelRect(size, caption) : GetRect(size, caption);
            if (Event.current.type != EventType.Repaint) return false;
            if (!_material)
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
                if (!shader || !shader.isSupported) return false;
                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            Vector2 pixels = rect.size * EditorGUIUtility.pixelsPerPoint;
            _material.SetInteger(ModeId, (int)mode);
            _material.SetVector(PixelsId, pixels);
            _material.SetVector(SampleStepId, new Vector2(1f / pixels.x, 1f / pixels.y));
            _material.SetVector(OriginId, area.Origin);
            _material.SetVector(RightId, area.Right);
            _material.SetVector(UpId, area.Up);
            return true;
        }

        private static void End(Rect rect)
        {
            Graphics.DrawTexture(rect, Texture2D.whiteTexture, _material);
            // The material must not keep large source textures in memory.
            _material.SetTexture(FalloffTextureId, null);
            _material.SetTexture(PaintedAreaId, null);
            _material.SetTexture(HeightId, null);
            foreach (WeightNoiseIds ids in WeightNoises)
            {
                _material.SetTexture(ids.Texture, null);
            }
        }

        private static bool TakeClick(Rect rect)
        {
            Event current = Event.current;
            if (current.type != EventType.MouseDown || current.button != 0 || !rect.Contains(current.mousePosition)) return false;
            current.Use();
            return true;
        }

        private static void DrawClickHint(Rect rect)
        {
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
            GUI.Label(rect, ClickHint, GUIStyle.none);
        }

        // The preview is in the field column. Its label and its scale are in the label column.
        private static Rect GetRect(Vector2 size, string caption)
        {
            float line = EditorGUIUtility.singleLineHeight;
            EditorGUILayout.Space(2f);
            Rect row = EditorGUILayout.GetControlRect(false, Mathf.Max(size.y, StripHeight));
            Rect label = EditorGUI.IndentedRect(new Rect(row.x, row.y, EditorGUIUtility.labelWidth, line));
            GUI.Label(label, "Preview", EditorStyles.label);
            GUI.Label(new Rect(label.x, label.yMax - 3f, label.width, row.height - line + 3f), caption, CaptionStyle);
            return new Rect(row.x + EditorGUIUtility.labelWidth + 2f, row.y, size.x, size.y);
        }

        // The preview of a noise level fills the left column of its row. The scale is below it.
        private static Rect GetLevelRect(Vector2 size, string caption)
        {
            float captionHeight = CaptionStyle.CalcSize(new GUIContent(caption)).y;
            size *= LevelSize / SquareSize;
            Rect rect = GUILayoutUtility.GetRect(LevelSize, size.y + captionHeight, GUILayout.ExpandWidth(false));
            GUI.Label(new Rect(rect.x, rect.y + size.y + 1f, LevelSize, captionHeight), caption, CaptionStyle);
            return new Rect(rect.x, rect.y, size.x, size.y);
        }

        private static Vector2 Square(Vector2 metres)
        {
            Vector2 size = metres * (SquareSize / Mathf.Max(metres.x, metres.y));
            return new Vector2(Mathf.Max(LeastSide, Mathf.Round(size.x)), Mathf.Max(LeastSide, Mathf.Round(size.y)));
        }

        private static Vector2 Strip()
        {
            const float margins = 26f;
            float width = EditorGUIUtility.currentViewWidth - EditorGUIUtility.labelWidth - margins;
            return new Vector2(Mathf.Max(SquareSize, Mathf.Round(width)), StripHeight);
        }

        private static void Release()
        {
            Object.DestroyImmediate(_material);
            Object.DestroyImmediate(_perlin);
        }
        #endregion

        #region Values
        private static LoogaStampPlace FirstPlace(Component stamp)
        {
            if (stamp is not LoogaHeightStamp { ChildPlaces: true } height) return null;
            height.GetPlaces(Places);
            LoogaStampPlace place = Places.Count > 0 ? Places[0] : null;
            Places.Clear();
            return place;
        }

        private static float Float(SerializedProperty parent, string name)
        {
            return parent.FindPropertyRelative(name).floatValue;
        }

        private static Vector4 NoiseParameters(SerializedProperty noise)
        {
            return new Vector4(Float(noise, "_frequency"), Float(noise, "_amplitude"), Float(noise, "_offset"),
                Float(noise, "_balance"));
        }

        private static Vector4 FalloffNoiseParameters(SerializedProperty falloff)
        {
            return new Vector4(Float(falloff, "_noiseFrequency"), Float(falloff, "_noiseAmplitude"),
                Float(falloff, "_noiseOffset"), Float(falloff, "_noiseBalance"));
        }

        private static float NoiseMetres(float frequency, float cells)
        {
            return Mathf.Min(cells * StampMapping.NoiseUnit / Mathf.Max(0.001f, Mathf.Abs(frequency)), MostMetres);
        }

        private static Vector4 Channel(int channel)
        {
            Vector4 mask = Vector4.zero;
            mask[Mathf.Clamp(channel, 0, 3)] = 1f;
            return mask;
        }

        private static string Metres(float metres)
        {
            return metres >= 1000f ? (metres / 1000f).ToString("0.#") + " km" : metres.ToString("0.#") + " m";
        }
        #endregion
    }
}
