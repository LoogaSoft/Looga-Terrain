using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Shows the coverage of a falloff or a noise on the ground for a short time, in the Scene view and the Game view. It only
    /// draws over the picture, so the terrain and the scene do not change. It uses the falloff code and the distance fields of
    /// the stamps. Everything that it creates lives until the color is gone.
    /// </summary>
    internal static class StampFlash
    {
        /// <summary>A rectangle of the ground on one terrain, with the values of the shader.</summary>
        internal readonly struct Piece
        {
            internal readonly Bounds Bounds;
            internal readonly MaterialPropertyBlock Values;

            internal Piece(Bounds bounds, MaterialPropertyBlock values)
            {
                Bounds = bounds;
                Values = values;
            }
        }

        // Values must agree with StampFlash.shader.
        private enum Mode
        {
            Falloff = 0,
            WeightNoise = 1,
            Noise = 2
        }

        private sealed class BlockTarget : HeightStampEvaluator.IParameterTarget
        {
            internal readonly MaterialPropertyBlock Values = new();

            public void SetFloat(int id, float value) => Values.SetFloat(id, value);
            public void SetInt(int id, int value) => Values.SetInteger(id, value);
            public void SetVector(int id, Vector4 value) => Values.SetVector(id, value);
            public void SetMatrix(int id, Matrix4x4 value) => Values.SetMatrix(id, value);
            public void SetTexture(int id, Texture value) => Values.SetTexture(id, value ? value : Texture2D.whiteTexture);
            public void SetVectorArray(int id, Vector4[] values) => Values.SetVectorArray(id, values);
        }

        private const string ShaderPath = "Packages/com.loogasoft.loogaterrain/Editor/Stamps/StampFlash.shader";
        /// <summary>Seconds with the full color.</summary>
        internal const float HoldTime = 2f;
        /// <summary>Seconds until the color is gone.</summary>
        internal const float FadeTime = 1f;
        // Metres below and above a terrain that also get the color, for plants and rocks.
        private const float HeightMargin = 300f;

        private static readonly int ModeId = Shader.PropertyToID("_FlashMode");
        private static readonly int RectId = Shader.PropertyToID("_FlashRect");
        private static readonly int TileRectId = Shader.PropertyToID("_FlashTileRect");
        private static readonly int UseFalloffId = Shader.PropertyToID("_FlashUseFalloff");
        private static readonly int CutAtBoxId = Shader.PropertyToID("_FlashCutAtBox");
        private static readonly int UseFieldId = Shader.PropertyToID("_FlashUseField");
        private static readonly int FieldId = Shader.PropertyToID("_FlashField");
        private static readonly int FieldEdgeId = Shader.PropertyToID("_FlashFieldEdge");
        private static readonly int NoiseCountId = Shader.PropertyToID("_FlashNoiseCount");
        private static readonly int NoiseLevelsId = Shader.PropertyToID("_FlashNoiseLevels");
        private static readonly int NoiseInStampId = Shader.PropertyToID("_FlashNoiseInStamp");
        private static readonly int NoiseLimitId = Shader.PropertyToID("_FlashNoiseLimit");
        private static readonly int NoiseTransformId = Shader.PropertyToID("_NoiseTransform");
        private static readonly int TerrainSizeId = Shader.PropertyToID("_TerrainSizeXZ");
        private static readonly int TileToStampId = Shader.PropertyToID("_TileToStamp");
        private static readonly int SampleStepId = Shader.PropertyToID("_SampleStep");
        private static readonly int ClampFalloffTextureId = Shader.PropertyToID("_ClampFalloffTexture");
        private static readonly int BreakTextureRepeatId = Shader.PropertyToID("_BreakTextureRepeat");

        private static readonly List<Piece> Pieces = new();
        private static readonly List<LoogaStampPlace> Places = new();
        private static readonly List<LoogaPathSpline> PathPlaces = new();
        private static Material _material;
        private static StampFlashPass _pass;
        private static SplineDistanceField _splineFields;
        private static WaterDistanceField _waterFields;
        private static double _start;

        /// <summary>True while the color shows.</summary>
        internal static bool IsShowing => _material;

        internal static int PieceCount => Pieces.Count;

        /// <summary>Shows the weight of the falloff of a stamp.</summary>
        internal static void ShowFalloff(Component stamp)
        {
            Show(stamp, target => target.SetInt(ModeId, (int)Mode.Falloff));
        }

        /// <summary>Shows the weight of a weight noise inside the falloff of a stamp.</summary>
        /// <param name="setNoise">Sets the levels of the weight noise.</param>
        internal static void ShowWeightNoise(Component stamp, Action<HeightStampEvaluator.IParameterTarget> setNoise)
        {
            Show(stamp, target =>
            {
                target.SetInt(ModeId, (int)Mode.WeightNoise);
                setNoise(target);
            });
        }

        /// <summary>Shows a noise that adds to a value, in one color above 0 and in another color below 0.</summary>
        /// <param name="limit">The largest distance of the noise from 0.</param>
        internal static void ShowNoise(Component stamp, Vector4[] levels, int count, bool isStampSpace, float limit)
        {
            Show(stamp, target =>
            {
                target.SetInt(ModeId, (int)Mode.Noise);
                target.SetInt(NoiseCountId, count);
                target.SetVectorArray(NoiseLevelsId, levels);
                target.SetInt(NoiseInStampId, isStampSpace ? 1 : 0);
                target.SetFloat(NoiseLimitId, Mathf.Max(0.00001f, limit));
            });
        }

        /// <summary>Opacity of the color after a number of seconds.</summary>
        internal static float Opacity(float seconds)
        {
            return Mathf.SmoothStep(1f, 0f, (seconds - HoldTime) / FadeTime);
        }

        /// <summary>Ends the color and releases everything.</summary>
        internal static void End()
        {
            RenderPipelineManager.beginCameraRendering -= Draw;
            EditorApplication.update -= Update;
            AssemblyReloadEvents.beforeAssemblyReload -= End;
            Pieces.Clear();
            _splineFields?.Dispose();
            _splineFields = null;
            _waterFields?.Dispose();
            _waterFields = null;
            _pass = null;
            Object.DestroyImmediate(_material);
            _material = null;
        }

        private static void Show(Component stamp, Action<HeightStampEvaluator.IParameterTarget> setMode)
        {
            End();
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
            if (!stamp || !shader || !shader.isSupported) return;

            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            // Without this the first color would wait for the shader and could be over before it shows.
            ShaderUtil.CompilePass(_material, 0, true);
            _splineFields = new SplineDistanceField();
            _waterFields = new WaterDistanceField();
            RenderTexture active = RenderTexture.active;
            AddPieces(stamp, setMode);
            RenderTexture.active = active;
            _splineFields.ReleaseScratch();
            if (Pieces.Count == 0)
            {
                End();
                return;
            }

            _pass = new StampFlashPass(_material, Pieces);
            _start = EditorApplication.timeSinceStartup;
            RenderPipelineManager.beginCameraRendering += Draw;
            EditorApplication.update += Update;
            AssemblyReloadEvents.beforeAssemblyReload += End;
            Repaint();
        }

        private static void Draw(ScriptableRenderContext context, Camera camera)
        {
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView) return;
            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            if (data.renderType != CameraRenderType.Base || data.scriptableRenderer == null) return;

            _pass.Opacity = Opacity((float)(EditorApplication.timeSinceStartup - _start));
            data.scriptableRenderer.EnqueuePass(_pass);
        }

        private static void Update()
        {
            float seconds = (float)(EditorApplication.timeSinceStartup - _start);
            if (seconds < HoldTime) return;
            if (seconds >= HoldTime + FadeTime)
            {
                End();
            }
            // After the end, the views draw one time without the color.
            Repaint();
        }

        private static void Repaint()
        {
            SceneView.RepaintAll();
            EditorApplication.QueuePlayerLoopUpdate();
        }

        #region Pieces
        private static void AddPieces(Component stamp, Action<HeightStampEvaluator.IParameterTarget> setMode)
        {
            Rect area = AreaOf(stamp);
            bool hasFalloff = FalloffOf(stamp) != null;
            foreach (UnityEngine.Terrain terrain in UnityEngine.Terrain.activeTerrains)
            {
                if (!terrain.terrainData) continue;
                var tile = new StampTile(terrain);
                if (!StampMapping.Touches(area, tile.WorldRect) || !Reaches(stamp, tile.WorldRect)) continue;

                if (stamp is LoogaHeightStamp { ChildPlaces: true } height)
                {
                    height.GetPlaces(Places);
                    foreach (LoogaStampPlace place in Places)
                    {
                        Rect rect = StampMapping.Intersect(tile.WorldRect, height.AreaOf(place));
                        AddPiece(tile, stamp, place, null, rect, setMode);
                    }
                    Places.Clear();
                }
                else if (LoogaStampWorldUpdater.PathOf(stamp) is { } path && path)
                {
                    path.GetPlaces(tile.WorldRect, PathPlaces);
                    foreach (LoogaPathSpline place in PathPlaces)
                    {
                        AddPiece(tile, stamp, null, _splineFields.GetPath(tile, path, place), tile.WorldRect, setMode);
                    }
                    PathPlaces.Clear();
                }
                else
                {
                    // The area of a stamp only selects its terrains. On them, the falloff or the field gives the shape.
                    Texture field = FieldOf(tile, stamp);
                    Rect rect = field || hasFalloff ? tile.WorldRect : StampMapping.Intersect(tile.WorldRect, area);
                    AddPiece(tile, stamp, null, field, rect, setMode);
                }
            }
        }

        private static void AddPiece(in StampTile tile, Component stamp, LoogaStampPlace place, Texture field, Rect rect,
            Action<HeightStampEvaluator.IParameterTarget> setMode)
        {
            if (rect.width <= 0f || rect.height <= 0f) return;

            var target = new BlockTarget();
            target.SetVector(RectId, new Vector4(rect.xMin, rect.yMin, rect.xMax, rect.yMax));
            target.SetVector(TileRectId, new Vector4(tile.Position.x, tile.Position.z, tile.Size.x, tile.Size.z));
            target.SetVector(NoiseTransformId, StampMapping.NoiseTransform(tile));
            target.SetVector(TerrainSizeId, new Vector2(tile.Size.x, tile.Size.z));
            target.SetVector(SampleStepId, Vector2.one / (tile.Resolution - 1));
            target.SetMatrix(TileToStampId, StampMapping.TileToStamp(tile, place ? place.transform : stamp.transform));
            SetFalloff(target, tile, stamp, place);
            target.SetInt(UseFieldId, field ? 1 : 0);
            target.SetTexture(FieldId, field);
            target.SetVector(FieldEdgeId, FieldEdgeOf(stamp));
            setMode(target);

            float low = tile.Position.y - HeightMargin;
            float high = tile.Position.y + tile.Size.y + HeightMargin;
            var bounds = new Bounds();
            bounds.SetMinMax(new Vector3(rect.xMin, low, rect.yMin), new Vector3(rect.xMax, high, rect.yMax));
            Pieces.Add(new Piece(bounds, target.Values));
        }

        private static void SetFalloff(BlockTarget target, in StampTile tile, Component stamp, LoogaStampPlace place)
        {
            StampFalloff falloff = FalloffOf(stamp);
            target.SetInt(UseFalloffId, falloff != null ? 1 : 0);
            // These stamps end at their box with every falloff shape.
            target.SetInt(CutAtBoxId, stamp is LoogaHeightStamp or LoogaSnapshotLimit or LoogaSmoothStamp ? 1 : 0);
            if (falloff == null) return;

            Texture texture = place && place.HasFalloffTexture ? place.FalloffTexture
                : LoogaStampTextureSource.FalloffTextureOf(stamp, falloff);
            HeightStampEvaluator.SetFalloff(target, tile, falloff, _splineFields, _waterFields, texture, place);
            using var values = new SerializedObject(stamp);
            target.SetInt(ClampFalloffTextureId, IsOn(values, "_clampFalloffTexture") ? 1 : 0);
            target.SetInt(BreakTextureRepeatId, IsOn(values, "_breakTextureRepeat") ? 1 : 0);
        }

        private static StampFalloff FalloffOf(Component stamp)
        {
            return stamp is LoogaBiome biome ? biome.Area : LoogaStampWorldUpdater.FalloffOf(stamp);
        }

        private static bool IsOn(SerializedObject values, string name)
        {
            return values.FindProperty(name)?.boolValue ?? false;
        }

        private static Rect AreaOf(Component stamp)
        {
            return stamp switch
            {
                LoogaHeightModifier height => height.GetCullRect(),
                LoogaTextureModifier texture => texture.GetCullRect(),
                LoogaPlacementModifier placement => placement.GetCullRect(),
                LoogaPathClear clear => clear.GetCullRect(),
                LoogaBiome biome => LoogaPlacementModifier.FalloffCullRect(biome.Area, biome.transform),
                _ => StampMapping.CullRect(stamp.transform)
            };
        }

        private static bool Reaches(Component stamp, Rect region)
        {
            return stamp switch
            {
                LoogaHeightModifier height => height.ReachesRegion(region),
                LoogaTextureModifier texture => texture.ReachesRegion(region),
                LoogaPlacementModifier placement => placement.ReachesRegion(region),
                LoogaBiome biome => biome.Area.ReachesRegion(region),
                _ => true
            };
        }

        // The distance field of a stamp that has an area in place of a falloff.
        private static Texture FieldOf(in StampTile tile, Component stamp)
        {
            return stamp switch
            {
                LoogaPadStamp pads when pads.Area => _splineFields.GetPads(tile, pads),
                LoogaWaterBed bed when bed.Area => _waterFields.Get(tile, bed.Area),
                _ => null
            };
        }

        // x = the distance with full weight, y = the distance from there to no weight.
        private static Vector2 FieldEdgeOf(Component stamp)
        {
            return stamp switch
            {
                LoogaSplinePath path => new Vector2(path.Width, path.Smoothness),
                LoogaPathTexture texture => new Vector2(texture.Width, texture.Smoothness),
                // The field of the pads is a part of their fade.
                LoogaPadStamp => new Vector2(0f, 1f),
                LoogaWaterBed bed => new Vector2(0f, Mathf.Max(bed.BeachWidth, bed.RimWidth + bed.RimBlend)),
                _ => Vector2.zero
            };
        }
        #endregion
    }
}
