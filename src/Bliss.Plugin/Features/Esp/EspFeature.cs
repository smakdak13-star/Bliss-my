using System;
using System.Collections.Generic;
using Bliss.Core;
using Bliss.Game;
using Bliss.Menu;
using Bliss.Render;
using TMPro;
using UnityEngine;

namespace Bliss.Features.Esp
{
    [Order(50)]
    public sealed class EspFeature : Feature
    {
        public enum Style { Modern, Classic }
        public enum BoxStyle { Off, Rectangle, Corner, Box3D, Circle }

        [Flags]
        public enum Show { Pmc = 1, Scav = 2, Boss = 4, Raider = 8, Cultist = 16, Players = 32 }

        [Flags]
        public enum Flag { Name = 1, Level = 2, Side = 4, Health = 8, Armor = 16, Distance = 32, Weapon = 64, Aiming = 128 }

        public sealed class Config
        {
            public bool Enabled;
            public KeyCode ToggleKey = KeyCode.None;
            public Style Preset = Style.Modern;
            public int Kinds = (int)(Show.Pmc | Show.Scav | Show.Boss | Show.Raider | Show.Cultist | Show.Players);
            public float MaxDistance = 500f;
            public float DetailDistance = 150f;

            public BoxStyle Box = BoxStyle.Off;
            public float BoxWidth = 1.2f;
            public bool Skeleton;
            public bool HeadCircle;
            public float SkeletonWidth = 1.2f;
            public bool HealthBar = true;
            public bool ClassicHealthBar;
            public int Flags = (int)(Flag.Name | Flag.Level | Flag.Side | Flag.Health | Flag.Armor | Flag.Distance | Flag.Weapon | Flag.Aiming);
            public bool AimLine = true;
            public float AimLineLength = 2.5f;
            public bool Arrows = true;
            public float ArrowRing = 190f;
            public bool ArrowsOnFov = true;
            public float ArrowSize = 8f;
            public bool PixelFont = true;
            public float TextSize = 11f;

            public Color NameColor = Hex.Parse("#8E8AF0");
            public Color SideColor = Hex.Parse("#B49AF0");
            public Color BossColor = Hex.Parse("#FF7A59");
            public Color HealthColor = Hex.Parse("#59D97A");
            public Color ArmorColor = Hex.Parse("#E6D27A");
            public Color DistanceColor = Hex.Parse("#E6E6E6");
            public Color AimingColor = Hex.Parse("#6F8FFF");
            public Color WeaponColor = Hex.Parse("#EAEAEA");
            public Color BoxColor = Hex.Parse("#FFFFFF");
            public Color SkeletonColor = Hex.Parse("#FFFFFF");
            public Color AimLineColor = Hex.Parse("#F2F2EA");
            public Color ArrowVisible = Hex.Parse("#A66FFE");
            public Color ArrowHidden = Hex.Parse("#CDB4FF");
        }

        private readonly Config _cfg = new Config();
        public override string Id => "esp";
        public override object Settings => _cfg;
        public override string MenuCard => "Visuals";
        public override int MenuOrder => 0;

        public override void ListActive(System.Collections.Generic.List<string> into)
        {
            if (_cfg.Enabled && GameState.CombatAllowed) into.Add("esp");
        }

        public static EFT.Player Target;

        // Presets

