using System;
using System.Collections.Generic;
using Bliss.Core;
using Bliss.Features.Esp;
using Bliss.Game;
using Bliss.Menu;
using Bliss.Render;
using EFT;
using System.Reflection;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Z = EBodyPartColliderType;

namespace Bliss.Features.Aim
{
    [Order(70)]
    public sealed class AimFeature : Feature
    {
        public enum AimBone { Head, Neck, Chest, Stomach, Pelvis, Nearest }
        public enum Priority { Crosshair, Distance }
        public enum Mode { Off, Hold, Toggle, Always }
        public enum BodyPart { Chest, Stomach, Pelvis }

        [Flags]
        public enum Kinds { Pmc = 1, Scav = 2, Boss = 4, Raider = 8, Cultist = 16, Players = 32 }

        [Flags]
        public enum Part
        {
            Head = 1, Eyes = 2, Jaw = 4, Ears = 8, Neck = 16, Chest = 32, ChestSides = 64, Stomach = 128, Pelvis = 256,
            Shoulders = 512, UpperArms = 1024, Forearms = 2048, Thighs = 4096, Calves = 8192, LeastArmor = 16384,
        }

        public sealed class Config
        {
            public float Fov = 8f;
            public bool ShowFov = true;
            public Color FovColor = Hex.Parse("#A66FFE");
            public float FovWidth = 1.2f;
            public int Targets = (int)(Kinds.Pmc | Kinds.Scav | Kinds.Boss | Kinds.Raider | Kinds.Cultist | Kinds.Players);
            public float MaxDistance = 400f;
            public int AimbotBones = (int)Part.Head;
            public AimBone Bone = AimBone.Head;
            public bool BodyAim;
            public KeyCode BodyAimKey = KeyCode.None;
            public int BodyAimBones = (int)Part.Chest;
            public BodyPart BodyBone = BodyPart.Chest;
            public float BodyIfHelmet;
            public Priority Priority = Priority.Crosshair;
            public bool VisibleOnly = true;
            public bool Fallback = true;
            public bool FallbackLimbs = true;
            public bool LockTarget = true;
            public bool Lead = true;
            public bool Drop = true;
            public bool TargetLine;
            public Color TargetLineColor = Hex.Parse("#FF4A4A");

            public Mode Aimbot = Mode.Off;
            public KeyCode AimbotKey = KeyCode.Mouse1;
            public float Smoothing = 35f;

            public bool SilentAim;
            public KeyCode SilentAimKey = KeyCode.None;
        }

        private static Config _cfg = new Config();
        public override string Id => "aim";
        public override object Settings => _cfg;
        public override string MenuCard => "Aim";

        public static Player Target { get; private set; }

        public static Player SilentTarget { get; private set; }
        public static Vector3 SilentPoint { get; private set; }
        public static Bone SilentBone { get; private set; }
        public static Vector3 SilentBonePos { get; private set; }
        public static bool SilentWall { get; private set; }
        private static Vector3 _silentOffset;
        public static bool SilentAimOn => _cfg.SilentAim;
        public static bool VisibleCheckOn => _cfg.VisibleOnly;

        public static Func<float> SilentFov;
        public static Func<PlayerState, Bone?> BoneOverride;
        public static Func<PlayerState, bool> SilentFilter;
        public static bool Multipoint;
        public static bool AutoWall;
        public static Func<PlayerState, Bone, float, float, bool> WallRule;

        public static float FovRadiusPx { get; private set; }

        private bool _toggled;
        private bool _aimbotActive;
        private static float _lastShotSpeed = 800f;
        private static Spot _aim;
        private static bool _haveAimPoint, _raidLeftovers;

        public override void ListActive(System.Collections.Generic.List<string> into)
        {
            if (!GameState.CombatAllowed) return;
            if (_cfg.Aimbot != Mode.Off) into.Add("aimbot");
            if (_cfg.SilentAim) into.Add("silent aim");
            if (_cfg.BodyAim && (_cfg.Aimbot != Mode.Off || _cfg.SilentAim)) into.Add("body aim");
        }

        private bool AnyAim => _cfg.Aimbot != Mode.Off || _cfg.SilentAim;

        // Setup

        public override void Init()
        {
            Ballistics.Install();
            SpiritHits.Install();
            Hooks.Enable(new ShotPatch());
            Hooks.Enable(new OwnBodyPatch());
        }

        // Frame

        private bool Allowed =>
            GameState.InRaid && GameState.CombatAllowed && !MenuSystem.IsOpen && !Cameras.FreeCamFeature.Active;

        public override void Update()
        {
            Hotkey.Toggle(_cfg.BodyAimKey, ref _cfg.BodyAim, "Body aim");
            Hotkey.Toggle(_cfg.SilentAimKey, ref _cfg.SilentAim, "Silent aim");

            switch (_cfg.Aimbot)
            {
                case Mode.Hold: _aimbotActive = _cfg.AimbotKey == KeyCode.None || Hotkey.Held(_cfg.AimbotKey); break;
                case Mode.Toggle:
                    if (Hotkey.Down(_cfg.AimbotKey) && !MenuSystem.IsOpen) _toggled = !_toggled;
                    _aimbotActive = _toggled;
                    break;
                case Mode.Always: _aimbotActive = true; break;
                default: _aimbotActive = false; _toggled = false; break;
            }

            if (GameState.InRaid) _raidLeftovers = true;
            else if (_raidLeftovers) { _raidLeftovers = false; Ballistics.Clear(); ArmorZones.Clear(); }

            if (!Allowed || !AnyAim)
            {
                SetTarget(null); ClearSilent(); FovRadiusPx = 0f;
                if (_evals.Count > 0) _evals.Clear();
                if (_aimbotEvals.Count > 0) _aimbotEvals.Clear();
                return;
            }

            try
            {
                SelectTarget();
                if (_aimbotActive && Target != null) Steer();
            }
            catch (Exception ex) { Log.ErrorOnce("aim.update", ex); SetTarget(null); ClearSilent(); }
        }

