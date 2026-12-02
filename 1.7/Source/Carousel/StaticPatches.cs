using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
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

[HarmonyPatch]
[HarmonyAfter("Helixien.ReGrowthCore")]
internal static class LinkedGraphicPrintPatch
{
    private static readonly Type[] PlaneParameters =
    [
        typeof(MapDrawLayer), typeof(Vector3), typeof(Vector2), typeof(Material), typeof(float), typeof(bool),
        typeof(Vector2[]), typeof(Color32[]), typeof(float), typeof(float)
    ];
    private static readonly MethodInfo VanillaPlane =
        AccessTools.DeclaredMethod(typeof(Printer_Plane), nameof(Printer_Plane.PrintPlane), PlaneParameters);
    private static readonly FieldInfo ReGrowthPrinterField =
        AccessTools.DeclaredField(typeof(LinkedGraphicPrintPatch), nameof(reGrowthPrinter));
    private static PlanePrinter reGrowthPrinter;

    private static IEnumerable<MethodBase> TargetMethods()
    {
        Type[] parameters = [typeof(SectionLayer), typeof(Thing), typeof(float)];
        yield return AccessTools.DeclaredMethod(typeof(Graphic_Linked), nameof(Graphic_Linked.Print), parameters);
        yield return AccessTools.DeclaredMethod(typeof(Graphic_LinkedCornerFiller), nameof(Graphic_Linked.Print), parameters);
        yield return AccessTools.DeclaredMethod(typeof(Graphic_LinkedCornerOverlay), nameof(Graphic_Linked.Print), parameters);
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var linked = original.DeclaringType == typeof(Graphic_Linked);
        var helperName = linked ? nameof(PrintLinked) :
            original.DeclaringType == typeof(Graphic_LinkedCornerFiller) ? nameof(PrintCorner) : nameof(PrintOverlay);
        var helper = AccessTools.DeclaredMethod(typeof(LinkedGraphicPrintPatch), helperName);
        var prefixed = false;
        foreach (var instruction in instructions)
        {
            if (!prefixed && instruction.opcode == OpCodes.Call && instruction.operand is MethodInfo method &&
                TryLoadPrinter(method, out var loadPrinter))
            {
                var replacement = new CodeInstruction(OpCodes.Call, helper);
                var first = linked ? new CodeInstruction(OpCodes.Ldarg_0) : loadPrinter;
                first.labels.AddRange(instruction.labels);
                foreach (var block in instruction.blocks)
                {
                    var boundary = block.blockType == ExceptionBlockType.EndExceptionBlock ? replacement : first;
                    boundary.blocks.Add(block);
                }

                if (linked)
                {
                    yield return first;
                    yield return new CodeInstruction(OpCodes.Ldarg_2);
                }

                yield return loadPrinter;
                yield return replacement;
            }
            else
            {
                yield return instruction;
            }

            prefixed = instruction.opcode.OpCodeType == OpCodeType.Prefix;
        }
    }