        private void Apply(Style s)
        {
            var d = new Config();
            _cfg.Preset = s;
            _cfg.Box = d.Box; _cfg.BoxWidth = d.BoxWidth; _cfg.Skeleton = d.Skeleton; _cfg.HeadCircle = d.HeadCircle;
            _cfg.SkeletonWidth = d.SkeletonWidth; _cfg.HealthBar = d.HealthBar; _cfg.ClassicHealthBar = d.ClassicHealthBar;
            _cfg.Flags = d.Flags; _cfg.AimLine = d.AimLine; _cfg.AimLineLength = d.AimLineLength;
            _cfg.Arrows = d.Arrows; _cfg.ArrowRing = d.ArrowRing; _cfg.ArrowSize = d.ArrowSize; _cfg.ArrowsOnFov = d.ArrowsOnFov;
            _cfg.PixelFont = d.PixelFont; _cfg.TextSize = d.TextSize;
            _cfg.NameColor = d.NameColor; _cfg.BossColor = d.BossColor; _cfg.SideColor = d.SideColor; _cfg.HealthColor = d.HealthColor;
            _cfg.ArmorColor = d.ArmorColor; _cfg.AimingColor = d.AimingColor; _cfg.DistanceColor = d.DistanceColor;
            _cfg.WeaponColor = d.WeaponColor; _cfg.BoxColor = d.BoxColor; _cfg.SkeletonColor = d.SkeletonColor;
            _cfg.AimLineColor = d.AimLineColor; _cfg.ArrowVisible = d.ArrowVisible; _cfg.ArrowHidden = d.ArrowHidden;

            if (s == Style.Classic)
            {
                _cfg.Box = BoxStyle.Corner; _cfg.BoxWidth = 1.5f;
                _cfg.Skeleton = true; _cfg.SkeletonWidth = 1.5f;
                _cfg.ClassicHealthBar = true;
                _cfg.Flags = (int)(Flag.Name | Flag.Level | Flag.Side | Flag.Health | Flag.Distance | Flag.Weapon);
                _cfg.AimLine = false; _cfg.AimLineLength = 1.5f;
                _cfg.ArrowSize = 14f; _cfg.ArrowRing = 165f;
                _cfg.ArrowVisible = _cfg.ArrowHidden = Hex.Parse("#DA9190");
                _cfg.NameColor = Hex.Parse("#A659E6");
                _cfg.SideColor = _cfg.DistanceColor = Color.white;
                _cfg.HealthColor = Color.green;
            }
            MenuSystem.MarkDirty();
        }

        // Frame

        public override void Update()
        {
            if (Hotkey.Down(_cfg.ToggleKey)) { _cfg.Enabled = !_cfg.Enabled; MenuSystem.MarkDirty(); }
        }

        private readonly List<PlayerState> _order = new List<PlayerState>();

        public override void Draw2D()
        {
            if (!_cfg.Enabled || !GameState.InRaid || !GameState.CombatAllowed) return;
            var cam = GameCamera.Current;
            if (cam == null) return;

            _order.Clear();
            foreach (var s in GameState.Players)
                if (s.Distance <= _cfg.MaxDistance && Wanted(s.Kind)) _order.Add(s);
            _order.Sort((a, b) => b.Distance.CompareTo(a.Distance));

            foreach (var s in _order)
            {
                try { DrawPlayer(s, cam); }
                catch (Exception ex) { Log.ErrorOnce("esp.player", ex); }
            }
        }

        private bool Wanted(PlayerKind k)
        {
            Show bit;
            switch (k)
            {
                case PlayerKind.Pmc: bit = Show.Pmc; break;
                case PlayerKind.Scav: bit = Show.Scav; break;
                case PlayerKind.Boss: case PlayerKind.Follower: bit = Show.Boss; break;
                case PlayerKind.Raider: bit = Show.Raider; break;
                case PlayerKind.Cultist: bit = Show.Cultist; break;
                default: bit = Show.Players; break;
            }
            return (_cfg.Kinds & (int)bit) != 0;
        }

        private bool Has(Flag f) => (_cfg.Flags & (int)f) != 0;

        // One player

        private static readonly Bone[] BoxBones =
        {
            Bone.Head, Bone.Neck, Bone.LUpperarm, Bone.RUpperarm, Bone.LForearm, Bone.RForearm, Bone.LPalm, Bone.RPalm,
            Bone.Pelvis, Bone.LCalf, Bone.RCalf, Bone.LFoot, Bone.RFoot,
        };

