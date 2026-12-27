using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace VideoMonitor
{
    /// <summary>
    /// 家具を材料で作るレシピ。
    /// ゲームは MOD の家具を「ワークショップ」の作業台に材料なしで並べるので、その家具を複製して材料を付け、
    /// キャシーのクラフト（キャシー本人・キャシーの作業台・キャシーワークステーション）と木の作業台に足す。
    /// 設定で「レシピだけ / ワークショップだけ / 両方」を選べる。
    /// </summary>
    internal static class Recipes
    {
        internal static ConfigEntry<string> Mode;          // Recipe / Workshop / Both
        internal static ConfigEntry<int> CassiePanel;     // キャシーのクラフト（16）
        internal static ConfigEntry<int> WoodPanel;       // 木の作業台（2）
        private const int WorkshopPanel = 25;

        private class Mat { public string[] Keys; public string Ja; public int Count; }
        private class Def { public string[] Items; public bool Cassie; public Mat[] Mats; }

        private static Mat M(string ja, int n, params string[] keys) => new Mat { Ja = ja, Count = n, Keys = keys };

        private static readonly Def[] defs =
        {
            new Def { Items = new[] { "ws_VideoMonitor", "ws_VideoMonitorWall" }, Cassie = true,
                Mats = new[] { M("鉄インゴット", 2, "ironingot_01"), M("ガラス", 2, "glass_01", "glass_02", "item_glass_01"), M("エレキールの筋肉", 1, "elecmuscle_01") } },
            new Def { Items = new[] { "ws_VideoMonitorDJBooth", "ws_VideoMonitorMiniCompo" }, Cassie = true,
                Mats = new[] { M("鉄インゴット", 2, "ironingot_01"), M("メロディーフロア", 1, "deco_fancy_melody_01"), M("エレキールの筋肉", 1, "elecmuscle_01") } },
            new Def { Items = new[] { "ws_VideoMonitorWalkman" }, Cassie = true,
                Mats = new[] { M("鉄インゴット", 1, "ironingot_01"), M("メロディーフロア", 1, "deco_fancy_melody_01"), M("コア", 1, "orb_core_01") } },
            new Def { Items = new[] { "ws_VideoMonitorFrame", "ws_VideoMonitorFrameV" }, Cassie = false,
                Mats = new[] { M("枝", 4, "branch_01"), M("布", 2, "fabric_01") } },
            new Def { Items = new[] { "ws_VideoMonitorPhotoFrame", "ws_VideoMonitorPhotoFrameV" }, Cassie = false,
                Mats = new[] { M("枝", 2, "branch_01"), M("布", 1, "fabric_01") } },
        };

        private static GameObject holder;
        private static ItemData[] allItems;
        private static readonly List<CraftInfo> made = new List<CraftInfo>();
        private static readonly List<ItemData> sources = new List<ItemData>();
        private static readonly Dictionary<string, ItemData> resolved = new Dictionary<string, ItemData>();

        internal static void Bind(ConfigFile cfg)
        {
            Mode = cfg.Bind("Craft", "Mode", "Recipe",
                new ConfigDescription("How the furniture is made. Recipe = at workbenches with materials / Workshop = at the Workshop without materials, as before / Both = both\n家具の作り方。Recipe = 作業台で材料を使って作る / Workshop = これまでどおりワークショップで材料なし / Both = 両方",
                    new AcceptableValueList<string>("Recipe", "Workshop", "Both")));
            CassiePanel = cfg.Bind("Craft", "CassieCraftID", 16, "Craft screen number that gets the Monitor / DJ Booth / Mini Stereo / Walkman recipes (16 = Cassie's crafting)\nモニター・DJブース・ミニコンポ・ウォークマンのレシピを足すクラフト画面の番号（16 = キャシーのクラフト）");
            WoodPanel = cfg.Bind("Craft", "WoodBenchID", 2, "Craft screen number that gets the Picture Frame / Photo Frame recipes (2 = Wood Workbench)\n額縁・フォトフレームのレシピを足すクラフト画面の番号（2 = 木の作業台）");
        }

        private static bool UseRecipe => Mode.Value != "Workshop";
        private static bool UseWorkshop => Mode.Value != "Recipe";

        private static bool Valid()
        {
            if (holder == null || made.Count == 0) return false;
            foreach (var s in sources) if (s == null || s.itemObj == null) return false;
            return true;
        }

        // ゲームが MOD の家具を読み直したら（シーンの開始など）作り直す
        [HarmonyPostfix]
        [HarmonyPatch(typeof(WorkshopItemManager), nameof(WorkshopItemManager.LoadWorkshopItems))]
        private static void LoadWorkshopItems_Postfix()
        {
            try { Names(); } catch (Exception e) { Plugin.Log.LogWarning("names: " + e.Message); }
            try { Build(); } catch (Exception e) { Plugin.Log.LogWarning("recipes: " + e); }
        }

        // 家具の名前（日本語・英語）。ワークショップの家具は名前が1つしか持てないので、言語ごとの名前をここで入れる
        private static readonly Dictionary<string, (string ja, string en)> itemNames = new Dictionary<string, (string, string)>
        {
            { "ws_VideoMonitor", ("Video Monitor", "Video Monitor") },
            { "ws_VideoMonitorWall", ("Video Monitor (スタンドなし)", "Video Monitor (no stand)") },
            { "ws_VideoMonitorDJBooth", ("DJブース", "DJ Booth") },
            { "ws_VideoMonitorMiniCompo", ("ミニコンポ", "Mini Stereo") },
            { "ws_VideoMonitorWalkman", ("ウォークマン", "Walkman") },
            { "ws_VideoMonitorFrame", ("額縁（横）", "Picture Frame (landscape)") },
            { "ws_VideoMonitorFrameV", ("額縁（縦）", "Picture Frame (portrait)") },
            { "ws_VideoMonitorPhotoFrame", ("フォトフレーム（横）", "Photo Frame (landscape)") },
            { "ws_VideoMonitorPhotoFrameV", ("フォトフレーム（縦）", "Photo Frame (portrait)") },
        };

        private static void Names()
        {
            var list = Plugin.MN?.workshopItemMN?.workshopItemData;
            if (list == null) return;
            foreach (var d in list)
            {
                if (d == null || !itemNames.TryGetValue(d.gameObject.name, out var n)) continue;
                d.itemName = n.ja;   // 言語 0（日本語）はこちらを使う
                var a = new string[Math.Max(3, d.localizeName?.Length ?? 0)];
                for (int i = 0; i < a.Length; i++) a[i] = i == 0 ? n.ja : n.en;
                d.localizeName = a;
            }
        }

        // クラフト画面を開く前（キャシー・作業台・ワークステーションのどれでも）に、足りなければ足す
        [HarmonyPrefix]
        [HarmonyPriority(200)]
        [HarmonyPatch(typeof(InventoryManager), nameof(InventoryManager.CraftOpen))]
        private static void CraftOpen_Prefix()
        {
            try
            {
                if (!Valid()) Build();
                else Apply();
            }
            catch (Exception e) { Plugin.Log.LogWarning("recipes: " + e); }
        }

        private static void Build()
        {
            var mn = Plugin.MN;
            if (mn == null || mn.craftMN == null || mn.workshopItemMN == null || mn.itemMN == null) return;
            // 前の複製を外す
            Remove(made);
            foreach (var c in made) if (c != null) UnityEngine.Object.Destroy(c.gameObject);
            made.Clear();
            sources.Clear();
            resolved.Clear();
            if (holder == null)
            {
                holder = new GameObject("VideoMonitorRecipes");
                UnityEngine.Object.DontDestroyOnLoad(holder);
                holder.SetActive(false);
            }
            foreach (var d in defs)
            {
                var req = new List<CraftInfo.Required>();
                var names = new List<string>();
                foreach (var m in d.Mats)
                {
                    var it = Resolve(mn, m);
                    if (it == null) { Plugin.Log.LogWarning($"recipes: material {m.Ja} not found"); continue; }
                    req.Add(new CraftInfo.Required { itemData = it, count = m.Count });
                    names.Add($"{m.Ja}({it.gameObject.name})x{m.Count}");
                }
                if (req.Count != d.Mats.Length) { Plugin.Log.LogWarning($"recipes: {string.Join(",", d.Items)} skipped (materials missing)"); continue; }
                foreach (var key in d.Items)
                {
                    var src = mn.workshopItemMN.workshopItemData.FirstOrDefault(x => x != null && x.gameObject.name == key);
                    if (src == null) { Plugin.Log.LogInfo($"recipes: {key} is not installed, skipped"); continue; }
                    var go = UnityEngine.Object.Instantiate(src.gameObject, holder.transform);
                    go.name = key;
                    var ci = go.GetComponent<CraftInfo>() ?? go.AddComponent<CraftInfo>();
                    ci.required = req.ToArray();
                    ci.shopTrade = new CraftInfo.Required[0];
                    ci.category = src.GetComponent<CraftInfo>()?.category ?? ci.category;
                    var tag = d.Cassie ? CassiePanel.Value : WoodPanel.Value;
                    go.AddComponent<RecipePanel>().Panel = tag;
                    made.Add(ci);
                    sources.Add(src);
                    Plugin.Log.LogInfo($"recipes: {src.itemName} = {string.Join(" + ", names)} (craft {tag})");
                }
            }
            Apply();
        }

        /// <summary>複製したレシピをクラフト画面に足す（設定によってワークショップの方を外す）</summary>
        private static void Apply()
        {
            var cm = Plugin.MN?.craftMN;
            if (cm == null || cm.craftData == null) return;
            if (UseRecipe)
            {
                foreach (var g in made.Where(c => c != null).GroupBy(c => c.GetComponent<RecipePanel>().Panel))
                    AddTo(cm, g.Key, g);
            }
            else Remove(made);
            // ワークショップの方：レシピだけにするなら、レシピを用意した家具を外す
            if (WorkshopPanel < cm.craftData.Length && cm.craftData[WorkshopPanel]?.craftInfo != null)
            {
                var keys = new HashSet<string>(sources.Where(s => s != null).Select(s => s.gameObject.name));
                var list = cm.craftData[WorkshopPanel].craftInfo.ToList();
                if (!UseWorkshop && made.Count > 0)
                {
                    int n = list.RemoveAll(c => c != null && keys.Contains(c.gameObject.name));
                    if (n > 0) cm.craftData[WorkshopPanel].craftInfo = list.ToArray();
                }
                else
                {
                    // 両方 / ワークショップ：外していたものを戻す
                    bool changed = false;
                    foreach (var s in sources)
                    {
                        var c = s?.GetComponent<CraftInfo>();
                        if (c != null && !list.Contains(c)) { list.Add(c); changed = true; }
                    }
                    if (changed) cm.craftData[WorkshopPanel].craftInfo = list.ToArray();
                }
            }
        }

        private static void AddTo(CraftManager cm, int panel, IEnumerable<CraftInfo> add)
        {
            if (panel < 0 || panel >= cm.craftData.Length || cm.craftData[panel] == null) return;
            var list = new List<CraftInfo>(cm.craftData[panel].craftInfo ?? new CraftInfo[0]);
            bool changed = false;
            foreach (var c in add)
                if (!list.Contains(c)) { list.Add(c); changed = true; }
            if (changed)
            {
                cm.craftData[panel].craftInfo = list.ToArray();
                Plugin.Log.LogInfo($"recipes: added to craft {panel} ({cm.craftData[panel].craftName})");
            }
        }

        private static void Remove(IEnumerable<CraftInfo> rem)
        {
            var cm = Plugin.MN?.craftMN;
            if (cm?.craftData == null) return;
            var set = new HashSet<CraftInfo>(rem.Where(c => c != null));
            if (set.Count == 0) return;
            foreach (var d in cm.craftData)
            {
                if (d?.craftInfo == null) continue;
                if (d.craftInfo.Any(set.Contains)) d.craftInfo = d.craftInfo.Where(c => !set.Contains(c)).ToArray();
            }
        }

        /// <summary>材料を探す。候補の名前で見つからなければ、ゲームのレシピの中から日本語名で探す</summary>
        private static ItemData Resolve(ManagersScript mn, Mat m)
        {
            if (resolved.TryGetValue(m.Ja, out var hit)) return hit;
            ItemData first = null;
            foreach (var k in m.Keys)
            {
                var it = mn.itemMN.FindItem(k);
                if (it == null) continue;
                // アイテム ID を指定しているので、見つかればそれを使う（日本語名が少し違っても）
                return resolved[m.Ja] = it;
            }
            foreach (var d in mn.craftMN.craftData)
            {
                if (d?.craftInfo == null) continue;
                foreach (var c in d.craftInfo)
                {
                    if (c == null) continue;
                    var p = c.GetComponent<ItemData>();
                    if (p != null && p.itemName == m.Ja) return resolved[m.Ja] = p;
                    if (c.required == null) continue;
                    foreach (var r in c.required)
                        if (r?.itemData != null && r.itemData.itemName == m.Ja) return resolved[m.Ja] = r.itemData;
                }
            }
            // ゲームのアイテム全部（Resources/Items）から日本語名で探す。重いので、見つからないときだけ
            try
            {
                if (allItems == null)
                {
                    allItems = Resources.LoadAll<GameObject>("Items")
                        .Select(g => g != null ? g.GetComponent<ItemData>() : null).Where(x => x != null).ToArray();
                    Plugin.Log.LogInfo($"recipes: scanned {allItems.Length} items");
                }
                var exact = allItems.FirstOrDefault(x => x.itemName == m.Ja);
                if (exact != null) return resolved[m.Ja] = exact;
                var near = allItems.Where(x => !string.IsNullOrEmpty(x.itemName) && x.itemName.Contains(m.Ja)).Take(12)
                    .Select(x => $"{x.itemName}({x.gameObject.name})").ToArray();
                if (near.Length > 0) Plugin.Log.LogWarning($"recipes: {m.Ja}: similar items: {string.Join(", ", near)}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("recipes: item scan failed: " + e.Message); }
            if (first != null)
            {
                Plugin.Log.LogWarning($"recipes: {m.Ja}: no exact name match, using {first.gameObject.name} ({first.itemName})");
                return resolved[m.Ja] = first;
            }
            return null;
        }
    }

    /// <summary>複製したレシピがどのクラフト画面に入るかの印</summary>
    internal class RecipePanel : MonoBehaviour { public int Panel; }
}
