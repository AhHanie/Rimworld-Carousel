using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Carousel;

[HarmonyPatch(typeof(MapDrawLayer), nameof(MapDrawLayer.DrawLayer))]
internal static class StaticDrawPatch
{
    [HarmonyInfix(typeof(Graphics), nameof(Graphics.DrawMesh), typeof(Mesh), typeof(Matrix4x4), typeof(Material), typeof(int))]
    private static void Prefix(Mesh mesh, ref Matrix4x4 matrix, ref Material material, [HarmonyOuter] MapDrawLayer __instance) =>
        StaticScene.Draw(__instance, mesh, ref matrix, ref material);
}

[HarmonyPatch(typeof(MapDrawLayer), "FinalizeMesh", typeof(MeshParts))]
internal static class PruneSplitBatchesPatch
{
    private static void Postfix(MapDrawLayer __instance, MeshParts tags) => StaticScene.PruneSplitBatches(__instance, tags);
}

[HarmonyPatch(typeof(LayerSubMesh), nameof(LayerSubMesh.Clear))]
internal static class ClearPrintDataPatch
{
    private static void Prefix(LayerSubMesh __instance, MeshParts parts) => StaticScene.Clear(__instance, parts);
}

[HarmonyPatch(typeof(LayerSubMesh), nameof(LayerSubMesh.FinalizeMesh))]
internal static class FinalizePrintDataPatch
{
    private static void Postfix(LayerSubMesh __instance, MeshParts parts) => StaticScene.Finalized(__instance, parts);
}

[HarmonyPatch(typeof(GlobalTextureAtlasManager), nameof(GlobalTextureAtlasManager.BakeStaticAtlases))]
internal static class BakeAtlasPatch
{
    private static void Postfix() => StaticScene.AtlasBaked();
}

[HarmonyPatch]
internal static class PrintDestinationPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.DeclaredMethod(typeof(Printer_Plane), nameof(Printer_Plane.PrintPlane));
        yield return AccessTools.DeclaredMethod(typeof(Printer_Shadow), nameof(Printer_Shadow.PrintShadow),
            [typeof(SectionLayer), typeof(Vector3), typeof(Vector3), typeof(Rot4)]);
    }

    [HarmonyInfix(typeof(MapDrawLayer), nameof(MapDrawLayer.GetSubMesh), typeof(Material))]
    private static LayerSubMesh Postfix(LayerSubMesh __result, MapDrawLayer __instance)
    {
        StaticScene.Bind(__instance, ref __result);
        return __result;
    }
}

[HarmonyPatch(typeof(Graphic), nameof(Graphic.Print), typeof(SectionLayer), typeof(Thing), typeof(float))]
internal static class GraphicPrintPatch
{
    [HarmonyInfix(typeof(Printer_Plane), nameof(Printer_Plane.PrintPlane))]
    private static bool Prefix(MapDrawLayer layer, Vector3 center, Vector2 size, Material mat, float rot, bool flipUv,
        Vector2[] uvs, Color32[] colors, float topVerticesAltitudeBias, float uvzPayload,
        [HarmonyOuter] Graphic __instance, [HarmonyOuter] Thing thing)
    {
        StaticScene.PrintGraphic(__instance, thing, layer, center, size, mat, rot, flipUv, uvs, colors,
            topVerticesAltitudeBias, uvzPayload);
        return false;
    }
}

[HarmonyPatch(typeof(Graphic_Linked), nameof(Graphic_Linked.Print), typeof(SectionLayer), typeof(Thing), typeof(float))]
internal static class LinkedGraphicPrintPatch
{
    [HarmonyInfix(typeof(Printer_Plane), nameof(Printer_Plane.PrintPlane))]
    private static bool Prefix(MapDrawLayer layer, Vector3 center, Vector2 size, Material mat, float rot, bool flipUv,
        Vector2[] uvs, Color32[] colors, float topVerticesAltitudeBias, float uvzPayload,
        [HarmonyOuter] Graphic_Linked __instance, [HarmonyOuter] Thing thing)
    {
        StaticScene.PrintLinked(__instance, thing, layer, center, size, mat, rot, flipUv, uvs, colors,
            topVerticesAltitudeBias, uvzPayload);
        return false;
    }
}

