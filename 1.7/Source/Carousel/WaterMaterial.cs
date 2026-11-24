using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Waylith.Rendering;

namespace Carousel;

[HarmonyPatch(typeof(TerrainGrid), nameof(TerrainGrid.GetMaterial), typeof(TerrainDef), typeof(bool), typeof(ColorDef))]
internal static class WaterMaterialPatch
{
    private static readonly ConditionalWeakTable<TerrainGrid, Dictionary<UnityEngine.Material, UnityEngine.Material>> Variants = new();

    private static void Postfix(TerrainGrid __instance, TerrainDef def, ref UnityEngine.Material __result)
    {
        if (__result == null || !def.IsWater)
        {
            return;
        }

        var materials = Variants.GetOrCreateValue(__instance);
        if (!materials.TryGetValue(__result, out var variant))
        {
            variant = VariantFor(__result);
            materials.Add(__result, variant);
        }

        __result = variant;
    }

    private static UnityEngine.Material VariantFor(UnityEngine.Material source)
    {
        var shaderName = source.shader?.name switch
        {
            "TerrainWater" => "Carousel_TerrainWater",
            "TerrainWaterPolluted" => "Carousel_TerrainWaterPolluted",
            _ => null
        };
        if (shaderName == null || !ShaderRegistry.TryResolve(shaderName, out var engineShader) ||
            engineShader.Key != shaderName)
        {
            return source;
        }

        var variant = new UnityEngine.Material(source);
        variant.shader = UnityEngine.Shader.ForDef(shaderName, engineShader);
        return variant;
    }

    internal static void Release(TerrainGrid grid)
    {
        if (grid == null || !Variants.TryGetValue(grid, out var materials))
        {
            return;
        }

        foreach (var pair in materials)
        {
            if (pair.Key != pair.Value)
            {
                UnityEngine.Object.Destroy(pair.Value);
            }
        }

        Variants.Remove(grid);
    }
}

[HarmonyPatch(typeof(Map), nameof(Map.Dispose))]
internal static class WaterMaterialDisposePatch
{
    private static void Postfix(Map __instance) => WaterMaterialPatch.Release(__instance.terrainGrid);
}


