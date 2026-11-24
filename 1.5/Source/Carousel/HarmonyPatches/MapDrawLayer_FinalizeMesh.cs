using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace Carousel;

[HotSwappable]
[HarmonyPatch(typeof(MapDrawLayer), nameof(MapDrawLayer.FinalizeMesh))]
internal static class MapDrawLayer_FinalizeMesh
{
    public static readonly Dictionary<Material, List<Vector3>> dataBuffers = new();

    private static void Postfix(MapDrawLayer __instance)
    {
        if (!dataBuffers.Any(kv => kv.Value.Count > 0))
        {
            return;
        }

        foreach (var kv in dataBuffers)
        {
            var mesh = __instance.GetSubMesh(kv.Key);

            mesh.verts.InsertRange(mesh.verts.Count, kv.Value);
            Carousel.ResizeListMethod.Invoke(null, [kv.Value, 0]);
            //NoAllocHelpers.ResizeList(kv.Value, 0);
        }
    }
}