        private void DrawPlayer(PlayerState s, Camera cam)
        {
            var p = s.Player;
            Vector3 root = p.Transform.position;
            Vector3 chest = s.BonePos(Bone.Spine3);

            bool chestOn = GameCamera.WorldToScreen(chest, out var chestScr) && OnScreen(chestScr, 20f);
            if (!chestOn)
            {
                if (_cfg.Arrows) DrawArrow(s, cam);
                return;
            }

            if (GameCamera.InScopeLens(chestScr)) return;

            Project(s);

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            int n = 0;
            foreach (var b in BoxBones)
            {
                Vector2 sp;
                if (b == Bone.Head)
                {
                    if (!GameCamera.WorldToScreen(s.BonePos(b) + Vector3.up * 0.18f, out sp)) continue;
                }
                else if (!_on[(int)b]) continue;
                else sp = _scr[(int)b];
                minX = Mathf.Min(minX, sp.x); maxX = Mathf.Max(maxX, sp.x);
                minY = Mathf.Min(minY, sp.y); maxY = Mathf.Max(maxY, sp.y);
                n++;
            }
            if (n < 2) return;
            float h = Mathf.Max(maxY - minY, 18f);
            float wdt = Mathf.Max(maxX - minX, h * 0.42f);
            float cx = (minX + maxX) * 0.5f, cy = (minY + maxY) * 0.5f;
            var box = new Rect(Mathf.Round(cx - wdt * 0.5f - wdt * 0.08f), Mathf.Round(cy - h * 0.5f - h * 0.03f),
                               Mathf.Round(wdt * 1.16f), Mathf.Round(h * 1.06f));

            bool detail = s.Distance <= _cfg.DetailDistance;
            if (detail)
            {
                DrawBox(s, box);
                if (_cfg.Skeleton) DrawSkeleton(s);
                if (_cfg.HeadCircle) DrawHeadCircle(s);
                if (_cfg.AimLine) DrawAimLine(s);
            }
            if (_cfg.HealthBar) DrawHealthBar(s, box);
            DrawLabels(s, box);
        }

        private static readonly int BoneCount = Enum.GetValues(typeof(Bone)).Length;
        private static readonly Vector2[] _scr = new Vector2[BoneCount];
        private static readonly bool[] _on = new bool[BoneCount];

        private static void Project(PlayerState s)
        {
            for (int i = 0; i < BoneCount; i++)
                _on[i] = GameCamera.WorldToScreen(s.BonePos((Bone)i), out _scr[i]);
        }

        private static bool OnScreen(Vector2 p, float margin) =>
            p.x > -margin && p.x < Screen.width + margin && p.y > -margin && p.y < Screen.height + margin;

        // Shapes

        private void DrawBox(PlayerState s, Rect r)
        {
            Color32 c = _cfg.BoxColor;
            float w = _cfg.BoxWidth;
            switch (_cfg.Box)
            {
                case BoxStyle.Rectangle:
                    Overlay2D.Rect(r, c, w);
                    break;
                case BoxStyle.Corner:
                {
                    float lx = r.width * 0.28f, ly = r.height * 0.18f;
                    Corner(new Vector2(r.xMin, r.yMax), lx, -ly, c, w);
                    Corner(new Vector2(r.xMax, r.yMax), -lx, -ly, c, w);
                    Corner(new Vector2(r.xMin, r.yMin), lx, ly, c, w);
                    Corner(new Vector2(r.xMax, r.yMin), -lx, ly, c, w);
                    break;
                }
                case BoxStyle.Box3D:
                    Box3D(s, c, w);
                    break;
                case BoxStyle.Circle:
                    GroundCircle(s, c, w);
                    break;
            }
        }

        private static void Corner(Vector2 p, float dx, float dy, Color32 c, float w)
        {
            Overlay2D.Line(p, p + new Vector2(dx, 0f), c, w);
            Overlay2D.Line(p, p + new Vector2(0f, dy), c, w);
        }

        private static readonly Vector3[] _box3 = new Vector3[8];
        private static readonly Vector2[] _box2 = new Vector2[8];

        private static void Box3D(PlayerState s, Color32 c, float w)
        {
            var t = s.Player.Transform;
            Vector3 bottom = t.position;
            Vector3 top = bottom + Vector3.up * (s.BonePos(Bone.Head).y - bottom.y + 0.2f);
            Vector3 fwd = t.forward; fwd.y = 0f; fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized * 0.4f : Vector3.forward * 0.4f;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            _box3[0] = bottom - fwd - right; _box3[1] = bottom - fwd + right; _box3[2] = bottom + fwd + right; _box3[3] = bottom + fwd - right;
            for (int i = 0; i < 4; i++) _box3[i + 4] = _box3[i] + (top - bottom);
            for (int i = 0; i < 8; i++) if (!GameCamera.WorldToScreen(_box3[i], out _box2[i])) return;
            for (int i = 0; i < 4; i++)
            {
                Overlay2D.Line(_box2[i], _box2[(i + 1) % 4], c, w, snap: false);
                Overlay2D.Line(_box2[i + 4], _box2[(i + 1) % 4 + 4], c, w, snap: false);
                Overlay2D.Line(_box2[i], _box2[i + 4], c, w, snap: false);
            }
        }

