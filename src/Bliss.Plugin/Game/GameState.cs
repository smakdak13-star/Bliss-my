using System;
using System.Collections.Generic;
using Bliss.Core;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.SynchronizableObjects;
using UnityEngine;

namespace Bliss.Game
{
    public enum PlayerKind { Pmc, Scav, PlayerScav, Boss, Follower, Raider, Cultist, Human }

    public sealed class PlayerState
    {
        public Player Player;
        public PlayerKind Kind;
        public bool IsAI;

        public string Name = "";
        public int Level;
        public string SideLabel = "";
        public float Hp, HpMax;
        public int ArmorClass;
        public int HeadArmorClass;
        public string Weapon = "";
        public bool Aiming;
        public int Version;

        public bool Visible;
        public float Distance;

        public Transform[] Bones;
        internal Collider[] Hitboxes;
        internal Collider[] Zones;
        internal bool HitboxesFound;
        internal float NextSlow, NextVisibility, NextArmor;
        internal EFT.InventoryLogic.Item LastItem;

        public float HpFraction => HpMax > 0f ? Mathf.Clamp01(Hp / HpMax) : 1f;

        public Transform Head => Bones?[(int)Bone.Head];

        public Vector3 BonePos(Bone b)
        {
            var t = Bones?[(int)b];
            return t != null ? t.position : Player.Transform.position;
        }
    }

    public enum Bone
    {
        Head, Neck, Spine3, Spine2, Spine1, Pelvis,
        LCollar, LUpperarm, LForearm, LPalm,
        RCollar, RUpperarm, RForearm, RPalm,
        LThigh1, LThigh2, LCalf, LFoot,
        RThigh1, RThigh2, RCalf, RFoot,
    }

    public static class GameState
    {
        internal static readonly string[] BoneNames =
        {
            "HumanHead", "HumanNeck", "HumanSpine3", "HumanSpine2", "HumanSpine1", "HumanPelvis",
            "HumanLCollarbone", "HumanLUpperarm", "HumanLForearm1", "HumanLPalm",
            "HumanRCollarbone", "HumanRUpperarm", "HumanRForearm1", "HumanRPalm",
            "HumanLThigh1", "HumanLThigh2", "HumanLCalf", "HumanLFoot",
            "HumanRThigh1", "HumanRThigh2", "HumanRCalf", "HumanRFoot",
        };

        public static GameWorld World { get; private set; }
        public static Player Local { get; private set; }
        public static bool InRaid => World != null && Local != null;

        public static readonly List<PlayerState> Players = new List<PlayerState>();

        public static bool HumansPresent { get; private set; }

        public static bool CombatAllowed => !Panic;

        public static bool Panic;

        private static readonly Dictionary<Player, PlayerState> _cache = new Dictionary<Player, PlayerState>();
        private static readonly List<Player> _gone = new List<Player>();
        private static readonly HashSet<Player> _hidden = new HashSet<Player>();
        private static int _losMask = -1;
        private static int _frame = -1;

        public static int LineOfSightMask
        {
            get
            {
                if (_losMask == -1)
                {
                    _losMask = LayerMask.GetMask("HighPolyCollider", "Terrain", "Environment");
                    if (_losMask == 0) _losMask = Physics.DefaultRaycastLayers;
                }
                return _losMask;
            }
        }

        internal static void Refresh()
        {
            if (_frame == Time.frameCount) return;
            _frame = Time.frameCount;

            World = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            Local = World != null ? World.MainPlayer : null;
            Players.Clear();
            HumansPresent = false;
            if (!InRaid)
            {
                if (_cache.Count > 0) _cache.Clear();
                if (_hidden.Count > 0) _hidden.Clear();
                return;
            }

            float now = Time.unscaledTime;
            var camPos = Render.GameCamera.Current != null ? Render.GameCamera.Current.transform.position : Local.Transform.position;
            var list = World.AllAlivePlayersList;
            if (list != null)
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (p == null || p == Local || p.IsYourPlayer) continue;
                    if (p.HealthController == null || !p.HealthController.IsAlive) continue;

                    if (!_cache.TryGetValue(p, out var s))
                    {
                        if (_hidden.Contains(p)) continue;
                        if (NotReallyThere(p)) { _hidden.Add(p); continue; }
                        s = new PlayerState { Player = p, NextSlow = 0f, NextVisibility = now + (i % 6) * 0.016f };
                        _cache[p] = s;
                        Classify(s);
                        FindBones(s);
                    }
                    if (!s.IsAI) HumansPresent = true;

                    s.Distance = Vector3.Distance(camPos, p.Transform.position);
                    if (now >= s.NextSlow) { RefreshSlow(s, now); s.NextSlow = now + 0.25f; }
                    if (now >= s.NextVisibility) { RefreshVisibility(s, camPos); s.NextVisibility = now + 0.1f; }
                    Players.Add(s);
                }

