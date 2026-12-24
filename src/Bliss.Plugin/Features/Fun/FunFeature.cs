using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Bliss.Core;
using Bliss.Game;
using Bliss.Menu;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Il2Cpp;

namespace Bliss.Features.Fun
{
    [Order(380)]
    public sealed class FunFeature : Feature
    {
        public sealed class Config
        {
            public bool FoundInRaid;
            public bool IntoInventory = true;
            public int Count = 1;
        }

        private static readonly Config _cfg = new Config();
        public override string Id => "fun";
        public override object Settings => _cfg;
        public override string MenuCard => "Fun";

        private static bool Allowed => GameState.InRaid && GameState.CombatAllowed;

        // Catalog and search

        private struct Entry { public string Name; public string Lower; public string Id; }
        private static List<Entry> _catalog;
        private string _query = "";
        private string[] _names = new string[0];
        private string[] _ids = new string[0];
        private int _pick;
        private bool _busy;

        private static void BuildCatalog()
        {
            if (_catalog != null) return;
            var list = new List<Entry>();
            try
            {
                var factory = Singleton<ItemFactory>.Instance;
                if (factory?.ItemTemplates == null) return;
                foreach (var kv in factory.ItemTemplates)
                {
                    var t = kv.Value;
                    if (t == null || t.Prefab == null || string.IsNullOrEmpty(t.Prefab.path)) continue;
                    string id = kv.Key.ToString(), name;
                    try { name = LocalizationExtensions.LocalizedName(kv.Key); } catch { name = null; }
                    if (string.IsNullOrEmpty(name) || name == t.NameLocalizationKey) name = t.Name ?? id;
                    list.Add(new Entry { Name = name, Lower = name.ToLowerInvariant(), Id = id });
                }
                list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                _catalog = list;
            }
            catch (Exception ex) { Log.ErrorOnce("fun.catalog", ex); }
        }

        private void Search()
        {
            BuildCatalog();
            if (_catalog == null) { MenuSystem.Toast("Item list not ready yet"); return; }
            string q = (_query ?? "").Trim().ToLowerInvariant();
            if (q.Length == 0) { _names = new string[0]; _ids = new string[0]; return; }
            var hits = _catalog.Where(e => e.Lower.StartsWith(q))
                .Concat(_catalog.Where(e => !e.Lower.StartsWith(q) && e.Lower.Contains(q)))
                .Concat(_catalog.Where(e => e.Id == q))
                .Take(60).ToList();
            _names = hits.Select(e => e.Name).ToArray();
            _ids = hits.Select(e => e.Id).ToArray();
            _pick = 0;
            if (hits.Count == 0) MenuSystem.Toast("No items match \"" + _query.Trim() + "\"");
        }

        // Spawning

