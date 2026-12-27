using System;
using UnityEngine;

namespace VideoMonitor
{
    /// <summary>
    /// 額縁・フォトフレームのトリミング画面。今表示している画像の、額に映す範囲を決める。
    /// 枠の中をドラッグ = 移動、辺・角をドラッグ = 大きさを変える、枠の外をドラッグ = 新しく囲む。
    /// 動かしているあいだも額にすぐ映す。範囲は額ごと・画像ごとに保存する。
    /// </summary>
    public class TrimWindow : MonoBehaviour
    {
        private static TrimWindow instance;

        private PhotoFrame target;
        private bool visible;
        private Rect crop;           // 左上 (0,0)・右下 (1,1) の割合
        private bool lockAspect = true;

        private enum Drag { None, Move, New, L, R, T, B, TL, TR, BL, BR }
        private Drag drag;
        private Vector2 dragStart;   // 割合
        private Rect dragCrop;
        private Rect img;            // 画像を描いた場所（ウィンドウ内）

        private bool pendingOk, pendingCancel;
        private GUIStyle btn, label, toggle;
        private const float MinSize = 0.02f;

        private void Awake()
        {
            instance = this;
            PhotoFrame.Shown += OnShown;
        }

        private void OnDestroy() => PhotoFrame.Shown -= OnShown;

        internal static void Open(PhotoFrame f)
        {
            if (instance == null || f == null || f.ShownTexture == null) return;
            instance.Show(f);
        }

        private void Show(PhotoFrame f)
        {
            target = f;
            target.Holding = true;
            crop = f.CurrentCrop;
            // 設定がなければ縦横比固定、あれば今の範囲が額の形かどうかで決める
            lockAspect = f.Mode != 3 && (!f.HasCrop || Mathf.Abs(Aspect(crop) - f.WindowAspect) < 0.02f * f.WindowAspect);
            drag = Drag.None;
            visible = true;
            Plugin.SetGameControl(false);
        }

        private void Close()
        {
            if (!visible) return;
            visible = false;
            if (target != null) target.Holding = false;
            target = null;
            Plugin.SetGameControl(true);
        }

        private void OnShown(PhotoFrame f)
        {
            // 開いているあいだに画像が変わった（読み込みが遅れて届いたなど）：その画像の範囲から始め直す
            if (!visible || f != target) return;
            crop = f.CurrentCrop;
            drag = Drag.None;
        }

        private void Update()
        {
            if (!visible) return;
            if (target == null || target.ShownTexture == null) { Close(); return; }
            if (Input.GetKeyDown(KeyCode.Escape)) pendingCancel = true;
            if (pendingOk)
            {
                pendingOk = false;
                target.SaveCrop(crop);
                Plugin.Log.LogInfo($"{target.DeviceName}: trim {crop.x:0.###},{crop.y:0.###} {crop.width:0.###}x{crop.height:0.###}");
                Close();
            }
            if (pendingCancel)
            {
                pendingCancel = false;
                if (target != null) target.PreviewCrop(null);
                Close();
            }
        }

        // ---------- 計算（すべて割合） ----------

        private float TexAspect
        {
            get
            {
                var t = target?.ShownTexture;
                return t == null ? 1f : (float)t.width / Mathf.Max(1, t.height);
            }
        }

        /// <summary>範囲の、実際の横÷縦</summary>
        private float Aspect(Rect r) => r.height <= 0 ? 1f : r.width / r.height * TexAspect;

        /// <summary>割合での横÷縦（額の形にするには width = height * Ratio）</summary>
        private float Ratio => target.WindowAspect / TexAspect;

        private Rect Largest()
        {
            float r = Ratio, w = 1f, h = 1f / r;
            if (h > 1f) { h = 1f; w = r; }
            return new Rect((1f - w) / 2f, (1f - h) / 2f, w, h);
        }

        private Vector2 ToN(Vector2 m) =>
            new Vector2(Mathf.Clamp01((m.x - img.x) / img.width), Mathf.Clamp01((m.y - img.y) / img.height));

        private Vector2 ToP(Vector2 n) => new Vector2(img.x + n.x * img.width, img.y + n.y * img.height);

