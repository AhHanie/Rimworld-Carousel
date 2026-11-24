using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Carousel;

internal static class Effects
{
    internal static volatile RenderPose FleckPose;

    internal static CameraPose PoseFor(Thing thing)
    {
        var comp = MapCamera.Drawing;
        return comp != null && thing?.MapHeld == comp.map && !WorldComponent_GravshipController.GravshipRenderInProgess
            ? comp.Pose
            : default;
    }

    internal static bool IsMetaIcon(FleckDef def) =>
        def == FleckDefOf.SleepZ || def == FleckDefOf.SleepZ_Small || def == FleckDefOf.SleepZ_Tiny ||
        def == FleckDefOf.HealingCross || def == FleckDefOf.Meditating || def == FleckDefOf.IncapIcon ||
        def == FleckDefOf.Heart;

    internal static Vector3 MatrixPosition(Matrix4x4 matrix) => new(matrix.m03, matrix.m13, matrix.m23);
}

[HarmonyPatch(typeof(FleckManager), nameof(FleckManager.FleckManagerDraw))]
internal static class FleckDispatchPatch
{
    private static void Prefix(FleckManager __instance, out RenderPose __state)
    {
        __state = Effects.FleckPose;
        var comp = MapCamera.Drawing;
        Effects.FleckPose = comp?.map == __instance.parent && comp?.Pose.Yaw > 0f &&
            !WorldComponent_GravshipController.GravshipRenderInProgess ? comp.Snapshot : null;
    }

    private static void Finalizer(RenderPose __state) => Effects.FleckPose = __state;
}

[HarmonyPatch(typeof(FleckStatic), nameof(FleckStatic.Draw), typeof(float), typeof(DrawBatch))]
internal static class MetaFleckDrawPatch
{
    [HarmonyInfix(typeof(Graphic_Fleck), nameof(Graphic_Fleck.DrawFleck), typeof(FleckDrawData), typeof(DrawBatch))]
    private static void Prefix(ref FleckDrawData drawData, [HarmonyOuter] ref FleckStatic __instance)
    {
        var snapshot = Effects.FleckPose;
        if (snapshot == null || !Effects.IsMetaIcon(__instance.def))
        {
            return;
        }

        // ThrowMetaIcon starts between 0.85 and 0.95 along both axes of its source cell.
        // Keep the vanilla simulation and recover the source cell from the original spawn.
        var anchor = __instance.spawnPosition.ToIntVec3().ToVector3Shifted();
        drawData.pos = snapshot.Pose.Around(drawData.pos, anchor);
        drawData.rotation += snapshot.Pose.Yaw;
    }
}

[HarmonyPatch(typeof(Graphic_Mote), nameof(Graphic_Mote.DrawMote), typeof(GraphicData), typeof(Material), typeof(Color),
    typeof(Vector3), typeof(Rot4), typeof(ThingDef), typeof(Thing), typeof(int), typeof(bool), typeof(MaterialPropertyBlock))]
internal static class MoteSpritePatch
{
    [HarmonyInfix(typeof(Matrix4x4), nameof(Matrix4x4.SetTRS), typeof(Vector3), typeof(Quaternion), typeof(Vector3))]
    private static void Prefix(ref Vector3 pos, ref Quaternion q, [HarmonyOuter] Thing thing, [HarmonyOuter] GraphicData data)
    {
        if (thing is not Mote mote || data.graphicClass == typeof(Graphic_MoteWithParentRotation))
        {
            return;
        }

        var pose = Effects.PoseFor(mote);
        if (pose.Yaw == 0f)
        {
            return;
        }

        if (mote is MoteBubble)
        {
            pos = BubblePosition(mote, pose, pos);
        }
        else if (mote.def == ThingDefOf.Mote_ColonistFleeing || mote.def == ThingDefOf.Mote_ColonistAttacking)
        {
            if (mote.link1.Linked)
            {
                pos = pose.Around(pos, mote.link1.LastDrawPos);
            }
        }
        else if (mote.def != ThingDefOf.Mote_Stun)
        {
            return;
        }

        q = pose.Rotation * q;
    }

    internal static Vector3 BubblePosition(Mote mote, CameraPose pose, Vector3 pos) =>
        mote.link1.Linked && !mote.def.mote.scaleToConnectTargets && !mote.def.mote.rotateTowardsTarget
            ? pose.Around(pos, mote.link1.LastDrawPos)
            : pos;
}

