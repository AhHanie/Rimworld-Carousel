using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Carousel;

internal delegate void PlanePrinter(MapDrawLayer layer, Vector3 center, Vector2 size, Material material,
    float angle, bool flip, Vector2[] uvs, Color32[] colors, float bias, float payload);

internal delegate void PlantPlanePrinter(MapDrawLayer layer, Vector3 center, Vector2 size, Material material,
    float angle, bool flip, Vector2[] uvs, Color32[] colors, float bias, float payload, Plant plant);

internal static class StaticScene
{
    internal readonly record struct Materials(Material North, Material East, Material South, Material West, bool Corner = false)
    {
        internal Material At(int heading) => heading switch
        {
            1 => East,
            2 => South,
            3 => West,
            _ => North
        };

        internal bool RequiresBatch => Corner || North != East || North != South || North != West;
    }

    internal readonly record struct Art(Material Material, Vector2[] UVs, Color32 Color, float FlipAngle);
    internal sealed record DirectionalArt(Art East, Art South, Art West);

    internal enum Geometry
    {
        Billboard,
        Directional,
        Linked,
        Shadow
    }

    internal readonly record struct Span(int Start, Geometry Kind, Vector3 Anchor, Vector2 Size,
        float Angle, DirectionalArt Art);

    private sealed class Variant
    {
        internal int Heading = -1;
        internal readonly List<Vector3> Vertices = [];
        internal readonly List<Vector3> UVs = [];
        internal readonly List<Color32> Colors = [];
    }

    private sealed class Batch(LayerSubMesh source, Materials materials)
    {
        internal readonly LayerSubMesh Source = source;
        internal readonly Materials Materials = materials;
        internal readonly List<Span> Spans = [];
        internal Variant Prepared;
        internal int Uploaded;
        internal bool HasArt;
        internal bool ChannelsMatch = true;
    }

    internal sealed class Preparation
    {
        private readonly List<Batch> pending = [];
        private int target;
        private int previousHeading;
        private int totalVertices;
        private int frameVertices;
        private long deadline;

        internal void StartFrame(int heading, int requested)
        {
            if (target != requested || previousHeading == target)
            {
                foreach (var batch in pending)
                {
                    batch.Prepared = null;
                }

                pending.Clear();
                totalVertices = 0;
            }

            target = requested;
            previousHeading = heading;
            frameVertices = 0;
            if (requested != 0 && heading != requested)
            {
                deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2000;
            }
        }

        internal void PrepareVisible(Mesh mesh, int heading)
        {
            if (target == 0 || target == heading || frameVertices >= 4096 || totalVertices >= 16384 ||
                !Batches.TryGetValue(mesh, out var batch) || batch.Prepared != null || !batch.ChannelsMatch)
            {
                return;
            }

            var count = batch.Source.verts.Count;
            if (frameVertices + count > 4096 || totalVertices + count > 16384 ||
                Stopwatch.GetTimestamp() >= deadline)
            {
                return;
            }

            var variant = new Variant();
            Prepare(batch, variant, target);
            batch.Prepared = variant;
            pending.Add(batch);
            frameVertices += count;
            totalVertices += count;
        }
    }

    private struct Capture(MapDrawLayer layer, Materials materials)
    {
        internal readonly MapDrawLayer Layer = layer;
        internal readonly Materials Materials = materials;
        internal LayerSubMesh Mesh;
        internal int Start;
    }

    private static readonly ConditionalWeakTable<Mesh, Batch> Batches = new();
    private static readonly ConditionalWeakTable<MapDrawLayer, Dictionary<Materials, LayerSubMesh>> SplitBatches = new();
    private static readonly Dictionary<(Graphic_Multi graphic, int facing, TextureAtlasGroup group), DirectionalArt> ArtCache = [];
    private static readonly Vector2[] UVs = [new(0, 0), new(0, 1), new(1, 1), new(1, 0)];
    private static readonly Vector2[] FlippedUVs = [new(1, 0), new(1, 1), new(0, 1), new(0, 0)];
    private static readonly Color32 White = new(255, 255, 255, 255);
    private static readonly PlanePrinter VanillaPlane = Printer_Plane.PrintPlane;
    private static readonly AccessTools.FieldRef<MapDrawLayer, Map> LayerMap =
        AccessTools.FieldRefAccess<MapDrawLayer, Map>("map");

    [ThreadStatic] private static Capture capture;
    internal static bool IsBillboard(Graphic graphic, Thing thing) =>
        graphic is Graphic_StackCount ||
        graphic is Graphic_Single && (!graphic.ShouldDrawRotated || !thing.def.rotatable) ||
        graphic is Graphic_Multi && graphic.ShouldDrawRotated ||
        thing.def.category == ThingCategory.Item;