        /// <summary>anchor（固定する角）から p へ向かって囲む。縦横比固定なら額の形にし、画像からはみ出さないよう縮める</summary>
        private Rect FromAnchor(Vector2 a, Vector2 p)
        {
            float dx = p.x - a.x, dy = p.y - a.y;
            float sx = dx < 0 ? -1f : 1f, sy = dy < 0 ? -1f : 1f;
            float w = Mathf.Abs(dx), h = Mathf.Abs(dy);
            if (lockAspect)
            {
                float r = Ratio;
                if (w / r > h) h = w / r; else w = h * r;
                float maxW = sx > 0 ? 1f - a.x : a.x, maxH = sy > 0 ? 1f - a.y : a.y;
                float k = Mathf.Min(1f, maxW / Mathf.Max(1e-5f, w), maxH / Mathf.Max(1e-5f, h));
                w *= k; h *= k;
            }
            else
            {
                w = Mathf.Min(w, sx > 0 ? 1f - a.x : a.x);
                h = Mathf.Min(h, sy > 0 ? 1f - a.y : a.y);
            }
            float x = sx > 0 ? a.x : a.x - w, y = sy > 0 ? a.y : a.y - h;
            return new Rect(x, y, w, h);
        }

        /// <summary>辺を動かす。縦横比固定なら、反対の向きは中心を保って合わせる</summary>
        private Rect FromEdge(Drag d, Vector2 p)
        {
            var r = dragCrop;
            float cx = r.center.x, cy = r.center.y;
            if (d == Drag.L || d == Drag.R)
            {
                float ax = d == Drag.L ? r.xMax : r.xMin;
                float w = Mathf.Abs(p.x - ax);
                bool toLeft = d == Drag.L ? p.x < ax : p.x < ax;
                w = Mathf.Min(w, toLeft ? ax : 1f - ax);
                float h = r.height;
                if (lockAspect)
                {
                    h = w / Ratio;
                    float maxH = 2f * Mathf.Min(cy, 1f - cy);
                    if (h > maxH) { h = maxH; w = h * Ratio; }
                }
                float x = toLeft ? ax - w : ax;
                return new Rect(x, lockAspect ? cy - h / 2f : r.y, w, h);
            }
            else
            {
                float ay = d == Drag.T ? r.yMax : r.yMin;
                float h = Mathf.Abs(p.y - ay);
                bool up = p.y < ay;
                h = Mathf.Min(h, up ? ay : 1f - ay);
                float w = r.width;
                if (lockAspect)
                {
                    w = h * Ratio;
                    float maxW = 2f * Mathf.Min(cx, 1f - cx);
                    if (w > maxW) { w = maxW; h = w / Ratio; }
                }
                float y = up ? ay - h : ay;
                return new Rect(lockAspect ? cx - w / 2f : r.x, y, w, h);
            }
        }

        private void SetCrop(Rect r)
        {
            if (r.width < MinSize || r.height < MinSize) return;
            crop = r;
            target.PreviewCrop(crop);
        }

        // ---------- 画面 ----------

        private void EnsureStyles()
        {
            if (btn != null) return;
            btn = new GUIStyle(GUI.skin.button) { fontSize = 17 };
            label = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true };
            toggle = new GUIStyle(GUI.skin.toggle) { fontSize = 17 };
        }

        private void OnGUI()
        {
            if (!visible || target == null) return;
            EnsureStyles();
            float scale = Mathf.Max(0.6f, Screen.height / 1080f) * Mathf.Clamp(Plugin.PickerScale.Value, 0.5f, 3f);
            var old = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            float w = 1080f, h = 760f;
            float sw = Screen.width / scale, sh = Screen.height / scale;
            GUI.depth = -1000;
            GUI.Box(new Rect(0, 0, sw, sh), GUIContent.none);
            GUILayout.Window(913705, new Rect((sw - w) / 2f, (sh - h) / 2f, w, h), DrawWindow, L.T(target.DeviceName + "のトリミング", "Trim: " + target.DeviceName));
            GUI.matrix = old;
        }

