using System;
using System.Collections.Generic;
using UnityEngine;

namespace VideoMonitor
{
    /// <summary>
    /// プレイリストの編集画面（Unity標準の簡易UI）。
    /// 名前付きのプレイリストを作る・名前を変える・消す、曲の追加・並べ替え・削除、シャッフル・リピートの設定、再生。
    /// </summary>
    public class PlaylistWindow : MonoBehaviour
    {
        private static PlaylistWindow instance;

        private VideoScreen target;
        private bool visible;
        private List<string> names = new List<string>();
        private string selected;
        private Playlist list;          // 選んでいるプレイリスト（編集中）
        private enum NameMode { None, New, Rename }
        private NameMode nameMode;
        private string nameField = "";
        private string urlField = "";
        private string confirmDelete;   // もう一度押すと消す
        private int confirmClear = -1;
        private Vector2 scrollL, scrollR;
        private GUIStyle itemStyle, selStyle, headerStyle, labelStyle, smallStyle, fieldStyle;
        private IMECompositionMode oldIme;
        private bool video;            // 動画用（モニター）のプレイリストを編集中

        // IMGUIの描画中にレイアウトを変えると崩れるので、操作は Update でまとめて実行する
        private readonly Queue<Action> pending = new Queue<Action>();

        private void Awake() => instance = this;

        internal static bool IsOpen => instance != null && instance.visible;

        internal static void Open(VideoScreen target)
        {
            if (instance == null) return;
            instance.target = target;
            instance.video = target != null && !target.IsMusic;
            instance.Reload(target != null ? target.PlaylistName ?? target.SavedPlaylistName : null);
            instance.Show();
        }

        private void Show()
        {
            visible = true;
            SetControl(false);
            oldIme = Input.imeCompositionMode;
            Input.imeCompositionMode = IMECompositionMode.On; // プレイリスト名に日本語を入れられるように
        }

        private void Hide()
        {
            if (!visible) return;
            visible = false;
            GUIUtility.keyboardControl = 0;
            Input.imeCompositionMode = oldIme;
            SetControl(true);
        }

        private static void SetControl(bool on)
        {
            Plugin.SetGameControl(on);
        }

        private void Reload(string select)
        {
            names = Playlists.Names(video);
            if (select != null && names.Contains(select)) selected = select;
            else if (selected == null || !names.Contains(selected)) selected = names.Count > 0 ? names[0] : null;
            list = selected != null ? Playlists.Load(selected, video) : null;
            confirmDelete = null;
            confirmClear = -1;
        }

        private void Save()
        {
            if (list == null) return;
            Playlists.Save(list);
        }

        private void Update()
        {
            if (!visible) return;
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (GUIUtility.keyboardControl != 0) GUIUtility.keyboardControl = 0; // 入力欄から抜けるだけ
                else pending.Enqueue(Hide);
            }
            while (pending.Count > 0 && visible)
            {
                var a = pending.Dequeue();
                try { a(); }
                catch (Exception e) { Plugin.Log.LogWarning("playlist window: " + e); }
            }
            pending.Clear();
        }

        // ---------- 操作 ----------

        private void Select(string name)
        {
            nameMode = NameMode.None;
            Reload(name);
            scrollR = Vector2.zero;
        }

        private void CommitName()
        {
            string n = (nameField ?? "").Trim();
            if (n.Length == 0) { Plugin.Message(L.T("名前を入れてください", "Please enter a name")); return; }
            if (nameMode == NameMode.New)
            {
                string made = Playlists.Create(n, video);
                Reload(made);
            }
            else if (nameMode == NameMode.Rename && selected != null)
            {
                string old = selected;
                if (Playlists.Rename(old, n, video))
                {
                    VideoScreen.OnPlaylistRenamed(old, n, video);
                    Reload(n);
                }
            }
            nameMode = NameMode.None;
            GUIUtility.keyboardControl = 0;
        }

        private void DeleteSelected()
        {
            if (selected == null) return;
            if (confirmDelete != selected) { confirmDelete = selected; return; }
            string gone = selected;
            Playlists.Delete(gone, video);
            VideoScreen.OnPlaylistDeleted(gone, video);
            selected = null;
            Reload(null);
            Plugin.Message(L.T($"「{gone}」を削除しました", $"Deleted \"{gone}\""));
        }

        private void Move(int i, int d)
        {
            if (list == null) return;
            int j = i + d;
            if (i < 0 || j < 0 || i >= list.Items.Count || j >= list.Items.Count) return;
            var t = list.Items[i]; list.Items[i] = list.Items[j]; list.Items[j] = t;
            Save();
        }