        private static void SetSilent(Player p, in Spot spot)
        {
            SilentTarget = p;
            SilentPoint = spot.Point; SilentBone = spot.Bone; SilentBonePos = spot.Pos;
            _silentOffset = spot.Offset;
            SilentWall = p != null && spot.Wall;
        }

        private static void ClearSilent() => SetSilent(null, default);

        private static void SetTarget(Player p)
        {
            Target = p;
            EspFeature.Target = p;
            if (p == null) _haveAimPoint = false;
        }

        // Target selection

        private static readonly Bone[] NearestBones = { Bone.Head, Bone.Neck, Bone.Spine3, Bone.Spine1, Bone.Pelvis };
        private static readonly Bone[] LimbBones =
            { Bone.LUpperarm, Bone.RUpperarm, Bone.LThigh2, Bone.RThigh2, Bone.LForearm, Bone.RForearm, Bone.LCalf, Bone.RCalf };

        private const int WallBudget = 2;
        private static int _wallBudget;

        private void SelectTarget()
        {
            var cam = GameCamera.Current;
            if (cam == null) { SetTarget(null); ClearSilent(); return; }
            CameraOverride.GamePose(cam, out var origin, out var rot);
            Vector3 fwd = rot * Vector3.forward;
            _wallBudget = WallBudget;
            bool aimbot = _cfg.Aimbot != Mode.Off;
            SelectMain(origin, fwd, aimbot);

            float sfov = SilentFov != null ? SilentFov() : 0f;
            var filter = SilentFilter;
            bool wall = AutoWall && _cfg.VisibleOnly;
            bool mainOk = Target != null && _haveAimPoint && (filter == null || SilentOk(filter, FindState(Target)));
            if (!_cfg.SilentAim) { ClearSilent(); return; }
            if (mainOk && !aimbot) { SetSilent(Target, _aim); return; }
            if (mainOk)
            {
                var cur = FindState(Target);
                if (cur != null && Evaluate(cur, origin, fwd, false, false, out var own)) { SetSilent(Target, own); return; }
            }
            if (aimbot || sfov > _cfg.Fov || filter != null || wall)
            {
                float fov = Mathf.Max(sfov, _cfg.Fov);
                var best = Pick(origin, fwd, fov, false, false, out var spot, filter);
                if (best == null && wall) best = Pick(origin, fwd, fov, true, false, out spot, filter);
                if (best != null) SetSilent(best.Player, spot); else ClearSilent();
            }
            else ClearSilent();
        }

        private void SelectMain(Vector3 origin, Vector3 fwd, bool aimbot)
        {
            if (_cfg.LockTarget && _aimbotActive && Target != null)
            {
                var cur = FindState(Target);
                if (cur != null && Eligible(cur) && Evaluate(cur, origin, fwd, false, aimbot, out var kept) && kept.Angle <= _cfg.Fov * 1.5f)
                {
                    _aim = kept; _haveAimPoint = true;
                    return;
                }
            }

            var best = Pick(origin, fwd, _cfg.Fov, false, aimbot, out var spot);
            SetTarget(best?.Player);
            _aim = spot;
            _haveAimPoint = best != null;
        }

        private readonly List<KeyValuePair<float, PlayerState>> _cands = new List<KeyValuePair<float, PlayerState>>(64);
        private static readonly Comparison<KeyValuePair<float, PlayerState>> ByKey = (a, b) => a.Key.CompareTo(b.Key);

        private static bool SilentOk(Func<PlayerState, bool> filter, PlayerState s)
        {
            if (s == null) return false;
            try { return filter(s); } catch (Exception ex) { Log.ErrorOnce("aim.silentfilter", ex); return true; }
        }

        private PlayerState Pick(Vector3 origin, Vector3 fwd, float fov, bool wall, bool aimbot, out Spot bestSpot, Func<PlayerState, bool> filter = null)
        {
            PlayerState best = null;
            float bestScore = float.MaxValue;
            bestSpot = default;
            bool byDistance = _cfg.Priority == Priority.Distance;

            _cands.Clear();
            foreach (var s in GameState.Players)
            {
                if (!Eligible(s)) continue;
                if (filter != null && !SilentOk(filter, s)) continue;
                float chest = Vector3.Angle(fwd, s.BonePos(Bone.Spine3) - origin);
                if (fov < 170f && chest > fov + 10f) continue;
                float slack = Mathf.Atan2(1.1f, Mathf.Max(0.3f, s.Distance)) * Mathf.Rad2Deg;
                _cands.Add(new KeyValuePair<float, PlayerState>(byDistance ? s.Distance : chest - slack, s));
            }
            _cands.Sort(ByKey);

            foreach (var kv in _cands)
            {
                if (kv.Key >= bestScore) break;
                var s = kv.Value;
                if (!Evaluate(s, origin, fwd, wall, aimbot, out var spot) || spot.Angle > fov) continue;
                float score = byDistance ? s.Distance : spot.Angle;
                if (score < bestScore) { bestScore = score; best = s; bestSpot = spot; }
            }
            return best;
        }

