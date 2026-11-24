using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Carousel;

internal static class MapCamera
{
    private static Camera ownedCamera;
    private static Quaternion north;
    [ThreadStatic] internal static CarouselMapComp Drawing;

    internal static CarouselMapComp Sync(CameraDriver driver)
    {
        if (driver == null || driver != Find.CameraDriver)
        {
            return null;
        }

        var camera = driver.MyCamera;
        if (camera == null)
        {
            return null;
        }

        var comp = CarouselMapComp.ForVisibleMap();
        comp?.Advance();
        if (comp == null || comp.Pose.Yaw == 0f)
        {
            if (ownedCamera == camera)
            {
                camera.transform.rotation = north;
            }

            ownedCamera = null;
            return comp;
        }

        if (ownedCamera != camera)
        {
            ownedCamera = camera;
            north = camera.transform.rotation;
        }

        var rotation = comp.Pose.Rotation * north;
        if (!camera.transform.rotation.Equals(rotation))
        {
            camera.transform.rotation = rotation;
        }

        return comp;
    }
}

[HarmonyPatch(typeof(Map), nameof(Map.MapUpdate))]
internal static class MapUpdatePatch
{
    private static void Prefix(Map __instance, out CarouselMapComp __state)
    {
        __state = MapCamera.Drawing;
        var comp = CarouselMapComp.ForVisibleMap(__instance);
        MapCamera.Drawing = comp;
        if (comp != null)
        {
            MapCamera.Sync(Find.CameraDriver);
            comp.StaticPreparation.StartFrame(comp.Pose.Heading, comp.RequestedHeading);
        }
    }

    private static void Finalizer(CarouselMapComp __state) => MapCamera.Drawing = __state;
}

[HarmonyPatch(typeof(CameraDriver), nameof(CameraDriver.Update))]
internal static class CameraUpdatePatch
{
    private static void Prefix(CameraDriver __instance) => MapCamera.Sync(__instance);
}

[HarmonyPatch(typeof(CameraDriver), nameof(CameraDriver.OnPreCull))]
internal static class CameraCullPatch
{
    private static void Prefix(CameraDriver __instance) => MapCamera.Sync(__instance);
}

[HarmonyPatch(typeof(CameraDriver), nameof(CameraDriver.CurrentViewRect), MethodType.Getter)]
internal static class CameraBoundsPatch
{
    private static bool Prefix(CameraDriver __instance, ref CellRect __result)
    {
        var comp = MapCamera.Sync(__instance);
        if (comp == null || comp.Pose.Yaw == 0f)
        {
            return true;
        }

        __result = comp.ViewBounds(__instance.MyCamera);
        return false;
    }
}

[HarmonyPatch(typeof(CameraDriver), "CalculateCurInputDollyVect")]
internal static class CameraDollyPatch
{
    private static void Postfix(ref Vector2 __result)
    {
        var pose = CarouselMapComp.ForVisibleMap()?.Pose ?? default;
        if (pose.Yaw != 0f)
        {
            __result = pose.ToWorld(__result);
        }
    }
}

[HarmonyPatch(typeof(CameraDriver), nameof(CameraDriver.CameraDriverOnGUI))]
internal static class CameraDragPatch
{
    [HarmonyPostfix]
    [HarmonyInfix(typeof(UI), nameof(UI.CurUICellSize))]
    private static float CellLength(float __result)
    {
        if ((CarouselMapComp.ForVisibleMap()?.Pose.Yaw ?? 0f) == 0f)
        {
            return __result;
        }

        return (Vector3.right.MapToUIPosition() - Vector3.zero.MapToUIPosition()).magnitude;
    }

    [HarmonyPostfix]
    [HarmonyInfix(typeof(Vector2), "op_Multiply", typeof(Vector2), typeof(float))]
    private static Vector2 DragDelta(Vector2 __result)
    {
        var pose = CarouselMapComp.ForVisibleMap()?.Pose ?? default;
        return pose.Yaw == 0f ? __result : pose.ToWorld(__result);
    }
}

internal static class SelectionProjection
{
    private static readonly string[] Methods =
    [
        nameof(ThingSelectionUtility.MultiSelectableThingsInScreenRectDistinct),
        nameof(ThingSelectionUtility.MultiSelectablePlansInScreenRectDistinct),
        nameof(ThingSelectionUtility.MultiSelectableZonesInScreenRectDistinct)
    ];

