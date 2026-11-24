using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace Carousel;

public sealed class CarouselMod : Mod
{
    internal static bool Enabled { get; private set; }
    internal static Settings Settings { get; private set; }
    private readonly string version;

    public CarouselMod(ModContentPack content) : base(content)
    {
        Settings = GetSettings<Settings>();
        version = content.ModMetaData.ModVersion;
        var harmony = new Harmony("carousel");
        try
        {
            harmony.PatchAll(Assembly.GetExecutingAssembly());
            Enabled = true;
        }
        catch (Exception error)
        {
            try
            {
                harmony.UnpatchAll(harmony.Id);
            }
            catch (Exception rollbackError)
            {
                error = new AggregateException(error, rollbackError);
            }

            Log.Error($"[Carousel] Camera rotation is disabled. Check that this is RimWorld 1.7 with Harmony 3. {error}");
        }
    }

    public override string SettingsCategory() => "Carousel";

    public override void DoSettingsWindowContents(Rect inRect)
    {
        var listing = new Listing_Standard();
        listing.Begin(inRect);
        listing.ColumnWidth = 220f;
        listing.CheckboxLabeled("Car.DisableCompass".Translate(), ref Settings.disableCompass);
        if (!string.IsNullOrEmpty(version))
        {
            listing.Gap();
            var oldColor = GUI.contentColor;
            GUI.contentColor = Color.gray;
            listing.Label("Car.ModVersion".Translate(version));
            GUI.contentColor = oldColor;
        }

        listing.End();
    }
}