    private static bool TryLoadPrinter(MethodInfo method, out CodeInstruction loadPrinter)
    {
        if (method == VanillaPlane)
        {
            loadPrinter = new CodeInstruction(OpCodes.Ldnull);
            return true;
        }

        loadPrinter = null;
        if (method.Name != "PrintPlaneInterceptor" || !method.IsStatic || method.IsGenericMethod ||
            (method.CallingConvention & CallingConventions.VarArgs) != 0 ||
            method.DeclaringType?.FullName != "ReGrowthCore.Printer_Plane_PrintPlane_Patch" ||
            method.DeclaringType.Assembly.GetName().Name != "ReGrowthCore")
        {
            return false;
        }

        var printer = Volatile.Read(ref reGrowthPrinter);
        if (printer == null)
        {
            try
            {
                var parameters = method.GetParameters();
                if (method.ReturnType != typeof(void) || parameters.Length != PlaneParameters.Length)
                {
                    return false;
                }

                for (var i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].ParameterType != PlaneParameters[i])
                    {
                        return false;
                    }
                }

                var candidate = method.CreateDelegate<PlanePrinter>();
                printer = Interlocked.CompareExchange(ref reGrowthPrinter, candidate, null) ?? candidate;
            }
            catch (Exception error) when (error is ArgumentException or MemberAccessException or NotSupportedException
                or TypeLoadException or FileNotFoundException or FileLoadException or BadImageFormatException)
            {
                return false;
            }
        }

        // Existing patched methods may still read this field after a Harmony rebuild.
        if (printer.Method != method)
        {
            return false;
        }

        loadPrinter = new CodeInstruction(OpCodes.Ldsfld, ReGrowthPrinterField);
        return true;
    }

    private static void PrintLinked(MapDrawLayer layer, Vector3 center, Vector2 size, Material mat, float rot, bool flipUv,
        Vector2[] uvs, Color32[] colors, float topVerticesAltitudeBias, float uvzPayload,
        Graphic_Linked graphic, Thing thing, PlanePrinter printer) =>
        StaticScene.PrintLinked(graphic, thing, layer, center, size, mat, rot, flipUv, uvs, colors,
            topVerticesAltitudeBias, uvzPayload, printer);

    private static void PrintCorner(MapDrawLayer layer, Vector3 center, Vector2 size, Material mat, float rot, bool flipUv,
        Vector2[] uvs, Color32[] colors, float topVerticesAltitudeBias, float uvzPayload, PlanePrinter printer) =>
        StaticScene.PrintCorner(layer, center, size, mat, rot, flipUv, uvs, colors, topVerticesAltitudeBias, uvzPayload, printer);

    private static void PrintOverlay(MapDrawLayer layer, Vector3 center, Vector2 size, Material mat, float rot, bool flipUv,
        Vector2[] uvs, Color32[] colors, float topVerticesAltitudeBias, float uvzPayload, PlanePrinter printer) =>
        StaticScene.PrintBillboard(layer, center, size, mat, rot, flipUv, uvs, colors, topVerticesAltitudeBias, uvzPayload,
            center, printer);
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
[HarmonyAfter("gravtide.mod")]
internal static class PlantPrintPatch
{
    private static readonly Type[] PlaneParameters =
    [
        typeof(MapDrawLayer), typeof(Vector3), typeof(Vector2), typeof(Material), typeof(float), typeof(bool),
        typeof(Vector2[]), typeof(Color32[]), typeof(float), typeof(float)
    ];
    private static readonly MethodInfo VanillaPlane =
        AccessTools.DeclaredMethod(typeof(Printer_Plane), nameof(Printer_Plane.PrintPlane), PlaneParameters);
    private static readonly MethodInfo VanillaShadow = AccessTools.DeclaredMethod(typeof(Printer_Shadow),
        nameof(Printer_Shadow.PrintShadow), [typeof(SectionLayer), typeof(Vector3), typeof(Vector3), typeof(Rot4)]);
    private static readonly MethodInfo PlaneWrapper = AccessTools.DeclaredMethod(typeof(PlantPrintPatch), nameof(PrintPlane));
    private static readonly MethodInfo ShadowWrapper = AccessTools.DeclaredMethod(typeof(PlantPrintPatch), nameof(PrintShadow));
    private static readonly MethodInfo GravTideWrapper =
        AccessTools.DeclaredMethod(typeof(PlantPrintPatch), nameof(PrintGravTidePlane));
    private static GravTideBinding gravTide;

    private sealed record GravTideBinding(PlantPlanePrinter Print, Func<Thing, bool> Tracks, Func<Def, bool> HasDrawing)
    {
        internal bool Manages(Plant plant) => Tracks(plant) || HasDrawing(plant.def);
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var prefixed = false;
        foreach (var instruction in instructions)
        {
            if (!prefixed && instruction.opcode == OpCodes.Call && instruction.operand is MethodInfo method &&
                instruction.blocks.TrueForAll(block => Enum.IsDefined(block.blockType)))
            {
                var wrapper = method == VanillaPlane ? PlaneWrapper : method == VanillaShadow ? ShadowWrapper : null;
                if (wrapper != null)
                {
                    var loadPlant = new CodeInstruction(OpCodes.Ldarg_0);
                    loadPlant.labels.AddRange(instruction.labels);
                    var replacement = new CodeInstruction(OpCodes.Call, wrapper);
                    foreach (var block in instruction.blocks)
                    {
                        var boundary = block.blockType == ExceptionBlockType.EndExceptionBlock ? replacement : loadPlant;
                        boundary.blocks.Add(block);
                    }

                    yield return loadPlant;
                    yield return replacement;
                    continue;
                }

                if (TryBindGravTide(method))
                {
                    yield return new CodeInstruction(instruction) { operand = GravTideWrapper };
                    continue;
                }
            }

            yield return instruction;
            prefixed = instruction.opcode.OpCodeType == OpCodeType.Prefix;
        }
    }

