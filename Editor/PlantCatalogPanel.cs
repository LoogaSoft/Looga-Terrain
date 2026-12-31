using System;
using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Instancing;
using LoogaSoft.Inspector.Editor;
using LoogaSoft.Terrain.Instances;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>Shows all plants and placed objects of a world with their quality defaults and overrides.</summary>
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
        private VegetationCatalog.Entry _selected;
        private string _error;
        private bool _details = true;
        private bool _trees;
        private bool _objects;
        private bool _detailDefaults;
        private bool _treeDefaults;
        private bool _objectDefaults;
        private bool _usage;
        private Camera _camera;
        private GUIStyle _tileLabelStyle;
        private double _previewDeadline;
        private bool _inspectorEnabled;
        private bool _providersDirty;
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
            _providersDirty = true;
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
            _providers = LoogaTerrainTile.ActiveTiles.Where(tile => tile.World == _world && tile.Plants.Enabled)
                .Select(tile => tile.Plants).ToArray();
            _sets = _world.FindInScene<InstanceSet>().ToArray();
            _containers = _world.FindInScene<InstanceContainer>().ToArray();
            _providersDirty = false;
            _catalog = VegetationCatalog.Build(_providers, _sets, _containers);
            _selected = previous == null ? null : _catalog.Find(e => e.Kind == previous.Kind && e.Source == previous.Source);
            _camera = _camera ? _camera : Camera.main;
            _tilePreviews.Clear();
            QueuePreviews();
        }

        /// <summary>Draws the settings asset field, then the plants and objects with their overrides.</summary>
        public void Draw()
        {
            if (_providersDirty)
            {
                Refresh();
            }
            VegetationSettings profile = _world.VegetationSettings;
            EditorGUI.BeginChangeCheck();
            var next = (VegetationSettings)EditorGUILayout.ObjectField(new GUIContent("Settings",
                "Draw distances, shadows and detail of all plants. Worlds with the same asset share the values."),
                profile, typeof(VegetationSettings), false);
            if (EditorGUI.EndChangeCheck())
            {
                Assign(next);
                profile = _world.VegetationSettings;
            }
            if (!profile && GUILayout.Button("Create Plant Settings"))
            {
                CreateSettings();
                profile = _world.VegetationSettings;
            }
            _details = LoogaGUILayout.Foldout(new GUIContent("Grass And Small Plants (" + CountSources(VegetationKind.Detail) + ")"),
                _details, () => DrawCategory(profile, VegetationKind.Detail));
            _trees = LoogaGUILayout.Foldout(new GUIContent("Trees (" + CountSources(VegetationKind.Tree) + ")"), _trees,
                () => DrawCategory(profile, VegetationKind.Tree));
            _objects = LoogaGUILayout.Foldout(new GUIContent("Objects (" + CountSources(VegetationKind.Object) + ")"),
                _objects, () => DrawCategory(profile, VegetationKind.Object));
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Find Plants Again"))
            {
                Refresh();
            }
            if (GUILayout.Button("Count Placements"))
            {
                CountSources();
            }
            EditorGUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(_error))
            {
                EditorGUILayout.HelpBox(_error, MessageType.Error);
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

        internal static void DrawDefaults(VegetationSettings profile, VegetationKind kind, ref string error)
        {
            InstanceQualitySettings quality = profile.GetDefaults(kind);
            var fields = VegetationQualityFields.None;
            if (!VegetationQualityGUI.Draw(ref quality, false, ref fields)) return;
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

        private void CountSources()
        {
            Try(() =>
            {
                try
                {
                    VegetationCatalog.Recount(_catalog, progress =>
                        EditorUtility.DisplayCancelableProgressBar("Count vegetation", "Reading terrain source data", progress));
                }
                finally
                {
                    EditorUtility.ClearProgressBar();
                }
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

        private int CountSources(VegetationKind kind)
        {
            return _catalog.Count(entry => entry.Kind == kind && entry.Source);
        }

        private void DrawCategory(VegetationSettings profile, VegetationKind kind)
        {
            var entries = _catalog.Where(entry => entry.Kind == kind && entry.Source).ToList();
            DrawCategorySummary(profile, kind, entries);
            if (kind == VegetationKind.Object)
            {
                DrawObjectOwnerStatus(profile);
            }
            EditorGUILayout.LabelField(kind == VegetationKind.Object ? "Object sources" : "Terrain sources",
                EditorStyles.boldLabel);
            DrawTiles(entries);
            if (_selected != null && !_selected.Source) _selected = null;
            if (_selected != null && _selected.Kind == kind)
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                DrawSelected(profile);
                EditorGUILayout.EndVertical();
            }
            if (!profile) return;
            switch (kind)
            {
                case VegetationKind.Detail:
                    _detailDefaults = LoogaGUILayout.Foldout("Defaults", _detailDefaults,
                        () => DrawDefaults(profile, kind, ref _error));
                    break;
                case VegetationKind.Tree:
                    _treeDefaults = LoogaGUILayout.Foldout("Defaults", _treeDefaults,
                        () => DrawDefaults(profile, kind, ref _error));
                    break;
                default:
                    _objectDefaults = LoogaGUILayout.Foldout("Defaults", _objectDefaults,
                        () => DrawDefaults(profile, kind, ref _error));
                    break;
            }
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

        private void DrawCategorySummary(VegetationSettings profile, VegetationKind kind,
            IReadOnlyList<VegetationCatalog.Entry> entries)
        {
            bool counted = entries.All(entry => entry.SourceCount.HasValue);
            long sourceCount = counted ? entries.Sum(entry => entry.SourceCount.Value) : 0;
            string location;
            if (kind == VegetationKind.Object)
            {
                int owners = entries.SelectMany(entry => entry.Usages.Select(usage => usage.Owner))
                    .Where(owner => owner).Distinct().Count();
                location = " in " + owners + (owners == 1 ? " owner" : " owners") + " (InstanceSet or InstanceContainer)";
            }
            else
            {
                int terrains = entries.SelectMany(entry => entry.Usages.Select(usage => usage.Provider))
                    .Where(provider => provider).Distinct().Count();
                location = " across " + terrains + " terrains";
            }
            EditorGUILayout.LabelField(entries.Count + " sources" + location + "  |  " +
                VegetationCatalog.GetCountLabel(kind) + ": " + (counted ? sourceCount.ToString("N0") : "uncounted"),
                EditorStyles.wordWrappedMiniLabel);
            if (!profile) return;
            InstanceQualitySettings quality = profile.GetDefaults(kind);
            string view = quality.ViewDistance > 0 ? quality.ViewDistance.ToString("0.#") + " m" :
                kind == VegetationKind.Object ? "owner limit" : "native terrain";
            string shadow = quality.ShadowMode == InstanceShadowMode.Off ? "Off" :
                quality.ShadowDistance > 0 ? quality.ShadowDistance.ToString("0.#") + " m" :
                kind == VegetationKind.Object ? "owner cap" : "provider cap";
            EditorGUILayout.LabelField("Default view: " + view + "  |  Shadow: " + shadow,
                EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(5f);
        }

        private void DrawTiles(IReadOnlyList<VegetationCatalog.Entry> entries)
        {
            if (entries.Count == 0)
            {
                EditorGUILayout.HelpBox("No sources in this category.", MessageType.None);
                return;
            }

            int columns = Mathf.Max(1, Mathf.FloorToInt((EditorGUIUtility.currentViewWidth - 48f) / (TileSize + TileGap)));
            for (int start = 0; start < entries.Count; start += columns)
            {
                EditorGUILayout.BeginHorizontal();
                for (int index = start; index < Mathf.Min(start + columns, entries.Count); index++)
                {
                    DrawTile(entries[index]);
                    if (index + 1 < Mathf.Min(start + columns, entries.Count)) GUILayout.Space(TileGap);
                }
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
                GUILayout.Space(TileGap);
            }
        }

        private void DrawTile(VegetationCatalog.Entry entry)
        {
            Rect tile = GUILayoutUtility.GetRect(TileSize, TileSize, GUILayout.Width(TileSize), GUILayout.Height(TileSize));
            bool selected = _selected == entry;
            if (selected)
            {
                EditorGUI.DrawRect(tile, EditorGUIUtility.isProSkin
                    ? new Color(0.35f, 0.7f, 1f) : new Color(0.12f, 0.4f, 0.75f));
            }
            Rect tileContent = selected ? new Rect(tile.x + 2f, tile.y + 2f, tile.width - 4f, tile.height - 4f) : tile;
            GUI.Box(tileContent, GUIContent.none, EditorStyles.helpBox);
            Texture icon = _tilePreviews.TryGetValue(entry.Source, out Texture preview)
                ? preview : AssetDatabase.GetCachedIcon(AssetDatabase.GetAssetPath(entry.Source));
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
            GUI.Label(new Rect(tile.x + 4f, tile.y + 59f, tile.width - 8f, 26f), entry.Source.name, _tileLabelStyle);
            if (GUI.Button(tile, new GUIContent("", entry.Source.name), GUIStyle.none))
            {
                _selected = entry;
                _usage = false;
            }
        }

        private void DrawSelected(VegetationSettings profile)
        {
            var entry = _selected;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(entry.Source.name, EditorStyles.boldLabel);
            EditorGUILayout.ObjectField("Source asset", entry.Source, typeof(UnityEngine.Object), false);
            bool isObject = entry.Kind == VegetationKind.Object;
            string location = isObject
                ? entry.Usages.Select(usage => usage.Owner).Where(owner => owner).Distinct().Count() + " owners"
                : entry.Usages.Select(usage => usage.Provider).Where(provider => provider).Distinct().Count() + " terrains";
            string visible = isObject ? "" : "  |  Visible: " + (entry.VisibleCount?.ToString("N0") ?? "unsampled");
            EditorGUILayout.LabelField(location + "  |  " + entry.CountLabel + ": " +
                (entry.SourceCount?.ToString("N0") ?? "uncounted") +
                "  |  Loaded: " + entry.GetResidentCount().ToString("N0") + visible, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Ping asset")) EditorGUIUtility.PingObject(entry.Source);
            if (GUILayout.Button("Select asset")) Selection.activeObject = entry.Source;
            EditorGUILayout.EndHorizontal();
            if (entry.Source is GameObject prefab)
            {
                foreach (Material material in prefab.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m).Distinct())
                    EditorGUILayout.ObjectField("Material", material, typeof(Material), false);
            }
            _usage = LoogaGUILayout.Foldout(isObject ? "Owners" : "Terrain usage", _usage, () =>
            {
                foreach (var usage in entry.Usages)
                {
                    if (usage.Provider)
                    {
                        EditorGUILayout.ObjectField("Slot " + usage.PrototypeIndex, usage.Provider.Owner,
                            typeof(LoogaTerrainTile), true);
                    }
                    else if (usage.Owner)
                    {
                        EditorGUILayout.ObjectField(usage.Owner.GetType().Name, usage.Owner, typeof(Component), true);
                    }
                }
            });
            if (!isObject)
            {
                EditorGUI.BeginChangeCheck();
                _camera = (Camera)EditorGUILayout.ObjectField("Diagnostic camera", _camera, typeof(Camera), true);
                if (EditorGUI.EndChangeCheck())
                {
                    foreach (var item in _catalog) item.VisibleCount = null;
                }
                using (new EditorGUI.DisabledScope(!Application.isPlaying || !_camera))
                {
                    if (GUILayout.Button("Sample visible placements")) Try(() => entry.ReadVisibleCount(_camera));
                }
            }
            if (!profile) return;
            EditorGUILayout.LabelField("Source overrides", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Check a field to override it. Unchecked fields show the inherited value. Overrides follow this source asset across terrain tiles and prototype reordering.", MessageType.None);
            try
            {
                var saved = profile.Overrides.FirstOrDefault(o => o != null && o.Kind == entry.Kind && o.Source == entry.Source);
                var fields = saved?.Fields ?? VegetationQualityFields.None;
                var quality = profile.Resolve(entry.Kind, entry.Source);
                float minView = float.MaxValue, maxView = 0, minShadow = float.MaxValue, maxShadow = 0;
                var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                int validUsages = 0;
                foreach (var usage in entry.Usages)
                {
                    if (!TryGetUsageRange(entry.Kind, usage, quality, out float view, out float shadow)) continue;
                    if (pipeline) shadow = Mathf.Min(shadow, pipeline.shadowDistance);
                    minView = Mathf.Min(minView, view); maxView = Mathf.Max(maxView, view);
                    minShadow = Mathf.Min(minShadow, shadow); maxShadow = Mathf.Max(maxShadow, shadow);
                    validUsages++;
                }
                EditorGUILayout.LabelField("Effective view range", validUsages == 0 ? "Unavailable" : minView == maxView ? maxView.ToString("0.#") + " m" : minView.ToString("0.#") + "–" + maxView.ToString("0.#") + " m");
                EditorGUILayout.LabelField("Effective shadow cap", validUsages == 0 ? "Unavailable" : quality.ShadowMode == InstanceShadowMode.Off ? "Off" : minShadow == maxShadow ? maxShadow.ToString("0.#") + " m" : minShadow.ToString("0.#") + "–" + maxShadow.ToString("0.#") + " m");
                if (VegetationQualityGUI.Draw(ref quality, true, ref fields))
                {
                    Undo.RecordObject(profile, "Change vegetation override");
                    if (fields == VegetationQualityFields.None) profile.RemoveOverride(entry.Kind, entry.Source);
                    else profile.SetOverride(entry.Kind, entry.Source, fields, quality);
                    EditorUtility.SetDirty(profile);
                    _error = null;
                }
                if (saved != null && GUILayout.Button("Reset source to defaults"))
                {
                    Undo.RecordObject(profile, "Reset vegetation override");
                    profile.RemoveOverride(entry.Kind, entry.Source);
                    EditorUtility.SetDirty(profile);
                }
            }
            catch (Exception exception) { _error = exception.Message; }
        }

        // Mirrors the limits of InstanceRenderer: a set or container view limit applies only without a source view
        // distance, and the shadow range never exceeds the view limit of the owner.
        private static bool TryGetUsageRange(VegetationKind kind, VegetationCatalog.Usage usage,
            InstanceQualitySettings quality, out float view, out float shadow)
        {
            view = shadow = 0;
            float ownerView;
            float ownerShadow;
            if (usage.Provider)
            {
                UnityEngine.Terrain terrain = usage.Provider.Source;
                if (!terrain) return false;
                view = quality.ViewDistance > 0 ? quality.ViewDistance :
                    kind == VegetationKind.Detail ? terrain.detailObjectDistance : terrain.treeDistance;
                shadow = quality.ShadowDistance > 0
                    ? Mathf.Min(quality.ShadowDistance, usage.Provider.ShadowDistanceLimit)
                    : usage.Provider.ShadowDistanceLimit;
                return true;
            }
            if (usage.Owner is InstanceSet set && set)
            {
                ownerView = set.MaxDistance;
                ownerShadow = set.ShadowDistance;
            }
            else if (usage.Owner is InstanceContainer container && container)
            {
                ownerView = container.MaxDistance;
                ownerShadow = container.ShadowDistance;
            }
            else
            {
                return false;
            }
            view = quality.ViewDistance > 0 ? quality.ViewDistance : ownerView;
            shadow = Mathf.Min(ownerView, ownerShadow);
            if (quality.ShadowDistance > 0)
            {
                shadow = Mathf.Min(shadow, quality.ShadowDistance);
            }
            return true;
        }

        private void Try(Action action)
        {
            try { action(); _error = null; }
            catch (Exception exception) { _error = exception.Message; }
        }
    }
}
