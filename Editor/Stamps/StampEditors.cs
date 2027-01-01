using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>The inspector of all height stamps without an inspector of their own.</summary>
    [CustomEditor(typeof(LoogaHeightModifier), true)]
    [CanEditMultipleObjects]
    internal sealed class LoogaHeightModifierEditor : StampEditor
    {
    }

    /// <summary>The inspector of the texture stamps. It shows the texture that the stamp paints.</summary>
    [CustomEditor(typeof(LoogaTextureModifier), true)]
    [CanEditMultipleObjects]
    internal sealed class LoogaTextureModifierEditor : StampEditor
    {
        protected override void DrawSetting(string name)
        {
            base.DrawSetting(name);
            if (name == "_layer")
            {
                StampPreview.DrawLayer(serializedObject.FindProperty(name).objectReferenceValue as TerrainLayer);
            }
        }
    }

    /// <summary>The inspector of the detail and clear stamps.</summary>
    [CustomEditor(typeof(LoogaPlacementModifier), true)]
    [CanEditMultipleObjects]
    internal class LoogaPlacementModifierEditor : StampEditor
    {
        protected override void DrawBeforeProperties()
        {
            if (LoogaBiome.Of(Stamp) is not { } biome) return;
            EditorGUILayout.LabelField($"Under biome '{biome.name}': its area replaces the Falloff of this stamp, and its " +
                "ground layers limit the Ground Texture filter.", EditorStyles.wordWrappedMiniLabel);
        }

        protected override bool IsShown(string name)
        {
            return name switch
            {
                "_falloff" => !LoogaBiome.Of(Stamp),
                "_displacedLayers" => IsAboveZero("_displacement"),
                _ => true
            };
        }
    }

    [CustomEditor(typeof(LoogaBiome))]
    [CanEditMultipleObjects]
    internal sealed class LoogaBiomeEditor : StampEditor
    {
        protected override bool IsShown(string name)
        {
            return name is not ("_otherGroundWeight" or "_groundLayers") || IsOn("_groundFilterEnabled");
        }
    }

    [CustomEditor(typeof(LoogaSmoothStamp))]
    [CanEditMultipleObjects]
    internal sealed class LoogaSmoothStampEditor : StampEditor
    {
        protected override string HeadingAfterFilters => "Water Level";

        protected override bool IsShown(string name)
        {
            return name is not ("_rimWidth" or "_waterClearance") || IsOn("_keepAboveWater");
        }
    }

    [CustomEditor(typeof(LoogaWaterBed))]
    [CanEditMultipleObjects]
    internal sealed class LoogaWaterBedEditor : StampEditor
    {
        protected override bool IsShown(string name)
        {
            return name switch
            {
                "_dropStart" or "_dropWidth" or "_dropNoise" or "_dropArea" => IsAboveZero("_dropDepth"),
                "_dropAreaFade" => IsAboveZero("_dropDepth") && Has("_dropArea", area => area.objectReferenceValue),
                _ => true
            };
        }
    }

    [CustomEditor(typeof(LoogaTalusStamp))]
    [CanEditMultipleObjects]
    internal sealed class LoogaTalusStampEditor : StampEditor
    {
        protected override bool IsShown(string name)
        {
            return name != "_variationSize" || IsAboveZero("_heightVariation");
        }

        protected override void DrawSetting(string name)
        {
            base.DrawSetting(name);
            if (name == "_variationSize")
            {
                StampPreview.DrawVariation(Stamp, Value(name));
            }
        }
    }

    [CustomEditor(typeof(LoogaContactStamp))]
    [CanEditMultipleObjects]
    internal sealed class LoogaContactStampEditor : StampEditor
    {
        protected override bool IsShown(string name)
        {
            return name != "_variationSize" || IsAboveZero("_reachVariation");
        }

        protected override void DrawSetting(string name)
        {
            base.DrawSetting(name);
            if (name == "_variationSize")
            {
                StampPreview.DrawVariation(Stamp, Value(name));
            }
        }
    }

    [CustomEditor(typeof(LoogaErosionStamp))]
    [CanEditMultipleObjects]
    internal sealed class LoogaErosionStampEditor : StampEditor
    {
        protected override bool IsShown(string name)
        {
            return name is not ("_valleyTimeStep" or "_valleyPasses" or "_valleyErosion" or "_valleyCapacity" or
                "_valleyDeposit" or "_areaExponent" or "_flowSpread") || Has("_valleySteps", steps => steps.intValue > 0);
        }

        protected override void DrawSetting(string name)
        {
            base.DrawSetting(name);
            if (name == "_hardnessContrast")
            {
                StampPreview.DrawHardness(Stamp, Value("_hardnessScale"), Value(name),
                    serializedObject.FindProperty("_seed").intValue);
            }
        }
    }

    [CustomEditor(typeof(LoogaGroundRise))]
    [CanEditMultipleObjects]
    internal sealed class LoogaGroundRiseEditor : StampEditor
    {
        protected override bool IsShown(string name)
        {
            return name switch
            {
                "_variationSize" => IsOn("_rocks") && IsAboveZero("_variation"),
                "_excluded" or "_rockHeight" or "_rockWidth" or "_tallRock" or "_profile" or "_variation" => IsOn("_rocks"),
                _ => true
            };
        }

        protected override void DrawSetting(string name)
        {
            base.DrawSetting(name);
            if (name == "_variationSize")
            {
                StampPreview.DrawRockVariation(Stamp, Value(name));
            }
        }
    }

    [CustomEditor(typeof(LoogaRockGround))]
    [CanEditMultipleObjects]
    internal sealed class LoogaRockGroundEditor : StampEditor
    {
        protected override bool IsShown(string name)
        {
            return name != "_variationSize" || IsAboveZero("_variation");
        }

        protected override void DrawSetting(string name)
        {
            base.DrawSetting(name);
            if (name == "_variationSize")
            {
                StampPreview.DrawRockVariation(Stamp, Value(name));
            }
        }
    }
}
