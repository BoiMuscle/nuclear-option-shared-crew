using System.Collections.Generic;
using UnityEngine;

namespace SharedCrew
{
    public sealed partial class SharedCrewPlugin
    {
        // CursorManager combines independent flags, so closing this window cannot
        // lock the cursor while another game window still needs it.
        private const CursorFlags CrewCursor = (CursorFlags)(1 << 26);
        private bool panel;
        private Rect window = new Rect(32, 100, 360, 120);
        private Vector2 scroll;
        private readonly List<Contact> contacts = new List<Contact>();
        private float nextContacts;

        private struct Contact
        {
            internal uint Id;
            internal string Label;
            internal float Distance;
        }

        private void SetPanel(bool open)
        {
            if (panel == open) return;
            panel = open;
            mustRelease = true;
            CursorManager.SetFlag(CrewCursor, open);
        }

        private void OnGUI()
        {
            if (!enabled || lobby == 0 || !Application.isFocused) return;
            if (panel)
            {
                window.width = Mathf.Min(360, Screen.width);
                window.x = Mathf.Clamp(window.x, 0, Screen.width - window.width);
                window.y = Mathf.Clamp(window.y, 0, Mathf.Max(0, Screen.height - window.height));
                window = GUILayout.Window(GetInstanceID(), window, DrawWindow, "Shared Crew",
                    GUILayout.Width(window.width), GUILayout.ExpandHeight(true));
            }
            else if (notice.Length > 0 && (Now < noticeUntil || link.Role == CrewRole.Requested))
                GUI.Box(new Rect((Screen.width - 420) / 2, 26, 420, 32), notice);
            if (link.Role != CrewRole.Operator || panel) return;
            GUI.Box(new Rect(18, Screen.height - 74, 330, 60),
                "Weapons operator   |   " + weapon + "\n" + TargetLabel() + "     " + panelKey.Value + " · Crew panel");
            if (view.InSeat && !DynamicMap.mapMaximized)
            {
                GUI.Label(new Rect(Screen.width * 0.5f - 5, Screen.height * 0.5f - 12, 20, 24), "+");
                DrawSelectedContact();
            }
        }

        private void DrawWindow(int id)
        {
            if (link.Role == CrewRole.Idle) DrawAvailableSeats();
            else
            {
                GUILayout.Label(AircraftName(craft) + "   /   " + transport.DisplayName(link.Peer));
                switch (link.Role)
                {
                    case CrewRole.Asking:
                        GUILayout.Label("Waiting for the pilot to accept.");
                        if (GUILayout.Button("Cancel request")) End("Request cancelled.", true);
                        break;
                    case CrewRole.Requested:
                        GUILayout.Label("This player is requesting the weapons seat.");
                        GUILayout.BeginHorizontal();
                        if (GUILayout.Button("Accept operator")) Admit();
                        if (GUILayout.Button("Decline")) End("Request declined.", true);
                        GUILayout.EndHorizontal();
                        break;
                    case CrewRole.Pilot:
                        GUILayout.Label(acceptingInput ? "You have flight controls. Your operator has weapons." : "Connecting the operator…");
                        if (GUILayout.Button("Take weapons back and end crew")) End("You have the weapons.", true);
                        break;
                    case CrewRole.Operator:
                        DrawWeaponControls();
                        break;
                }
            }
            GUILayout.Space(5);
            if (GUILayout.Button("Close panel  ·  " + panelKey.Value)) SetPanel(false);
            GUI.DragWindow(new Rect(0, 0, window.width, 21));
        }

        private static string AircraftName(Aircraft plane)
        {
            return plane && plane.definition ? plane.definition.unitName : "Aircraft";
        }

        private void DrawAvailableSeats()
        {
            Aircraft own;
            if (GameManager.GetLocalAircraft(out own) && own)
            {
                GUILayout.Label(AircraftName(own));
                GUILayout.Label(GameAircraft.LocalPilot() ? "Ready for a weapons operator. Your teammate can request this seat."
                    : "This aircraft has no available weapons-operator seat.");
                return;
            }
            GUILayout.Label("Request a weapons seat");
            bool found = false;
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.MaxHeight(Mathf.Min(220, Screen.height * 0.35f)));
            foreach (Aircraft plane in UnitRegistry.allAircraft)
            {
                if (!transport.OperatorEligible(plane, transport.LocalId)) continue;
                ulong pilot = transport.PilotId(plane);
                if (!transport.IsMember(pilot)) continue;
                found = true;
                if (GUILayout.Button(AircraftName(plane) + "   ·   " + transport.DisplayName(pilot))) Ask(pilot, plane);
            }
            GUILayout.EndScrollView();
            if (!found) GUILayout.Label("Join your pilot’s faction and wait for them to spawn a multi-seat aircraft.");
        }

