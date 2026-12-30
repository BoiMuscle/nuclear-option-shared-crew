using System;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using NuclearOption.Networking;
using NuclearOption.Networking.Lobbies;
using NuclearOption.SavedMission;
using NuclearOption.UI;
using Steamworks;
using UnityEngine;
using UnityEngine.SceneManagement;

// Installed only in the disposable test copy. All player and aircraft ownership
// is assigned by the game's single-player mission loader and faction menu.
[BepInPlugin("sharedcrew.tests.mission", "Shared Crew mission driver", "1.0.0")]
public sealed class MissionDriver : BaseUnityPlugin
{
    string root, report, requested, faction;
    bool open, started, joined, gotAircraft, failed, privateHost, hostVerified;
    float next, nextInfo;
    void Awake()
    {
        root = Directory.GetParent(Application.dataPath).FullName;
        report = Path.Combine(root, "SharedCrew.MissionReport.txt");
        if (!File.Exists(Path.Combine(root, "SharedCrew.LiveTest"))) { enabled = false; return; }
        requested = File.Exists(Path.Combine(root, "SharedCrew.Aircraft.txt"))
            ? File.ReadAllText(Path.Combine(root, "SharedCrew.Aircraft.txt")).Trim() : "Cricket";
        privateHost = File.Exists(Path.Combine(root, "SharedCrew.PrivateHostTest"));
        Application.runInBackground = true;
        Application.targetFrameRate = 40;
        Write("game " + Application.version + " save " + Application.persistentDataPath + " requested " + requested);
    }
    void Write(string text)
    {
        File.AppendAllText(report, Time.realtimeSinceStartup.ToString("0.0") + " " + text + Environment.NewLine);
    }
    void Update()
    {
        if (Time.realtimeSinceStartup < next) return;
        next = Time.realtimeSinceStartup + .5f;
        if (File.Exists(Path.Combine(root, "SharedCrew.StopTest")))
        {
            if (privateHost && SteamLobby.instance) SteamLobby.instance.LeaveLobby();
            Application.Quit();
            return;
        }
        if (failed) return;
        try { Step(); }
        catch (Exception e) { Write("DRIVER FAIL " + e); failed = true; }
    }
    void Step()
    {
        var scene = SceneManager.GetActiveScene().name;
        bool log = Time.realtimeSinceStartup >= nextInfo;
        if (log)
        {
            Write("scene " + scene + " menu=" + MainMenu.State + " state=" + GameManager.gameState);
            nextInfo = Time.realtimeSinceStartup + 5;
        }
        if (!open)
        {
            var menu = FindFirstObjectByType<MainMenu>();
            if (!menu || Time.realtimeSinceStartup < 3 || BootHandler.IsBooting ||
                MainMenu.State != MainMenu.LoadingState.Loaded || !GameManager.eventSystem) return;
            open = true;
            menu.SelectMissions();
            Write("opened stock missions menu");
            return;
        }
        if (!started)
        {
            var menu = FindFirstObjectByType<SinglePlayerMenu>();
            if (!menu || !MissionPicker.i || !Encyclopedia.i) return;
            Mission chosen = ChooseMission();
            started = true;
            if (privateHost) { StartPrivateHost(chosen); return; }
            typeof(SinglePlayerMenu).GetMethod("StartMission", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(menu, new object[] { chosen });
            Write("requested stock offline mission");
            return;
        }
        Player local;
        if (!GameManager.GetLocalPlayer(out local)) return;
        if (!local.HQ && !joined && LeaderboardMenu.i && GameplayUI.i && DynamicMap.i && CameraStateManager.i)
        {
            var hq = FactionRegistry.HqFromName(faction);
            if (hq && !hq.preventJoin)
            {
                LeaderboardMenu.i.JoinFactionCallback(hq);
                joined = true;
                Write("joined mission faction " + faction);
            }
        }
        Aircraft plane;
        if (GameManager.GetLocalAircraft(out plane) && plane && !gotAircraft)
        {
            gotAircraft = true;
            Write("stock mission assigned local " + plane.definition.unitName + " seats=" + plane.pilots.Length);
        }
        if (privateHost && !hostVerified && local.HQ && GameManager.gameState == GameState.Multiplayer)
        {
            var mod = Chainloader.PluginInfos["nuclearoption.sharedcrew"].Instance;
            var transport = mod.GetType().GetField("transport", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(mod);
            var type = transport.GetType();
            var id = (ulong)type.GetProperty("LocalId").GetValue(transport, null);
            var lobby = (ulong)type.GetProperty("LobbyId").GetValue(transport, null);
            bool inRoster = id != 0 && (bool)type.GetMethod("IsMember").Invoke(transport, new object[] { id });
            if (lobby == 0 || !inRoster || id != SteamUser.GetSteamID().m_SteamID) return;
            hostVerified = true;
            File.WriteAllText(Path.Combine(root, "SharedCrew.PrivateHostReport.txt"),
                "Stock private Steam listen host, one local player, zero remote slots.\n" +
                "GameState.Multiplayer. Local game player joined a faction.\n" +
                "Production transport returned a nonzero lobby generation and the local Steam client identity.\n" +
                "Production IsMember accepted the local roster entry.\nRESULT PASS\n");
        }
    }
    async void StartPrivateHost(Mission mission)
    {
        try
        {
            if (!SteamManager.ClientInitialized || !SteamLobby.instance)
                throw new InvalidOperationException("The stock Steam lobby service is unavailable.");
            MissionManager.SetMission(mission, false);
            // Same operations as the game's create-lobby menu. A one-member
            // invite-only lobby leaves no space for another user to join.
            var lobby = await SteamLobby.instance.HostLobby(1, ELobbyType.k_ELobbyTypePrivate);
            if (!lobby.HasValue || !lobby.Value.IsValid)
                throw new InvalidOperationException("Steam did not create the private test lobby.");
            Write("created one-member private Steam lobby");
            var options = new HostOptions(SocketType.Steam, GameState.Multiplayer, mission.MapKey) {
                MaxConnections = 0, Password = Guid.NewGuid().ToString("N")
            };
            await NetworkManagerNuclearOption.i.StartHostAsync(options);
            Write("stock Steam listen host started");
        }
        catch (Exception e)
        {
            failed = true;
            Write("DRIVER FAIL " + e);
            File.WriteAllText(Path.Combine(root, "SharedCrew.PrivateHostReport.txt"), "RESULT FAIL " + e.Message);
        }
    }
    Mission ChooseMission()
    {
        var definition = Encyclopedia.i.aircraft.FirstOrDefault(x => x && (
            x.unitName.IndexOf(requested, StringComparison.OrdinalIgnoreCase) >= 0 ||
            string.Equals(x.jsonKey, requested, StringComparison.OrdinalIgnoreCase)));
        if (!definition) throw new InvalidOperationException("Unknown test aircraft " + requested);
        var key = MissionGroup.Default.GetMissions().First(x => x.Name.Contains("Heartland"));
        Mission mission; string error;
        if (!key.TryLoad(out mission, out error)) throw new InvalidOperationException(error);
        faction = mission.factions.First(x => !x.preventJoin &&
            !x.factionName.ToLowerInvariant().Contains("neutral")).factionName;
        foreach (var existing in mission.aircraft) existing.playerControlled = false;
        var loadouts = definition.aircraftParameters.StandardLoadouts
            .Where(x => x != null && !x.disabled && x.loadout != null)
            .Select(x => x.loadout)
            .Concat(new[] { definition.aircraftParameters.DefaultPlayerLoadout });
        var selected = loadouts.Where(x => x != null).OrderByDescending(x =>
            x.mounts.Sum(m => BenchScore(m.WeaponMount))).First();
        var load = new SavedLoadout { Selected = selected.mounts.Select(SavedMount.FromMount).ToList() };
        var stations = definition.unitPrefab.GetComponent<Aircraft>().weaponManager.hardpointSets;
        if (!selected.mounts.Any(x => BenchScore(x.WeaponMount) > 100))
        {
            var suitable = stations.SelectMany((set, i) => set.weaponOptions.Where(m => BenchScore(m) > 100)
                .Select(m => new { Mount = m, Index = i })).OrderByDescending(x => BenchScore(x.Mount)).FirstOrDefault();
            if (suitable != null)
            {
                load.Selected = stations.Select((set, i) => SavedMount.FromWeaponMount(
                    i == suitable.Index ? suitable.Mount : null)).ToList();
                Write("test fit uses compatible mount " + suitable.Mount.jsonKey);
            }
            else Write("stock-compatible station choices " + string.Join(",",
                stations.SelectMany(x => x.weaponOptions).Where(x => x).Select(x => x.jsonKey).Distinct().ToArray()));
        }
        bool spectator = File.Exists(Path.Combine(root, "SharedCrew.SpectatorTest"));
        var plane = new SavedAircraft("SharedCrewTestPlane") {
            type = definition.jsonKey, faction = faction, playerControlled = !spectator,
            playerControlledPriority = 1, globalPosition = new GlobalPosition(0, 3200, 0),
            startingSpeed = Mathf.Clamp(definition.aircraftInfo.maxSpeed * 0.5f, 55f, 190f),
            savedLoadout = load
        };
        string speedFile = Path.Combine(root, "SharedCrew.StartSpeedMps.txt");
        if (File.Exists(speedFile))
        {
            int speed;
            if (!int.TryParse(File.ReadAllText(speedFile), out speed) || speed < 0 || speed > 190)
                throw new InvalidDataException("Invalid fixture starting speed.");
            plane.startingSpeed = speed;
            Write("mission starting speed " + speed + " m/s");
        }
        mission.aircraft.Add(plane);
        Write("local Free Flight fixture " + definition.unitName + " faction=" + faction +
            " spectator=" + spectator + " stock preset=" +
            string.Join(",", selected.mounts.Where(m => m.WeaponMount).Select(m => m.WeaponMount.jsonKey).ToArray()));
        return mission;
    }
    static int BenchScore(WeaponMount mount)
    {
        if (!mount || !mount.info) return 0;
        var info = mount.info;
        if (info.nuclear || info.cargo || info.energy || info.sling || info.jato || info.jammer || info.troops)
            return 0;
        if (info.missile || info.laserGuided || info.glideBomb) return 1;
        return (info.gun ? 1000 : 120) + Math.Min(50, mount.ammo);
    }
}
