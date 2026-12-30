using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace VideoMonitor
{
    /// <summary>
    /// ドローン操作中のリモコン。
    ///  - ドローンを飛ばしているあいだ、N キー（設定で変更可）でリモコンを開く
    ///  - モニター・DJブース・ミニコンポ・ウォークマンを一覧から選んで、再生・一時停止・曲選びなどができる
    ///  - リモコンや選ぶ画面を開いているあいだは、ドローンは動かない（クリックで飛んでいかないように）
    /// </summary>
    public class DroneRemote : MonoBehaviour
    {
        private static DroneRemote instance;

        private bool visible;
        private VideoScreen selected;
        private Vector2 scroll;
        private GUIStyle btnStyle, labelStyle, titleStyle, itemStyle, hintStyle;
        private DroneMove frozenDrone;

        private void Awake() => instance = this;

        // ---------- ドローン ----------

        private static DroneMove droneCache;
        private static float droneCheck;

        /// <summary>ドローンを飛ばしている最中か</summary>
        internal static bool DroneActive
        {
            get
            {
                try
                {
                    var p = Plugin.MN?.uiMN?.dronePanel;
                    return p != null && p.activeSelf;
                }
                catch { return false; }
            }
        }

        /// <summary>飛んでいるドローン（いなければ null）</summary>
        internal static Transform Drone
        {
            get
            {
                if (!DroneActive) { droneCache = null; return null; }
                if (droneCache == null && Time.unscaledTime >= droneCheck)
                {
                    droneCheck = Time.unscaledTime + 0.5f;
                    droneCache = FindObjectOfType<DroneMove>();
                }
                return droneCache != null ? droneCache.transform : null;
            }
        }

        // ---------- 開く・閉じる ----------

        private void Update()
        {
            if (!DroneActive)
            {
                if (visible) Hide();
                ReleaseDrone();
                return;
            }
            // 選ぶ画面やプレイリスト画面を開いているあいだもドローンを止めておく
            if (visible || FilePicker.IsOpen || PlaylistWindow.IsOpen) FreezeDrone();
            else ReleaseDrone();

            if (FilePicker.IsOpen || PlaylistWindow.IsOpen) return;
            if (Input.GetKeyDown(Plugin.DroneRemoteKey.Value))
            {
                if (visible) Hide(); else Show();
            }
            else if (visible && Input.GetKeyDown(KeyCode.Escape)) Hide();
        }

        private void Show()
        {
            visible = true;
            scroll = Vector2.zero;
            if (selected != null && selected == null) selected = null;
        }

        private void Hide() => visible = false;

        private void FreezeDrone()
        {
            var d = Drone;
            if (d == null) return;
            var m = d.GetComponent<DroneMove>();
            if (m == null || !m.enabled) return;
            m.enabled = false;
            if (m.rb != null) m.rb.velocity = Vector3.zero;
            frozenDrone = m;
        }

        private void ReleaseDrone()
        {
            if (frozenDrone == null) return;
            // ドローンが消えたあと（操作終了）は戻さない
            if (DroneActive) frozenDrone.enabled = true;
            frozenDrone = null;
        }

        // ---------- 画面 ----------

        private void EnsureStyles()
        {
            if (btnStyle != null) return;
            btnStyle = new GUIStyle(GUI.skin.button) { fontSize = 18 };
            itemStyle = new GUIStyle(GUI.skin.button) { fontSize = 17, alignment = TextAnchor.MiddleLeft, wordWrap = false };
            itemStyle.padding = new RectOffset(12, 12, 6, 6);
            labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = true };
            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold, wordWrap = true };
            hintStyle = new GUIStyle(GUI.skin.label) { fontSize = 16 };
            hintStyle.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
        }

        private void OnGUI()
        {
            if (!DroneActive || FilePicker.IsOpen || PlaylistWindow.IsOpen) return;
            EnsureStyles();
            float scale = Mathf.Max(0.6f, Screen.height / 1080f) * Mathf.Clamp(Plugin.PickerScale.Value, 0.5f, 3f);
            var old = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            float sw = Screen.width / scale, sh = Screen.height / scale;
            if (!visible)
            {
                if (Plugin.DroneRemoteHint.Value)
                {
                    var r = new Rect(16, sh - 40, 520, 30);
                    GUI.color = new Color(0, 0, 0, 0.5f);
                    GUI.DrawTexture(new Rect(r.x - 6, r.y - 2, r.width, r.height + 4), Texture2D.whiteTexture);
                    GUI.color = Color.white;
                    GUI.Label(r, L.T($"[{Plugin.DroneRemoteKey.Value}] Video Monitor リモコン", $"[{Plugin.DroneRemoteKey.Value}] Video Monitor remote"), hintStyle);
                }
            }
            else
            {
                float w = 520f, h = 680f;   // シークバーのぶん高くした（v0.20.0 は 640）
                GUI.depth = -1000;
                // ドローンの映像が見えるよう、画面の右側に出す
                GUILayout.Window(913705, new Rect(sw - w - 24f, (sh - h) / 2f, w, h), DrawWindow, L.T("Video Monitor リモコン", "Video Monitor remote"));
            }
            GUI.matrix = old;
        }

        private static List<VideoScreen> Devices()
        {
            var list = new List<VideoScreen>();
            foreach (var s in VideoScreen.All)
                if (s != null && s.isActiveAndEnabled && !s.IsPortable) list.Add(s);
            var drone = Drone;
            Vector3 from = drone != null ? drone.position : Vector3.zero;
            list.Sort((a, b) => Vector3.Distance(from, a.transform.position).CompareTo(Vector3.Distance(from, b.transform.position)));
            var wm = Walkman.HasWalkman() ? Walkman.Player : null;
            if (wm != null) list.Insert(0, wm);
            return list;
        }

        private static string Name(VideoScreen s) =>
            string.IsNullOrEmpty(s.DeviceName) ? L.T("モニター", "Monitor") : s.DeviceName;

        private void DrawWindow(int id)
        {
            Action act = null;
            if (selected != null && selected == null) selected = null; // 消された機器

            if (selected == null)
            {
                GUILayout.Label(L.T("操作する機器を選んでください（ドローンから近い順）", "Choose a device to control (nearest to the drone first)"), labelStyle);
                scroll = GUILayout.BeginScrollView(scroll, GUILayout.ExpandHeight(true));
                var drone = Drone;
                var list = Devices();
                foreach (var s in list)
                {
                    string state = s.IsPlaying ? "▶ " : (string.IsNullOrEmpty(s.NowLabel) ? "" : "‖ ");
                    string now = string.IsNullOrEmpty(s.NowLabel) ? L.T("（何も選ばれていません）", "(nothing selected)") : s.NowLabel;
                    if (now.Length > 26) now = now.Substring(0, 25) + "…";
                    string dist = s.IsPortable || drone == null ? "" : $"  {Mathf.RoundToInt(Vector3.Distance(drone.position, s.transform.position))}m";
                    var target = s;
                    if (GUILayout.Button($"{Name(s)}{dist}\n{state}{now}", itemStyle, GUILayout.Height(56)))
                        act = () => selected = target;
                }
                if (list.Count == 0) GUILayout.Label(L.T("モニターや音楽機器が見つかりません", "No monitors or music devices found"), labelStyle);
                GUILayout.EndScrollView();
            }
            else
            {
                var p = selected;
                string now = p.NowLabel;
                GUILayout.Label(Name(p), titleStyle);
                GUILayout.Label(string.IsNullOrEmpty(now) ? L.T("（何も選ばれていません）", "(nothing selected)") : (p.IsMusic ? "♪ " : "") + now, labelStyle);
                string state = p.IsPlaying ? L.T("再生中", "Playing") : (string.IsNullOrEmpty(now) ? L.T("停止中", "Stopped") : L.T("一時停止中", "Paused"));
                GUILayout.Label(state + (p.InPlaylist ? L.T($"　プレイリスト: {p.PlaylistName}", $"  Playlist: {p.PlaylistName}") : ""), labelStyle);
                // シークバー（ドラッグして離したところへ飛ぶ）
                SeekBar.DrawIMGUI(p, labelStyle);
                GUILayout.Space(6);
                if (GUILayout.Button(p.IsMusic ? L.T("曲を選ぶ", "Choose song") : L.T("ファイルを選ぶ", "Choose file"), btnStyle, GUILayout.Height(40)))
                    act = () => { Hide(); FilePicker.Open(p); };
                if (GUILayout.Button(L.T("プレイリスト", "Playlist"), btnStyle, GUILayout.Height(40)))
                    act = () => { Hide(); PlaylistWindow.Open(p); };
                if (GUILayout.Button(p.IsPlaying ? L.T("一時停止", "Pause") : L.T("再生", "Play"), btnStyle, GUILayout.Height(40))) act = () => p.TogglePause();
                if (GUILayout.Button(L.T("停止", "Stop"), btnStyle, GUILayout.Height(40))) act = () => p.StopVideo();
                if (p.InPlaylist)
                {
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button(L.T("前へ", "Previous"), btnStyle, GUILayout.Height(40))) act = () => p.Previous();
                    if (GUILayout.Button(L.T("次へ", "Next"), btnStyle, GUILayout.Height(40))) act = () => p.Next();
                    GUILayout.EndHorizontal();
                    if (GUILayout.Button(L.T("プレイリスト再生をやめる", "Stop playlist"), btnStyle, GUILayout.Height(40))) act = () => p.LeavePlaylist();
                }
                if (GUILayout.Button(L.T($"音量 {Mathf.RoundToInt(p.Volume * 100)}%", $"Volume {Mathf.RoundToInt(p.Volume * 100)}%"), btnStyle, GUILayout.Height(40))) act = () => p.CycleVolume();
                if (p.IsYouTube && GUILayout.Button(L.T("広告スキップ", "Skip ad"), btnStyle, GUILayout.Height(40))) act = () => p.SkipAd();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(L.T("← 機器の一覧へ", "← Device list"), btnStyle, GUILayout.Height(40))) act = () => selected = null;
            }
            if (GUILayout.Button(L.T($"閉じる ({Plugin.DroneRemoteKey.Value} / Esc)", $"Close ({Plugin.DroneRemoteKey.Value} / Esc)"), btnStyle, GUILayout.Height(40))) act = Hide;

            // 描画中にレイアウトを変えないよう、操作は描画の後で行う
            if (act != null) StartCoroutine(RunLater(act));
        }

        private static IEnumerator RunLater(Action a)
        {
            yield return null;
            try { a(); } catch (Exception e) { Plugin.Log.LogWarning("drone remote: " + e); }
        }
    }
}
