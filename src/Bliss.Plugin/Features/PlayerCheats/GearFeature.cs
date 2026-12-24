using System;
using System.Collections.Generic;
using System.Reflection;
using Bliss.Core;
using Bliss.Game;
using Bliss.Menu;
using EFT;
using EFT.HealthSystem;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using MedEffect = EFT.HealthSystem.ActiveHealthController.MedEffect;

namespace Bliss.Features.PlayerCheats
{
    [Order(330)]
    public sealed class GearFeature : Feature
    {
        public sealed class Config
        {
            public bool InfiniteUses;
            public KeyCode InfiniteUsesKey = KeyCode.None;
            public bool InfiniteKeys = true;
            // For old profiles
            public bool RestoreMax;
            public KeyCode RepairKey = KeyCode.None;
        }

        private static readonly Config _cfg = new Config();
        public override string Id => "gear";
        public override object Settings => _cfg;
        public override string MenuCard => "Player";
        public override int MenuOrder => 10;

        private static bool Allowed => GameState.InRaid && GameState.CombatAllowed;
        private static bool Uses => _cfg.InfiniteUses && Allowed;

        private struct Saved { public MedKitComponent Med; public float MedValue; public FoodDrinkComponent Food; public float FoodValue; }
        private static readonly Dictionary<IntPtr, Saved> _saved = new Dictionary<IntPtr, Saved>();
        private static int _inResidue;
        private static int _keyDepth;
        private static KeyComponent _key;
        private static int _keyCount;

        public override void Init()
        {
            Hooks.Enable(new UsePatch("Added"));
            Hooks.Enable(new UsePatch("Started"));
            Hooks.Enable(new UsedPatch());
            Hooks.Enable(new KeepItemPatch());
            Hooks.Enable(new KeyPatch(typeof(WorldInteractiveObject)));
            Hooks.Enable(new KeyPatch(typeof(KeycardDoor)));
        }

        // Meds and food

        private static bool Mine(MedEffect effect) => ReferenceEquals(effect.HealthController?.Player, GameState.Local);

        private static void Remember(MedEffect effect)
        {
            if (!Uses || _saved.ContainsKey(effect.Pointer) || !Mine(effect)) return;
            var s = new Saved { Med = effect._medKit, Food = effect._foodDrink };
            if (s.Med != null) s.MedValue = s.Med.HpResource;
            if (s.Food != null) s.FoodValue = s.Food.HpPercent;
            if (_saved.Count > 64) _saved.Clear();
            _saved[effect.Pointer] = s;
        }

        private sealed class UsePatch : ModulePatch
        {
            private readonly string _name;
            public UsePatch(string name) : base("UsePatch " + name) => _name = name;
            protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(MedEffect), _name);

            [PatchPostfix]
            private static void Postfix(MedEffect __instance)
            {
                try { Remember(__instance); }
                catch (Exception ex) { Log.ErrorOnce("gear.remember", ex); }
            }
        }

