using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using SharedCrew;
using UnityEngine;

namespace SharedCrewDualTests
{
    // Observe the shipping GUI and game state. Input comes from Windows, outside this assembly.
    [BepInPlugin("nuclearoption.sharedcrew.panelprobe", "Shared Crew Panel Probe", "0.1.0")]
    [BepInDependency("nuclearoption.sharedcrew")]
    public sealed class PanelProbe : BaseUnityPlugin
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly FieldInfo AimSafetyWeapon = typeof(Turret).GetField("aimSafetyWeapon", Members);
        private static readonly FieldInfo TurretOnTarget = typeof(Turret).GetField("onTarget", Members);
        private static readonly FieldInfo Barrel = typeof(Turret).GetField("elevationTransform", Members);
        private static readonly FieldInfo HeadPan = typeof(CameraCockpitState).GetField("panView", Members);
        private static readonly FieldInfo HeadTilt = typeof(CameraCockpitState).GetField("tiltView", Members);
        private static PanelProbe active;
        private static bool drawing;
        private readonly List<Control> controls = new List<Control>();
        private readonly HashSet<string> screenshots = new HashSet<string>();
        private readonly List<Rewired.ActionElementMap> fireKeys = new List<Rewired.ActionElementMap>();
        private LookControls look;
        private Harmony patches;
        private string folder, lastRole, panelWeapon;
        private int pid;
        private SharedCrewPlugin plugin;
        private object link, view;
        private FieldInfo panel, lobby, accepting, craft, statusWeapon, mustRelease, lastHeld;
        private PropertyInfo role, inSeat, session;
        private float nextReport;
        private string runnerFile;
        private uint runnerPid;
        private int panelFrame = -1;
        private int neutralFrames;
        private bool cockpitCaptured;
        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [Serializable] private sealed class Control
        {
            public string label;
            public float x, y;
        }

        [Serializable] private sealed class LookControls
        {
            public string modifier, center, panPositive, panNegative, tiltPositive, tiltNegative;
            public bool virtualJoystick, mousePan, mouseTilt, invertPitch;
            public float sensitivity;
        }

        [Serializable] private sealed class Report
        {
            public int pid, frame, width, height, panelFrame, station, stationCount, ammo, neutralFrames;
            public bool focused, panel, lobby, inSeat, accepting, localPilot, readyToFire, spaceFires, controlsClear;
            public bool mustRelease, firePressed, sentHeld, isGun;
            public bool hasAimSafety, aimSafetyOn, turretOnTarget;
            public string role, session, weapon, panelWeapon, stationName, aircraft, cursorFlags;
            public float eyeDistance, turretErrorDegrees;
            public float pan, tilt;
            public float[] barrelForward, cameraForward, cameraRight, cameraUp;
            public LookControls look;
            public Control[] controls;
        }

        private void Awake()
        {
            string roleFile = Path.Combine(Paths.GameRootPath, "SharedCrew.DualRole.txt");
            string rootFile = Path.Combine(Paths.GameRootPath, "SharedCrew.DualSession.txt");
            if (!File.Exists(roleFile) || !File.Exists(rootFile)) { enabled = false; return; }
            string side = File.ReadAllText(roleFile).Trim();
            if (side != "pilot" && side != "operator") { enabled = false; return; }
            folder = Directory.CreateDirectory(Path.Combine(File.ReadAllText(rootFile).Trim(), side)).FullName;
            runnerFile = Path.Combine(Path.GetDirectoryName(folder), "input-driver.pid");
            pid = System.Diagnostics.Process.GetCurrentProcess().Id;
            active = this;
            plugin = (SharedCrewPlugin)Chainloader.PluginInfos["nuclearoption.sharedcrew"].Instance;
            var type = typeof(SharedCrewPlugin);
            panel = type.GetField("panel", Members);
            lobby = type.GetField("lobby", Members);
            craft = type.GetField("craft", Members);
            statusWeapon = type.GetField("weapon", Members);
            mustRelease = type.GetField("mustRelease", Members);
            lastHeld = type.GetField("lastHeld", Members);
            accepting = type.GetField("acceptingInput", Members);
            link = type.GetField("link", Members).GetValue(plugin);
            view = type.GetField("view", Members).GetValue(plugin);
            role = link.GetType().GetProperty("Role", Members);
            session = link.GetType().GetProperty("Id", Members);
            inSeat = view.GetType().GetProperty("InSeat", Members);
            patches = new Harmony("nuclearoption.sharedcrew.panelprobe");
            patches.Patch(type.GetMethod("DrawWindow", Members),
                prefix: Hook("BeginWindow"), postfix: Hook("EndWindow"));
            patches.Patch(type.GetMethod("End", Members), prefix: Hook("ObserveEnd"));
            patches.Patch(typeof(GUILayout).GetMethod("Button", new[] { typeof(string), typeof(GUILayoutOption[]) }),
                postfix: Hook("ObserveButton"));
            patches.Patch(typeof(GUILayout).GetMethod("Label", new[] { typeof(string), typeof(GUILayoutOption[]) }),
                postfix: Hook("ObserveLabel"));
            Record("Observing crew panel buttons and native cockpit on PID " + pid);
        }

