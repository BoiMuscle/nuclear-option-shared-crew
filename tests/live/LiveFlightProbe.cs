using System;
using System.Collections;
using System.IO;
using System.Reflection;
using BepInEx;
using SharedCrew;
using UnityEngine;

namespace SharedCrewLiveTests
{
    // Test assembly only. Install alongside the production DLL in a disposable
    // game copy and place an empty SharedCrew.LiveTest file beside the executable.
    [BepInPlugin("nuclearoption.sharedcrew.liveprobe", "Shared Crew Flight Test", "0.1.0")]
    [BepInDependency("nuclearoption.sharedcrew")]
    public sealed class LiveFlightProbe : BaseUnityPlugin
    {
        private const BindingFlags Api = BindingFlags.Static | BindingFlags.Instance |
            BindingFlags.Public | BindingFlags.NonPublic;
        private Type adapter, viewType;
        private object view;
        private string report;
        private bool running, done;
        private int failures, firingCalls;
        private float foundAt;
        private Aircraft observed;
        private WeaponStation originalStation;
        private bool originalGunsLinked, settingsCaptured;
        private SharedCrewPlugin plugin;
        private object packet, lease;
        private Type packetType;
        private bool privateWireFlight;
        private string privateHostReport;

        private bool TestMissionReady()
        {
            if (GameManager.gameState == GameState.SinglePlayer) return true;
            // The companion mission driver writes its report only after the private
            // one-member host starts and the shipping transport recognizes its owner.
            return privateWireFlight && GameManager.gameState == GameState.Multiplayer &&
                UnitRegistry.playerLookupSteamId.Count == 1 && File.Exists(privateHostReport) &&
                File.ReadAllText(privateHostReport).TrimEnd().EndsWith("RESULT PASS", StringComparison.Ordinal);
        }
        private FlightWire wire;

        private void Awake()
        {
            if (!File.Exists(Path.Combine(Paths.GameRootPath, "SharedCrew.LiveTest")) ||
                File.Exists(Path.Combine(Paths.GameRootPath, "SharedCrew.SpectatorTest")))
            {
                enabled = false;
                return;
            }
            report = Path.Combine(Paths.GameRootPath, "SharedCrew.LiveReport.txt");
            privateWireFlight = File.Exists(Path.Combine(Paths.GameRootPath, "SharedCrew.PrivateHostTest")) &&
                File.Exists(Path.Combine(Paths.GameRootPath, "SharedCrew.WireTest"));
            privateHostReport = Path.Combine(Paths.GameRootPath, "SharedCrew.PrivateHostReport.txt");
            File.WriteAllText(report, "");
            var builtMod = typeof(SharedCrewPlugin).Assembly;
            adapter = builtMod.GetType("SharedCrew.GameAircraft", true);
            viewType = builtMod.GetType("SharedCrew.OperatorView", true);
            packetType = builtMod.GetType("SharedCrew.CrewPacket", true);
            Write(privateWireFlight ? "Waiting for a verified private Steam host with one player."
                : "Waiting for a locally flown multi-seat aircraft in a single-player mission.");
        }

        private void Update()
        {
            if (running || done || !TestMissionReady()) return;
            Aircraft plane;
            if (!GameManager.GetLocalAircraft(out plane) || !plane || !plane.Player ||
                plane.pilots == null || plane.pilots.Length < 2 || !plane.weaponManager) return;
            if (observed != plane)
            {
                observed = plane;
                foundAt = Time.realtimeSinceStartup;
                Write("Live aircraft " + plane.name + " id=" + plane.persistentID.Id);
            }
            if (Time.realtimeSinceStartup - foundAt < 1.2f || !CameraStateManager.i ||
                !CameraStateManager.i.mainCamera || !CombatHUD.i || CombatHUD.i.aircraft != plane) return;
            running = true;
            StartCoroutine(Guard(Run(plane)));
        }

        private IEnumerator Guard(IEnumerator test)
        {
            while (true)
            {
                bool next = false;
                try { next = test.MoveNext(); }
                catch (Exception e) { Check(false, "test raised " + e.GetBaseException()); }
                if (!next) break;
                yield return test.Current;
            }
            try
            {
                if (view != null) InvokeView("Detach");
                if (plugin) PilotCall("End", "", false);
                if (observed && observed.weaponManager)
                {
                    observed.weaponManager.OnStationFiring -= OnFiring;
                    if (originalStation != null) observed.weaponManager.SetActiveStation(originalStation.Number);
                    if (settingsCaptured) observed.weaponManager.SetGunsLinked(originalGunsLinked);
                }
            }
            catch (Exception e) { Check(false, "cleanup " + e.GetBaseException()); }
            finally
            {
                if (wire != null)
                {
                    wire.Dispose();
                    Write("Valve UDP loopback input packets=" + wire.Count);
                }
            }
            Write(failures == 0 ? "RESULT PASS" : "RESULT FAIL count=" + failures);
            running = false;
            done = true;
        }

