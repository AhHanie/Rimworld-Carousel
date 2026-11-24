using System;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Carousel;

internal static class PawnScene
{
    internal readonly record struct Body(Pawn Pawn, CameraPose Pose, Vector3 Anchor);
    internal static volatile RenderPose ParallelPose;
    [ThreadStatic] internal static Body DrawingBody;
    [ThreadStatic] internal static bool DrawIdleWeapon;

    internal static CameraPose PoseFor(Pawn pawn, bool parallel = false)
    {
        var comp = MapCamera.Drawing;
        if (comp != null)
        {
            return pawn.MapHeld == comp.map && !WorldComponent_GravshipController.GravshipRenderInProgess
                ? comp.Pose
                : default;
        }

        var snapshot = parallel ? ParallelPose : null;
        return snapshot != null && pawn.MapHeld == snapshot.Map ? snapshot.Pose : default;
    }

    internal static bool Upright(Pawn pawn) => pawn.Spawned && !pawn.Downed && pawn.GetPosture() == PawnPosture.Standing;

    internal static Vector3 FlightLift(Pawn pawn) =>
        new(0f, 0f, 0.6f * (pawn.flight?.PositionOffsetFactor ?? 0f));
}

[HarmonyPatch(typeof(DynamicDrawManager), "PreDrawVisibleThings")]
internal static class PawnPreDrawDispatchPatch
{
    private static void Prefix(Map ___map, out RenderPose __state)
    {
        __state = PawnScene.ParallelPose;
        var comp = MapCamera.Drawing;
        PawnScene.ParallelPose = comp?.map == ___map && !WorldComponent_GravshipController.GravshipRenderInProgess
            ? comp.Snapshot
            : null;
    }

    private static void Finalizer(RenderPose __state) => PawnScene.ParallelPose = __state;
}

[HarmonyPatch(typeof(PawnRenderer), "ParallelPreRenderPawnAt", typeof(Vector3), typeof(Rot4?), typeof(bool))]
internal static class PawnFacingPatch
{
    private static void Prefix(Pawn ___pawn, ref Rot4? rotOverride)
    {
        var pose = PawnScene.PoseFor(___pawn, parallel: true);
        if (pose.Heading == 0 || !PawnScene.Upright(___pawn))
        {
            return;
        }

        if (rotOverride == null && !___pawn.jobs.HandlingFacing && ___pawn.pather.Moving &&
            ___pawn.pather.curPath is { NodesLeftCount: >= 1 })
        {
            var step = ___pawn.pather.nextCell - ___pawn.Position;
            if (step.x != 0 || step.z != 0)
            {
                var relative = pose.DirectionToView(new Vector3(step.x, 0f, step.z));
                rotOverride = relative.x > 0 ? Rot4.East : relative.x < 0 ? Rot4.West :
                    relative.z > 0 ? Rot4.North : Rot4.South;
                return;
            }
        }

        rotOverride = pose.ToView(rotOverride ?? ___pawn.Rotation);
    }
}

[HarmonyPatch(typeof(PawnRenderer), nameof(PawnRenderer.RenderPawnAt), typeof(Vector3), typeof(Rot4?), typeof(bool))]
internal static class PawnBodyPatch
{
    [HarmonyPrefix]
    private static void Begin(Pawn ___pawn, Vector3 drawLoc, out PawnScene.Body __state)
    {
        __state = PawnScene.DrawingBody;
        var pose = PawnScene.PoseFor(___pawn);
        PawnScene.DrawingBody = pose.Yaw != 0f && PawnScene.Upright(___pawn)
            ? new PawnScene.Body(___pawn, pose, drawLoc - PawnScene.FlightLift(___pawn))
            : default;
    }

    [HarmonyFinalizer]
    private static void End(PawnScene.Body __state) => PawnScene.DrawingBody = __state;

    [HarmonyPrefix]
    [HarmonyInfix(typeof(GenDraw), nameof(GenDraw.DrawMeshNowOrLater), typeof(Mesh), typeof(Vector3), typeof(Quaternion), typeof(Material), typeof(bool))]
    private static void CachedBody(ref Vector3 loc, ref Quaternion quat)
    {
        var body = PawnScene.DrawingBody;
        if (body.Pawn != null)
        {
            loc = body.Pose.Around(loc, body.Anchor);
            quat = body.Pose.Rotation * quat;
        }
    }
}

