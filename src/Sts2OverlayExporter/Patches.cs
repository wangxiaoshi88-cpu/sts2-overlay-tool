using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Saves;

namespace Sts2OverlayExporter;

[HarmonyPatch(typeof(UserDataPathProvider), "get_IsRunningModded")]
internal static class UserDataPathProviderGetIsRunningModdedPatch
{
    private static void Postfix(ref bool __result)
    {
        __result = false;
    }
}

[HarmonyPatch(typeof(UserDataPathProvider), "set_IsRunningModded")]
internal static class UserDataPathProviderSetIsRunningModdedPatch
{
    private static bool Prefix(ref bool value)
    {
        value = false;
        return true;
    }
}

[HarmonyPatch(typeof(CombatManager), nameof(CombatManager.SetUpCombat))]
internal static class CombatManagerSetUpCombatPatch
{
    private static void Postfix(CombatState state)
    {
        PatchSafety.Run(() => OverlayStateWriter.ResetCombat(state));
    }
}

[HarmonyPatch(typeof(CombatManager), nameof(CombatManager.Reset))]
internal static class CombatManagerResetPatch
{
    private static void Postfix()
    {
        PatchSafety.Run(OverlayStateWriter.EndCombat);
    }
}

[HarmonyPatch(typeof(CombatStateTracker), "NotifyCombatStateChanged")]
internal static class CombatStateTrackerNotifyPatch
{
    private static void Postfix()
    {
        PatchSafety.Run(() => OverlayStateWriter.PublishSnapshot());
    }
}

[HarmonyPatch(typeof(CombatHistory), nameof(CombatHistory.DamageReceived))]
internal static class CombatHistoryDamageReceivedPatch
{
    private static void Postfix(Creature? receiver, Creature? dealer, DamageResult result, CardModel? cardSource)
    {
        PatchSafety.Run(() =>
        {
            if (receiver is null)
            {
                return;
            }

            var amount = Math.Max(0, result.UnblockedDamage - result.OverkillDamage);
            if (receiver.IsEnemy)
            {
                OverlayStateWriter.AddDamageDealt(amount, dealer, cardSource);
            }
            else if (receiver.IsPlayer)
            {
                OverlayStateWriter.AddDamageTaken(amount, receiver);
            }
        });
    }
}

[HarmonyPatch(typeof(CombatHistory), nameof(CombatHistory.BlockGained))]
internal static class CombatHistoryBlockGainedPatch
{
    private static void Postfix(Creature? receiver, int amount)
    {
        PatchSafety.Run(() =>
        {
            if (receiver?.IsPlayer == true)
            {
                OverlayStateWriter.AddBlockGained(amount);
            }
        });
    }
}

[HarmonyPatch(typeof(CombatHistory), nameof(CombatHistory.CardPlayFinished))]
internal static class CombatHistoryCardPlayFinishedPatch
{
    private static void Postfix(CardPlay? cardPlay)
    {
        PatchSafety.Run(() =>
        {
            if (cardPlay?.Card?.Owner is not null)
            {
                OverlayStateWriter.AddCardPlayed();
            }
        });
    }
}

internal static class PatchSafety
{
    public static void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            try
            {
                OverlayStateWriter.PublishStatus("Overlay exporter ignored patch error: " + ex.GetType().Name);
            }
            catch
            {
            }
        }
    }
}
