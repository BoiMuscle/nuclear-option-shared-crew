using UnityEngine;

namespace SharedCrew
{
    internal sealed class OperatorView
    {
        private Aircraft aircraft;
        private Unit previousUnit;
        private CameraBaseState previousState;
        private GlobalPosition previousPosition;
        private Quaternion previousRotation;
        private Transform originalEye;
        private Transform crewEye;
        private bool mapWasOpen;

        internal bool Attach(Aircraft craft)
        {
            var camera = CameraStateManager.i;
            var seat = GameAircraft.Seat(craft);
            if (!camera || camera.currentState == null || !craft || !seat || !craft.cockpitViewPoint ||
                !craft.pilots[0] || !craft.cockpit) return false;

            aircraft = craft;
            previousUnit = camera.followingUnit;
            previousState = camera.currentState;
            camera.GetCameraPosition(out previousPosition, out previousRotation);
            mapWasOpen = DynamicMap.i && DynamicMap.mapMaximized;
            originalEye = craft.cockpitViewPoint;
            crewEye = new GameObject("SharedCrew operator viewpoint").transform;
            crewEye.SetParent(originalEye.parent, false);
            // Carry the native pilot's eye offset into the other crew member's seat.
            var pilot = craft.pilots[0].transform;
            crewEye.position = seat.transform.TransformPoint(pilot.InverseTransformPoint(originalEye.position));
            crewEye.rotation = seat.transform.rotation * Quaternion.Inverse(pilot.rotation) * originalEye.rotation;
            if (mapWasOpen) DynamicMap.i.Minimize();
            camera.SetFollowingUnit(craft);
            craft.cockpitViewPoint = crewEye;
            Occupy();
            return InSeat;
        }

        internal bool InSeat
        {
            get
            {
                var camera = CameraStateManager.i;
                return aircraft && camera && camera.followingUnit == aircraft && camera.currentState == camera.cockpitState;
            }
        }

        internal void Occupy()
        {
            var camera = CameraStateManager.i;
            if (!aircraft || !camera) return;
            if (camera.followingUnit != aircraft) camera.SetFollowingUnit(aircraft);
            if (camera.currentState != camera.cockpitState) camera.SwitchState(camera.cockpitState);
            aircraft.pilots[0].TogglePilotVisibility(true);
            var seat = GameAircraft.Seat(aircraft);
            if (seat) seat.TogglePilotVisibility(false);
        }

        internal Vector3 Direction
        {
            get
            {
                var camera = CameraStateManager.i;
                return InSeat && camera.mainCamera ? camera.mainCamera.transform.forward : Vector3.zero;
            }
        }

        internal void Detach()
        {
            if (!crewEye && !aircraft) return;
            var camera = CameraStateManager.i;
            if (aircraft && aircraft.cockpitViewPoint == crewEye) aircraft.cockpitViewPoint = originalEye;
            Aircraft localPlane;
            bool stillWatching = aircraft && camera && camera.followingUnit == aircraft &&
                !GameManager.GetLocalAircraft(out localPlane);
            if (stillWatching)
            {
                if (!previousUnit || previousUnit.disabled || previousState == camera.freeState)
                {
                    // Use a global position so an origin shift during the flight cannot move the saved view.
                    camera.SetCameraPosition(previousPosition, previousRotation);
                }
                else
                {
                    camera.SetFollowingUnit(previousUnit);
                    bool aircraftView = previousUnit is Aircraft &&
                        (previousState == camera.chaseState || previousState == camera.cockpitState);
                    if (aircraftView || previousState == camera.TVState || previousState == camera.relativeState)
                        camera.SwitchState(previousState);
                }
                if (mapWasOpen && DynamicMap.i) DynamicMap.i.Maximize();
            }
            // A scene/camera switch can occur before a leave packet is handled.
            if (crewEye && camera && camera.cameraPivot && camera.cameraPivot.IsChildOf(crewEye))
                camera.cameraPivot.SetParent(originalEye ? originalEye : null, true);
            if (crewEye) Object.Destroy(crewEye.gameObject);
            crewEye = originalEye = null;
            previousUnit = null;
            previousState = null;
            aircraft = null;
        }
    }
}