        private struct Spot
        {
            public Vector3 Pos;
            public Vector3 Point;
            public Vector3 Offset;
            public Bone Bone;
            public float Angle;
            public bool Wall;
        }

        private struct Eval
        {
            public int Frame;
            public bool Ok;
            public Spot Spot;
            public float BlockedUntil;
            public int WallFrame;
            public bool WallOk;
            public Spot WallSpot;
            public float WallUntil;
        }

        private readonly Dictionary<Player, Eval> _evals = new Dictionary<Player, Eval>();
        private readonly Dictionary<Player, Eval> _aimbotEvals = new Dictionary<Player, Eval>();

        private static float BlockedFor(PlayerState s) =>
            0.05f + Mathf.Clamp(s.Distance - 30f, 0f, 120f) / 1200f + UnityEngine.Random.value * 0.02f;
        private const float WallRecheck = 0.1f;

        private bool Evaluate(PlayerState s, Vector3 origin, Vector3 fwd, bool wall, bool aimbot, out Spot spot)
        {
            int frame = Time.frameCount;
            float now = Time.time;
            var evals = aimbot ? _aimbotEvals : _evals;
            bool have = evals.TryGetValue(s.Player, out var e), store = false;
            if (!have || !(e.Frame == frame || (!e.Ok && now < e.BlockedUntil)))
            {
                e.Ok = AimPointFor(s, origin, fwd, aimbot, out e.Spot);
                e.Frame = frame;
                e.BlockedUntil = e.Ok ? 0f : now + BlockedFor(s);
                store = true;
            }

            if (!e.Ok && wall && e.WallFrame != frame)
            {
                bool due = now >= e.WallUntil;
                if (due && _wallBudget > 0)
                {
                    _wallBudget--;
                    e.WallOk = WallPointFor(s, origin, fwd, out e.WallSpot);
                    e.WallUntil = now + WallRecheck;
                }
                else if (e.WallOk) e.WallSpot = Follow(s, origin, fwd, e.WallSpot);
                e.WallFrame = frame;
                store = true;
            }

            if (store)
            {
                if (evals.Count > 256) evals.Clear();
                evals[s.Player] = e;
            }
            if (e.Ok) { spot = e.Spot; return true; }
            spot = e.WallSpot;
            return wall && e.WallOk && e.WallFrame == frame;
        }

        private static PlayerState FindState(Player p)
        {
            foreach (var s in GameState.Players) if (s.Player == p) return s;
            return null;
        }

        private bool Eligible(PlayerState s)
        {
            if (s.Player == null || s.Distance > _cfg.MaxDistance || !Hitboxes.Hittable(s)) return false;
            Kinds bit;
            switch (s.Kind)
            {
                case PlayerKind.Pmc: bit = Kinds.Pmc; break;
                case PlayerKind.Scav: bit = Kinds.Scav; break;
                case PlayerKind.Boss: case PlayerKind.Follower: bit = Kinds.Boss; break;
                case PlayerKind.Raider: bit = Kinds.Raider; break;
                case PlayerKind.Cultist: bit = Kinds.Cultist; break;
                default: bit = Kinds.Players; break;
            }
            return (_cfg.Targets & (int)bit) != 0;
        }

        private static bool BodyAimOn(PlayerState s) =>
            _cfg.BodyAim && (_cfg.BodyIfHelmet < 0.5f || s.HeadArmorClass >= Mathf.RoundToInt(_cfg.BodyIfHelmet));

        private static AimBone WantedBone(PlayerState s)
        {
            if (BodyAimOn(s)) return AimBone.Chest + (int)_cfg.BodyBone;
            return _cfg.Bone;
        }

        private static Bone? OverrideFor(PlayerState s, bool aimbot)
        {
            Bone? over = null;
            try { over = BoneOverride?.Invoke(s); } catch (Exception ex) { Log.ErrorOnce("aim.override", ex); }
            return over;
        }

        private bool AimPointFor(PlayerState s, Vector3 origin, Vector3 fwd, bool aimbot, out Spot spot)
        {
            spot = default;
            spot.Angle = float.MaxValue;

            Bone? over = OverrideFor(s, aimbot);
            if (over.HasValue)
            {
                Vector3 c = Hitboxes.Center(s, over.Value);
                if (!_cfg.VisibleOnly || Visible(origin, c)) return Done(s, origin, fwd, over.Value, c, c, ref spot);
                if (Multipoint && EdgeOf(s, origin, over.Value, out var ep, out var ec)) return Done(s, origin, fwd, over.Value, ep, ec, ref spot);
            }

            if (aimbot) return PartPoint(s, origin, fwd, ref spot);

            AimBone bone = WantedBone(s);
            if (bone == AimBone.Nearest)
            {
                float best = float.MaxValue;
                Bone bb = Bone.Head;
                Vector3 bp = default;
                foreach (var b in NearestBones)
                {
                    Vector3 p = Hitboxes.Center(s, b);
                    float a = Vector3.Angle(fwd, p - origin);
                    if (a >= best) continue;
                    if (_cfg.VisibleOnly && !Visible(origin, p)) continue;
                    best = a; bp = p; bb = b;
                }
                if (best < float.MaxValue) return Done(s, origin, fwd, bb, bp, bp, ref spot);
                if (_cfg.VisibleOnly && Multipoint && MultipointFallback(s, origin, Bone.Head, false, out var mb, out var mp, out var mc))
                    return Done(s, origin, fwd, mb, mp, mc, ref spot);
                return false;
            }

            Bone want = ToBone(bone);
            Vector3 wp = Hitboxes.Center(s, want);
            if (!_cfg.VisibleOnly || Visible(origin, wp)) return Done(s, origin, fwd, want, wp, wp, ref spot);
            if (_cfg.Fallback && FallbackPoint(s, origin, want, out var fb, out var fp)) return Done(s, origin, fwd, fb, fp, fp, ref spot);
            if (Multipoint && MultipointFallback(s, origin, want, _cfg.Fallback && _cfg.FallbackLimbs, out var xb, out var xp, out var xc))
                return Done(s, origin, fwd, xb, xp, xc, ref spot);
            return false;
        }