    internal static void PrintGraphic(Graphic graphic, Thing thing, MapDrawLayer layer, Vector3 center,
        Vector2 size, Material material, float angle, bool flip, Vector2[] uvs, Color32[] colors, float bias, float payload)
    {
        if (graphic.GetType() == typeof(Graphic_Multi) && !graphic.ShouldDrawRotated)
        {
            var facing = thing.Rotation;
            var group = thing.def.category.ToAtlasGroup();
            var key = ((Graphic_Multi)graphic, facing.AsInt, group);
            if (!ArtCache.TryGetValue(key, out var art))
            {
                art = new DirectionalArt(Resolve(1), Resolve(2), Resolve(3));
                ArtCache.Add(key, art);
            }

            var materials = new Materials(material, art.East.Material ?? material, art.South.Material ?? material,
                art.West.Material ?? material);
            var span = new Span(0, Geometry.Directional, center, size,
                angle - (flip ? graphic.data?.flipExtraRotation ?? 0f : 0f), art);
            PrintPlane(layer, center, size, material, angle, flip, uvs, colors, bias, payload, span, materials);

            Art Resolve(int heading)
            {
                var relative = CameraPose.ToView(facing, heading);
                var source = graphic.MatAt(relative, thing);
                if (source == null)
                {
                    return default;
                }

                var mirror = relative == Rot4.East && graphic.EastFlipped ||
                             relative == Rot4.West && graphic.WestFlipped;
                var flipAngle = mirror ? graphic.data?.flipExtraRotation ?? 0f : 0f;
                if (Graphic.TryGetTextureAtlasReplacementInfo(source, group, mirror, true,
                        out var page, out var tile, out var tint))
                {
                    return new Art(page, tile, tint, flipAngle);
                }

                // An evicted source can only be drawn using its catalogued atlas tile.
                if (source.mainTexture is Texture2D texture && GlobalTextureAtlasManager.LeavesSourceEvicted(texture))
                {
                    return default;
                }

                return new Art(source, mirror ? FlippedUVs : UVs, White, flipAngle);
            }
        }
        else if (IsBillboard(graphic, thing))
        {
            PrintBillboard(layer, center, size, material, angle, flip, uvs, colors, bias, payload, thing.TrueCenter());
        }
        else
        {
            Printer_Plane.PrintPlane(layer, center, size, material, angle, flip, uvs, colors, bias, payload);
        }
    }

    internal static void PrintLinked(Graphic_Linked graphic, Thing thing, MapDrawLayer layer, Vector3 center,
        Vector2 size, Material material, float angle, bool flip, Vector2[] uvs, Color32[] colors, float bias, float payload,
        PlanePrinter printer = null)
    {
        var links = 0;
        for (var i = 0; i < 4; i++)
        {
            if (graphic.ShouldLinkWith(thing.Position + GenAdj.CardinalDirections[i], thing))
            {
                links |= 1 << i;
            }
        }

        var root = graphic.SubGraphic.MatSingleFor(thing);
        Material At(int heading) =>
            MaterialAtlasPool.SubMaterialFromAtlas(root, (LinkDirections)(((links >> heading) | (links << (4 - heading))) & 15));

        if (root == null || At(0) != material)
        {
            (printer ?? VanillaPlane)(layer, center, size, material, angle, flip, uvs, colors, bias, payload);
            return;
        }

        var span = new Span(0, Geometry.Linked, center, default, 0f, null);
        PrintPlane(layer, center, size, material, angle, flip, uvs, colors, bias, payload, span,
            new Materials(material, At(1), At(2), At(3)), printer);
    }

    internal static void PrintBillboard(MapDrawLayer layer, Vector3 center, Vector2 size, Material material,
        float angle, bool flip, Vector2[] uvs, Color32[] colors, float bias, float payload, Vector3 anchor,
        PlanePrinter printer = null)
    {
        var span = new Span(0, Geometry.Billboard, anchor, default, 0f, null);
        PrintPlane(layer, center, size, material, angle, flip, uvs, colors, bias, payload, span,
            new Materials(material, material, material, material), printer);
    }

    internal static void PrintBillboard(MapDrawLayer layer, Vector3 center, Vector2 size, Material material,
        float angle, bool flip, Vector2[] uvs, Color32[] colors, float bias, float payload, Plant plant,
        PlantPlanePrinter printer)
    {
        var span = new Span(0, Geometry.Billboard, plant.TrueCenter(), default, 0f, null);
        var previous = capture;
        capture = new Capture(layer, new Materials(material, material, material, material));
        try
        {
            printer(layer, center, size, material, angle, flip, uvs, colors, bias, payload, plant);
            Commit(span, 4);
        }
        finally
        {
            capture = previous;
        }
    }

