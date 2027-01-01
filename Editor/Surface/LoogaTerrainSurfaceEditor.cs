using System;
using System.Collections.Generic;
using LoogaSoft.Inspector.Editor;
using LoogaSoft.Terrain.Editor;
using LoogaSoft.Terrain.Stamps.Editor;
using UnityEditor;
using UnityEngine;
using ArrayState = LoogaSoft.Terrain.Surface.Editor.LoogaTerrainSurfaceArrayBuilder.ArrayState;
using Status = LoogaSoft.Terrain.Surface.Editor.LoogaTerrainSurfaceArrayBuilder.Status;

namespace LoogaSoft.Terrain.Surface.Editor
{
    /// <summary>
    /// Inspector of a Looga terrain surface. Looga Terrain shows the same three tabs. Textures has the settings that always
    /// apply. Shading has a list of features and the settings of the selected one. Layers shows one layer at a time. A mode
    /// shows only its own values. The array builder owns the texture arrays, so the inspector shows only their build state, a
    /// progress bar while a build runs, and a Rebuild button.
    /// </summary>
    [CustomEditor(typeof(LoogaTerrainSurface))]
    internal sealed class LoogaTerrainSurfaceEditor : UnityEditor.Editor
    {
        /// <summary>The session state key of the selected feature in the Shading tab.</summary>
        internal const string FeatureKey = StateKey + "Feature";

        /// <summary>The settings of a layer below their headings.</summary>
        internal static readonly (string Title, string[] Fields)[] LayerGroups =
        {
            ("Texture Maps", new[]
            {
                "_terrainLayer", "_useTerrainLayerMaps", "_sources._albedo", "_sources._normal", "_sources._height",
                "_sources._heightChannel", "_sources._smoothness", "_sources._smoothnessChannel",
                "_sources._smoothnessIsRoughness", "_sources._occlusion", "_sources._occlusionChannel", "_sources._metallic",
                "_sources._metallicChannel"
            }),
            ("Tiling", new[] { "_uvScale", "_uvOffset", "_uvRotation", "_stochastic" }),
            ("Color", new[] { "_tint", "_brightness", "_contrast", "_saturation" }),
            ("Material", new[] { "_normalStrength", "_smoothness", "_occlusionStrength", "_metallic", "_parallaxDepth" }),
            ("Height Blend", new[] { "_heightOffset", "_heightContrast", "_interpolationContrast" }),
            ("Anti-Tiling", new[]
            {
                "_resampleStrength", "_resampleUVScale", "_detailNoiseStrength", "_distanceNoiseStrength",
                "_normalNoiseStrength", "_noiseHeightAmplitude"
            }),
            ("Ground", new[] { "_worldColorStrength", "_groundCoverStrength", "_bareFarCover", "_objectDust" })
        };

        private const string StateKey = "LoogaSoft.Terrain.LoogaTerrainSurfaceEditor.";
        private const string TabKey = StateKey + "Tab";
        /// <summary>The group of the color features in the Shading tab.</summary>
        internal const string ColorGroup = "Color";
        private const int ShadingTab = 1;
        private const int LayersTab = 2;
        private const float PreviewSize = 160f;
        private const float ArrowWidth = 28f;
        private static readonly string[] NormalNoises =
        {
            "_antiTiling._normalNoise1", "_antiTiling._normalNoise2", "_antiTiling._normalNoise3"
        };
        private static readonly string[] Tabs = { "Textures", "Shading", "Layers" };
        private static readonly int[] Resolutions = { 256, 512, 1024, 2048, 4096 };
        private static readonly GUIContent[] ResolutionLabels =
        {
            new("256"), new("512"), new("1024"), new("2048"), new("4096")
        };

        private List<TerrainFeature> _features;
        private bool _needsWork;
        private int _lockedLayers;

        /// <summary>The features of the surface in the Shading tab.</summary>
        internal IReadOnlyList<TerrainFeature> Features => _features;

        // The auto build checks only loaded surfaces. A surface that only this inspector loads is checked now.
        private void OnEnable()
        {
            LoogaTerrainSurfaceAutoBuild.QueueLoaded((LoogaTerrainSurface)target);
            _features = CreateFeatures();
        }