        private void DrawWindow(int id)
        {
            var tex = target.ShownTexture;
            GUILayout.Label(L.T("額に映す範囲を決めます。枠の中をドラッグ：移動 ／ 辺・角をドラッグ：大きさ ／ 枠の外をドラッグ：新しく囲む。", "Choose the area shown in the frame. Drag inside the box: move / drag edges or corners: resize / drag outside: draw a new box.")
                + (target.Mode == 3 ? L.T("　「全体（余白なし）」なので、額の形も範囲に合わせて変わります。", "  Because the display is \"Fit (no margin)\", the frame shape changes to match the area.") : "")
                + (target.IsSlideshow ? L.T("　スライドショーでは、今の画像だけに効きます（トリミング中は画像を切り替えません）。", "  In a slideshow this applies to the current image only (images do not change while trimming).") : ""), label);

            var area = GUILayoutUtility.GetRect(1040f, 540f, GUILayout.ExpandWidth(true));
            if (tex != null)
            {
                float ta = (float)tex.width / Mathf.Max(1, tex.height), aa = area.width / area.height;
                float iw = ta > aa ? area.width : area.height * ta, ih = ta > aa ? area.width / ta : area.height;
                img = new Rect(area.x + (area.width - iw) / 2f, area.y + (area.height - ih) / 2f, iw, ih);
                HandleMouse();
                if (Event.current.type == EventType.Repaint) DrawImage(tex);
            }

            GUILayout.BeginHorizontal();
            bool lk = GUILayout.Toggle(lockAspect, L.T(" 額の形に合わせる（縦横比を固定）", " Match the frame shape (lock aspect ratio)"), toggle, GUILayout.Height(34));
            if (lk != lockAspect)
            {
                lockAspect = lk;
                if (lockAspect) SetCrop(FitInside(crop));
            }
            GUILayout.FlexibleSpace();
            var t = target.ShownTexture;
            if (t != null)
                GUILayout.Label($"{Mathf.RoundToInt(crop.width * t.width)}×{Mathf.RoundToInt(crop.height * t.height)}px", label, GUILayout.Width(150));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("額の形で最大", "Largest in frame shape"), btn, GUILayout.Height(38), GUILayout.Width(170))) { lockAspect = true; SetCrop(Largest()); }
            if (GUILayout.Button(L.T("全体に戻す", "Reset to whole image"), btn, GUILayout.Height(38), GUILayout.Width(150))) { lockAspect = false; SetCrop(new Rect(0, 0, 1, 1)); }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(L.T("決定", "OK"), btn, GUILayout.Height(38), GUILayout.Width(150))) pendingOk = true;
            if (GUILayout.Button(L.T("キャンセル (Esc)", "Cancel (Esc)"), btn, GUILayout.Height(38), GUILayout.Width(170))) pendingCancel = true;
            GUILayout.EndHorizontal();
        }

        /// <summary>今の範囲の中心を保って、中に入る額の形にする</summary>
        private Rect FitInside(Rect r)
        {
            float w = r.width, hh = w / Ratio;
            if (hh > r.height) { hh = r.height; w = hh * Ratio; }
            return new Rect(r.center.x - w / 2f, r.center.y - hh / 2f, w, hh);
        }

        private Drag HitTest(Vector2 m)
        {
            var a = ToP(new Vector2(crop.xMin, crop.yMin));
            var b = ToP(new Vector2(crop.xMax, crop.yMax));
            const float g = 12f;
            bool nearL = Mathf.Abs(m.x - a.x) < g, nearR = Mathf.Abs(m.x - b.x) < g;
            bool nearT = Mathf.Abs(m.y - a.y) < g, nearB = Mathf.Abs(m.y - b.y) < g;
            bool inX = m.x > a.x - g && m.x < b.x + g, inY = m.y > a.y - g && m.y < b.y + g;
            if (nearL && nearT) return Drag.TL;
            if (nearR && nearT) return Drag.TR;
            if (nearL && nearB) return Drag.BL;
            if (nearR && nearB) return Drag.BR;
            if (nearL && inY) return Drag.L;
            if (nearR && inY) return Drag.R;
            if (nearT && inX) return Drag.T;
            if (nearB && inX) return Drag.B;
            if (m.x > a.x && m.x < b.x && m.y > a.y && m.y < b.y) return Drag.Move;
            return Drag.New;
        }

        private void HandleMouse()
        {
            var e = Event.current;
            var m = e.mousePosition;
            switch (e.type)
            {
                case EventType.MouseDown:
                    if (e.button != 0) return;
                    var grow = new Rect(img.x - 12f, img.y - 12f, img.width + 24f, img.height + 24f);
                    if (!grow.Contains(m)) return;
                    drag = HitTest(m);
                    dragStart = ToN(m);
                    dragCrop = crop;
                    e.Use();
                    break;
                case EventType.MouseDrag:
                    if (drag == Drag.None) return;
                    var p = ToN(m);
                    var r = crop;
                    switch (drag)
                    {
                        case Drag.Move:
                            var d = p - dragStart;
                            r = dragCrop;
                            r.x = Mathf.Clamp(dragCrop.x + d.x, 0f, 1f - dragCrop.width);
                            r.y = Mathf.Clamp(dragCrop.y + d.y, 0f, 1f - dragCrop.height);
                            break;
                        case Drag.New: r = FromAnchor(dragStart, p); break;
                        case Drag.TL: r = FromAnchor(new Vector2(dragCrop.xMax, dragCrop.yMax), p); break;
                        case Drag.TR: r = FromAnchor(new Vector2(dragCrop.xMin, dragCrop.yMax), p); break;
                        case Drag.BL: r = FromAnchor(new Vector2(dragCrop.xMax, dragCrop.yMin), p); break;
                        case Drag.BR: r = FromAnchor(new Vector2(dragCrop.xMin, dragCrop.yMin), p); break;
                        default: r = FromEdge(drag, p); break;
                    }
                    SetCrop(r);
                    e.Use();
                    break;
                case EventType.MouseUp:
                    if (drag != Drag.None) { drag = Drag.None; e.Use(); }
                    break;
            }
        }

        private void DrawImage(Texture tex)
        {
            var old = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(img, tex, ScaleMode.StretchToFill, true);
            var a = ToP(new Vector2(crop.xMin, crop.yMin));
            var b = ToP(new Vector2(crop.xMax, crop.yMax));
            var white = Texture2D.whiteTexture;
            // 範囲の外を暗くする
            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.DrawTexture(new Rect(img.x, img.y, img.width, a.y - img.y), white);
            GUI.DrawTexture(new Rect(img.x, b.y, img.width, img.yMax - b.y), white);
            GUI.DrawTexture(new Rect(img.x, a.y, a.x - img.x, b.y - a.y), white);
            GUI.DrawTexture(new Rect(b.x, a.y, img.xMax - b.x, b.y - a.y), white);
            // 枠と、つまむところ
            GUI.color = new Color(1f, 0.85f, 0.3f, 1f);
            const float t = 2f;
            GUI.DrawTexture(new Rect(a.x - t, a.y - t, b.x - a.x + t * 2, t), white);
            GUI.DrawTexture(new Rect(a.x - t, b.y, b.x - a.x + t * 2, t), white);
            GUI.DrawTexture(new Rect(a.x - t, a.y, t, b.y - a.y), white);
            GUI.DrawTexture(new Rect(b.x, a.y, t, b.y - a.y), white);
            const float hs = 10f;
            foreach (var c in new[] { a, b, new Vector2(a.x, b.y), new Vector2(b.x, a.y),
                         new Vector2((a.x + b.x) / 2f, a.y), new Vector2((a.x + b.x) / 2f, b.y),
                         new Vector2(a.x, (a.y + b.y) / 2f), new Vector2(b.x, (a.y + b.y) / 2f) })
                GUI.DrawTexture(new Rect(c.x - hs / 2f, c.y - hs / 2f, hs, hs), white);
            // 三分割の線
            GUI.color = new Color(1f, 1f, 1f, 0.35f);
            for (int i = 1; i < 3; i++)
            {
                float x = Mathf.Lerp(a.x, b.x, i / 3f), y = Mathf.Lerp(a.y, b.y, i / 3f);
                GUI.DrawTexture(new Rect(x, a.y, 1f, b.y - a.y), white);
                GUI.DrawTexture(new Rect(a.x, y, b.x - a.x, 1f), white);
            }
            GUI.color = old;
        }
    }
}