    internal static void PrintCorner(MapDrawLayer layer, Vector3 center, Vector2 size, Material material,
        float angle, bool flip, Vector2[] uvs, Color32[] colors, float bias, float payload, PlanePrinter printer = null)
    {
        var span = new Span(0, Geometry.Shadow, center, default, 0f, null);
        PrintPlane(layer, center, size, material, angle, flip, uvs, colors, bias, payload, span,
            new Materials(material, material, material, material, Corner: true), printer);
    }

    private static void PrintPlane(MapDrawLayer layer, Vector3 center, Vector2 size, Material material,
        float angle, bool flip, Vector2[] uvs, Color32[] colors, float bias, float payload, Span span, Materials materials,
        PlanePrinter printer = null)
    {
        var previous = capture;
        capture = new Capture(layer, materials);
        try
        {
            (printer ?? VanillaPlane)(layer, center, size, material, angle, flip, uvs, colors, bias, payload);
            Commit(span, 4);
        }
        finally
        {
            capture = previous;
        }
    }

    internal static void PrintShadow(SectionLayer layer, Vector3 center, Vector3 volume, Rot4 rotation, Vector3 anchor)
    {
        var offset = center - anchor;
        offset.y = 0f;
        if (offset == Vector3.zero)
        {
            Printer_Shadow.PrintShadow(layer, center, volume, rotation);
            return;
        }

        var material = MatBases.SunShadowFade;
        var previous = capture;
        capture = new Capture(layer, new Materials(material, material, material, material));
        try
        {
            Printer_Shadow.PrintShadow(layer, center, volume, rotation);
            Commit(new Span(0, Geometry.Shadow, offset, default, 0f, null), 10);
        }
        finally
        {
            capture = previous;
        }
    }

    internal static void Bind(MapDrawLayer layer, ref LayerSubMesh subMesh)
    {
        if (!ReferenceEquals(layer, capture.Layer) || subMesh == null || capture.Mesh != null ||
            capture.Materials.North != subMesh.material)
        {
            return;
        }

        if (capture.Materials.RequiresBatch)
        {
            var splits = SplitBatches.GetOrCreateValue(layer);
            if (!splits.TryGetValue(capture.Materials, out var split))
            {
                split = MapDrawLayer.CreateFreeSubMesh(subMesh.material);
                split.renderLayer = subMesh.renderLayer;
                layer.subMeshes.Add(split);
                splits.Add(capture.Materials, split);
            }

            subMesh = split;
        }

        capture.Mesh = subMesh;
        capture.Start = subMesh.verts.Count;
    }

    private static void Commit(Span span, int count)
    {
        var source = capture.Mesh;
        if (source == null || source.verts.Count != capture.Start + count)
        {
            return;
        }

        if (!Batches.TryGetValue(source.mesh, out var batch))
        {
            batch = new Batch(source, capture.Materials);
            Batches.Add(source.mesh, batch);
        }

        if (!batch.Materials.Corner)
        {
            batch.Spans.Add(span with { Start = capture.Start });
            batch.HasArt |= span.Art != null;
        }
    }

    internal static void PruneSplitBatches(MapDrawLayer layer, MeshParts parts)
    {
        if ((parts & MeshParts.Verts) == 0 || !SplitBatches.TryGetValue(layer, out var splits))
        {
            return;
        }

        foreach (var (key, mesh) in splits)
        {
            if (mesh.verts.Count != 0)
            {
                continue;
            }

            Batches.Remove(mesh.mesh);
            layer.subMeshes.Remove(mesh);
            UnityEngine.Object.Destroy(mesh.mesh);
            splits.Remove(key);
        }
    }

    internal static void Clear(LayerSubMesh source, MeshParts parts)
    {
        if ((parts & MeshParts.Verts) != 0)
        {
            Batches.Remove(source.mesh);
        }
        else if (Batches.TryGetValue(source.mesh, out var batch))
        {
            // A subsequent partial finalization can write vanilla data. Rebuild the variant from its source.
            batch.Prepared = null;
        }
    }

    internal static void Finalized(LayerSubMesh source, MeshParts parts)
    {
        if (!Batches.TryGetValue(source.mesh, out var batch))
        {
            return;
        }

        // Partial finalization may touch only one of the channels owned by Carousel.
        if ((parts & (MeshParts.Verts | MeshParts.Tris | MeshParts.UVs1 | MeshParts.Colors)) != 0)
        {
            batch.ChannelsMatch = !batch.HasArt ||
                source.uvs.Count == source.verts.Count && source.colors.Count == source.verts.Count;
            batch.Uploaded = batch.Uploaded == 0 ? 0 : -1;
            batch.Prepared = null;
        }
    }

