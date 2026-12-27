using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VideoMonitor
{
    /// <summary>
    /// 動画ファイルを一覧から選ぶ画面（Unity標準の簡易UI）。
    /// 対象フォルダ: プラグインの videos フォルダ、Windowsの「ビデオ」、設定で追加したフォルダ。
    /// </summary>
    public class FilePicker : MonoBehaviour
    {
        private static FilePicker instance;

        private VideoScreen target;
        private bool visible;
        internal static bool IsOpen => instance != null && instance.visible;
        private enum Mode { Video, Music, Add }
        private Mode mode;
        private bool addVideo;            // Add: 動画のプレイリストに追加する
        private Action<string> onAdd;     // Add: プレイリストに追加する
        private Action onClosed;          // Add: 閉じたらプレイリスト画面に戻る
        private readonly List<string> roots = new List<string>();
        private int rootIndex;
        private string currentDir;
        private string[] dirs = new string[0];
        private string[] files = new string[0];
        private readonly Dictionary<string, string> labels = new Dictionary<string, string>();
        private Vector2 scroll;
        private Rect window;
        private string hovered;   // マウスを乗せているファイル（サムネイル用）
        private GUIStyle itemStyle, dirStyle, headerStyle, smallStyle;

        // IMGUIの描画中にレイアウトを変えると崩れるので、操作は Update で実行する
        private string pendingNavigate, pendingPlay;
        private bool pendingClose, pendingAddAll;

        private void Awake() => instance = this;

        internal static void Open(VideoScreen target)
        {
            if (instance == null) return;
            instance.mode = target != null && target.IsMusic ? Mode.Music : Mode.Video;
            instance.onAdd = null;
            instance.onClosed = null;
            instance.Show(target);
        }

        /// <summary>プレイリストに追加する曲を選ぶ（選ぶたびに onAdd、閉じたら onClosed）</summary>
        internal static void OpenForAdd(Action<string> onAdd, Action onClosed, bool video = false)
        {
            if (instance == null) { onClosed?.Invoke(); return; }
            instance.mode = Mode.Add;
            instance.addVideo = video;
            instance.onAdd = onAdd;
            instance.onClosed = onClosed;
            instance.Show(null);
            if (!instance.visible) { var c = onClosed; instance.onClosed = null; c?.Invoke(); }
        }

        private bool MusicMode => mode == Mode.Music || (mode == Mode.Add && !addVideo);

        private void Show(VideoScreen t)
        {
            target = t;
            BuildRoots();
            if (roots.Count == 0)
            {
                Plugin.Message(MusicMode ? L.T("音楽フォルダが見つかりません", "Music folder not found") : L.T("動画フォルダが見つかりません", "Video folder not found"));
                return;
            }
            if (rootIndex >= roots.Count) rootIndex = 0;
            // 前回選んだファイルのフォルダから開く
            string last = target != null ? target.InputDefault : (lastAddDir ?? "");
            string lastDir = null;
            try { if (!string.IsNullOrEmpty(last) && File.Exists(last)) lastDir = Path.GetDirectoryName(last); } catch { }
            if (lastDir != null)
            {
                for (int i = 0; i < roots.Count; i++)
                    if (lastDir.StartsWith(roots[i], StringComparison.OrdinalIgnoreCase)) { rootIndex = i; break; }
                Navigate(lastDir.StartsWith(roots[rootIndex], StringComparison.OrdinalIgnoreCase) ? lastDir : roots[rootIndex]);
            }
            else Navigate(roots[rootIndex]);

            visible = true;
            SetControl(false);
        }

        private string lastAddDir;

        private void Close()
        {
            if (!visible) return;
            visible = false;
            SetControl(true);
            var c = onClosed;
            onClosed = null;
            onAdd = null;
            c?.Invoke();
        }

        private static void SetControl(bool on)
        {
            Plugin.SetGameControl(on);
        }

        private void BuildRoots()
        {
            roots.Clear();
            if (MusicMode)
            {
                AddRoot(Plugin.MusicFolder);
                if (Plugin.IncludeWindowsMusic.Value)
                {
                    try { AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)); } catch { }
                }
                foreach (var p in (Plugin.MusicExtraFolders.Value ?? "").Split(';'))
                    AddRoot(p.Trim().Trim('"'));
                return;
            }
            AddRoot(Plugin.VideoFolder);
            if (Plugin.IncludeWindowsVideos.Value)
            {
                try { AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)); } catch { }
            }
            foreach (var p in (Plugin.ExtraFolders.Value ?? "").Split(';'))
                AddRoot(p.Trim().Trim('"'));
        }

        private void AddRoot(string p)
        {
            if (string.IsNullOrEmpty(p)) return;
            try
            {
                if (!Directory.Exists(p)) return;
                p = Path.GetFullPath(p).TrimEnd('\\', '/');
                foreach (var r in roots) if (string.Equals(r, p, StringComparison.OrdinalIgnoreCase)) return;
                roots.Add(p);
            }
            catch { }
        }

        private void Navigate(string dir)
        {
            hovered = null;
            currentDir = dir;
            scroll = Vector2.zero;
            var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in (MusicMode ? Plugin.MusicExtensions.Value : Plugin.Extensions.Value).Split(','))
            {
                var x = e.Trim().TrimStart('.');
                if (x.Length > 0) exts.Add("." + x);
            }
            try
            {
                var d = new List<string>();
                foreach (var x in Directory.GetDirectories(dir))
                {
                    var attr = File.GetAttributes(x);
                    if ((attr & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    d.Add(x);
                }
                d.Sort(StringComparer.OrdinalIgnoreCase);
                dirs = d.ToArray();

                var f = new List<string>();
                foreach (var x in Directory.GetFiles(dir))
                    if (exts.Contains(Path.GetExtension(x))) f.Add(x);
                f.Sort(StringComparer.OrdinalIgnoreCase);
                files = f.ToArray();
                labels.Clear();
                foreach (var x in files)
                {
                    string label = Path.GetFileName(x);
                    string cached = Converter.CachedPath(x, MusicMode);
                    if (cached != null && File.Exists(cached)) label += L.T("  (変換済み)", "  (converted)");
                    labels[x] = label;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("list failed: " + e.Message);
                dirs = new string[0];
                files = new string[0];
            }
        }

        private void Update()
        {
            if (!visible) return;
            if (Input.GetKeyDown(KeyCode.Escape)) pendingClose = true;
            if (pendingNavigate != null) { Navigate(pendingNavigate); pendingNavigate = null; }
            if (pendingAddAll)
            {
                pendingAddAll = false;
                if (mode == Mode.Add && onAdd != null)
                {
                    foreach (var f in files) onAdd(f);
                    Plugin.Message(L.T($"{files.Length}{(addVideo ? "本" : "曲")}を追加しました", $"Added {files.Length} {(addVideo ? "videos" : "songs")}"));
                }
            }
            if (pendingPlay != null && mode == Mode.Add)
            {
                string f = pendingPlay;
                pendingPlay = null;
                lastAddDir = f;
                onAdd?.Invoke(f); // 続けて選べるように、画面は開いたまま
            }
            if (pendingPlay != null)
            {
                string f = pendingPlay;
                pendingPlay = null;
                var t = target;
                Close();
                if (t != null) t.PlayUrl(f);
                return;
            }
            if (pendingClose) { pendingClose = false; Close(); }
        }

        private void EnsureStyles()
        {
            if (itemStyle != null) return;
            itemStyle = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, fontSize = 18 };
            itemStyle.padding = new RectOffset(12, 12, 6, 6);
            dirStyle = new GUIStyle(itemStyle);
            dirStyle.normal.textColor = new Color(1f, 0.85f, 0.45f);
            dirStyle.hover.textColor = new Color(1f, 0.92f, 0.6f);
            headerStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = true };
            smallStyle = new GUIStyle(GUI.skin.button) { fontSize = 16 };
        }

        private void OnGUI()
        {
            if (!visible) return;
            EnsureStyles();

            float scale = Mathf.Max(0.6f, Screen.height / 1080f) * Mathf.Clamp(Plugin.PickerScale.Value, 0.5f, 3f);
            var old = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            float w = MusicMode ? 760f : 1080f, h = 640f;
            float sw = Screen.width / scale, sh = Screen.height / scale;
            window = new Rect((sw - w) / 2f, (sh - h) / 2f, w, h);

            GUI.depth = -1000;
            GUI.Box(new Rect(0, 0, sw, sh), GUIContent.none); // 背景を暗くして下のUIを押せないように
            string title = mode == Mode.Add ? (addVideo ? L.T("プレイリストに追加する動画を選ぶ（押すたびに追加）", "Choose videos to add to the playlist (each click adds one)") : L.T("プレイリストに追加する曲を選ぶ（押すたびに追加）", "Choose songs to add to the playlist (each click adds one)"))
                : mode == Mode.Music ? L.T("曲を選ぶ", "Choose song") : L.T("動画を選ぶ", "Choose video");
            GUILayout.Window(913701, window, DrawWindow, title);
            GUI.matrix = old;
        }

        private void DrawWindow(int id)
        {
            // フォルダ切り替え
            GUILayout.BeginHorizontal();
            for (int i = 0; i < roots.Count; i++)
            {
                string label = i == 0 ? (MusicMode ? L.T("MODの music", "MOD music") : L.T("MODの videos", "MOD videos")) : Path.GetFileName(roots[i]);
                if (string.IsNullOrEmpty(label)) label = roots[i];
                bool sel = i == rootIndex;
                if (GUILayout.Toggle(sel, label, smallStyle, GUILayout.Height(32)) && !sel)
                {
                    rootIndex = i;
                    pendingNavigate = roots[i];
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.Label(currentDir, headerStyle);

            GUILayout.BeginHorizontal();
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.ExpandHeight(true));
            string root = roots[rootIndex];
            if (!string.Equals(currentDir, root, StringComparison.OrdinalIgnoreCase))
            {
                if (GUILayout.Button(L.T("↑ 上のフォルダへ", "↑ Up one folder"), dirStyle, GUILayout.Height(36)))
                {
                    var parent = Path.GetDirectoryName(currentDir);
                    pendingNavigate = parent != null && parent.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? parent : root;
                }
            }
            foreach (var d in dirs)
            {
                if (GUILayout.Button(L.T("[フォルダ] ", "[Folder] ") + Path.GetFileName(d), dirStyle, GUILayout.Height(36)))
                    pendingNavigate = d;
            }
            foreach (var f in files)
            {
                string label;
                if (!labels.TryGetValue(f, out label)) label = Path.GetFileName(f);
                if (GUILayout.Button(label, itemStyle, GUILayout.Height(36)))
                    pendingPlay = f;
                if (Thumbnails.Hovered()) hovered = f;
            }
            if (dirs.Length == 0 && files.Length == 0)
                GUILayout.Label(MusicMode ? L.T("再生できるファイルがありません", "No playable files") : L.T("動画ファイルがありません", "No video files"), headerStyle);
            GUILayout.EndScrollView();
            // 動画のときは右側にサムネイル
            if (!MusicMode) Thumbnails.DrawPanel(hovered, 300f);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("フォルダを開く", "Open folder"), smallStyle, GUILayout.Height(36), GUILayout.Width(170)))
            {
                try { System.Diagnostics.Process.Start("explorer.exe", "\"" + currentDir + "\""); } catch { }
            }
            if (GUILayout.Button(L.T("再読み込み", "Reload"), smallStyle, GUILayout.Height(36), GUILayout.Width(140)))
                pendingNavigate = currentDir;
            if (mode == Mode.Add && files.Length > 0
                && GUILayout.Button(addVideo ? L.T("このフォルダの動画をすべて追加", "Add all videos in this folder") : L.T("このフォルダの曲をすべて追加", "Add all songs in this folder"), smallStyle, GUILayout.Height(36), GUILayout.Width(250)))
                pendingAddAll = true;
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(mode == Mode.Add ? L.T("終わる (Esc)", "Done (Esc)") : L.T("閉じる (Esc)", "Close (Esc)"), smallStyle, GUILayout.Height(36), GUILayout.Width(150)))
                pendingClose = true;
            GUILayout.EndHorizontal();
        }
    }
}
