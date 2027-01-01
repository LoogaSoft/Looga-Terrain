using System;
using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Inspector.Editor;
using LoogaSoft.Instancing;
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
        // One foldout in a tab. A section with a switch turns its feature on or off. A plain section has no foldout, and only
        // the Overview tab shows its switch.
        private sealed class Section
        {
            public string Tab;
            public string Title;
            public string Toggle;
            public bool Plain;
            public bool Open = true;
            // The part of the surface settings that a feature belongs to.
            public SurfacePart Part;
            public string Keywords = string.Empty;
            public Action Draw;
        }

        private const string StateKey = "LoogaSoft.Terrain.LoogaTerrainEditor.";
        internal const string TabKey = StateKey + "Tab";
        private const string LayerSurfaceKey = StateKey + "LayerSurface";
        private const float ToggleColumn = 58f;
        private static readonly string[] Tabs = { "Overview", "Stamps", "Textures", "Shading", "Layers", "Plants", "Rendering" };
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
        // Null when the terrain has no stamps.
        private StampsPanel _stamps;
        private GameObject _owner;
        private string _search = string.Empty;
        private string _report;

        private LoogaTerrain World => (LoogaTerrain)target;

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
                CreatePart("Textures", SurfacePart.Textures, "resolution packing mip anisotropic contrast bias tiling uv scale offset " +
                    "compression rebuild"),
                CreatePart("Textures", SurfacePart.Blending, "blend mode layers per pixel height contrast reach hybrid crisp edge noise width " +
                    "triplanar mapping steep slopes control noise"),
                CreatePart("Shading", SurfacePart.Bumps, "displacement mapping parallax occlusion mapping height depth relief"),
                CreatePart("Shading", SurfacePart.Detail, "fade distance mode stochastic sampling distance resample far detail strata " +
                    "curvature noise normal anti-tiling repetition"),
                CreatePart("Shading", SurfacePart.Color, "world color ground cover wetness wear saturation luminance"),
                new() { Tab = "Shading", Title = "Debug View", Plain = true, Draw = () => FindSurfaceEditor()?.DrawDebugView() },
                new() { Tab = "Shading", Title = "Ground Tint", Toggle = "_useGroundTint", Open = false, Part = SurfacePart.Color,
                    Draw = () => DrawChildren(serializedObject.FindProperty("_groundTint")),
                    Keywords = "color map maps far plant canopy grass saturation scale" },
                new() { Tab = "Textures", Title = "Virtual Texturing", Toggle = "_useVirtualTexture", Open = false,
                    Part = SurfacePart.Textures, Draw = DrawVirtualTexture, Keywords = "pages in use waiting memory cache size" },
                new() { Tab = "Layers", Title = "Layers", Plain = true, Draw = DrawLayers,
                    Keywords = "add remove move order texture maps albedo normal height smoothness roughness occlusion metallic channel tiling uv scale " +
                        "offset rotation stochastic color tint brightness contrast saturation displacement scale parallax height blend " +
                        "anti-tiling noise resample strength world color ground cover object dust" },
                new() { Tab = "Plants", Title = "Plants", Toggle = "_renderPlants", Draw = DrawPlants,
                    Keywords = "vegetation trees grass preview shadow distance material profile overrides" },
                new() { Tab = "Plants", Title = "Placed Objects", Draw = DrawPlacedObjects,
                    Keywords = "object stamps trees rocks instances count colliders draw distance shadow distance" },
                new() { Tab = "Plants", Title = "Wind", Toggle = "_useWind", Draw = DrawWind,
                    Keywords = "direction strength gust lean waves" },
                new() { Tab = "Plants", Title = "Color Grades", Toggle = "_useGrades", Draw = DrawGrades,
                    Keywords = "shades hue saturation region subsurface grade backlight share" },
                new() { Tab = "Plants", Title = "Moss And Snow", Toggle = "_useCovering", Draw = DrawCovering,
                    Keywords = "covering region mask layers amount noise" },
                new() { Tab = "Plants", Title = "Canopy Shade", Toggle = "_useCanopyShade",
                    Draw = () => DrawChildren(serializedObject.FindProperty("_canopyShade")),
                    Keywords = "sky occlusion darkest distance observer" },
                new() { Tab = "Rendering", Title = "Terrain Rendering", Toggle = "_renderTerrain", Plain = true, Draw = DrawDetail,
                    Keywords = "terrain detail pixel error pixels shadow texel error shadow error texels shadows" }
            };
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
                DrawSurfaceField();
                DrawSurfaceParts(LoogaTerrainSurfaceEditor.TextureParts);
            }
            else if (Tabs[next] == "Shading")
            {
                DrawSurfaceParts(LoogaTerrainSurfaceEditor.ShadingParts);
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
                    SessionState.SetBool(StateKey + section.Title, true);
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
        private void DrawSurfaceParts(SurfacePart[] parts)
        {
            LoogaTerrainSurfaceEditor editor = FindSurfaceEditor();
            if (editor)
            {
                editor.DrawParts(parts, DrawWorldSections);
                return;
            }
            DrawMissingSurface();
            foreach (SurfacePart part in parts)
            {
                DrawWorldSections(part);
            }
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

        // The features of Looga Terrain that belong to a part of the surface settings.
        private void DrawWorldSections(SurfacePart part)
        {
            foreach (Section section in _sections)
            {
                if (section.Toggle != null && (section.Tab is "Textures" or "Shading") && section.Part == part)
                {
                    DrawSection(section);
                }
            }
        }

        // The search shows a part without the features of Looga Terrain, which are sections of their own.
        private Section CreatePart(string tab, SurfacePart part, string keywords)
        {
            return new Section { Tab = tab, Title = part.ToString(), Plain = true, Keywords = keywords, Part = part,
                Draw = () => FindSurfaceEditor()?.DrawPart(part) };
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
            Draw("_previewPlantsInEditor", "Preview In Editor", "Draw the Looga plants in the Scene view while you edit.");
            EditorGUILayout.LabelField(TerrainVegetationPreview.GetStatus(World), EditorStyles.wordWrappedMiniLabel);
            Draw("_plantSettings.ShadowDistance", "Shadow Distance", "No plant casts a shadow beyond this distance, in meters.");
            Draw("_plantSettings.MaterialProfile", "Material Profile", "Support for plant shaders that need more data, for example " +
                "SpeedTree. Leave it empty if your plants draw correctly.");
            HierarchySafeUndo.Apply(serializedObject);
            _plants.Draw();
            serializedObject.Update();
        }

        // The distances are settings of Looga Terrain, not of the instance set: an undo of the set would copy all its
        // placements.
        private void DrawPlacedObjects()
        {
            InstanceSet set = _owner.TryGetComponent(out LoogaStampWorld stamps) ? stamps.PlacementSet : null;
            EditorGUILayout.LabelField(set && set.EntryCount > 0
                ? set.PlacementCount.ToString("N0") + " objects, " + set.ColliderCount.ToString("N0") + " colliders"
                : "The object stamps have placed no objects.", EditorStyles.wordWrappedMiniLabel);
            Draw("_objectDrawDistance", "Draw Distance", "No placed object draws beyond this distance, in meters. The " +
                "settings of one object can make its distance shorter.");
            Draw("_objectShadowDistance", "Shadow Distance", "No placed object casts a shadow beyond this distance, in meters.");
        }

        private void DrawWind()
        {
            DrawChildren(serializedObject.FindProperty("_wind"), "Volumes");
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
            DrawFoldout("Color Grades By Region", false, () =>
                DrawChildren(serializedObject.FindProperty("_grades"), "SubsurfaceGrade", "Shades"), "By Region");
        }

        private void DrawCovering()
        {
            Draw("_covering.RegionMask", "Region Mask", "Up to four region weights over the world, one in each channel.");
            Draw("_covering.RegionArea", "Region Area", "World rectangle of the region mask: X, Z, width, depth.");
            SerializedProperty layers = serializedObject.FindProperty("_covering.Layers");
            for (int index = 0; index < layers.arraySize; index++)
            {
                SerializedProperty layer = layers.GetArrayElementAtIndex(index);
                string title = layer.FindPropertyRelative("Name").stringValue;
                bool used = layer.FindPropertyRelative("Amount").floatValue > 0f;
                DrawFoldout("Covering " + index, used, () => DrawChildren(layer), used ? title : title + " (amount 0)");
            }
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
            if (section.Toggle == null)
            {
                DrawFoldout(section.Title, true, section.Draw);
                return;
            }
            SerializedProperty toggle = serializedObject.FindProperty(section.Toggle);
            string key = StateKey + section.Title;
            bool expanded = SessionState.GetBool(key, section.Open);
            bool next = LoogaGUILayout.ToggleFoldout(section.Title, toggle.boolValue, expanded, section.Draw, out bool enabled);
            toggle.boolValue = enabled;
            // A feature that turns on again shows its settings as before.
            if (enabled)
            {
                SaveState(key, expanded, next);
            }
        }

        internal static void DrawFoldout(string state, bool open, Action content, string title = null)
        {
            string key = StateKey + state;
            bool expanded = SessionState.GetBool(key, open);
            SaveState(key, expanded, LoogaGUILayout.Foldout(title ?? state, expanded, content));
        }

        // Draws a foldout with the switch of its feature.
        internal static void DrawFeature(string title, SerializedProperty toggle, Action content, bool open = false)
        {
            string key = StateKey + title;
            bool expanded = SessionState.GetBool(key, open);
            bool next = LoogaGUILayout.ToggleFoldout(title, toggle.boolValue, expanded, content, out bool enabled);
            // With more than one object, a write without a change would give all objects the same value.
            if (enabled != toggle.boolValue)
            {
                toggle.boolValue = enabled;
            }
            SaveState(key, expanded, next);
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