[HarmonyPatch(typeof(PawnRenderTree), nameof(PawnRenderTree.Draw), typeof(PawnDrawParms))]
internal static class LivePawnBodyPatch
{
    [HarmonyInfix(typeof(GenDraw), nameof(GenDraw.DrawMeshNowOrLater), typeof(Mesh), typeof(Matrix4x4), typeof(Material), typeof(bool), typeof(MaterialPropertyBlock))]
    private static void Prefix(ref Matrix4x4 matrix, [HarmonyOuter] PawnDrawParms parms)
    {
        var body = PawnScene.DrawingBody;
        if (body.Pawn != null && body.Pawn == parms.pawn && !parms.flags.FlagSet(PawnRenderFlags.Portrait) &&
            !parms.flags.FlagSet(PawnRenderFlags.Cache))
        {
            matrix = body.Pose.Around(matrix, body.Anchor);
        }
    }
}

[HarmonyPatch(typeof(Graphic_Shadow), nameof(Graphic_Shadow.DrawWorker))]
internal static class PawnGroundShadowPatch
{
    [HarmonyInfix(typeof(Graphics), nameof(Graphics.DrawMesh), typeof(Mesh), typeof(Vector3), typeof(Quaternion), typeof(Material), typeof(int))]
    private static void Prefix(ref Vector3 position, [HarmonyOuter] Vector3 loc, [HarmonyOuter] Thing thing)
    {
        if (thing is Pawn pawn)
        {
            var pose = PawnScene.PoseFor(pawn);
            if (pose.Yaw != 0f)
            {
                position = pose.Around(position, loc);
            }
        }
    }
}

[HarmonyPatch(typeof(PawnRenderer), "DrawShadowInternal", typeof(Vector3))]
internal static class PawnFlightShadowPatch
{
    [HarmonyInfix(typeof(Graphics), nameof(Graphics.DrawMesh), typeof(Mesh), typeof(Matrix4x4), typeof(Material), typeof(int))]
    private static void Prefix(ref Matrix4x4 matrix, [HarmonyOuter] Pawn ___pawn)
    {
        var pose = PawnScene.PoseFor(___pawn);
        if (pose.Yaw == 0f)
        {
            return;
        }

        // The flight tracker lifts the body in Z for the top-down view. Recover the
        // world ground anchor before turning the remaining vanilla shadow displacement.
        var ground = ___pawn.DrawPos - PawnScene.FlightLift(___pawn);
        var position = pose.Around(new Vector3(matrix.m03, matrix.m13, matrix.m23), ground);
        matrix.m03 = position.x;
        matrix.m23 = position.z;
    }
}

[HarmonyPatch(typeof(PawnRenderUtility), nameof(PawnRenderUtility.DrawCarriedWeapon))]
internal static class IdleWeaponScopePatch
{
    private static void Prefix(out bool __state)
    {
        __state = PawnScene.DrawIdleWeapon;
        PawnScene.DrawIdleWeapon = PawnScene.DrawingBody.Pawn != null;
    }

    private static void Finalizer(bool __state) => PawnScene.DrawIdleWeapon = __state;
}

[HarmonyPatch(typeof(PawnRenderUtility), nameof(PawnRenderUtility.DrawEquipmentAiming))]
internal static class IdleWeaponDrawPatch
{
    [HarmonyInfix(typeof(Graphics), nameof(Graphics.DrawMesh), typeof(Mesh), typeof(Matrix4x4), typeof(Material), typeof(int))]
    private static void Prefix(ref Matrix4x4 matrix)
    {
        var body = PawnScene.DrawingBody;
        if (PawnScene.DrawIdleWeapon && body.Pawn != null)
        {
            matrix = body.Pose.Around(matrix, body.Anchor);
        }
    }
}

[HarmonyPatch(typeof(PawnRenderUtility), nameof(PawnRenderUtility.DrawCarriedThing))]
internal static class CarriedItemDrawPatch
{
    [HarmonyInfix(typeof(Thing), nameof(Thing.DrawNowAt), typeof(Vector3), typeof(bool))]
    private static void Prefix(ref Vector3 drawLoc, [HarmonyOuter] Pawn pawn, [HarmonyOuter] Thing carriedThing)
    {
        var body = PawnScene.DrawingBody;
        if (body.Pawn == pawn && pawn.Flying && carriedThing.def.category == ThingCategory.Item &&
            carriedThing.TryGetComp<CompPushable>() == null)
        {
            // Keep the carried item's world-space offset from the lifted body.
            var lift = PawnScene.FlightLift(pawn);
            drawLoc += body.Pose.ToWorld(lift) - lift;
        }
    }
}