        private static bool Done(PlayerState s, Vector3 origin, Vector3 fwd, Bone b, Vector3 pos, Vector3 center, ref Spot spot)
        {
            spot.Bone = b;
            spot.Pos = pos;
            spot.Offset = pos - center;
            spot.Angle = Vector3.Angle(fwd, pos - origin);
            spot.Point = Lead(s, origin, pos);
            spot.Wall = false;
            return true;
        }

        private static Spot Follow(PlayerState s, Vector3 origin, Vector3 fwd, Spot spot)
        {
            spot.Pos = Hitboxes.Center(s, spot.Bone) + spot.Offset;
            spot.Angle = Vector3.Angle(fwd, spot.Pos - origin);
            spot.Point = Lead(s, origin, spot.Pos);
            return spot;
        }

        private static bool FallbackPoint(PlayerState s, Vector3 origin, Bone want, out Bone used, out Vector3 pos)
        {
            int at = Array.IndexOf(NearestBones, want);
            if (at < 0) at = 0;
            for (int d = 1; d < NearestBones.Length; d++)
                for (int side = -1; side <= 1; side += 2)
                {
                    int i = at + side * d;
                    if (i < 0 || i >= NearestBones.Length) continue;
                    if (TryBone(s, origin, NearestBones[i], out pos)) { used = NearestBones[i]; return true; }
                }
            if (_cfg.FallbackLimbs)
                foreach (var b in LimbBones)
                    if (TryBone(s, origin, b, out pos)) { used = b; return true; }
            used = want; pos = default;
            return false;
        }

        private static bool TryBone(PlayerState s, Vector3 origin, Bone b, out Vector3 pos)
        {
            pos = Hitboxes.Center(s, b);
            return Visible(origin, pos);
        }

        // Aimbot parts

        private const int HeadParts = (int)(Part.Head | Part.Eyes | Part.Jaw | Part.Ears | Part.Neck);
        private const int AllParts = (int)Part.LeastArmor - 1;
        private static readonly Bone[] Areas =
        {
            Bone.Head, Bone.Head, Bone.Head, Bone.Head, Bone.Neck, Bone.Spine3, Bone.Spine3, Bone.Spine1, Bone.Pelvis,
            Bone.Spine3, Bone.Spine3, Bone.Spine3, Bone.Pelvis, Bone.Pelvis,
        };

        private struct Cand
        {
            public Bone Bone;
            public Vector3 Pos;
            public float Armor, Angle;
            public bool Outside;
        }

        private static readonly List<Cand> _parts = new List<Cand>(24);
        private static readonly Comparison<Cand> ByAngle = (a, b) => a.Angle.CompareTo(b.Angle);
        private static readonly Comparison<Cand> ByArmor = (a, b) =>
            a.Outside != b.Outside ? a.Outside.CompareTo(b.Outside)
            : a.Armor != b.Armor ? a.Armor.CompareTo(b.Armor)
            : a.Angle.CompareTo(b.Angle);
        private static Vector3 _partOrigin, _partFwd;
        private static float[] _partArmor;

        internal static int PartsFrom(string old)
        {
            switch (old)
            {
                case "Neck": return (int)Part.Neck;
                case "Chest": return (int)Part.Chest;
                case "Stomach": return (int)Part.Stomach;
                case "Pelvis": return (int)Part.Pelvis;
                case "Nearest": return (int)(Part.Head | Part.Neck | Part.Chest | Part.Stomach | Part.Pelvis);
                default: return (int)Part.Head;
            }
        }

        private static int WantedParts(PlayerState s)
        {
            int m = BodyAimOn(s) ? _cfg.BodyAimBones : _cfg.AimbotBones;
            if ((m & AllParts) == 0) m = (m & (int)Part.LeastArmor) != 0 ? m | AllParts : (int)Part.Head;
            return m;
        }

