using System;
using System.Collections.Generic;
using NuclearOption.Networking;
using Steamworks;
using UnityEngine;

public enum CursorFlags { GameMenu = 1, Map = 2, SelectionMenu = 4, Dialogue = 8, Chat = 32, Loading = 64 }
public enum GameState { Multiplayer = 2 }
public class CursorManager
{
    public static CursorFlags GetFlags() => throw null;
    public static void SetFlag(CursorFlags flag, bool enabled) => throw null;
}
public class SceneSingleton<T> : MonoBehaviour { public static T i; }
public class GameManager
{
    public static Rewired.Player playerInput;
    public static GameState gameState => throw null;
    public static bool GetLocalPlayer<T>(out T localPlayer) => throw null;
    public static bool GetLocalAircraft(out Aircraft aircraft) => throw null;
}
public class SteamManager : MonoBehaviour { public static bool ClientInitialized => throw null; }
public class UnitRegistry
{
    public static readonly List<Aircraft> allAircraft;
    public static readonly Dictionary<CSteamID, Player> playerLookupSteamId;
}
public struct PersistentID
{
    public uint Id;
    public bool IsValid => throw null;
    public bool TryGetUnit(out Unit unit) => throw null;
}
public struct GlobalPosition { public static Vector3 operator -(GlobalPosition left, GlobalPosition right) => throw null; }
public static class GlobalPositionExtensions
{
    public static Vector3 ToLocalPosition(this GlobalPosition position) => throw null;
}
public class Unit : MonoBehaviour
{
    public PersistentID persistentID;
    public bool disabled;
    public string unitName;
    public Transform cockpitViewPoint;
    public FactionHQ NetworkHQ => throw null;
    public bool LocalSim => throw null;
}
public class PilotDismounted : Unit {}
public class UnitPart : MonoBehaviour {}
public class UnitDefinition : ScriptableObject { public string unitName; }
public class AircraftDefinition : UnitDefinition {}
public class Aircraft : Unit
{
    public Pilot[] pilots;
    public UnitPart cockpit;
    public WeaponManager weaponManager;
    public AircraftDefinition definition => throw null;
    public Player Player => throw null;
    public bool HasEjected() => throw null;
    public void SetTurretVector(byte station, Vector3 direction) => throw null;
}
public class Pilot : MonoBehaviour
{
    public bool dead, ejected;
    public void TogglePilotVisibility(bool visible) => throw null;
    public void NextWeapon() => throw null;
    public void PreviousWeapon() => throw null;
    public void Fire() => throw null;
}
public class FactionHQ : MonoBehaviour
{
    public Dictionary<PersistentID, TrackingInfo> trackingDatabase;
    public bool TryGetKnownPosition(Unit unit, out GlobalPosition position) => throw null;
    public bool IsTargetBeingTracked(Unit unit) => throw null;
}
public class TrackingInfo { public bool TryGetUnit(out Unit unit) => throw null; }
public class WeaponInfo : ScriptableObject { public string weaponName; }
public class WeaponManager : MonoBehaviour
{
    public WeaponStation currentWeaponStation;
    public List<Unit> GetTargetList() => throw null;
    public void SetGunsLinked(bool linked) => throw null;
}
public class WeaponStation
{
    public WeaponInfo WeaponInfo;
    public byte Number;
    public List<Turret> Turrets;
    public string GetAmmoReadout() => throw null;
    public bool HasTurret() => throw null;
}
public class Turret : MonoBehaviour { public void SetVector(Vector3 direction) => throw null; }
public class CombatHUD : SceneSingleton<CombatHUD>
{
    public Aircraft aircraft;
    public bool turretAutoControl => throw null;
    public static readonly NuclearOption.SafeEvent onSetTurretAuto;
    public void DeselectAll(bool withAudio = false) => throw null;
    public void SelectUnit(Unit unit) => throw null;
}
public class DynamicMap : SceneSingleton<DynamicMap>
{
    public static bool mapMaximized => throw null;
    public void Maximize() => throw null;
    public void Minimize() => throw null;
}
public class CameraBaseState {}
public class CameraCockpitState : CameraBaseState {}
public class CameraFreeState : CameraBaseState {}
public class CameraChaseState : CameraBaseState {}
public class CameraTVState : CameraBaseState {}
public class CameraRelativeState : CameraBaseState {}
public class CameraStateManager : SceneSingleton<CameraStateManager>
{
    public Camera mainCamera;
    public Unit followingUnit;
    public Transform cameraPivot;
    public CameraCockpitState cockpitState;
    public CameraFreeState freeState;
    public CameraChaseState chaseState;
    public CameraTVState TVState;
    public CameraRelativeState relativeState;
    public CameraBaseState currentState => throw null;
    public void GetCameraPosition(out GlobalPosition position, out Quaternion rotation) => throw null;
    public void SetCameraPosition(GlobalPosition position, Quaternion rotation) => throw null;
    public void SetFollowingUnit(Unit unit) => throw null;
    public void SwitchState(CameraBaseState state) => throw null;
}
public class RadialMenuAction : ScriptableObject
{
    public enum ActionType { SelectWeapon = 9 }
    public ActionType GetActionType() => throw null;
}
public class TargetListSelector : SceneSingleton<TargetListSelector> {}
public class TargetListSelector_UnitItem : MonoBehaviour {}
namespace NuclearOption
{
    public class SafeEvent { public void Invoke() => throw null; }
}
namespace NuclearOption.Networking
{
    public enum PlayerNameContext { Other = 1 }
    public class BasePlayer : MonoBehaviour { public ulong SteamID => throw null; }
    public class Player : BasePlayer
    {
        public FactionHQ HQ => throw null;
        public Aircraft Aircraft => throw null;
        public bool AircraftSpawnPending => throw null;
        public PilotDismounted PilotDismounted => throw null;
        public string GetDisplayName(PlayerNameContext context) => throw null;
    }
}