        public override bool RequiresConstantRepaint()
        {
            return LoogaTerrainSurfaceAutoBuild.IsBuilding((LoogaTerrainSurface)target, out _, out _);
        }

        public override void OnInspectorGUI()
        {
            int tab = SessionState.GetInt(TabKey, 0);
            int next = LoogaGUILayout.Tabs(tab, Tabs, StateKey + "Tabs");
            if (next != tab)
            {
                SessionState.SetInt(TabKey, next);
                GUIUtility.keyboardControl = 0;
            }

            switch (next)
            {
                case LayersTab:
                    DrawLayer();
                    break;
                case ShadingTab:
                    DrawShadingTab(null);
                    break;
                default:
                    DrawTexturesTab(null);
                    break;
            }
        }

        /// <summary>Draws the Textures tab.</summary>
        /// <param name="drawVirtualTexture">Draws the virtual texture of Looga Terrain, or null.</param>
        internal void DrawTexturesTab(Action drawVirtualTexture)
        {
            DrawTextures();
            drawVirtualTexture?.Invoke();
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Blending", EditorStyles.boldLabel);
            DrawBlending();
        }

        /// <summary>Draws the Shading tab.</summary>
        /// <param name="groundTint">The ground tint of Looga Terrain, or null.</param>
        internal void DrawShadingTab(TerrainFeature groundTint)
        {
            DrawShadingOptions();
            var features = new List<TerrainFeature>(_features);
            if (groundTint != null)
            {
                // The colors of the surface read the maps of the ground tint, so it is the first one of them.
                features.Insert(features.FindIndex(feature => feature.Group == groundTint.Group), groundTint);
            }
            serializedObject.Update();
            TerrainFeatureList.Draw(features, FeatureKey);
            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>Draws the features that match a search text.</summary>
        /// <returns>True when a feature matches.</returns>
        internal bool DrawMatches(string text)
        {
            bool found = false;
            serializedObject.Update();
            foreach (TerrainFeature feature in _features)
            {
                if (!TerrainFeatureList.Matches(feature, text)) continue;

                found = true;
                EditorGUILayout.LabelField("Shading", EditorStyles.miniLabel);
                TerrainFeatureList.DrawSingle(feature);
            }
            serializedObject.ApplyModifiedProperties();
            return found;
        }

        /// <summary>Draws the settings of the texture arrays.</summary>
        internal void DrawTextures()
        {
            serializedObject.Update();
            DrawProblem();
            Draw("_packing");
            EditorGUILayout.IntPopup(serializedObject.FindProperty("_arrayResolution"), ResolutionLabels, Resolutions);
            Draw("_worldUVScale", "_arrayAnisoLevel", "_mipContrast", "_mipBias", "_autoRebuild");
            if (!_needsWork)
            {
                DrawArrayState((LoogaTerrainSurface)target);
            }
            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>Draws the settings of the layer blend. Each mode shows only the values that the shader reads for it.</summary>
        internal void DrawBlending()
        {
            serializedObject.Update();
            SerializedProperty mode = serializedObject.FindProperty("_blendMode");
            LoogaGUILayout.PropertyField(mode);
            Draw("_layersPerPixel");
            if (Shows(mode, LoogaTerrainSurface.BlendMode.Height, LoogaTerrainSurface.BlendMode.Hybrid,
                LoogaTerrainSurface.BlendMode.HeightOffset, LoogaTerrainSurface.BlendMode.CrispEdge))
            {
                Draw("_heightBlendContrast");
            }
            if (Shows(mode, LoogaTerrainSurface.BlendMode.Hybrid))
            {
                Draw("_hybridDistances");
            }
            if (Shows(mode, LoogaTerrainSurface.BlendMode.HeightOffset, LoogaTerrainSurface.BlendMode.CrispEdge))
            {
                Draw("_heightReach");
            }
            if (Shows(mode, LoogaTerrainSurface.BlendMode.CrispEdge))
            {
                Draw("_edgeWidth", "_edgeNoiseSize", "_edgeNoiseStrength");
            }
            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>Draws the settings that apply to all features of the Shading tab.</summary>
        internal void DrawShadingOptions()
        {
            serializedObject.Update();
            DrawProblem();
            Draw("_debugView", "_fadeDistanceMode");
            serializedObject.ApplyModifiedProperties();
        }

        #region Layer
        /// <summary>Draws the preview, the list commands and the settings of one layer.</summary>
        internal void DrawLayer()
        {
            serializedObject.Update();
            DrawProblem();
            var surface = (LoogaTerrainSurface)target;
            SerializedProperty layers = serializedObject.FindProperty("_layers");
            if (layers.arraySize == 0)
            {
                EditorGUILayout.LabelField("The surface has no layers.", EditorStyles.wordWrappedMiniLabel);
                DrawLayerCommands(surface, 0);
                return;
            }

            int index = Mathf.Clamp(SessionState.GetInt(LayerKey(surface), 0), 0, layers.arraySize - 1);
            int next = DrawLayerSelector(surface, layers.arraySize, index);
            if (next != index)
            {
                SessionState.SetInt(LayerKey(surface), next);
                GUIUtility.keyboardControl = 0;
            }

            DrawLayerCommands(surface, next);
            SerializedProperty layer = layers.GetArrayElementAtIndex(next);
            foreach ((string title, string[] fields) in LayerGroups)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
                foreach (string field in fields)
                {
                    SerializedProperty property = layer.FindPropertyRelative(field);
                    // The displacement and the parallax share the field, which has the older name.
                    LoogaGUILayout.PropertyField(property, field == "_parallaxDepth"
                        ? new GUIContent("Displacement Scale", property.tooltip) : null);
                }
            }
            serializedObject.ApplyModifiedProperties();
        }

        // The preview between two arrows, and a menu with all layers. Returns the selected layer.
        private static int DrawLayerSelector(LoogaTerrainSurface surface, int count, int index)
        {
            EditorGUILayout.Space();
            Rect row = EditorGUILayout.GetControlRect(false, PreviewSize);
            float size = Mathf.Min(PreviewSize, row.width - 2f * (ArrowWidth + EditorGUIUtility.standardVerticalSpacing));
            var preview = new Rect(row.center.x - 0.5f * size, row.y, size, size);
            var previous = new Rect(row.x, row.y, preview.x - row.x - EditorGUIUtility.standardVerticalSpacing, size);
            var following = new Rect(row.xMax - previous.width, row.y, previous.width, size);
            previous.xMin = previous.xMax - ArrowWidth;
            following.width = ArrowWidth;

            EditorGUI.DrawRect(preview, LoogaEditorStyle.ListRowColor);
            Texture2D albedo = index < surface.Layers.Count ? FindAlbedo(surface.Layers[index]) : null;
            if (albedo)
            {
                // The alpha can hold another map, so it must not make the preview transparent.
                GUI.DrawTexture(preview, albedo, ScaleMode.ScaleAndCrop, false);
            }
            else
            {
                GUI.Label(preview, "No Albedo", EditorStyles.centeredGreyMiniLabel);
            }

            int next = index;
            if (GUI.Button(previous, EditorGUIUtility.IconContent("tab_prev", "|Previous layer")))
            {
                next = (index + count - 1) % count;
            }
            if (GUI.Button(following, EditorGUIUtility.IconContent("tab_next", "|Next layer")))
            {
                next = (index + 1) % count;
            }

            var names = new string[count];
            for (int layer = 0; layer < count; layer++)
            {
                TerrainLayer asset = layer < surface.Layers.Count ? surface.Layers[layer].TerrainLayer : null;
                // A slash would make a submenu.
                names[layer] = layer + ": " + (asset ? asset.name.Replace('/', '-') : "None");
            }
            int chosen = LoogaGUI.Popup(EditorGUILayout.GetControlRect(), new GUIContent("Layer"), index, names);
            return chosen != index ? chosen : next;
        }

        // Adds, removes and moves layers. The paint of a terrain refers to its layers by number, so the layers that a
        // terrain uses keep their places.
        private void DrawLayerCommands(LoogaTerrainSurface surface, int index)
        {
            if (Event.current.type == EventType.Layout)
            {
                _lockedLayers = CountLockedLayers(surface);
            }
            int count = surface.Layers.Count;
            bool isLocked = index < _lockedLayers;
            const string locked = "The terrains use this layer, and their paint refers to its number.";
            using (new EditorGUILayout.HorizontalScope())
            {
                if (DrawCommand("Add", count < LoogaTerrainSurface.MaxLayers, "Adds a layer at the end.",
                        "A surface has at most " + LoogaTerrainSurface.MaxLayers + " layers."))
                {
                    ChangeLayers(surface, "Add Layer", count, layers => layers.Add(new LoogaTerrainSurface.Layer()));
                }
                if (DrawCommand("Remove", index < count && !isLocked, "Removes this layer.", isLocked ? locked : string.Empty))
                {
                    ChangeLayers(surface, "Remove Layer", Mathf.Min(index, count - 2), layers => layers.RemoveAt(index));
                }
                if (DrawCommand("Move Up", index > _lockedLayers, "Gives this layer the number before.",
                        isLocked ? locked : index > 0 ? "The terrains use the layer before this one." : string.Empty))
                {
                    ChangeLayers(surface, "Move Layer", index - 1, layers => Swap(layers, index, index - 1));
                }
                if (DrawCommand("Move Down", index < count - 1 && !isLocked, "Gives this layer the number after.",
                        isLocked ? locked : string.Empty))
                {
                    ChangeLayers(surface, "Move Layer", index + 1, layers => Swap(layers, index, index + 1));
                }
            }
        }

        private static bool DrawCommand(string label, bool enabled, string tooltip, string disabledTooltip)
        {
            using (new EditorGUI.DisabledScope(!enabled))
            {
                return GUILayout.Button(new GUIContent(label, enabled ? tooltip : disabledTooltip), EditorStyles.miniButton);
            }
        }

        private static void Swap(List<LoogaTerrainSurface.Layer> layers, int first, int second)
        {
            (layers[first], layers[second]) = (layers[second], layers[first]);
        }

        private static void ChangeLayers(LoogaTerrainSurface surface, string command, int selected,
            Action<List<LoogaTerrainSurface.Layer>> change)
        {
            var layers = new List<LoogaTerrainSurface.Layer>(surface.Layers);
            change(layers);
            Undo.RecordObject(surface, command);
            surface.SetLayers(layers);
            EditorUtility.SetDirty(surface);
            SessionState.SetInt(LayerKey(surface), Mathf.Max(selected, 0));
            // The number of controls changed.
            GUIUtility.ExitGUI();
        }

        /// <summary>
        /// Counts the first layers that the loaded terrains use. A terrain that does not match the surface does not count,
        /// so that the order can be corrected.
        /// </summary>
        internal static int CountLockedLayers(LoogaTerrainSurface surface)
        {
            int locked = 0;
            foreach (LoogaTerrainTile tile in LoogaTerrainTile.ActiveTiles)
            {
                if (tile.Surface.Surface != surface || !tile.TryGetComponent(out UnityEngine.Terrain terrain) ||
                    !terrain.terrainData) continue;

                TerrainLayer[] layers = terrain.terrainData.terrainLayers;
                if (layers.Length > locked && surface.MatchesLayers(layers, out _))
                {
                    locked = layers.Length;
                }
            }
            return locked;
        }

        // The albedo that the array builder uses.
        private static Texture2D FindAlbedo(LoogaTerrainSurface.Layer layer)
        {
            if (layer.Sources.Albedo) return layer.Sources.Albedo;
            return layer.UseTerrainLayerMaps && layer.TerrainLayer ? layer.TerrainLayer.diffuseTexture : null;
        }

        private static string LayerKey(LoogaTerrainSurface surface)
        {
            return StateKey + "Layer." + surface.name;
        }
        #endregion

        #region Features
        private List<TerrainFeature> CreateFeatures()
        {
            const string bumps = "Bumps";
            const string edges = "Layer Edges And Slopes";
            const string distance = "Repetition And Distance";
            return new List<TerrainFeature>
            {
                CreateFeature(bumps, "Displacement Mapping", "_displacement", "Real bumps in the ground near the camera.",
                    "height relief fade start end"),
                CreateFeature(bumps, "Parallax Occlusion Mapping", "_parallax", "Ground textures that look deep, without real bumps.",
                    "depth relief steps shadow strength softness fade start end"),
                CreateFeature(edges, "Triplanar Mapping", "_triplanar", "Textures from the side on steep ground, so they do not stretch.",
                    "mode contrast slope start range steep slopes", DrawTriplanar),
                CreateFeature(edges, "Height Noise", "_antiTiling._noiseHeight", "Noise in the layer heights, so the edges between " +
                    "layers are irregular. It needs a blend mode that uses the heights.", "noise height size amplitude edge"),
                CreateFeature(edges, "Control Noise", "_antiTiling._controlNoise", "Moves the edges between layers a little, so they " +
                    "do not follow the pixels of the paint.", "size strength edge"),
                new()
                {
                    Group = distance, Title = "Stochastic Sampling", Keywords = "cell scale contrast anti-tiling repetition",
                    Tooltip = "Mixes moved copies of each texture, so the repeat does not show. A layer can turn it off.",
                    IsOn = () => serializedObject.FindProperty("_stochastic").boolValue,
                    Switch = isOn => serializedObject.FindProperty("_stochastic").boolValue = isOn,
                    Draw = () => Draw("_stochasticCellScale", "_stochasticContrast")
                },
                CreateFeature(distance, "Distance Resample", "_antiTiling._distanceResample", "A larger copy of each texture on far ground.",
                    "maps uv scale fade mip albedo blend octaves strength anti-tiling repetition", DrawDistanceResample),
                CreateFeature(distance, "Detail Noise", "_antiTiling._detailNoise", "A small noise texture near the camera.",
                    "size strength fade distance anti-tiling repetition"),
                CreateFeature(distance, "Distance Noise", "_antiTiling._distanceNoise", "A large noise texture on far ground.",
                    "size strength fade start range anti-tiling repetition"),
                new()
                {
                    Group = distance, Title = "Normal Noise", Keywords = "count normal map size strength anti-tiling repetition",
                    Tooltip = "Up to three more normal maps over all layers, for example ripples on sand.",
                    IsOn = () => ReadNormalNoises() != 0,
                    Switch = isOn => WriteNormalNoises(Remember("Normal Noise", ReadNormalNoises(), isOn, 1)),
                    Draw = DrawNormalNoise
                },
                CreateFeature(distance, "Far Detail", "_farDetail", "Rock bands and curvature on ground that is too far for texture detail.",
                    "strata slope thickness warp strength relief curvature fade"),
                new()
                {
                    Group = ColorGroup, Title = "World Color", Keywords = "blend multiply overlay near far strength fade slope",
                    Tooltip = "Colors the ground with the color map of Ground Tint.",
                    IsOn = () => FindWorldColorBlend().intValue != (int)LoogaTerrainSurface.WorldColorBlend.Off,
                    Switch = isOn => FindWorldColorBlend().intValue = Remember("World Color", FindWorldColorBlend().intValue, isOn,
                        (int)LoogaTerrainSurface.WorldColorBlend.Overlay),
                    Draw = () =>
                    {
                        LoogaTerrainEditor.DrawChildren(serializedObject.FindProperty("_worldColor"));
                        DrawGroundTintNote("World Color");
                    }
                },
                CreateFeature(ColorGroup, "Ground Cover", "_groundCover", "The ground takes the color of its plants where the plants end.",
                    "canopy soil coverage shade distance", cover =>
                    {
                        LoogaTerrainEditor.DrawChildren(cover, "_enabled");
                        DrawGroundTintNote("Ground Cover");
                    }),
                CreateFeature(ColorGroup, "Wetness And Wear", "_fields", "Wet, worn and dusty places that follow the shape of the terrain.",
                    "channel rim foot deposition darkening smoothness")
            };
        }

        // A feature with a switch in its own settings.
        private TerrainFeature CreateFeature(string group, string title, string path, string tooltip, string keywords,
            Action<SerializedProperty> draw = null)
        {
            return new TerrainFeature
            {
                Group = group, Title = title, Tooltip = tooltip, Keywords = keywords,
                IsOn = () => serializedObject.FindProperty(path + "._enabled").boolValue,
                Switch = isOn => serializedObject.FindProperty(path + "._enabled").boolValue = isOn,
                Draw = () =>
                {
                    SerializedProperty feature = serializedObject.FindProperty(path);
                    if (draw != null)
                    {
                        draw(feature);
                        return;
                    }
                    LoogaTerrainEditor.DrawChildren(feature, "_enabled");
                }
            };
        }

        // The switch of a feature whose setting also has the value off (0). Returns the new value of the setting: the value
        // before the feature turned off, or the default.
        private int Remember(string feature, int value, bool isOn, int defaultValue)
        {
            string key = StateKey + feature + "." + target.name;
            if (isOn) return SessionState.GetInt(key, defaultValue);

            SessionState.SetInt(key, value);
            return 0;
        }

        private static void DrawTriplanar(SerializedProperty triplanar)
        {
            bool blendsHeight = Shows(triplanar.FindPropertyRelative("_mode"), LoogaTerrainSurface.TriplanarMode.HeightBlended);
            LoogaTerrainEditor.DrawChildren(triplanar, "_enabled", blendsHeight ? null : "_heightBlendContrast");
        }

        // The normal noises that are on, as one bit for each.
        private int ReadNormalNoises()
        {
            int noises = 0;
            for (int index = 0; index < NormalNoises.Length; index++)
            {
                if (serializedObject.FindProperty(NormalNoises[index] + "._enabled").boolValue)
                {
                    noises |= 1 << index;
                }
            }
            return noises;
        }

        private void WriteNormalNoises(int noises)
        {
            for (int index = 0; index < NormalNoises.Length; index++)
            {
                serializedObject.FindProperty(NormalNoises[index] + "._enabled").boolValue = (noises & 1 << index) != 0;
            }
        }

        private void DrawNormalNoise()
        {
            int noises = ReadNormalNoises();
            int count = 1;
            while (noises >> count != 0)
            {
                count++;
            }
            int next = EditorGUILayout.IntSlider(new GUIContent("Count", "Number of normal maps."), count, 1, NormalNoises.Length);
            if (next != count)
            {
                WriteNormalNoises((1 << next) - 1);
            }
            for (int index = 0; index < next; index++)
            {
                SerializedProperty noise = serializedObject.FindProperty(NormalNoises[index]);
                EditorGUILayout.LabelField("Normal Map " + (index + 1), EditorStyles.boldLabel);
                // A script can turn off one before the last. Only such a map shows a switch of its own.
                bool isGap = noises != 0 && next == count && !noise.FindPropertyRelative("_enabled").boolValue;
                LoogaTerrainEditor.DrawChildren(noise, isGap ? null : "_enabled");
            }
        }

        private static void DrawDistanceResample(SerializedProperty resample)
        {
            SerializedProperty Find(string name) => resample.FindPropertyRelative(name);

            SerializedProperty maps = Find("_maps");
            SerializedProperty fade = Find("_fade");
            SerializedProperty blend = Find("_albedoBlend");
            LoogaGUILayout.PropertyField(maps);
            LoogaGUILayout.PropertyField(Find("_uvScale"));
            LoogaGUILayout.PropertyField(fade);
            if (Shows(fade, LoogaTerrainSurface.ResampleFade.CrossFade, LoogaTerrainSurface.ResampleFade.Noise))
            {
                LoogaGUILayout.PropertyField(Find("_fadeStart"));
                LoogaGUILayout.PropertyField(Find("_fadeEnd"));
            }
            if (Shows(fade, LoogaTerrainSurface.ResampleFade.Noise))
            {
                LoogaGUILayout.PropertyField(Find("_noiseSize"));
                LoogaGUILayout.PropertyField(Find("_noiseStrength"));
            }
            if (Shows(fade, LoogaTerrainSurface.ResampleFade.Mip))
            {
                LoogaGUILayout.PropertyField(Find("_mipFade"));
            }
            // The blend also selects how the normal changes.
            LoogaGUILayout.PropertyField(blend);
            if (Shows(blend, LoogaTerrainSurface.ResampleAlbedoBlend.Detail))
            {
                LoogaGUILayout.PropertyField(Find("_octaves"));
            }
            if (Shows(maps, LoogaTerrainSurface.ResampleMaps.Albedo, LoogaTerrainSurface.ResampleMaps.Both))
            {
                LoogaGUILayout.PropertyField(Find("_albedoStrength"));
            }
            if (Shows(maps, LoogaTerrainSurface.ResampleMaps.Normal, LoogaTerrainSurface.ResampleMaps.Both))
            {
                LoogaGUILayout.PropertyField(Find("_normalStrength"));
            }
        }

        private SerializedProperty FindWorldColorBlend()
        {
            return serializedObject.FindProperty("_worldColor._blend");
        }

        // World Color and Ground Cover read the maps of Ground Tint.
        private static void DrawGroundTintNote(string feature)
        {
            LoogaTerrain terrain = LoogaTerrain.Main;
            if (!terrain || terrain.UseGroundTint) return;

            EditorGUILayout.LabelField(feature + " needs Ground Tint, which is off.",
                EditorStyles.wordWrappedMiniLabel);
        }
        #endregion

        #region Fields
        private void Draw(params string[] names)
        {
            foreach (string name in names)
            {
                LoogaGUILayout.PropertyField(serializedObject.FindProperty(name), true);
            }
        }

        // True when the property has one of the values. Different values of more than one object show all settings.
        private static bool Shows<T>(SerializedProperty property, params T[] values) where T : Enum
        {
            return property.hasMultipleDifferentValues || Array.Exists(values, value =>
                Convert.ToInt32(value) == property.intValue);
        }
        #endregion

        #region Texture arrays
        // Shows the texture arrays at the top only while they are not ready.
        private void DrawProblem()
        {
            // The place of the state must not change between the layout and the drawing.
            if (Event.current.type == EventType.Layout)
            {
                _needsWork = NeedsWork((LoogaTerrainSurface)target);
            }
            if (_needsWork)
            {
                DrawArrayState((LoogaTerrainSurface)target);
            }
        }

        // True when the texture arrays are not ready.
        private static bool NeedsWork(LoogaTerrainSurface surface)
        {
            return LoogaTerrainSurfaceAutoBuild.IsBuilding(surface, out _, out _)
                || LoogaTerrainSurfaceAutoBuild.HasFailed(surface)
                || !LoogaTerrainSurfaceAutoBuild.TryGetStatus(surface, out Status status, out _)
                || status.State != ArrayState.UpToDate;
        }

        private static void DrawArrayState(LoogaTerrainSurface surface)
        {
            if (LoogaTerrainSurfaceAutoBuild.IsBuilding(surface, out float progress, out string description))
            {
                Rect bar = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
                EditorGUI.ProgressBar(bar, progress, description);
                if (GUILayout.Button("Cancel"))
                {
                    LoogaTerrainSurfaceAutoBuild.Cancel();
                }
                return;
            }
            if (!LoogaTerrainSurfaceAutoBuild.TryGetStatus(surface, out Status status, out string error))
            {
                EditorGUILayout.HelpBox("Cannot check the arrays. " + error, MessageType.Warning);
                return;
            }
            bool failed = LoogaTerrainSurfaceAutoBuild.HasFailed(surface);
            if (status.State == ArrayState.UpToDate && !failed)
            {
                EditorGUILayout.LabelField(Describe(surface, status), EditorStyles.wordWrappedMiniLabel);
            }
            else
            {
                EditorGUILayout.HelpBox(Describe(surface, status), failed ? MessageType.Error : MessageType.Warning);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("Rebuild", "Build the arrays of the selected layout now. Layers in " +
                        "the slice cache are copied, the other layers are packed from the source maps."), GUILayout.Width(100f)))
                {
                    LoogaTerrainSurfaceAutoBuild.Rebuild(surface);
                }
            }
        }

        private static string Describe(LoogaTerrainSurface surface, Status status)
        {
            string memory = (status.GpuBytes / (1024.0 * 1024.0)).ToString("F1") + " MB GPU memory";
            string work = status.LayersToPack == 0
                ? "All " + status.LayerCount + " layers are in the slice cache."
                : status.LayersToPack + " of " + status.LayerCount + " layers need packing from the source maps.";
            string next = surface.AutoRebuild ? "The build starts automatically." : "Auto Rebuild is off. Use Rebuild.";
            if (LoogaTerrainSurfaceAutoBuild.HasFailed(surface))
            {
                next = "The last build failed (see the console). Fix the problem, then use Rebuild.";
            }
            switch (status.State)
            {
                case ArrayState.UpToDate:
                    return status.Layout + " arrays are up to date. " + memory + ".";
                case ArrayState.Unassigned:
                    return status.Layout + " arrays are up to date but not assigned. They are assigned automatically.";
                case ArrayState.OutOfDate:
                    return status.Layout + " arrays are out of date. " + work + " " + next;
                default:
                    return status.Layout + " arrays do not exist (" + memory + " when built). " + work + " " + next;
            }
        }
        #endregion
    }
}