        private bool PartPoint(PlayerState s, Vector3 origin, Vector3 fwd, ref Spot spot)
        {
            int m = WantedParts(s);
            bool least = (m & (int)Part.LeastArmor) != 0;
            _partOrigin = origin; _partFwd = fwd;
            _partArmor = least && s.Player != null ? ArmorZones.Of(s.Player) : null;
            bool back = least && Behind(s, origin);
            _parts.Clear();

            if (Has(m, Part.Head)) Add(Bone.Head, Hitboxes.Center(s, Bone.Head), Z.HeadCommon, Z.ParietalHead, back ? Z.BackHead : Z.None);
            if (Has(m, Part.Eyes)) AddZone(s, Z.Eyes);
            if (Has(m, Part.Jaw)) AddZone(s, Z.Jaw);
            if (Has(m, Part.Ears)) AddZone(s, Z.Ears);
            if (Has(m, Part.Neck)) Add(Bone.Neck, Hitboxes.Center(s, Bone.Neck), back ? Z.NeckBack : Z.NeckFront);
            if (Has(m, Part.Chest)) Add(Bone.Spine3, Hitboxes.Center(s, Bone.Spine3), back ? Z.SpineTop : Z.RibcageUp);
            if (Has(m, Part.ChestSides)) { AddZone(s, Z.LeftSideChestUp); AddZone(s, Z.RightSideChestUp); }
            if (Has(m, Part.Stomach)) Add(Bone.Spine1, Hitboxes.Center(s, Bone.Spine1), back ? Z.SpineDown : Z.RibcageLow);
            if (Has(m, Part.Pelvis)) Add(Bone.Pelvis, Hitboxes.Center(s, Bone.Pelvis), back ? Z.PelvisBack : Z.Pelvis);
            if (Has(m, Part.Shoulders))
            {
                Add(Bone.LUpperarm, Hitboxes.EndOf(s, Bone.LUpperarm, Bone.LCollar, out _), Z.LeftUpperArm);
                Add(Bone.RUpperarm, Hitboxes.EndOf(s, Bone.RUpperarm, Bone.RCollar, out _), Z.RightUpperArm);
            }
            if (Has(m, Part.UpperArms)) { AddBone(s, Bone.LUpperarm, Z.LeftUpperArm); AddBone(s, Bone.RUpperarm, Z.RightUpperArm); }
            if (Has(m, Part.Forearms)) { AddBone(s, Bone.LForearm, Z.LeftForearm); AddBone(s, Bone.RForearm, Z.RightForearm); }
            if (Has(m, Part.Thighs)) { AddBone(s, Bone.LThigh2, Z.LeftThigh); AddBone(s, Bone.RThigh2, Z.RightThigh); }
            if (Has(m, Part.Calves)) { AddBone(s, Bone.LCalf, Z.LeftCalf); AddBone(s, Bone.RCalf, Z.RightCalf); }

            _parts.Sort(least ? ByArmor : ByAngle);
            foreach (var c in _parts)
                if (!_cfg.VisibleOnly || Visible(origin, c.Pos)) return Done(s, origin, fwd, c.Bone, c.Pos, Hitboxes.Center(s, c.Bone), ref spot);

            Bone area = AreaOf(m);
            if (_cfg.Fallback)
            {
                if (TryBone(s, origin, area, out var ap)) return Done(s, origin, fwd, area, ap, ap, ref spot);
                if (FallbackPoint(s, origin, area, out var fb, out var fp)) return Done(s, origin, fwd, fb, fp, fp, ref spot);
            }
            if (Multipoint && MultipointFallback(s, origin, area, _cfg.Fallback && _cfg.FallbackLimbs, out var xb, out var xp, out var xc))
                return Done(s, origin, fwd, xb, xp, xc, ref spot);
            return false;
        }

        private static bool Has(int m, Part p) => (m & (int)p) != 0;

        private static void Add(Bone bone, Vector3 pos, Z a, Z b = Z.None, Z c = Z.None)
        {
            float armor = 0f;
            if (_partArmor != null)
                armor = Mathf.Round(Mathf.Max(ArmorZones.Get(_partArmor, a), Mathf.Max(ArmorZones.Get(_partArmor, b), ArmorZones.Get(_partArmor, c))));
            float angle = Vector3.Angle(_partFwd, pos - _partOrigin);
            _parts.Add(new Cand { Bone = bone, Pos = pos, Armor = armor, Angle = angle, Outside = angle > _cfg.Fov });
        }

        private static void AddBone(PlayerState s, Bone b, Z zone) => Add(b, Hitboxes.Center(s, b), zone);

        private static void AddZone(PlayerState s, Z zone)
        {
            Bone b = Hitboxes.BoneOf(zone) ?? Bone.Head;
            int n = Mathf.Max(1, Hitboxes.ZoneCount(s, zone));
            for (int i = 0; i < n; i++) Add(b, Hitboxes.ZoneCenter(s, zone, i), zone);
        }

        private static Bone AreaOf(int m)
        {
            for (int i = 0; i < Areas.Length; i++)
                if ((m & (1 << i)) != 0) return Areas[i];
            return Bone.Head;
        }

        private static bool Behind(PlayerState s, Vector3 origin)
        {
            try
            {
                var t = s.Player.Transform;
                Vector3 to = origin - t.position, f = t.forward;
                to.y = 0f; f.y = 0f;
                return Vector3.Dot(f, to) < 0f;
            }
            catch { return false; }
        }

        // Multipoint

        private static readonly Bone[] EdgeOrder = { Bone.Head, Bone.Spine3, Bone.Spine1, Bone.Pelvis };
        private static readonly Bone[] Ends = { Bone.LPalm, Bone.RPalm, Bone.LFoot, Bone.RFoot };
        private static readonly Bone[] EndLimbs = { Bone.LForearm, Bone.RForearm, Bone.LCalf, Bone.RCalf };

        private static bool MultipointFallback(PlayerState s, Vector3 origin, Bone want, bool limbsTried, out Bone used, out Vector3 pos, out Vector3 center)
        {
            if (EdgeOf(s, origin, want, out pos, out center)) { used = want; return true; }
            foreach (var b in EdgeOrder)
            {
                if (b == want) continue;
                if (EdgeOf(s, origin, b, out pos, out center)) { used = b; return true; }
            }
            if (!limbsTried)
                foreach (var b in LimbBones)
                    if (TryBone(s, origin, b, out pos)) { used = b; center = pos; return true; }
            for (int i = 0; i < Ends.Length; i++)
            {
                pos = Hitboxes.EndOf(s, EndLimbs[i], Ends[i], out center);
                if (Visible(origin, pos)) { used = EndLimbs[i]; return true; }
            }
            used = want; pos = center = default;
            return false;
        }