        private static readonly List<Vector2> _ring = new List<Vector2>(33);

        private static void GroundCircle(PlayerState s, Color32 c, float w)
        {
            Vector3 center = s.Player.Transform.position + Vector3.up * 0.05f;
            _ring.Clear();
            for (int i = 0; i < 32; i++)
            {
                float a = i / 32f * Mathf.PI * 2f;
                if (!GameCamera.WorldToScreen(center + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 0.5f, out var sp)) return;
                _ring.Add(sp);
            }
            Overlay2D.Stroke(_ring, true, c, w);
        }

        private static readonly (Bone, Bone)[] Links =
        {
            (Bone.Pelvis, Bone.Spine1), (Bone.Spine1, Bone.Spine2), (Bone.Spine2, Bone.Spine3), (Bone.Spine3, Bone.Neck), (Bone.Neck, Bone.Head),
            (Bone.Spine3, Bone.LCollar), (Bone.LCollar, Bone.LUpperarm), (Bone.LUpperarm, Bone.LForearm), (Bone.LForearm, Bone.LPalm),
            (Bone.Spine3, Bone.RCollar), (Bone.RCollar, Bone.RUpperarm), (Bone.RUpperarm, Bone.RForearm), (Bone.RForearm, Bone.RPalm),
            (Bone.Pelvis, Bone.LThigh1), (Bone.LThigh1, Bone.LThigh2), (Bone.LThigh2, Bone.LCalf), (Bone.LCalf, Bone.LFoot),
            (Bone.Pelvis, Bone.RThigh1), (Bone.RThigh1, Bone.RThigh2), (Bone.RThigh2, Bone.RCalf), (Bone.RCalf, Bone.RFoot),
        };

        private void DrawSkeleton(PlayerState s)
        {
            var bones = s.Bones;
            if (bones == null) return;
            Color32 c = _cfg.SkeletonColor;
            foreach (var (a, b) in Links)
            {
                int ia = (int)a, ib = (int)b;
                if (bones[ia] == null || bones[ib] == null || !_on[ia] || !_on[ib]) continue;
                Overlay2D.Line(_scr[ia], _scr[ib], c, _cfg.SkeletonWidth, snap: false);
            }
        }

        private void DrawHeadCircle(PlayerState s)
        {
            var head = s.Head;
            if (head == null) return;
            Vector3 hp = head.position;
            if (!_on[(int)Bone.Head]) return;
            var c = _scr[(int)Bone.Head];
            var cam = GameCamera.Current;
            if (!GameCamera.WorldToScreen(hp + cam.transform.right * 0.12f, out var e)) return;
            Overlay2D.Circle(c, Mathf.Max(2f, (e - c).magnitude), _cfg.SkeletonColor, _cfg.SkeletonWidth, snap: false);
        }

        private void DrawAimLine(PlayerState s)
        {
            var head = s.Head;
            if (head == null) return;
            Vector3 dir = s.Player.LookDirection;
            if (dir.sqrMagnitude < 1e-4f) dir = s.Player.Transform.forward;
            Vector3 a = head.position, b = a + dir.normalized * _cfg.AimLineLength;
            if (GameCamera.WorldToScreen(a, out var pa) && GameCamera.WorldToScreen(b, out var pb))
                Overlay2D.Line(pa, pb, _cfg.AimLineColor, 1.2f, snap: false);
        }

        private static readonly Color LowHealth = Hex.Parse("#E0483E"), TargetColor = Hex.Parse("#FF4A4A");

        private void DrawHealthBar(PlayerState s, Rect box)
        {
            float f = s.HpFraction;
            if (_cfg.ClassicHealthBar)
            {
                var back = new Rect(box.x - 6f, box.y, 4f, box.height);
                Overlay2D.FilledRect(back, new Color(0f, 0f, 0f, 0.7f));
                Overlay2D.FilledRect(new Rect(box.x - 5f, box.y + 1f, 2f, (box.height - 2f) * f), Color.Lerp(Color.red, Color.green, f));
                return;
            }
            Color fill = Color.Lerp(LowHealth, _cfg.HealthColor, Mathf.Clamp01(f * 1.4f - 0.2f));
            Overlay2D.FilledRect(new Rect(box.x - 4f, box.y - 1f, 4f, box.height + 2f), new Color(0f, 0f, 0f, 0.45f));
            Overlay2D.FilledRect(new Rect(box.x - 3f, box.y, 2f, Mathf.Max(1f, box.height * f)), fill);
        }