        private void Remove(int i)
        {
            if (list == null || i < 0 || i >= list.Items.Count) return;
            list.Items.RemoveAt(i);
            Save();
        }

        private bool AddSource(string src, bool quiet = false)
        {
            if (list == null) return false;
            src = (src ?? "").Trim().Trim('"');
            if (src.Length == 0) return false;
            var kind = Plugin.Resolve(src, out string resolved, music: !video);
            if (kind == Plugin.SourceKind.Empty) return false;
            if (kind == Plugin.SourceKind.NotFound)
            {
                Plugin.Message(L.T("ファイルが見つかりません: ", "File not found: ") + resolved);
                return false;
            }
            // ファイル名だけで入れられたときもフルパスで残す
            string store = kind == Plugin.SourceKind.File ? resolved : src;
            list.Items.Add(new Playlist.Entry { Source = store });
            Save();
            if (!quiet) Plugin.Message(L.T($"追加しました（{list.Items.Count}{(video ? "本" : "曲")}）", $"Added ({list.Items.Count} {(video ? "videos" : "songs")})"));
            return true;
        }

        private void AddFromFiles()
        {
            if (list == null) return;
            string name = list.Name;
            bool vid = video;
            visible = false; // 入力は FilePicker に任せる（閉じたらこの画面に戻る）
            Input.imeCompositionMode = oldIme;
            FilePicker.OpenForAdd(
                file =>
                {
                    var p = Playlists.Load(name, vid);
                    if (p == null) return;
                    p.Items.Add(new Playlist.Entry { Source = file });
                    Playlists.Save(p);
                    Plugin.Message(L.T($"追加しました: {System.IO.Path.GetFileName(file)}（{p.Items.Count}{(vid ? "本" : "曲")}）", $"Added: {System.IO.Path.GetFileName(file)} ({p.Items.Count} {(vid ? "videos" : "songs")})"));
                },
                () =>
                {
                    Reload(name);
                    Show();
                },
                vid);
        }

        private void PlayFrom(int index)
        {
            if (list == null || list.Items.Count == 0) { Plugin.Message(L.T("プレイリストに曲がありません", "The playlist has no songs")); return; }
            var t = target;
            string n = list.Name;
            // 曲・動画を選んでも画面は閉じない（続けて選び直したり、シークしたりできるように）
            if (t != null) t.PlayPlaylist(n, index);
        }

        // ---------- 描画 ----------

