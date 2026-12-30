using System.Linq;
using LoogaSoft.Setup.Editor;
using LoogaSoft.Terrain.Water;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>The items of Looga Terrain in the setup window (Window > LoogaSoft > Setup).</summary>
    internal sealed class TerrainSetup : LoogaSetupProvider
    {
        public override LoogaSetupItem[] CreateItems()
        {
            return new[]
            {
                LoogaSetupTarget.CreateFeatureItem(typeof(LoogaWaterReflectionFeature), 50, "Looga Water Reflections",
                    "Reflections of the scene in water."),
                new LoogaSetupItem(LoogaSetupSection.Scene, 70, "Terrain",
                    "Draw the terrains of the scene, their trees and their grass with Looga Terrain", CheckTerrain,
                    _ => LoogaWorldControllerEditor.CreateAndConfigure())
            };
        }

        private static LoogaSetupStatus CheckTerrain(LoogaSetupTarget target)
        {
            if (target.Find<LoogaWorldController>()) return LoogaSetupStatus.Done("The scene has a Looga world.");

            int count = target.FindAll<UnityEngine.Terrain>().Count();
            return count == 0
                ? LoogaSetupStatus.NotUsed("The scene has no terrain. Add one, then come back.")
                : LoogaSetupStatus.Missing($"Unity still draws the terrain ({count}).");
        }
    }
}