        private static bool EdgeOf(PlayerState s, Vector3 origin, Bone b, out Vector3 point, out Vector3 center)
        {
            point = center = default;
            var col = Hitboxes.Of(s, b);
            float side, top;
            Vector3 c;
            Bounds bounds = col != null ? col.bounds : default;
            if (col != null && bounds.extents.sqrMagnitude > 1e-6f)
            {
                c = bounds.center;
                Vector3 e = bounds.extents;
                side = Mathf.Max(0.03f, Mathf.Min(e.x, Mathf.Min(e.y, e.z)) * 0.8f);
                top = b == Bone.Head || b == Bone.Spine3 ? e.y * 0.7f : 0f;
            }
            else
            {
                col = null;
                switch (b)
                {
                    case Bone.Head: side = 0.06f; top = 0.07f; break;
                    case Bone.Neck: side = 0.035f; top = 0f; break;
                    case Bone.Spine3: side = 0.15f; top = 0.08f; break;
                    case Bone.Spine2: case Bone.Spine1: side = 0.13f; top = 0f; break;
                    case Bone.Pelvis: side = 0.13f; top = 0f; break;
                    default: return false;
                }
                c = s.BonePos(b);
            }
            center = c;
            Vector3 d = c - origin;
            if (d.sqrMagnitude < 1e-4f) return false;
            Vector3 right = Vector3.Cross(Vector3.up, d).normalized;
            if (right.sqrMagnitude < 0.5f) right = Vector3.right;
            Vector3 up = Vector3.Cross(d, right).normalized;
            if (Edge(col, origin, c, c + right * side, out point)) return true;
            if (Edge(col, origin, c, c - right * side, out point)) return true;
            if (top > 0f && Edge(col, origin, c, c + up * top, out point)) return true;
            return false;
        }

        private static bool Edge(Collider col, Vector3 origin, Vector3 center, Vector3 p, out Vector3 point)
        {
            if (col != null) p = Vector3.Lerp(col.ClosestPoint(p), center, 0.15f);
            point = p;
            return Visible(origin, p);
        }

        // Auto wall

        private static readonly Bone[] WallBones = { Bone.Head, Bone.Spine3, Bone.Spine1, Bone.Neck, Bone.Pelvis };
        private static readonly List<Bone> _wallOrder = new List<Bone>(8);

        private bool WallPointFor(PlayerState s, Vector3 origin, Vector3 fwd, out Spot spot)
        {
            spot = default;
            var them = s.Player?.Transform?.Original;
            if (them == null || !Ballistics.Current(out var round)) return false;
            var me = GameState.Local?.Transform?.Original;

            _wallOrder.Clear();
            Bone? over = OverrideFor(s, false);
            if (over.HasValue) _wallOrder.Add(over.Value);
            var wanted = WantedBone(s);
            if (wanted != AimBone.Nearest && !_wallOrder.Contains(ToBone(wanted))) _wallOrder.Add(ToBone(wanted));
            foreach (var b in WallBones) if (!_wallOrder.Contains(b)) _wallOrder.Add(b);

            var rule = WallRule;
            foreach (var b in _wallOrder)
            {
                Vector3 p = Hitboxes.Center(s, b);
                if (!Ballistics.Through(round, origin, p, me, them, out var w)) continue;
                Bone lands = Hitboxes.BoneOf(w.Hitbox) ?? b;
                bool ok;
                try { ok = rule == null || rule(s, lands, w.Damage, w.Pen); }
                catch (Exception ex) { Log.ErrorOnce("aim.wallrule", ex); ok = false; }
                if (!ok) continue;
                spot.Bone = b; spot.Pos = p; spot.Offset = Vector3.zero; spot.Wall = true;
                spot.Angle = Vector3.Angle(fwd, p - origin);
                spot.Point = Lead(s, origin, p);
                return true;
            }
            return false;
        }

        private static Bone ToBone(AimBone b)
        {
            switch (b)
            {
                case AimBone.Neck: return Bone.Neck;
                case AimBone.Chest: return Bone.Spine3;
                case AimBone.Stomach: return Bone.Spine1;
                case AimBone.Pelvis: return Bone.Pelvis;
                default: return Bone.Head;
            }
        }

        public static bool Visible(Vector3 from, Vector3 to) => !Physics.Linecast(from, to, GameState.LineOfSightMask, QueryTriggerInteraction.Ignore);

        private static Vector3 VelocityOf(Player p)
        {
            try
            {
                var v = p.Velocity;
                return v.sqrMagnitude < 400f ? v : Vector3.zero;
            }
            catch { return Vector3.zero; }
        }

        private static Vector3 Lead(PlayerState s, Vector3 origin, Vector3 pos)
        {
            if (!_cfg.Lead && !_cfg.Drop) return pos;
            float dist = Vector3.Distance(origin, pos), t, drop;
            if (Ballistics.Current(out var r)) Ballistics.Lookup(r, dist, out t, out drop, out _);
            else
            {
                t = _lastShotSpeed > 1f ? dist / _lastShotSpeed : 0f;
                drop = Weapons.WeaponFeature.NoDropOffOn ? 0f : 0.5f * 9.81f * t * t;
            }
            Vector3 p = pos;
            if (_cfg.Lead && !Weapons.WeaponFeature.InstantHitOn) p += VelocityOf(s.Player) * t;
            if (_cfg.Drop) p.y += drop;
            return p;
        }

