using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JBooth.MicroSplat;
using LoogaSoft.Terrain.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Integrations.Editor
{
    /// <summary>Exports and connects compatible MicroSplat terrain surfaces during world setup.</summary>
    internal sealed class MicroSplatWorldSetupExtension : LoogaTerrainSetupExtension
    {
        private readonly Dictionary<string, Material> _surfaces = new(StringComparer.Ordinal);

        public override int Order => -100;

        public override bool HandlesSurface(UnityEngine.Terrain terrain)
        {
            return terrain && terrain.GetComponent<MicroSplatTerrain>();
        }

        public override bool TryCreateSurface(UnityEngine.Terrain terrain, LoogaTerrainSetupContext context,
            out Material surface, out Material pageProducer, out string diagnostic)
        {
            surface = null;
            pageProducer = null;
            diagnostic = null;
            MicroSplatTerrain source = terrain.GetComponent<MicroSplatTerrain>();
            if (!source || !source.matInstance || !source.keywordSO)
            {
                diagnostic = "MicroSplat must synchronize its material before Looga setup.";
                return false;
            }
            try
            {
                string shaderPath = AssetDatabase.GetAssetPath(source.matInstance.shader);
                string shaderGuid = AssetDatabase.AssetPathToGUID(shaderPath);
                string features = string.Join("|", source.keywordSO.keywords.OrderBy(feature => feature, StringComparer.Ordinal));
                string signature = Hash128.Compute(source.matInstance.shader.name + "|" + features).ToString().Substring(0, 8);
                string stem = context.OutputFolder + "/Looga MicroSplat " +
                    (string.IsNullOrEmpty(shaderGuid) ? signature : shaderGuid.Substring(0, 8) + " " + signature);
                if (context.World.UseVirtualTexture)
                {
                    stem += " Virtual";
                }
                if (_surfaces.TryGetValue(stem, out surface) && surface)
                {
                    if (context.World.UseVirtualTexture)
                    {
                        pageProducer = AssetDatabase.LoadAssetAtPath<Material>(stem + "PageProducer.mat");
                    }
                    return true;
                }
                bool materialExists = File.Exists(stem + ".mat");
                bool shaderExists = File.Exists(stem + ".shader");
                bool producerMaterialExists = File.Exists(stem + "PageProducer.mat");
                bool producerShaderExists = File.Exists(stem + "PageProducer.shader");
                bool virtualOutputComplete = materialExists && shaderExists && producerMaterialExists && producerShaderExists;
                bool partialVirtualOutput = materialExists || shaderExists || producerMaterialExists || producerShaderExists;
                if ((!context.World.UseVirtualTexture && materialExists != shaderExists) ||
                    (context.World.UseVirtualTexture && partialVirtualOutput && !virtualOutputComplete))
                {
                    diagnostic = "A partial generated MicroSplat surface exists at " + stem + ". Remove or repair that pair.";
                    return false;
                }
                surface = context.World.UseVirtualTexture
                    ? MicroSplatVirtualTextureAdapter.Export(source, stem, virtualOutputComplete)
                    : MicroSplatShaderAdapter.Export(source, stem, materialExists && shaderExists);
                _surfaces[stem] = surface;
                if (context.World.UseVirtualTexture)
                {
                    pageProducer = AssetDatabase.LoadAssetAtPath<Material>(stem + "PageProducer.mat");
                }
                return surface;
            }
            catch (Exception exception)
            {
                diagnostic = exception.Message;
                return false;
            }
        }

        public override void ConfigureTerrain(LoogaTerrainTile tile, LoogaTerrainSetupContext context)
        {
            MicroSplatTerrainBridge bridge = LoogaTerrainSetupContext.GetOrAdd<MicroSplatTerrainBridge>(tile.gameObject);
            bridge.SynchronizeMaterial();
            ReportBridge(tile, bridge, context);
        }

        // Native rendering for unverified features is the intended fallback, so it is information, not a warning.
        private static void ReportBridge(LoogaTerrainTile tile, MicroSplatTerrainBridge bridge,
            LoogaTerrainSetupContext context)
        {
            if (!string.IsNullOrEmpty(bridge.UnverifiedFeatures))
            {
                context.AddInfo(tile, "Uses native rendering. Unverified MicroSplat features: " +
                    bridge.UnverifiedFeatures + ".");
            }
            else if (!string.IsNullOrEmpty(bridge.Diagnostic))
            {
                context.AddWarning(tile, bridge.Diagnostic);
            }
        }
    }
}