    private static bool TryBindGravTide(MethodInfo method)
    {
        if (method.Name != nameof(PrintPlane) || !method.IsStatic || method.IsGenericMethod ||
            (method.CallingConvention & CallingConventions.VarArgs) != 0 ||
            method.DeclaringType?.FullName != "GravTide.SeabedPlantDrawing" ||
            method.DeclaringType.Assembly.GetName().Name != "GravTide")
        {
            return false;
        }

        // Older wrappers can still call the published delegate during a Harmony rebuild.
        var binding = Volatile.Read(ref gravTide);
        if (binding != null)
        {
            return binding.Print.Method == method;
        }

        try
        {
            var parameters = method.GetParameters();
            if (method.ReturnType != typeof(void) || parameters.Length != PlaneParameters.Length + 1 ||
                parameters[^1].ParameterType != typeof(Plant))
            {
                return false;
            }

            for (var i = 0; i < PlaneParameters.Length; i++)
            {
                if (parameters[i].ParameterType != PlaneParameters[i])
                {
                    return false;
                }
            }

            var assembly = method.DeclaringType.Assembly;
            var selection = assembly.GetType("GravTide.MapComponent_PlantSelection", throwOnError: true);
            var extension = assembly.GetType("GravTide.SeabedPlantDrawingExtension", throwOnError: true);
            var tracks = selection.GetMethod("Tracks", 0, BindingFlags.Static | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly | BindingFlags.ExactBinding, null, [typeof(Thing)], null);
            if (tracks == null)
            {
                return false;
            }

            var hasDrawing = AccessTools.DeclaredMethod(typeof(Def), nameof(Def.HasModExtension))
                .MakeGenericMethod(extension).CreateDelegate<Func<Def, bool>>();
            var candidate = new GravTideBinding(method.CreateDelegate<PlantPlanePrinter>(),
                tracks.CreateDelegate<Func<Thing, bool>>(), hasDrawing);
            binding = Interlocked.CompareExchange(ref gravTide, candidate, null) ?? candidate;
            return binding.Print.Method == method;
        }
        catch (Exception error) when (error is ArgumentException or AmbiguousMatchException or MemberAccessException
            or NotSupportedException or TypeLoadException or FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return false;
        }
    }

    private static void PrintPlane(MapDrawLayer layer, Vector3 center, Vector2 size, Material mat, float rot, bool flipUv,
        Vector2[] uvs, Color32[] colors, float topVerticesAltitudeBias, float uvzPayload, Plant plant)
    {
        if (Volatile.Read(ref gravTide)?.Manages(plant) == true)
        {
            Printer_Plane.PrintPlane(layer, center, size, mat, rot, flipUv, uvs, colors, topVerticesAltitudeBias, uvzPayload);
            return;
        }

        StaticScene.PrintBillboard(layer, center, size, mat, rot, flipUv, uvs, colors, topVerticesAltitudeBias, uvzPayload,
            plant.TrueCenter());
    }

    private static void PrintGravTidePlane(MapDrawLayer layer, Vector3 center, Vector2 size, Material mat, float rot, bool flipUv,
        Vector2[] uvs, Color32[] colors, float topVerticesAltitudeBias, float uvzPayload, Plant plant)
    {
        var binding = Volatile.Read(ref gravTide);
        if (layer == null || binding.Manages(plant))
        {
            binding.Print(layer, center, size, mat, rot, flipUv, uvs, colors, topVerticesAltitudeBias, uvzPayload, plant);
            return;
        }

        StaticScene.PrintBillboard(layer, center, size, mat, rot, flipUv, uvs, colors, topVerticesAltitudeBias, uvzPayload,
            plant, binding.Print);
    }

    private static void PrintShadow(SectionLayer layer, Vector3 center, Vector3 volume, Rot4 rotation, Plant plant)
    {
        if (Volatile.Read(ref gravTide)?.Manages(plant) == true)
        {
            Printer_Shadow.PrintShadow(layer, center, volume, rotation);
            return;
        }

        StaticScene.PrintShadow(layer, center, volume, rotation, plant.TrueCenter());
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