    internal static MethodBase Iterator(int index) =>
        AccessTools.StateMachineMoveNext(AccessTools.DeclaredMethod(typeof(ThingSelectionUtility), Methods[index]));

    internal static bool Rotated => (CarouselMapComp.ForVisibleMap()?.Pose.Yaw ?? 0f) != 0f;

    internal static Rect WorldBounds(Rect rect)
    {
        var a = UI.UIToMapPosition(rect.xMin, UI.screenHeight - rect.yMin);
        var b = UI.UIToMapPosition(rect.xMax, UI.screenHeight - rect.yMin);
        var c = UI.UIToMapPosition(rect.xMin, UI.screenHeight - rect.yMax);
        var d = UI.UIToMapPosition(rect.xMax, UI.screenHeight - rect.yMax);
        return Rect.MinMaxRect(
            Mathf.Min(Mathf.Min(a.x, b.x), Mathf.Min(c.x, d.x)),
            Mathf.Min(Mathf.Min(a.z, b.z), Mathf.Min(c.z, d.z)),
            Mathf.Max(Mathf.Max(a.x, b.x), Mathf.Max(c.x, d.x)),
            Mathf.Max(Mathf.Max(a.z, b.z), Mathf.Max(c.z, d.z)));
    }

    internal static bool CellOverlaps(bool inBounds, IntVec3 cell, Rect rect)
    {
        if (!inBounds)
        {
            return false;
        }

        var comp = CarouselMapComp.ForVisibleMap();
        if (comp == null || comp.Pose.Yaw % 90f == 0f)
        {
            return true;
        }

        return ProjectedOverlap(cell.ToVector3Shifted(), 1f, 1f, rect);
    }

    internal static bool ProjectedOverlap(Vector3 worldCenter, float width, float depth, Rect rect)
    {
        // The world-space bounds test covers two axes. Test the two screen axes as well.
        var center = worldCenter.MapToUIPosition();
        var east = (worldCenter + Vector3.right * width).MapToUIPosition() - center;
        var north = (worldCenter + Vector3.forward * depth).MapToUIPosition() - center;
        var extentX = (Mathf.Abs(east.x) + Mathf.Abs(north.x)) * 0.5f;
        var extentY = (Mathf.Abs(east.y) + Mathf.Abs(north.y)) * 0.5f;
        return Mathf.Abs(center.x - rect.center.x) <= rect.width * 0.5f + extentX &&
               Mathf.Abs(center.y - rect.center.y) <= rect.height * 0.5f + extentY;
    }
}

[HarmonyPatch(typeof(ThingSelectionUtility), "GetMapRect", typeof(Rect))]
internal static class MapSelectionBoundsPatch
{
    private static void Postfix(Rect rect, ref CellRect __result)
    {
        if (SelectionProjection.Rotated)
        {
            var world = SelectionProjection.WorldBounds(rect);
            __result = new CellRect
            {
                minX = Mathf.FloorToInt(world.xMin),
                maxX = Mathf.FloorToInt(world.xMax),
                minZ = Mathf.FloorToInt(world.yMin),
                maxZ = Mathf.FloorToInt(world.yMax)
            };
        }
    }
}

[HarmonyPatch(typeof(ThingSelectionUtility), "GetRectInWorldSpace", typeof(Rect))]
internal static class WorldSelectionBoundsPatch
{
    private static void Postfix(Rect rect, ref Rect __result)
    {
        if (SelectionProjection.Rotated)
        {
            __result = SelectionProjection.WorldBounds(rect);
        }
    }
}

[HarmonyPatch]
internal static class ThingDragSelectionPatch
{
    private static MethodBase TargetMethod() => SelectionProjection.Iterator(0);

    [HarmonyPostfix]
    [HarmonyInfix(typeof(GenGrid), "InBounds", typeof(IntVec3), typeof(Map), Positions = new[] { 1 })]
    private static bool CandidateCell(bool __result, [HarmonyArgument(0)] IntVec3 cell,
        [HarmonyOuter] [HarmonyArgument("rect", ArgumentMode.Captured)] Rect rect) =>
        SelectionProjection.CellOverlaps(__result, cell, rect);

