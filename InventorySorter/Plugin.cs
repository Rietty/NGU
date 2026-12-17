using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace NguInventorySorter
{
    [BepInPlugin(Guid, "NGU Inventory Sorter", "1.3.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "ngu.inventorysorter";

        private ConfigEntry<KeyboardShortcut> _sortKey;
        private ConfigEntry<string> _rules;
        private ConfigEntry<string> _typeOrder;
        private ConfigEntry<bool> _skipMergeSlots;
        private ConfigEntry<int> _skipFirstSlots;
        private ConfigEntry<bool> _pinLocked;
        private ConfigEntry<float> _autoSortSeconds;
        private ConfigEntry<EmptySlotPlacement> _emptySlots;
        private ConfigEntry<bool> _dump;
        private bool _manualSort;
        private ConfigEntry<string> _colorOrder;
        private readonly List<KeyValuePair<string, ConfigEntry<string>>> _colorGroups = new List<KeyValuePair<string, ConfigEntry<string>>>();

        public enum EmptySlotPlacement { First, Last }

        // Icon background colour of each item ID, extracted from the game's icon art.
        // (The colour is baked into the picture; the game has no field for it.)
        private static readonly string[][] DefaultColorGroups =
        {
            new[] { "White",      "40-65,75,77,103-109,432-433,438,504-505" },
            new[] { "LightBlue",  "66-74,76,78-93,102,119-120,129,162,171-172,196-197,212,293,297,344,390,434-436,506" },
            new[] { "Pink",       "94-101,110-118,121-128,437,439" },
            new[] { "Purple",     "130-158,163,440-441" },
            new[] { "Gold",       "159-161,164-170,173-189,336,442-443" },
            new[] { "Slate",      "190-236,250,278-287,289-292,298-300,444-446,515-599" },
            new[] { "Mint",       "237-249,251-264,294,447-448" },
            new[] { "Beige",      "265-277,288,295-296,301,303-314,335,337-341,343,449-450" },
            new[] { "Mauve",      "315-334,342,345-351,391,451-452" },
            new[] { "Periwinkle", "352-389" },
            new[] { "Lime",       "392-415" },
            new[] { "Salmon",     "416-428,430-431,453-468,496-503" },
            new[] { "Magenta",    "469-495" },
            new[] { "Olive",      "507-514" },
            new[] { "Cream",      "1-39" },
        };

        private Character _character;
        private float _nextAutoSort;

        private void Awake()
        {
            _sortKey = Config.Bind("General", "SortKey", new KeyboardShortcut(KeyCode.F8),
                "Hotkey that sorts the inventory.");

            _rules = Config.Bind("Rules", "SortBy", "Color, Type, Id-, Level-",
                "Comma-separated sort keys, applied in order (later keys break ties). " +
                "Append '-' to reverse a key. Keys: Color, Type, Id, Level, Name, Locked, Maxed, Boss, Power, Toughness. " +
                "Examples: 'Color, Type, Id-, Level-' | 'Type, Id-, Level-' | 'Locked, Color, Name'.");

            _dump = Config.Bind("Debug", "DumpOnSort", true,
                "Write BepInEx\\inventorysorter-dump.txt (every slot before and after) on each manual sort.");

            _emptySlots = Config.Bind("Rules", "EmptySlots", EmptySlotPlacement.First,
                "Where empty slots go after sorting: First or Last.");

            _colorOrder = Config.Bind("Rules", "ColorOrder", "White, LightBlue, Pink, Purple, Gold, Slate, Mint, Beige, Mauve, Periwinkle, Lime, Salmon, Magenta, Olive, Cream, Other",
                "Order used by the 'Color' sort key (the icon's background colour). " +
                "Names must match the [Colors] section; 'Other' = any item not listed there.");

            foreach (var g in DefaultColorGroups)
            {
                _colorGroups.Add(new KeyValuePair<string, ConfigEntry<string>>(g[0],
                    Config.Bind("Colors", g[0], g[1], "Item IDs whose icon has a " + g[0] + " background (ranges like 40-65 allowed).")));
            }

            _typeOrder = Config.Bind("Rules", "TypeOrder",
                "Weapon, Head, Chest, Legs, Boots, Accessory, MacGuffin, atkBoost, defBoost, specBoost, Misc",
                "Order used by the 'Type' sort key. Values: Head, Chest, Legs, Boots, Weapon, Accessory, " +
                "atkBoost (power boosts), defBoost (toughness boosts), specBoost (special boosts), MacGuffin, Misc. " +
                "Types left out are placed after the listed ones.");

            _skipMergeSlots = Config.Bind("Pinning", "SkipMergeSlots", true,
                "Leave the inventory auto-merge slots (the first N slots, N = your merge-slot count) untouched.");

            _skipFirstSlots = Config.Bind("Pinning", "SkipFirstSlots", 0,
                "Additionally leave the first N inventory slots untouched (whichever of this and the merge slots is larger wins).");

            _pinLocked = Config.Bind("Pinning", "PinLocked", false,
                "If true, locked items (shift-clicked) stay in their current slot and everything else sorts around them.");

            _autoSortSeconds = Config.Bind("General", "AutoSortSeconds", 0f,
                "If > 0, automatically sort every N seconds (skipped while dragging an item). 0 = hotkey only.");

            Logger.LogInfo("NGU Inventory Sorter loaded. Press " + _sortKey.Value + " to sort.");
        }

        private void Update()
        {
            if (_sortKey.Value.IsDown())
            {
                Config.Reload(); // pick up edits to the .cfg without restarting the game
                TrySort(manual: true);
                return;
            }

            float interval = _autoSortSeconds.Value;
            if (interval > 0f && Time.unscaledTime >= _nextAutoSort)
            {
                _nextAutoSort = Time.unscaledTime + Math.Max(interval, 1f);
                TrySort(manual: false);
            }
        }

        private void TrySort(bool manual)
        {
            try
            {
                if (_character == null)
                    _character = FindObjectOfType<Character>();
                if (_character == null || _character.inventory == null || _character.inventoryController == null)
                    return;

                var ic = _character.inventoryController;
                if (ic.midDrag || Input.GetMouseButton(0) || Input.GetMouseButton(1))
                {
                    if (manual) Logger.LogInfo("Not sorting while an item is being dragged.");
                    return;
                }

                _manualSort = manual;
                int swaps = Sort(_character);
                if (swaps > 0)
                    ic.updateInventory();
                if (manual || swaps > 0)
                    Logger.LogInfo("Inventory sorted (" + swaps + " swaps).");
            }
            catch (Exception e)
            {
                Logger.LogError("Sort failed: " + e);
            }
        }

        private int Sort(Character c)
        {
            Inventory inv = c.inventory;
            InventoryController ic = c.inventoryController;
            List<Equipment> slots = inv.inventory;

            int size = Math.Min(slots.Count, ic.curSpaces());
            int pinnedPrefix = Math.Max(0, _skipFirstSlots.Value);
            if (_skipMergeSlots.Value)
                pinnedPrefix = Math.Max(pinnedPrefix, ic.totalInvMergeSlots());

            // Which slots participate.
            var positions = new List<int>();
            for (int i = pinnedPrefix; i < size; i++)
            {
                Equipment e = slots[i];
                if (e == null) continue;
                if (_pinLocked.Value && e.id != 0 && !e.removable) continue;
                positions.Add(i);
            }
            if (positions.Count < 2) return 0;

            string before = (_dump.Value && _manualSort) ? DescribeSlots(c, size) : null;

            int aliased = positions.Count - new HashSet<Equipment>(positions.Select(p => slots[p]), RefEq.Instance).Count;
            if (aliased > 0)
                Logger.LogWarning(aliased + " inventory slot(s) share the same item object with another slot.");

            // Work purely with slot indices (never object identity), so shared objects can't confuse it.
            // src[k] = slot whose item should end up at positions[k].
            Comparison<Equipment> cmp = BuildComparison(c);
            int[] src = positions.ToArray();
            Array.Sort(src, (x, y) =>
            {
                int r = cmp(slots[x], slots[y]);
                return r != 0 ? r : x.CompareTo(y); // stable
            });

            // cur[s] = where the item originally in slot s is now; at[t] = which original slot's item is in t now.
            var cur = new Dictionary<int, int>();
            var at = new Dictionary<int, int>();
            foreach (int p in positions) { cur[p] = p; at[p] = p; }

            // Apply as a series of swaps through the game's own swap routine,
            // so loadouts (which store slot indices) are remapped correctly.
            int savedItem1 = inv.item1, savedItem2 = inv.item2;
            int swaps = 0;
            try
            {
                for (int k = 0; k < positions.Count; k++)
                {
                    int target = positions[k];
                    int from = cur[src[k]];
                    if (from == target) continue;

                    int displacedOrig = at[target];
                    inv.item1 = target;
                    inv.item2 = from;
                    inv.swapItems();
                    cur[src[k]] = target; at[target] = src[k];
                    cur[displacedOrig] = from; at[from] = displacedOrig;
                    swaps++;
                }
            }
            finally
            {
                inv.item1 = savedItem1;
                inv.item2 = savedItem2;
            }

            if (before != null)
                WriteDump(c, size, pinnedPrefix, before);

            // Self-check: the result must be in order.
            for (int k = 1; k < positions.Count; k++)
            {
                Equipment a = slots[positions[k - 1]], b = slots[positions[k]];
                if (cmp(a, b) > 0)
                {
                    Logger.LogWarning("Sort self-check failed at slot " + (positions[k] + 1) +
                        ": id " + a.id + " (" + a.type + ") came before id " + b.id + " (" + b.type + ").");
                    break;
                }
            }
            return swaps;
        }

        private Comparison<Equipment> BuildComparison(Character c)
        {
            var typeRank = ParseTypeOrder(_typeOrder.Value);
            var colorRank = BuildColorRank();
            bool emptiesFirst = _emptySlots.Value == EmptySlotPlacement.First;
            var keys = new List<Comparison<Equipment>>();

            foreach (string raw in (_rules.Value ?? "").Split(','))
            {
                string token = raw.Trim();
                if (token.Length == 0) continue;
                bool desc = token.EndsWith("-") || token.StartsWith("-");
                string name = token.Trim('-', '+', ' ').ToLowerInvariant();

                Comparison<Equipment> key;
                switch (name)
                {
                    case "color":
                    case "colour": key = (a, b) => ColorRank(colorRank, a.id).CompareTo(ColorRank(colorRank, b.id)); break;
                    case "type": key = (a, b) => Rank(typeRank, a.type).CompareTo(Rank(typeRank, b.type)); break;
                    case "id": key = (a, b) => a.id.CompareTo(b.id); break;
                    case "level": key = (a, b) => a.level.CompareTo(b.level); break;
                    case "name": key = (a, b) => string.Compare(ItemName(c, a), ItemName(c, b), StringComparison.OrdinalIgnoreCase); break;
                    case "locked": key = (a, b) => (a.removable ? 1 : 0).CompareTo(b.removable ? 1 : 0); break; // locked first
                    case "maxed": key = (a, b) => (a.level >= 100 ? 0 : 1).CompareTo(b.level >= 100 ? 0 : 1); break; // maxed first
                    case "boss": key = (a, b) => a.bossRequired.CompareTo(b.bossRequired); break;
                    case "power": key = (a, b) => a.curAttack.CompareTo(b.curAttack); break;
                    case "toughness": key = (a, b) => a.curDefense.CompareTo(b.curDefense); break;
                    default:
                        Logger.LogWarning("Unknown sort key '" + token + "' ignored.");
                        continue;
                }
                if (desc)
                {
                    var asc = key;
                    key = (a, b) => asc(b, a);
                }
                keys.Add(key);
            }

            return (a, b) =>
            {
                if (ReferenceEquals(a, b)) return 0;
                bool aEmpty = a.id == 0, bEmpty = b.id == 0;
                if (aEmpty != bEmpty) return (aEmpty == emptiesFirst) ? -1 : 1;
                if (!aEmpty)
                {
                    foreach (var k in keys)
                    {
                        int r = k(a, b);
                        if (r != 0) return r;
                    }
                }
                return 0; // ties are broken by slot index in Sort()
            };
        }

        private Dictionary<part, int> ParseTypeOrder(string value)
        {
            var rank = new Dictionary<part, int>();
            int i = 0;
            foreach (string raw in (value ?? "").Split(','))
            {
                string s = raw.Trim();
                if (s.Length == 0) continue;
                try
                {
                    var p = (part)Enum.Parse(typeof(part), s, ignoreCase: true);
                    if (!rank.ContainsKey(p)) rank[p] = i++;
                }
                catch (ArgumentException)
                {
                    Logger.LogWarning("Unknown item type '" + s + "' in TypeOrder ignored.");
                }
            }
            return rank;
        }

        private string DescribeSlots(Character c, int size)
        {
            var colorOf = new Dictionary<int, string>();
            foreach (var g in _colorGroups)
                foreach (int id in ParseIds(g.Value.Value))
                    if (!colorOf.ContainsKey(id)) colorOf[id] = g.Key;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("slot\tpage\trow\tcol\tid\tname\ttype\tcolor\tlevel\tlocked");
            var slots = c.inventory.inventory;
            for (int i = 0; i < size; i++)
            {
                Equipment e = slots[i];
                if (e == null) { sb.AppendLine((i + 1) + "\tnull"); continue; }
                sb.Append(i + 1).Append('\t').Append(i / 60 + 1).Append('\t').Append(i % 60 / 12 + 1).Append('\t').Append(i % 12 + 1).Append('\t')
                  .Append(e.id).Append('\t').Append(e.id == 0 ? "" : ItemName(c, e)).Append('\t').Append(e.type).Append('\t')
                  .Append(colorOf.TryGetValue(e.id, out string col) ? col : (e.id == 0 ? "" : "Other")).Append('\t')
                  .Append(e.level).Append('\t').Append(e.removable ? "" : "locked").AppendLine();
            }
            return sb.ToString();
        }

        private void WriteDump(Character c, int size, int pinnedPrefix, string before)
        {
            string path = System.IO.Path.Combine(Paths.BepInExRootPath, "inventorysorter-dump.txt");
            var ic = c.inventoryController;
            string header =
                "time: " + DateTime.Now + "\n" +
                "SortBy: " + _rules.Value + "\nColorOrder: " + _colorOrder.Value + "\nTypeOrder: " + _typeOrder.Value +
                "\nEmptySlots: " + _emptySlots.Value + "\ncurSpaces: " + ic.curSpaces() + "  inventory.Count: " + c.inventory.inventory.Count +
                "  mergeSlots: " + ic.totalInvMergeSlots() + "  pinnedPrefix: " + pinnedPrefix + "  PinLocked: " + _pinLocked.Value + "\n";
            System.IO.File.WriteAllText(path,
                header + "\n=== BEFORE ===\n" + before + "\n=== AFTER ===\n" + DescribeSlots(c, size));
            Logger.LogInfo("Wrote " + path);
        }

        // item id -> position of its colour in ColorOrder
        private Dictionary<int, int> BuildColorRank()
        {
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int n = 0;
            foreach (string raw in (_colorOrder.Value ?? "").Split(','))
            {
                string s = raw.Trim();
                if (s.Length > 0 && !order.ContainsKey(s)) order[s] = n++;
            }
            int otherRank = order.TryGetValue("Other", out int o) ? o : n;

            var rank = new Dictionary<int, int>();
            foreach (var g in _colorGroups)
            {
                int r = order.TryGetValue(g.Key, out int gr) ? gr : otherRank;
                foreach (int id in ParseIds(g.Value.Value))
                    if (!rank.ContainsKey(id)) rank[id] = r;
            }
            rank[-1] = otherRank; // sentinel for unlisted ids
            return rank;
        }

        private static int ColorRank(Dictionary<int, int> rank, int id) =>
            rank.TryGetValue(id, out int r) ? r : rank[-1];

        private IEnumerable<int> ParseIds(string value)
        {
            foreach (string raw in (value ?? "").Split(','))
            {
                string s = raw.Trim();
                if (s.Length == 0) continue;
                int dash = s.IndexOf('-');
                if (dash > 0 && int.TryParse(s.Substring(0, dash), out int lo) && int.TryParse(s.Substring(dash + 1), out int hi))
                {
                    for (int i = lo; i <= hi; i++) yield return i;
                }
                else if (int.TryParse(s, out int single))
                {
                    yield return single;
                }
                else
                {
                    Logger.LogWarning("Bad item id '" + s + "' in [Colors] ignored.");
                }
            }
        }

        private static int Rank(Dictionary<part, int> rank, part p) =>
            rank.TryGetValue(p, out int r) ? r : 1000 + (int)p;

        private static string ItemName(Character c, Equipment e)
        {
            string[] names = c.itemInfo != null ? c.itemInfo.itemName : null;
            if (names != null && e.id >= 0 && e.id < names.Length && names[e.id] != null)
                return names[e.id];
            return e.id.ToString("D4");
        }

        private sealed class RefEq : IEqualityComparer<Equipment>
        {
            public static readonly RefEq Instance = new RefEq();
            public bool Equals(Equipment x, Equipment y) => ReferenceEquals(x, y);
            public int GetHashCode(Equipment obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }
}