        private void DrawWeaponControls()
        {
            GUILayout.Label("Weapon   " + weapon);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Previous weapon")) Send(MessageKind.PreviousWeapon);
            if (GUILayout.Button("Next weapon")) Send(MessageKind.NextWeapon);
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
            GUILayout.Label(TargetLabel());
            if (target != 0 && GUILayout.Button("Clear target")) SelectContact(0);
            if (contacts.Count == 0) GUILayout.Label("No tracked enemy contacts.");
            else
            {
                scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(Mathf.Min(160, Screen.height * 0.25f)));
                foreach (var contact in contacts)
                    if (GUILayout.Button(contact.Label)) SelectContact(contact.Id);
                GUILayout.EndScrollView();
            }
            GUILayout.Space(4);
            GUILayout.Label("Close the panel to use your normal fire, weapon and free-look controls.");
            if (!view.InSeat && GUILayout.Button("Return to crew camera")) view.Occupy();
            if (GUILayout.Button("Leave weapons seat")) End("Weapons returned to the pilot.", true);
        }

        private void SelectContact(uint id)
        {
            var msg = link.Make(MessageKind.Target);
            msg.TargetId = id;
            transport.Send(link.Peer, msg.Encode());
        }

        private void SelectSightContact()
        {
            var camera = CameraStateManager.i.mainCamera;
            if (!camera || !craft.NetworkHQ) return;
            float best = 0.996195f; // Five degrees either side of the sight line.
            uint id = 0;
            foreach (var unit in GameAircraft.Targets(craft))
            {
                GlobalPosition position;
                if (!craft.NetworkHQ.TryGetKnownPosition(unit, out position)) continue;
                Vector3 line = position.ToLocalPosition() - camera.transform.position;
                float alignment = Vector3.Dot(camera.transform.forward, line.normalized);
                if (alignment <= best) continue;
                best = alignment;
                id = unit.persistentID.Id;
            }
            if (id != 0) SelectContact(id);
        }

        private void DrawSelectedContact()
        {
            Unit unit;
            GlobalPosition track;
            if (target == 0 || !new PersistentID { Id = target }.TryGetUnit(out unit) || !unit ||
                !craft.NetworkHQ || !craft.NetworkHQ.TryGetKnownPosition(unit, out track)) return;
            var camera = CameraStateManager.i.mainCamera;
            if (!camera) return;
            Vector3 p = camera.WorldToScreenPoint(track.ToLocalPosition());
            if (p.z <= 0 || p.x < 0 || p.x > Screen.width || p.y < 0 || p.y > Screen.height) return;
            GUI.Label(new Rect(p.x - 12, Screen.height - p.y - 12, 32, 24), "[   ]");
        }

        private string TargetLabel()
        {
            if (target == 0) return "No target selected";
            Unit contact;
            return new PersistentID { Id = target }.TryGetUnit(out contact) && contact
                ? GameAircraft.TargetName(craft, contact) : "Contact #" + target;
        }

        private void RefreshContacts()
        {
            nextContacts = Now + 0.75f;
            contacts.Clear();
            FactionHQ hq = craft.NetworkHQ;
            if (!hq) return;
            GlobalPosition position;
            bool knownOrigin = hq.TryGetKnownPosition(craft, out position);
            foreach (Unit unit in GameAircraft.Targets(craft))
            {
                GlobalPosition track = default(GlobalPosition);
                bool known = knownOrigin && hq.TryGetKnownPosition(unit, out track);
                float km = known ? (track - position).magnitude * 0.001f : float.MaxValue;
                contacts.Add(new Contact { Id = unit.persistentID.Id, Distance = km,
                    Label = GameAircraft.TargetName(craft, unit) + (known ? "   ·   " + km.ToString("0.0") + " km" : "") });
            }
            contacts.Sort((a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Id.CompareTo(b.Id));
        }
    }
}