[HarmonyPatch(typeof(MoteBubble), "DrawAt", typeof(Vector3), typeof(bool))]
internal static class BubbleDrawPatch
{
    [HarmonyPrefix]
    [HarmonyInfix(typeof(Graphics), nameof(Graphics.DrawMesh), typeof(Mesh), typeof(Matrix4x4), typeof(Material),
        typeof(int), typeof(Camera), typeof(int), typeof(MaterialPropertyBlock))]
    private static void Icon(ref Matrix4x4 matrix, [HarmonyOuter] MoteBubble __instance)
    {
        var pose = Effects.PoseFor(__instance);
        if (pose.Yaw != 0f)
        {
            var position = Effects.MatrixPosition(matrix);
            var rotated = MoteSpritePatch.BubblePosition(__instance, pose, position);
            matrix = pose.Around(matrix, position);
            matrix.m03 = rotated.x;
            matrix.m23 = rotated.z;
        }
    }

    [HarmonyPrefix]
    [HarmonyInfix(typeof(Graphics), nameof(Graphics.DrawMesh), typeof(Mesh), typeof(Vector3),
        typeof(Quaternion), typeof(Material), typeof(int))]
    private static void Arrow(ref Vector3 position, ref Quaternion rotation, [HarmonyOuter] MoteBubble __instance)
    {
        var pose = Effects.PoseFor(__instance);
        if (pose.Yaw != 0f)
        {
            var origin = MoteSpritePatch.BubblePosition(__instance, pose, __instance.DrawPos).WithY(position.y);
            var target = __instance.arrowTarget;
            var end = target.Spawned ? target.TrueCenter() : target.PositionHeld.ToVector3Shifted();
            rotation = Quaternion.AngleAxis((end - origin).AngleFlat(), Vector3.up);
            position = origin + 0.6f * (rotation * Vector3.forward);
        }
    }
}

[HarmonyPatch(typeof(OverlayDrawer), "RenderPulsingOverlayInternal", typeof(Thing), typeof(Material), typeof(Vector3), typeof(Mesh))]
internal static class PulsingOverlayPatch
{
    [HarmonyInfix(typeof(DrawBatch), nameof(DrawBatch.DrawMesh), typeof(Mesh), typeof(Matrix4x4), typeof(Material), typeof(int),
        typeof(bool))]
    private static void Prefix(ref Matrix4x4 matrix, [HarmonyOuter] Thing thing)
    {
        var pose = Effects.PoseFor(thing);
        if (pose.Yaw != 0f)
        {
            matrix = pose.Around(matrix, thing.DrawPos);
        }
    }
}

[HarmonyPatch]
internal static class StatusOverlayPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var name in new[] { "RenderForbiddenOverlay", "RenderForbiddenBigOverlay",
                     "RenderForbiddenRefuelOverlay", "RenderForbiddenAtomizerOverlay" })
        {
            yield return AccessTools.DeclaredMethod(typeof(OverlayDrawer), name, [typeof(Thing)]);
        }
    }

    [HarmonyInfix(typeof(DrawBatch), nameof(DrawBatch.DrawMesh), typeof(Mesh), typeof(Matrix4x4), typeof(Material), typeof(int),
        typeof(bool))]
    private static void Prefix(ref Matrix4x4 matrix, [HarmonyOuter] Thing t)
    {
        var pose = Effects.PoseFor(t);
        if (pose.Yaw != 0f)
        {
            matrix = pose.Around(matrix, Effects.MatrixPosition(matrix));
        }
    }
}

[HarmonyPatch(typeof(Graphic), nameof(Graphic.DrawWorker), typeof(Vector3), typeof(Rot4), typeof(ThingDef), typeof(Thing), typeof(float))]
internal static class DynamicSpritePatch
{
    [HarmonyInfix(typeof(Graphic), "DrawMeshInt", typeof(Mesh), typeof(Vector3), typeof(Quaternion), typeof(Material))]
    private static void Prefix(ref Vector3 loc, ref Quaternion quat, [HarmonyOuter] Graphic __instance, [HarmonyOuter] Thing thing,
        [HarmonyOuter] Rot4 rot)
    {
        if (thing is null or Corpse or Pawn || !StaticScene.IsBillboard(__instance, thing))
        {
            return;
        }

        var pose = Effects.PoseFor(thing);
        if (pose.Yaw != 0f)
        {
            loc = pose.Around(loc, loc - __instance.DrawOffset(rot));
            quat = pose.Rotation * quat;
        }
    }
}

[HarmonyPatch(typeof(Tornado), "DrawTornadoPart")]
internal static class TornadoDrawPatch
{
    [HarmonyInfix(typeof(Graphics), nameof(Graphics.DrawMesh), typeof(Mesh), typeof(Matrix4x4), typeof(Material),
        typeof(int), typeof(Camera), typeof(int), typeof(MaterialPropertyBlock))]
    private static void Prefix(ref Matrix4x4 matrix, [HarmonyOuter] Tornado __instance, [HarmonyOuter] Vector2 ___realPosition)
    {
        var pose = Effects.PoseFor(__instance);
        if (pose.Yaw != 0f)
        {
            matrix = pose.Around(matrix, new Vector3(___realPosition.x, 0f, ___realPosition.y));
        }
    }
}