        private sealed class UsedPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(MedEffect), nameof(MedEffect.Residue));

            [PatchPrefix]
            private static void Prefix(MedEffect __instance, out bool __state)
            {
                __state = false;
                try
                {
                    if (!Uses || !Mine(__instance)) return;
                    Remember(__instance);
                    __state = true;
                    _inResidue++;
                }
                catch (Exception ex) { Log.ErrorOnce("gear.residue", ex); }
            }

            [PatchFinalizer]
            private static Exception Finalizer(MedEffect __instance, bool __state, Exception __exception)
            {
                if (!__state) return __exception;
                _inResidue--;
                try
                {
                    if (!_saved.Remove(__instance.Pointer, out var s)) return __exception;
                    if (s.Med != null) { s.Med.HpResource = s.MedValue; s.Med.Item.RaiseRefreshEvent(false, false); }
                    if (s.Food != null) { s.Food.HpPercent = s.FoodValue; s.Food.Item.RaiseRefreshEvent(false, false); }
                }
                catch (Exception ex) { Log.ErrorOnce("gear.restore", ex); }
                return __exception;
            }
        }

        private sealed class KeepItemPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MedEffectHelper), nameof(MedEffectHelper.RemoveItem));

            [PatchPrefix]
            private static bool Prefix(ref bool __result)
            {
                if (_inResidue <= 0) return true;
                __result = false;
                return false;
            }
        }

        // Keys and keycards

        private sealed class KeyPatch : ModulePatch
        {
            private readonly Type _door;
            public KeyPatch(Type door) : base("KeyPatch " + door.Name) => _door = door;
            protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(_door, "UnlockOperation");

            [PatchPrefix]
            private static void Prefix(KeyComponent key, Player player, out bool __state)
            {
                __state = false;
                try
                {
                    if (_keyDepth++ > 0) return;
                    if (!Uses || !_cfg.InfiniteKeys || key == null || !ReferenceEquals(player, GameState.Local)) return;
                    _key = key;
                    _keyCount = key.NumberOfUsages;
                    key.NumberOfUsages = _keyCount - 1;
                    __state = true;
                }
                catch (Exception ex) { Log.ErrorOnce("gear.key", ex); }
            }

            [PatchFinalizer]
            private static Exception Finalizer(bool __state, Exception __exception)
            {
                _keyDepth--;
                if (!__state || _key == null) return __exception;
                try { _key.NumberOfUsages = _keyCount; _key.Item.RaiseRefreshEvent(false, false); }
                catch (Exception ex) { Log.ErrorOnce("gear.keyrestore", ex); }
                _key = null;
                return __exception;
            }
        }

        // Repair

        private static void Repair()
        {
            if (!Allowed) { MenuSystem.Toast("Not in a raid"); return; }
            var eq = GameState.Local?.Profile?.Inventory?.Equipment;
            if (eq == null) { MenuSystem.Toast("No equipment found"); return; }
            int items = 0;
            try
            {
                var seen = new HashSet<Item>();
                foreach (var slot in eq.AllSlots) RepairIn(slot?.ContainedItem, seen, ref items, 0);
            }
            catch (Exception ex) { Log.ErrorOnce("gear.repair", ex); }
            MenuSystem.Toast(items == 0 ? "Gear already at full durability" : $"Repaired {items} item{(items == 1 ? "" : "s")}");
        }

        private static void RepairIn(Item item, HashSet<Item> seen, ref int count, int depth)
        {
            if (item == null || depth > 12 || !seen.Add(item)) return;
            if (item.TryGetItemComponent(out RepairableComponent r))
            {
                float max = r.TemplateDurability > 0 ? Mathf.Max(r.MaxDurability, r.TemplateDurability) : r.MaxDurability;
                if (r.Durability < max - 0.01f || r.MaxDurability < max - 0.01f)
                {
                    r.MaxDurability = max;
                    r.Durability = max;
                    item.RaiseRefreshEvent(false, false);
                    count++;
                }
            }
            if (item is CompoundItem c)
                foreach (var slot in c.AllSlots) RepairIn(slot?.ContainedItem, seen, ref count, depth + 1);
        }

        // Frame and menu

        public override void Update()
        {
            Hotkey.Toggle(_cfg.InfiniteUsesKey, ref _cfg.InfiniteUses, "Infinite item uses");
            if (Hotkey.Down(_cfg.RepairKey)) Repair();
            if (!GameState.InRaid && _saved.Count > 0) _saved.Clear();
            _inResidue = _keyDepth = 0;
        }

        public override void ListActive(List<string> into)
        {
            if (Allowed && _cfg.InfiniteUses) into.Add("infinite item uses");
        }

        public override void DrawMenu(Ui ui)
        {
            ui.Separator();
            ui.Tip("Meds, food and stims keep their uses");
            ui.Toggle("Infinite item uses", ref _cfg.InfiniteUses, ref _cfg.InfiniteUsesKey);
            using (ui.Disabled(!_cfg.InfiniteUses))
            {
                ui.Tip("Keys and keycards keep their uses");
                ui.Toggle("Keys too", ref _cfg.InfiniteKeys);
            }
            ui.Keybind("Repair key", ref _cfg.RepairKey);
            ui.Tip("Your armor and weapons back to new");
            if (ui.Button("Repair equipped gear")) Repair();
        }
    }
}