            if (_cache.Count > Players.Count)
            {
                _gone.Clear();
                foreach (var kv in _cache)
                    if (kv.Key == null || kv.Key.HealthController == null || !kv.Key.HealthController.IsAlive) _gone.Add(kv.Key);
                foreach (var p in _gone) _cache.Remove(p);
            }
        }

        // One time facts

        private static bool NotReallyThere(Player p)
        {
            try { return p.IsAI && p.Profile?.Info?.Settings != null && p.Profile.Info.Settings.Role == WildSpawnType.shooterBTR; }
            catch { return false; }
        }

        private static void Classify(PlayerState s)
        {
            var p = s.Player;
            s.IsAI = p.IsAI;
            var info = p.Profile?.Info;
            s.Name = p.Profile?.Nickname ?? "?";
            s.Level = info?.Level ?? 0;

            if (!s.IsAI) { s.Kind = p.Side == EPlayerSide.Savage ? PlayerKind.PlayerScav : PlayerKind.Human; s.SideLabel = p.Side == EPlayerSide.Savage ? "SCAV" : "PMC"; return; }

            var role = info?.Settings != null ? info.Settings.Role : WildSpawnType.assault;
            string r = role.ToString();
            if (p.Side != EPlayerSide.Savage || role == WildSpawnType.pmcBEAR || role == WildSpawnType.pmcUSEC)
            {
                s.Kind = PlayerKind.Pmc; s.SideLabel = "PMC";
            }
            else if (r.StartsWith("boss", StringComparison.OrdinalIgnoreCase))
            {
                s.Kind = PlayerKind.Boss;
                s.SideLabel = Pretty(r.Substring(4));
            }
            else if (r.StartsWith("follower", StringComparison.OrdinalIgnoreCase))
            {
                s.Kind = PlayerKind.Follower; s.SideLabel = "GUARD";
            }
            else if (role == WildSpawnType.pmcBot || role == WildSpawnType.exUsec || r.StartsWith("arena", StringComparison.OrdinalIgnoreCase))
            {
                s.Kind = PlayerKind.Raider; s.SideLabel = role == WildSpawnType.exUsec ? "ROGUE" : "RAIDER";
            }
            else if (r.StartsWith("sectant", StringComparison.OrdinalIgnoreCase) || role == WildSpawnType.cursedAssault)
            {
                s.Kind = PlayerKind.Cultist; s.SideLabel = "CULTIST";
            }
            else
            {
                s.Kind = PlayerKind.Scav; s.SideLabel = "SCAV";
            }
        }

        private static string Pretty(string s)
        {
            if (s.EndsWith("Agro")) s = s.Substring(0, s.Length - 4);
            if (s.EndsWith("Sniper")) s = s.Substring(0, s.Length - 6);
            return s.Length == 0 ? "BOSS" : s.ToUpperInvariant();
        }

        private static void FindBones(PlayerState s)
        {
            s.Bones = new Transform[BoneNames.Length];
            try
            {
                var bones = s.Player.PlayerBody?.SkeletonRootJoint?.Bones;
                if (bones != null)
                    foreach (var kv in bones)
                    {
                        if (kv.Value == null) continue;
                        for (int i = 0; i < BoneNames.Length; i++)
                            if (s.Bones[i] == null && kv.Key.EndsWith(BoneNames[i], StringComparison.Ordinal)) { s.Bones[i] = kv.Value; break; }
                    }
            }
            catch (Exception ex) { Log.ErrorOnce("gamestate.bones", ex); }

            var pb = s.Player.PlayerBones;
            if (pb != null)
            {
                if (s.Bones[(int)Bone.Head] == null && pb.Head != null) s.Bones[(int)Bone.Head] = pb.Head.Original;
                if (s.Bones[(int)Bone.Pelvis] == null && pb.Pelvis != null) s.Bones[(int)Bone.Pelvis] = pb.Pelvis.Original;
                if (s.Bones[(int)Bone.Spine3] == null && pb.Spine3 != null) s.Bones[(int)Bone.Spine3] = pb.Spine3.Original;
                if (s.Bones[(int)Bone.Neck] == null && pb.Neck != null) s.Bones[(int)Bone.Neck] = pb.Neck;
            }
        }

