using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Carousel;

internal readonly struct CameraPose
{
    internal float Yaw { get; }
    internal int Heading { get; }
    internal Quaternion Rotation { get; }
    private Matrix4x4 Matrix { get; }

    internal CameraPose(float yaw)
    {
        Yaw = yaw;
        Heading = Mathf.FloorToInt(yaw / 90f + 0.5f) & 3;
        Rotation = Quaternion.AngleAxis(yaw, Vector3.up);
        Matrix = Matrix4x4.Rotate(Rotation);
    }

    internal Vector3 ToWorld(Vector3 offset) => Rotation * offset;
    internal Vector3 DirectionToView(Vector3 direction) => QuarterTurn(direction, -Heading);
    internal Rot4 ToView(Rot4 facing) => ToView(facing, Heading);
    internal static Rot4 ToView(Rot4 facing, int heading) => new((facing.AsInt - heading) & 3);

    internal Vector2 ToWorld(Vector2 offset)
    {
        var world = ToWorld(new Vector3(offset.x, 0f, offset.y));
        return new Vector2(world.x, world.z);
    }

    internal Vector3 Around(Vector3 position, Vector3 anchor)
    {
        var rotated = anchor + ToWorld(position - anchor);
        rotated.y = position.y;
        return rotated;
    }

    internal Matrix4x4 Around(Matrix4x4 matrix, Vector3 anchor)
    {
        var position = new Vector3(matrix.m03, matrix.m13, matrix.m23);
        var rotated = Around(position, anchor);
        matrix = Matrix * matrix;
        matrix.m03 = rotated.x;
        matrix.m13 = rotated.y;
        matrix.m23 = rotated.z;
        return matrix;
    }

    internal static float Normalize(float angle) => Mathf.Repeat(angle, 360f);

    internal static Vector3 QuarterTurn(Vector3 offset, int heading) => (heading & 3) switch
    {
        1 => new Vector3(offset.z, offset.y, -offset.x),
        2 => new Vector3(-offset.x, offset.y, -offset.z),
        3 => new Vector3(-offset.z, offset.y, offset.x),
        _ => offset
    };
}

internal sealed record RenderPose(Map Map, CameraPose Pose);

public sealed class CarouselMapComp(Map map) : MapComponent(map)
{
    private const int TurnFrames = 8;
    private CameraPose pose = new(0f);
    private int frame = -1;
    private int turnFrame = TurnFrames;
    private float start;
    private float travel;
    private int requestedHeading;

    private int boundsFrame = -1;
    private Matrix4x4 boundsView;
    private Matrix4x4 boundsProjection;
    private Rect boundsViewport;
    private CellRect bounds;

    private RenderPose snapshot;

    internal CameraPose Pose => pose;
    internal RenderPose Snapshot => snapshot ??= new RenderPose(map, pose);
    internal int RequestedHeading => requestedHeading;
    internal StaticScene.Preparation StaticPreparation { get; } = new();

    internal static CarouselMapComp ForVisibleMap(Map expected = null)
    {
        if (!CarouselMod.Enabled || Current.ProgramState != ProgramState.Playing ||
            LongEventHandler.ShouldWaitForEvent || !WorldRendererUtility.DrawingMap)
        {
            return null;
        }

        var active = Find.CurrentMap;
        return active != null && !active.Disposed && (expected == null || expected == active)
            ? active.GetComponent<CarouselMapComp>()
            : null;
    }

    internal void Rotate(int direction)
    {
        requestedHeading = (requestedHeading + direction) & 3;
        StartTurn(direction);
    }

    internal void Reset()
    {
        requestedHeading = 0;
        StartTurn(0);
    }

    private void StartTurn(int direction)
    {
        start = pose.Yaw;
        var target = requestedHeading * 90f;
        travel = direction switch
        {
            > 0 => CameraPose.Normalize(target - start),
            < 0 => -CameraPose.Normalize(start - target),
            _ => Mathf.DeltaAngle(start, target)
        };

        turnFrame = travel == 0f ? TurnFrames : 0;
    }

    internal void Advance()
    {
        var now = Time.frameCount;
        if (frame == now)
        {
            return;
        }

        frame = now;
        if (turnFrame < TurnFrames)
        {
            var t = ++turnFrame / (float)TurnFrames;
            var yaw = turnFrame == TurnFrames
                ? requestedHeading * 90f
                : CameraPose.Normalize(start + travel * t * t * (3f - 2f * t));
            pose = new CameraPose(yaw);
            snapshot = null;
        }
    }

    internal CellRect ViewBounds(Camera camera)
    {
        var view = camera.worldToCameraMatrix;
        var projection = camera.projectionMatrix;
        var viewport = camera.pixelRect;
        var now = Time.frameCount;
        if (boundsFrame == now && boundsView.Equals(view) && boundsProjection.Equals(projection) &&
            boundsViewport.Equals(viewport))
        {
            return bounds;
        }

        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        for (var i = 0; i < 4; i++)
        {
            var ray = camera.ViewportPointToRay(new Vector3(i & 1, i >> 1, 0f));
            var point = ray.GetPoint(-ray.origin.y / ray.direction.y);
            min = Vector2.Min(min, new Vector2(point.x, point.z));
            max = Vector2.Max(max, new Vector2(point.x, point.z));
        }

        bounds = new CellRect
        {
            minX = Mathf.FloorToInt(min.x - 1f),
            minZ = Mathf.FloorToInt(min.y - 1f),
            maxX = Mathf.CeilToInt(max.x),
            maxZ = Mathf.CeilToInt(max.y)
        };
        boundsFrame = now;
        boundsView = view;
        boundsProjection = projection;
        boundsViewport = viewport;
        return bounds;
    }

    public override void ExposeData()
    {
        if (Scribe.mode == LoadSaveMode.Saving)
        {
            Scribe.saver.WriteAttribute("IsNull", "True");
        }
    }
}

