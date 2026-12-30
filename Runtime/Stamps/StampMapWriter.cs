#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Writes the changed maps of idle stamp worlds into the Temp folder of the project and then releases their textures.
    /// It handles one map at a time: an async readback, then a file write on another thread, so the editor does not wait.
    /// Unity empties the Temp folder when it closes. A scene save moves the files into the saved result.
    /// </summary>
    internal static class StampMapWriter
    {
        private sealed class Job
        {
            public StampMap Map;
            public int Version;
            public LoogaStampWorld World;
        }

        private static readonly Queue<Job> s_Jobs = new();
        private static Job s_Job;
        private static string s_Path;
        private static NativeArray<byte> s_Content;
        private static AsyncGPUReadbackRequest s_Request;
        private static bool s_ReadbackDone;
        private static bool s_ReadbackFailed;
        private static Task s_Write;
        // Only the write task uses it, and there is one task at a time.
        private static byte[] s_Part;

        /// <summary>True while maps wait for their file.</summary>
        internal static bool IsBusy => s_Job != null || s_Jobs.Count > 0;

        /// <summary>Writes the map soon and releases its texture when the world is still idle then.</summary>
        internal static void Add(LoogaStampWorld world, StampMap map)
        {
            if (s_Job != null && s_Job.Map == map && s_Job.Version == map.Version) return;
            foreach (Job job in s_Jobs)
            {
                if (job.Map == map && job.Version == map.Version) return;
            }
            s_Jobs.Enqueue(new Job { Map = map, Version = map.Version, World = world });
            EditorApplication.update -= Step;
            EditorApplication.update += Step;
        }

        /// <summary>
        /// Drops the maps that wait and ends the write that runs. Call it before a script reload and before the world
        /// releases its maps. Maps without a file keep their texture.
        /// </summary>
        internal static void Stop()
        {
            s_Jobs.Clear();
            CompleteCurrent();
            End();
        }

        /// <summary>Writes all maps that wait now. For tests.</summary>
        internal static void Complete()
        {
            while (IsBusy)
            {
                Step();
                CompleteCurrent();
            }
            End();
        }

        private static void CompleteCurrent()
        {
            if (s_Job == null) return;
            // The callback of the readback runs in WaitForCompletion.
            if (!s_ReadbackDone) s_Request.WaitForCompletion();
            StepWrite();
            if (s_Write != null)
            {
                try
                {
                    s_Write.Wait();
                }
                catch (AggregateException)
                {
                    // StepWrite reads the result of the task.
                }
                StepWrite();
            }
        }

        private static void Step()
        {
            if (s_Job != null)
            {
                StepWrite();
                if (s_Job != null) return;
            }
            while (s_Jobs.Count > 0)
            {
                Job job = s_Jobs.Dequeue();
                if (job.Map.Version != job.Version || !job.Map.Texture || job.Map.FilePath != null) continue;
                Start(job);
                return;
            }
            End();
        }

        private static void Start(Job job)
        {
            if (!s_Content.IsCreated || s_Content.Length != job.Map.Bytes)
            {
                if (s_Content.IsCreated) s_Content.Dispose();
                s_Content = new NativeArray<byte>(job.Map.Bytes, Allocator.Persistent,
                    NativeArrayOptions.UninitializedMemory);
            }
            s_Job = job;
            s_ReadbackDone = false;
            s_ReadbackFailed = false;
            s_Request = AsyncGPUReadback.RequestIntoNativeArray(ref s_Content, job.Map.Texture, 0, request =>
            {
                s_ReadbackDone = true;
                s_ReadbackFailed = request.hasError;
            });
        }

        // Starts the file write after the readback and ends the job after the write.
        private static unsafe void StepWrite()
        {
            if (!s_ReadbackDone) return;
            if (s_ReadbackFailed)
            {
                s_Job = null;
                return;
            }
            if (s_Write == null)
            {
                s_Path = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp", "LoogaStampWorld", "Maps",
                    Guid.NewGuid().ToString("N") + ".map");
                string path = s_Path;
                int bytes = s_Content.Length;
                var content = (IntPtr)s_Content.GetUnsafeReadOnlyPtr();
                s_Write = Task.Run(() =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    StampMap.WriteFile(path, (void*)content, bytes, ref s_Part);
                });
                return;
            }
            if (!s_Write.IsCompleted) return;

            Job job = s_Job;
            bool written = s_Write.Status == TaskStatus.RanToCompletion;
            if (!written)
            {
                Debug.LogWarning("Looga Stamps: a stored map could not be written (" +
                    s_Write.Exception?.GetBaseException().Message + "). It stays in the graphics memory.", job.World);
            }
            s_Write = null;
            s_Job = null;
            if (written && job.World && job.Map.Version == job.Version && job.Map.Texture && job.Map.FilePath == null)
            {
                job.Map.SetFile(s_Path, true);
                if (job.World.IsIdle) job.Map.ReleaseTexture();
                return;
            }
            try
            {
                // The map changed during the write, or a scene save wrote it first.
                File.Delete(s_Path);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // Unity empties the Temp folder at the next start.
            }
        }

        private static void End()
        {
            EditorApplication.update -= Step;
            if (s_Content.IsCreated) s_Content.Dispose();
            s_Part = null;
        }
    }
}
#endif
