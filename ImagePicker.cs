using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VideoMonitor
{
    /// <summary>
    /// 額縁・フォトフレームに表示する画像を選ぶ画面（Unity標準の簡易UI）。
    /// 画像を押す → その画像を表示。「このフォルダでスライドショー」→ フォルダ内の画像を順番に表示。
    /// タブ: Images（StreamingAssets\MOD\Images）、Windows の「ピクチャ」、設定で追加したフォルダ、
    ///       「PC内のフォルダ」（ドライブから好きなフォルダを選べる）。
    /// マウスを乗せた画像は右側にサムネイルを出す。
    /// </summary>
    public class ImagePicker : MonoBehaviour
    {
        private static ImagePicker instance;

        private PhotoFrame target;
        private bool visible;
        private readonly List<string> roots = new List<string>();
        private readonly List<string> rootLabels = new List<string>();
        private int rootIndex;
        private bool InPcTab => rootIndex == roots.Count;   // 最後のタブ =「PC内のフォルダ」
        private string currentDir;                          // PC タブで null = ドライブの一覧
        private string[] dirs = new string[0];
        private List<string> files = new List<string>();
        private Vector2 scroll;
        private string hovered;
        private GUIStyle itemStyle, dirStyle, headerStyle, smallStyle;

        // 描画中にレイアウトを変えないよう、操作は Update で行う
        private string pendingNavigate, pendingImage, pendingFolder;
        private bool pendingDrives, pendingClose;
        private int pendingTab = -1;

        private void Awake() => instance = this;

        internal static void Open(PhotoFrame target)
        {
            if (instance == null || target == null) return;
            instance.Show(target);
        }

        private void Show(PhotoFrame t)
        {
            target = t;
            BuildRoots();
            // 今表示している画像（フォルダ）の場所から開く
            string start = null;
            try
            {
                if (t.IsSlideshow) start = t.FolderPath;
                else if (!string.IsNullOrEmpty(t.Source)) start = Path.GetDirectoryName(t.Source);
            }
            catch { }
            if (start != null && Directory.Exists(start))
            {
                int found = -1;
                for (int i = 0; i < roots.Count; i++)
                    if (start.StartsWith(roots[i], StringComparison.OrdinalIgnoreCase)) { found = i; break; }
                rootIndex = found >= 0 ? found : roots.Count;   // どのタブにも入らなければ「PC内のフォルダ」
                Navigate(start);
            }
            else
            {
                if (rootIndex > roots.Count) rootIndex = 0;
                OpenTab(rootIndex);
            }
            visible = true;
            SetControl(false);
        }

        private void Close()
        {
            if (!visible) return;
            visible = false;
            SetControl(true);
        }

        private static void SetControl(bool on)
        {
            Plugin.SetGameControl(on);
        }

        private void BuildRoots()
        {
            roots.Clear();
            rootLabels.Clear();
            try { Directory.CreateDirectory(Plugin.ImagesFolder); } catch { }
            AddRoot(Plugin.ImagesFolder, "Images");
            if (Plugin.FrameShowPictures.Value)
            {
                try { AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), L.T("ピクチャ", "Pictures")); } catch { }
            }
            foreach (var p in (Plugin.FrameExtraFolders.Value ?? "").Split(';'))
                AddRoot(p.Trim().Trim('"'), null);
        }

        private void AddRoot(string p, string label)
        {
            if (string.IsNullOrEmpty(p)) return;
            try
            {
                if (!Directory.Exists(p)) return;
                p = Path.GetFullPath(p).TrimEnd('\\', '/');
                foreach (var r in roots) if (string.Equals(r, p, StringComparison.OrdinalIgnoreCase)) return;
                roots.Add(p);
                rootLabels.Add(label ?? Path.GetFileName(p));
            }
            catch { }
        }

        private void OpenTab(int i)
        {
            rootIndex = i;
            if (InPcTab) ShowDrives();
            else Navigate(roots[i]);
        }

        /// <summary>「PC内のフォルダ」の最初の画面：ドライブとよく使うフォルダ</summary>
        private void ShowDrives()
        {
            currentDir = null;
            hovered = null;
            scroll = Vector2.zero;
            var d = new List<string>();
            foreach (var sf in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyDocuments })
            {
                try { var p = Environment.GetFolderPath(sf); if (Directory.Exists(p)) d.Add(p); } catch { }
            }
            try
            {
                var dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (Directory.Exists(dl)) d.Add(dl);
            }
            catch { }
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                    if (drive.IsReady) d.Add(drive.RootDirectory.FullName);
            }
            catch { }
            dirs = d.ToArray();
            files = new List<string>();
        }

        private void Navigate(string dir)
        {
            currentDir = dir;
            hovered = null;
            scroll = Vector2.zero;
            try
            {
                var d = new List<string>();
                foreach (var x in Directory.GetDirectories(dir))
                {
                    try
                    {
                        var attr = File.GetAttributes(x);
                        if ((attr & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    }
                    catch { continue; }
                    d.Add(x);
                }
                d.Sort(StringComparer.OrdinalIgnoreCase);
                dirs = d.ToArray();
                files = PhotoFrame.ListImages(dir);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("image list failed: " + e.Message);
                Plugin.Message(L.T("このフォルダは開けません", "This folder cannot be opened"));
                dirs = new string[0];
                files = new List<string>();
            }
        }

        private void GoUp()
        {
            if (currentDir == null) return;
            string parent = null;
            try { parent = Path.GetDirectoryName(currentDir); } catch { }
            if (InPcTab)
            {
                if (parent == null) pendingDrives = true;   // ドライブの直下 → ドライブの一覧へ
                else pendingNavigate = parent;
                return;
            }
            string root = roots[rootIndex];
            pendingNavigate = parent != null && parent.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? parent : root;
        }

        private bool AtTop =>
            currentDir == null || (!InPcTab && string.Equals(currentDir, roots[rootIndex], StringComparison.OrdinalIgnoreCase));

        private void Update()
        {
            if (!visible) return;
            if (Input.GetKeyDown(KeyCode.Escape)) pendingClose = true;
            if (pendingTab >= 0) { OpenTab(pendingTab); pendingTab = -1; }
            if (pendingDrives) { ShowDrives(); pendingDrives = false; }
            if (pendingNavigate != null) { Navigate(pendingNavigate); pendingNavigate = null; }
            if (pendingImage != null)
            {
                string f = pendingImage; pendingImage = null;
                var t = target;
                Close();
                if (t != null) t.SetImage(f);
                return;
            }
            if (pendingFolder != null)
            {
                string f = pendingFolder; pendingFolder = null;
                var t = target;
                Close();
                if (t != null) t.SetFolder(f);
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
            float w = 1080f, h = 660f;
            float sw = Screen.width / scale, sh = Screen.height / scale;
            GUI.depth = -1000;
            GUI.Box(new Rect(0, 0, sw, sh), GUIContent.none);
            GUILayout.Window(913704, new Rect((sw - w) / 2f, (sh - h) / 2f, w, h), DrawWindow,
                target != null ? L.T(target.DeviceName + "に表示する画像を選ぶ", "Choose an image for the " + target.DeviceName) : L.T("画像を選ぶ", "Choose image"));
            GUI.matrix = old;
        }

        private void DrawWindow(int id)
        {
            GUILayout.BeginHorizontal();
            for (int i = 0; i <= roots.Count; i++)
            {
                string label = i < roots.Count ? rootLabels[i] : L.T("PC内のフォルダ", "Folders on this PC");
                if (string.IsNullOrEmpty(label)) label = i < roots.Count ? roots[i] : "PC";
                bool sel = i == rootIndex;
                if (GUILayout.Toggle(sel, label, smallStyle, GUILayout.Height(32)) && !sel) pendingTab = i;
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            GUILayout.Label(currentDir ?? L.T("フォルダを選んでください（ドライブから好きなフォルダを開けます）", "Choose a folder (you can open any folder from a drive)"), headerStyle);

            if (files.Count > 0
                && GUILayout.Button(L.T($"▶ このフォルダでスライドショー（{files.Count}枚）", $"▶ Slideshow of this folder ({files.Count} images)"), smallStyle, GUILayout.Height(40)))
                pendingFolder = currentDir;

            GUILayout.BeginHorizontal();
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.ExpandHeight(true));
            if (!AtTop && GUILayout.Button(L.T("↑ 上のフォルダへ", "↑ Up one folder"), dirStyle, GUILayout.Height(36))) GoUp();
            foreach (var d in dirs)
            {
                string name = currentDir == null ? d : Path.GetFileName(d);
                if (string.IsNullOrEmpty(name)) name = d;
                if (GUILayout.Button(L.T("[フォルダ] ", "[Folder] ") + name, dirStyle, GUILayout.Height(36)))
                    pendingNavigate = d;
            }
            foreach (var f in files)
            {
                if (GUILayout.Button(Path.GetFileName(f), itemStyle, GUILayout.Height(36)))
                    pendingImage = f;
                if (Thumbnails.Hovered()) hovered = f;
            }
            if (currentDir != null && dirs.Length == 0 && files.Count == 0)
                GUILayout.Label(L.T("画像がありません（jpg / png / gif をこのフォルダに入れてください）", "No images (put jpg / png / gif files in this folder)"), headerStyle);
            GUILayout.EndScrollView();
            Thumbnails.DrawPanel(hovered, 300f);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (currentDir != null && GUILayout.Button(L.T("フォルダを開く", "Open folder"), smallStyle, GUILayout.Height(36), GUILayout.Width(170)))
            {
                try { System.Diagnostics.Process.Start("explorer.exe", "\"" + currentDir + "\""); } catch { }
            }
            if (currentDir != null && GUILayout.Button(L.T("再読み込み", "Reload"), smallStyle, GUILayout.Height(36), GUILayout.Width(140)))
                pendingNavigate = currentDir;
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(L.T("閉じる (Esc)", "Close (Esc)"), smallStyle, GUILayout.Height(36), GUILayout.Width(150)))
                pendingClose = true;
            GUILayout.EndHorizontal();
        }
    }
}