        private async void Spawn()
        {
            if (!Allowed) { MenuSystem.Toast("Not in a raid"); return; }
            if (_busy || _ids.Length == 0 || _pick < 0 || _pick >= _ids.Length) return;
            var me = GameState.Local;
            var world = Singleton<GameWorld>.Instance;
            var factory = Singleton<ItemFactory>.Instance;
            if (me == null || world == null || factory == null) return;

            string tpl = _ids[_pick], name = _names[_pick];
            _busy = true;
            try
            {
                var items = new List<Item>();
                var first = factory.GetPresetItem(tpl);
                if (first == null) { MenuSystem.Toast("Can't create " + name); return; }
                int want = Mathf.Clamp(_cfg.Count, 1, MaxCount);
                int perItem = Mathf.Max(1, first.StackMaxSize);
                for (int left = want; left > 0; left -= perItem)
                {
                    var it = items.Count == 0 ? first : factory.GetPresetItem(tpl);
                    if (it == null) break;
                    if (perItem > 1) it.StackObjectsCount = Mathf.Min(left, perItem);
                    items.Add(it);
                }

                if (_cfg.FoundInRaid)
                    foreach (var it in items.SelectMany(i => i.GetAllItems())) it.SpawnedInSession = true;

                var resources = items.SelectMany(it => it.GetAllItems()).SelectMany(it => it.Template.AllResources)
                    .Where(r => !string.IsNullOrEmpty(r?.path)).DistinctBy(r => (r.path, r.rcid)).ToIl2CppList();
                try
                {
                    await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Local,
                        resources, Diz.Jobs.JobYieldPriority.Immediate, null, Il2CppSystem.Threading.CancellationToken.None).AsManaged();
                }
                catch (Exception ex) { Log.Error("Fun: bundles for " + name + " failed: " + ex.GetBaseException().Message); MenuSystem.Toast("Couldn't load " + name); return; }

                me = GameState.Local;
                world = Singleton<GameWorld>.Instance;
                if (me == null || world == null || !Allowed) return;

                // One at a time
                int picked = 0;
                bool room = _cfg.IntoInventory;
                foreach (var item in items)
                {
                    me = GameState.Local;
                    if (me == null || !Allowed) break;
                    world.ThrowItem(item, me, null);
                    if (!room) continue;
                    if (await PickUp(me, item)) picked++;
                    else room = false;
                }
                int units = 0;
                foreach (var it in items) units += Mathf.Max(1, it.StackObjectsCount);
                string what = units > 1 ? $"{units}x {name}" : name;
                MenuSystem.Toast(!_cfg.IntoInventory ? "Spawned " + what
                    : picked == items.Count ? what + " added to your inventory"
                    : picked == 0 ? "No room: " + what + " is on the ground" : $"{picked} of {items.Count} in your inventory, the rest on the ground");
            }
            catch (Exception ex) { Log.ErrorOnce("fun.spawn", ex); MenuSystem.Toast("Spawning " + name + " failed (see log)"); }
            finally { _busy = false; }
        }

        private const int MaxCount = 100;

        private static async Task<bool> PickUp(Player me, Item item)
        {
            try
            {
                var ic = me.InventoryController;
                var eq = ic?.Inventory?.Equipment;
                if (eq == null) return false;
                var place = ItemManipulator.QuickFindAppropriatePlace(item, ic, eq.AsIl2CppEnumerable<CompoundItem>(), ItemManipulator.EMoveItemOrder.PickUp, true);
                if (place.Failed) return false;
                var result = await ic.TryRunNetworkTransaction(place, null).AsManaged();
                return result != null && result.Succeed;
            }
            catch (Exception ex) { Log.ErrorOnce("fun.pickup", ex); return false; }
        }

        // Airdrop

        private static void Airdrop()
        {
            if (!Allowed) { MenuSystem.Toast("Not in a raid"); return; }
            var me = GameState.Local;
            var world = Singleton<GameWorld>.Instance;
            if (me == null || world == null) return;
            try
            {
                if ((world as ClientGameWorld)?.ClientSynchronizableObjectLogicProcessor?.ServerAirdropManager == null) { MenuSystem.Toast("No airdrops on this map (or they're off for this raid)"); return; }
                world.InitAirdrop(null, true, me.Position);
                MenuSystem.Toast("Airdrop on the way");
            }
            catch (Exception ex) { Log.ErrorOnce("fun.airdrop", ex); MenuSystem.Toast("Airdrop failed (see log)"); }
        }

        // Menu

        public override void DrawMenu(Ui ui)
        {
            ui.Tip("Type part of an item's name and press Enter");
            if (ui.TextField("Search items", ref _query, 40)) Search();
            if (_names.Length > 0)
            {
                ui.Dropdown("Item", ref _pick, _names);
                ui.Tip("Ammo and money come in full stacks");
                ui.SliderInt("Count", ref _cfg.Count, 1, MaxCount);
                ui.Tip("Straight into your rig, pockets or backpack");
                ui.Toggle("Into inventory", ref _cfg.IntoInventory);
                ui.Tip("Counts for quests that want found in raid items");
                ui.Toggle("Found in raid", ref _cfg.FoundInRaid);
                using (ui.Disabled(_busy || !Allowed))
                    if (ui.Button(_busy ? "Spawning..." : _cfg.IntoInventory ? "Spawn into inventory" : "Spawn near me")) Spawn();
            }

            ui.Separator();
            ui.Tip("Calls a supply plane to the nearest drop point");
            using (ui.Disabled(!Allowed))
                if (ui.Button("Request airdrop")) Airdrop();
        }
    }
}