        private void EnsureStyles()
        {
            if (itemStyle != null) return;
            itemStyle = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, fontSize = 17, clipping = TextClipping.Clip };
            itemStyle.padding = new RectOffset(10, 10, 4, 4);
            selStyle = new GUIStyle(itemStyle);
            selStyle.normal.textColor = new Color(1f, 0.85f, 0.45f);
            selStyle.hover.textColor = new Color(1f, 0.92f, 0.6f);
            selStyle.fontStyle = FontStyle.Bold;
            headerStyle = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold };
            labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = true };
            smallStyle = new GUIStyle(GUI.skin.button) { fontSize = 16 };
            fieldStyle = new GUIStyle(GUI.skin.textField) { fontSize = 17 };
            fieldStyle.padding = new RectOffset(8, 8, 6, 6);
        }

        private void OnGUI()
        {
            if (!visible) return;
            EnsureStyles();
            float scale = Mathf.Max(0.6f, Screen.height / 1080f) * Mathf.Clamp(Plugin.PickerScale.Value, 0.5f, 3f);
            var old = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            float w = 1000f, h = 740f;   // シークバーのぶん高くした（v0.20.0 は 700）
            float sw = Screen.width / scale, sh = Screen.height / scale;
            GUI.depth = -1000;
            GUI.Box(new Rect(0, 0, sw, sh), GUIContent.none);
            string title = (video ? L.T("動画のプレイリスト", "Video playlists") : L.T("曲のプレイリスト", "Song playlists")) + (target != null ? L.T($"（{target.DeviceName}）", $" ({target.DeviceName})") : "");
            GUILayout.Window(913702, new Rect((sw - w) / 2f, (sh - h) / 2f, w, h), DrawWindow, title);
            GUI.matrix = old;
        }

        private void DrawWindow(int id)
        {
            GUILayout.BeginHorizontal();

            // ---- 左：プレイリストの一覧 ----
            GUILayout.BeginVertical(GUILayout.Width(270));
            GUILayout.Label(L.T("プレイリスト", "Playlist"), headerStyle);
            scrollL = GUILayout.BeginScrollView(scrollL, GUILayout.ExpandHeight(true));
            foreach (var n in names)
            {
                bool sel = n == selected;
                if (GUILayout.Button(n, sel ? selStyle : itemStyle, GUILayout.Height(34)) && !sel)
                {
                    string pick = n;
                    pending.Enqueue(() => Select(pick));
                }
            }
            if (names.Count == 0) GUILayout.Label(L.T("まだありません。\n下の「新しく作る」から作れます。", "None yet.\nCreate one with \"New\" below."), labelStyle);
            GUILayout.EndScrollView();

            if (nameMode != NameMode.None)
            {
                GUILayout.Label(nameMode == NameMode.New ? L.T("新しいプレイリストの名前", "Name of the new playlist") : L.T("新しい名前", "New name"), labelStyle);
                GUI.SetNextControlName("vm_name");
                nameField = GUILayout.TextField(nameField ?? "", 40, fieldStyle, GUILayout.Height(34));
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("OK", smallStyle, GUILayout.Height(32))) pending.Enqueue(CommitName);
                if (GUILayout.Button(L.T("やめる", "Cancel"), smallStyle, GUILayout.Height(32)))
                    pending.Enqueue(() => { nameMode = NameMode.None; GUIUtility.keyboardControl = 0; });
                GUILayout.EndHorizontal();
                if (Event.current.type == EventType.KeyDown
                    && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter)
                    && GUI.GetNameOfFocusedControl() == "vm_name")
                {
                    pending.Enqueue(CommitName);
                    Event.current.Use();
                }
            }
            else
            {
                if (GUILayout.Button(L.T("新しく作る", "New"), smallStyle, GUILayout.Height(34)))
                    pending.Enqueue(() => { nameMode = NameMode.New; nameField = ""; confirmDelete = null; });
                GUI.enabled = selected != null;
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(L.T("名前を変える", "Rename"), smallStyle, GUILayout.Height(34)))
                    pending.Enqueue(() => { nameMode = NameMode.Rename; nameField = selected ?? ""; confirmDelete = null; });
                bool confirming = confirmDelete != null && confirmDelete == selected;
                if (GUILayout.Button(confirming ? L.T("本当に削除", "Really delete") : L.T("削除", "Delete"), smallStyle, GUILayout.Height(34)))
                    pending.Enqueue(DeleteSelected);
                GUILayout.EndHorizontal();
                GUI.enabled = true;
            }
            GUILayout.EndVertical();

            GUILayout.Space(12);

            // ---- 右：曲の一覧 ----
            GUILayout.BeginVertical();
            if (list == null)
            {
                GUILayout.Label(L.T("左でプレイリストを選ぶか、「新しく作る」で作ってください。", "Choose a playlist on the left, or create one with \"New\"."), labelStyle);
                GUILayout.FlexibleSpace();
            }
            else
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(L.T($"{list.Name}（{list.Items.Count}{(video ? "本" : "曲")}）", $"{list.Name} ({list.Items.Count} {(video ? "videos" : "songs")})"), headerStyle);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(list.Shuffle ? L.T("シャッフル: ON", "Shuffle: ON") : L.T("シャッフル: OFF", "Shuffle: OFF"), smallStyle, GUILayout.Height(32), GUILayout.Width(160)))
                    pending.Enqueue(() => { list.Shuffle = !list.Shuffle; Save(); });
                string rep = list.Repeat == RepeatMode.All ? L.T("リピート: 全曲", "Repeat: all") : list.Repeat == RepeatMode.One ? L.T("リピート: 1曲", "Repeat: one") : L.T("リピート: しない", "Repeat: off");
                if (GUILayout.Button(rep, smallStyle, GUILayout.Height(32), GUILayout.Width(160)))
                    pending.Enqueue(() =>
                    {
                        list.Repeat = list.Repeat == RepeatMode.Off ? RepeatMode.All : list.Repeat == RepeatMode.All ? RepeatMode.One : RepeatMode.Off;
                        Save();
                    });
                GUILayout.EndHorizontal();

                scrollR = GUILayout.BeginScrollView(scrollR, GUILayout.ExpandHeight(true));
                for (int i = 0; i < list.Items.Count; i++)
                {
                    int idx = i;
                    var e = list.Items[i];
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button($"{i + 1}. {e.Label}", itemStyle, GUILayout.Height(32), GUILayout.MinWidth(200)))
                        pending.Enqueue(() => PlayFrom(idx));
                    if (GUILayout.Button("↑", smallStyle, GUILayout.Width(38), GUILayout.Height(32))) pending.Enqueue(() => Move(idx, -1));
                    if (GUILayout.Button("↓", smallStyle, GUILayout.Width(38), GUILayout.Height(32))) pending.Enqueue(() => Move(idx, 1));
                    if (GUILayout.Button("×", smallStyle, GUILayout.Width(38), GUILayout.Height(32))) pending.Enqueue(() => Remove(idx));
                    GUILayout.EndHorizontal();
                }
                if (list.Items.Count == 0)
                    GUILayout.Label(L.T((video ? "動画" : "曲") + "がありません。下から、PC内のファイルや YouTube・ニコニコの URL を追加してください。", (video ? "No videos" : "No songs") + " yet. Add files on your PC or YouTube / Niconico URLs below."), labelStyle);
                GUILayout.EndScrollView();
                GUILayout.Label(video ? L.T("題名を押すと、その動画から再生します。", "Click a title to play from that video.") : L.T("曲名を押すと、その曲から再生します。", "Click a song name to play from that song."), labelStyle);

                GUILayout.BeginHorizontal();
                if (GUILayout.Button(L.T("ファイルから追加", "Add from file"), smallStyle, GUILayout.Height(34), GUILayout.Width(170)))
                    pending.Enqueue(AddFromFiles);
                GUI.SetNextControlName("vm_url");
                urlField = GUILayout.TextField(urlField ?? "", 2000, fieldStyle, GUILayout.Height(34), GUILayout.MinWidth(200));
                bool enter = Event.current.type == EventType.KeyDown
                    && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter)
                    && GUI.GetNameOfFocusedControl() == "vm_url";
                if (GUILayout.Button(L.T("URLを追加", "Add URL"), smallStyle, GUILayout.Height(34), GUILayout.Width(120)) || enter)
                {
                    if (enter) Event.current.Use();
                    string u = urlField;
                    pending.Enqueue(() => { if (AddSource(u)) urlField = ""; });
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            // シークバー（今その機器で流れているもの。ドラッグして離したところへ飛ぶ）
            if (target != null)
            {
                GUILayout.BeginHorizontal();
                var tg = target;
                if (GUILayout.Button(tg.IsPlaying ? L.T("一時停止", "Pause") : L.T("再生", "Play"), smallStyle, GUILayout.Height(34), GUILayout.Width(110)))
                    pending.Enqueue(() => tg.TogglePause());
                if (GUILayout.Button(L.T("停止", "Stop"), smallStyle, GUILayout.Height(34), GUILayout.Width(90)))
                    pending.Enqueue(() => tg.StopVideo());
                GUILayout.Space(8);
                SeekBar.DrawIMGUI(tg, labelStyle);
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            GUI.enabled = list != null && list.Items.Count > 0 && target != null;
            if (GUILayout.Button(L.T("このプレイリストを再生", "Play this playlist"), smallStyle, GUILayout.Height(38), GUILayout.Width(240)))
                pending.Enqueue(() => PlayFrom(-1));
            GUI.enabled = true;
            if (target != null && target.InPlaylist
                && GUILayout.Button(L.T("プレイリスト再生をやめる", "Stop playlist"), smallStyle, GUILayout.Height(38), GUILayout.Width(210)))
            {
                var t = target;
                pending.Enqueue(() => { t.LeavePlaylist(); Hide(); });
            }
            if (list != null && list.Items.Count > 0)
            {
                bool c = confirmClear == 1;
                if (GUILayout.Button(c ? L.T("本当に全部消す", "Really remove all") : (video ? L.T("動画を全部消す", "Remove all videos") : L.T("曲を全部消す", "Remove all songs")), smallStyle, GUILayout.Height(38), GUILayout.Width(170)))
                    pending.Enqueue(() =>
                    {
                        if (confirmClear != 1) { confirmClear = 1; return; }
                        confirmClear = -1;
                        list.Items.Clear();
                        Save();
                    });
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(L.T("フォルダを開く", "Open folder"), smallStyle, GUILayout.Height(38), GUILayout.Width(140)))
            {
                try
                {
                    string folder = Playlists.FolderOf(video);
                    System.IO.Directory.CreateDirectory(folder);
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\"");
                }
                catch { }
            }
            if (GUILayout.Button(L.T("閉じる (Esc)", "Close (Esc)"), smallStyle, GUILayout.Height(38), GUILayout.Width(150)))
                pending.Enqueue(Hide);
            GUILayout.EndHorizontal();
        }
    }
}
