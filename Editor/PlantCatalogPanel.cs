using System;
using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Inspector.Editor;
using LoogaSoft.Instancing;
using LoogaSoft.Terrain.Instances;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>
    /// Shows the plants and the placed objects of a world as tiles. The first tile of a kind has the settings of the whole kind,
    /// and each other tile has the settings of one plant.
    /// </summary>
    internal sealed class PlantCatalogPanel
    {
        private readonly LoogaTerrain _world;
        private readonly Action _repaint;
        private List<VegetationCatalog.Entry> _catalog = new();
        private TerrainVegetationProvider[] _providers = Array.Empty<TerrainVegetationProvider>();
        private InstanceSet[] _sets = Array.Empty<InstanceSet>();
        private InstanceContainer[] _containers = Array.Empty<InstanceContainer>();
        private readonly Dictionary<UnityEngine.Object, Texture> _tilePreviews = new();
        private readonly HashSet<UnityEngine.Object> _pendingPreviews = new();
        // Null selects the settings of the whole kind.
        private VegetationCatalog.Entry _selected;
        private VegetationKind _selectedKind;
        private string _error;
        private GUIStyle _tileLabelStyle;
        private GUIStyle _selectedLabelStyle;
        private double _previewDeadline;
        private double _nextCheck;
        private int _state;
        private bool _inspectorEnabled;
        private bool _hierarchyChanged;
        private const double CheckInterval = 1d;
        private const float TileSize = 88f;
        private const float TileGap = 5f;

        public PlantCatalogPanel(LoogaTerrain world, Action repaint)
        {
            _world = world;
            _repaint = repaint;
        }

        /// <summary>Starts to follow the scene.</summary>
        public void Open()
        {
            _inspectorEnabled = true;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            Undo.undoRedoPerformed += OnUndo;
            Refresh();
        }

        public void Close()
        {
            _inspectorEnabled = false;
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            Undo.undoRedoPerformed -= OnUndo;
            StopPreviewLoading();
            _tilePreviews.Clear();
        }

        private void OnUndo()
        {
            if (!_world) return;

            if (_world.VegetationSettings)
            {
                _world.VegetationSettings.NotifyChanged();
            }
            Refresh();
            _repaint();
        }

        private void OnHierarchyChanged()
        {
            _hierarchyChanged = true;
        }

        private void Refresh()
        {
            if (!_world)
            {
                StopPreviewLoading();
                _providers = Array.Empty<TerrainVegetationProvider>();
                _sets = Array.Empty<InstanceSet>();
                _containers = Array.Empty<InstanceContainer>();
                _catalog = new List<VegetationCatalog.Entry>();
                _selected = null;
                _tilePreviews.Clear();
                return;
            }
            var previous = _selected;
            _providers = FindProviders().ToArray();
            _sets = _world.FindInScene<InstanceSet>().ToArray();
            _containers = _world.FindInScene<InstanceContainer>().ToArray();
            _hierarchyChanged = false;
            _catalog = VegetationCatalog.Build(_providers, _sets, _containers);
            _selected = previous == null ? null : _catalog.Find(e => e.Kind == previous.Kind && e.Source == previous.Source);
            _state = ReadState();
            if (_catalog.Any(entry => !_tilePreviews.TryGetValue(entry.Source, out Texture preview) || !preview))
            {
                QueuePreviews();
            }
        }

        private IEnumerable<TerrainVegetationProvider> FindProviders()
        {
            return LoogaTerrainTile.ActiveTiles.Where(tile => tile.World == _world && tile.Plants.Enabled)
                .Select(tile => tile.Plants);
        }

        // Unity has no event for a changed plant type of a terrain, so the list compares change counts one time each second.
        private void FollowChanges()
        {
            if (!_hierarchyChanged)
            {
                if (EditorApplication.timeSinceStartup < _nextCheck) return;

                _nextCheck = EditorApplication.timeSinceStartup + CheckInterval;
                if (ReadState() == _state) return;
            }
            Refresh();
        }

        private int ReadState()
        {
            var state = new HashCode();
            foreach (TerrainVegetationProvider provider in FindProviders())
            {
                UnityEngine.Terrain terrain = provider.Source;
                if (!terrain || !terrain.terrainData) continue;

                state.Add(terrain.terrainData.GetEntityId());
                state.Add(EditorUtility.GetDirtyCount(terrain.terrainData));
            }
            foreach (InstanceSet set in _sets)
            {
                if (!set) continue;

                state.Add(set.EntryCount);
                state.Add(set.PlacementCount);
            }
            foreach (InstanceContainer container in _containers)
            {
                if (container) state.Add(container.PlacementCount);
            }
            return state.ToHashCode();
        }

        /// <summary>Draws the field of the settings asset.</summary>
        public void DrawAsset()
        {
            VegetationSettings profile = _world.VegetationSettings;
            EditorGUI.BeginChangeCheck();
            var next = (VegetationSettings)EditorGUILayout.ObjectField(new GUIContent("Settings",
                "Draw distances, shadows and detail of all plants and objects. Worlds with the same asset share the values."),
                profile, typeof(VegetationSettings), false);
            if (EditorGUI.EndChangeCheck())
            {
                Assign(next);
            }
            if (!_world.VegetationSettings && GUILayout.Button(new GUIContent("Create Plant Settings",
                    "Makes an asset with the settings of each kind of plant and of single plants.")))
            {
                CreateSettings();
            }
            DrawError();
        }

        /// <summary>Draws the plants of some kinds, and the settings of the selected plant or of its whole kind.</summary>
        /// <param name="kinds">The kinds. A kind without plants shows only while all of them have none.</param>
        /// <returns>The kind of the settings.</returns>
        public VegetationKind Draw(params VegetationKind[] kinds)
        {
            if (Event.current.type == EventType.Layout)
            {
                FollowChanges();
            }
            VegetationSettings profile = _world.VegetationSettings;
            var entries = _catalog.Where(entry => kinds.Contains(entry.Kind) && entry.Source).ToList();
            List<VegetationKind> shown = kinds.Where(item => entries.Count == 0 || entries.Any(entry => entry.Kind == item)).ToList();
            VegetationCatalog.Entry selected = entries.Contains(_selected) ? _selected : null;
            VegetationKind kind = selected?.Kind ?? (shown.Contains(_selectedKind) ? _selectedKind : shown[0]);

            foreach (VegetationKind item in shown)
            {
                EditorGUILayout.LabelField(GetSummary(item, entries.Where(entry => entry.Kind == item).ToList()),
                    EditorStyles.wordWrappedMiniLabel);
            }
            if (kinds.Contains(VegetationKind.Object))
            {
                DrawObjectOwnerStatus(profile);
            }
            DrawTiles(shown, entries, selected, kind);
            EditorGUILayout.Space();

            bool isObject = kind == VegetationKind.Object;
            // These distances apply while the settings have none. The draw distance of a terrain plant is not known here.
            float viewDistance = isObject ? _world.ObjectDrawDistance : 0f;
            float shadowDistance = isObject ? _world.ObjectShadowDistance : _world.PlantSettings.ShadowDistance;
            if (selected != null)
            {
                DrawSelected(profile, selected, viewDistance, shadowDistance);
            }
            else if (profile)
            {
                EditorGUILayout.LabelField(new GUIContent(GetAllName(kind), "A plant can have its own values. Select its tile."),
                    EditorStyles.boldLabel);
                DrawDefaults(profile, kind, ref _error, viewDistance, shadowDistance);
            }
            DrawError();
            return kind;
        }

        private void DrawError()
        {
            if (!string.IsNullOrEmpty(_error))
            {
                EditorGUILayout.HelpBox(_error, MessageType.Error);
            }
        }

        internal static string GetAllName(VegetationKind kind)
        {
            switch (kind)
            {
                case VegetationKind.Detail:
                    return "All Small Plants";
                case VegetationKind.Tree:
                    return "All Painted Trees";
                default:
                    return "All Placed Objects";
            }
        }

        private void CreateSettings()
        {
            string path = EditorUtility.SaveFilePanelInProject("Create plant settings", "Plant Settings", "asset",
                "Choose a folder for the plant settings.");
            if (string.IsNullOrEmpty(path)) return;

            var created = ScriptableObject.CreateInstance<VegetationSettings>();
            TerrainVegetationProvider provider = _providers.FirstOrDefault(item => item);
            if (provider != null)
            {
                created.SetDefaults(VegetationKind.Detail, provider.LocalDetailQuality);
                created.SetDefaults(VegetationKind.Tree, provider.LocalTreeQuality);
            }
            // The first set keeps its look when the shared settings replace its own quality.
            InstanceSet set = _sets.FirstOrDefault(item => item);
            if (set)
            {
                created.SetDefaults(VegetationKind.Object, set.Quality);
            }
            AssetDatabase.CreateAsset(created, path);
            Assign(created);
        }

        internal static void DrawDefaults(VegetationSettings profile, VegetationKind kind, ref string error,
            float viewDistance = 0f, float shadowDistance = 0f)
        {
            InstanceQualitySettings quality = profile.GetDefaults(kind);
            var fields = VegetationQualityFields.None;
            if (!VegetationQualityGUI.Draw(ref quality, ref fields, kind, false, viewDistance, shadowDistance)) return;

            Undo.RecordObject(profile, "Change vegetation defaults");
            try { profile.SetDefaults(kind, quality); EditorUtility.SetDirty(profile); error = null; }
            catch (Exception exception) { error = exception.Message; }
        }

        private void Assign(VegetationSettings settings)
        {
            Try(() =>
            {
                var changed = new List<UnityEngine.Object> { _world };
                changed.AddRange(_sets.Where(set => set));
                changed.AddRange(_containers.Where(container => container));
                Undo.RecordObjects(changed.ToArray(), "Assign plant settings");
                _world.SetVegetationSettings(settings);
                foreach (UnityEngine.Object item in changed)
                {
                    EditorUtility.SetDirty(item);
                }
                EditorSceneManager.MarkSceneDirty(_world.gameObject.scene);
                Refresh();
            });
        }

        private void QueuePreviews()
        {
            StopPreviewLoading();
            if (!_inspectorEnabled) return;
            EditorApplication.delayCall += LoadPreviews;
        }

        private void LoadPreviews()
        {
            EditorApplication.delayCall -= LoadPreviews;
            if (!_inspectorEnabled) return;
            foreach (var entry in _catalog)
            {
                if (!entry.Source) continue;
                Texture preview = AssetPreview.GetAssetPreview(entry.Source);
                if (preview)
                {
                    _tilePreviews[entry.Source] = preview;
                }
                else
                {
                    Texture thumbnail = AssetPreview.GetMiniThumbnail(entry.Source);
                    if (thumbnail)
                    {
                        _tilePreviews[entry.Source] = thumbnail;
                    }
                    if (AssetPreview.IsLoadingAssetPreview(entry.Source.GetEntityId()))
                    {
                        _pendingPreviews.Add(entry.Source);
                    }
                }
            }
            if (_pendingPreviews.Count > 0)
            {
                _previewDeadline = EditorApplication.timeSinceStartup + 10;
                EditorApplication.update += UpdatePreviews;
            }
            _repaint();
        }

        private void UpdatePreviews()
        {
            if (!_inspectorEnabled || EditorApplication.timeSinceStartup >= _previewDeadline)
            {
                StopPreviewLoading();
                return;
            }
            foreach (var source in _pendingPreviews.ToArray())
            {
                if (!source || AssetPreview.IsLoadingAssetPreview(source.GetEntityId())) continue;
                Texture preview = AssetPreview.GetAssetPreview(source);
                if (preview)
                {
                    _tilePreviews[source] = preview;
                }
                _pendingPreviews.Remove(source);
            }
            if (_pendingPreviews.Count != 0) return;
            StopPreviewLoading();
            _repaint();
        }

        private void StopPreviewLoading()
        {
            EditorApplication.delayCall -= LoadPreviews;
            EditorApplication.update -= UpdatePreviews;
            _pendingPreviews.Clear();
        }

        // Object sources get the shared profile only from Assign or ApplyVegetationSettings. A set that a tool creates
        // later keeps its local quality until then.
        private void DrawObjectOwnerStatus(VegetationSettings profile)
        {
            var owners = new List<Component>();
            owners.AddRange(_sets.Where(set => set && set.QualitySource != profile));
            owners.AddRange(_containers.Where(container => container && container.QualitySource != profile));
            if (owners.Count > 0)
            {
                string message = profile
                    ? owners.Count + " object owners do not use the shared settings: "
                    : owners.Count + " object owners use another quality source: ";
                EditorGUILayout.HelpBox(message + string.Join(", ", owners.Select(owner => owner.name)) + ".",
                    MessageType.Warning);
                if (GUILayout.Button(profile ? "Use shared settings for all objects" : "Use local settings for all objects"))
                {
                    Assign(profile);
                    // The assignment rebuilds the catalog, so the rest of this layout pass is not valid.
                    GUIUtility.ExitGUI();
                }
            }
            foreach (Component owner in _sets.Cast<Component>().Concat(_containers))
            {
                if (!owner) continue;
                string diagnostic = owner is InstanceSet set ? set.Diagnostic : ((InstanceContainer)owner).Diagnostic;
                if (!string.IsNullOrEmpty(diagnostic))
                {
                    EditorGUILayout.HelpBox(owner.name + ": " + diagnostic, MessageType.Warning);
                }
            }
        }

        private string GetSummary(VegetationKind kind, IReadOnlyCollection<VegetationCatalog.Entry> entries)
        {
            if (kind != VegetationKind.Object)
            {
                return Count(entries.Count, kind == VegetationKind.Tree ? "painted tree" : "plant") + " on " +
                    Count(_providers.Length, "terrain");
            }
            return Count(entries.Count, "object") + ", " + Count(entries.Sum(entry => entry.PlacementCount), "placement") + ", " +
                Count(_sets.Where(set => set).Sum(set => set.ColliderCount), "collider");
        }

        private static string Count(int number, string noun)
        {
            return number.ToString("N0") + " " + noun + (number == 1 ? string.Empty : "s");
        }

        private void DrawTiles(IReadOnlyList<VegetationKind> kinds, IReadOnlyList<VegetationCatalog.Entry> entries,
            VegetationCatalog.Entry selected, VegetationKind selectedKind)
        {
            // Without an entry, a tile has the settings of the whole kind.
            var tiles = new List<(VegetationKind Kind, VegetationCatalog.Entry Entry)>();
            foreach (VegetationKind kind in kinds)
            {
                tiles.Add((kind, null));
                tiles.AddRange(entries.Where(entry => entry.Kind == kind).Select(entry => (kind, entry)));
            }
            int count = tiles.Count;
            int columns = Mathf.Max(1, Mathf.FloorToInt((EditorGUIUtility.currentViewWidth - 48f) / (TileSize + TileGap)));
            for (int start = 0; start < count; start += columns)
            {
                EditorGUILayout.BeginHorizontal();
                for (int index = start; index < Mathf.Min(start + columns, count); index++)
                {
                    (VegetationKind kind, VegetationCatalog.Entry entry) = tiles[index];
                    DrawTile(kind, entry, entry == selected && kind == selectedKind);
                    GUILayout.Space(TileGap);
                }
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
                GUILayout.Space(TileGap);
            }
        }

        private void DrawTile(VegetationKind kind, VegetationCatalog.Entry entry, bool selected)
        {
            Rect tile = GUILayoutUtility.GetRect(TileSize, TileSize, GUILayout.Width(TileSize), GUILayout.Height(TileSize));
            string title = entry == null ? GetAllName(kind) : entry.Source.name;
            GUI.Box(tile, GUIContent.none, EditorStyles.helpBox);
            if (selected)
            {
                EditorGUI.DrawRect(tile, LoogaEditorStyle.SelectionColor);
            }
            Texture icon = entry == null ? FindKindIcon(kind) : FindIcon(entry.Source);
            if (icon)
            {
                GUI.DrawTexture(new Rect(tile.x + 19f, tile.y + 7f, 50f, 50f), icon, ScaleMode.ScaleToFit);
            }
            _tileLabelStyle ??= new GUIStyle(EditorStyles.miniLabel)
            {
                alignment = TextAnchor.UpperCenter,
                wordWrap = true,
                clipping = TextClipping.Clip
            };
            _selectedLabelStyle ??= new GUIStyle(_tileLabelStyle) { normal = { textColor = Color.white } };
            GUI.Label(new Rect(tile.x + 4f, tile.y + 59f, tile.width - 8f, 26f), title,
                selected ? _selectedLabelStyle : _tileLabelStyle);
            if (GUI.Button(tile, new GUIContent(string.Empty, title), GUIStyle.none))
            {
                _selected = entry;
                _selectedKind = kind;
                GUIUtility.keyboardControl = 0;
            }
        }

        private Texture FindIcon(UnityEngine.Object source)
        {
            return _tilePreviews.TryGetValue(source, out Texture preview) && preview
                ? preview : AssetDatabase.GetCachedIcon(AssetDatabase.GetAssetPath(source));
        }

        private static Texture FindKindIcon(VegetationKind kind)
        {
            switch (kind)
            {
                case VegetationKind.Detail:
                    return EditorGUIUtility.FindTexture("TerrainInspector.TerrainToolPlants");
                case VegetationKind.Tree:
                    return EditorGUIUtility.FindTexture("TerrainInspector.TerrainToolTrees");
                default:
                    return EditorGUIUtility.FindTexture("Prefab Icon");
            }
        }

        private void DrawSelected(VegetationSettings profile, VegetationCatalog.Entry entry, float viewDistance,
            float shadowDistance)
        {
            EditorGUILayout.LabelField(entry.Source.name, EditorStyles.boldLabel);
            // A click on a disabled field still shows the asset in the Project window.
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ObjectField("Asset", entry.Source, typeof(UnityEngine.Object), false);
                if (entry.Source is GameObject prefab)
                {
                    foreach (Material material in prefab.GetComponentsInChildren<Renderer>(true)
                                 .SelectMany(renderer => renderer.sharedMaterials).Where(material => material).Distinct())
                    {
                        EditorGUILayout.ObjectField("Material", material, typeof(Material), false);
                    }
                }
            }
            DrawUsage(entry);
            if (!profile) return;

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(new GUIContent("Own Settings", "Check a setting to give this plant its own value. Each " +
                "other setting uses the value of " + GetAllName(entry.Kind) + "."), EditorStyles.boldLabel);
            Try(() => DrawOverride(profile, entry, viewDistance, shadowDistance));
        }

        private static void DrawUsage(VegetationCatalog.Entry entry)
        {
            bool isObject = entry.Kind == VegetationKind.Object;
            List<Component> users = entry.Usages.Select(usage => isObject ? usage.Owner : usage.Provider.Owner)
                .Where(user => user).Distinct().ToList();
            Rect row = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent("Used By",
                "The terrains or components that have it. Select one to find it in the Hierarchy."));
            if (EditorGUI.DropdownButton(row, new GUIContent(Count(users.Count, isObject ? "component" : "terrain")),
                    FocusType.Keyboard))
            {
                var menu = new GenericMenu { allowDuplicateNames = true };
                foreach (Component user in users)
                {
                    menu.AddItem(new GUIContent(user.name), false, () => EditorGUIUtility.PingObject(user));
                }
                menu.DropDown(row);
            }
            EditorGUILayout.LabelField(new GUIContent("Loaded", "Number of placements in memory now."),
                new GUIContent(entry.GetResidentCount().ToString("N0")));
        }

        private static void DrawOverride(VegetationSettings profile, VegetationCatalog.Entry entry, float viewDistance,
            float shadowDistance)
        {
            VegetationSettings.OverrideEntry saved = profile.Overrides.FirstOrDefault(item =>
                item != null && item.Kind == entry.Kind && item.Source == entry.Source);
            VegetationQualityFields fields = saved?.Fields ?? VegetationQualityFields.None;
            InstanceQualitySettings quality = profile.ResolveAuthored(entry.Kind, entry.Source);
            if (VegetationQualityGUI.Draw(ref quality, ref fields, entry.Kind, true, viewDistance, shadowDistance))
            {
                Undo.RecordObject(profile, "Change plant settings");
                if (fields == VegetationQualityFields.None)
                {
                    profile.RemoveOverride(entry.Kind, entry.Source);
                }
                else
                {
                    profile.SetOverride(entry.Kind, entry.Source, fields, quality);
                }
                EditorUtility.SetDirty(profile);
            }
            if (saved != null && GUILayout.Button(new GUIContent("Clear Own Settings",
                    "The plant uses the values of " + GetAllName(entry.Kind) + " again.")))
            {
                Undo.RecordObject(profile, "Clear plant settings");
                profile.RemoveOverride(entry.Kind, entry.Source);
                EditorUtility.SetDirty(profile);
            }
        }

        private void Try(Action action)
        {
            try { action(); _error = null; }
            catch (Exception exception) { _error = exception.Message; }
        }
    }
}
