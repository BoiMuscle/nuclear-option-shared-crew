using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SharedCrew
{
    // The normal game paths still handle firing, ammo, station state, and replication.
    // These small input gates are active only on the pilot of an occupied aircraft.
    [HarmonyPatch]
    internal static class PilotWeaponInput
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WeaponManager), "Fire");
            yield return AccessTools.Method(typeof(WeaponManager), "FireGuns");
            yield return AccessTools.Method(typeof(WeaponManager), "NextWeaponStation");
            yield return AccessTools.Method(typeof(WeaponManager), "PreviousWeaponStation");
            yield return AccessTools.Method(typeof(WeaponManager), "ToggleGunsLinked");
        }

        static bool Prefix(WeaponManager __instance)
        {
            return !GameAircraft.BlocksWeaponInput(__instance);
        }
    }

    [HarmonyPatch(typeof(RadialMenuAction), "TriggerAction")]
    internal static class PilotWeaponWheel
    {
        static bool Prefix(RadialMenuAction __instance, Aircraft __0)
        {
            return __instance.GetActionType() != RadialMenuAction.ActionType.SelectWeapon || !GameAircraft.BlocksPilot(__0);
        }
    }

    [HarmonyPatch]
    internal static class PilotTargetInput
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CombatHUD), "TargetSelect");
            yield return AccessTools.Method(typeof(CombatHUD), "SelectUnit");
            yield return AccessTools.Method(typeof(CombatHUD), "DeselectLast");
            yield return AccessTools.Method(typeof(CombatHUD), "ToggleAutoControl");
        }

        static bool Prefix(CombatHUD __instance)
        {
            return !GameAircraft.BlocksPilot(__instance.aircraft);
        }
    }

    [HarmonyPatch(typeof(CombatHUD), "DeselectAll")]
    internal static class PilotClearInput
    {
        static bool Prefix(CombatHUD __instance, bool __0)
        {
            // A silent clear is also used during aircraft teardown. UI button presses
            // that request a silent clear are gated at the controls below.
            return !__0 || !GameAircraft.BlocksPilot(__instance.aircraft);
        }
    }

    [HarmonyPatch]
    internal static class PilotTargetListButtons
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(TargetListSelector), "DeselectAll");
            yield return AccessTools.Method(typeof(TargetListSelector_UnitItem), "ToggleSelect");
        }

        static bool Prefix()
        {
            return !CombatHUD.i || !GameAircraft.BlocksPilot(CombatHUD.i.aircraft);
        }
    }

    // Detour the full mechanical aiming method rather than the tiny SetVector setter,
    // which Mono may inline when reading the pilot's camera in FixedUpdate.
    [HarmonyPatch(typeof(Turret), "AimTurret", new[] { typeof(Vector3) })]
    internal static class CrewTurretAim
    {
        static void Prefix(Turret __instance, ref Vector3 __0)
        {
            GameAircraft.SubstituteAim(__instance, ref __0);
        }
    }

    [HarmonyPatch(typeof(Aircraft), "SetTurretVector")]
    internal static class CrewReplicatedAim
    {
        static void Prefix(Aircraft __instance, byte __0, ref Vector3 __1)
        {
            GameAircraft.SubstituteNetworkAim(__instance, __0, ref __1);
        }
    }
}
