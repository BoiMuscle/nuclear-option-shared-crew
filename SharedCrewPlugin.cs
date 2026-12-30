using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace SharedCrew
{
    [BepInPlugin(PluginId, "Shared Crew", Version)]
    public sealed partial class SharedCrewPlugin : BaseUnityPlugin
    {
        private const string PluginId = "nuclearoption.sharedcrew";
        internal const string Version = SharedCrewBuild.Version;
        private readonly SeatLink link = new SeatLink();
        private readonly TriggerLease trigger = new TriggerLease();
        private readonly OperatorView view = new OperatorView();
        private ICrewSession transport = new CrewTransport();
        private Harmony patches;
        private ConfigEntry<KeyCode> panelKey;
        private Aircraft craft;
        private Pilot occupiedSeat;
        private ulong lobby;
        private uint statusStamp, target;
        private float nextUpdate, resumeAt;
        private bool lastHeld, mustRelease, acceptingInput;
        private int firedFrame = -1;
        private string weapon = "", notice = "";
        private float noticeUntil;

        private static float Now { get { return Time.realtimeSinceStartup; } }
        private static uint Ticks { get { return unchecked((uint)Environment.TickCount); } }

        private void Awake()
        {
            panelKey = Config.Bind("Controls", "CrewPanel", KeyCode.F8, "Open or close the crew panel.");
            patches = new Harmony(PluginId);
            try
            {
                patches.PatchAll(Assembly.GetExecutingAssembly());
                Logger.LogInfo("Shared Crew " + Version + " ready. Open the crew panel with " + panelKey.Value + ".");
            }
            catch
            {
                patches.UnpatchSelf();
                enabled = false;
                throw;
            }
        }

        private void Update()
        {
            if (Now < resumeAt) return;
            try { UpdateCrew(); }
            catch (Exception error)
            {
                Logger.LogError(error);
                End("Crew connection interrupted. See the BepInEx log.", false);
                resumeAt = Now + 2f;
            }
        }

        private void UpdateCrew()
        {
            ulong currentLobby = transport.LobbyId;
            if (currentLobby != lobby)
            {
                End("", false);
                SetPanel(false);
                lobby = currentLobby;
            }
            if (lobby == 0) return;
            if (Input.GetKeyDown(panelKey.Value)) SetPanel(!panel);
            if (link.Role != CrewRole.Idle)
            {
                if (link.Expired(Now)) End("Crew connection timed out.", true);
                else if (!StillEligible()) End("The crew seat is no longer available.", true);
            }
            transport.Poll(Receive);
            if (link.Role == CrewRole.Pilot)
            {
                if (trigger.IsDown(Ticks)) FireOnceThisFrame();
                if (Now >= nextUpdate) SendStatus();
            }
            else if (link.Role == CrewRole.Operator) UpdateOperator();
        }

        private bool StillEligible()
        {
            if (!craft || !transport.IsMember(link.Peer) || transport.AircraftId(craft) != link.AircraftId ||
                !occupiedSeat || GameAircraft.Seat(craft) != occupiedSeat) return false;
            if (link.Role == CrewRole.Pilot || link.Role == CrewRole.Requested)
                return craft == GameAircraft.LocalPilot() && transport.OperatorEligible(craft, link.Peer);
            return transport.PilotId(craft) == link.Peer && transport.OperatorEligible(craft, transport.LocalId);
        }

        private void StartRequest(CrewRole role, ulong peer, Aircraft plane, Guid session)
        {
            craft = plane;
            occupiedSeat = GameAircraft.Seat(plane);
            link.Start(role, peer, transport.AircraftId(plane), session, Now);
            nextUpdate = 0;
        }

        private void Ask(ulong pilot, Aircraft plane)
        {
            if (pilot == 0 || link.Role != CrewRole.Idle || !transport.OperatorEligible(plane, transport.LocalId) ||
                transport.PilotId(plane) != pilot) return;
            StartRequest(CrewRole.Asking, pilot, plane, Guid.NewGuid());
            if (!Send(MessageKind.Request)) End("Could not contact the pilot.", false);
        }

        private void Admit()
        {
            if (link.Role != CrewRole.Requested || !StillEligible()) return;
            if (!Send(MessageKind.Accept)) { End("Could not reach the operator.", false); return; }
            link.Accept(Now);
            // The pilot retains weapons until the operator's first input heartbeat.
            SendStatus();
            SetPanel(false);
            Notify("Seat accepted. Waiting for the operator.");
        }

        private bool Send(MessageKind kind)
        {
            return transport.Send(link.Peer, link.Make(kind).Encode());
        }

        private void Receive(ulong peer, byte[] data)
        {
            CrewPacket message;
            if (!CrewPacket.TryRead(data, out message)) return;
            if (message.Kind == MessageKind.Request && link.Role == CrewRole.Idle)
            {
                var local = GameAircraft.LocalPilot();
                if (!local || transport.AircraftId(local) != message.AircraftId || !transport.OperatorEligible(local, peer)) return;
                StartRequest(CrewRole.Requested, peer, local, message.Session);
                link.Receive(peer, message, Now);
                Notify(transport.DisplayName(peer) + " wants the weapons seat. Press " + panelKey.Value + " to answer.");
                return;
            }
            if (!link.Receive(peer, message, Now)) return;
            switch (message.Kind)
            {
                case MessageKind.Leave:
                case MessageKind.Decline:
                    End(message.Kind == MessageKind.Decline ? "The pilot declined the request." : "The other player left the crew.", false);
                    return;
                case MessageKind.Accept:
                    if (!StillEligible() || !view.Attach(craft))
                    {
                        End("Could not attach to the second seat.", true);
                        return;
                    }
                    link.Accept(Now);
                    SetPanel(false);
                    mustRelease = true;
                    Notify("Weapons seat joined. Press " + panelKey.Value + " for contacts.");
                    return;
                case MessageKind.Status:
                    weapon = message.Weapon;
                    target = message.TargetId;
                    statusStamp = message.Stamp;
                    return;
                case MessageKind.Input:
                    ReceiveInput(message);
                    return;
                case MessageKind.NextWeapon:
                case MessageKind.PreviousWeapon:
                    if (acceptingInput) GameAircraft.CycleWeapon(craft, message.Kind == MessageKind.NextWeapon ? 1 : -1);
                    SendStatus();
                    return;
                case MessageKind.Target:
                    if (acceptingInput) GameAircraft.SelectTarget(craft, message.TargetId);
                    SendStatus();
                    return;
            }
        }

        private void ReceiveInput(CrewPacket message)
        {
            uint time = Ticks;
            if (message.Stamp == 0 || unchecked(time - message.Stamp) >= 1000)
            {
                trigger.Release();
                return;
            }
            if (!acceptingInput)
            {
                GameAircraft.SetOperatorControl(craft);
                acceptingInput = true;
                Notify(transport.DisplayName(link.Peer) + " has the weapons.");
            }
            if (message.Aiming) GameAircraft.Aim(craft, new Vector3(message.X, message.Y, message.Z));
            if (trigger.Sample(time, message.Stamp, message.Held)) FireOnceThisFrame();
        }

        private void FireOnceThisFrame()
        {
            if (!acceptingInput || firedFrame == Time.frameCount) return;
            firedFrame = Time.frameCount;
            GameAircraft.Fire(craft);
        }

        private void SendStatus()
        {
            var msg = link.Make(MessageKind.Status);
            msg.Weapon = GameAircraft.WeaponName(craft);
            var selected = craft.weaponManager.GetTargetList();
            msg.TargetId = selected != null && selected.Count > 0 && selected[0] ? selected[0].persistentID.Id : 0;
            msg.Stamp = Ticks;
            transport.Send(link.Peer, msg.Encode());
            nextUpdate = Now + 0.2f;
        }

        private void UpdateOperator()
        {
            if (panel && Now >= nextContacts) RefreshContacts();
            var input = GameManager.playerInput;
            const CursorFlags blocked = CursorFlags.GameMenu | CursorFlags.Map | CursorFlags.Chat |
                CursorFlags.SelectionMenu | CursorFlags.Dialogue | CursorFlags.Loading;
            bool controls = !panel && Application.isFocused && view.InSeat && input != null &&
                (CursorManager.GetFlags() & blocked) == 0;
            bool pressed = input != null && input.GetButton("Fire");
            if (!controls) mustRelease = true;
            else if (!pressed) mustRelease = false;
            bool held = controls && !mustRelease && pressed;
            if (controls && input.GetButtonDown("Next Weapon")) Send(MessageKind.NextWeapon);
            if (controls && input.GetButtonDown("Previous Weapon")) Send(MessageKind.PreviousWeapon);
            if (controls && input.GetButtonDown("Select")) SelectSightContact();
            if (Now < nextUpdate && held == lastHeld) return;
            Vector3 direction = controls ? view.Direction : Vector3.zero;
            var msg = link.Make(MessageKind.Input);
            msg.Stamp = statusStamp;
            msg.Held = held;
            msg.Aiming = direction.sqrMagnitude > 0.9f;
            msg.X = direction.x;
            msg.Y = direction.y;
            msg.Z = direction.z;
            transport.Send(link.Peer, msg.Encode());
            lastHeld = held;
            nextUpdate = Now + 0.075f;
        }

        private void Notify(string text)
        {
            notice = text;
            noticeUntil = Now + 6f;
        }

        private void End(string reason, bool inform)
        {
            try
            {
                if (inform && link.Role != CrewRole.Idle)
                    Send(link.Role == CrewRole.Requested ? MessageKind.Decline : MessageKind.Leave);
            }
            finally
            {
                link.Clear();
                trigger.Release();
                GameAircraft.SetOperatorControl(null);
                acceptingInput = lastHeld = false;
                statusStamp = target = 0;
                weapon = "";
                contacts.Clear();
                nextContacts = 0;
                craft = null;
                occupiedSeat = null;
                view.Detach();
                Notify(reason);
            }
        }

        private void OnDestroy()
        {
            try { End("", true); }
            finally
            {
                SetPanel(false);
                transport.Dispose();
                if (patches != null) patches.UnpatchSelf();
            }
        }
    }
}
