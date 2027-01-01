#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LoogaSoft.VirtualGeometry;
using UnityEngine;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// Builds the virtual geometry of one generator output on a worker thread in edit mode. This build takes some seconds
    /// for a large rock. The rock draws as meshes until the build ends, so it does not stop the editor.
    /// </summary>
    internal sealed class RockFaceVirtualBuild
    {
        // Outputs that build at the same time. The other processor cores stay free for the editor.
        private const int MaximumBuilds = 3;

        private sealed class Work : ILiveWork
        {
            public string WorkName => LiveWork.VirtualGeometry;
            public bool HasPendingWork => Waiting.Count > 0 || Running.Count > 0;
        }

        private static readonly List<RockFaceVirtualBuild> Waiting = new();
        private static readonly List<RockFaceVirtualBuild> Running = new();

        private readonly Mesh[] _meshes;
        private readonly Action<RockFaceVirtualGeometry.Entry[]> _finished;
        private Task<RockFaceVirtualGeometry.Entry[]> _task;
        private volatile bool _canceled;

        private RockFaceVirtualBuild(Mesh[] meshes, Action<RockFaceVirtualGeometry.Entry[]> finished)
        {
            _meshes = meshes;
            _finished = finished;
        }

        /// <summary>Queues a build. Main thread.</summary>
        /// <param name="meshes">The finest rock mesh of each chunk. They must stay readable until the build ends.</param>
        /// <param name="finished">
        /// Gets the entries on the main thread, or null when the build failed. A canceled build does not call it.
        /// </param>
        public static RockFaceVirtualBuild Add(Mesh[] meshes, Action<RockFaceVirtualGeometry.Entry[]> finished)
        {
            var build = new RockFaceVirtualBuild(meshes, finished);
            Waiting.Add(build);
            return build;
        }

        /// <summary>Stops the build. The meshes can be destroyed after it. Main thread.</summary>
        public void Cancel()
        {
            _canceled = true;
            Waiting.Remove(this);
        }

        [UnityEditor.InitializeOnLoadMethod]
        private static void Watch()
        {
            LiveWork.Add(new Work());
            UnityEditor.EditorApplication.update += Update;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += EndBuilds;
            UnityEditor.EditorApplication.quitting += EndBuilds;
        }

        // Finishes at most one build and starts at most one build in each editor update.
        private static void Update()
        {
            for (int index = 0; index < Running.Count; index++)
            {
                RockFaceVirtualBuild build = Running[index];
                if (!build._task.IsCompleted) continue;
                Running.RemoveAt(index);
                build.Finish();
                break;
            }
            if (Waiting.Count == 0 || Running.Count >= MaximumBuilds) return;
            RockFaceVirtualBuild next = Waiting[0];
            Waiting.RemoveAt(0);
            next.Start();
            Running.Add(next);
        }

        private void Start()
        {
            var sources = new VgMeshSource[_meshes.Length];
            var cutAways = new bool[_meshes.Length];
            for (int index = 0; index < sources.Length; index++)
            {
                sources[index] = VgMeshSource.FromMesh(_meshes[index], 0);
                cutAways[index] = RockFaceChunks.HasCutAway(_meshes[index]);
            }
            _task = Task.Run(() =>
            {
                var entries = new RockFaceVirtualGeometry.Entry[sources.Length];
                for (int index = 0; index < entries.Length && !_canceled; index++)
                {
                    entries[index] = RockFaceVirtualGeometry.Build(sources[index], cutAways[index]);
                    sources[index] = null;
                }
                return entries;
            });
        }

        private void Finish()
        {
            if (_task.IsFaulted) Debug.LogException(_task.Exception);
            if (!_canceled) _finished(_task.IsFaulted ? null : _task.Result);
        }

        // A worker must not run while the scripts unload. The next domain builds the rest.
        private static void EndBuilds()
        {
            Waiting.Clear();
            foreach (RockFaceVirtualBuild build in Running)
            {
                build._canceled = true;
            }
            foreach (RockFaceVirtualBuild build in Running)
            {
                // Unlike Wait, this does not throw the error of a failed build.
                Task.WaitAny(build._task);
            }
            Running.Clear();
        }
    }
}
#endif
