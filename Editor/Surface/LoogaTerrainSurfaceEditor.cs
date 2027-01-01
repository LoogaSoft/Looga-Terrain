using System;
using System.Collections.Generic;
using LoogaSoft.Inspector.Editor;
using LoogaSoft.Terrain.Editor;
using UnityEditor;
using UnityEngine;
using ArrayState = LoogaSoft.Terrain.Surface.Editor.LoogaTerrainSurfaceArrayBuilder.ArrayState;
using Status = LoogaSoft.Terrain.Surface.Editor.LoogaTerrainSurfaceArrayBuilder.Status;

namespace LoogaSoft.Terrain.Surface.Editor
{
    /// <summary>A group of the surface settings below one heading.</summary>
    internal enum SurfacePart
    {
        Textures,
        Blending,
        Bumps,
        Detail,
        Color
    }

    /// <summary>
    /// Inspector of a Looga terrain surface. Looga Terrain shows the same three tabs: Textures, Shading and Layers. A mode
    /// shows only its own values. The Layers tab shows one layer at a time. The array builder owns the texture arrays, so the inspector shows only their build state, a progress bar while a
    /// build runs, and a Rebuild button.
    /// </summary>
    [CustomEditor(typeof(LoogaTerrainSurface))]
    internal sealed class LoogaTerrainSurfaceEditor : UnityEditor.Editor
    {
        /// <summary>The parts of the Textures tab.</summary>
        internal static readonly SurfacePart[] TextureParts = { SurfacePart.Textures, SurfacePart.Blending };
        /// <summary>The parts of the Shading tab.</summary>
        internal static readonly SurfacePart[] ShadingParts = { SurfacePart.Bumps, SurfacePart.Detail, SurfacePart.Color };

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
        private const int ShadingTab = 1;
        private const int LayersTab = 2;
        private const float PreviewSize = 160f;
        private const float ArrowWidth = 28f;
        private static readonly string[] Tabs = { "Textures", "Shading", "Layers" };
        private static readonly int[] Resolutions = { 256, 512, 1024, 2048, 4096 };
        private static readonly GUIContent[] ResolutionLabels =
        {
            new("256"), new("512"), new("1024"), new("2048"), new("4096")
        };

        private bool _needsWork;
        private int _lockedLayers;

        // The auto build checks only loaded surfaces. A surface that only this inspector loads is checked now.
        private void OnEnable()
        {
            LoogaTerrainSurfaceAutoBuild.QueueLoaded((LoogaTerrainSurface)target);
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

            if (next == LayersTab)
            {
                DrawLayer();
            }
            else
            {
                DrawParts(next == ShadingTab ? ShadingParts : TextureParts);
            }
        }

