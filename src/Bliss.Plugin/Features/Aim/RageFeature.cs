using System;
using System.Collections.Generic;
using System.Reflection;
using Bliss.Core;
using Bliss.Features.Cameras;
using Bliss.Game;
using Bliss.Menu;
using Bliss.Render;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Bliss.Features.Aim
{
    [Order(360)]
    public sealed class RageFeature : Feature
    {
        public enum ShootMode { Always, Hold }
        public enum YawMode { Off, Static, Jitter, Spin }
        public enum PitchMode { Off, Down, Up, Jitter }

        public sealed class Config
        {
            public bool SilentFovOn = true;
            public float SilentFov = 60f;
            public bool ShowSilentFov = true;
            public Color SilentFovColor = Hex.Parse("#FF6B6B");

            public bool AutoShoot;
            public ShootMode AutoShootMode = ShootMode.Always;
            public KeyCode AutoShootKey = KeyCode.None;
            public bool LethalShot;
            public bool LethalOnly;
            public bool MinDamageOverride;
            public float MinDamage = 50f;
            public bool BodyAimLethal;
            public bool Multipoint = true;
            public bool AutoWall;
            public KeyCode AutoWallKey = KeyCode.None;

            public bool AntiAim;
            public KeyCode AntiAimKey = KeyCode.None;
            public YawMode Yaw = YawMode.Spin;
            public float YawOffset = 180f;
            public float JitterRange = 90f;
            public float SpinSpeed = 720f;
            public float JitterSpeed = 16f;
            public PitchMode Pitch = PitchMode.Down;
            public bool FaceOnShot = true;
        }

        private static readonly Config _cfg = new Config();
        public override string Id => "rage";
        public override object Settings => _cfg;
        public override string MenuCard => "Rage";

        private static bool Allowed => GameState.InRaid && GameState.CombatAllowed;

        private static float FovDegrees => Mathf.Clamp(_cfg.SilentFov, 1f, 120f) * 1.5f;

        public override void Init()
        {
            AimFeature.SilentFov = () => _cfg.SilentFovOn && Allowed ? FovDegrees : 0f;
            AimFeature.BoneOverride = PickBone;
            AimFeature.SilentFilter = null;
            AimFeature.WallRule = WallOk;

            Hooks.Enable(new PosePatch());
            CameraOverride.FrameEnded += OnFrameEnded;
        }

        // Lethal shot

        private struct Lethality
        {
            public float Time;
            public bool Head, Neck, Thorax;
            public float HeadDmg, NeckDmg, ThoraxDmg;

            public Bone Best(out float dmg)
            {
                dmg = HeadDmg; Bone b = Bone.Head;
                if (ThoraxDmg > dmg) { dmg = ThoraxDmg; b = Bone.Spine3; }
                if (NeckDmg > dmg) { dmg = NeckDmg; b = Bone.Neck; }
                return b;
            }
        }

        private static bool MinDamageOn => _cfg.MinDamageOverride;
        private static bool LethalOnlyOn => _cfg.LethalOnly && !_cfg.MinDamageOverride;
        private static readonly Dictionary<Player, Lethality> _lethal = new Dictionary<Player, Lethality>();

        private static Bone? PickBone(PlayerState s)
        {
            bool lethal = _cfg.LethalShot || LethalOnlyOn || MinDamageOn;
            if ((!lethal && !_cfg.BodyAimLethal) || !Allowed || s?.Player == null) return null;
            var l = LethalityOf(s.Player, s.Distance);
            if (_cfg.BodyAimLethal && l.Thorax) return Bone.Spine3;
            if (!lethal) return null;
            if (l.Head) return Bone.Head;
            if (l.Neck) return Bone.Neck;
            if (l.Thorax) return Bone.Spine3;
            if (MinDamageOn)
            {
                var b = l.Best(out float dmg);
                if (dmg >= _cfg.MinDamage) return b;
            }
            return null;
        }

        private static bool Killable(PlayerState s)
        {
            if (s?.Player == null) return false;
            var l = LethalityOf(s.Player, s.Distance);
            if (l.Head || l.Neck || l.Thorax) return true;
            if (!MinDamageOn) return false;
            l.Best(out float dmg);
            return dmg >= _cfg.MinDamage;
        }

        private static bool LethalAt(Player p, float dist, Bone b)
        {
            if (!Ballistics.Current(out var round)) return false;
            float k = Ballistics.Kept(round, dist);
            return ZoneOk(p, b, round.Damage * k, round.Pen * k);
        }

        private static Lethality LethalityOf(Player p, float dist)
        {
            float now = Time.time;
            if (_lethal.TryGetValue(p, out var l) && now - l.Time < 0.05f) return l;
            l = new Lethality { Time = now };
            try
            {
                var hc = p.HealthController;
                if (Ballistics.Current(out var round) && hc != null && hc.IsAlive)
                {
                    float head = hc.GetBodyPartHealth(EBodyPart.Head, false).Current;
                    float chest = hc.GetBodyPartHealth(EBodyPart.Chest, false).Current;
                    var arm = ArmorFor(p, now);
                    float k = Ballistics.Kept(round, dist);
                    float dmg = round.Damage * k, pen = round.Pen * k;
                    l.HeadDmg = Hit(dmg, pen, round.Pellets, arm.Head);
                    l.NeckDmg = Hit(dmg, pen, round.Pellets, arm.Neck);
                    l.ThoraxDmg = Hit(dmg, pen, round.Pellets, arm.Chest);
                    l.Head = l.HeadDmg >= head;
                    l.Neck = l.NeckDmg >= head;
                    l.Thorax = l.ThoraxDmg >= chest;
                }
            }
            catch (Exception ex) { Log.ErrorOnce("rage.lethal", ex); }
            if (_lethal.Count > 64) _lethal.Clear();
            _lethal[p] = l;
            return l;
        }

        private static bool WallOk(PlayerState s, Bone zone, float dmg, float pen) => ZoneOk(s?.Player, zone, dmg, pen);

        private static bool ZoneOk(Player p, Bone zone, float dmg, float pen)
        {
            var hc = p?.HealthController;
            if (hc == null || !hc.IsAlive || !Ballistics.Current(out var round)) return false;
            var arm = ArmorFor(p, Time.time);
            ZoneArmor z = default;
            EBodyPart part;
            bool vital = false;
            switch (zone)
            {
                case Bone.Head: z = arm.Head; part = EBodyPart.Head; vital = true; break;
                case Bone.Neck: z = arm.Neck; part = EBodyPart.Head; vital = true; break;
                case Bone.Spine3: case Bone.Spine2: z = arm.Chest; part = EBodyPart.Chest; vital = true; break;
                case Bone.Spine1: case Bone.Pelvis: z = arm.Chest; part = EBodyPart.Stomach; break;
                case Bone.LCollar: case Bone.LUpperarm: case Bone.LForearm: case Bone.LPalm: part = EBodyPart.LeftArm; break;
                case Bone.RCollar: case Bone.RUpperarm: case Bone.RForearm: case Bone.RPalm: part = EBodyPart.RightArm; break;
                case Bone.LThigh1: case Bone.LThigh2: case Bone.LCalf: case Bone.LFoot: part = EBodyPart.LeftLeg; break;
                default: part = EBodyPart.RightLeg; break;
            }
            float done = Hit(dmg, pen, round.Pellets, z);
            bool kills = vital && done >= hc.GetBodyPartHealth(part, false).Current;
            if (MinDamageOn) return kills || done >= _cfg.MinDamage;
            if (LethalOnlyOn) return kills;
            return done >= 1f;
        }

        private struct ZoneArmor { public float Resist, Blunt; }
        private struct ArmorCache { public float Time; public ZoneArmor Head, Neck, Chest; }
        private static readonly Dictionary<Player, ArmorCache> _armor = new Dictionary<Player, ArmorCache>();

        private static readonly EBodyPartColliderType[] HeadZones =
            { EBodyPartColliderType.HeadCommon, EBodyPartColliderType.ParietalHead, EBodyPartColliderType.BackHead,
              EBodyPartColliderType.Ears, EBodyPartColliderType.Eyes, EBodyPartColliderType.Jaw };
        private static readonly EBodyPartColliderType[] NeckZones = { EBodyPartColliderType.NeckFront, EBodyPartColliderType.NeckBack };
        private static readonly EBodyPartColliderType[] ChestZones =
            { EBodyPartColliderType.RibcageUp, EBodyPartColliderType.RibcageLow, EBodyPartColliderType.SpineTop, EBodyPartColliderType.SpineDown };
        private const EArmorPlateCollider ChestPlates = EArmorPlateCollider.Plate_Granit_SAPI_chest | EArmorPlateCollider.Plate_Granit_SAPI_back |
            EArmorPlateCollider.Plate_Korund_chest | EArmorPlateCollider.Plate_6B13_back;
        private static readonly EquipmentSlot[] ArmorSlots =
            { EquipmentSlot.Headwear, EquipmentSlot.FaceCover, EquipmentSlot.ArmorVest, EquipmentSlot.TacticalVest };

        private static void Armor(Player p, out ZoneArmor head, out ZoneArmor neck, out ZoneArmor chest)
        {
            head = neck = chest = default;
            var eq = p.Equipment;
            if (eq == null) return;
            foreach (var slot in ArmorSlots)
            {
                var item = eq.GetSlot(slot)?.ContainedItem;
                if (item == null) continue;
                foreach (var it in item.GetAllItems())
                {
                    if (!it.TryGetItemComponent(out ArmorComponent a) || a.ArmorClass <= 0) continue;
                    float resist = Resistance(a);
                    if (resist <= 0f) continue;
                    var zones = a.ArmorColliders;
                    bool h = false, n = false, c = (a.ArmorPlateCollidersMask & ChestPlates) != 0;
                    if (zones != null)
                        foreach (var z in zones)
                        {
                            if (Array.IndexOf(HeadZones, z) >= 0) h = true;
                            else if (Array.IndexOf(NeckZones, z) >= 0) n = true;
                            else if (Array.IndexOf(ChestZones, z) >= 0) c = true;
                        }
                    if (h) Stronger(ref head, resist, a.BluntThroughput);
                    if (n) Stronger(ref neck, resist, a.BluntThroughput);
                    if (c) Stronger(ref chest, resist, a.BluntThroughput);
                }
            }
        }

        private static void Stronger(ref ZoneArmor z, float resist, float blunt)
        {
            if (resist > z.Resist) { z.Resist = resist; z.Blunt = blunt; }
        }

        private static float Resistance(ArmorComponent a)
        {
            float pct = 100f;
            var r = a.Repairable;
            if (r != null && r.MaxDurability > 0.01f) pct = Mathf.Clamp(r.Durability / r.MaxDurability * 100f, 0f, 100f);
            if (r != null && r.Durability <= 0f) return 0f;
            float f = (121f - 5000f / (45f + 2f * pct)) / 100f;
            return a.ArmorClass * 10f * Mathf.Max(0f, f);
        }

        private static float Hit(float dmg, float pen, int pellets, ZoneArmor armor)
        {
            dmg *= pellets > 1 ? pellets * 0.6f : 1f;
            if (armor.Resist <= 0f) return dmg;
            if (pen >= armor.Resist) return dmg * 0.9f;
            return dmg * Mathf.Clamp01(armor.Blunt);
        }

        private static ArmorCache ArmorFor(Player p, float now)
        {
            if (!_armor.TryGetValue(p, out var arm) || now - arm.Time > 0.5f)
            {
                arm = new ArmorCache { Time = now };
                Armor(p, out arm.Head, out arm.Neck, out arm.Chest);
                if (_armor.Count > 64) _armor.Clear();
                _armor[p] = arm;
            }
            return arm;
        }

        // Auto shoot

        private static bool _pulled;
        private static bool _pullFrame;

        private static void AutoShoot()
        {
            var me = GameState.Local;
            var fc = me?.HandsController as Player.FirearmController;
            bool want = false;
            if (_cfg.AutoShoot && Allowed && fc != null && !MenuSystem.IsOpen && !Cameras.FreeCamFeature.Active && AimFeature.SilentAimOn &&
                (_cfg.AutoShootMode == ShootMode.Always || (_cfg.AutoShootKey != KeyCode.None && Hotkey.Held(_cfg.AutoShootKey))))
            {
                var target = AimFeature.SilentTarget;
                var cam = GameCamera.Current;
                if (target != null && cam != null && target.HealthController != null && target.HealthController.IsAlive)
                {
                    if (AimFeature.SilentWall) want = true;
                    else
                    {
                        CameraOverride.GamePose(cam, out var eye, out _);
                        want = AimFeature.VisibleCheckOn || AimFeature.Visible(eye, AimFeature.SilentBonePos);
                        if (want && (LethalOnlyOn || MinDamageOn))
                            want = LethalAt(target, Vector3.Distance(eye, AimFeature.SilentBonePos), AimFeature.SilentBone);
                    }
                }
            }

            if (!want)
            {
                Release(fc);
                return;
            }

            try
            {
                var mode = fc.Item.SelectedFireMode;
                bool hold = mode == Weapon.EFireMode.fullauto || mode == Weapon.EFireMode.burst;
                if (hold)
                {
                    if (!fc.IsTriggerPressed) fc.SetTriggerPressed(true);
                    _pulled = true;
                }
                else if (_pullFrame)
                {
                    fc.SetTriggerPressed(false);
                    _pullFrame = false;
                }
                else
                {
                    fc.SetTriggerPressed(true);
                    _pulled = _pullFrame = true;
                }
            }
            catch (Exception ex) { Log.ErrorOnce("rage.autoshoot", ex); Release(fc); }
        }

        private static void Release(Player.FirearmController fc)
        {
            if (!_pulled) return;
            _pulled = _pullFrame = false;
            try
            {
                if (fc != null && !Input.GetKey(KeyCode.Mouse0)) fc.SetTriggerPressed(false);
            }
            catch { }
        }

        // Anti aim

        private struct Saved { public Transform T; public Vector3 Pos; public Quaternion Rot; public Vector3 WrittenPos; public Quaternion WrittenRot; }
        private struct Pose { public Transform T; public Vector3 Pos; public Quaternion Rot; }
        private static readonly List<Saved> _saved = new List<Saved>(128);
        private static readonly HashSet<Transform> _savedSet = new HashSet<Transform>();
        private static readonly List<Pose> _pins = new List<Pose>(8);
        private static readonly List<Transform> _skel = new List<Transform>(96);
        private static readonly List<Pose> _still = new List<Pose>(96);
        private static Vector3 _gunRelPos;
        private static Quaternion _gunRelRot = Quaternion.identity;
        private static bool _haveGunRel;
        private static readonly Transform[] _spines = new Transform[3];
        private static Transform _pelvis, _ribcage;
        private static Player _bonesOf;
        private static bool _antiAimOn, _shownThisFrame;
        private static float _spin, _nextFlip, _yaw, _pitch;
        private static bool _flip;
        private static int _anglesFrame = -1;

        public static bool PoseOn => _saved.Count > 0;

        public static bool MovedByPose(Transform t) =>
            t != null && _saved.Count > 0 && _pelvis != null && t.IsChildOf(_pelvis) && !Kept(t);

        private sealed class PosePatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.VisualPass));

            [PatchPrefix, HarmonyPriority(Priority.First)]
            private static void Prefix(Player __instance)
            {
                if (_saved.Count == 0 || !ReferenceEquals(__instance, GameState.Local)) return;
                PutBack(false);
            }

            [PatchPostfix, HarmonyPriority(Priority.Last)]
            private static void Postfix(Player __instance)
            {
                if (!ReferenceEquals(__instance, GameState.Local)) return;
                _shownThisFrame = false;
                if (!_antiAimOn || !OwnBody.Showing || !GameState.Alive(__instance)) return;
                try { _shownThisFrame = Apply(__instance, true); }
                catch (Exception ex) { Log.ErrorOnce("rage.antiaim", ex); }
            }
        }

        private static void PutBack(bool always)
        {
            for (int i = _saved.Count - 1; i >= 0; i--)
            {
                var s = _saved[i];
                try
                {
                    if (s.T == null) continue;
                    if (always || (s.T.localPosition == s.WrittenPos && (Quaternion)s.T.localRotation == s.WrittenRot))
                        s.T.SetLocalPositionAndRotation(s.Pos, s.Rot);
                }
                catch { }
            }
            _saved.Clear();
            _savedSet.Clear();
        }

        private static void OnFrameEnded()
        {
            if (_shownThisFrame) { _shownThisFrame = false; PutBack(true); }
            var me = GameState.Local;
            if (_antiAimOn && me != null && _saved.Count == 0 && GameState.Alive(me))
            {
                try { Apply(me, false); }
                catch (Exception ex) { Log.ErrorOnce("rage.antiaim.hitbox", ex); }
            }
        }

        private static float _interactUntil;

        private static bool Interacting(Player me)
        {
            if (me == null) return false;
            try
            {
                var st = me.MovementContext?.CurrentState;
                if (st != null)
                    switch (st.Name)
                    {
                        case EPlayerState.Pickup: case EPlayerState.Loot: case EPlayerState.BreachDoor:
                        case EPlayerState.Open: case EPlayerState.Close: case EPlayerState.Unlock:
                        case EPlayerState.DoorInteraction: case EPlayerState.Approach: case EPlayerState.Plant:
                        case EPlayerState.ClimbOver: case EPlayerState.ClimbUp:
                        case EPlayerState.VaultingFallDown: case EPlayerState.VaultingLanding:
                            _interactUntil = Time.time + 0.4f;
                            break;
                    }
            }
            catch { }
            return Time.time < _interactUntil;
        }

        private static bool Apply(Player me, bool shown)
        {
            Angles(me);
            if (!Bones(me)) return false;
            var bones = me.PlayerBones;

            _pins.Clear();
            Pin(me.CameraPosition);
            Pin(bones.LootRaycastOrigin);
            if (!shown && bones.Upperarms != null) foreach (var t in bones.Upperarms) Pin(t);
            Transform gun = shown ? me.ProceduralWeaponAnimation?.HandsContainer?.WeaponRootAnim : null;
            if (gun != null && gun.IsChildOf(_pelvis)) gun = null;

            foreach (var t in _skel) Save(t);
            foreach (var p in _pins) Save(p.T);
            if (gun != null) Save(gun);

            if (Still(me) || _still.Count != _skel.Count)
            {
                _still.Clear();
                foreach (var t in _skel) _still.Add(new Pose { T = t, Pos = t.localPosition, Rot = t.localRotation });
                var liveGun = me.ProceduralWeaponAnimation?.HandsContainer?.WeaponRootAnim;
                _haveGunRel = liveGun != null && _ribcage != null && !liveGun.IsChildOf(_pelvis);
                if (_haveGunRel)
                {
                    _gunRelPos = _ribcage.InverseTransformPoint(liveGun.position);
                    _gunRelRot = Quaternion.Inverse(_ribcage.rotation) * liveGun.rotation;
                }
            }
            else
                foreach (var p in _still)
                    if (p.T != null && !Kept(p.T)) p.T.SetLocalPositionAndRotation(p.Pos, p.Rot);

            Quaternion turn = Quaternion.AngleAxis(_yaw, Vector3.up);
            if (Mathf.Abs(_yaw) > 0.01f) _pelvis.rotation = turn * _pelvis.rotation;
            if (Mathf.Abs(_pitch) > 0.01f)
            {
                Vector3 right = turn * me.Transform.right;
                right.y = 0f;
                if (right.sqrMagnitude > 1e-4f)
                {
                    var bend = Quaternion.AngleAxis(_pitch / 3f, right.normalized);
                    foreach (var t in _spines) if (t != null) t.rotation = bend * t.rotation;
                }
            }

            foreach (var p in _pins) p.T.SetPositionAndRotation(p.Pos, p.Rot);

            if (gun != null && _ribcage != null && _haveGunRel)
                gun.SetPositionAndRotation(_ribcage.TransformPoint(_gunRelPos), _ribcage.rotation * _gunRelRot);

            for (int i = 0; i < _saved.Count; i++)
            {
                var s = _saved[i];
                if (s.T == null) continue;
                s.WrittenPos = s.T.localPosition; s.WrittenRot = s.T.localRotation;
                _saved[i] = s;
            }
            return true;
        }

        private static bool Still(Player me)
        {
            try
            {
                var mc = me.MovementContext;
                Vector3 v = me.Velocity; v.y = 0f;
                return mc != null && mc.IsGrounded && v.sqrMagnitude < 0.04f && Mathf.Abs(mc.Pitch) < 12f && Mathf.Abs(mc.SmoothedTilt) < 0.5f;
            }
            catch { return false; }
        }

        private static bool Kept(Transform t)
        {
            foreach (var p in _pins) if (t.IsChildOf(p.T)) return true;
            return false;
        }

        private static bool Bones(Player me)
        {
            if (_bonesOf == me && _pelvis != null) return true;
            _bonesOf = me; _skel.Clear(); _still.Clear(); _haveGunRel = false;
            var bones = me.PlayerBones;
            _pelvis = bones?.Pelvis?.Original;
            if (_pelvis == null) return false;
            _ribcage = bones.Ribcage?.Original;
            _spines[0] = _pelvis.Find("Base HumanSpine1");
            _spines[1] = _spines[0] != null ? _spines[0].Find("Base HumanSpine2") : null;
            _spines[2] = _spines[1] != null ? _spines[1].Find("Base HumanSpine3") : null;
            foreach (var t in _pelvis.GetComponentsInChildren<Transform>(true))
                if (t == _pelvis || t.name.StartsWith("Base Human", StringComparison.Ordinal)) _skel.Add(t);
            return true;
        }

        private static void Pin(Transform t)
        {
            if (t == null || _pelvis == null || !t.IsChildOf(_pelvis)) return;
            foreach (var p in _pins) if (p.T == t || t.IsChildOf(p.T)) return;
            _pins.Add(new Pose { T = t, Pos = t.position, Rot = t.rotation });
        }

        private static void Save(Transform t)
        {
            if (t == null || !_savedSet.Add(t)) return;
            _saved.Add(new Saved { T = t, Pos = t.localPosition, Rot = t.localRotation });
        }

        private static void Angles(Player me)
        {
            if (_anglesFrame == Time.frameCount) return;
            _anglesFrame = Time.frameCount;

            var target = AimFeature.SilentTarget;
            if (target != null && (_pulled || Time.time - AimFeature.LastSilentShot < 0.3f))
            {
                try
                {
                    Vector3 fwd = me.Transform.forward, to = target.Transform.position - me.Transform.position;
                    fwd.y = 0f; to.y = 0f;
                    if (fwd.sqrMagnitude > 1e-4f && to.sqrMagnitude > 1e-4f)
                    {
                        _yaw = Vector3.SignedAngle(fwd, to, Vector3.up);
                        _pitch = 0f;
                        return;
                    }
                }
                catch { }
            }

            float now = Time.time;
            if (now >= _nextFlip) { _flip = !_flip; _nextFlip = now + 1f / Mathf.Clamp(_cfg.JitterSpeed, 1f, 60f); }
            switch (_cfg.Yaw)
            {
                case YawMode.Static: _yaw = _cfg.YawOffset; break;
                case YawMode.Jitter: _yaw = _cfg.YawOffset + (_flip ? 0.5f : -0.5f) * _cfg.JitterRange; break;
                case YawMode.Spin:
                    _spin = Mathf.Repeat(_spin + _cfg.SpinSpeed * Time.deltaTime, 360f);
                    _yaw = _spin;
                    break;
                default: _yaw = 0f; break;
            }
            switch (_cfg.Pitch)
            {
                case PitchMode.Down: _pitch = 80f; break;
                case PitchMode.Up: _pitch = -60f; break;
                case PitchMode.Jitter: _pitch = _flip ? 80f : -60f; break;
                default: _pitch = 0f; break;
            }
        }

        // Frame

        public override void Update()
        {
            Hotkey.Toggle(_cfg.AntiAimKey, ref _cfg.AntiAim, "Anti-aim");
            Hotkey.Toggle(_cfg.AutoWallKey, ref _cfg.AutoWall, "Auto-wall");
            _antiAimOn = _cfg.AntiAim && Allowed && (_cfg.Yaw != YawMode.Off || _cfg.Pitch != PitchMode.Off) && !Interacting(GameState.Local);
            AimFeature.SilentFilter = (LethalOnlyOn || MinDamageOn) && Allowed ? Killable : (Func<PlayerState, bool>)null;
            AimFeature.Multipoint = _cfg.Multipoint && Allowed;
            AimFeature.AutoWall = _cfg.AutoWall && Allowed;
            if (!GameState.InRaid) { _lethal.Clear(); _armor.Clear(); _pelvis = _ribcage = null; _bonesOf = null; _saved.Clear(); _savedSet.Clear(); _skel.Clear(); _still.Clear(); _haveGunRel = false; }
            else if (!_antiAimOn && _saved.Count > 0) PutBack(false);

            try { AutoShoot(); }
            catch (Exception ex) { Log.ErrorOnce("rage.update", ex); }
        }

        public override void Draw2D()
        {
            if (!_cfg.SilentFovOn || !_cfg.ShowSilentFov || !Allowed || !AimFeature.SilentAimOn || Cameras.FreeCamFeature.Active) return;
            var cam = GameCamera.Current;
            float deg = FovDegrees;
            if (cam == null || deg >= 85f) return;
            float r = Mathf.Tan(deg * Mathf.Deg2Rad) / Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * (Screen.height * 0.5f);
            if (r > Screen.height * 1.5f) return;
            Overlay2D.Circle(Overlay2D.Center, r, _cfg.SilentFovColor, 1.2f, 0, false);
        }

        public override void ListActive(List<string> into)
        {
            if (!Allowed) return;
            if (_cfg.SilentFovOn && AimFeature.SilentAimOn) into.Add(_cfg.SilentFov >= 119.5f ? "silent fov 360" : "silent fov " + Mathf.RoundToInt(FovDegrees * 2f));
            if (_cfg.AutoShoot) into.Add("auto shoot");
            if (_cfg.LethalShot) into.Add("lethal shot");
            if (LethalOnlyOn) into.Add("lethal only");
            if (MinDamageOn) into.Add("min damage " + Mathf.RoundToInt(_cfg.MinDamage));
            if (_cfg.Multipoint && AimFeature.SilentAimOn) into.Add("multipoint");
            if (_cfg.AutoWall && AimFeature.SilentAimOn) into.Add("auto-wall");
            if (_cfg.BodyAimLethal) into.Add("lethal body aim");
            if (_antiAimOn) into.Add("anti-aim");
        }

        // Menu

        public override void DrawMenu(Ui ui)
        {
            AimFeature.DrawSilentAim(ui);
            ui.Tip("A wider FOV for silent aim only (120 = all around)");
            ui.Toggle("Silent aim FOV", ref _cfg.SilentFovOn);
            using (ui.Disabled(!_cfg.SilentFovOn))
            {
                ui.Slider("Silent FOV", ref _cfg.SilentFov, 1f, 120f, 0, "");
                ui.Toggle("Show silent FOV circle", ref _cfg.ShowSilentFov);
                using (ui.Disabled(!_cfg.ShowSilentFov)) ui.ColorPicker("Silent FOV color", ref _cfg.SilentFovColor);
            }

            ui.Separator();
            ui.Tip("Fires whenever silent aim has a target");
            ui.Toggle("Auto shoot", ref _cfg.AutoShoot);
            using (ui.Disabled(!_cfg.AutoShoot))
            {
                ui.Enum("Auto shoot mode", ref _cfg.AutoShootMode);
                using (ui.Disabled(_cfg.AutoShootMode != ShootMode.Hold)) ui.Keybind("Auto shoot key", ref _cfg.AutoShootKey);
            }
            ui.Tip("Aim where this round kills (head, neck or thorax)");
            ui.Toggle("Lethal shot", ref _cfg.LethalShot);
            using (ui.Disabled(_cfg.MinDamageOverride))
            {
                ui.Tip(_cfg.MinDamageOverride ? "Off while Min damage override is on"
                    : "Only target players this round can kill");
                ui.Toggle("Lethal only", ref _cfg.LethalOnly);
            }
            ui.Tip("Only target players this round hurts by at least Min damage");
            ui.Toggle("Min damage override", ref _cfg.MinDamageOverride);
            using (ui.Disabled(!_cfg.MinDamageOverride)) ui.Slider("Min damage", ref _cfg.MinDamage, 1f, 150f, 0, " HP");
            ui.Tip("Aim at the thorax when a thorax hit kills");
            ui.Toggle("Body aim when lethal", ref _cfg.BodyAimLethal);
            ui.Tip("Aim at edges and limbs when every bone is covered");
            ui.Toggle("Multipoint", ref _cfg.Multipoint);
            ui.Tip(AimFeature.VisibleCheckOn
                ? "Shoot through cover your round can pen (follows min damage)"
                : "Needs the visible check in the Aim section");
            using (ui.Disabled(!AimFeature.VisibleCheckOn)) ui.Toggle("Auto-wall", ref _cfg.AutoWall, ref _cfg.AutoWallKey);

            ui.Separator();
            ui.Tip("Turns your body and hitboxes away from where you look");
            ui.Toggle("Anti-aim", ref _cfg.AntiAim, ref _cfg.AntiAimKey);
            using (ui.Disabled(!_cfg.AntiAim))
            {
                ui.Enum("Yaw", ref _cfg.Yaw);
                using (ui.Disabled(_cfg.Yaw == YawMode.Off || _cfg.Yaw == YawMode.Spin)) ui.Slider("Yaw offset", ref _cfg.YawOffset, -180f, 180f, 0, "°");
                using (ui.Disabled(_cfg.Yaw != YawMode.Jitter)) ui.Slider("Jitter range", ref _cfg.JitterRange, 0f, 180f, 0, "°");
                using (ui.Disabled(_cfg.Yaw != YawMode.Spin)) ui.Slider("Spin speed", ref _cfg.SpinSpeed, 60f, 3600f, 0, "°/s");
                ui.Enum("Pitch", ref _cfg.Pitch);
                ui.Tip("How often jitter (yaw or pitch) switches sides");
                using (ui.Disabled(_cfg.Yaw != YawMode.Jitter && _cfg.Pitch != PitchMode.Jitter)) ui.Slider("Jitter speed", ref _cfg.JitterSpeed, 1f, 60f, 0, "/s");
            }
        }
    }
}