[HarmonyPatch(typeof(Graphic_LinkedCornerFiller), nameof(Graphic_LinkedCornerFiller.Print))]
internal static class LinkedCornerPrintPatch
{
    [HarmonyInfix(typeof(Printer_Plane), nameof(Printer_Plane.PrintPlane))]
    private static bool Prefix(MapDrawLayer layer, Vector3 center, Vector2 size, Material mat, float rot, bool flipUv,
        Vector2[] uvs, Color32[] colors, float topVerticesAltitudeBias, float uvzPayload)
    {
        StaticScene.PrintCorner(layer, center, size, mat, rot, flipUv, uvs, colors, topVerticesAltitudeBias, uvzPayload);
        return false;
    }
}

[HarmonyPatch(typeof(Graphic_LinkedCornerOverlay), nameof(Graphic_LinkedCornerOverlay.Print))]
internal static class LinkedCornerOverlayPrintPatch
{
    [HarmonyInfix(typeof(Printer_Plane), nameof(Printer_Plane.PrintPlane))]
    private static bool Prefix(MapDrawLayer layer, Vector3 center, Vector2 size, Material mat, float rot, bool flipUv,
        Vector2[] uvs, Color32[] colors, float topVerticesAltitudeBias, float uvzPayload)
    {
        StaticScene.PrintBillboard(layer, center, size, mat, rot, flipUv, uvs, colors, topVerticesAltitudeBias, uvzPayload, center);
        return false;
    }
}

[HarmonyPatch(typeof(MinifiedThing), nameof(MinifiedThing.Print), typeof(SectionLayer))]
internal static class MinifiedThingPrintPatch
{
    [HarmonyInfix(typeof(Printer_Plane), nameof(Printer_Plane.PrintPlane))]
    private static bool Prefix(MapDrawLayer layer, Vector3 center, Vector2 size, Material mat, float rot, bool flipUv,
        Vector2[] uvs, Color32[] colors, float topVerticesAltitudeBias, float uvzPayload, [HarmonyOuter] MinifiedThing __instance)
    {
        StaticScene.PrintBillboard(layer, center, size, mat, rot, flipUv, uvs, colors, topVerticesAltitudeBias,
            uvzPayload, __instance.DrawPos);
        return false;
    }
}

[HarmonyPatch(typeof(Plant), nameof(Plant.Print), typeof(SectionLayer))]
internal static class PlantPrintPatch
{
    [HarmonyPrefix]
    [HarmonyInfix(typeof(Printer_Plane), nameof(Printer_Plane.PrintPlane))]
    private static bool Plane(MapDrawLayer layer, Vector3 center, Vector2 size, Material mat, float rot, bool flipUv,
        Vector2[] uvs, Color32[] colors, float topVerticesAltitudeBias, float uvzPayload, [HarmonyOuter] Plant __instance)
    {
        StaticScene.PrintBillboard(layer, center, size, mat, rot, flipUv, uvs, colors, topVerticesAltitudeBias, uvzPayload,
            __instance.TrueCenter());
        return false;
    }

    [HarmonyPrefix]
    [HarmonyInfix(typeof(Printer_Shadow), nameof(Printer_Shadow.PrintShadow), typeof(SectionLayer), typeof(Vector3), typeof(Vector3), typeof(Rot4))]
    private static bool Shadow(SectionLayer layer, Vector3 center, Vector3 volume, Rot4 rotation, [HarmonyOuter] Plant __instance)
    {
        StaticScene.PrintShadow(layer, center, volume, rotation, __instance.TrueCenter());
        return false;
    }
}

[HarmonyPatch(typeof(Graphic_Shadow), nameof(Graphic_Shadow.Print))]
internal static class GraphicShadowPrintPatch
{
    [HarmonyInfix(typeof(Printer_Shadow), nameof(Printer_Shadow.PrintShadow), typeof(SectionLayer), typeof(Vector3), typeof(ShadowData), typeof(Rot4))]
    private static bool Prefix(SectionLayer layer, Vector3 center, ShadowData shadow, Rot4 rotation, [HarmonyOuter] Thing thing)
    {
        if (!StaticScene.IsBillboard(thing.Graphic, thing))
        {
            return true;
        }

        StaticScene.PrintShadow(layer, center, shadow.volume, rotation, thing.TrueCenter());
        return false;
    }
}