        // Labels

        private sealed class Labels
        {
            public int Version = -1, Flags = -1;
            public string Name, Health, Armor, Side, Weapon;
            public int DistanceM = -1;
            public string Distance;
        }

        private readonly Dictionary<PlayerState, Labels> _labels = new Dictionary<PlayerState, Labels>();

        private Labels LabelsFor(PlayerState s)
        {
            if (!_labels.TryGetValue(s, out var l))
            {
                if (_labels.Count > 256) _labels.Clear();
                _labels[s] = l = new Labels();
            }
            if (l.Version != s.Version || l.Flags != _cfg.Flags)
            {
                l.Version = s.Version;
                l.Flags = _cfg.Flags;
                l.Name = s.Name;
                if (Has(Flag.Level) && s.Level > 0) l.Name += "[" + s.Level + "]";
                l.Health = Mathf.RoundToInt(s.HpFraction * 100f) + "%";
                l.Armor = s.ArmorClass > 0 ? "A" + s.ArmorClass : null;
                l.Side = s.SideLabel;
                l.Weapon = s.Weapon;
            }
            int m = Mathf.RoundToInt(s.Distance);
            if (m != l.DistanceM) { l.DistanceM = m; l.Distance = m + "m"; }
            return l;
        }

        private bool Pixel => _cfg.PixelFont && Fonts.Get(Weight.Pixel) != null;
        private Weight Font => Pixel ? Weight.Pixel : Fonts.For(TextScope.PlayerInfo, Weight.SemiBold);

        private void DrawLabels(PlayerState s, Rect box)
        {
            var l = LabelsFor(s);
            var font = Font;
            float size = font == Weight.Pixel ? Fonts.PixelSize : _cfg.TextSize;
            float cx = Mathf.Round(box.center.x);

            float y = box.yMax + 2f;
            if (Has(Flag.Name))
                y += Text2D.Draw(l.Name, new Vector2(cx, y), size, s.Kind == PlayerKind.Boss ? _cfg.BossColor : _cfg.NameColor,
                    TextAlignmentOptions.Bottom, font);
            if (Target != null && Target == s.Player)
                Text2D.Draw("TARGET", new Vector2(cx, y), size, TargetColor, TextAlignmentOptions.Bottom, font);

            float lx = box.x - (_cfg.HealthBar ? (_cfg.ClassicHealthBar ? 9f : 7f) : 3f);
            y = box.yMax;
            if (Has(Flag.Health)) y -= Text2D.Draw(l.Health, new Vector2(lx, y), size, _cfg.HealthColor, TextAlignmentOptions.TopRight, font);
            if (Has(Flag.Armor) && l.Armor != null) y -= Text2D.Draw(l.Armor, new Vector2(lx, y), size, _cfg.ArmorColor, TextAlignmentOptions.TopRight, font);

            float rx = box.xMax + 3f;
            y = box.yMax;
            if (Has(Flag.Distance)) y -= Text2D.Draw(l.Distance, new Vector2(rx, y), size, _cfg.DistanceColor, TextAlignmentOptions.TopLeft, font);
            if (Has(Flag.Aiming) && s.Aiming) y -= Text2D.Draw("ADS", new Vector2(rx, y), size, _cfg.AimingColor, TextAlignmentOptions.TopLeft, font);
            if (Has(Flag.Side) && !string.IsNullOrEmpty(l.Side))
                y -= Text2D.Draw(l.Side, new Vector2(rx, y), size, s.Kind == PlayerKind.Boss ? _cfg.BossColor : _cfg.SideColor,
                    TextAlignmentOptions.TopLeft, font);

            if (Has(Flag.Weapon) && !string.IsNullOrEmpty(l.Weapon))
                Text2D.Draw(l.Weapon, new Vector2(cx, box.y - 2f), size, _cfg.WeaponColor, TextAlignmentOptions.Top, font);
        }

        // Off screen arrows

