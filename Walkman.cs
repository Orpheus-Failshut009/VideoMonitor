using System;
using System.Collections;
using HarmonyLib;
using UnityEngine;

namespace VideoMonitor
{
    /// <summary>
    /// ウォークマン（持ち物から使う音楽プレーヤー）。
    ///  - 持ち物から使うと、設置せずにメニューを開く
    ///  - 再生の仕組みはミニコンポと同じ（ローカル・YouTube・ニコニコ・プレイリスト）
    ///  - 音は距離で小さくならない（いつもすぐそばにある扱い）
    ///  - 持ち物から無くなった（倉庫に入れた・捨てた）・死んだときは一時停止。もう一度使って再生する
    ///  - ゲームをロードし直したら止める（設定でオンなら、持っていれば前回の続きを自動で再生）
    /// </summary>
    public class Walkman : MonoBehaviour
    {
        private static Walkman instance;
        private VideoScreen player;
        private bool visible;
        private float checkTimer;
        private bool autoPending;
        private float autoSince;
        private float autoWait;
        private GUIStyle btnStyle, labelStyle, titleStyle;

        internal static VideoScreen Player => instance != null ? instance.EnsurePlayer() : null;

        private void Awake() => instance = this;

        private VideoScreen EnsurePlayer()
        {
            if (player != null) return player;
            var go = new GameObject("VideoMonitorWalkman");
            go.transform.SetParent(transform, false);
            player = go.AddComponent<VideoScreen>();
            player.InitPortable();
            return player;
        }

        internal static bool IsWalkmanKey(string key) =>
            !string.IsNullOrEmpty(key) && key == (Plugin.WalkmanItemKey.Value ?? "").Trim();

        /// <summary>プレイヤーの持ち物にウォークマンがあるか（マウスで持っている途中も含む）</summary>
        internal static bool HasWalkman()
        {
            try
            {
                var inv = Plugin.MN?.inventory;
                if (inv == null) return false;
                // マウスで持ち運び中（持ち物の画面でドラッグしている途中）
                var h = inv.hoverSlot;
                if (h != null && h.gameObject.activeSelf && h.stack > 0 && IsWalkmanKey(h.itemKey)) return true;
                if (inv.itemSlot == null) return false;
                // プレイヤーの持ち物は先頭の baseCount 個（50番以降は開いている倉庫の枠なので数えない）。
                // 空いた枠には前のアイテム名が残ることがあるので、個数も確かめる
                int n = Mathf.Min(inv.baseCount, inv.itemSlot.Length);
                for (int i = 0; i < n; i++)
                {
                    var s = inv.itemSlot[i];
                    if (s != null && s.stack > 0 && IsWalkmanKey(s.itemKey)) return true;
                }
            }
            catch { }
            return false;
        }

        // ---------- ゲームからの合図 ----------

        internal static void OnUse()
        {
            if (instance == null) return;
            instance.EnsurePlayer();
            instance.Show();
        }

        internal static void PauseFor(string reason, string message)
        {
            if (instance == null || instance.player == null) return;
            if (instance.player.PauseByGame())
            {
                Plugin.Log.LogInfo($"Walkman paused ({reason})");
                if (message != null) Plugin.Message(message);
            }
            if (instance.visible && reason != "menu") instance.Hide();
        }

        internal static void OnSceneLoaded()
        {
            if (instance == null) return;
            if (instance.player != null) instance.player.StopQuietly();
            instance.Hide();
            instance.autoPending = Plugin.WalkmanAutoPlayOnLoad.Value;
            instance.autoSince = Time.unscaledTime;
            instance.autoWait = 0f;
        }

        /// <summary>島に入った（プレイヤーが現れた）：設定でオンなら、少し待ってから自動再生する</summary>
        internal static void OnWorldReady()
        {
            if (instance == null || !Plugin.WalkmanAutoPlayOnLoad.Value) return;
            if (instance.player != null && instance.player.IsPlaying) return;
            instance.autoPending = true;
            instance.autoSince = Time.unscaledTime;
            instance.autoWait = 0f;
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.Escape) && visible) Hide();