        // Periodic facts

        private static void RefreshSlow(PlayerState s, float now)
        {
            var p = s.Player;
            float hpWas = s.Hp, hpMaxWas = s.HpMax;
            string weaponWas = s.Weapon;
            int armorWas = s.ArmorClass, headWas = s.HeadArmorClass;
            bool aimWas = s.Aiming;
            try
            {
                var hp = p.HealthController.GetBodyPartHealth(EBodyPart.Common, true);
                s.Hp = hp.Current; s.HpMax = hp.Maximum;
            }
            catch (Exception ex) { Log.ErrorOnce("gamestate.hp", ex); }

            try
            {
                var hands = p.HandsController;
                var item = hands?.Item;
                if (!ReferenceEquals(item, s.LastItem)) { s.LastItem = item; s.Weapon = item != null ? ShortName(item) : ""; }
                s.Aiming = hands is Player.FirearmController fc && fc.IsAiming;
            }
            catch (Exception ex) { Log.ErrorOnce("gamestate.hands", ex); }

            if (now >= s.NextArmor)
            {
                s.NextArmor = now + 2f;
                try { s.ArmorClass = ArmorOf(p); s.HeadArmorClass = HeadArmorOf(p); }
                catch (Exception ex) { Log.ErrorOnce("gamestate.armor", ex); }
            }

            if (s.Hp != hpWas || s.HpMax != hpMaxWas || !ReferenceEquals(s.Weapon, weaponWas) ||
                s.ArmorClass != armorWas || s.HeadArmorClass != headWas || s.Aiming != aimWas)
                s.Version++;
        }

        private static readonly List<AirdropSynchronizableObject> _airdrops = new List<AirdropSynchronizableObject>(4);

        // Crates dropped this raid
        public static List<AirdropSynchronizableObject> Airdrops()
        {
            _airdrops.Clear();
            var objects = World != null ? World.SynchronizableObjectLogicProcessor?.GetSynchronizableObjects() : null;
            if (objects != null)
                foreach (var o in objects)
                    if (o is AirdropSynchronizableObject a && a != null && a.IsInited && a.gameObject.activeInHierarchy) _airdrops.Add(a);
            return _airdrops;
        }

        public static bool Alive(Player p)
        {
            try { return p != null && p.HealthController != null && p.HealthController.IsAlive; }
            catch { return false; }
        }

        internal static string ShortName(Item item)
        {
            try
            {
                var n = item.LocalizedShortName();
                if (!string.IsNullOrEmpty(n)) return n;
            }
            catch {  }
            return item.ShortName ?? "";
        }

        internal static string FireModeName(Weapon.EFireMode m)
        {
            switch (m)
            {
                case Weapon.EFireMode.fullauto: return "auto";
                case Weapon.EFireMode.single: return "single";
                case Weapon.EFireMode.semiauto: return "semi";
                case Weapon.EFireMode.burst: return "burst";
                case Weapon.EFireMode.doublet: return "double";
                case Weapon.EFireMode.doubleaction: return "DA";
                default: return "";
            }
        }

        private static int ArmorOf(Player p)
        {
            var eq = p.Equipment;
            if (eq == null) return 0;
            return Math.Max(ArmorClassOf(eq.GetSlot(EquipmentSlot.ArmorVest)?.ContainedItem),
                            ArmorClassOf(eq.GetSlot(EquipmentSlot.TacticalVest)?.ContainedItem));
        }

        private static int HeadArmorOf(Player p)
        {
            var eq = p.Equipment;
            if (eq == null) return 0;
            return Math.Max(ArmorClassOf(eq.GetSlot(EquipmentSlot.Headwear)?.ContainedItem),
                            ArmorClassOf(eq.GetSlot(EquipmentSlot.FaceCover)?.ContainedItem));
        }

        private static int ArmorClassOf(Item item)
        {
            if (item == null) return 0;
            int best = 0;
            foreach (var it in item.GetAllItems())
                if (it.TryGetItemComponent(out ArmorComponent a) && a.ArmorClass > best) best = a.ArmorClass;
            return best;
        }

        private static void RefreshVisibility(PlayerState s, Vector3 camPos)
        {
            var head = s.Head;
            Vector3 target = head != null ? head.position : s.Player.Transform.position + Vector3.up * 1.5f;
            s.Visible = !Physics.Linecast(camPos, target, LineOfSightMask, QueryTriggerInteraction.Ignore);
        }
    }
}
