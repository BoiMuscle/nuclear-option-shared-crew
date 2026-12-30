using System;
using System.Collections;
using System.IO;
using System.Reflection;
using BepInEx;
using SharedCrew;
using UnityEngine;

namespace SharedCrewLiveTests
{
    // Exercises the normal unspawned camera lifecycle in the single-player fixture.
    [BepInPlugin("nuclearoption.sharedcrew.spectatorprobe", "Shared Crew Spectator Test", "1.0.0")]
    [BepInDependency("nuclearoption.sharedcrew")]
    public sealed class SpectatorViewProbe : BaseUnityPlugin
    {
        private const BindingFlags Methods = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly Type viewType = typeof(SharedCrewPlugin).Assembly.GetType("SharedCrew.OperatorView", true);
        private string report, requested;
        private bool running;
        private int failures;

        private void Awake()
        {
            string root = Paths.GameRootPath;
            enabled = File.Exists(Path.Combine(root, "SharedCrew.LiveTest")) && File.Exists(Path.Combine(root, "SharedCrew.SpectatorTest"));
            if (!enabled) return;
            requested = File.ReadAllText(Path.Combine(root, "SharedCrew.Aircraft.txt")).Trim();
            report = Path.Combine(root, "SharedCrew.LiveReport.txt");
            File.WriteAllText(report, "Waiting for an unspawned player in the offline flight fixture.\r\n");
        }

        private void Update()
        {
            if (running || GameManager.gameState != GameState.SinglePlayer || !CameraStateManager.i ||
                !CameraStateManager.i.mainCamera || !DynamicMap.i) return;
            FactionHQ faction;
            Aircraft local;
            if (!GameManager.GetLocalHQ(out faction) || !faction || GameManager.GetLocalAircraft(out local)) return;
            foreach (var plane in UnitRegistry.allAircraft)
            {
                if (!plane || plane.NetworkHQ != faction || !plane.definition || !plane.cockpitViewPoint ||
                    plane.pilots == null || plane.pilots.Length < 2 ||
                    plane.definition.unitName.IndexOf(requested, StringComparison.OrdinalIgnoreCase) < 0) continue;
                running = true;
                StartCoroutine(Guard(Exercise(plane)));
                return;
            }
        }

        private IEnumerator Guard(IEnumerator test)
        {
            while (true)
            {
                bool next = false;
                try { next = test.MoveNext(); }
                catch (Exception error) { Check(false, "camera test raised " + error.GetBaseException()); }
                if (!next) break;
                yield return test.Current;
            }
            File.AppendAllText(report, failures == 0 ? "RESULT PASS\r\n" : "RESULT FAIL\r\n");
        }

        private IEnumerator Exercise(Aircraft plane)
        {
            yield return new WaitForSecondsRealtime(1);
            var camera = CameraStateManager.i;
            var view = Activator.CreateInstance(viewType, true);
            var attach = viewType.GetMethod("Attach", Methods);
            var detach = viewType.GetMethod("Detach", Methods);
            var nativeEye = plane.cockpitViewPoint;
            DynamicMap.i.Minimize();
            camera.SetFollowingUnit(plane);
            camera.SwitchState(camera.chaseState);
            for (int i = 0; i < 3; i++) yield return null;
            Check(camera.currentState == camera.chaseState, "initial spectator chase camera");
            Check((bool)attach.Invoke(view, new object[] { plane }), "unspawned player entered the operator cockpit");
            for (int i = 0; i < 8; i++) yield return null;
            float toOperator = Vector3.Distance(plane.cockpitViewPoint.position, camera.mainCamera.transform.position);
            float toPilot = Vector3.Distance(nativeEye.position, camera.mainCamera.transform.position);
            Check(toOperator < 1.25f && toOperator < toPilot,
                string.Format("rendered camera to crew {0:F3} m, to pilot {1:F3} m", toOperator, toPilot));
            detach.Invoke(view, null);
            Check(plane.cockpitViewPoint == nativeEye && camera.followingUnit == plane &&
                camera.currentState == camera.chaseState, "returned spectator to the original chase camera");

            Vector3 position = plane.transform.position + plane.transform.up * 30 - plane.transform.forward * 80;
            var rotation = Quaternion.LookRotation(plane.transform.position - position);
            camera.SetCameraPosition(position.ToGlobalPosition(), rotation);
            DynamicMap.i.Maximize();
            camera.GetCameraPosition(out GlobalPosition saved, out Quaternion facing);
            Check(camera.currentState == camera.freeState && DynamicMap.mapMaximized, "initial map and free-camera view");
            Check((bool)attach.Invoke(view, new object[] { plane }) && !DynamicMap.mapMaximized, "seat entry from the faction map");
            for (int i = 0; i < 8; i++) yield return null;
            detach.Invoke(view, null);
            camera.GetCameraPosition(out GlobalPosition actual, out Quaternion actualFacing);
            float distance = (actual - saved).magnitude;
            float angle = Quaternion.Angle(facing, actualFacing);
            Check(plane.cockpitViewPoint == nativeEye && DynamicMap.mapMaximized &&
                camera.currentState == camera.freeState && !camera.followingUnit, "returned spectator to the faction map");
            Check(distance < 0.25f && angle < 1, string.Format("restored free camera within {0:F3} m and {1:F2} degrees", distance, angle));
        }

        private void Check(bool passed, string label)
        {
            File.AppendAllText(report, DateTime.UtcNow.ToString("O") + (passed ? " PASS " : " FAIL ") + label + "\r\n");
            if (!passed) failures++;
        }
    }
}