            checkTimer -= Time.unscaledDeltaTime;
            if (checkTimer > 0f) return;
            checkTimer = 0.5f;

            // ウォークマンは重ねて持てない（1枠に1台）
            try
            {
                var data = Plugin.MN?.itemMN?.FindItem((Plugin.WalkmanItemKey.Value ?? "").Trim());
                if (data != null && data.maxStack != 1)
                {
                    Plugin.Log.LogInfo($"Walkman: max stack {data.maxStack} -> 1");
                    data.maxStack = 1;
                }
            }
            catch { }

            // 手放したら一時停止（もう一度ウォークマンを使うまで再開しない）
            if (player != null && player.IsPlaying && !HasWalkman())
                PauseFor("not in inventory", L.T("ウォークマンが持ち物に無いので、一時停止しました", "Paused because the Walkman is not in your inventory"));

            // ロード直後の自動再生（設定でオンのとき）
            if (autoPending)
            {
                // 経過時間は 0.5 秒ごとの確認の回数で数える（ロード中にゲームが長く止まっても、待ち時間を使い切らないように）
                autoWait += 0.5f;
                float t = autoWait;
                var mn = Plugin.MN;
                bool ready = mn != null && mn.gameMN != null && mn.gameMN.player != null;
                var p = ready ? EnsurePlayer() : null;
                bool has = ready && HasWalkman();
                string url = p != null ? p.Url : null;
                bool playing = p != null && p.IsPlaying;
                if (t > 120f) { autoPending = false; Plugin.Log.LogInfo("Walkman auto play: walkman not found, skipped"); return; }
                if (t < 5f || !ready) return;
                if (playing || p.StoppedByUser) { autoPending = false; return; } // 「停止」で止めていたら自動では流さない
                // ロード直後は持ち物がまだ読み込まれていないことがあるので、ウォークマンが見つかるまで待つ
                if (!has || string.IsNullOrEmpty(url)) return;
                autoPending = false;
                Plugin.Log.LogInfo("Walkman auto play on load: " + url);
                p.TogglePause();
            }
        }

        // ---------- メニュー（Unity標準の簡易UI） ----------

        private void Show()
        {
            if (visible) return;
            visible = true;
            SetControl(false);
        }

        private void Hide()
        {
            if (!visible) return;
            visible = false;
            SetControl(true);
        }

        private static void SetControl(bool on)
        {
            Plugin.SetGameControl(on);
        }

        private void EnsureStyles()
        {
            if (btnStyle != null) return;
            btnStyle = new GUIStyle(GUI.skin.button) { fontSize = 18 };
            labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = true };
            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold, wordWrap = true };
        }

        private void OnGUI()
        {
            if (!visible || player == null) return;
            EnsureStyles();
            float scale = Mathf.Max(0.6f, Screen.height / 1080f) * Mathf.Clamp(Plugin.PickerScale.Value, 0.5f, 3f);
            var old = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            float w = 460f, h = 660f;   // シークバーのぶん高くした（v0.20.0 は 620）
            float sw = Screen.width / scale, sh = Screen.height / scale;
            GUI.depth = -1000;
            GUI.Box(new Rect(0, 0, sw, sh), GUIContent.none);
            GUILayout.Window(913703, new Rect((sw - w) / 2f, (sh - h) / 2f, w, h), DrawWindow, L.T("ウォークマン", "Walkman"));
            GUI.matrix = old;
        }

        private void DrawWindow(int id)
        {
            var p = player;
            string now = p.NowLabel;
            string state = p.IsPlaying ? L.T("再生中", "Playing") : (string.IsNullOrEmpty(now) ? L.T("停止中", "Stopped") : L.T("一時停止中", "Paused"));
            GUILayout.Label(string.IsNullOrEmpty(now) ? L.T("（曲が選ばれていません）", "(no song selected)") : "♪ " + now, titleStyle);
            GUILayout.Label(state + (p.InPlaylist ? L.T($"　プレイリスト: {p.PlaylistName}", $"  Playlist: {p.PlaylistName}") : ""), labelStyle);
            // シークバー（ドラッグして離したところへ飛ぶ）
            SeekBar.DrawIMGUI(p, labelStyle);
            GUILayout.Space(8);

            Action act = null;
            if (GUILayout.Button(L.T("曲を選ぶ", "Choose song"), btnStyle, GUILayout.Height(40))) act = () => { Hide(); FilePicker.Open(p); };
            if (GUILayout.Button(L.T("URLを入力", "Enter URL"), btnStyle, GUILayout.Height(40)))
                act = () =>
                {
                    Hide();
                    var ui = Plugin.MN?.uiMN;
                    if (ui != null) ui.StartCoroutine(Patches.AskUrl(ui, p));
                };
            if (GUILayout.Button(L.T("プレイリスト", "Playlist"), btnStyle, GUILayout.Height(40))) act = () => { Hide(); PlaylistWindow.Open(p); };
            if (GUILayout.Button(p.IsPlaying ? L.T("一時停止", "Pause") : L.T("再生", "Play"), btnStyle, GUILayout.Height(40))) act = () => p.TogglePause();
            if (GUILayout.Button(L.T("停止", "Stop"), btnStyle, GUILayout.Height(40))) act = () => p.StopVideo();
            if (p.InPlaylist && GUILayout.Button(L.T("次の曲", "Next song"), btnStyle, GUILayout.Height(40))) act = () => p.Next();
            if (p.InPlaylist && GUILayout.Button(L.T("プレイリスト再生をやめる", "Stop playlist"), btnStyle, GUILayout.Height(40))) act = () => p.LeavePlaylist();
            if (GUILayout.Button(L.T($"音量 {Mathf.RoundToInt(p.Volume * 100)}%", $"Volume {Mathf.RoundToInt(p.Volume * 100)}%"), btnStyle, GUILayout.Height(40))) act = () => p.CycleVolume();
            if (p.IsYouTube && GUILayout.Button(L.T("広告スキップ", "Skip ad"), btnStyle, GUILayout.Height(40))) act = () => p.SkipAd();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(L.T("閉じる (Esc)", "Close (Esc)"), btnStyle, GUILayout.Height(40))) act = Hide;

            // 描画中にレイアウトを変えないよう、操作は描画の後で行う
            if (act != null) StartCoroutine(RunLater(act));
        }

        private static IEnumerator RunLater(Action a)
        {
            yield return null;
            try { a(); } catch (Exception e) { Plugin.Log.LogWarning("walkman: " + e); }
        }
    }

    /// <summary>ウォークマンのためのゲーム処理の書き換え</summary>
    internal static class WalkmanPatches
    {
        // 持ち物から使ったとき：設置せずにメニューを開く
        [HarmonyPrefix]
        [HarmonyPatch(typeof(ItemManager), nameof(ItemManager.UseItem))]
        private static bool UseItem_Prefix(int slotID)
        {
            try
            {
                var inv = Plugin.MN?.inventory;
                if (inv == null) return true;
                var slot = slotID == -1 ? inv.hoverSlot : inv.itemSlot[slotID];
                if (slot == null || !Walkman.IsWalkmanKey(slot.itemKey)) return true;
                Walkman.OnUse();
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("UseItem prefix: " + e);
                return true;
            }
        }

        // 念のため：ほかの経路で設置が始まっても、ウォークマンは設置しない
        [HarmonyPrefix]
        [HarmonyPatch(typeof(BuildManager), nameof(BuildManager.BuildStart))]
        private static bool BuildStart_Prefix(BuildManager __instance, int slotID, ref IEnumerator __result)
        {
            try
            {
                var inv = Plugin.MN?.inventory;
                if (inv == null || slotID < 0 || slotID >= inv.itemSlot.Length) return true;
                if (!Walkman.IsWalkmanKey(inv.itemSlot[slotID].itemKey)) return true;
                __instance.nowBuild = false;
                __result = Empty();
                return false;
            }
            catch { return true; }
        }

        private static IEnumerator Empty() { yield break; }

        // 死んだとき：一時停止（もう一度使って再生）
        [HarmonyPrefix]
        [HarmonyPatch(typeof(DeathManager), nameof(DeathManager.PlayerDeath))]
        private static void PlayerDeath_Prefix()
        {
            try { Walkman.PauseFor("death", null); } catch { }
        }
    }
}