        private static HarmonyMethod Hook(string name)
        {
            return new HarmonyMethod(typeof(PanelProbe).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));
        }

        private static void BeginWindow()
        {
            drawing = true;
            if (Event.current.type == EventType.Repaint)
            {
                active.controls.Clear();
                active.panelWeapon = null;
                active.panelFrame = Time.frameCount;
            }
        }

        private static void EndWindow() { drawing = false; }

        private static void ObserveEnd(string __0, bool __1)
        {
            if (!active) return;
            var previous = active.role.GetValue(active.link, null).ToString();
            if (previous != "Idle" || !string.IsNullOrEmpty(__0))
                active.Record("Ending role " + previous + ", notify peer=" + __1 + ", reason=" + __0);
        }

        private static void ObserveLabel(string __0)
        {
            const string prefix = "Weapon   ";
            if (drawing && active && Event.current.type == EventType.Repaint &&
                __0 != null && __0.StartsWith(prefix, StringComparison.Ordinal))
                active.panelWeapon = __0.Substring(prefix.Length);
        }

        private static void ObserveButton(string __0, bool __result)
        {
            if (!drawing || !active) return;
            if (__result) active.Record("Unity button clicked: " + __0);
            if (Event.current.type != EventType.Repaint) return;
            // Resolves nested window and scroll-view transforms in the player's GUI.
            var point = GUIUtility.GUIToScreenPoint(GUILayoutUtility.GetLastRect().center);
            active.controls.Add(new Control { label = __0, x = point.x, y = point.y });
        }

        private string KeyFor(string action, Rewired.Pole direction = Rewired.Pole.Positive)
        {
            fireKeys.Clear();
            GameManager.playerInput.controllers.maps.GetElementMapsWithAction(Rewired.ControllerType.Keyboard, action, true, fireKeys);
            foreach (var map in fireKeys)
            {
                if (map.hasModifiers || map.axisContribution != direction) continue;
                var key = map.keyCode;
                if ((key >= KeyCode.Keypad0 && key <= KeyCode.Keypad9) || key == KeyCode.Space ||
                    key == KeyCode.LeftAlt || key == KeyCode.RightAlt || key == KeyCode.LeftShift || key == KeyCode.RightShift)
                    return key.ToString();
            }
            return null;
        }

        private string MouseElement(string action, Rewired.ControllerElementType type)
        {
            fireKeys.Clear();
            GameManager.playerInput.controllers.maps.GetElementMapsWithAction(Rewired.ControllerType.Mouse, action, true, fireKeys);
            foreach (var map in fireKeys) if (map.elementType == type) return map.elementIdentifierName;
            return null;
        }

        private LookControls ReadLookControls()
        {
            var modifier = KeyFor("Free Look");
            string mouse = MouseElement("Free Look", Rewired.ControllerElementType.Button);
            if (mouse != null && mouse.IndexOf("right", StringComparison.OrdinalIgnoreCase) >= 0) modifier = "MouseRight";
            if (mouse != null && mouse.IndexOf("middle", StringComparison.OrdinalIgnoreCase) >= 0) modifier = "MouseMiddle";
            return new LookControls {
                modifier = modifier, center = KeyFor("Center"),
                panPositive = KeyFor("Pan View"), panNegative = KeyFor("Pan View", Rewired.Pole.Negative),
                tiltPositive = KeyFor("Tilt View"), tiltNegative = KeyFor("Tilt View", Rewired.Pole.Negative),
                mousePan = MouseElement("Pan View", Rewired.ControllerElementType.Axis) != null,
                mouseTilt = MouseElement("Tilt View", Rewired.ControllerElementType.Axis) != null,
                virtualJoystick = PlayerSettings.virtualJoystickEnabled, invertPitch = PlayerSettings.viewInvertPitch,
                sensitivity = PlayerSettings.viewSensitivity
            };
        }

        private void LateUpdate()
        {
            if (Input.GetKeyDown(KeyCode.F8)) Record("Unity received F8");
            var currentRole = role.GetValue(link, null).ToString();
            if (lastRole != currentRole)
            {
                var planeNow = (Aircraft)craft.GetValue(plugin);
                Record("Role " + currentRole + ", session " + session.GetValue(link, null) + ", aircraft " +
                    (planeNow && planeNow.definition ? planeNow.definition.unitName : "") + ", inSeat=" + inSeat.GetValue(view, null));
                lastRole = currentRole;
            }
            const CursorFlags blocked = CursorFlags.GameMenu | CursorFlags.Map | CursorFlags.Chat |
                CursorFlags.SelectionMenu | CursorFlags.Dialogue | CursorFlags.Loading;
            var flags = CursorManager.GetFlags();
            bool controlsClear = (flags & blocked) == 0;
            bool occupied = (bool)inSeat.GetValue(view, null);
            bool panelOpen = (bool)panel.GetValue(plugin);
            bool releaseGate = (bool)mustRelease.GetValue(plugin), sentHeld = (bool)lastHeld.GetValue(plugin);
            var input = currentRole == "Operator" ? GameManager.playerInput : null;
            bool pressed = input != null && input.GetButton("Fire");
            neutralFrames = input != null && Application.isFocused && occupied && !panelOpen && controlsClear &&
                !releaseGate && !pressed && !sentHeld ? neutralFrames + 1 : 0;
            if (input != null && (input.GetButtonDown("Fire") || input.GetButtonUp("Fire")))
                Record("Native Fire " + (input.GetButtonDown("Fire") ? "down" : "up") + ", pressed=" + pressed +
                    ", focused=" + Application.isFocused + ", panel=" + panelOpen + ", inSeat=" + occupied +
                    ", mustRelease=" + releaseGate + ", sentHeld=" + sentHeld + ", cursor=" + flags);
            if (Time.realtimeSinceStartup < nextReport) return;
            nextReport = Time.realtimeSinceStartup + 0.15f;
            if (runnerPid == 0 && File.Exists(runnerFile))
                uint.TryParse(File.ReadAllText(runnerFile), out runnerPid);
            if (runnerPid != 0)
            {
                uint owner;
                GetWindowThreadProcessId(GetForegroundWindow(), out owner);
                if (owner == pid) AllowSetForegroundWindow(runnerPid);
            }
            var plane = (Aircraft)craft.GetValue(plugin);
            var camera = CameraStateManager.i;
            Aircraft local;
            var station = plane && plane.weaponManager ? plane.weaponManager.currentWeaponStation : null;
            var info = station == null ? null : station.WeaponInfo;
            var turret = station != null && station.HasTurret() && station.Turrets.Count > 0 ? station.Turrets[0] : null;
            var safeWeapon = turret ? (Weapon)AimSafetyWeapon.GetValue(turret) : null;
            var barrel = turret ? (Transform)Barrel.GetValue(turret) : null;
            var eye = occupied && camera && camera.mainCamera ? camera.mainCamera.transform : null;
            bool spaceFires = false;
            if (occupied && GameManager.playerInput != null)
            {
                if (look == null) look = ReadLookControls();
                fireKeys.Clear();
                GameManager.playerInput.controllers.maps.GetButtonMapsWithAction(Rewired.ControllerType.Keyboard, "Fire", true, fireKeys);
                foreach (var key in fireKeys)
                    if (!key.hasModifiers && key.keyCode == KeyCode.Space) { spaceFires = true; break; }
            }
            var current = new Report {
                pid = pid, frame = Time.frameCount, width = Screen.width, height = Screen.height,
                focused = Application.isFocused, panel = panelOpen, panelFrame = panelFrame,
                lobby = (ulong)lobby.GetValue(plugin) != 0, role = currentRole,
                session = session.GetValue(link, null).ToString(), inSeat = occupied,
                aircraft = plane && plane.definition ? plane.definition.unitName : "",
                station = station == null ? -1 : station.Number, weapon = (string)statusWeapon.GetValue(plugin),
                stationCount = plane && plane.weaponStations != null ? plane.weaponStations.Count : 0,
                ammo = station == null ? -1 : station.GetAmmoTotal(),
                isGun = info && info.gun, neutralFrames = neutralFrames, mustRelease = releaseGate,
                firePressed = pressed, sentHeld = sentHeld, cursorFlags = flags.ToString(),
                turretErrorDegrees = turret ? turret.GetAimError() : -1, turretOnTarget = turret && (bool)TurretOnTarget.GetValue(turret),
                hasAimSafety = safeWeapon, aimSafetyOn = safeWeapon && safeWeapon.Safety,
                barrelForward = barrel ? Components(barrel.forward) : null, cameraForward = eye ? Components(eye.forward) : null,
                cameraRight = eye ? Components(eye.right) : null, cameraUp = eye ? Components(eye.up) : null,
                look = look, pan = occupied ? (float)HeadPan.GetValue(camera.cockpitState) : 0,
                tilt = occupied ? (float)HeadTilt.GetValue(camera.cockpitState) : 0,
                readyToFire = info && !info.nuclear &&
                    !info.jammer && !info.cargo && !info.jato && !info.energy && !info.sling && !info.troops &&
                    station.Ready() && !station.SafetyIsOn(plane),
                spaceFires = spaceFires, controlsClear = controlsClear,
                panelWeapon = panelWeapon, stationName = station == null || !station.WeaponInfo ? "No weapon" :
                    station.WeaponInfo.weaponName + " (" + station.GetAmmoReadout() + ")",
                accepting = (bool)accepting.GetValue(plugin),
                localPilot = GameManager.GetLocalAircraft(out local) && local && local == plane && local.LocalSim,
                eyeDistance = occupied && plane && plane.cockpitViewPoint && camera && camera.mainCamera
                    ? Vector3.Distance(camera.mainCamera.transform.position, plane.cockpitViewPoint.position) : -1,
                controls = (bool)panel.GetValue(plugin) && Application.isFocused ? controls.ToArray() : new Control[0]
            };
            string path = Path.Combine(folder, "panel.json");
            File.WriteAllText(path + ".tmp", Newtonsoft.Json.JsonConvert.SerializeObject(current));
            try
            {
                if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
                else File.Move(path + ".tmp", path);
            }
            catch (IOException) { /* A reader can momentarily hold the previous file open. */ }

            string screen = null;
            if (current.focused && current.panel && current.frame - current.panelFrame <= 2)
            {
                foreach (var button in current.controls)
                {
                    if (current.role == "Idle" && button.label.Contains("   ·   ")) screen = "seat-list";
                    if (current.role == "Requested" && button.label == "Accept operator") screen = "accept-request";
                    if (current.role == "Operator" && button.label == "Leave weapons seat") screen = "operator-controls";
                }
            }
            if (screen != null && screenshots.Add(screen))
                ScreenCapture.CaptureScreenshot(Path.Combine(folder, screen + ".png"));

            if (!cockpitCaptured && current.focused && occupied && !current.panel &&
                current.eyeDistance >= 0 && current.eyeDistance < 1.25f && camera && camera.mainCamera)
            {
                cockpitCaptured = CaptureCockpit(camera.mainCamera);
                if (cockpitCaptured) Record("Rendered operator cockpit at eye distance " + current.eyeDistance + " m");
            }
        }

        // Avoid serializing Unity's derived vector properties, including normalized.
        private static float[] Components(Vector3 v) { return new[] { v.x, v.y, v.z }; }

        private bool CaptureCockpit(Camera camera)
        {
            var output = RenderTexture.GetTemporary(640, 480, 24, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(output.width, output.height, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            try
            {
                var request = new UnityEngine.Rendering.RenderPipeline.StandardRequest { destination = output };
                if (!UnityEngine.Rendering.RenderPipeline.SupportsRenderRequest(camera, request)) return false;
                UnityEngine.Rendering.RenderPipeline.SubmitRenderRequest(camera, request);
                RenderTexture.active = output;
                pixels.ReadPixels(new Rect(0, 0, output.width, output.height), 0, 0);
                pixels.Apply();
                int min = 255, max = 0;
                foreach (Color32 c in pixels.GetPixels32())
                {
                    int l = (c.r + c.g + c.b) / 3;
                    min = Math.Min(min, l);
                    max = Math.Max(max, l);
                }
                if (max - min <= 24) return false;
                File.WriteAllBytes(Path.Combine(folder, "cockpit.png"), pixels.EncodeToPNG());
                return true;
            }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(output); Destroy(pixels); }
        }

        private void Record(string message)
        {
            File.AppendAllText(Path.Combine(folder, "panel-events.txt"),
                DateTime.UtcNow.ToString("o") + " frame " + Time.frameCount + " " + message + Environment.NewLine);
        }

        private void OnDestroy()
        {
            if (patches != null) patches.UnpatchSelf();
            if (active == this) active = null;
        }
    }
}
