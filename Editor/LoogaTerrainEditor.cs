using System;
using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Inspector.Editor;
using LoogaSoft.Instancing;
using LoogaSoft.Terrain.Instances;
using LoogaSoft.Terrain.Stamps;
using LoogaSoft.Terrain.Stamps.Editor;
using LoogaSoft.Terrain.Surface;
using LoogaSoft.Terrain.Surface.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>
    /// The inspector of the main terrain control: one tab for each kind of feature, a switch on each feature, and a search
    /// over all tabs.
    /// </summary>
    [CustomEditor(typeof(LoogaTerrain))]
    internal sealed class LoogaTerrainEditor : UnityEditor.Editor
    {
        // A group of settings in a tab. A section with a switch turns its feature on or off. A plain section has no foldout, and
        // only the Overview tab shows its switch.
        private sealed class Section
        {
            public string Tab;
            public string Title;
            public string Group = LoogaTerrainSurfaceEditor.ColorGroup;
            public string Toggle;
            public bool Plain;
            public string Tooltip = string.Empty;
            public string Keywords = string.Empty;
            public Action Draw;
        }

        private const string StateKey = "LoogaSoft.Terrain.LoogaTerrainEditor.";
        internal const string TabKey = StateKey + "Tab";
        internal const string PlantFeatureKey = StateKey + "PlantFeature";
        private const string LayerSurfaceKey = StateKey + "LayerSurface";
        private const float ToggleColumn = 58f;
        private const string PlantGroup = "Plants And Objects";
        private const string EffectGroup = "Effects";
        private const string PlantKeywords = "draw distance fade lod bias decorative density falloff minimum size cast shadows " +
            "shadow distance motion cascades overrides own settings";
        private static readonly string[] Tabs = { "Overview", "Stamps", "Textures", "Shading", "Layers", "Plants", "Rendering" };
        // Without a gust amplitude, the shaders do not read the other gust settings.
        private static readonly string[] WindWithoutGusts =
        {
            "Volumes", "GustFrequency", "GustWavelength", "GustSize", "GustCoverage", "GustWaves"
        };
        private static readonly string[] GroupToggles = { "Plants", "VirtualTexture", "CastShadows", "Collider" };
        private static readonly GUIContent[] GroupHeaders =
        {
            new("Plants"),
            new("VT", "Virtual texturing: the finished ground is kept in pages and used again, not calculated for each frame."),
            new("Shadows"), new("Collider")
        };

        private readonly Dictionary<UnityEngine.Object, UnityEditor.Editor> _editors = new();
        private readonly Dictionary<UnityEngine.Object, SerializedObject> _serialized = new();
        private List<Section> _sections;
        private PlantCatalogPanel _plants;
        private List<TerrainFeature> _plantFeatures;
        // Null when the terrain has no stamps.
        private StampsPanel _stamps;
        private GameObject _owner;
        private string _search = string.Empty;
        private string _report;

        private LoogaTerrain World => (LoogaTerrain)target;

        internal IReadOnlyList<TerrainFeature> PlantFeatures => _plantFeatures;

        internal string Search
        {
            set => _search = value;
        }

        #region Built-in
        private void OnEnable()
        {
            _plants = new PlantCatalogPanel(World, Repaint);
            _plants.Open();
            _owner = World.gameObject;
            FindStamps();
            _sections = new List<Section>
            {
                new() { Tab = "Stamps", Title = "Stamps", Draw = DrawStamps,
                    Keywords = "live update rebuild add height texture objects clear spline path pads biome" },
                new() { Tab = "Textures", Title = "Surface", Plain = true, Draw = DrawSurfaceField, Keywords = "asset" },
                new() { Tab = "Textures", Title = "Textures", Plain = true, Draw = () => FindSurfaceEditor()?.DrawTextures(),
                    Keywords = "resolution packing mip anisotropic contrast bias tiling uv scale rebuild" },
                new() { Tab = "Textures", Title = "Virtual Texturing", Toggle = "_useVirtualTexture", Draw = DrawVirtualTexture,
                    Tooltip = "Keeps the finished ground in pages and uses it again.", Keywords = "pages in use waiting memory cache size" },
                new() { Tab = "Textures", Title = "Blending", Plain = true, Draw = () => FindSurfaceEditor()?.DrawBlending(),
                    Keywords = "blend mode layers per pixel height contrast reach hybrid distances crisp edge noise width" },
                new() { Tab = "Shading", Title = "Shading", Plain = true, Draw = () => FindSurfaceEditor()?.DrawShadingOptions(),
                    Keywords = "debug view fade distance mode" },
                new() { Tab = "Shading", Title = "Ground Tint", Toggle = "_useGroundTint",
                    Tooltip = "The maps that give the ground and the far plants their color.",
                    Draw = () => DrawChildren(serializedObject.FindProperty("_groundTint")),
                    Keywords = "color map maps far plant canopy grass saturation scale" },
                new() { Tab = "Layers", Title = "Layers", Plain = true, Draw = DrawLayers,
                    Keywords = "add remove move order texture maps albedo normal height smoothness roughness occlusion metallic channel tiling uv scale " +
                        "offset rotation stochastic color tint brightness contrast saturation displacement scale parallax height blend " +
                        "anti-tiling noise resample strength world color ground cover object dust" },
                new() { Tab = "Plants", Title = "Plants", Toggle = "_renderPlants", Plain = true, Draw = DrawPlants,
                    Keywords = "vegetation preview material profile asset" },
                new() { Tab = "Plants", Title = "Grass And Small Plants", Group = PlantGroup, Draw = () => DrawKind(VegetationKind.Detail),
                    Tooltip = "The details of the terrains.", Keywords = PlantKeywords },
                new() { Tab = "Plants", Title = "Trees", Group = PlantGroup, Draw = () => DrawKind(VegetationKind.Tree),
                    Tooltip = "The trees of the terrains.", Keywords = PlantKeywords },
                new() { Tab = "Plants", Title = "Objects", Group = PlantGroup, Draw = () => DrawKind(VegetationKind.Object),
                    Tooltip = "The objects that stamps and instance sets place.",
                    Keywords = PlantKeywords + " placed stamps rocks instances count colliders" },
                new() { Tab = "Plants", Title = "Wind", Group = EffectGroup, Toggle = "_useWind", Draw = DrawWind,
                    Tooltip = "The direction and the strength of the wind for all plants.",
                    Keywords = "direction strength gust lean waves" },
                new() { Tab = "Plants", Title = "Color Grades", Group = EffectGroup, Toggle = "_useGrades", Draw = DrawGrades,
                    Tooltip = "Other colors for the plants, by group or by region.",
                    Keywords = "shades hue saturation region subsurface grade backlight share" },
                new() { Tab = "Plants", Title = "Moss And Snow", Group = EffectGroup, Toggle = "_useCovering", Draw = DrawCovering,
                    Tooltip = "Two coverings on plants and rocks.", Keywords = "covering region mask layers amount noise" },
                new() { Tab = "Plants", Title = "Canopy Shade", Group = EffectGroup, Toggle = "_useCanopyShade",
                    Tooltip = "Less sky light below the crowns of the trees.",
                    Draw = () => DrawChildren(serializedObject.FindProperty("_canopyShade")),
                    Keywords = "sky occlusion darkest distance" },
                new() { Tab = "Rendering", Title = "Terrain Rendering", Toggle = "_renderTerrain", Plain = true, Draw = DrawDetail,
                    Keywords = "terrain detail pixel error pixels shadow texel error shadow error texels shadows" }
            };
            _plantFeatures = _sections.Where(section => section.Tab == "Plants" && !section.Plain).Select(CreateFeature).ToList();
        }

        private void OnDisable()
        {
            _plants.Close();
            _stamps?.Close();
            // Without Looga Terrain, the Inspector must show the stamp world again.
            LoogaStampWorldEditor.UpdateVisibility(_owner);
            foreach (UnityEditor.Editor editor in _editors.Values)
            {
                DestroyImmediate(editor);
            }
            _editors.Clear();
            _serialized.Clear();
        }

        public override bool RequiresConstantRepaint()
        {
            // The surface shows the progress of its texture build.
            return _editors.Values.Any(editor => editor && editor.RequiresConstantRepaint());
        }

        public override void OnInspectorGUI()
        {
            LoogaBanner.DrawFor(target.GetType());
            serializedObject.Update();
            if (Event.current.type == EventType.Layout)
            {
                FindStamps();
            }
            _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField);
            int tab = SessionState.GetInt(TabKey, 0);
            int next = LoogaGUILayout.Tabs(tab, Tabs, StateKey + "Tabs");
            if (next != tab)
            {
                SessionState.SetInt(TabKey, next);
                _search = string.Empty;
                GUIUtility.keyboardControl = 0;
            }

            if (!string.IsNullOrWhiteSpace(_search))
            {
                DrawSearch(_search.Trim());
            }
            else if (next == 0)
            {
                DrawOverview();
            }
            else if (Tabs[next] == "Stamps")
            {
                DrawStamps();
            }
            else if (Tabs[next] == "Textures")
            {
                DrawTexturesTab();
            }
            else if (Tabs[next] == "Shading")
            {
                DrawShadingTab();
            }
            else if (Tabs[next] == "Plants")
            {
                DrawPlants();
                TerrainFeatureList.Draw(_plantFeatures, PlantFeatureKey);
            }
            else
            {
                foreach (Section section in _sections.Where(item => item.Tab == Tabs[next]))
                {
                    DrawSection(section);
                }
            }
            // OnValidate applies the change to all terrains in the next editor update.
            HierarchySafeUndo.Apply(serializedObject);
        }
        #endregion

        #region Overview
        private void DrawOverview()
        {
            DrawStatus();
            DrawMissingDepth();
            SerializedProperty groups = serializedObject.FindProperty("_groups");
            DrawFoldout("Terrains", true, () => DrawGroups(groups));
            DrawFoldout("Features", true, DrawFeatures);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Add Terrain", "Makes a new terrain beside the last one, with the same size.")))
            {
                Run(LoogaTerrainSetupUtility.AddTerrain);
            }
            if (GUILayout.Button(new GUIContent("Connect Scene", "Connects all terrains of the scene.")))
            {
                Run(LoogaTerrainSetupUtility.Configure);
            }
            if (GUILayout.Button(new GUIContent("Graphics Options", "Opens the quality settings of the players.")))
            {
                EditorApplication.ExecuteMenuItem("Window/LoogaSoft/Graphics Options");
            }
            EditorGUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(_report))
            {
                EditorGUILayout.LabelField(_report, EditorStyles.wordWrappedMiniLabel);
            }
        }

        // The button changes the component itself, so the serialized copy must be saved before and read again after.
        private void Run(Func<LoogaTerrain, string> action)
        {
            HierarchySafeUndo.Apply(serializedObject);
            _report = action(World);
            serializedObject.Update();
            GUIUtility.ExitGUI();
        }

        private void DrawStatus()
        {
            int terrains = 0;
            string problem = _stamps?.FindProblem() ?? World.GroundCache?.Diagnostic;
            foreach (LoogaTerrainTile tile in LoogaTerrainTile.ActiveTiles)
            {
                if (tile.World != World) continue;

                terrains++;
                problem = string.IsNullOrEmpty(problem) ? FindProblem(tile) : problem;
            }
            if (!World.isActiveAndEnabled)
            {
                EditorGUILayout.HelpBox("Looga Terrain is off. Unity draws the terrains.", MessageType.Warning);
            }
            else if (terrains == 0)
            {
                EditorGUILayout.HelpBox("No terrain uses these settings. Press Connect Scene.", MessageType.Info);
            }
            else if (!string.IsNullOrEmpty(problem))
            {
                EditorGUILayout.HelpBox(problem, MessageType.Warning);
            }
            else
            {
                EditorGUILayout.LabelField(terrains + (terrains == 1 ? " terrain" : " terrains") +
                    (_stamps == null ? string.Empty : ", " + _stamps.ActiveStamps + " active stamps"),
                    EditorStyles.wordWrappedMiniLabel);
            }
        }

        /// <summary>Gets the first message of a terrain part that cannot run, or null.</summary>
        internal static string FindProblem(LoogaTerrainTile tile)
        {
            string problem = tile.Surface.Enabled ? tile.Surface.Diagnostic : null;
            if (string.IsNullOrEmpty(problem) && tile.Renderer.Enabled) problem = tile.Renderer.Diagnostic;
            if (string.IsNullOrEmpty(problem) && tile.VirtualTexture.Enabled) problem = tile.VirtualTexture.Diagnostic;
            if (string.IsNullOrEmpty(problem) && tile.Plants.Enabled) problem = tile.Plants.Diagnostic;
            return string.IsNullOrEmpty(problem) ? null : tile.name + ": " + problem;
        }

        private void DrawGroups(SerializedProperty groups)
        {
            Rect header = EditorGUILayout.GetControlRect();
            var notes = new string[GroupToggles.Length];
            for (int column = 0; column < GroupHeaders.Length; column++)
            {
                string off = FindOffSwitch(GroupToggles[column]);
                notes[column] = off == null ? null : "No effect while " + off + " is off.";
                using (new EditorGUI.DisabledScope(off != null))
                {
                    GUI.Label(ToggleRect(header, column), off == null
                        ? GroupHeaders[column]
                        : new GUIContent(GroupHeaders[column].text, (notes[column] + " " + GroupHeaders[column].tooltip).Trim()),
                        EditorStyles.centeredGreyMiniLabel);
                }
            }
            int removed = -1;
            for (int index = 0; index < groups.arraySize; index++)
            {
                SerializedProperty group = groups.GetArrayElementAtIndex(index);
                Rect row = EditorGUILayout.GetControlRect();
                float toggles = ToggleColumn * GroupToggles.Length + 22f;
                LoogaGUI.PropertyField(new Rect(row.x, row.y, row.width - toggles, row.height),
                    group.FindPropertyRelative("Root"), GUIContent.none);
                for (int column = 0; column < GroupToggles.Length; column++)
                {
                    SerializedProperty toggle = group.FindPropertyRelative(GroupToggles[column]);
                    Rect cell = ToggleRect(row, column);
                    cell.x += cell.width * 0.5f - 7f;
                    cell.width = 16f;
                    EditorGUI.BeginChangeCheck();
                    bool enabled;
                    using (new EditorGUI.DisabledScope(notes[column] != null))
                    {
                        enabled = EditorGUI.Toggle(cell, toggle.boolValue);
                    }
                    GUI.Label(cell, new GUIContent(string.Empty, notes[column]));
                    if (!EditorGUI.EndChangeCheck()) continue;

                    toggle.boolValue = enabled;
                    if (enabled && GroupToggles[column] == "Collider")
                    {
                        AddColliders((Transform)group.FindPropertyRelative("Root").objectReferenceValue);
                    }
                }
                if (GUI.Button(new Rect(row.xMax - 18f, row.y, 18f, row.height), new GUIContent("−",
                        "Removes the group. The terrains stay."), EditorStyles.miniButton))
                {
                    removed = index;
                }
            }
            if (removed >= 0)
            {
                groups.DeleteArrayElementAtIndex(removed);
            }
            if (GUILayout.Button(new GUIContent("Add Group", "A group sets the features of all terrains below one object.")))
            {
                groups.InsertArrayElementAtIndex(groups.arraySize);
                SerializedProperty added = groups.GetArrayElementAtIndex(groups.arraySize - 1);
                added.FindPropertyRelative("Root").objectReferenceValue = null;
                added.FindPropertyRelative("Surface").objectReferenceValue = null;
                foreach (string toggle in GroupToggles)
                {
                    added.FindPropertyRelative(toggle).boolValue = true;
                }
            }
        }

        // The main switch that makes a column of the groups do nothing, or null. The checkboxes keep their values.
        private string FindOffSwitch(string toggle)
        {
            switch (toggle)
            {
                case "Plants":
                    return IsOn("_renderPlants") ? null : "Plants";
                case "VirtualTexture":
                    if (!IsOn("_useVirtualTexture")) return "Virtual Texturing";
                    return IsOn("_renderTerrain") ? null : "Terrain Rendering";
                default:
                    return null;
            }
        }

        private bool IsOn(string path)
        {
            return serializedObject.FindProperty(path).boolValue;
        }

        private static Rect ToggleRect(Rect row, int column)
        {
            float start = row.xMax - 22f - ToggleColumn * (GroupToggles.Length - column);
            return new Rect(start, row.y, ToggleColumn, row.height);
        }

        private static void AddColliders(Transform root)
        {
            if (!root) return;

            foreach (UnityEngine.Terrain terrain in root.GetComponentsInChildren<UnityEngine.Terrain>(true))
            {
                if (terrain.TryGetComponent(out TerrainCollider _)) continue;

                Undo.AddComponent<TerrainCollider>(terrain.gameObject).terrainData = terrain.terrainData;
            }
        }

        private void DrawFeatures()
        {
            foreach (Section section in _sections)
            {
                if (section.Toggle == null) continue;

                SerializedProperty toggle = serializedObject.FindProperty(section.Toggle);
                EditorGUILayout.BeginHorizontal();
                toggle.boolValue = EditorGUILayout.ToggleLeft(section.Title, toggle.boolValue);
                if (GUILayout.Button(new GUIContent("Edit", "Opens " + section.Title + " in the " + section.Tab + " tab."),
                        EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                {
                    SessionState.SetInt(TabKey, Array.IndexOf(Tabs, section.Tab));
                    if (section.Tab == "Shading")
                    {
                        SessionState.SetString(LoogaTerrainSurfaceEditor.FeatureKey, section.Title);
                    }
                    else if (section.Tab == "Plants")
                    {
                        SessionState.SetString(PlantFeatureKey, section.Title);
                    }
                }
                EditorGUILayout.EndHorizontal();
            }
        }
        #endregion

        #region Stamps
        // A stamp world can come or go while the inspector is open, for example by an undo.
        private void FindStamps()
        {
            if (_stamps is { HasWorld: true }) return;

            _stamps?.Close();
            _stamps = null;
            var world = World.GetComponentInChildren<LoogaStampWorld>(true);
            if (!world) return;

            _stamps = new StampsPanel(world, Repaint);
            _stamps.Open();
            LoogaStampWorldEditor.UpdateVisibility(_owner);
        }

        private void DrawStamps()
        {
            if (_stamps != null)
            {
                _stamps.Draw();
                return;
            }
            EditorGUILayout.LabelField("Stamps make the heights, layers, plants and objects of the terrains below this object. " +
                "A terrain with content changes only after you add it to the stamps.", EditorStyles.wordWrappedMiniLabel);
            if (!GUILayout.Button("Use Stamps")) return;

            Undo.AddComponent<LoogaStampWorld>(_owner);
            var folder = new GameObject("Stamps");
            folder.transform.SetParent(_owner.transform, false);
            Undo.RegisterCreatedObjectUndo(folder, "Use Stamps");
            GUIUtility.ExitGUI();
        }
        #endregion

        #region Ground
        private void DrawTexturesTab()
        {
            DrawSurfaceField();
            TerrainFeature virtualTexture = CreateFeature(_sections.Find(section => section.Toggle == "_useVirtualTexture"));
            LoogaTerrainSurfaceEditor editor = FindSurfaceEditor();
            if (editor)
            {
                editor.DrawTexturesTab(() => TerrainFeatureList.DrawSingle(virtualTexture));
                return;
            }
            DrawMissingSurface();
            TerrainFeatureList.DrawSingle(virtualTexture);
        }

        private void DrawShadingTab()
        {
            TerrainFeature groundTint = CreateFeature(_sections.Find(section => section.Toggle == "_useGroundTint"));
            LoogaTerrainSurfaceEditor editor = FindSurfaceEditor();
            if (editor)
            {
                editor.DrawShadingTab(groundTint);
                return;
            }
            DrawMissingSurface();
            TerrainFeatureList.DrawSingle(groundTint);
        }

        private TerrainFeature CreateFeature(Section section)
        {
            var feature = new TerrainFeature
            {
                Group = section.Group, Title = section.Title, Tooltip = section.Tooltip, Draw = section.Draw
            };
            if (section.Toggle == null) return feature;

            SerializedProperty toggle = serializedObject.FindProperty(section.Toggle);
            feature.IsOn = () => toggle.boolValue;
            feature.Switch = isOn => toggle.boolValue = isOn;
            return feature;
        }

        private static void DrawMissingSurface()
        {
            EditorGUILayout.LabelField("Looga Terrain has no surface. Choose one in the Textures tab.",
                EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawSurfaceField()
        {
            Draw("_surface", "Surface", "The layers and the look of the ground.");
            DrawGroupSurfaces();
        }

        private LoogaTerrainSurfaceEditor FindSurfaceEditor()
        {
            var surface = serializedObject.FindProperty("_surface").objectReferenceValue as LoogaTerrainSurface;
            return surface ? (LoogaTerrainSurfaceEditor)GetEditor(surface) : null;
        }

        private void DrawLayers()
        {
            List<LoogaTerrainSurface> surfaces = FindSurfaces();
            if (surfaces.Count == 0)
            {
                DrawMissingSurface();
                return;
            }

            int index = Mathf.Clamp(SessionState.GetInt(LayerSurfaceKey, 0), 0, surfaces.Count - 1);
            if (surfaces.Count > 1)
            {
                int next = LoogaGUI.Popup(EditorGUILayout.GetControlRect(),
                    new GUIContent("Surface", "The surface that has the layers."), index,
                    surfaces.Select(surface => surface.name).ToArray());
                if (next != index)
                {
                    index = next;
                    SessionState.SetInt(LayerSurfaceKey, index);
                    GUIUtility.keyboardControl = 0;
                }
            }
            ((LoogaTerrainSurfaceEditor)GetEditor(surfaces[index])).DrawLayer();
        }

        // The main surface first, then the other surfaces of the terrain groups.
        private List<LoogaTerrainSurface> FindSurfaces()
        {
            SerializedProperty groups = serializedObject.FindProperty("_groups");
            var surfaces = new List<LoogaTerrainSurface>();
            Add(serializedObject.FindProperty("_surface"));
            for (int index = 0; index < groups.arraySize; index++)
            {
                Add(groups.GetArrayElementAtIndex(index).FindPropertyRelative("Surface"));
            }
            return surfaces;

            void Add(SerializedProperty property)
            {
                if (property.objectReferenceValue is LoogaTerrainSurface surface && !surfaces.Contains(surface))
                {
                    surfaces.Add(surface);
                }
            }
        }

        private void DrawGroupSurfaces()
        {
            SerializedProperty groups = serializedObject.FindProperty("_groups");
            for (int index = 0; index < groups.arraySize; index++)
            {
                SerializedProperty group = groups.GetArrayElementAtIndex(index);
                UnityEngine.Object root = group.FindPropertyRelative("Root").objectReferenceValue;
                if (!root) continue;

                EditorGUI.indentLevel++;
                LoogaGUILayout.PropertyField(group.FindPropertyRelative("Surface"),
                    new GUIContent(root.name, "Another surface for these terrains. Empty: the surface above."));
                EditorGUI.indentLevel--;
            }
        }

        private void DrawVirtualTexture()
        {
            if (!World.VirtualTextureSettings || !World.VirtualTextureSettings.HasShaders)
            {
                EditorGUILayout.HelpBox("Press Connect Scene in the Overview tab to connect the virtual texture.",
                    MessageType.Info);
                return;
            }

            SerializedObject settings = GetSerialized(World.VirtualTextureSettings);
            settings.Update();
            LoogaGUILayout.PropertyField(settings.FindProperty("_cacheSize"));
            settings.ApplyModifiedProperties();

            LoogaTerrainTile tile = LoogaTerrainTile.ActiveTiles
                .FirstOrDefault(item => item.World == World && item.VirtualTexture.IsActive);
            if (!tile) return;

            VirtualTextureStatistics statistics = tile.VirtualTexture.Statistics;
            EditorGUILayout.LabelField("Pages In Use", statistics.ResidentPages + " of " + statistics.Capacity);
            EditorGUILayout.LabelField("Pages Waiting", statistics.PendingPages.ToString());
            EditorGUILayout.LabelField("Memory", (statistics.CacheBytes + statistics.StagingBytes) / 1048576 + " MB");
            EditorGUILayout.LabelField("Pages Made And Removed", statistics.PageFills + " / " + statistics.Evictions);
            if (!GUILayout.Button("Make All Pages Again")) return;

            foreach (LoogaTerrainTile item in LoogaTerrainTile.ActiveTiles)
            {
                item.VirtualTexture.Invalidate();
            }
        }
        #endregion

        #region Plants
        private void DrawPlants()
        {
            Draw("_renderPlants", "Draw Plants", "Looga draws the trees and the details of the terrains. Off: Unity draws them.");
            Draw("_previewPlantsInEditor", "Preview In Editor", "Draw the Looga plants in the Scene view while you edit.");
            EditorGUILayout.LabelField(TerrainVegetationPreview.GetStatus(World), EditorStyles.wordWrappedMiniLabel);
            Draw("_plantSettings.MaterialProfile", "Material Profile", "Support for plant shaders that need more data, for example " +
                "SpeedTree. Leave it empty if your plants draw correctly.");
            HierarchySafeUndo.Apply(serializedObject);
            _plants.DrawAsset();
            serializedObject.Update();
        }

        // The settings asset has the distances of each kind. The distances of this component apply while it has none.
        private void DrawKind(VegetationKind kind)
        {
            bool isObject = kind == VegetationKind.Object;
            HierarchySafeUndo.Apply(serializedObject);
            _plants.Draw(kind, isObject ? World.ObjectDrawDistance : 0f,
                isObject ? World.ObjectShadowDistance : World.PlantSettings.ShadowDistance);
            serializedObject.Update();
            if (World.VegetationSettings) return;

            EditorGUILayout.LabelField(PlantCatalogPanel.GetAllName(kind), EditorStyles.boldLabel);
            if (isObject)
            {
                Draw("_objectDrawDistance", "Draw Distance", "No placed object draws beyond this distance, in meters.");
                Draw("_objectShadowDistance", "Shadow Distance", "No placed object casts a shadow beyond this distance, in meters.");
            }
            else
            {
                Draw("_plantSettings.ShadowDistance", "Shadow Distance", "No tree and no small plant casts a shadow beyond this " +
                    "distance, in meters.");
            }
            EditorGUILayout.LabelField("Create Plant Settings above for more settings.", EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawWind()
        {
            SerializedProperty wind = serializedObject.FindProperty("_wind");
            bool hasGusts = wind.FindPropertyRelative("GustAmplitude").floatValue > 0f;
            DrawChildren(wind, hasGusts ? new[] { "Volumes" } : WindWithoutGusts);
            Draw("_wind.Volumes", "Local Winds", "Places with another wind direction, at most eight.");
        }

        private void DrawGrades()
        {
            string problem = World.Grades.FindProblem();
            if (problem != null)
            {
                EditorGUILayout.HelpBox("The color grades are off: " + problem, MessageType.Warning);
            }
            Draw("_grades.SubsurfaceGrade", "Subsurface Grade", "How much of the recolor the light that shines through the leaves takes.");
            Draw("_grades.Shades", "Shades", "The recolors. A Vegetation Grade Group on a stamp gives its plants some of them.");
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("By Region", EditorStyles.boldLabel);
            bool hasMap = serializedObject.FindProperty("_grades.RegionMap").objectReferenceValue;
            DrawChildren(serializedObject.FindProperty("_grades"), hasMap
                ? new[] { "SubsurfaceGrade", "Shades" } : new[] { "SubsurfaceGrade", "Shades", "RegionArea", "Regions" });
        }

        private void DrawCovering()
        {
            Draw("_covering.RegionMask", "Region Mask", "Up to four region weights over the world, one in each channel.");
            bool hasMask = serializedObject.FindProperty("_covering.RegionMask").objectReferenceValue;
            if (hasMask)
            {
                Draw("_covering.RegionArea", "Region Area", "World rectangle of the region mask: X, Z, width, depth.");
            }
            SerializedProperty layers = serializedObject.FindProperty("_covering.Layers");
            for (int index = 0; index < layers.arraySize; index++)
            {
                DrawCoveringLayer(layers.GetArrayElementAtIndex(index), hasMask);
            }
        }

        // Shows only the amount of a covering that is off, and no setting for a texture that is not there.
        private static void DrawCoveringLayer(SerializedProperty layer, bool hasMask)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(layer.FindPropertyRelative("Name").stringValue, EditorStyles.boldLabel);
            SerializedProperty amount = layer.FindPropertyRelative("Amount");
            if (amount.floatValue <= 0f)
            {
                LoogaGUILayout.PropertyField(amount);
                return;
            }

            var hidden = new List<string>();
            if (!hasMask) hidden.Add("RegionWeights");
            if (!layer.FindPropertyRelative("Normal").objectReferenceValue) hidden.Add("NormalStrength");
            if (!layer.FindPropertyRelative("Height").objectReferenceValue) hidden.Add("HeightDetail");
            DrawChildren(layer, hidden.ToArray());
        }
        #endregion

        #region Rendering
        private void DrawDetail()
        {
            bool on = IsOn("_renderTerrain");
            if (on)
            {
                DrawMissingDepth();
            }
            EditorGUI.BeginDisabledGroup(!on);
            Draw("_detail.ErrorPixels", "Pixel Error", "How far the drawn ground can be from its exact shape, in pixels on the " +
                "screen. Lower is sharper and costs more.");
            Draw("_detail.ShadowErrorTexels", "Shadow Texel Error", "The same for the shadows of the ground, in pixels of the " +
                "shadow map. Lower is more exact and costs more.");
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.LabelField(on ? "The Overview tab turns the shadows of each group on or off." :
                "Terrain Rendering is off in the Overview tab. Unity draws the ground.", EditorStyles.wordWrappedMiniLabel);
        }

        private static void DrawMissingDepth()
        {
            List<ScriptableRendererData> missing = TerrainDepthFeature.FindMissing();
            if (missing.Count == 0) return;

            EditorGUILayout.HelpBox("Terrain behind hills still draws, because the renderer " +
                string.Join(", ", missing.Select(data => data.name)) + " does not have the feature Looga Temporal Hi-Z.",
                MessageType.Warning);
            if (GUILayout.Button(new GUIContent("Fix", "Adds the feature to the renderer.")))
            {
                TerrainDepthFeature.AddMissing();
                GUIUtility.ExitGUI();
            }
        }
        #endregion

        #region Layout
        private void DrawSearch(string text)
        {
            bool found = false;
            foreach (Section section in _sections)
            {
                if (!Matches(section, text)) continue;

                found = true;
                // A plain section does not show its title.
                EditorGUILayout.LabelField(section.Plain && section.Title != section.Tab
                    ? section.Tab + " > " + section.Title : section.Tab, EditorStyles.miniLabel);
                DrawSection(section);
            }
            LoogaTerrainSurfaceEditor surface = FindSurfaceEditor();
            found |= surface && surface.DrawMatches(text);
            found |= _stamps != null && _stamps.DrawMatches(text);
            if (!found)
            {
                EditorGUILayout.LabelField("No setting has this name.", EditorStyles.wordWrappedMiniLabel);
            }
        }

        private static bool Matches(Section section, string text)
        {
            return section.Title.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                section.Keywords.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void DrawSection(Section section)
        {
            if (section.Plain)
            {
                section.Draw();
                return;
            }
            TerrainFeatureList.DrawSingle(CreateFeature(section));
        }

        internal static void DrawFoldout(string state, bool open, Action content, string title = null)
        {
            string key = StateKey + state;
            bool expanded = SessionState.GetBool(key, open);
            SaveState(key, expanded, LoogaGUILayout.Foldout(title ?? state, expanded, content));
        }

        private static void SaveState(string key, bool before, bool after)
        {
            if (before != after)
            {
                SessionState.SetBool(key, after);
            }
        }

        // Draws the fields of a settings object without its own foldout.
        internal static void DrawChildren(SerializedProperty parent, params string[] skipped)
        {
            SerializedProperty child = parent.Copy();
            SerializedProperty end = parent.GetEndProperty();
            bool enter = true;
            while (child.NextVisible(enter) && !SerializedProperty.EqualContents(child, end))
            {
                enter = false;
                if (Array.IndexOf(skipped, child.name) < 0)
                {
                    LoogaGUILayout.PropertyField(child, true);
                }
            }
        }

        private void Draw(string path, string label, string tooltip)
        {
            LoogaGUILayout.PropertyField(serializedObject.FindProperty(path), new GUIContent(label, tooltip), true);
        }

        private UnityEditor.Editor GetEditor(UnityEngine.Object asset)
        {
            if (!_editors.TryGetValue(asset, out UnityEditor.Editor editor) || !editor)
            {
                editor = CreateEditor(asset);
                _editors[asset] = editor;
            }
            return editor;
        }

        private SerializedObject GetSerialized(UnityEngine.Object asset)
        {
            if (!_serialized.TryGetValue(asset, out SerializedObject serialized))
            {
                serialized = new SerializedObject(asset);
                _serialized[asset] = serialized;
            }
            return serialized;
        }
        #endregion
    }
}