    internal static void Draw(MapDrawLayer layer, Mesh mesh, ref Matrix4x4 matrix, ref Material material)
    {
        if (!Batches.TryGetValue(mesh, out var batch) || !batch.ChannelsMatch)
        {
            return;
        }

        var comp = MapCamera.Drawing;
        if (comp?.map != LayerMap(layer) || WorldComponent_GravshipController.GravshipRenderInProgess)
        {
            comp = null;
        }

        var pose = comp?.Pose ?? default;
        if (batch.Materials.Corner)
        {
            if (pose.Yaw != 0f)
            {
                var shift = new Vector3(0f, 0f, 0.09f);
                matrix = Matrix4x4.Translate(pose.ToWorld(shift) - shift) * matrix;
            }

            return;
        }

        var heading = pose.Heading;
        if (batch.Uploaded != heading)
        {
            Upload(batch, heading);
        }

        material = batch.Materials.At(heading);
        if (comp != null && comp.RequestedHeading != heading)
        {
            comp.StaticPreparation.PrepareVisible(mesh, heading);
        }
    }

    private static readonly Variant UploadScratch = new();

    private static void Upload(Batch batch, int heading)
    {
        var source = batch.Source;
        var bounds = source.mesh.bounds;
        if (heading == 0)
        {
            source.mesh.SetVertices(source.verts);
            if (batch.HasArt)
            {
                source.mesh.SetUVs(0, source.uvs);
                source.mesh.SetColors(source.colors);
            }
        }
        else
        {
            var variant = batch.Prepared;
            if (variant?.Heading != heading)
            {
                variant = UploadScratch;
                Prepare(batch, variant, heading);
            }

            source.mesh.SetVertices(variant.Vertices);
            if (batch.HasArt)
            {
                source.mesh.SetUVs(0, variant.UVs);
                source.mesh.SetColors(variant.Colors);
            }
        }

        source.mesh.bounds = bounds;
        batch.Uploaded = heading;
    }

    private static void Prepare(Batch batch, Variant variant, int heading)
    {
        var source = batch.Source;
        variant.Vertices.Clear();
        variant.Vertices.AddRange(source.verts);
        if (batch.HasArt)
        {
            variant.UVs.Clear();
            variant.Colors.Clear();
            variant.UVs.AddRange(source.uvs);
            variant.Colors.AddRange(source.colors);
        }

        foreach (var span in batch.Spans)
        {
            var start = span.Start;
            switch (span.Kind)
            {
                case Geometry.Shadow:
                    var shift = CameraPose.QuarterTurn(span.Anchor, heading) - span.Anchor;
                    for (var j = 0; j < 10; j++)
                    {
                        variant.Vertices[start + j] += shift;
                    }
                    break;
                case Geometry.Billboard:
                    for (var j = 0; j < 4; j++)
                    {
                        var vertex = source.verts[start + j];
                        variant.Vertices[start + j] = span.Anchor + CameraPose.QuarterTurn(vertex - span.Anchor, heading);
                    }
                    break;
                case Geometry.Linked:
                    for (var j = 0; j < 4; j++)
                    {
                        var vertex = source.verts[start + j];
                        var turned = source.verts[start + ((j + heading) & 3)];
                        variant.Vertices[start + j] = new Vector3(turned.x, vertex.y, turned.z);
                    }
                    break;
                case Geometry.Directional:
                    var art = heading switch
                    {
                        1 => span.Art.East,
                        2 => span.Art.South,
                        _ => span.Art.West
                    };
                    if (art.Material == null)
                    {
                        break;
                    }

                    var size = (heading & 1) == 0 ? span.Size : new Vector2(span.Size.y, span.Size.x);
                    var turn = Quaternion.AngleAxis(span.Angle + art.FlipAngle, Vector3.up);
                    for (var j = 0; j < 4; j++)
                    {
                        var i = start + j;
                        var local = new Vector3((j < 2 ? -0.5f : 0.5f) * size.x, 0f,
                            (j is 0 or 3 ? -0.5f : 0.5f) * size.y);
                        var position = span.Anchor + CameraPose.QuarterTurn(turn * local, heading);
                        position.y = source.verts[i].y;
                        variant.Vertices[i] = position;
                        variant.UVs[i] = new Vector3(art.UVs[j].x, art.UVs[j].y, source.uvs[i].z);
                        variant.Colors[i] = art.Color;
                    }
                    break;
            }
        }

        variant.Heading = heading;
    }

    internal static void AtlasBaked()
    {
        if (ArtCache.Count == 0)
        {
            return;
        }

        ArtCache.Clear();
        LongEventHandler.ExecuteWhenFinished(() =>
        {
            if (Current.Game == null)
            {
                return;
            }

            foreach (var map in Find.Maps)
            {
                if (!map.Disposed)
                {
                    map.mapDrawer.WholeMapChanged(MapMeshFlagDefOf.Things | MapMeshFlagDefOf.Buildings);
                }
            }
        });
    }
}

