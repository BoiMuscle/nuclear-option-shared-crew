using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NuclearOption.Networking;
using Steamworks;
using UnityEngine;

namespace SharedCrew
{
    internal static class GameAircraft
    {
        // Only set on the pilot's machine, and only for the lifetime of the accepted seat.
        private static Aircraft controlled;
        private static bool operatorInput;
        private static Vector3 aimDirection;
        private static float nextAimSync;
        private static bool restoreLinkedGuns;
        private static bool restoreTurretAuto;
        private static readonly FieldInfo GunsLinked = AccessTools.Field(typeof(WeaponManager), "gunsLinked");
        private static readonly MethodInfo SetTurretAuto = AccessTools.PropertySetter(typeof(CombatHUD), "turretAutoControl");

        internal static Aircraft LocalPilot()
        {
            Aircraft aircraft;
            return GameManager.GetLocalAircraft(out aircraft) && aircraft.LocalSim && Eligible(aircraft)
                ? aircraft : null;
        }

        internal static Aircraft Find(uint id)
        {
            Unit unit;
            return id != 0 && new PersistentID { Id = id }.TryGetUnit(out unit) ? unit as Aircraft : null;
        }

        internal static Pilot Seat(Aircraft aircraft)
        {
            if (!aircraft || aircraft.pilots == null) return null;
            // Stock aircraft identify the primary pilot at slot 0. Other crew can be
            // side by side, in tandem, or farther aft on the same airframe.
            for (int i = 1; i < aircraft.pilots.Length; ++i)
            {
                Pilot crew = aircraft.pilots[i];
                if (crew && !crew.dead && !crew.ejected) return crew;
            }
            return null;
        }

        internal static bool Eligible(Aircraft aircraft)
        {
            return aircraft && aircraft.persistentID.IsValid && !aircraft.disabled && !aircraft.HasEjected()
                && aircraft.Player && aircraft.weaponManager && Seat(aircraft)
                && aircraft.pilots[0] && !aircraft.pilots[0].dead && !aircraft.pilots[0].ejected;
        }

        internal static bool OwnedBy(Aircraft aircraft, ulong steamId)
        {
            return steamId != 0 && aircraft && aircraft.Player && aircraft.Player.SteamID == steamId;
        }

        internal static bool Friendly(Aircraft aircraft, ulong steamId)
        {
            Player player;
            return aircraft && steamId != 0 && UnitRegistry.playerLookupSteamId.TryGetValue(new CSteamID(steamId), out player)
                && player && player.HQ && player.HQ == aircraft.NetworkHQ;
        }

        internal static bool OperatorEligible(Aircraft aircraft, ulong steamId)
        {
            if (!Eligible(aircraft) || !Friendly(aircraft, steamId) || OwnedBy(aircraft, steamId)) return false;
            Player player = UnitRegistry.playerLookupSteamId[new CSteamID(steamId)];
            if (player.Aircraft || player.AircraftSpawnPending || player.PilotDismounted) return false;
            // Player.Aircraft is local runtime state. The aircraft's owner reference is
            // synchronized, so also check remote players who have already spawned.
            foreach (Aircraft other in UnitRegistry.allAircraft)
            {
                if (other && !other.disabled && !other.HasEjected() && OwnedBy(other, steamId)) return false;
            }
            return true;
        }

        internal static IEnumerable<Unit> Targets(Aircraft aircraft)
        {
            FactionHQ hq = aircraft ? aircraft.NetworkHQ : null;
            if (!hq || hq.trackingDatabase == null) yield break;
            foreach (TrackingInfo track in hq.trackingDatabase.Values)
            {
                Unit unit;
                if (track != null && track.TryGetUnit(out unit) && CanTarget(hq, unit)) yield return unit;
            }
        }

        private static bool CanTarget(FactionHQ hq, Unit unit)
        {
            return hq && unit && !unit.disabled && unit.persistentID.IsValid && unit.NetworkHQ
                && unit.NetworkHQ != hq && hq.IsTargetBeingTracked(unit);
        }

        internal static string TargetName(Aircraft aircraft, Unit unit)
        {
            if (!unit) return "No target";
            string label = string.IsNullOrEmpty(unit.unitName) ? "Contact" : unit.unitName;
            return label + " #" + unit.persistentID.Id;
        }

        internal static string WeaponName(Aircraft aircraft)
        {
            WeaponStation station = aircraft && aircraft.weaponManager ? aircraft.weaponManager.currentWeaponStation : null;
            if (station == null || !station.WeaponInfo) return "No weapon";
            return station.WeaponInfo.weaponName + " (" + station.GetAmmoReadout() + ")";
        }

        internal static void SetOperatorControl(Aircraft aircraft)
        {
            if (object.ReferenceEquals(controlled, aircraft)) return;
            Aircraft previous = controlled;
            controlled = null;
            CombatHUD hud = CombatHUD.i;
            if (previous && previous.weaponManager)
            {
                if (restoreLinkedGuns) previous.weaponManager.SetGunsLinked(true);
                if (restoreTurretAuto && hud && hud.aircraft == previous && !hud.turretAutoControl)
                    SetAutoMode(hud, true);
            }
            restoreTurretAuto = false;
            restoreLinkedGuns = false;
            controlled = aircraft;
            operatorInput = false;
            aimDirection = Vector3.zero;
            nextAimSync = 0;
            if (aircraft && aircraft.weaponManager)
            {
                ApplyWeaponModes();
            }
        }