        // Aimbot

        private void Steer()
        {
            var me = GameState.Local;
            var mc = me?.MovementContext;
            var cam = GameCamera.Current;
            if (mc == null || cam == null || !_haveAimPoint) return;

            Vector3 want = (_aim.Point - cam.transform.position).normalized;
            Vector3 have = cam.transform.forward;
            float dYaw = Mathf.DeltaAngle(Yaw(have), Yaw(want));
            float dPitch = Mathf.DeltaAngle(Pitch(have), Pitch(want));

            float k = _cfg.Smoothing <= 0.5f ? 1f : 1f - Mathf.Exp(-Mathf.Lerp(40f, 2f, _cfg.Smoothing / 100f) * Time.deltaTime);
            var rot = mc.Rotation;
            rot.x += dYaw * k;
            rot.y += dPitch * k;
            mc.Rotation = rot;
        }

        private static float Yaw(Vector3 d) => Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
        private static float Pitch(Vector3 d) => -Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) * Mathf.Rad2Deg;

        // Silent aim

        public static float LastSilentShot { get; private set; } = -10f;

        private sealed class OwnBodyPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(EFT.Ballistics.Shot), nameof(EFT.Ballistics.Shot.IsHitIgnored),
                new[] { typeof(EFT.IObserverToPlayerBridge), typeof(RaycastHit), typeof(bool) });

            [PatchPostfix]
            private static void Postfix(EFT.IObserverToPlayerBridge player, RaycastHit hit, ref bool __result)
            {
                if (__result || player == null) return;
                try
                {
                    var me = GameState.Local;
                    if (me == null || !Bridge.Same(player.iPlayer, me) || !GameState.CombatAllowed) return;
                    var col = hit.collider;
                    if (col == null) return;
                    var cc = player.CharacterController;
                    if (cc != null && col == cc.GetCollider()) { __result = true; return; }
                    var root = me.Transform?.Original;
                    if (root != null && col.transform.IsChildOf(root)) __result = true;
                }
                catch { }
            }
        }

        private static int _solvedFire = int.MinValue;
        private static Vector3 _solvedFrom, _solvedOrigin, _solvedAim;

        private sealed class ShotPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() =>
                AccessTools.Method(typeof(EFT.Ballistics.BallisticsCalculator), nameof(EFT.Ballistics.BallisticsCalculator.CreateShot));

            [PatchPrefix]
            private static void Prefix(EFT.InventoryLogic.Ammo ammo, ref UnityEngine.Vector3 origin, ref UnityEngine.Vector3 direction,
                int fireIndex, int playerRaidId, EFT.InventoryLogic.Item weapon, float speedFactor)
            {
                Vector3 from = origin, dir = direction;
                Redirect(ammo, ref from, ref dir, fireIndex, playerRaidId, weapon, speedFactor);
                origin = from;
                direction = dir;
            }
        }

        private static void Redirect(EFT.InventoryLogic.Ammo ammo, ref Vector3 origin, ref Vector3 direction, int fireIndex, int shooter,
            EFT.InventoryLogic.Item weapon, float speedFactor)
        {
            try
            {
                var me = GameState.Local;
                if (me == null || shooter != me.RaidId) return;
                if (!(weapon is EFT.InventoryLogic.Weapon)) return;

                try { float sp = ammo.InitialSpeed * speedFactor; if (sp > 1f) _lastShotSpeed = sp; } catch { }

                if (!_cfg.SilentAim || SilentTarget == null || !GameState.CombatAllowed) return;

                var cam = GameCamera.Current;
                if (cam == null) return;
                CameraOverride.GamePose(cam, out var eye, out _);
                if ((origin - eye).sqrMagnitude > 9f) return;

                Vector3 aimAt;
                if (fireIndex == _solvedFire && origin == _solvedFrom) { origin = _solvedOrigin; aimAt = _solvedAim; }
                else
                {
                    Vector3 from = origin;

                    var s = FindState(SilentTarget);
                    Vector3 target = s != null ? Hitboxes.Center(s, SilentBone) + _silentOffset : SilentBonePos;

                    if (SilentWall || MuzzleTurned(me) ||
                        ((!Visible(origin, target) || !Visible(eye, origin)) && Visible(eye, target))) origin = eye;

                    Vector3 vel = _cfg.Lead && !Weapons.WeaponFeature.InstantHitOn ? VelocityOf(SilentTarget) : Vector3.zero;
                    if (!Ballistics.From(ammo, speedFactor, out var round) || !Ballistics.Solve(round, origin, target, vel, _cfg.Drop, out aimAt, out _))
                        aimAt = SilentPoint + (target - SilentBonePos);
                    _solvedFire = fireIndex; _solvedFrom = from; _solvedOrigin = origin; _solvedAim = aimAt;
                }

                Vector3 aim = (aimAt - origin).normalized;
                int pellets = 1;
                try { pellets = Mathf.Max(1, ammo.AmmoTemplate != null ? ammo.AmmoTemplate.ProjectileCount : 1); } catch { }
                if (pellets <= 1)
                {
                    direction = aim;
                }
                else
                {
                    Vector3 axis = direction;
                    if (me.HandsController is Player.FirearmController fc)
                    {
                        Vector3 w = fc.WeaponDirection;
                        if (w.sqrMagnitude > 0.5f && Vector3.Angle(w, direction) < 15f) axis = w;
                    }
                    direction = (Quaternion.FromToRotation(axis.normalized, aim) * direction).normalized;
                }
                Ballistics.Mark(fireIndex, SilentWall);
                LastSilentShot = Time.time;
            }
            catch (Exception ex) { Log.ErrorOnce("aim.silent", ex); }
        }

        private static bool MuzzleTurned(Player me)
        {
            if (!RageFeature.PoseOn) return false;
            Transform muzzle = null;
            try { muzzle = (me.HandsController as Player.FirearmController)?.CurrentFireport?.Original; } catch { }
            return RageFeature.MovedByPose(muzzle);
        }

        // Drawing

        public override void Draw2D()
        {
            FovRadiusPx = 0f;
            if (!GameState.InRaid || !GameState.CombatAllowed || Cameras.FreeCamFeature.Active || !AnyAim) return;
            var cam = GameCamera.Current;
            if (cam == null) return;

            float r = Mathf.Tan(Mathf.Min(_cfg.Fov, 89f) * Mathf.Deg2Rad) / Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * (Screen.height * 0.5f);
            if (_cfg.ShowFov)
            {
                FovRadiusPx = r;
                Overlay2D.Circle(Overlay2D.Center, r, _cfg.FovColor, _cfg.FovWidth, 0, false);
            }

            if (_cfg.TargetLine && Target != null && _haveAimPoint && GameCamera.WorldToScreen(_aim.Point, out var sp))
                Overlay2D.Line(Overlay2D.Center, sp, _cfg.TargetLineColor, 1.2f, false);
        }

        // Menu

        private static readonly string[] KindNames = { "PMCs", "Scavs", "Bosses", "Raiders", "Cultists", "Players" };
        private static readonly string[] ModeNames = { "Off", "Hold", "Toggle", "Always" };
        private static readonly string[] PartNames =
        {
            "Head", "Eyes", "Jaw", "Ears", "Neck", "Chest", "Chest sides", "Stomach", "Pelvis",
            "Shoulders", "Upper arms", "Forearms", "Thighs", "Calves", "Least armor",
        };

        public static void DrawSilentAim(Ui ui)
        {
            ui.Tip("Shots turn onto the target wherever the gun points");
            ui.Toggle("Silent aim", ref _cfg.SilentAim, ref _cfg.SilentAimKey);
            using (ui.Disabled(!_cfg.SilentAim))
            {
                ui.Enum("Silent bone", ref _cfg.Bone);
                using (ui.Disabled(!_cfg.BodyAim))
                {
                    ui.Tip("Used while body aim is on");
                    ui.Enum("Silent body part", ref _cfg.BodyBone);
                }
            }
        }

        public override void DrawMenu(Ui ui)
        {
            int mode = (int)_cfg.Aimbot;
            if (ui.Dropdown("Aimbot", ref mode, ModeNames)) _cfg.Aimbot = (Mode)mode;
            using (ui.Disabled(_cfg.Aimbot == Mode.Off || _cfg.Aimbot == Mode.Always))
                ui.Keybind("Aimbot key", ref _cfg.AimbotKey);
            using (ui.Disabled(_cfg.Aimbot == Mode.Off))
            {
                ui.Tip("0 snaps onto the target, higher eases in");
                ui.Slider("Smoothing", ref _cfg.Smoothing, 0f, 100f, 0, "%");
            }

            ui.Separator();
            ui.Slider("FOV", ref _cfg.Fov, 1f, 60f, 1, "°");
            ui.Toggle("Show FOV circle", ref _cfg.ShowFov);
            using (ui.Disabled(!_cfg.ShowFov)) ui.ColorPicker("FOV color", ref _cfg.FovColor);
            ui.Tip("Least armor picks the checked part with the least armor");
            ui.MultiSelect("Aimbot bones", ref _cfg.AimbotBones, PartNames);
            ui.Tip("Aim at the body instead of the bones above");
            ui.Toggle("Body aim", ref _cfg.BodyAim, ref _cfg.BodyAimKey);
            using (ui.Disabled(!_cfg.BodyAim))
            {
                ui.MultiSelect("Body aim bones", ref _cfg.BodyAimBones, PartNames);
                ui.Tip("Only against helmets of this class or higher (0 = always)");
                ui.Slider("Only vs. helmet class", ref _cfg.BodyIfHelmet, 0f, 6f, 0, "");
            }
            ui.Enum("Priority", ref _cfg.Priority);
            ui.MultiSelect("Targets", ref _cfg.Targets, KindNames);
            ui.Slider("Max distance", ref _cfg.MaxDistance, 25f, 1000f, 0, "m");
            ui.Tip("Only targets you can see");
            ui.Toggle("Visible check", ref _cfg.VisibleOnly);
            using (ui.Disabled(!_cfg.VisibleOnly))
            {
                ui.Tip("Aim at another visible bone when yours is covered");
                ui.Toggle("Aim point fallback", ref _cfg.Fallback);
                using (ui.Disabled(!_cfg.Fallback))
                {
                    ui.Tip("After the torso, try arms and legs too");
                    ui.Toggle("Fall back to limbs", ref _cfg.FallbackLimbs);
                }
            }
            ui.Tip("Keep the same target while the aimbot is engaged");
            ui.Toggle("Lock target", ref _cfg.LockTarget);
            ui.Tip("Aim ahead of moving targets and above for drop");
            ui.Toggle("Lead moving targets", ref _cfg.Lead);
            ui.Toggle("Bullet drop", ref _cfg.Drop);
            ui.Toggle("Target line", ref _cfg.TargetLine);
        }
    }
}