    [HarmonyPostfix]
    [HarmonyInfix(typeof(Rect), nameof(Rect.Overlaps), typeof(Rect))]
    private static bool EdgeItem(bool __result, ref Rect __instance,
        [HarmonyOuter] [HarmonyArgument("rect", ArgumentMode.Captured)] Rect rect)
    {
        var yaw = CarouselMapComp.ForVisibleMap()?.Pose.Yaw ?? 0f;
        return __result && (yaw % 90f == 0f ||
            SelectionProjection.ProjectedOverlap(new Vector3(__instance.center.x, 0f, __instance.center.y),
                __instance.width, __instance.height, rect));
    }
}

[HarmonyPatch]
internal static class PlanAndZoneDragSelectionPatch
{
    private static System.Collections.Generic.IEnumerable<MethodBase> TargetMethods()
    {
        yield return SelectionProjection.Iterator(1);
        yield return SelectionProjection.Iterator(2);
    }

    [HarmonyInfix(typeof(GenGrid), "InBounds", typeof(IntVec3), typeof(Map))]
    private static bool Postfix(bool __result, [HarmonyArgument(0)] IntVec3 cell,
        [HarmonyOuter] [HarmonyArgument("rect", ArgumentMode.Captured)] Rect rect) =>
        SelectionProjection.CellOverlaps(__result, cell, rect);
}

[HarmonyPatch(typeof(GenMapUI), nameof(GenMapUI.LabelDrawPosFor), typeof(Thing), typeof(float))]
internal static class MapLabelPatch
{
    private static void Postfix(Thing thing, float worldOffsetZ, ref Vector2 __result)
    {
        if (worldOffsetZ == 0f || thing.MapHeld == null)
        {
            return;
        }

        var pose = CarouselMapComp.ForVisibleMap(thing.MapHeld)?.Pose ?? default;
        if (pose.Yaw != 0f)
        {
            var offset = Vector3.forward * worldOffsetZ;
            var camera = Find.Camera;
            var drawPos = thing.DrawPos;
            var delta = camera.WorldToScreenPoint(drawPos + pose.ToWorld(offset)) -
                        camera.WorldToScreenPoint(drawPos + offset);
            __result += new Vector2(delta.x, -delta.y) / Prefs.UIScale;
        }
    }
}

[DefOf]
internal static class CarouselKeyDefOf
{
    public static KeyBindingDef CarouselRotate = null;
}

[HarmonyPatch(typeof(MainButtonsRoot), nameof(MainButtonsRoot.MainButtonsOnGUI))]
internal static class RotationKeyPatch
{
    private static void Prefix()
    {
        var comp = CarouselMapComp.ForVisibleMap();
        if (comp != null && CarouselKeyDefOf.CarouselRotate.KeyDownEvent)
        {
            comp.Rotate(Event.current.shift ? -1 : 1);
            Event.current.Use();
        }
    }
}

[HarmonyPatch(typeof(GameConditionManager), nameof(GameConditionManager.DoConditionsUI))]
internal static class CompassDrawPatch
{
    private static Texture2D compass;

    private static void Prefix(GameConditionManager __instance, Rect rect)
    {
        var comp = CarouselMapComp.ForVisibleMap();
        if (comp == null || CarouselMod.Settings.disableCompass || __instance != Find.CurrentMap.gameConditionManager)
        {
            return;
        }

        const float radius = 32f;
        var center = new Vector2(rect.xMax - radius - 10f, rect.yMax - radius - 10f);
        var button = new Rect(center.x - radius, center.y - radius, radius * 2f, radius * 2f);
        Widgets.DrawTextureRotated(center, compass ??= ContentFinder<Texture2D>.Get("UI/Misc/Compass"), -comp.Pose.Yaw - 90f);
        TooltipHandler.TipRegion(button, static () =>
        {
            var key = CarouselKeyDefOf.CarouselRotate;
            return $"{"CompassTip".Translate()}\n\n{key.LabelCap}: {key.MainKeyLabel}";
        }, 5799998);
        if (Widgets.ButtonInvisible(button))
        {
            comp.Reset();
        }
    }
}

[HarmonyPatch(typeof(GameConditionManager), nameof(GameConditionManager.TotalHeightAt))]
internal static class CompassHeightPatch
{
    private static void Postfix(GameConditionManager __instance, ref float __result)
    {
        if (CarouselMapComp.ForVisibleMap() != null && !CarouselMod.Settings.disableCompass &&
            __instance == Find.CurrentMap.gameConditionManager)
        {
            __result += 84f;
        }
    }
}





