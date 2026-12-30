using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace VideoMonitor
{
    /// <summary>シークバーの共通処理（時間の表示）</summary>
    internal static class SeekBar
    {
        /// <summary>秒を「1:23」「1:02:03」の形にする</summary>
        internal static string Format(float sec)
        {
            int s = Mathf.Max(0, Mathf.FloorToInt(sec));
            return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
        }

        /// <summary>「1:23 / 4:56」。生放送は LIVE、長さが分からないときは --:--</summary>
        internal static string Label(VideoScreen p, float pos)
        {
            if (p == null) return "--:-- / --:--";
            if (p.IsLive) return "LIVE";
            float d = p.SeekDuration;
            return d > 0f ? Format(pos) + " / " + Format(d) : "--:-- / --:--";
        }

        // ---------- ウォークマンの画面（IMGUI）用 ----------
        private static bool imDragging;
        private static float imDragValue;
        private static VideoScreen imTarget;   // ドラッグ中の機器（ウォークマンとリモコンで別の機器を触ったら取り消す）

        /// <summary>
        /// IMGUI のシークバーを1行描く（ウォークマン・リモコン・プレイリスト画面）。
        /// ドラッグ中はつまみだけ動かし、離したところへ飛ぶ。
        /// Unity 標準のスライダーはつまみが小さく、つかみにくかったので、バーのどこを押しても
        /// その位置から動かせるよう、マウスの処理を自分で行う。
        /// </summary>
        internal static void DrawIMGUI(VideoScreen p, GUIStyle labelStyle)
        {
            float dur = p != null ? p.SeekDuration : 0f;
            bool can = p != null && p.CanSeek;
            if (!can || p != imTarget) imDragging = false;
            imTarget = p;
            float pos = imDragging ? imDragValue : (p != null ? p.SeekPosition : 0f);

            GUILayout.BeginHorizontal();
            Rect r = GUILayoutUtility.GetRect(100f, 10000f, 30f, 30f, GUILayout.ExpandWidth(true));
            int id = GUIUtility.GetControlID(FocusType.Passive);
            var e = Event.current;
            float At(Vector2 m) => Mathf.Clamp01((m.x - r.x) / Mathf.Max(1f, r.width)) * dur;
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (can && e.button == 0 && r.Contains(e.mousePosition))
                    {
                        GUIUtility.hotControl = id;   // 離すまでこのバーがマウスを受け取る
                        imDragging = true;
                        imDragValue = At(e.mousePosition);
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id) { imDragValue = At(e.mousePosition); e.Use(); }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        if (imDragging)
                        {
                            imDragging = false;
                            imDragValue = At(e.mousePosition);
                            p?.SeekTo(imDragValue);
                        }
                        e.Use();
                    }
                    break;
                case EventType.Repaint:
                    float frac = dur > 0f ? Mathf.Clamp01(pos / dur) : 0f;
                    var track = new Rect(r.x, r.y + r.height * 0.35f, r.width, r.height * 0.3f);
                    var old = GUI.color;
                    GUI.color = new Color(0.3f, 0.3f, 0.3f, 1f);
                    GUI.DrawTexture(track, Texture2D.whiteTexture);
                    GUI.color = can ? new Color(0.30f, 0.75f, 1f, 1f) : new Color(0.5f, 0.5f, 0.5f, 1f);
                    GUI.DrawTexture(new Rect(track.x, track.y, track.width * frac, track.height), Texture2D.whiteTexture);
                    if (can)
                    {
                        GUI.color = Color.white;
                        GUI.DrawTexture(new Rect(track.x + track.width * frac - 4f, r.y + 2f, 8f, r.height - 4f), Texture2D.whiteTexture);
                    }
                    GUI.color = old;
                    break;
            }
            GUILayout.Label(Label(p, pos), labelStyle, GUILayout.Width(150));
            GUILayout.EndHorizontal();
        }
    }

    /// <summary>
    /// モニター・音楽機器を調べたときのメニュー（ゲームの uGUI のボタン）の下に出すシークバー。
    /// ゲームの UI と同じ uGUI で作るので、バーを触ってもゲームの画面（プレイヤーの移動など）にクリックが行かない。
    /// ドラッグ中はつまみと時間の表示だけ動かし、指を離したところへ飛ぶ。
    /// </summary>
    internal class SeekBarUI : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler
    {
        private static SeekBarUI inst;
        private UIManager ui;
        private RectTransform root, track, fill, handle;
        private Image fillImg;
        private TextMeshProUGUI label;
        private CanvasGroup group;
        private bool dragging;
        private float dragFrac;

        internal static void Show(UIManager ui)
        {
            try
            {
                if (inst == null) inst = Build(ui);
                if (inst != null && !inst.gameObject.activeSelf) inst.gameObject.SetActive(true);
            }
            catch (Exception e) { Plugin.Log.LogWarning("seek bar: " + e.Message); }
        }

        internal static void Hide()
        {
            if (inst != null && inst.gameObject.activeSelf)
            {
                inst.dragging = false;
                inst.gameObject.SetActive(false);
            }
        }

        private static SeekBarUI Build(UIManager ui)
        {
            if (ui.propActionText == null || ui.propActionText.Length == 0) return null;
            var first = ui.propActionText[0];
            // ボタンが並んでいる入れ物の中に置く（ボタンと同じ大きさの基準・同じ表示順になる）
            var container = first.transform.parent.parent as RectTransform;
            if (container == null) return null;

            var go = new GameObject("VideoMonitorSeekBar", typeof(RectTransform));
            go.transform.SetParent(container, false);
            go.AddComponent<LayoutElement>().ignoreLayout = true; // ボタンの並びには入れない
            var group = go.AddComponent<CanvasGroup>();   // 一時的に隠す（プレイリスト画面などの間）ため
            var bg = go.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.75f);
            bg.raycastTarget = true; // バーの上のクリックを受け止める

            var bar = go.AddComponent<SeekBarUI>();
            bar.ui = ui;
            bar.group = group;
            bar.root = (RectTransform)go.transform;
            bar.root.anchorMin = bar.root.anchorMax = new Vector2(0.5f, 0.5f);
            bar.root.pivot = new Vector2(0.5f, 1f);

            // 時間の表示（上半分）
            var lt = NewChild("Time", bar.root, new Vector2(0f, 0.45f), new Vector2(1f, 1f), new Vector2(4f, 0f), new Vector2(-4f, 0f));
            bar.label = lt.gameObject.AddComponent<TextMeshProUGUI>();
            bar.label.font = first.font;
            bar.label.fontSize = first.fontSize * 0.85f;
            bar.label.enableWordWrapping = false;
            bar.label.alignment = TextAlignmentOptions.Center;
            bar.label.color = Color.white;
            bar.label.raycastTarget = false;
            bar.label.text = "--:-- / --:--";

            // バー（下半分）
            bar.track = NewChild("Track", bar.root, new Vector2(0.06f, 0.18f), new Vector2(0.94f, 0.4f), Vector2.zero, Vector2.zero);
            var ti = bar.track.gameObject.AddComponent<Image>();
            ti.color = new Color(0.35f, 0.35f, 0.35f, 1f);
            ti.raycastTarget = false;

            bar.fill = NewChild("Fill", bar.track, Vector2.zero, new Vector2(0f, 1f), Vector2.zero, Vector2.zero);
            bar.fillImg = bar.fill.gameObject.AddComponent<Image>();
            bar.fillImg.color = new Color(0.30f, 0.75f, 1f, 1f);
            bar.fillImg.raycastTarget = false;

            bar.handle = NewChild("Handle", bar.track, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, Vector2.zero);
            bar.handle.sizeDelta = new Vector2(6f, 0f);   // 高さは PlaceBelowButtons で合わせる
            var hi = bar.handle.gameObject.AddComponent<Image>();
            hi.color = Color.white;
            hi.raycastTarget = false;

            Plugin.Log.LogInfo($"seek bar: created under '{container.name}'");
            return bar;
        }

        private static RectTransform NewChild(string name, Transform parent, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = oMin;
            rt.offsetMax = oMax;
            return rt;
        }

        private void Update()
        {
            var p = Patches.OpenScreen;
            if (p == null || ui == null || ui.propActProgress != Plugin.PANEL_STATE) { Hide(); return; }
            // プレイリスト・ファイル選択の画面を開いている間は隠す（その画面にシークバーがあるのと、上から触れてしまうため）
            bool covered = PlaylistWindow.IsOpen || FilePicker.IsOpen;
            group.alpha = covered ? 0f : 1f;
            group.blocksRaycasts = !covered;
            if (covered) { dragging = false; return; }
            PlaceBelowButtons();

            float dur = p.SeekDuration;
            bool can = p.CanSeek;
            if (!can) dragging = false;
            float pos = dragging ? dragFrac * dur : p.SeekPosition;
            float frac = dur > 0f ? Mathf.Clamp01(pos / dur) : 0f;

            fill.anchorMax = new Vector2(frac, 1f);
            handle.anchorMin = handle.anchorMax = new Vector2(frac, 0.5f);
            handle.gameObject.SetActive(can);
            fillImg.color = can ? new Color(0.30f, 0.75f, 1f, 1f) : new Color(0.5f, 0.5f, 0.5f, 1f);
            label.text = SeekBar.Label(p, pos);
        }

        /// <summary>見えているボタンのいちばん下に、ボタンの幅に合わせて置く（ボタンの数が変わっても付いていく）</summary>
        private void PlaceBelowButtons()
        {
            var parent = root.parent as RectTransform;
            float minY = float.MaxValue, minX = float.MaxValue, maxX = float.MinValue, btnH = 0f;
            var corners = new Vector3[4];
            foreach (var t in ui.propActionText)
            {
                if (t == null) continue;
                var b = t.transform.parent as RectTransform;
                if (b == null || !b.gameObject.activeInHierarchy || b.parent != parent) continue;
                b.GetWorldCorners(corners);
                if (btnH <= 0f) btnH = Mathf.Abs(parent.InverseTransformPoint(corners[1]).y - parent.InverseTransformPoint(corners[0]).y);
                for (int i = 0; i < 4; i++)
                {
                    var lp = parent.InverseTransformPoint(corners[i]);
                    minY = Mathf.Min(minY, lp.y);
                    minX = Mathf.Min(minX, lp.x);
                    maxX = Mathf.Max(maxX, lp.x);
                }
            }
            if (minY == float.MaxValue) return;
            // 横はボタンの3倍、縦はボタンの2倍
            float h = btnH > 0f ? btnH * 2f : 60f;
            root.sizeDelta = new Vector2((maxX - minX) * 3f, h);
            root.localPosition = new Vector3((minX + maxX) / 2f, minY - h * 0.1f, 0f);
            handle.sizeDelta = new Vector2(Mathf.Max(4f, h * 0.12f), h * 0.32f);
            root.SetAsLastSibling(); // ボタンより手前に描く
        }

        private float FracAt(PointerEventData e)
        {
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(track, e.position, e.pressEventCamera, out var lp)) return dragFrac;
            var r = track.rect;
            return r.width > 0f ? Mathf.Clamp01((lp.x - r.xMin) / r.width) : 0f;
        }

        public void OnPointerDown(PointerEventData e)
        {
            var p = Patches.OpenScreen;
            if (p == null || !p.CanSeek || group.alpha <= 0f) return;
            dragging = true;
            dragFrac = FracAt(e);
        }

        public void OnDrag(PointerEventData e)
        {
            if (dragging) dragFrac = FracAt(e);
        }

        public void OnPointerUp(PointerEventData e)
        {
            if (!dragging) return;
            dragging = false;
            var p = Patches.OpenScreen;
            if (p != null && p.CanSeek) p.SeekTo(dragFrac * p.SeekDuration);
        }
    }
}
