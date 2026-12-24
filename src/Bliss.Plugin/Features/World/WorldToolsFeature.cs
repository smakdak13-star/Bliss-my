using System;
using System.Collections.Generic;
using System.Reflection;
using Bliss.Core;
using Bliss.Features.Movement;
using Bliss.Game;
using Bliss.Menu;
using Bliss.Render;
using EFT;
using EFT.Interactive;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Bliss.Features.World
{
    [Order(270)]
    public sealed class WorldToolsFeature : Feature
    {
        public sealed class Config
        {
            // For old profiles
            public bool TimeLock;
            public KeyCode TimeKey = KeyCode.None;
            public float Hour = 12f;
            public bool NoRain;
            public bool NoFog;
            public bool ClearSky;

            public bool UnlockDoors;
            public bool AutoOpen;
            public KeyCode DoorsKey = KeyCode.None;
            public float DoorRange = 2.5f;

            public bool Stationary;
            public float CarrySpeed = 4f;
        }

        private static readonly Config _cfg = new Config();
        public override string Id => "worldtools";
        public override object Settings => _cfg;
        public override string MenuCard => "World";
        public override int MenuOrder => 10;

        private static bool Allowed => GameState.InRaid && GameState.CombatAllowed;

        public override void ListActive(List<string> into)
        {
            if (_cfg.UnlockDoors) into.Add("unlock doors");
            if (_cfg.AutoOpen) into.Add("auto open doors");
            if (_cfg.Stationary) into.Add("unmount stationary");
        }

        // Setup

        public override void Init()
        {
            Hooks.Enable(new MountPatch());
            Hooks.Enable(new CarryPatch());
            Hooks.Enable(new LeavePatch());
        }

        // Frame

        private GameWorld _world;

        public override void Update()
        {
            if (Hotkey.Down(_cfg.DoorsKey))
            {
                bool on = !(_cfg.UnlockDoors || _cfg.AutoOpen);
                _cfg.UnlockDoors = _cfg.AutoOpen = on;
                MenuSystem.MarkDirty();
                MenuSystem.Toast(on ? "Door tools on" : "Door tools off");
            }

            if (GameState.World != _world) { ResetRaid(); _world = GameState.World; }
            UpdateDoors();
            UpdateSwitches();
        }

        private void ResetRaid()
        {
            _doors.Clear(); _switches.Clear(); _opened.Clear(); _brokenSwitches.Clear(); _pressed.Clear();
            _objectsFound = false; _nextObjects = 0f;
            _switchUntil = 0f;
            Drop();
        }

        // Doors and switches

        private readonly List<Door> _doors = new List<Door>(256);
        private readonly List<Switch> _switches = new List<Switch>(32);
        private readonly HashSet<Switch> _brokenSwitches = new HashSet<Switch>();
        private readonly HashSet<Switch> _pressed = new HashSet<Switch>();
        private readonly Dictionary<WorldInteractiveObject, float> _opened = new Dictionary<WorldInteractiveObject, float>();
        private bool _objectsFound;
        private float _nextObjects, _nextDoors, _switchUntil, _nextSwitch;
        private int _switched;

        private void FindObjects()
        {
            _doors.Clear();
            _switches.Clear();
            var scenes = LocationScene.LoadedScenes;
            if (scenes == null) return;
            foreach (var scene in scenes)
            {
                if (scene == null || scene.WorldInteractiveObjects == null) continue;
                foreach (var o in scene.WorldInteractiveObjects)
                {
                    if (o is Door d && d != null) _doors.Add(d);
                    else if (o is Switch s && s != null) _switches.Add(s);
                }
            }
            _objectsFound = _doors.Count > 0 || _switches.Count > 0;
        }

        private bool EnsureObjects()
        {
            if (_objectsFound) return true;
            float now = Time.unscaledTime;
            if (now < _nextObjects) return false;
            _nextObjects = now + 5f;
            try { FindObjects(); } catch (Exception ex) { Log.ErrorOnce("worldtools.objects", ex); }
            return _objectsFound;
        }

        private void UpdateDoors()
        {
            if (!(_cfg.UnlockDoors || _cfg.AutoOpen) || !Allowed) return;
            float now = Time.unscaledTime;
            if (now < _nextDoors) return;
            _nextDoors = now + 0.2f;
            var me = GameState.Local;
            var cam = GameCamera.Current;
            if (me == null || cam == null || !EnsureObjects()) return;
            try
            {
                Vector3 pos = me.Position;
                Vector3 look = cam.transform.forward; look.y = 0f; look.Normalize();
                float range = Mathf.Clamp(_cfg.DoorRange, 1f, 6f);
                foreach (var d in _doors)
                {
                    if (d == null || !d.enabled || !d.gameObject.activeInHierarchy) continue;
                    if ((d.transform.position - pos).sqrMagnitude > 64f) continue;
                    if (_opened.TryGetValue(d, out var until) && now < until) continue;

                    Vector3 at = d.GetInteractionPosition(pos);
                    Vector3 to = at - pos; to.y = 0f;
                    if (to.magnitude > range) continue;
                    if (to.magnitude > 0.6f && Vector3.Dot(to.normalized, look) < 0.2f) continue;

                    var state = d.DoorState;
                    if (state == EDoorState.Locked && _cfg.UnlockDoors && Unlockable(d))
                    {
                        d.Unlock();
                        _opened[d] = now + 3f;
                    }
                    else if (state == EDoorState.Shut && _cfg.AutoOpen)
                    {
                        d.Interact(new InteractionResult(EInteractionType.Open));
                        _opened[d] = now + 10f;
                    }
                }
            }
            catch (Exception ex) { Log.ErrorOnce("worldtools.doors", ex); }
        }

        private static bool Unlockable(Door d) => !string.IsNullOrEmpty(d.KeyId) || d.CanBeBreached || d is KeycardDoor;

        private void StartSwitches()
        {
            if (!Allowed) { MenuSystem.Toast("Not in a raid"); return; }
            _switched = 0;
            _pressed.Clear();
            _switchUntil = Time.unscaledTime + 20f;
            _nextSwitch = 0f;
            MenuSystem.Toast("Turning on switches...");
        }

        private void UpdateSwitches()
        {
            float now = Time.unscaledTime;
            if (now >= _switchUntil || now < _nextSwitch) return;
            _nextSwitch = now + 1f;
            if (!Allowed) { _switchUntil = 0f; return; }
            if (!EnsureObjects()) return;
            try
            {
                int turned = 0;
                foreach (var s in _switches)
                {
                    if (s == null || !s.gameObject.activeInHierarchy) continue;
                    if (s.DoorState != EDoorState.Shut) continue;
                    if (_brokenSwitches.Contains(s) || _pressed.Contains(s)) continue;
                    try
                    {
                        _pressed.Add(s);
                        s.Interact(new InteractionResult(EInteractionType.Open));
                        turned++;
                    }
                    catch { _brokenSwitches.Add(s); }
                }
                _switched += turned;
                if (now + 1f >= _switchUntil) MenuSystem.Toast(_switched > 0 ? "Switches: " + _switched + " turned on" : "No switches left to turn on");
            }
            catch (Exception ex) { Log.ErrorOnce("worldtools.switches", ex); _switchUntil = 0f; }
        }

        // Stationary weapons

        private static bool MyStationary(MovementState state) =>
            _cfg.Stationary && Allowed && state != null && Bridge.Same(state.MovementContext, GameState.Local?.MovementContext);

        private sealed class MountPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(StationaryPlayerState), nameof(StationaryPlayerState.Enter));

            [PatchPostfix]
            private static void Postfix(StationaryPlayerState __instance)
            {
                try
                {
                    if (MyStationary(__instance)) __instance.MovementContext.SetRotationLimit(Player.Constants.FULL_YAW_RANGE, Player.Constants.STAND_POSE_ROTATION_PITCH_RANGE);
                }
                catch (Exception ex) { Log.ErrorOnce("worldtools.stationary.enter", ex); }
            }
        }

        private sealed class CarryPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() =>
                AccessTools.DeclaredMethod(typeof(StationaryPlayerState), nameof(StationaryPlayerState.ManualAnimatorMoveUpdate));

            [PatchPostfix]
            private static void Postfix(StationaryPlayerState __instance, float deltaTime)
            {
                try { Carry(__instance, deltaTime); }
                catch (Exception ex) { Log.ErrorOnce("worldtools.stationary.move", ex); }
            }
        }

        private sealed class LeavePatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(StationaryPlayerState), nameof(StationaryPlayerState.Exit));

            [PatchPostfix]
            private static void Postfix(StationaryPlayerState __instance)
            {
                if (_carryState != null && Bridge.Same(_carryState, __instance)) Drop();
            }
        }

        private static StationaryPlayerState _carryState;
        private static StationaryWeapon _carryGun;
        private static Transform _gunRoot;
        private static Vector3 _hingeOffset;
        private static float _carryYaw0;
        private static Quaternion _gunRot0;
        private static readonly List<Collider> _gunColliders = new List<Collider>();
        private static readonly List<Collider> _colliderScan = new List<Collider>();
        private static float _senseWas, _turnWas;

        private static void Carry(StationaryPlayerState state, float deltaTime)
        {
            if (!MyStationary(state))
            {
                if (_carryState != null && Bridge.Same(_carryState, state)) Drop();
                return;
            }
            if (state.Stage != StationaryPlayerState.EStationaryStage.Main) return;
            var me = GameState.Local;
            var mc = state.MovementContext;
            var gun = mc.StationaryWeapon;
            if (me == null || gun == null || gun.Hinge == null) return;
            if (_carryGun != gun || !Bridge.Same(_carryState, state)) Pick(state, gun, me, mc);

            if (state.StateSensitivity < 1f)
            {
                _senseWas = state.StateSensitivity;
                _turnWas = state.RotationSpeedClamp;
                state.StateSensitivity = 1f;
                state.RotationSpeedClamp = 99f;
            }

            if (!MenuSystem.IsOpen)
            {
                Vector2 dir = Vector2.zero;
                if (Input.GetKey(KeyCode.W)) dir.y += 1f;
                if (Input.GetKey(KeyCode.S)) dir.y -= 1f;
                if (Input.GetKey(KeyCode.D)) dir.x += 1f;
                if (Input.GetKey(KeyCode.A)) dir.x -= 1f;
                if (dir != Vector2.zero)
                {
                    var look = Quaternion.Euler(0f, mc.Rotation.x, 0f);
                    float speed = Mathf.Clamp(_cfg.CarrySpeed, 1f, 8f) * MovementFeature.Faster;
                    Vector3 move = (look * new Vector3(dir.x, 0f, dir.y)).normalized * speed * deltaTime;
                    move.y = -2f * deltaTime;
                    var body = mc.CharacterController;
                    float limit = body.SpeedLimit;
                    body.SpeedLimit = -1f;
                    try { mc.DirectApplyMotion(move, deltaTime); }
                    finally { body.SpeedLimit = limit; }
                }
            }

            var turn = Quaternion.Euler(0f, Mathf.DeltaAngle(_carryYaw0, mc.Rotation.x), 0f);
            var root = _gunRoot;
            if (root == null) return;
            root.rotation = turn * _gunRot0;
            root.position = (Vector3)root.position + (Vector3)me.Position + turn * _hingeOffset - (Vector3)gun.Hinge.position;
        }

        private static void Pick(StationaryPlayerState state, StationaryWeapon gun, Player me, MovementContext mc)
        {
            Drop();
            _carryState = state;
            _carryGun = gun;
            _gunRoot = gun.transform;
            while (_gunRoot.parent != null && !gun.Hinge.IsChildOf(_gunRoot)) _gunRoot = _gunRoot.parent;
            _hingeOffset = gun.Hinge.position - me.Position;
            _carryYaw0 = mc.Rotation.x;
            _gunRot0 = _gunRoot.rotation;
            Bridge.Find(_gunRoot, false, _colliderScan);
            foreach (var c in _colliderScan)
                if (c != null && c.enabled && !c.isTrigger) { c.enabled = false; _gunColliders.Add(c); }
        }

        private static void Drop()
        {
            foreach (var c in _gunColliders) if (c != null) c.enabled = true;
            _gunColliders.Clear();
            if (_carryState != null && _senseWas > 0f)
            {
                _carryState.StateSensitivity = _senseWas;
                _carryState.RotationSpeedClamp = _turnWas;
            }
            _senseWas = 0f;
            _carryState = null;
            _carryGun = null;
            _gunRoot = null;
        }

        internal static bool TakeLegacy(out bool timeLock, out KeyCode timeKey, out float hour, out bool noRain, out bool noFog, out bool clearSky)
        {
            timeLock = _cfg.TimeLock; timeKey = _cfg.TimeKey; hour = _cfg.Hour;
            noRain = _cfg.NoRain; noFog = _cfg.NoFog; clearSky = _cfg.ClearSky;
            bool any = timeLock || timeKey != KeyCode.None || Mathf.Abs(hour - 12f) > 0.01f || noRain || noFog || clearSky;
            _cfg.TimeLock = false; _cfg.TimeKey = KeyCode.None; _cfg.Hour = 12f;
            _cfg.NoRain = _cfg.NoFog = _cfg.ClearSky = false;
            return any;
        }

        // Menu

        public override void DrawMenu(Ui ui)
        {
            ui.Separator();
            ui.Tip("Locked doors unlock as you walk up");
            ui.Toggle("Unlock doors", ref _cfg.UnlockDoors, ref _cfg.DoorsKey);
            ui.Tip("Doors open as you walk up");
            ui.Toggle("Auto open doors", ref _cfg.AutoOpen);
            using (ui.Disabled(!_cfg.UnlockDoors && !_cfg.AutoOpen)) ui.Slider("Door range", ref _cfg.DoorRange, 1f, 5f, 1, " m");
            ui.Tip("Turns on every switch on the map");
            if (ui.Button("Enable switches")) StartSwitches();

            ui.Separator();
            ui.Tip("Turn fully and walk with mounted guns");
            ui.Toggle("Unmount stationary weapons", ref _cfg.Stationary);
            using (ui.Disabled(!_cfg.Stationary)) ui.Slider("Walk speed", ref _cfg.CarrySpeed, 1f, 8f, 1, " m/s");
        }
    }
}