        private IEnumerator Run(Aircraft plane)
        {
            var camera = CameraStateManager.i;
            var seat = (Pilot)Call("Seat", plane);
            Check((Aircraft)Call("LocalPilot") == plane && seat && plane.LocalSim, "local flight authority and second crew member");
            originalStation = plane.weaponManager.currentWeaponStation;
            originalGunsLinked = (bool)typeof(WeaponManager).GetField("gunsLinked", Api).GetValue(plane.weaponManager);
            settingsCaptured = true;
            var nativeEye = plane.cockpitViewPoint;
            view = Activator.CreateInstance(viewType, true);
            bool attached = (bool)InvokeView("Attach", plane);
            Check(attached && (bool)viewType.GetProperty("InSeat", Api).GetValue(view, null),
                "entered native cockpit camera following the assigned aircraft");
            for (int i = 0; i < 8; ++i) yield return null;
            if (attached)
            {
                Vector3 expected = seat.transform.TransformPoint(plane.pilots[0].transform.InverseTransformPoint(nativeEye.position));
                float anchorError = Vector3.Distance(expected, plane.cockpitViewPoint.position);
                float distanceToCrew = Vector3.Distance(plane.cockpitViewPoint.position, camera.mainCamera.transform.position);
                float distanceToPilot = Vector3.Distance(nativeEye.position, camera.mainCamera.transform.position);
                Check(anchorError < 0.05f && distanceToCrew < distanceToPilot && distanceToCrew < 1.25f,
                    string.Format("cockpit eye error {0:F3} m, rendered camera to crew {1:F3} m, to pilot {2:F3} m",
                        anchorError, distanceToCrew, distanceToPilot));
                if (File.Exists(Path.Combine(Paths.GameRootPath, "SharedCrew.LiveCapture")) &&
                    SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                {
                    yield return CaptureCamera(camera.mainCamera);
                }
            }
            InvokeView("Detach");
            view = null;
            for (int i = 0; i < 6; ++i) yield return null;
            Check(plane.cockpitViewPoint == nativeEye && camera.followingUnit == plane &&
                camera.currentState == camera.cockpitState && camera.cameraPivot.IsChildOf(nativeEye),
                "detach restored live local cockpit eye and camera hierarchy");
            if (!TestMissionReady() || !plane || plane.disabled)
                throw new InvalidOperationException("Flight ended during the camera check.");

            WeaponStation station = ChooseStation(plane);
            if (station == null)
            {
                Check(false, "no conventional weapon with at least two rounds available under stock weapon safety");
                yield break;
            }
            plane.weaponManager.SetActiveStation(station.Number);
            // In an offline mission the update loop intentionally skips networking.
            // Supply a local decoded input to the shipping handler, and advance its
            // normal held-trigger pump without constructing or impersonating a peer.
            plugin = (SharedCrewPlugin)BepInEx.Bootstrap.Chainloader.PluginInfos["nuclearoption.sharedcrew"].Instance;
            typeof(SharedCrewPlugin).GetField("craft", Api).SetValue(plugin, plane);
            packet = Activator.CreateInstance(packetType, true);
            wire = FlightWire.TryOpen(plane.persistentID.Id);
            lease = typeof(SharedCrewPlugin).GetField("trigger", Api).GetValue(plugin);
            SubmitInput(false);
            Check((bool)Call("BlocksPilot", plane), "assigned weapon input to operator");
            if (plane.weaponStations.Count > 1)
            {
                plane.pilots[0].NextWeapon();
                Check(plane.weaponManager.currentWeaponStation == station, "pilot station switch blocked");
                Call("CycleWeapon", plane, 1);
                bool switched = plane.weaponManager.currentWeaponStation != station;
                if (switched) Call("CycleWeapon", plane, -1);
                Check(switched && plane.weaponManager.currentWeaponStation == station,
                    "operator cycled to another station and back");
                plane.weaponManager.SetActiveStation(station.Number);
            }
            var tracks = (System.Collections.Generic.IEnumerable<Unit>)Call("Targets", plane);
            Unit contact = null;
            foreach (Unit unit in tracks) { contact = unit; break; }
            if (contact)
            {
                bool selected = (bool)Call("SelectTarget", plane, contact.persistentID.Id);
                Check(selected && plane.weaponManager.GetTargetList().Contains(contact), "stock contact selection");
                Check((bool)Call("SelectTarget", plane, (uint)0) && plane.weaponManager.GetTargetList().Count == 0,
                    "stock selection cleared");
                if (station.WeaponInfo.missile) Call("SelectTarget", plane, contact.persistentID.Id);
            }
            else Write("No hostile tracks available for the optional contact check.");

            if (station.HasTurret() && station.Turrets.Count > 0 && station.Turrets[0])
            {
                // Compare directions in the airframe's coordinates, so a turning
                // or banking aircraft cannot make a stationary turret pass.
                var turret = station.Turrets[0];
                Vector3 start = LocalBarrel(plane, turret);
                var left = Quaternion.AngleAxis(-12, Vector3.up) * start;
                var right = Quaternion.AngleAxis(12, Vector3.up) * start;
                Vector3 leftResult = start;
                for (int sweep = 0; sweep < 2; ++sweep)
                {
                    float settle = Time.realtimeSinceStartup + 0.8f;
                    do
                    {
                        SubmitAim(plane.transform.TransformDirection(sweep == 0 ? left : right));
                        yield return null;
                    }
                    while (Time.realtimeSinceStartup < settle);
                    if (sweep == 0) leftResult = LocalBarrel(plane, turret);
                }
                var result = LocalBarrel(plane, turret);
                float movement = Vector3.Angle(leftResult, result);
                float improvement = Vector3.Angle(leftResult, right) - Vector3.Angle(result, right);
                Check(movement > 2 && improvement > 1, string.Format("native turret slewed {0:F1} deg across aim commands, " +
                    "closing {1:F1} deg toward the second command", movement, improvement));
                packetType.GetField("Aiming", Api).SetValue(packet, false);
            }

            plane.weaponManager.OnStationFiring += OnFiring;
            int before = station.GetAmmoTotal();
            for (int i = 0; i < 6; ++i) { plane.pilots[0].Fire(); yield return null; }
            Check(station.GetAmmoTotal() == before && firingCalls == 0,
                "pilot trigger blocked while assigned; rounds=" + before + " accepted inputs=" + firingCalls);
            float deadline = Time.realtimeSinceStartup + 6;
            while (station.GetAmmoTotal() == before && Time.realtimeSinceStartup < deadline)
            {
                SubmitInput(true);
                if (IsPressed()) PilotCall("FireOnceThisFrame");
                yield return null;
            }
            int afterOperator = station.GetAmmoTotal();
            SubmitInput(false);
            Check(!IsPressed(), "operator trigger-up reached shipping input handler and cleared the lease");
            Check(afterOperator < before && firingCalls > 0, "operator trigger on " + station.WeaponInfo.weaponName +
                " consumed stock ammunition " + before + " -> " + afterOperator + "; accepted inputs=" + firingCalls +
                ", safety=" + station.SafetyIsOn(plane) + ", ready=" + station.Ready());

            // Allow any native gun burst already in progress to finish, then check
            // the stock station again after a second without operator input.
            yield return new WaitForSecondsRealtime(0.8f);
            int atRest = station.GetAmmoTotal();
            int atRestInputs = firingCalls;
            yield return new WaitForSecondsRealtime(1.0f);
            Check(station.GetAmmoTotal() == atRest && firingCalls == atRestInputs,
                "released operator trigger left ammunition stable at " + atRest);
            if (wire != null && station.WeaponInfo.gun && atRest > 50)
            {
                // Deliver one final button-down over the socket and then stop all
                // input heartbeats. Continue pumping the exact production gate.
                int beforeLoss = station.GetAmmoTotal();
                float lastSend = Time.realtimeSinceStartup;
                SubmitInput(true);
                while (IsPressed() && Time.realtimeSinceStartup - lastSend < 1.5f)
                {
                    PilotCall("FireOnceThisFrame");
                    yield return null;
                }
                float observedMs = (Time.realtimeSinceStartup - lastSend) * 1000;
                Check(!IsPressed() && station.GetAmmoTotal() < beforeLoss,
                    string.Format("missing operator heartbeat expired the live firing lease after {0:F0} ms; " +
                        "stock ammunition {1} -> {2}", observedMs, beforeLoss, station.GetAmmoTotal()));
                yield return new WaitForSecondsRealtime(0.8f);
                atRest = station.GetAmmoTotal();
                atRestInputs = firingCalls;
                float quietEnd = Time.realtimeSinceStartup + 1f;
                while (Time.realtimeSinceStartup < quietEnd)
                {
                    if (IsPressed()) PilotCall("FireOnceThisFrame");
                    yield return null;
                }
                Check(station.GetAmmoTotal() == atRest && firingCalls == atRestInputs,
                    "after heartbeat loss the native gun remained idle at " + atRest + " rounds");
            }
            PilotCall("End", "", false);
            Check(!(bool)Call("BlocksPilot", plane), "released weapon control to pilot");
            // Linked-guns mode intentionally omits turrets in the base game. For
            // this stock pilot shot, select the same station in unlinked mode.
            plane.weaponManager.SetGunsLinked(false);
            deadline = Time.realtimeSinceStartup + 6;
            while (station.GetAmmoTotal() == atRest && Time.realtimeSinceStartup < deadline)
            {
                plane.pilots[0].Fire();
                yield return null;
            }
            int afterPilot = station.GetAmmoTotal();
            Check(afterPilot < atRest && firingCalls > atRestInputs, "returned pilot trigger consumed stock ammunition " +
                atRest + " -> " + afterPilot);
        }

        private WeaponStation ChooseStation(Aircraft plane)
        {
            WeaponStation best = null;
            int bestPriority = -1;
            foreach (var station in plane.weaponStations)
            {
                if (station == null || !station.WeaponInfo) continue;
                var info = station.WeaponInfo;
                int count = station.GetAmmoTotal();
                Write("Station " + station.Number + " " + info.weaponName + " rounds=" + count +
                    " safety=" + station.SafetyIsOn(plane) + " ready=" + station.Ready());
                if (count < 2 || station.SafetyIsOn(plane) || info.nuclear || info.cargo ||
                    info.energy || info.sling || info.jato || info.jammer || info.troops) continue;
                int priority = info.gun ? 2 : info.missile ? 0 : 1;
                if (priority > bestPriority || (priority == bestPriority && count > best.GetAmmoTotal()))
                {
                    best = station;
                    bestPriority = priority;
                }
            }
            return best;
        }

        private void OnFiring() { firingCalls++; }
        private static Vector3 LocalBarrel(Aircraft plane, Turret turret)
        {
            return plane.transform.InverseTransformDirection((turret.GetDirection() - turret.transform.position).normalized);
        }
        private void SubmitAim(Vector3 direction)
        {
            packetType.GetField("Aiming", Api).SetValue(packet, true);
            packetType.GetField("X", Api).SetValue(packet, direction.x);
            packetType.GetField("Y", Api).SetValue(packet, direction.y);
            packetType.GetField("Z", Api).SetValue(packet, direction.z);
            SubmitInput(false);
        }
        private IEnumerator CaptureCamera(Camera camera)
        {
            // Hidden windows may have no usable desktop backbuffer. Render the
            // live game camera through its normal pipeline into an offscreen target.
            var output = RenderTexture.GetTemporary(640, 480, 24, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(output.width, output.height, TextureFormat.RGB24, false);
            try
            {
                yield return null;
                var request = new UnityEngine.Rendering.RenderPipeline.StandardRequest { destination = output };
                if (!UnityEngine.Rendering.RenderPipeline.SupportsRenderRequest(camera, request))
                {
                    Write("Active render pipeline does not support an offscreen camera capture.");
                    yield break;
                }
                UnityEngine.Rendering.RenderPipeline.SubmitRenderRequest(camera, request);
                var previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = output;
                    pixels.ReadPixels(new Rect(0, 0, output.width, output.height), 0, 0);
                    pixels.Apply();
                }
                finally { RenderTexture.active = previous; }
                Color32[] colors = pixels.GetPixels32();
                int low = 255, high = 0;
                foreach (var c in colors) { int v = (c.r + c.g + c.b) / 3; low = Math.Min(low, v); high = Math.Max(high, v); }
                if (high - low > 24)
                    File.WriteAllBytes(Path.Combine(Paths.GameRootPath, "SharedCrew.LiveCockpit.png"), pixels.EncodeToPNG());
                Write("Optional offscreen camera capture luminance range " + low + ".." + high);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(output);
                Destroy(pixels);
            }
        }
        private object PilotCall(string method, params object[] args)
        {
            return typeof(SharedCrewPlugin).GetMethod(method, Api).Invoke(plugin, args);
        }
        private bool IsPressed()
        {
            return (bool)lease.GetType().GetMethod("IsDown", Api).Invoke(lease, new object[] { unchecked((uint)Environment.TickCount) });
        }
        private void SubmitInput(bool pressed)
        {
            packetType.GetField("Stamp", Api).SetValue(packet, unchecked((uint)Environment.TickCount));
            packetType.GetField("Held", Api).SetValue(packet, pressed);
            PilotCall("ReceiveInput", wire == null ? packet : wire.TransferInput(packet));
        }
        private object Call(string method, params object[] args) { return adapter.GetMethod(method, Api).Invoke(null, args); }
        private object InvokeView(string method, params object[] args) { return viewType.GetMethod(method, Api).Invoke(view, args); }
        private void Check(bool ok, string message)
        {
            Write((ok ? "PASS " : "FAIL ") + message);
            if (!ok) failures++;
        }
        private void Write(string text)
        {
            Logger.LogInfo(text);
            File.AppendAllText(report, string.Format("{0:O} {1}\r\n", DateTime.UtcNow, text));
        }
    }
}
