using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace VideoMonitor
{
    /// <summary>
    /// 額縁・フォトフレーム：画像（jpg / png / 動くGIF）を表示する。フォルダを選ぶとスライドショーになる。
    /// 設定は置き場所ごとに VideoMonitor_frames.txt に保存する。
    /// </summary>
    public class PhotoFrame : MonoBehaviour
    {
        internal const string FolderPrefix = "folder:";
        internal static readonly string[] ImageExts = { ".jpg", ".jpeg", ".png", ".gif" };
        internal static readonly float[] Intervals = { 5f, 10f, 30f, 60f, 180f, 600f };
        private static readonly List<PhotoFrame> all = new List<PhotoFrame>();

        // 家具画像の中で写真が入る「窓」の位置（画像の px）：画像サイズ, 窓の中心, 窓の大きさ
        // Mat = 台紙（白い縁）の幅。SideBorder = 額の形を変えるとき、左右の伸ばさない幅（脚が入るように）。Desk = 卓上（下端をそろえる）
        private struct Geometry { public Vector2 Image, Center, Size; public float Mat, SideBorder; public bool Desk; }
        private static readonly Dictionary<string, Geometry> geometries = new Dictionary<string, Geometry>
        {
            { "ws_VideoMonitorFrame", new Geometry { Image = new Vector2(1000, 760), Center = new Vector2(500, 380), Size = new Vector2(756, 516), Mat = 45 } },
            { "ws_VideoMonitorPhotoFrame", new Geometry { Image = new Vector2(600, 500), Center = new Vector2(300, 237), Size = new Vector2(452, 326), Mat = 25, SideBorder = 100, Desk = true } },
            { "ws_VideoMonitorFrameV", new Geometry { Image = new Vector2(760, 1000), Center = new Vector2(380, 500), Size = new Vector2(516, 756), Mat = 45 } },
            { "ws_VideoMonitorPhotoFrameV", new Geometry { Image = new Vector2(440, 620), Center = new Vector2(220, 297), Size = new Vector2(292, 446), Mat = 25, SideBorder = 100, Desk = true } },
        };

        /// <summary>この MOD に入っている額縁・フォトフレームか</summary>
        internal static bool IsBuiltInKey(string key) => key != null && geometries.ContainsKey(key);

        // ---- 設定（置き場所ごとに保存） ----
        internal string Source = "";     // "" / 画像ファイル / "folder:" + フォルダ
        internal int Mode;               // 0 = 全体を表示、1 = 額いっぱい（はみ出す部分は切る）、2 = 引き伸ばし（全体を額いっぱいに、縦横比は変わる）、3 = 全体（額の余白をなくすよう額を縮める）
        internal bool Fill => Mode == 1;
        internal int Back;               // 画像の透明な部分の背景：0 = 白、1 = 黒、2 = 灰色
        internal int Brightness = DefaultBrightness;   // 写真の明るさ（%）。白っぽい絵が光って見えるときに下げる
        internal bool FollowDay = true;  // ゲームの昼夜（環境光）に合わせて、写真の明るさと色味も変える
        private Color dayTint = Color.white, appliedTint = new Color(-1, -1, -1);
        internal const int DefaultBrightness = 80;   // 100% だと白い部分がゲームの光の効果で白飛びするので、少し暗めから
        internal static string BackLabel(int b) => b == 1 ? L.T("黒", "Black") : b == 2 ? L.T("灰色", "Gray") : L.T("白", "White");
        private Color32 BackColor32 => Back == 1 ? new Color32(0, 0, 0, 255) : Back == 2 ? new Color32(128, 128, 128, 255) : new Color32(255, 255, 255, 255);
        internal bool NoMat;             // 台紙（白い縁）を隠して木の枠の内側まで広げる
        internal float Interval = 10f;   // スライドショーの切り替え間隔（秒）
        internal bool Paused;            // スライドショーの一時停止
        internal bool Holding;           // トリミング中はスライドショーを進めない（保存しない）
        internal bool Shuffle;           // スライドショーをランダムな順番に
        private int index;               // スライドショーの今の位置

        internal string DeviceName { get; private set; } = L.T("額縁", "Picture Frame");
        internal bool IsSlideshow => Source.StartsWith(FolderPrefix);
        internal string FolderPath => IsSlideshow ? Source.Substring(FolderPrefix.Length) : null;
        internal string ShownPath { get; private set; }
        internal static event Action<PhotoFrame> Shown;   // 表示する画像が変わった（スライドショーなど）
        internal int SlideCount => slides.Count;
        internal int SlideIndex => index;

        // ---- 表示 ----
        private Geometry geo;
        private bool builtIn;              // この MOD の額（形を変えられる）
        private Vector2 extra;             // 額の形を変えた分（窓の大きさの増減、画像の px）
        private SpriteRenderer frameSprite;
        private Sprite origSprite, slicedSprite;
        private Vector3 appliedShift;
        private Vector3? origScale;        // 9 分割の描き方に切り替えると Unity が大きさ（scale）を 1 に変えてしまうので、元に戻すため
        private GameObject screen;
        private Material mat;
        private Material backMat;   // 透明な部分の背景（黒 / 白）
        private Mesh backMesh;      // 背景の板。ゲームの絵のシェーダーは材質の色を使わず頂点の色を使うので、頂点の色で黒 / 白にする
        private Mesh mesh;
        private Texture2D tex;
        private GifImage gif;
        private int gifFrame;
        private float gifTimer;
        private int loadToken;
        private bool built;

        // ---- スライドショー ----
        private readonly List<string> slides = new List<string>();
        private List<int> order = new List<int>();
        private float slideTimer;

        // ---- 置き場所 ----
        private string key;
        private Vector3 lastPos;
        private float stableTime;

        private void Awake()
        {
            var info = GetComponent<ItemInfo>();
            string k = info != null ? info.itemKey : "";
            builtIn = geometries.TryGetValue(k, out geo);
            if (!builtIn) geo = geometries["ws_VideoMonitorFrame"];
            DeviceName = k.StartsWith("ws_VideoMonitorPhotoFrame") ? L.T("フォトフレーム", "Photo Frame") : L.T("額縁", "Picture Frame");
            Interval = Mathf.Max(1f, Plugin.FrameDefaultInterval.Value);
            all.Add(this);
            lastPos = transform.position;
        }

        private void OnDestroy()
        {
            all.Remove(this);
            ClearTexture();
            if (mat != null) Destroy(mat);
            if (backMat != null) Destroy(backMat);
            if (backMesh != null) Destroy(backMesh);
            if (mesh != null) Destroy(mesh);
            if (slicedSprite != null) Destroy(slicedSprite);
        }

        // ---------- 置き場所ごとの設定 ----------

        private static readonly Dictionary<string, string> store = new Dictionary<string, string>();
        private static string storePath;

        internal static void LoadStore()
        {
            storePath = Path.Combine(BepInEx.Paths.ConfigPath, "VideoMonitor_frames.txt");
            try
            {
                if (!File.Exists(storePath)) return;
                foreach (var line in File.ReadAllLines(storePath))
                {
                    int tab = line.IndexOf('\t');
                    if (tab > 0) store[line.Substring(0, tab)] = line.Substring(tab + 1);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("frame settings load failed: " + e.Message); }
        }

        private static void WriteStore()
        {
            try
            {
                var lines = new List<string>();
                foreach (var kv in store) lines.Add(kv.Key + "\t" + kv.Value);
                File.WriteAllLines(storePath, lines.ToArray());
            }
            catch (Exception e) { Plugin.Log.LogWarning("frame settings save failed: " + e.Message); }
        }

        private void Save()
        {
            if (key == null) key = Plugin.PosKey(transform.position);
            if (string.IsNullOrEmpty(Source)) store.Remove(key);
            else store[key] = string.Join("\t", Source, Mode.ToString(),
                Interval.ToString(System.Globalization.CultureInfo.InvariantCulture), Paused ? "1" : "0", Shuffle ? "1" : "0", index.ToString(),
                Back.ToString(), NoMat ? "1" : "0", "2", Brightness.ToString(), FollowDay ? "1" : "0");
            WriteStore();
        }

        private void LoadSettings(string line)
        {
            var p = line.Split('\t');
            Source = p.Length > 0 ? p[0] : "";
            Mode = p.Length > 1 && int.TryParse(p[1], out var md) ? Mathf.Clamp(md, 0, 3) : 0;
            if (p.Length > 2 && float.TryParse(p[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var iv)) Interval = Mathf.Max(1f, iv);
            Paused = p.Length > 3 && p[3] == "1";
            Shuffle = p.Length > 4 && p[4] == "1";
            index = p.Length > 5 && int.TryParse(p[5], out var ix) ? ix : 0;
            Back = p.Length > 6 && int.TryParse(p[6], out var bk) ? Mathf.Clamp(bk, 0, 2) : 0;
            Brightness = p.Length > 9 && int.TryParse(p[9], out var br) ? Mathf.Clamp(br, 10, 100) : DefaultBrightness;
            FollowDay = p.Length <= 10 || p[10] != "0";
            NoMat = p.Length > 7 && p[7] == "1";
            // 0.16.7 までは「白い縁なし」はいっぱい表示のときだけ効いていた
            if (p.Length < 9 && Mode != 1) NoMat = false;
        }

        private bool KeyUsedByOther(string k)
        {
            foreach (var f in all) if (f != this && f != null && f.key == k) return true;
            return false;
        }

        /// <summary>置き場所が決まったら（しばらく動かなかったら）保存した設定を読む。動かされたら設定も一緒に移す</summary>
        private void CheckPlace()
        {
            var p = transform.position;
            if ((p - lastPos).sqrMagnitude > 0.0001f) { lastPos = p; stableTime = 0f; return; }
            stableTime += Time.unscaledDeltaTime;
            if (stableTime < 1f) return;
            string k = Plugin.PosKey(p);
            if (k == key) return;
            string old = key;
            key = k;
            if (store.TryGetValue(k, out var line) && !KeyUsedByOther(k))
            {
                if (old == null || string.IsNullOrEmpty(Source))
                {
                    LoadSettings(line);
                    Plugin.Log.LogInfo($"{DeviceName}: restored {Source}");
                    Refresh(keepIndex: true);
                }
                return;
            }
            // 位置調整などで動かされた：今の設定を新しい場所に移す
            if (old != null && !string.IsNullOrEmpty(Source))
            {
                bool moveOld = !KeyUsedByOther(old);
                if (moveOld) store.Remove(old);
                MoveCrops(old, k, moveOld);
                Save();
            }
        }

        // ---------- 操作 ----------

        internal void SetImage(string path)
        {
            Source = path ?? "";
            index = 0;
            Save();
            Refresh(keepIndex: false);
        }

        internal void SetFolder(string folder)
        {
            Source = FolderPrefix + folder;
            index = 0;
            Paused = false;
            Save();
            Refresh(keepIndex: false);
        }

        internal void Clear()
        {
            Source = "";
            slides.Clear();
            Save();
            ClearTexture();
            ShownPath = null;
            if (screen != null) screen.SetActive(false);
            Reshape(null, 0f);
        }

        internal void ToggleBack()
        {
            Back = (Back + 1) % 3;
            Save();
            ApplyBackColor();
            // 透明な部分は読み込むときに背景色で塗るので、今の画像を読み直す
            if (ShownPath != null && isActiveAndEnabled) StartCoroutine(LoadRoutine(ShownPath, ++loadToken));
        }

        internal void CycleBrightness()
        {
            Brightness = Brightness <= 50 ? 100 : Brightness - 10;
            Save();
            ApplyBackColor();
        }

        internal void ToggleFollowDay()
        {
            FollowDay = !FollowDay;
            Save();
            dayTint = DayTarget();
            ApplyBackColor();
        }

        // 昼（環境光の明るさ 0.50）を基準に、それより暗いときは写真も暗く・その色味に寄せる。
        // 実測：朝 0.57 / 昼 0.50 / 夕 0.73 / 夜 0.15。明るいときは上げない（白飛びするので）
        private const float DayRefLum = 0.50f, DayStrength = 0.75f;
        private static int dayFrame = -1;
        private static Color dayCache = Color.white;

        private Color DayTarget()
        {
            if (!FollowDay) return Color.white;
            if (dayFrame == Time.frameCount) return dayCache;
            dayFrame = Time.frameCount;
            var a = RenderSettings.ambientLight;
            Color t;
            t.r = Mathf.Lerp(1f, Mathf.Min(1f, a.r / DayRefLum), DayStrength);
            t.g = Mathf.Lerp(1f, Mathf.Min(1f, a.g / DayRefLum), DayStrength);
            t.b = Mathf.Lerp(1f, Mathf.Min(1f, a.b / DayRefLum), DayStrength);
            t.a = 1f;
            dayCache = t;
            return t;
        }

        internal void ToggleMat()
        {
            NoMat = !NoMat;
            Save();
            UpdateLayout();
        }

        internal void CycleMode()
        {
            // 全体 → 全体（余白なし）→ いっぱい → 引き伸ばし（余白なしはこの MOD の額だけ）
            int[] order = builtIn ? new[] { 0, 3, 1, 2 } : new[] { 0, 1, 2 };
            int i = Array.IndexOf(order, Mode);
            Mode = order[(i + 1) % order.Length];
            Save();
            UpdateLayout();
        }

        internal static string ModeLabel(int m) => m == 1 ? L.T("いっぱい", "Fill") : m == 2 ? L.T("引き伸ばし", "Stretch") : m == 3 ? L.T("全体（余白なし）", "Fit (no margin)") : L.T("全体", "Fit");

        // ---------- トリミング（額ごと・画像ごと） ----------
        // 画像の中で表示する範囲。左上が (0,0)、右下が (1,1) の割合
        private static readonly Dictionary<string, Rect> crops = new Dictionary<string, Rect>();
        private static string cropPath;
        private Rect? previewCrop;   // トリミング画面で動かしている途中の範囲

        internal static void LoadCrops()
        {
            cropPath = Path.Combine(BepInEx.Paths.ConfigPath, "VideoMonitor_crops.txt");
            try
            {
                if (!File.Exists(cropPath)) return;
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                foreach (var line in File.ReadAllLines(cropPath))
                {
                    var p = line.Split('\t');
                    if (p.Length < 6) continue;
                    if (float.TryParse(p[2], System.Globalization.NumberStyles.Float, ci, out var x) &&
                        float.TryParse(p[3], System.Globalization.NumberStyles.Float, ci, out var y) &&
                        float.TryParse(p[4], System.Globalization.NumberStyles.Float, ci, out var w) &&
                        float.TryParse(p[5], System.Globalization.NumberStyles.Float, ci, out var h))
                        crops[p[0] + "\t" + p[1]] = new Rect(x, y, w, h);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("frame crop load failed: " + e.Message); }
        }

        private static void WriteCrops()
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                var lines = new List<string>();
                foreach (var kv in crops)
                    lines.Add(string.Join("\t", kv.Key, kv.Value.x.ToString("R", ci), kv.Value.y.ToString("R", ci),
                        kv.Value.width.ToString("R", ci), kv.Value.height.ToString("R", ci)));
                File.WriteAllLines(cropPath ?? Path.Combine(BepInEx.Paths.ConfigPath, "VideoMonitor_crops.txt"), lines.ToArray());
            }
            catch (Exception e) { Plugin.Log.LogWarning("frame crop save failed: " + e.Message); }
        }

        private static void MoveCrops(string from, string to, bool remove)
        {
            if (from == null || to == null) return;
            var moved = new List<KeyValuePair<string, Rect>>();
            foreach (var kv in crops)
                if (kv.Key.StartsWith(from + "\t")) moved.Add(kv);
            if (moved.Count == 0) return;
            foreach (var kv in moved)
            {
                if (remove) crops.Remove(kv.Key);
                crops[to + kv.Key.Substring(from.Length)] = kv.Value;
            }
            WriteCrops();
        }

        private string CropKey(string path)
        {
            if (key == null) key = Plugin.PosKey(transform.position);
            return key + "\t" + path;
        }

        /// <summary>今表示している画像のトリミング範囲（なければ全体）</summary>
        internal Rect CurrentCrop
        {
            get
            {
                if (previewCrop.HasValue) return previewCrop.Value;
                if (ShownPath != null && crops.TryGetValue(CropKey(ShownPath), out var r)) return r;
                return new Rect(0, 0, 1, 1);
            }
        }

        internal bool HasCrop => ShownPath != null && crops.ContainsKey(CropKey(ShownPath));
        internal Texture ShownTexture => tex;

        /// <summary>写真が入る範囲の横÷縦（白い縁なしなら台紙の分も広い）</summary>
        internal float WindowAspect
        {
            get
            {
                float grow = NoMat ? geo.Mat * 2f : 0f;
                return (geo.Size.x + grow) / (geo.Size.y + grow);
            }
        }

        /// <summary>トリミング画面で動かしている範囲を、すぐ額に映す（null で保存した範囲に戻す）</summary>
        internal void PreviewCrop(Rect? r)
        {
            previewCrop = r;
            UpdateLayout();
        }

        internal void SaveCrop(Rect? r)
        {
            previewCrop = null;
            if (ShownPath == null) return;
            string k = CropKey(ShownPath);
            if (r.HasValue && !(r.Value.x <= 0.0005f && r.Value.y <= 0.0005f && r.Value.width >= 0.999f && r.Value.height >= 0.999f))
                crops[k] = r.Value;
            else crops.Remove(k);
            WriteCrops();
            UpdateLayout();
        }

        internal void NextSlide(int step = 1)
        {
            if (!IsSlideshow) return;
            ReloadSlides();
            if (slides.Count == 0) return;
            index = ((index + step) % slides.Count + slides.Count) % slides.Count;
            slideTimer = 0f;
            Save();
            ShowCurrentSlide();
        }

        internal void TogglePause()
        {
            Paused = !Paused;
            slideTimer = 0f;
            Save();
        }

        internal void CycleInterval()
        {
            int i = Array.IndexOf(Intervals, Interval);
            Interval = Intervals[(i + 1) % Intervals.Length];
            slideTimer = 0f;
            Save();
        }

        internal void ToggleShuffle()
        {
            Shuffle = !Shuffle;
            BuildOrder();
            Save();
        }

        internal static string IntervalLabel(float s) =>
            s >= 60f ? L.T($"{Mathf.RoundToInt(s / 60f)}分", $"{Mathf.RoundToInt(s / 60f)} min") : L.T($"{Mathf.RoundToInt(s)}秒", $"{Mathf.RoundToInt(s)} sec");

        // ---------- 表示 ----------

        private void Refresh(bool keepIndex)
        {
            slideTimer = 0f;
            if (string.IsNullOrEmpty(Source)) { ClearTexture(); if (screen != null) screen.SetActive(false); return; }
            if (IsSlideshow)
            {
                ReloadSlides();
                if (!keepIndex) index = 0;
                if (slides.Count == 0)
                {
                    Plugin.Log.LogWarning($"{DeviceName}: no images in {FolderPath}");
                    ClearTexture();
                    if (screen != null) screen.SetActive(false);
                    return;
                }
                index = Mathf.Clamp(index, 0, slides.Count - 1);
                ShowCurrentSlide();
            }
            else Load(Source);
        }

        internal static bool IsImage(string path)
        {
            string ext = Path.GetExtension(path ?? "").ToLowerInvariant();
            return Array.IndexOf(ImageExts, ext) >= 0;
        }

        internal static List<string> ListImages(string folder)
        {
            var list = new List<string>();
            try
            {
                foreach (var f in Directory.GetFiles(folder))
                    if (IsImage(f)) list.Add(f);
            }
            catch { }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        private void ReloadSlides()
        {
            var now = ListImages(FolderPath ?? "");
            bool same = now.Count == slides.Count;
            for (int i = 0; same && i < now.Count; i++) same = now[i] == slides[i];
            if (same && order.Count == slides.Count) return;
            string cur = ShownPath;
            slides.Clear();
            slides.AddRange(now);
            BuildOrder();
            // 画像が増えたり減ったりしても、今の画像の位置を保つ
            if (cur != null)
            {
                int ci = slides.IndexOf(cur);
                int oi = ci >= 0 ? order.IndexOf(ci) : -1;
                if (oi >= 0) index = oi;
            }
        }

        private void BuildOrder()
        {
            order = new List<int>();
            for (int i = 0; i < slides.Count; i++) order.Add(i);
            if (Shuffle)
            {
                var rnd = new System.Random(Source.GetHashCode());
                for (int i = order.Count - 1; i > 0; i--)
                {
                    int j = rnd.Next(i + 1);
                    int t = order[i]; order[i] = order[j]; order[j] = t;
                }
            }
        }

        private void ShowCurrentSlide()
        {
            if (slides.Count == 0 || order.Count != slides.Count) return;
            index = Mathf.Clamp(index, 0, slides.Count - 1);
            Load(slides[order[index]]);
        }

        private void Load(string path)
        {
            if (!File.Exists(path))
            {
                Plugin.Log.LogWarning($"{DeviceName}: image not found: {path}");
                ClearTexture();
                if (screen != null) screen.SetActive(false);
                return;
            }
            StartCoroutine(LoadRoutine(path, ++loadToken));
        }

        private IEnumerator LoadRoutine(string path, int token)
        {
            bool isGif = Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase);
            var bg = BackColor32;
            // ファイルの読み込みと GIF の展開は別スレッドで（ゲームが止まらないように）
            var task = Task.Run(() =>
            {
                byte[] bytes = File.ReadAllBytes(path);
                object result = bytes;
                if (isGif)
                {
                    var g = GifImage.Decode(bytes);
                    foreach (var f in g.Frames) Flatten(f, bg);
                    result = g;
                }
                return result;
            });
            while (!task.IsCompleted) yield return null;
            if (token != loadToken || this == null) yield break;
            if (task.IsFaulted)
            {
                Plugin.Log.LogWarning($"{DeviceName}: failed to load {path}: {task.Exception?.GetBaseException().Message}");
                Plugin.Message(L.T("画像を読み込めませんでした: ", "Could not load image: ") + Path.GetFileName(path));
                yield break;
            }
            try
            {
                ClearTexture();
                if (isGif)
                {
                    gif = (GifImage)task.Result;
                    tex = new Texture2D(gif.Width, gif.Height, TextureFormat.RGBA32, false);
                    tex.wrapMode = TextureWrapMode.Clamp;
                    tex.filterMode = FilterMode.Bilinear;
                    gifFrame = 0;
                    gifTimer = 0f;
                    tex.LoadRawTextureData(gif.Frames[0]);
                    tex.Apply(false);
                    if (gif.Frames.Count == 1) gif = null; // 動かない GIF
                }
                else
                {
                    tex = LoadStatic((byte[])task.Result, bg);
                }
                if (ShownPath != path) previewCrop = null;
                ShownPath = path;
                Shown?.Invoke(this);
                Plugin.Log.LogInfo($"{DeviceName}: showing {Path.GetFileName(path)} ({tex.width}x{tex.height}{(gif != null ? $", {gif.Frames.Count} frames" : "")})");
                if (Build())
                {
                    mat.mainTexture = tex;
                    UpdateLayout();
                    screen.SetActive(true);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{DeviceName}: failed to show {path}: {e.Message}");
                ClearTexture();
            }
        }

        /// <summary>jpg / png を読み込む。大きすぎる画像は縮小してメモリを節約する</summary>
        private static Texture2D LoadStatic(byte[] bytes, Color32 bg)
        {
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            if (!ImageConversion.LoadImage(t, bytes, false)) { Destroy(t); throw new Exception("unsupported image"); }
            int max = Mathf.Clamp(Plugin.FrameMaxTextureSize.Value, 256, 8192);
            if (t.width > max || t.height > max)
            {
                float s = (float)max / Mathf.Max(t.width, t.height);
                int w = Mathf.Max(1, Mathf.RoundToInt(t.width * s)), h = Mathf.Max(1, Mathf.RoundToInt(t.height * s));
                var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                var prev = RenderTexture.active;
                Graphics.Blit(t, rt);
                RenderTexture.active = rt;
                var small = new Texture2D(w, h, TextureFormat.RGBA32, true);
                small.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                Destroy(t);
                t = small;
            }
            // 透明な部分を背景色で塗る（ゲームの絵のシェーダーは写真の透明を描き分けないため）
            var px = t.GetPixels32();
            bool any = false;
            for (int i = 0; i < px.Length; i++) if (px[i].a < 255) { any = true; break; }
            if (any)
            {
                for (int i = 0; i < px.Length; i++) px[i] = Over(px[i], bg);
                t.SetPixels32(px);
            }
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Trilinear;
            t.anisoLevel = 2;
            t.Apply(true, true); // ミップマップを作り、CPU側のコピーは捨てる
            return t;
        }

        private static Color32 Over(Color32 c, Color32 bg)
        {
            if (c.a == 255) return c;
            int a = c.a, ia = 255 - a;
            return new Color32((byte)((c.r * a + bg.r * ia + 127) / 255), (byte)((c.g * a + bg.g * ia + 127) / 255),
                (byte)((c.b * a + bg.b * ia + 127) / 255), 255);
        }

        /// <summary>GIF の 1 コマ（RGBA32 の並び）の透明な部分を背景色で塗る</summary>
        private static void Flatten(byte[] f, Color32 bg)
        {
            for (int i = 0; i + 3 < f.Length; i += 4)
            {
                int a = f[i + 3];
                if (a == 255) continue;
                int ia = 255 - a;
                f[i] = (byte)((f[i] * a + bg.r * ia + 127) / 255);
                f[i + 1] = (byte)((f[i + 1] * a + bg.g * ia + 127) / 255);
                f[i + 2] = (byte)((f[i + 2] * a + bg.b * ia + 127) / 255);
                f[i + 3] = 255;
            }
        }

        private void ClearTexture()
        {
            gif = null;
            if (tex != null) { Destroy(tex); tex = null; }
            if (mat != null) mat.mainTexture = null;
        }

        private bool Build()
        {
            if (built) return true;
            var sprite = GetComponentInChildren<SpriteRenderer>(true);
            if (sprite == null) { Plugin.Log.LogWarning("frame sprite not found on " + name); return false; }
            screen = new GameObject("VideoMonitorPhoto");
            screen.layer = sprite.gameObject.layer;
            screen.transform.SetParent(sprite.transform, false);
            // スプライトはピボット中央・100px = 1単位
            screen.transform.localPosition = new Vector3((geo.Center.x - geo.Image.x / 2f) / 100f, (geo.Image.y / 2f - geo.Center.y) / 100f, -0.01f);
            screen.transform.localRotation = Quaternion.identity;
            var mf = screen.AddComponent<MeshFilter>();
            mesh = new Mesh();
            mesh.vertices = new[] { new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, -0.5f, 0), new Vector3(-0.5f, 0.5f, 0), new Vector3(0.5f, 0.5f, 0) };
            mesh.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            mesh.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mf.mesh = mesh;
            var mr = screen.AddComponent<MeshRenderer>();
            Shader shader = sprite.sharedMaterial != null ? sprite.sharedMaterial.shader : null;
            if (shader == null) shader = Shader.Find("Sprites/Default");
            mat = new Material(shader) { color = Color.white };
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.sortingLayerID = sprite.sortingLayerID;
            mr.sortingOrder = sprite.sortingOrder + 2;

            // 画像の後ろに置く板（透明な部分の背景色）。写真と同じ大きさになるよう子にする
            var back = new GameObject("VideoMonitorPhotoBack");
            back.layer = screen.layer;
            back.transform.SetParent(screen.transform, false);
            back.transform.localPosition = new Vector3(0f, 0f, 0.005f);
            backMesh = new Mesh();
            backMesh.vertices = mesh.vertices;
            backMesh.triangles = mesh.triangles;
            backMesh.uv = mesh.uv;
            backMesh.RecalculateNormals();
            backMesh.RecalculateBounds();
            back.AddComponent<MeshFilter>().mesh = backMesh;
            var br = back.AddComponent<MeshRenderer>();
            backMat = new Material(shader) { mainTexture = Texture2D.whiteTexture };
            br.sharedMaterial = backMat;
            dayTint = DayTarget();
            ApplyBackColor();
            br.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            br.receiveShadows = false;
            br.sortingLayerID = sprite.sortingLayerID;
            br.sortingOrder = sprite.sortingOrder + 1;
            screen.SetActive(false);
            built = true;
            return true;
        }

        /// <summary>全体 / いっぱい / 引き伸ばし と、トリミングに合わせて、写真の大きさと切り取り範囲を決める</summary>
        private void UpdateLayout()
        {
            if (!built || tex == null) return;
            ApplyBackColor();
            // 「白い縁なし」なら、台紙の上まで広げる
            float grow = NoMat ? geo.Mat * 2f : 0f;
            // トリミングした範囲を、1枚の画像として扱う（UV は左下が 0）
            var c = CurrentCrop;
            float cu0 = c.x, cu1 = c.x + c.width, cv1 = 1f - c.y, cv0 = cv1 - c.height;
            float ia = (tex.width * c.width) / Mathf.Max(1f, tex.height * c.height);
            Reshape(Mode == 3 ? ia : (float?)null, grow);
            float ow = (geo.Size.x + extra.x + grow) / 100f, oh = (geo.Size.y + extra.y + grow) / 100f;
            float oa = ow / oh;
            float sx = ow, sy = oh, u0 = 0f, u1 = 1f, v0 = 0f, v1 = 1f;
            if (Mode == 0 || Mode == 3)
            {
                if (ia > oa) sy = ow / ia; else sx = oh * ia;
            }
            else if (Mode == 1)
            {
                if (ia > oa) { float uw = oa / ia; u0 = (1f - uw) / 2f; u1 = u0 + uw; }
                else { float vh = ia / oa; v0 = (1f - vh) / 2f; v1 = v0 + vh; }
            }
            // Mode == 2（引き伸ばし）：そのまま額いっぱい（3 は額が縮んで、全体表示で余白がなくなる）
            u0 = Mathf.Lerp(cu0, cu1, u0); u1 = Mathf.Lerp(cu0, cu1, u1);
            v0 = Mathf.Lerp(cv0, cv1, v0); v1 = Mathf.Lerp(cv0, cv1, v1);
            screen.transform.localScale = new Vector3(sx, sy, 1f);
            mesh.uv = new[] { new Vector2(u0, v0), new Vector2(u1, v0), new Vector2(u0, v1), new Vector2(u1, v1) };
        }

        /// <summary>
        /// 「全体」で表示したときに額の中に残る余白をなくすように、額の形を変える（aspect = null で元の形に戻す）。
        /// 額は小さくなる向きにだけ変わる。額の絵は 9 分割して、角（と卓上の脚）は変えず、写真の入る部分だけ縮める。
        /// </summary>
        private void Reshape(float? aspect, float grow)
        {
            Vector2 want = Vector2.zero;
            if (aspect.HasValue && builtIn)
            {
                float a = Mathf.Max(0.01f, aspect.Value);
                float ow = geo.Size.x + grow, oh = geo.Size.y + grow;
                float W = ow, H = oh;
                if (a > ow / oh) H = ow / a; else W = oh * a;   // 「全体」と同じ大きさ
                float w = W - grow, h = H - grow;
                // 伸び縮みしない部分（脚の幅など）より狭くはしない
                float minW = Mathf.Max(40f, geo.SideBorder * 2f - (geo.Image.x - geo.Size.x)), minH = 40f;
                w = Mathf.Clamp(w, Mathf.Min(minW, geo.Size.x), geo.Size.x);
                h = Mathf.Clamp(h, Mathf.Min(minH, geo.Size.y), geo.Size.y);
                want = new Vector2(w - geo.Size.x, h - geo.Size.y);
                if (want.sqrMagnitude < 0.25f) want = Vector2.zero;
            }
            if ((want - extra).sqrMagnitude < 0.25f) return;
            if (frameSprite == null) frameSprite = GetComponentInChildren<SpriteRenderer>(true);
            if (frameSprite == null) return;
            try
            {
                if (slicedSprite == null)
                {
                    if (want == Vector2.zero) { extra = Vector2.zero; return; }
                    origSprite = frameSprite.sprite;
                    if (origSprite == null) return;
                    var r = origSprite.rect;
                    float k = r.width / geo.Image.x;
                    float wl = geo.Center.x - geo.Size.x / 2f, wr = geo.Image.x - (geo.Center.x + geo.Size.x / 2f);
                    float wt = geo.Center.y - geo.Size.y / 2f, wb = geo.Image.y - (geo.Center.y + geo.Size.y / 2f);
                    // 縮めるのは写真の窓の内側だけ（左右は脚が入るよう広めに残す）
                    float side = Mathf.Max(geo.SideBorder, 0f);
                    var border = new Vector4(Mathf.Max(wl, side) * k, wb * k, Mathf.Max(wr, side) * k, wt * k);
                    var pivot = new Vector2(origSprite.pivot.x / r.width, origSprite.pivot.y / r.height);
                    slicedSprite = Sprite.Create(origSprite.texture, r, pivot, origSprite.pixelsPerUnit, 0, SpriteMeshType.FullRect, border);
                    slicedSprite.name = origSprite.name + "_VideoMonitorSliced";
                }
                float kk = origSprite.rect.width / geo.Image.x, ppu = origSprite.pixelsPerUnit;
                // 一度変えたら、元の形も 9 分割の絵のまま元の大きさで描く（絵を差し替えて戻すより確実）
                var tr = frameSprite.transform;
                if (!origScale.HasValue) origScale = tr.localScale;
                if (frameSprite.sprite != slicedSprite) frameSprite.sprite = slicedSprite;
                if (frameSprite.drawMode != SpriteDrawMode.Sliced) frameSprite.drawMode = SpriteDrawMode.Sliced;
                frameSprite.size = new Vector2((geo.Image.x + want.x) * kk / ppu, (geo.Image.y + want.y) * kk / ppu);
                tr.localScale = origScale.Value;
                extra = want;
                // 卓上は下端（脚）の高さを変えない
                Shift(geo.Desk ? want.y / 2f * kk / ppu : 0f);
                Plugin.Log.LogInfo($"{DeviceName}: frame shape {(want == Vector2.zero ? "original" : $"window {geo.Size.x + want.x:0}x{geo.Size.y + want.y:0}px")}, scale {tr.localScale.x:0.###}, size {frameSprite.size.x:0.##}x{frameSprite.size.y:0.##}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{DeviceName}: reshape failed: {e.Message}");
            }
        }

        private void Shift(float up)
        {
            if (frameSprite == null) return;
            var t = frameSprite.transform;
            Vector3 now = t.localRotation * Vector3.Scale(t.localScale, new Vector3(0f, up, 0f));
            t.localPosition += now - appliedShift;
            appliedShift = now;
        }

        private void ApplyBackColor()
        {
            // 明るさは写真の頂点の色で下げる（ゲームの絵のシェーダーは頂点の色を掛ける）
            float k = Mathf.Clamp(Brightness, 10, 100) / 100f;
            var tn = FollowDay ? dayTint : Color.white;
            appliedTint = tn;
            var lit = new Color(k * tn.r, k * tn.g, k * tn.b, 1f);
            if (mesh != null) mesh.colors = new[] { lit, lit, lit, lit };
            if (mat != null) mat.color = lit;
            Color c = BackColor32;
            c = new Color(c.r * lit.r, c.g * lit.g, c.b * lit.b, 1f);
            if (backMat != null) backMat.color = c;
            if (backMesh != null) backMesh.colors = new[] { c, c, c, c };
        }

        private float PlayerDistance()
        {
            var lp = Plugin.ListenPosition();
            return lp.HasValue ? Vector3.Distance(lp.Value, transform.position) : -1f;
        }

        private void Update()
        {
            CheckPlace();
            if (string.IsNullOrEmpty(Source)) return;
            float d = PlayerDistance();
            bool near = d >= 0f && d < Mathf.Max(5f, Plugin.FrameActiveDistance.Value);
            if (!near) return; // 遠くの額は動かさない（PC の負担を減らす）

            // 昼夜の明るさ：ゲームと同じくらい（約10秒）でなめらかに追いかける
            if (FollowDay && built)
            {
                dayTint = Color.Lerp(dayTint, DayTarget(), Mathf.Clamp01(Time.deltaTime * 0.5f));
                if (Mathf.Abs(dayTint.r - appliedTint.r) + Mathf.Abs(dayTint.g - appliedTint.g) + Mathf.Abs(dayTint.b - appliedTint.b) > 0.01f)
                    ApplyBackColor();
            }

            // 動く GIF
            if (gif != null && tex != null)
            {
                gifTimer += Time.deltaTime;
                float delay = gif.Delays[gifFrame];
                if (gifTimer >= delay)
                {
                    gifTimer -= delay;
                    if (gifTimer > 1f) gifTimer = 0f;
                    gifFrame = (gifFrame + 1) % gif.Frames.Count;
                    tex.LoadRawTextureData(gif.Frames[gifFrame]);
                    tex.Apply(false);
                }
            }

            // スライドショー
            if (IsSlideshow && !Paused && !Holding && slides.Count > 1)
            {
                slideTimer += Time.deltaTime;
                if (slideTimer >= Interval) NextSlide();
            }
        }
    }
}
