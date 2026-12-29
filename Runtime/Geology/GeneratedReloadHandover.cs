using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("LoogaSoft.Terrain.Water")]
[assembly: InternalsVisibleTo("LoogaSoft.Terrain.Stamps")]

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// Lets generated geometry stay over an editor script reload. Hidden generated objects survive the reload, so a
    /// component can take them back after the reload and does not build them again.
    /// </summary>
    /// <remarks>
    /// The objects of the last domain are valid only when the generator code did not change. The generator code can
    /// change in a reload, so <see cref="CanAdoptFor"/> compares the code version of the generator in this domain with
    /// the version that the last domain stored before the reload. The scene does not change during a reload.
    /// Each generator type has its own code version (<see cref="CodeVersionOf"/>): the shared generator code and the
    /// files of its group. A change of the files of one group keeps the outputs of the other generators.
    /// </remarks>
    internal static class GeneratedReloadHandover
    {
        private const string VersionKey = "LoogaSoft.Terrain.Geology.CodeVersion";
        private const string StampVersionKey = "LoogaSoft.Terrain.Geology.StampCodeVersion";
        // The package folders with the code that makes the generated objects. The other code of the assembly, for example
        // the grass and the terrain renderer, does not change them.
        private static readonly string[] GeneratorFolders = { "Geology", "Surface", "Water" };
        // The package folder with the code of the stamp evaluation.
        private static readonly string[] StampFolders = { "Stamps" };
        private const string AllGroup = "All";

        // A generator group: its component types and the files that only these components use. A file of a group must not
        // declare a type that the shared code or another group uses. All other files are shared, also a new file.
        // Paths are relative to the Runtime folder. A path that ends with '/' is a folder.
        private sealed class GeneratorGroup
        {
            public readonly string Name;
            public readonly string[] Owners;
            public readonly string[] Files;

            public GeneratorGroup(string name, string[] owners, string[] files)
            {
                Name = name;
                Owners = owners;
                Files = files;
            }
        }

        private static readonly GeneratorGroup[] Groups =
        {
            new("Arch", new[] { nameof(BasaltArch) },
                new[] { "Geology/BasaltArch.cs", "Geology/RockArchBuilder.cs", "Geology/RockKitArchBuilder.cs" }),
            new("Escarpment", new[] { nameof(BasaltEscarpment), nameof(BasaltEscarpmentOpening) },
                new[]
                {
                    "Geology/BasaltEscarpment.cs", "Geology/BasaltEscarpmentOpening.cs",
                    "Geology/BasaltColumnLayoutGenerator.cs", "Geology/BasaltColumnMeshFactory.cs"
                }),
            new("Cave", new[] { nameof(LoogaCaveSystem), nameof(LoogaCaveEntrance) },
                new[]
                {
                    "Geology/CaveLight.cs", "Geology/LoogaCaveChamber.cs", "Geology/LoogaCaveMouth.cs",
                    "Geology/LoogaCavePassage.cs", "Geology/LoogaCaveShaft.cs"
                }),
            new("CaveLining", new[] { nameof(LoogaCaveRockLining) },
                new[] { "Geology/LoogaCaveRockLining.cs", "Geology/CaveRockLiningBuilder.cs" }),
            new("CliffWall", new[] { nameof(LoogaCliffWall) }, new[] { "Geology/CliffWallBuilder.cs" }),
            new("Formation", new[] { nameof(LoogaRockFormation) },
                new[] { "Geology/RockKitFormationBuilder.cs", "Geology/RockMesaBuilder.cs" }),
            new("KitFace", new[] { nameof(LoogaRockKitFace) }, new[] { "Geology/LoogaRockKitFace.cs" }),
            new("Slate", new[] { nameof(LoogaSlateRock) },
                new[]
                {
                    "Geology/LoogaSlateRock.cs", "Geology/SlateRockLayout.cs", "Geology/SlateRockMasks.cs",
                    "Geology/SlateSurfaceBaker.cs", "Geology/Resources/LoogaSlateField.compute",
                    "Geology/Resources/LoogaSlateSurface.compute"
                }),
            new("Vines", new[] { nameof(LoogaVines) }, new[] { "Geology/LoogaVines.cs" }),
            // The water assembly references the geology code, but the geology code cannot reference the water code.
            new("Water", new[] { "LoogaWaterBody", "LoogaWaterNetwork" }, new[] { "Water/" })
        };

        private static readonly Dictionary<string, bool> CanAdoptGroups = new();
        private static Dictionary<string, string> _groupVersions;
        private static bool? _sameStampCode;
        private static string _stampCodeVersion;

        /// <summary>
        /// True while the editor unloads the scripts for a reload. The generated objects must stay then.
        /// </summary>
        public static bool Unloading { get; private set; }

        /// <summary>
        /// True after a script reload when no generator code changed, so all generated objects of the last domain are
        /// valid. False in play mode builds and at an editor start. A generator uses <see cref="CanAdoptFor"/>.
        /// </summary>
        public static bool CanAdopt => CanAdoptGroup(AllGroup);

        /// <summary>
        /// True after a script reload when the code of this generator did not change, so its generated objects of the last
        /// domain are valid.
        /// </summary>
        public static bool CanAdoptFor(Component owner)
        {
            return CanAdoptGroup(GroupOf(owner.GetType().Name));
        }

        /// <summary>
        /// True after a script reload when the code of none of these generator types changed. A consumer of generated
        /// objects, for example the ground rise on kit rock, uses it.
        /// </summary>
        public static bool CanAdoptForTypes(params string[] ownerTypes)
        {
            foreach (string type in ownerTypes)
            {
                if (!CanAdoptGroup(GroupOf(type))) return false;
            }
            return true;
        }

        private static bool CanAdoptGroup(string group)
        {
#if UNITY_EDITOR
            if (!CanAdoptGroups.TryGetValue(group, out bool value))
            {
                value = UnityEditor.SessionState.GetString(VersionKey + "." + group, string.Empty) == VersionOfGroup(group);
                CanAdoptGroups.Add(group, value);
            }
            return value;
#else
            return false;
#endif
        }

        /// <summary>
        /// True after a script reload when the stamp evaluation code is the code of the last domain. Results of the stamp
        /// evaluation that the last domain kept are valid then.
        /// </summary>
        public static bool SameStampCode
        {
            get
            {
#if UNITY_EDITOR
                _sameStampCode ??= UnityEditor.SessionState.GetString(StampVersionKey, string.Empty) == StampCodeVersion;
                return _sameStampCode.Value;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// True from a script domain load until the first editor update. Unity calls OnValidate on the loaded
        /// components then, also when their settings did not change.
        /// </summary>
        public static bool LoadingScripts
        {
            get
            {
#if UNITY_EDITOR
                return !_scriptsLoaded;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// True while the scripts load after a reload that keeps the generated objects. OnValidate of a generator then
        /// queues no build: OnEnable takes the objects back, or builds them.
        /// </summary>
        public static bool KeepsOutputOnLoadFor(Component owner)
        {
            return LoadingScripts && CanAdoptFor(owner);
        }

        private static bool _scriptsLoaded;

        /// <summary>
        /// The version of all generator code: a hash of the code files and compute shaders in the generator folders of the
        /// package. Render shaders are not in it, because they do not change the generated objects. A change of other
        /// package code, for example the grass, keeps the version. Without the package folder, the assembly version.
        /// </summary>
        /// <remarks>
        /// The domain reads the files when it loads. A file that changes after the compile and before the domain load
        /// is in the version but not in the code. The editor then compiles again, and the next domain can take objects
        /// that the code without the change made. LoogaSoft/Terrain/Clear Generated Mesh Cache and a change of the
        /// generator input build them again.
        /// </remarks>
        public static string CodeVersion => VersionOfGroup(AllGroup);

        /// <summary>
        /// The version of the code that makes the objects of this generator: the shared generator code and the files of
        /// the group of the generator type. A type without a group has <see cref="CodeVersion"/>.
        /// </summary>
        public static string CodeVersionOf(Component owner)
        {
            return VersionOfGroup(GroupOf(owner.GetType().Name));
        }

        // A short search without a cache, so a call from a worker thread is safe.
        private static string GroupOf(string type)
        {
            foreach (GeneratorGroup group in Groups)
            {
                if (Array.IndexOf(group.Owners, type) >= 0) return group.Name;
            }
            return AllGroup;
        }

        private static string VersionOfGroup(string group)
        {
            _groupVersions ??= ReadGroupVersions();
            return _groupVersions.TryGetValue(group, out string version) ? version : _groupVersions[AllGroup];
        }

        /// <summary>
        /// The version of the stamp evaluation code, like <see cref="CodeVersion"/> for the files in Runtime/Stamps.
        /// Results of the stamp evaluation that a stamp world keeps over a reload are valid only with the same version.
        /// </summary>
        public static string StampCodeVersion => _stampCodeVersion ??= ReadVersion(StampFolders);

        private static string AssemblyVersion =>
            typeof(GeneratedReloadHandover).Assembly.ManifestModule.ModuleVersionId.ToString();

        // The versions of all groups and of all generator code. Each file of the generator folders is in the shared hash or
        // in the hash of its group. Render shaders are left out, except an include file of a compute shader.
        private static Dictionary<string, string> ReadGroupVersions()
        {
            var versions = new Dictionary<string, string>();
#if UNITY_EDITOR
            string runtime = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(SourcePath()));
            var shared = new Hash128();
            var all = new Hash128();
            var groupHashes = new Dictionary<string, Hash128>();
            bool complete = !string.IsNullOrEmpty(runtime) && System.IO.Directory.Exists(runtime);
            var files = new List<string>();
            foreach (string folder in GeneratorFolders)
            {
                string path = complete ? System.IO.Path.Combine(runtime, folder) : null;
                if (path == null || !System.IO.Directory.Exists(path))
                {
                    complete = false;
                    break;
                }
                files.AddRange(System.IO.Directory.GetFiles(path, "*", System.IO.SearchOption.AllDirectories));
            }
            if (complete)
            {
                files.Sort(StringComparer.Ordinal);
                HashSet<string> computeIncludes = ComputeIncludes(files);
                foreach (string file in files)
                {
                    if (!IsGeneratorFile(file, computeIncludes)) continue;
                    string relative = file.Substring(runtime.Length + 1).Replace('\\', '/');
                    byte[] bytes = System.IO.File.ReadAllBytes(file);
                    all.Append(relative);
                    all.Append(bytes);
                    string group = FileGroup(relative);
                    if (group == null)
                    {
                        shared.Append(relative);
                        shared.Append(bytes);
                        continue;
                    }
                    groupHashes.TryGetValue(group, out Hash128 groupHash);
                    groupHash.Append(relative);
                    groupHash.Append(bytes);
                    groupHashes[group] = groupHash;
                }
                versions[AllGroup] = all.ToString();
                foreach (GeneratorGroup group in Groups)
                {
                    Hash128 version = shared;
                    version.Append(group.Name);
                    if (groupHashes.TryGetValue(group.Name, out Hash128 groupHash)) version.Append(groupHash.ToString());
                    versions[group.Name] = version.ToString();
                }
                return versions;
            }
#endif
            versions[AllGroup] = AssemblyVersion;
            return versions;
        }

        private static string FileGroup(string relative)
        {
            foreach (GeneratorGroup group in Groups)
            {
                foreach (string entry in group.Files)
                {
                    bool match = entry.EndsWith("/")
                        ? relative.StartsWith(entry, StringComparison.Ordinal)
                        : relative == entry;
                    if (match) return group.Name;
                }
            }
            return null;
        }

        // Code files and compute shaders make the generated objects. Render shaders and their include files only draw
        // them. An include file of a compute shader counts.
        private static bool IsGeneratorFile(string file, HashSet<string> computeIncludes)
        {
            if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return true;
            if (file.EndsWith(".compute", StringComparison.OrdinalIgnoreCase)) return true;
            return computeIncludes.Contains(System.IO.Path.GetFileName(file));
        }

        private static HashSet<string> ComputeIncludes(List<string> files)
        {
            var includes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                if (!file.EndsWith(".compute", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string line in System.IO.File.ReadAllLines(file))
                {
                    string trimmed = line.Trim();
                    if (!trimmed.StartsWith("#include", StringComparison.Ordinal)) continue;
                    int start = trimmed.IndexOf('"');
                    int end = trimmed.LastIndexOf('"');
                    if (end > start + 1) includes.Add(System.IO.Path.GetFileName(trimmed.Substring(start + 1, end - start - 1)));
                }
            }
            return includes;
        }

        private static string ReadVersion(string[] folders)
        {
#if UNITY_EDITOR
            // This file is in Runtime/Geology. The compiler gives its path.
            string runtime = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(SourcePath()));
            if (string.IsNullOrEmpty(runtime) || !System.IO.Directory.Exists(runtime)) return AssemblyVersion;

            var hash = new Hash128();
            foreach (string folder in folders)
            {
                string path = System.IO.Path.Combine(runtime, folder);
                if (!System.IO.Directory.Exists(path)) return AssemblyVersion;

                string[] files = System.IO.Directory.GetFiles(path, "*", System.IO.SearchOption.AllDirectories);
                Array.Sort(files, StringComparer.Ordinal);
                foreach (string file in files)
                {
                    if (file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                    hash.Append(file.Substring(runtime.Length).Replace('\\', '/'));
                    hash.Append(System.IO.File.ReadAllBytes(file));
                }
            }
            return hash.ToString();
#else
            return AssemblyVersion;
#endif
        }

        private static string SourcePath([CallerFilePath] string path = "")
        {
            return path;
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void WatchScriptReload()
        {
            // The versions are read when the domain loads, so they describe the code of this domain at the next reload.
            _groupVersions ??= ReadGroupVersions();
            _stampCodeVersion ??= ReadVersion(StampFolders);
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            UnityEditor.EditorApplication.delayCall += () => _scriptsLoaded = true;
        }

        private static void OnBeforeAssemblyReload()
        {
            Unloading = true;
            foreach (KeyValuePair<string, string> version in _groupVersions ??= ReadGroupVersions())
            {
                UnityEditor.SessionState.SetString(VersionKey + "." + version.Key, version.Value);
            }
            UnityEditor.SessionState.SetString(StampVersionKey, StampCodeVersion);
        }

        [Serializable]
        private sealed class CheckedGround
        {
            public string Hash;
        }

        /// <summary>
        /// Stores the hash of the ground that an output stands on, when the last domain checked it and no check waits. The
        /// ground does not change during a reload, and each later change reports its area.
        /// </summary>
        public static void StoreCheckedGround(string key, Hash128 ground)
        {
            Store(key + ".Ground", new CheckedGround { Hash = ground.ToString() });
        }

        /// <summary>True when the last domain checked this ground with the same code.</summary>
        public static bool TakeCheckedGround(Component owner, string key, Hash128 ground)
        {
            return TryTake(key + ".Ground", out CheckedGround kept) && CanAdoptFor(owner) && SameStampCode &&
                kept.Hash == ground.ToString();
        }

        /// <summary>
        /// Stores a value for the next domain. The key must identify the owner, for example its instance ID.
        /// </summary>
        public static void Store<T>(string key, T value)
        {
            UnityEditor.SessionState.SetString(key, JsonUtility.ToJson(value));
        }

        /// <summary>Takes a value that the last domain stored. Returns false when there is none.</summary>
        public static bool TryTake<T>(string key, out T value)
        {
            string json = UnityEditor.SessionState.GetString(key, string.Empty);
            UnityEditor.SessionState.EraseString(key);
            value = default;
            if (json.Length == 0) return false;
            try
            {
                value = JsonUtility.FromJson<T>(json);
                return value != null;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>The object of an entity ID value (see <see cref="Id"/>), or null.</summary>
        public static T Find<T>(ulong id) where T : UnityEngine.Object
        {
            return id == 0 ? null : UnityEditor.EditorUtility.EntityIdToObject(LoogaSoft.Instancing.EntityIdValues.FromValue(id)) as T;
        }
#else
        // A player has no script reload, so there is nothing to hand over. These keep the callers the same in the
        // editor and in a player build.
        public static void Store<T>(string key, T value)
        {
        }

        public static bool TryTake<T>(string key, out T value)
        {
            value = default;
            return false;
        }

        public static T Find<T>(ulong id) where T : UnityEngine.Object
        {
            return null;
        }
#endif

        /// <summary>
        /// The entity ID value of an object that a reload state keeps, or 0 for no object. <see cref="Find{T}"/> gives
        /// the object back in the next domain.
        /// </summary>
        public static ulong Id(UnityEngine.Object target)
        {
            return LoogaSoft.Instancing.EntityIdValues.ToValue(target);
        }
    }
}
