using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace Sts2OverlayExporter;

[ModInitializer("ModLoaded")]
public static class ModEntry
{
    private const string HarmonyId = "xiaos.sts2.overlay.exporter";

    public static void ModLoaded()
    {
        try
        {
            new Harmony(HarmonyId).PatchAll(typeof(ModEntry).Assembly);
            OverlayStateWriter.PublishStatus("STS2 Overlay Exporter loaded");
            Log.Warn("STS2 Overlay Exporter loaded");
        }
        catch (Exception ex)
        {
            OverlayStateWriter.PublishStatus("STS2 Overlay Exporter failed: " + ex.Message);
            Log.Error("STS2 Overlay Exporter failed to load: " + ex);
        }
    }
}