        private static void ApplyWeaponModes()
        {
            if (!controlled || !controlled.weaponManager) return;
            WeaponManager weapons = controlled.weaponManager;
            // The game's linked-guns path skips all turrets, even if a turret is the
            // selected gun. Give the operator the selected station's normal trigger.
            if ((bool)GunsLinked.GetValue(weapons))
            {
                restoreLinkedGuns = true;
                weapons.SetGunsLinked(false);
            }
            CombatHUD hud = CombatHUD.i;
            if (!hud || hud.aircraft != controlled || !hud.turretAutoControl) return;
            restoreTurretAuto = true;
            SetAutoMode(hud, false);
        }

        private static void SetAutoMode(CombatHUD hud, bool enabled)
        {
            // The public toggle ignores an empty loadout. Set the same native flag and
            // notify its listeners so refitting on the ground preserves the handoff.
            SetTurretAuto.Invoke(hud, new object[] { enabled });
            CombatHUD.onSetTurretAuto.Invoke();
        }

        internal static bool BlocksPilot(Aircraft aircraft)
        {
            return !operatorInput && controlled && controlled == aircraft && !controlled.disabled;
        }

        internal static bool BlocksWeaponInput(WeaponManager manager)
        {
            return !operatorInput && controlled && controlled.weaponManager == manager;
        }

        private static bool CanOperate(Aircraft aircraft)
        {
            if (!controlled || controlled != aircraft || aircraft != LocalPilot()
                || aircraft.weaponManager.currentWeaponStation == null) return false;
            // SetAircraft also runs after some HUD transitions and resets turret auto.
            CombatHUD hud = CombatHUD.i;
            if (hud && hud.aircraft == aircraft && hud.turretAutoControl)
            {
                restoreTurretAuto = true;
                SetAutoMode(hud, false);
            }
            return true;
        }

        internal static bool SelectTarget(Aircraft aircraft, uint id)
        {
            if (!CanOperate(aircraft)) return false;
            Unit target = null;
            if (id != 0 && (!new PersistentID { Id = id }.TryGetUnit(out target) || !CanTarget(aircraft.NetworkHQ, target)))
                return false;

            CombatHUD hud = CombatHUD.i;
            if (!hud || hud.aircraft != aircraft) return false;
            operatorInput = true;
            try
            {
                // Using the HUD entry points also maintains the pilot's HUD and map markers.
                hud.DeselectAll(false);
                if (target) hud.SelectUnit(target);
                return true;
            }
            finally { operatorInput = false; }
        }

        internal static void CycleWeapon(Aircraft aircraft, int direction)
        {
            if (!CanOperate(aircraft) || direction == 0 || !CombatHUD.i || CombatHUD.i.aircraft != aircraft) return;
            operatorInput = true;
            try
            {
                if (direction > 0) aircraft.pilots[0].NextWeapon();
                else aircraft.pilots[0].PreviousWeapon();
            }
            finally { operatorInput = false; }
        }

        internal static void Fire(Aircraft aircraft)
        {
            if (!CanOperate(aircraft) || !aircraft.cockpit) return;
            operatorInput = true;
            try { aircraft.pilots[0].Fire(); }
            finally { operatorInput = false; }
        }

        internal static void Aim(Aircraft aircraft, Vector3 worldDirection)
        {
            if (!CanOperate(aircraft)) return;
            float magnitude = worldDirection.sqrMagnitude;
            if (!(magnitude > 0.0001f && magnitude < float.MaxValue)) return;
            aimDirection = worldDirection.normalized;
            WeaponStation station = aircraft.weaponManager.currentWeaponStation;
            if (!station.HasTurret()) return;
            foreach (Turret turret in station.Turrets)
            {
                if (turret) turret.SetVector(aimDirection);
            }
            // In cockpit view the native turret update already replicates the manual
            // vector. Supply that same update while the pilot uses other camera views.
            CameraStateManager cameras = CameraStateManager.i;
            if (cameras && cameras.currentState == cameras.cockpitState) return;
            if (Time.unscaledTime < nextAimSync) return;
            nextAimSync = Time.unscaledTime + 0.2f;
            aircraft.SetTurretVector(station.Number, aimDirection);
        }

        internal static void SubstituteAim(Turret turret, ref Vector3 direction)
        {
            if (!controlled || controlled.disabled || aimDirection == Vector3.zero || !controlled.weaponManager) return;
            WeaponStation station = controlled.weaponManager.currentWeaponStation;
            if (station != null && station.Turrets != null && station.Turrets.Contains(turret)) direction = aimDirection;
        }

        internal static void SubstituteNetworkAim(Aircraft aircraft, byte stationNumber, ref Vector3 direction)
        {
            if (!controlled || aircraft != controlled || aimDirection == Vector3.zero || !aircraft.weaponManager) return;
            WeaponStation station = aircraft.weaponManager.currentWeaponStation;
            if (station != null && station.Number == stationNumber && station.HasTurret()) direction = aimDirection;
        }
    }
}
