using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>Lets an optional package supply the surface of terrains during the setup.</summary>
    public abstract class LoogaTerrainSetupExtension
    {
        public virtual int Order => 0;

        /// <summary>True when this package owns the surface of the terrain.</summary>
        public abstract bool HandlesSurface(UnityEngine.Terrain terrain);

        /// <summary>
        /// Makes the surface material and the material of its stored ground pages. Without a surface, Unity draws the
        /// terrain.
        /// </summary>
        public abstract bool TryCreateSurface(UnityEngine.Terrain terrain, LoogaTerrainSetupContext context,
            out Material surface, out Material pageProducer, out string diagnostic);

        /// <summary>Runs after the tile has its surface material.</summary>
        public virtual void ConfigureTerrain(LoogaTerrainTile tile, LoogaTerrainSetupContext context)
        {
        }
    }

    /// <summary>Collects the messages of one setup.</summary>
    /// <remarks>
    /// The report shows each message once. Messages with the same severity and text for several subjects, such as
    /// terrain tiles, become one line with the subject count and the first subject names.
    /// </remarks>
    public sealed class LoogaTerrainSetupContext
    {
        private sealed class Message
        {
            public string Severity;
            public string Text;
            public readonly List<string> Subjects = new();
            public bool AllTerrains = true;
        }

        private const int ListedSubjects = 3;
        private readonly List<Message> _messages = new();

        public LoogaTerrain World { get; }
        public string OutputFolder => World.GeneratedAssetFolder;
        /// <summary>Report lines with grouped subjects, in the order of their first message.</summary>
        public IReadOnlyList<string> Messages => _messages.Select(Format).ToList();

        internal LoogaTerrainSetupContext(LoogaTerrain world)
        {
            World = world;
        }

        /// <summary>Gets a component, or adds it with undo.</summary>
        public static T GetOrAdd<T>(GameObject owner) where T : Component
        {
            return owner.TryGetComponent(out T component) ? component : Undo.AddComponent<T>(owner);
        }

        public void AddInfo(string message)
        {
            Add("INFO", null, message);
        }

        /// <summary>Adds information about one object. Equal messages of several objects share one report line.</summary>
        public void AddInfo(UnityEngine.Object subject, string message)
        {
            Add("INFO", subject, message);
        }

        public void AddWarning(string message)
        {
            Add("WARNING", null, message);
        }

        /// <summary>Adds a warning about one object. Equal warnings of several objects share one report line.</summary>
        public void AddWarning(UnityEngine.Object subject, string message)
        {
            Add("WARNING", subject, message);
        }

        public void AddError(string message)
        {
            Add("ERROR", null, message);
        }

        private void Add(string severity, UnityEngine.Object subject, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Message message = _messages.Find(item => item.Severity == severity && item.Text == text);
            if (message == null)
            {
                message = new Message { Severity = severity, Text = text };
                _messages.Add(message);
            }
            if (!subject || message.Subjects.Contains(subject.name)) return;
            message.Subjects.Add(subject.name);
            message.AllTerrains &= subject is UnityEngine.Terrain;
        }

        private static string Format(Message message)
        {
            int count = message.Subjects.Count;
            if (count == 0) return message.Severity + ": " + message.Text;
            if (count == 1) return message.Severity + ": " + message.Subjects[0] + ": " + message.Text;
            string names = string.Join(", ", message.Subjects.Take(ListedSubjects));
            if (count > ListedSubjects)
            {
                names += " and " + (count - ListedSubjects) + " more";
            }
            return message.Severity + ": " + count + (message.AllTerrains ? " terrains: " : " objects: ") +
                message.Text + " (" + names + ")";
        }
    }
}