        /// <summary>Draws parts of the surface settings below their headings, and the debug view.</summary>
        /// <param name="parts">The parts of the tab.</param>
        /// <param name="drawWorld">Draws the settings of Looga Terrain that belong to a part, or null.</param>
        internal void DrawParts(SurfacePart[] parts, Action<SurfacePart> drawWorld = null)
        {
            serializedObject.Update();
            DrawProblem();
            foreach (SurfacePart part in parts)
            {
                // The Textures tab already has the name of its first part.
                if (part != SurfacePart.Textures)
                {
                    EditorGUILayout.Space();
                    EditorGUILayout.LabelField(part.ToString(), EditorStyles.boldLabel);
                }
                DrawContent(part, drawWorld);
            }
            EditorGUILayout.Space();
            Draw("_debugView");
            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>Draws one part of the surface settings without its heading.</summary>
        internal void DrawPart(SurfacePart part)
        {
            serializedObject.Update();
            DrawProblem();
            DrawContent(part, null);
            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>Draws the selector of the debug view.</summary>
        internal void DrawDebugView()
        {
            serializedObject.Update();
            Draw("_debugView");
            serializedObject.ApplyModifiedProperties();
        }

        private void DrawContent(SurfacePart part, Action<SurfacePart> drawWorld)
        {
            switch (part)
            {
                case SurfacePart.Textures:
                    DrawTextures();
                    drawWorld?.Invoke(part);
                    break;
                case SurfacePart.Blending:
                    DrawBlending();
                    break;
                case SurfacePart.Bumps:
                    DrawFeature("_displacement", "Displacement Mapping");
                    DrawFeature("_parallax", "Parallax Occlusion Mapping");
                    break;
                case SurfacePart.Detail:
                    DrawDetail();
                    break;
                case SurfacePart.Color:
                    Draw("_saturationLuminance");
                    drawWorld?.Invoke(part);
                    DrawColor();
                    break;
            }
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

        #region Parts
        private void DrawTextures()
        {
            SerializedProperty packing = serializedObject.FindProperty("_packing");
            LoogaGUILayout.PropertyField(packing);
            EditorGUILayout.IntPopup(serializedObject.FindProperty("_arrayResolution"), ResolutionLabels, Resolutions);
            Draw("_worldUVScale", "_worldUVOffset");
            Draw("_arrayAnisoLevel", "_mipContrast", "_mipBias");
            if (Shows(packing, LoogaTerrainSurface.PackingLayout.Quality))
            {
                Draw("_compressionQuality");
            }
            Draw("_generateMissingFromNormal", "_autoRebuild");
            if (!_needsWork)
            {
                DrawArrayState((LoogaTerrainSurface)target);
            }
        }

        // Each mode shows only the values that the shader reads for it (LoogaBlendWeights).
        private void DrawBlending()
        {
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
                Draw("_edgeWidth");
            }
            if (Shows(mode, LoogaTerrainSurface.BlendMode.VariancePreserving))
            {
                Draw("_varianceGainLimit");
            }
            DrawFeature("_triplanar", "Triplanar Mapping", DrawTriplanar);
            LoogaTerrainEditor.DrawFoldout("Edge Noise", false, () =>
            {
                if (Shows(mode, LoogaTerrainSurface.BlendMode.CrispEdge))
                {
                    Draw("_edgeNoiseSize", "_edgeNoiseStrength");
                }
                DrawFeature("_antiTiling._noiseHeight", "Noise Height");
                DrawFeature("_antiTiling._controlNoise", "Control Noise");
            });
        }

        private void DrawTriplanar(SerializedProperty triplanar)
        {
            bool blendsHeight = Shows(triplanar.FindPropertyRelative("_mode"), LoogaTerrainSurface.TriplanarMode.HeightBlended);
            LoogaTerrainEditor.DrawChildren(triplanar, "_enabled", blendsHeight ? null : "_heightBlendContrast");
        }

        private void DrawDetail()
        {
            Draw("_fadeDistanceMode");
            LoogaTerrainEditor.DrawFeature("Stochastic Sampling", serializedObject.FindProperty("_stochastic"),
                () => Draw("_stochasticCellScale", "_stochasticContrast"));
            DrawFeature("_antiTiling._distanceResample", "Distance Resample", DrawDistanceResample);
            DrawFeature("_farDetail", "Far Detail");
            LoogaTerrainEditor.DrawFoldout("Noise", false, () =>
            {
                DrawFeature("_antiTiling._detailNoise", "Detail Noise");
                DrawFeature("_antiTiling._distanceNoise", "Distance Noise");
                DrawFeature("_antiTiling._normalNoise1", "Normal Noise 1");
                DrawFeature("_antiTiling._normalNoise2", "Normal Noise 2");
                DrawFeature("_antiTiling._normalNoise3", "Normal Noise 3");
            });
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

        private void DrawColor()
        {
            LoogaTerrainEditor.DrawFoldout("World Color", false, DrawWorldColor);
            DrawFeature("_groundCover", "Ground Cover");
            DrawGroundTintNote();
            DrawFeature("_fields", "Wetness And Wear");
        }

        private void DrawWorldColor()
        {
            SerializedProperty color = serializedObject.FindProperty("_worldColor");
            SerializedProperty blend = color.FindPropertyRelative("_blend");
            LoogaGUILayout.PropertyField(blend);
            if (Shows(blend, LoogaTerrainSurface.WorldColorBlend.Off) && !blend.hasMultipleDifferentValues) return;

            LoogaTerrainEditor.DrawChildren(color, "_blend");
        }

        // World Color and Ground Cover read the maps of Ground Tint.
        private static void DrawGroundTintNote()
        {
            LoogaTerrain terrain = LoogaTerrain.Main;
            if (!terrain || terrain.UseGroundTint) return;

            EditorGUILayout.LabelField("World Color and Ground Cover need Ground Tint, which is off.",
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

        private void DrawFeature(string path, string title, Action<SerializedProperty> content = null)
        {
            SerializedProperty feature = serializedObject.FindProperty(path);
            LoogaTerrainEditor.DrawFeature(title, feature.FindPropertyRelative("_enabled"), () =>
            {
                if (content != null)
                {
                    content(feature);
                    return;
                }
                LoogaTerrainEditor.DrawChildren(feature, "_enabled");
            });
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