        private void DrawArrow(PlayerState s, Camera cam)
        {
            Vector3 d = s.BonePos(Bone.Spine3) - cam.transform.position;
            var dir = new Vector2(Vector3.Dot(cam.transform.right, d), Vector3.Dot(cam.transform.up, d));
            if (dir.sqrMagnitude < 1e-6f) dir = Vector2.down;
            dir.Normalize();
            float fov = Aim.AimFeature.FovRadiusPx;
            float ring = _cfg.ArrowsOnFov && fov > 1f ? fov + _cfg.ArrowSize + 4f : _cfg.ArrowRing;
            var pos = Overlay2D.Center + dir * ring;
            Overlay2D.Arrow(pos, dir, _cfg.ArrowSize, s.Visible ? _cfg.ArrowVisible : _cfg.ArrowHidden);
        }

        // Menu

        private static readonly string[] StyleNames = { "Modern", "Classic" };
        private static readonly string[] KindNames = { "PMCs", "Scavs", "Bosses", "Raiders", "Cultists", "Players" };
        private static readonly string[] FlagNames = { "Name", "Level", "Side", "Health", "Armor", "Distance", "Weapon", "Aiming" };

        public override void DrawMenu(Ui ui)
        {
            ui.Toggle("ESP", ref _cfg.Enabled, ref _cfg.ToggleKey);
            using (ui.Disabled(!_cfg.Enabled))
            {
                int style = (int)_cfg.Preset;
                ui.Tip("Picking a style resets the options below");
                if (ui.Dropdown("Style", ref style, StyleNames)) Apply((Style)style);
                ui.MultiSelect("Show", ref _cfg.Kinds, KindNames);
                ui.Slider("Render distance", ref _cfg.MaxDistance, 50f, 1500f, 0, "m");
                ui.Tip("Beyond this, only the labels are drawn");
                ui.Slider("Detail distance", ref _cfg.DetailDistance, 25f, 500f, 0, "m");
                ui.MultiSelect("Flags", ref _cfg.Flags, FlagNames);

                ui.Separator();
                ui.Enum("Box", ref _cfg.Box);
                ui.Toggle("Skeleton", ref _cfg.Skeleton);
                ui.Toggle("Head circle", ref _cfg.HeadCircle);
                ui.Toggle("Health bar", ref _cfg.HealthBar);
                using (ui.Disabled(!_cfg.HealthBar)) ui.Toggle("Classic health bar", ref _cfg.ClassicHealthBar);
                ui.Toggle("Aim line", ref _cfg.AimLine);
                using (ui.Disabled(!_cfg.AimLine)) ui.Slider("Aim line length", ref _cfg.AimLineLength, 0.5f, 10f, 1, "m");
                ui.Toggle("Off-screen arrows", ref _cfg.Arrows);
                using (ui.Disabled(!_cfg.Arrows))
                {
                    ui.Toggle("Arrows around FOV circle", ref _cfg.ArrowsOnFov);
                    ui.Slider("Arrow distance", ref _cfg.ArrowRing, 60f, 500f, 0, "px");
                    ui.Slider("Arrow size", ref _cfg.ArrowSize, 4f, 20f, 0, "px");
                }
                ui.Tip("Pixel font");
                ui.Toggle("Pixel font", ref _cfg.PixelFont);
                using (ui.Disabled(_cfg.PixelFont)) ui.Slider("Text size", ref _cfg.TextSize, 8f, 16f, 0, "px");

                ui.Separator();
                ui.ColorPicker("Name", ref _cfg.NameColor);
                ui.ColorPicker("Side", ref _cfg.SideColor);
                ui.ColorPicker("Bosses", ref _cfg.BossColor);
                ui.ColorPicker("Health", ref _cfg.HealthColor);
                ui.ColorPicker("Armor", ref _cfg.ArmorColor);
                ui.ColorPicker("Distance", ref _cfg.DistanceColor);
                ui.ColorPicker("Aiming", ref _cfg.AimingColor);
                ui.ColorPicker("Weapon", ref _cfg.WeaponColor);
                ui.ColorPicker("Box color", ref _cfg.BoxColor);
                ui.ColorPicker("Skeleton color", ref _cfg.SkeletonColor);
                ui.ColorPicker("Aim line color", ref _cfg.AimLineColor);
                ui.ColorPicker("Arrow, visible", ref _cfg.ArrowVisible);
                ui.ColorPicker("Arrow, hidden", ref _cfg.ArrowHidden);
            }
        }
    }
}
