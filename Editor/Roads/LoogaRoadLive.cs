using System;
using System.Collections.Generic;
using System.Diagnostics;
using LoogaSoft.Terrain.Geology;
using LoogaSoft.Terrain.Stamps;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Splines;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Roads.Editor
{
    /// <summary>
    /// Keeps the road slabs, their shoulder and clear masks and the bridge parts of the road network live. Road, pad
    /// and bridge marker changes (also by undo) mark the inputs as changed, and height writes of the stamp world mark
    /// the changed ground. When the world has settled (heights written and synchronized), LoogaRoadSlabs.UpdateLive runs
    /// the road topology in full and builds only the slabs whose shape, neighbours or ground changed. The masks change
    /// in memory and reach the shoulder and clear stamps through stamp texture sources. Bridges whose markers, road
    /// ends or pier ground changed are built again. The roads are live when the shoulder and clear stamps have texture
    /// sources.
    /// </summary>
    /// <remarks>
    /// The update runs in <see cref="LoogaStampWorld.BeforeChangeCapture"/>, so the world applies the changed masks in
    /// the same tick. The first update after a load keeps the saved meshes and sets the masks before the first capture
    /// of the world, so a load starts no terrain update. The updater follows the first road network of the open
    /// scenes.
    /// </remarks>
    [InitializeOnLoad]
    public static class LoogaRoadLive
    {
        private static LoogaRoadSlabs.LiveState _state = new LoogaRoadSlabs.LiveState();
        private static LoogaRoadNetwork _network;
        private static LoogaStampWorld _world;
        // True after a hierarchy change, so the next editor update finds the road network again.
        private static bool _findNetwork = true;
        // The number of enabled stamp worlds at the last search. After an editor start the scripts load before the
        // scene, so a search without a network repeats when a world is enabled.
        private static int _searchedWorlds = -1;
        // Height writes since the last update, and whether the world settled after them.
        private static Rect? _heights;
        private static bool _settled;
        // Inputs changed since the last update. A change waits for one change capture of the world, so a terrain
        // update that the change starts holds the slab update until it settles.
        private static bool _changed;
        private static bool _rebuildAll;
        // True while the bridges wait for complete heights. They update alone when the heights are complete.
        private static bool _bridgesWait;
        private static int _tick;
        private static int _changeTick;
        // What marked the last change, for the update history.
        private static string _reason;
        private static readonly Queue<string> RecentUpdates = new();

        static LoogaRoadLive()
        {
            Spline.Changed += (_, _, _) => MarkChanged("spline");
            // An undo publishes object change events for the objects that it restores, so an undo that changes no
            // road, pad or bridge marker starts no update (about 0.3 s).
            ObjectChangeEvents.changesPublished += OnChangesPublished;
            EditorSceneManager.sceneOpened += (_, _) => Reset();
            EditorApplication.hierarchyChanged += () => _findNetwork = true;
            EditorApplication.update += Subscribe;
            AssemblyReloadEvents.beforeAssemblyReload += Release;
            TakeAfterReload();
            Subscribe();
        }

        /// <summary>
        /// True skips the live updates, for example during a bulk edit of roads and pads. The changes wait, and the
        /// next update after Suspended goes false includes them.
        /// </summary>
        public static bool Suspended { get; set; }

        /// <summary>The last update: slabs built, masks changed and times.</summary>
        public static string LastUpdate { get; private set; }

        /// <summary>Bridges built again in the last update.</summary>
        public static int LastBridges { get; private set; }

        /// <summary>Time of the last update in seconds, slabs, masks and bridges.</summary>
        public static double LastSeconds { get; private set; }

        /// <summary>Number of updates since the load. Timing checks wait for it to change.</summary>
        public static int Updates { get; private set; }

        /// <summary>The last updates, newest last, one line each.</summary>
        public static string History => string.Join("\n", RecentUpdates);

        #region Commands
        [MenuItem("CONTEXT/LoogaRoadNetwork/Make Roads Live")]
        private static void MakeLiveMenu(MenuCommand command)
        {
            var network = (LoogaRoadNetwork)command.context;
            LoogaRoadSlabs.MakeLive(network);
            UnityEngine.Debug.Log("[LoogaRoadLive] The road slabs, masks and bridges of " + network.name +
                " are live.");
        }

        /// <summary>Builds every slab mesh, both masks and the bridges again with the next change capture.</summary>
        [MenuItem("CONTEXT/LoogaRoadNetwork/Build Live Roads Again")]
        public static void RebuildAll()
        {
            _state.Dispose();
            _state = new LoogaRoadSlabs.LiveState();
            _rebuildAll = true;
        }

        /// <summary>Compares the slabs, the masks and the bridges with a full build in memory. Writes nothing.</summary>
        public static string Compare()
        {
            if (!_network) return "No road network.";
            return LoogaRoadSlabs.CompareWithBuild(_network, _state) + LoogaRoadBridges.Compare(_network);
        }

        [MenuItem("CONTEXT/LoogaRoadNetwork/Compare Live Roads With A Build")]
        private static void CompareMenu()
        {
            UnityEngine.Debug.Log("[LoogaRoadLive] " + Compare());
        }
        #endregion

        #region Changes
        private static void MarkChanged(string reason)
        {
            _changed = true;
            _changeTick = _tick;
            _reason = reason;
        }

        // Changes of a road, a pad or a bridge marker, and every object change of another kind than a property
        // change. Asset changes and scene changes do not count: an update writes the slab meshes (assets) and marks
        // the scene dirty.
        private static void OnChangesPublished(ref ObjectChangeEventStream stream)
        {
            for (int index = 0; index < stream.length; index++)
            {
                ObjectChangeKind kind = stream.GetEventType(index);
                if (kind is ObjectChangeKind.CreateAssetObject or ObjectChangeKind.DestroyAssetObject or
                    ObjectChangeKind.ChangeAssetObjectProperties or ObjectChangeKind.ChangeScene) continue;
                if (kind != ObjectChangeKind.ChangeGameObjectOrComponentProperties)
                {
                    MarkChanged(kind.ToString());
                    return;
                }
                stream.GetChangeGameObjectOrComponentPropertiesEvent(index, out var change);
                Object changed = LoogaSoft.Instancing.EntityIdValues.ChangedObject(change);
                GameObject owner = changed is Component component ? component.gameObject : changed as GameObject;
                if (owner && IsInput(owner.transform))
                {
                    MarkChanged(owner.name);
                    return;
                }
            }
        }

        // The roads, the pads and the bridges of the network are inputs.
        private static bool IsInput(Transform transform)
        {
            if (!_network) return false;
            Transform roads = _network.transform;
            Transform pads = _network.PadRoot;
            Transform bridges = _network.BridgeRoot;
            for (Transform parent = transform; parent; parent = parent.parent)
            {
                if (parent == roads || parent == pads || parent == bridges) return true;
            }
            return false;
        }
        #endregion

        #region World
        // Follows the stamp world of the road network of the open scenes.
        private static void Subscribe()
        {
            int worlds = LoogaStampWorld.EnabledWorlds.Count;
            if (_findNetwork || (!ReferenceEquals(_network, null) && !_network) ||
                (!_network && worlds != _searchedWorlds))
            {
                _findNetwork = false;
                _searchedWorlds = worlds;
                _network = Object.FindAnyObjectByType<LoogaRoadNetwork>();
            }
            LoogaStampWorld world = _network ? _network.World : null;
            if (ReferenceEquals(world, _world)) return;
            Unsubscribe();
            _world = world;
            if (!world) return;
            world.BeforeChangeCapture += OnBeforeCapture;
            world.HeightsUpdated += OnHeightsUpdated;
            world.UpdateSettled += OnUpdateSettled;
        }

        private static void Unsubscribe()
        {
            if (ReferenceEquals(_world, null)) return;
            _world.BeforeChangeCapture -= OnBeforeCapture;
            _world.HeightsUpdated -= OnHeightsUpdated;
            _world.UpdateSettled -= OnUpdateSettled;
            _world = null;
        }

        // True when no update runs or waits and the CPU heights match the generated heights.
        private static bool IsIdle()
        {
            return _world && !_world.IsUpdating && !_world.HasRequestedUpdate && _world.HeightsSynchronized;
        }

        private static void OnHeightsUpdated(Rect region)
        {
            _heights = _heights.HasValue
                ? Rect.MinMaxRect(Mathf.Min(_heights.Value.xMin, region.xMin),
                    Mathf.Min(_heights.Value.yMin, region.yMin), Mathf.Max(_heights.Value.xMax, region.xMax),
                    Mathf.Max(_heights.Value.yMax, region.yMax))
                : region;
            _settled = false;
        }

        private static void OnUpdateSettled(Rect region)
        {
            _settled = true;
        }
        #endregion

        #region Update
        private static void OnBeforeCapture()
        {
            _tick++;
            if (!LoogaRoadSlabs.IsLive(_network)) return;
            KeepMasks();
            if (Suspended) return;
            // The first update keeps the saved meshes and only sets the masks, so it runs at once.
            bool first = _state.Slabs == null && !_rebuildAll;
            if (!first)
            {
                bool ready = _heights.HasValue ? _settled : _rebuildAll || (_changed && _tick > _changeTick + 1);
                if (!ready || !IsIdle())
                {
                    if (_bridgesWait && !_heights.HasValue && !_changed && CanBuildBridges()) UpdateBridges();
                    return;
                }
            }
            Run();
        }

        // A scene load without sceneOpened replaces the stamps, and the new texture sources have no masks. The restore after
        // a player build that takes the scene from the build cache is such a load. Without this, the next texture update
        // painted the roads from the old mask files (Kubera World 2026-12-24). The masks go back before the first capture
        // of the new world, so they start no terrain update. The roads of the new scene are then compared with the state.
        private static void KeepMasks()
        {
            if (!LoogaRoadSlabs.AttachMasks(_network, _state)) return;
            LoogaRoadSlabs.Trace("live: masks set again");
            MarkChanged("new mask stamps");
        }

        // The piers stand on the CPU heights. During a load the rock and the ground rise change the heights for some
        // time, and bridges that follow them mark the scene as changed although the end result is the saved one.
        private static bool CanBuildBridges()
        {
            return IsIdle() && TerrainBaseHeights.AreSettled && !LiveWork.AnyPending(LiveWork.HeightWork);
        }

        private static void UpdateBridges()
        {
            _bridgesWait = false;
            LoogaRoadSlabs.Trace("live: bridges");
            LastBridges = LoogaRoadBridges.UpdateLive(_network);
        }

        private static void Run()
        {
            Rect? heights = _heights;
            bool rebuildAll = _rebuildAll;
            string reason = _changed ? _reason : "none";
            _heights = null;
            _settled = false;
            _changed = false;
            _rebuildAll = false;
            Stopwatch clock = Stopwatch.StartNew();
            try
            {
                LoogaRoadSlabs.Trace("live: update (" + reason + ")");
                LoogaRoadSlabs.LiveUpdate update = LoogaRoadSlabs.UpdateLive(_network, _state, heights, rebuildAll);
                if (CanBuildBridges())
                {
                    UpdateBridges();
                }
                else
                {
                    _bridgesWait = true;
                    LastBridges = 0;
                }
                LoogaRoadSlabs.Trace("live: done");
                LastUpdate = update?.ToString();
            }
            catch (Exception exception)
            {
                UnityEngine.Debug.LogWarning("[LoogaRoadLive] " + exception.Message);
            }
            LastSeconds = clock.Elapsed.TotalSeconds;
            Updates++;
            RecentUpdates.Enqueue(Updates + ": " + LastUpdate + " Bridges " + LastBridges + ", " +
                LastSeconds.ToString("F3") + " s, heights " + (heights.HasValue ? heights.Value.ToString() : "none") +
                ", change " + reason + ".");
            while (RecentUpdates.Count > 10)
            {
                RecentUpdates.Dequeue();
            }
        }

        private static void Reset()
        {
            _state.Dispose();
            _state = new LoogaRoadSlabs.LiveState();
            _heights = null;
            _settled = false;
            _changed = false;
            _bridgesWait = false;
            _findNetwork = true;
            Subscribe();
        }

        private static void Release()
        {
            if (!StoreForReload()) _state.Dispose();
            Unsubscribe();
        }
        #endregion

        #region Script Reload
        private const string ReloadKey = "LoogaSoft.Terrain.Roads.LiveState";

        // The live state of the last domain. The masks stay as textures, so their texels come back from the textures.
        [Serializable]
        private sealed class ReloadState
        {
            public string Code;
            public string[] SlabNames;
            public ulong[] SlabSignatures;
            public string[] PartNames;
            public ulong[] PartShapes;
            public Rect[] PartAreas;
            public Rect GridBox;
            public float GridCell;
            public int GridWidth;
            public int GridDepth;
            public ulong Shoulder;
            public ulong Clear;
            // Work that waited at the reload. An area without width = none.
            public bool Changed;
            public bool BridgesWait;
            public Rect Heights;
        }

        // The road code of this domain. A change of the editor or runtime road assemblies builds the state again.
        private static string CodeVersion =>
            typeof(LoogaRoadSlabs).Assembly.ManifestModule.ModuleVersionId + "|" +
            typeof(LoogaRoadNetwork).Assembly.ManifestModule.ModuleVersionId;

        // Keeps the state over a script reload, with the work that waits. The scene does not change in a reload, so the
        // next domain needs no first update. The masks must stay: the stamp world finishes its open updates in the
        // reload, and without the masks it paints the roads from the old mask files. Returns false when the state must be
        // released.
        private static bool StoreForReload()
        {
            LoogaRoadSlabs.LiveState state = _state;
            if (state.Slabs == null || state.MaskParts == null || state.Grid == null || !state.ShoulderTexture ||
                !state.ClearTexture || _rebuildAll) return false;
            var kept = new ReloadState
            {
                Code = CodeVersion, SlabNames = new string[state.Slabs.Count],
                SlabSignatures = new ulong[state.Slabs.Count], PartNames = new string[state.MaskParts.Count],
                PartShapes = new ulong[state.MaskParts.Count], PartAreas = new Rect[state.MaskParts.Count],
                GridBox = state.Grid.Box, GridCell = state.Grid.Cell, GridWidth = state.Grid.Width,
                GridDepth = state.Grid.Depth, Shoulder = LoogaSoft.Instancing.EntityIdValues.ToValue(state.ShoulderTexture),
                Clear = LoogaSoft.Instancing.EntityIdValues.ToValue(state.ClearTexture), Changed = _changed,
                BridgesWait = _bridgesWait, Heights = _heights ?? default
            };
            int index = 0;
            foreach (KeyValuePair<string, ulong> slab in state.Slabs)
            {
                kept.SlabNames[index] = slab.Key;
                kept.SlabSignatures[index] = slab.Value;
                index++;
            }
            index = 0;
            foreach (KeyValuePair<string, (ulong shape, Rect area)> part in state.MaskParts)
            {
                kept.PartNames[index] = part.Key;
                kept.PartShapes[index] = part.Value.shape;
                kept.PartAreas[index] = part.Value.area;
                index++;
            }
            SessionState.SetString(ReloadKey, JsonUtility.ToJson(kept));
            return true;
        }

        // Takes the state of the last domain when the road code is the same and both mask textures still exist.
        private static void TakeAfterReload()
        {
            string json = SessionState.GetString(ReloadKey, string.Empty);
            SessionState.EraseString(ReloadKey);
            if (json.Length == 0) return;
            var kept = JsonUtility.FromJson<ReloadState>(json);
            var shoulder = LoogaSoft.Instancing.EntityIdValues.ToObject(kept.Shoulder) as Texture2D;
            var clear = LoogaSoft.Instancing.EntityIdValues.ToObject(kept.Clear) as Texture2D;
            int size = kept.GridWidth * kept.GridDepth;
            bool valid = kept.Code == CodeVersion && shoulder && clear && size > 0 &&
                shoulder.width == kept.GridWidth && shoulder.height == kept.GridDepth &&
                clear.width == kept.GridWidth && clear.height == kept.GridDepth && shoulder.isReadable &&
                clear.isReadable;
            if (!valid)
            {
                if (shoulder) Object.DestroyImmediate(shoulder);
                if (clear) Object.DestroyImmediate(clear);
                return;
            }
            var state = new LoogaRoadSlabs.LiveState
            {
                Slabs = new Dictionary<string, ulong>(), MaskParts = new Dictionary<string, (ulong, Rect)>(),
                Grid = new LoogaRoadSlabs.MaskGrid
                {
                    Box = kept.GridBox, Cell = kept.GridCell, Width = kept.GridWidth, Depth = kept.GridDepth
                },
                Shoulder = shoulder.GetPixelData<byte>(0).ToArray(), Clear = clear.GetPixelData<byte>(0).ToArray(),
                NextShoulder = new byte[size], NextClear = new byte[size], ShoulderTexture = shoulder,
                ClearTexture = clear
            };
            for (int index = 0; index < kept.SlabNames.Length; index++)
            {
                state.Slabs[kept.SlabNames[index]] = kept.SlabSignatures[index];
            }
            for (int index = 0; index < kept.PartNames.Length; index++)
            {
                state.MaskParts[kept.PartNames[index]] = (kept.PartShapes[index], kept.PartAreas[index]);
            }
            _state = state;
            _bridgesWait = kept.BridgesWait;
            if (kept.Changed) MarkChanged("script reload");
            if (kept.Heights.width > 0f)
            {
                // The stamp world completes its height work before the reload.
                _heights = kept.Heights;
                _settled = true;
            }
        }
        #endregion
    }
}
