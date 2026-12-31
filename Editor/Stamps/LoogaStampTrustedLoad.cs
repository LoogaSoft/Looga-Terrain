using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LoogaSoft.Inspector.Editor;
using LoogaSoft.Terrain.Surface;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Keeps the texture layer maps and the stored placements of a stamp world over an editor start or a scene load.
    /// After a scene save in which the world is settled, the maps and placements go to the Library folder with a record
    /// of the saved files and the source textures. At the next load the world takes them back when the scene file,
    /// the terrain files and the stamp code are unchanged. When the source textures of the waiting modifiers are also
    /// the same as at the save, the load update of those modifiers is replaced by a GPU check: the updater evaluates the
    /// alphamaps of all terrains and updates only the areas where they differ from the saved ones.
    /// </summary>
    /// <remarks>
    /// The files are also the memory of the maps while nobody edits (<see cref="StampMap"/>): a load takes only their paths,
    /// and a save writes only the maps that changed. The record names the file of each map, so files of older saves stay.
    /// Without this, each load evaluated the textures and the placements of all terrains again (Kubera World: about 40 s).
    /// The height modifiers that wait at a load already write no heights (LoogaStampWorldUpdater.WaitingAtLoad).
    /// Any difference or a missing file gives the normal load update. The record is deleted at the start of each save,
    /// so an unsettled save leaves no record, and the next load names the reason. A quit also writes the record when the
    /// world is settled and its scene has no unsaved changes: a load without a record leaves changed terrain data, which
    /// Unity writes at the quit, so an older record would not match the files.
    /// </remarks>
    [InitializeOnLoad]
    internal static class LoogaStampTrustedLoad
    {
        private const string RecordName = "record.json";
        private const string ReasonName = "no-record.txt";
        private const string PlacementsName = "placements.bin";
        private const string DataPrefix = "data_";

        [Serializable]
        private sealed class Record
        {
            public string StampVersion;
            public string Scene;
            public string[] Terrains;
            public string Sources;
            // The name and the texture hash of each source in Sources, to name a source that differs at a load.
            public string[] SourceParts;
            public string Data;
            // The terrains with saved layer maps, as index and resolution, and the files relative to the world folder.
            public int[] Tiles;
            public int[] Widths;
            public string[] LayerFiles;
            public string[] WeightFiles;
            public string[] Objects;
            // True when only live updates wrote the alphamaps since the scene load. A full texture rebuild since the
            // load sets it false, and the next load then checks the alphamaps: after such saves, the saved alphamaps of
            // some terrains differed from the evaluation (cause not found). An old record reads false.
            public bool LiveUpdatesOnly;
            // The terrains with saved base heights (heights without the raised ground), as index and resolution.
            public int[] BaseTiles;
            public int[] BaseResolutions;
            public string[] BaseFiles;
        }

        // A save whose GPU readbacks are open. A later save of the same world replaces it.
        private sealed class PendingSave
        {
            public LoogaStampWorld World;
            public string Folder;
            public string ScenePath;
            public Record Record;
            public int Remaining;
            public bool Failed;
            // True when a stamp update ran after the save: the terrains no longer hold the saved result.
            public bool Updated;
            public Action<Rect> OnUpdate;
            public readonly List<AsyncGPUReadbackRequest> Requests = new();
        }

        private static readonly Dictionary<LoogaStampWorld, PendingSave> Pending = new();
        // The record of the saved result of each world that took a saved result at its load.
        private static readonly Dictionary<LoogaStampWorld, Record> TrustedSources = new();
        // Why a world did not take the saved result at its load.
        private static readonly Dictionary<LoogaStampWorld, string> Refusals = new();
        private static readonly List<LoogaStampTextureSource> Sources = new();
        private static byte[] _part;
        // The target path of the scene save that runs now.
        private static string _savingPath;

        static LoogaStampTrustedLoad()
        {
            LoogaStampWorld.FindSavedBaseHeights = FindSavedBaseHeights;
            EditorSceneManager.sceneSaving += (scene, path) => _savingPath = path;
            EditorSceneManager.sceneSaved += OnSceneSaved;
            EditorApplication.quitting += SaveAtQuit;
            AssemblyReloadEvents.beforeAssemblyReload += () => CompletePendingSaves(false);
        }

        #region Save
        private static void OnSceneSaved(Scene scene)
        {
            // A saved copy of the scene changes neither the scene file nor the result of the world.
            if (_savingPath != null && _savingPath != scene.path) return;

            foreach (LoogaStampWorld world in new List<LoogaStampWorld>(LoogaStampWorld.EnabledWorlds))
            {
                if (!world || !world.UpdateInEditor || world.gameObject.scene != scene) continue;
                try
                {
                    Save(world, scene.path);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    Debug.LogWarning("Looga Stamps: the result could not be kept for the next load (" +
                        exception.Message + "). The next load updates all terrains.", world);
                }
            }
        }

        private static void Save(LoogaStampWorld world, string scenePath)
        {
            string folder = FolderOf(world);
            Directory.CreateDirectory(folder);
            // A record of an older save must not stay when this save writes none.
            File.Delete(Path.Combine(folder, RecordName));
            RemovePending(world);
            if (!LoogaStampWorldUpdater.IsSettled(world))
            {
                KeepNone(folder, "the last save was not settled");
                return;
            }
            if (AnyModifierWaits(world))
            {
                KeepNone(folder, "a stamp waited for its texture source at the last save");
                return;
            }
            if (!world.HasAllTextureLayers() || !world.HasStoredPlacements)
            {
                KeepNone(folder, "the world had no complete result at the last save");
                return;
            }
            var parts = new List<string>();
            string sources = SourceHash(world, parts);
            if (sources == null)
            {
                KeepNone(folder, "a source texture was not readable at the last save");
                return;
            }

            string data = DataPrefix + DateTime.UtcNow.Ticks;
            string dataFolder = Path.Combine(folder, data);
            Directory.CreateDirectory(dataFolder);
            var record = new Record
            {
                StampVersion = LoogaStampWorld.StampCodeVersion, Sources = sources, SourceParts = parts.ToArray(),
                Data = data,
                LiveUpdatesOnly = !world.TexturesRebuiltSinceLoad
            };
            if (!WritePlacements(world, Path.Combine(dataFolder, PlacementsName), record))
            {
                KeepNone(folder, "the placements could not be written at the last save");
                return;
            }
            KeepNone(folder, "the last save did not end");

            var save = new PendingSave { World = world, Folder = folder, ScenePath = scenePath, Record = record };
            var tiles = new List<int>();
            var widths = new List<int>();
            var layerFiles = new List<string>();
            var weightFiles = new List<string>();
            IReadOnlyList<UnityEngine.Terrain> terrains = world.Terrains;
            for (int index = 0; index < terrains.Count; index++)
            {
                UnityEngine.Terrain terrain = terrains[index];
                if (!terrain || !world.TextureLayers.TryGetValue(terrain, out TextureStampEvaluator.TileLayers tile))
                {
                    continue;
                }
                tiles.Add(index);
                widths.Add(tile.Width);
                layerFiles.Add(SaveMap(save, tile.LayersMap, MapName("layers", index)));
                weightFiles.Add(SaveMap(save, tile.WeightsMap, MapName("weights", index)));
            }
            record.Tiles = tiles.ToArray();
            record.Widths = widths.ToArray();
            record.LayerFiles = layerFiles.ToArray();
            record.WeightFiles = weightFiles.ToArray();
            var baseTiles = new List<int>();
            var baseResolutions = new List<int>();
            var baseFiles = new List<string>();
            for (int index = 0; index < terrains.Count; index++)
            {
                StampMap baseHeights = terrains[index] ? world.CompleteBaseHeights(terrains[index]) : null;
                if (baseHeights == null || baseHeights.Format != GraphicsFormat.R16_UNorm) continue;
                baseTiles.Add(index);
                baseResolutions.Add(baseHeights.Width);
                baseFiles.Add(SaveMap(save, baseHeights, MapName("base", index)));
            }
            record.BaseTiles = baseTiles.ToArray();
            record.BaseResolutions = baseResolutions.ToArray();
            record.BaseFiles = baseFiles.ToArray();
            Pending[world] = save;
            save.OnUpdate = _ => save.Updated = true;
            world.HeightsUpdated += save.OnUpdate;
            world.TexturesUpdated += save.OnUpdate;
            world.PlacementsUpdated += save.OnUpdate;
            if (save.Remaining == 0) FinishLater();
        }

        // Puts a map into the save. Returns its file relative to the world folder. A map with a file is not written again:
        // a file of an older save stays where it is, and a file from the Temp folder moves into this save. The other maps
        // get a file from an async readback.
        private static string SaveMap(PendingSave save, StampMap map, string name)
        {
            string path = Path.Combine(save.Folder, save.Record.Data, name);
            if (map.FilePath != null)
            {
                if (IsInFolder(map.FilePath, save.Folder)) return Path.GetRelativePath(save.Folder, map.FilePath);
                map.MoveFile(path);
                return Path.GetRelativePath(save.Folder, path);
            }
            save.Remaining++;
            int version = map.Version;
            save.Requests.Add(AsyncGPUReadback.Request(map.Texture, 0,
                request => OnReadback(save, request, path, map, version)));
            return Path.GetRelativePath(save.Folder, path);
        }

        private static bool IsInFolder(string path, string folder)
        {
            return Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }

        private static void RemovePending(LoogaStampWorld world)
        {
            if (!Pending.Remove(world, out PendingSave save) || !world) return;

            world.HeightsUpdated -= save.OnUpdate;
            world.TexturesUpdated -= save.OnUpdate;
            world.PlacementsUpdated -= save.OnUpdate;
        }

        // The reason why the folder holds no record, for the next load.
        private static void KeepNone(string folder, string reason)
        {
            File.WriteAllText(Path.Combine(folder, ReasonName), reason);
        }

        // Unity writes the changed terrain data at the quit. A settled world without unsaved scene changes saves them
        // first and keeps its result, so the next start does not update all terrains.
        private static void SaveAtQuit()
        {
            CompletePendingSaves(true);
            // During a load the world can look settled between two updates, with a result that is not complete.
            if (Application.isPlaying || !LoogaActivity.IsLoadSettled || LoogaActivity.PendingWork.Count > 0) return;

            foreach (LoogaStampWorld world in new List<LoogaStampWorld>(LoogaStampWorld.EnabledWorlds))
            {
                if (!world || !world.UpdateInEditor) continue;
                Scene scene = world.gameObject.scene;
                if (scene.isDirty || string.IsNullOrEmpty(scene.path) || !LoogaStampWorldUpdater.IsSettled(world)) continue;
                try
                {
                    world.SynchronizeHeights();
                    world.SynchronizeTextures();
                    bool changed = SaveTerrains(world);
                    string recordPath = Path.Combine(FolderOf(world), RecordName);
                    if (!changed && File.Exists(recordPath) &&
                        Mismatch(world, JsonUtility.FromJson<Record>(File.ReadAllText(recordPath))) == null) continue;

                    Save(world, scene.path);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
                                                  exception is ArgumentException)
                {
                    Debug.LogWarning("Looga Stamps: the result could not be kept for the next start (" +
                        exception.Message + ").", world);
                }
            }
            CompletePendingSaves(true);
        }

        // Saves the changed terrain data of the world. Returns true when there was one.
        // The files import in one refresh at the end. Outside an asset editing block, each save started its own import
        // refresh (Kubera World 2026-12-13: 47 refreshes of 1.4 to 7.2 s after one scene save).
        private static bool SaveTerrains(LoogaStampWorld world)
        {
            bool saved = false;
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (UnityEngine.Terrain terrain in world.Terrains)
                {
                    if (!terrain || !terrain.terrainData || !IsTerrainDirty(terrain)) continue;
                    AssetDatabase.SaveAssetIfDirty(terrain.terrainData);
                    LoogaControlMaps maps = ControlMapsOf(terrain);
                    if (maps) AssetDatabase.SaveAssetIfDirty(maps);
                    saved = true;
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }
            return saved;
        }

        // The packed storage asset of a terrain, or null when its terrain data holds the texture layers.
        private static LoogaControlMaps ControlMapsOf(UnityEngine.Terrain terrain)
        {
            return LoogaTerrainTile.TryGet(terrain, out LoogaTerrainSurfaceBinding binding) ? binding.ControlMaps : null;
        }

        // A terrain with unsaved changes: its terrain data, or the asset of its packed texture layers.
        private static bool IsTerrainDirty(UnityEngine.Terrain terrain)
        {
            LoogaControlMaps maps = ControlMapsOf(terrain);
            return EditorUtility.IsDirty(terrain.terrainData) || maps && EditorUtility.IsDirty(maps);
        }

        // The file stamp of the terrain data, and of the packed storage asset when the terrain has one.
        private static string TerrainStamp(UnityEngine.Terrain terrain)
        {
            string stamp = FileStamp(AssetDatabase.GetAssetPath(terrain.terrainData));
            LoogaControlMaps maps = ControlMapsOf(terrain);
            return maps ? stamp + " + " + FileStamp(AssetDatabase.GetAssetPath(maps)) : stamp;
        }

        // The stamps are written as GlobalObjectIds, which stay the same over an editor start, and the terrains as their
        // index in the world.
        private static bool WritePlacements(LoogaStampWorld world, string path, Record record)
        {
            var objects = new List<string>();
            var ids = new Dictionary<UnityEngine.Object, int>();
            IReadOnlyList<UnityEngine.Terrain> terrains = world.Terrains;
            bool written;
            using (var writer = new BinaryWriter(new BufferedStream(File.Create(path), 1 << 20)))
            {
                written = world.StoredPlacements.Write(writer, value =>
                {
                    for (int index = 0; index < terrains.Count; index++)
                    {
                        if (terrains[index] == value) return -1 - index;
                    }
                    if (ids.TryGetValue(value, out int id)) return id;
                    id = objects.Count;
                    objects.Add(GlobalObjectId.GetGlobalObjectIdSlow(value).ToString());
                    ids.Add(value, id);
                    return id;
                });
            }
            record.Objects = objects.ToArray();
            return written;
        }

        private static string MapName(string kind, int terrain)
        {
            return kind + "_" + terrain + ".bin";
        }

        // A quit or a script reload soon after a save would drop the open readbacks, and the save would keep no record.
        // The readback callbacks also run inside WaitForCompletion, so the record is written here. A script reload must not
        // save assets.
        private static void CompletePendingSaves(bool canSaveTerrains)
        {
            foreach (PendingSave save in new List<PendingSave>(Pending.Values))
            {
                foreach (AsyncGPUReadbackRequest request in save.Requests)
                {
                    if (!request.done)
                    {
                        request.WaitForCompletion();
                    }
                }
                if (save.Remaining == 0)
                {
                    Finish(save, canSaveTerrains);
                }
            }
        }

        // The saves whose readbacks are done. A readback callback can run while a camera renders, so the asset saves wait
        // for the next editor update.
        private static void FinishReady()
        {
            EditorApplication.update -= FinishReady;
            foreach (PendingSave save in new List<PendingSave>(Pending.Values))
            {
                if (save.Remaining == 0)
                {
                    Finish(save, true);
                }
            }
        }

        private static void FinishLater()
        {
            EditorApplication.update -= FinishReady;
            EditorApplication.update += FinishReady;
        }

        private static void OnReadback(PendingSave save, AsyncGPUReadbackRequest request, string path, StampMap map,
            int version)
        {
            save.Remaining--;
            // A later save of the world replaced this one.
            if (!Pending.TryGetValue(save.World, out PendingSave current) || current != save) return;
            try
            {
                if (request.hasError)
                {
                    save.Failed = true;
                }
                else
                {
                    NativeArray<byte> data = request.GetData<byte>();
                    StampMap.WriteFile(path, data, ref _part);
                    // The map is in its file now, so it can leave the graphics memory.
                    if (map.Version == version)
                    {
                        map.SetFile(path, false);
                    }
                }
                if (save.Remaining == 0) FinishLater();
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                save.Failed = true;
                RemovePending(save.World);
            }
        }

        // All maps are written. The record names the saved files as they are now, after the scene and asset save.
        private static void Finish(PendingSave save, bool canSaveTerrains)
        {
            if (!Pending.TryGetValue(save.World, out PendingSave current) || current != save) return;
            RemovePending(save.World);
            if (save.Failed || !save.World) return;

            // Unity can mark terrain data as changed after the scene save without a stamp update (seen in Kubera World
            // after a save that also wrote road meshes, cause not found). The data still hold the saved result.
            if (canSaveTerrains && !save.Updated)
            {
                SaveTerrains(save.World);
            }
            Record record = save.Record;
            IReadOnlyList<UnityEngine.Terrain> terrains = save.World.Terrains;
            record.Terrains = new string[terrains.Count];
            for (int index = 0; index < terrains.Count; index++)
            {
                TerrainData data = terrains[index] ? terrains[index].terrainData : null;
                // A terrain with unsaved changes is not the file on disk.
                if (data && IsTerrainDirty(terrains[index]))
                {
                    KeepNone(save.Folder, "the terrain data of " + data.name + " changed after the last save");
                    return;
                }
                record.Terrains[index] = data ? TerrainStamp(terrains[index]) : string.Empty;
            }
            record.Scene = FileStamp(save.ScenePath);
            File.WriteAllText(Path.Combine(save.Folder, RecordName), JsonUtility.ToJson(record));
            File.Delete(Path.Combine(save.Folder, ReasonName));
            DeleteUnusedFiles(save.World, save.Folder, record);
        }

        // Deletes the files of older saves that neither the record nor a map of the world names.
        private static void DeleteUnusedFiles(LoogaStampWorld world, string worldFolder, Record record)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] files in new[] { record.LayerFiles, record.WeightFiles, record.BaseFiles })
            {
                foreach (string file in files) used.Add(Path.GetFullPath(Path.Combine(worldFolder, file)));
            }
            foreach (StampMap map in world.StoredMaps)
            {
                if (map.FilePath != null) used.Add(Path.GetFullPath(map.FilePath));
            }
            foreach (string folder in Directory.GetDirectories(worldFolder, DataPrefix + "*"))
            {
                if (Path.GetFileName(folder) == record.Data) continue;
                bool empty = true;
                foreach (string file in Directory.GetFiles(folder))
                {
                    if (used.Contains(Path.GetFullPath(file)))
                    {
                        empty = false;
                        continue;
                    }
                    File.Delete(file);
                }
                if (empty) Directory.Delete(folder, true);
            }
        }
        #endregion

        #region Load
        /// <summary>
        /// Gives the world its saved maps and placements at the first capture after a load, when the scene file, the
        /// terrain files and the stamp code are the same as at the save. A world that kept them over a script reload
        /// keeps its own.
        /// </summary>
        internal static void AdoptAtLoad(LoogaStampWorld world)
        {
            TrustedSources.Remove(world);
            Refusals.Remove(world);
            if (world.HasAllTextureLayers() && world.HasStoredPlacements) return;
            try
            {
                string refusal = Adopt(world);
                if (refusal != null)
                {
                    Refusals[world] = refusal;
                }
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
                                              exception is ArgumentException)
            {
                Debug.LogWarning("Looga Stamps: the saved result could not be read (" + exception.Message + "). " +
                    "The world updates all terrains.", world);
                Refusals[world] = "the saved result could not be read";
            }
        }

        /// <summary>
        /// True when the world took a saved result at its load and the source textures of its texture and placement
        /// modifiers are the same as at the save. The saved terrains then hold the result of those modifiers.
        /// </summary>
        /// <param name="check">True when the saved alphamaps must be checked against an evaluation.</param>
        /// <param name="refusal">Why the saved result is not used, for the update note. Null when it is used.</param>
        internal static bool SourcesMatchSave(LoogaStampWorld world, out bool check, out string refusal)
        {
            check = true;
            if (!TrustedSources.Remove(world, out Record record))
            {
                refusal = Refusals.TryGetValue(world, out string reason) ? reason : "no saved result was taken";
                return false;
            }
            if (record.Sources != SourceHash(world))
            {
                refusal = "the source textures differ from the save" + SourceDifference(world, record);
                return false;
            }
            refusal = null;
            check = !record.LiveUpdatesOnly;
            return true;
        }

        // Runs when the world enables. The files and the stamp code must be the same as at the save.
        private static void FindSavedBaseHeights(LoogaStampWorld world)
        {
            if (!world.UpdateInEditor || string.IsNullOrEmpty(world.gameObject.scene.path)) return;
            try
            {
                string folder = FolderOf(world);
                string recordPath = Path.Combine(folder, RecordName);
                if (!File.Exists(recordPath)) return;
                var record = JsonUtility.FromJson<Record>(File.ReadAllText(recordPath));
                if (Mismatch(world, record) != null || record.BaseTiles == null || record.BaseResolutions == null ||
                    record.BaseFiles == null) return;
                // The scene, the terrains and the stamp code are those of the save, so the heights are the saved heights.
                world.HeightsMatchSave = true;
                for (int k = 0; k < record.BaseTiles.Length; k++)
                {
                    int index = record.BaseTiles[k];
                    UnityEngine.Terrain terrain = index < world.Terrains.Count ? world.Terrains[index] : null;
                    if (!terrain || !terrain.terrainData) continue;
                    var tile = new StampTile(terrain);
                    RenderTextureDescriptor descriptor = HeightStampEvaluator.OutputDescriptor(tile);
                    string path = Path.Combine(folder, record.BaseFiles[k]);
                    if (tile.Resolution != record.BaseResolutions[k] ||
                        descriptor.graphicsFormat != GraphicsFormat.R16_UNorm ||
                        !StampMap.IsFileComplete(path, descriptor)) continue;
                    world.AdoptBaseHeights(terrain,
                        new StampMap(path, false, descriptor, HeightStampEvaluator.OutputName(tile), false));
                }
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
                                              exception is ArgumentException)
            {
                // The heights only save time: the world evaluates the missing ones.
            }
        }

        // Null when the world took the saved result, else the reason.
        private static string Adopt(LoogaStampWorld world)
        {
            string folder = FolderOf(world);
            string recordPath = Path.Combine(folder, RecordName);
            if (!File.Exists(recordPath))
            {
                string reasonPath = Path.Combine(folder, ReasonName);
                return "no record" + (File.Exists(reasonPath) ? " (" + File.ReadAllText(reasonPath) + ")" : string.Empty);
            }

            var record = JsonUtility.FromJson<Record>(File.ReadAllText(recordPath));
            string mismatch = Mismatch(world, record);
            if (mismatch != null) return mismatch;

            string dataFolder = Path.Combine(folder, record.Data);
            UnityEngine.Object[] objects = FindObjects(record);
            if (objects == null) return "a saved object id is not valid";

            StampPlacements placements;
            using (var reader = new BinaryReader(new BufferedStream(
                       File.OpenRead(Path.Combine(dataFolder, PlacementsName)), 1 << 20)))
            {
                placements = StampPlacements.Read(reader, id => Find(world, objects, id));
            }
            if (placements == null) return "the saved placements could not be read";

            var tiles = new List<TextureStampEvaluator.TileLayers>();
            for (int k = 0; k < record.Tiles.Length; k++)
            {
                int index = record.Tiles[k];
                UnityEngine.Terrain terrain = index < world.Terrains.Count ? world.Terrains[index] : null;
                if (!terrain || !terrain.terrainData ||
                    TextureStampEvaluator.ControlResolution(terrain) != record.Widths[k])
                {
                    return "the alphamap size of a terrain changed";
                }
                RenderTextureDescriptor descriptor = TextureStampEvaluator.MapDescriptor(record.Widths[k]);
                string layers = Path.Combine(folder, record.LayerFiles[k]);
                string weights = Path.Combine(folder, record.WeightFiles[k]);
                if (!StampMap.IsFileComplete(layers, descriptor) || !StampMap.IsFileComplete(weights, descriptor))
                {
                    return "a saved map could not be read";
                }
                tiles.Add(new TextureStampEvaluator.TileLayers(terrain,
                    new StampMap(layers, false, descriptor, TextureStampEvaluator.TileLayers.LayersName, true),
                    new StampMap(weights, false, descriptor, TextureStampEvaluator.TileLayers.WeightsName, true)));
            }
            if (tiles.Count == 0) return "the save has no maps";

            foreach (TextureStampEvaluator.TileLayers tile in tiles)
            {
                world.AdoptTextureLayers(tile);
            }
            world.AdoptStoredPlacements(placements);
            TrustedSources[world] = record;
            return null;
        }

        // Null when the saved files and the stamp code are the same as at the save, and nothing changed them in memory
        // since the load. Else the first difference.
        private static string Mismatch(LoogaStampWorld world, Record record)
        {
            if (record == null || record.Tiles == null || record.Terrains == null || record.Objects == null ||
                record.Widths == null || record.LayerFiles == null || record.WeightFiles == null || string.IsNullOrEmpty(record.Data))
            {
                return "the record is incomplete";
            }
            if (record.StampVersion != LoogaStampWorld.StampCodeVersion) return "the stamp code changed";
            if (record.Scene != FileStamp(world.gameObject.scene.path)) return "the scene file changed";
            if (world.PlacementSetChanged) return "the placement set changed";

            IReadOnlyList<UnityEngine.Terrain> terrains = world.Terrains;
            if (record.Terrains.Length != terrains.Count)
            {
                return "the world has " + terrains.Count + " terrains, the save " + record.Terrains.Length;
            }
            for (int index = 0; index < terrains.Count; index++)
            {
                TerrainData data = terrains[index] ? terrains[index].terrainData : null;
                if (data && IsTerrainDirty(terrains[index])) return "the terrain data of " + data.name + " is dirty";
                string stamp = data ? TerrainStamp(terrains[index]) : string.Empty;
                if (stamp != record.Terrains[index])
                {
                    return "the terrain data file of " + (data ? data.name : "terrain " + index) + " changed (now '" +
                        stamp + "' at '" + (data ? AssetDatabase.GetAssetPath(data) : "") + "', saved '" +
                        record.Terrains[index] + "')";
                }
            }
            return null;
        }

        // One call for all objects: each single GlobalObjectIdentifierToObjectSlow call took about 63 ms in Kubera World
        // (88 stamps: 5.6 s, batched: 0.07 s).
        private static UnityEngine.Object[] FindObjects(Record record)
        {
            var ids = new GlobalObjectId[record.Objects.Length];
            for (int index = 0; index < ids.Length; index++)
            {
                if (!GlobalObjectId.TryParse(record.Objects[index], out ids[index])) return null;
            }
            var objects = new UnityEngine.Object[ids.Length];
            GlobalObjectId.GlobalObjectIdentifiersToObjectsSlow(ids, objects);
            return objects;
        }

        private static UnityEngine.Object Find(LoogaStampWorld world, UnityEngine.Object[] objects, int id)
        {
            if (id < 0)
            {
                int index = -1 - id;
                return index < world.Terrains.Count ? world.Terrains[index] : null;
            }
            return id < objects.Length ? objects[id] : null;
        }
        #endregion

        #region Checks
        private static string FolderOf(LoogaStampWorld world)
        {
            string id = GlobalObjectId.GetGlobalObjectIdSlow(world).ToString();
            return Path.Combine(Path.GetDirectoryName(Application.dataPath), "Library", "LoogaStampWorld", "Trusted",
                Hash128.Compute(id).ToString());
        }

        // Size and write time of a file. A save, a checkout or a copy changes them.
        private static string FileStamp(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            var file = new FileInfo(Path.GetFullPath(path));
            return file.Exists ? file.Length + ":" + file.LastWriteTimeUtc.Ticks : "missing";
        }

        // True when an enabled modifier waits for its texture source or its layers. The terrains then lack its result.
        private static bool AnyModifierWaits(LoogaStampWorld world)
        {
            world.GetComponentsInChildren(false, Sources);
            foreach (LoogaStampTextureSource source in Sources)
            {
                if (!source.isActiveAndEnabled) continue;
                if (Waits<LoogaTextureModifier>(source) || Waits<LoogaPlacementModifier>(source) ||
                    Waits<LoogaHeightModifier>(source)) return true;
            }
            foreach (LoogaHeightLayerStamp stamp in world.GetComponentsInChildren<LoogaHeightLayerStamp>(false))
            {
                if (stamp.enabled && !stamp.IsReady) return true;
            }
            return false;
        }

        private static bool Waits<T>(LoogaStampTextureSource source) where T : Component
        {
            return source.TryGetComponent(out T stamp) && LoogaStampTextureSource.Waits(stamp);
        }

        // A hash of the textures that the sources give to texture and placement modifiers, in hierarchy order. Null when
        // a texture cannot be read on the CPU. The sources of height modifiers are not in it: their saved heights are
        // trusted at a load in any case.
        // With parts, also gives the name and the texture hash of each source.
        private static string SourceHash(LoogaStampWorld world, List<string> parts = null)
        {
            var hash = new Hash128();
            parts?.Clear();
            world.GetComponentsInChildren(false, Sources);
            for (int index = 0; index < Sources.Count; index++)
            {
                LoogaStampTextureSource source = Sources[index];
                if (!source.isActiveAndEnabled || source.TryGetComponent(out LoogaHeightModifier _)) continue;
                hash.Append(index);
                if (!AppendSource(ref hash, source)) return null;
                if (parts == null) continue;

                var part = new Hash128();
                AppendSource(ref part, source);
                parts.Add(source.name + " [" + TextureNames(source) + "]|" + part);
            }
            return hash.ToString();
        }

        private static string TextureNames(LoogaStampTextureSource source)
        {
            return string.Join(", ", new[] { source.HeightSource, source.FalloffSource, source.WeightNoiseSource,
                source.Weight2NoiseSource }.Where(texture => texture).Select(texture => texture.name));
        }

        private static bool AppendSource(ref Hash128 hash, LoogaStampTextureSource source)
        {
            return Append(ref hash, source.HeightSource) && Append(ref hash, source.FalloffSource) &&
                Append(ref hash, source.WeightNoiseSource) && Append(ref hash, source.Weight2NoiseSource);
        }

        // The number of sources that differ from the save and the name of the first one, or empty for an old record.
        private static string SourceDifference(LoogaStampWorld world, Record record)
        {
            var parts = new List<string>();
            if (record.SourceParts == null || SourceHash(world, parts) == null) return string.Empty;
            if (parts.Count != record.SourceParts.Length)
            {
                return " (" + parts.Count + " sources, the save " + record.SourceParts.Length + ")";
            }
            int first = -1, count = 0;
            for (int index = 0; index < parts.Count; index++)
            {
                if (Hash(parts[index]) == Hash(record.SourceParts[index])) continue;
                count++;
                if (first < 0)
                {
                    first = index;
                }
            }
            return first < 0 ? string.Empty : " (" + count + " of " + parts.Count + " sources, first: " +
                parts[first].Substring(0, parts[first].LastIndexOf('|')) + ", saved: " +
                record.SourceParts[first].Substring(0, record.SourceParts[first].LastIndexOf('|')) + ")";
        }

        // The texture hash of a source part.
        private static string Hash(string part)
        {
            return part.Substring(part.LastIndexOf('|') + 1);
        }

        private static bool Append(ref Hash128 hash, UnityEngine.Object texture)
        {
            if (!texture)
            {
                hash.Append(0);
                return true;
            }
            if (texture is StampMask mask)
            {
                hash.Append(mask.Width);
                hash.Append(mask.Height);
                hash.Append((int)mask.Format);
                hash.Append(mask.Pixels);
                return true;
            }
            if (texture is not Texture2D readable || !readable.isReadable) return false;

            hash.Append(readable.width);
            hash.Append(readable.height);
            hash.Append((int)readable.graphicsFormat);
            hash.Append(readable.GetRawTextureData<byte>());
            return true;
        }
        #endregion
    }
}
