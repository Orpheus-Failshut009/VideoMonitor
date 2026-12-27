using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Video;

namespace VideoMonitor
{
    /// <summary>
    /// ファイルを選ぶ画面で、マウスを乗せたファイルのサムネイルを作る。
    ///  - 画像（jpg / png / gif）… 読み込んで縮小（GIF は最初のコマ）
    ///  - 動画 … Windows のエクスプローラーと同じサムネイル（取り出せないときは動画の少し先のコマ）
    /// 作ったサムネイルは最近のものだけ覚えておく。
    /// </summary>
    public class Thumbnails : MonoBehaviour
    {
        private const int Size = 320;
        private const int CacheMax = 80;

        private static Thumbnails instance;

        private class Entry { public Texture2D Tex; public bool Failed; public string Info; public float Used; }
        private readonly Dictionary<string, Entry> cache = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<string> queue = new LinkedList<string>();
        private bool working;
        private VideoPlayer vp;

        private void Awake() => instance = this;

        /// <summary>サムネイル（まだなら作り始めて null）。failed = 作れなかった</summary>
        internal static Texture2D Get(string path, out bool failed, out string info)
        {
            failed = false; info = null;
            if (instance == null || string.IsNullOrEmpty(path)) return null;
            if (instance.cache.TryGetValue(path, out var e))
            {
                e.Used = Time.unscaledTime;
                failed = e.Failed; info = e.Info;
                return e.Tex;
            }
            // 新しく乗せたものを先に作る
            instance.queue.Remove(path);
            instance.queue.AddFirst(path);
            while (instance.queue.Count > 4) instance.queue.RemoveLast();
            return null;
        }

        private void Update()
        {
            if (working || queue.Count == 0) return;
            string path = queue.First.Value;
            queue.RemoveFirst();
            if (cache.ContainsKey(path)) return;
            StartCoroutine(Make(path));
        }

        private IEnumerator Make(string path)
        {
            working = true;
            var e = new Entry { Used = Time.unscaledTime };
            bool isImage = PhotoFrame.IsImage(path);
            Texture2D tex = null;
            string info = null;
            if (isImage)
            {
                var task = Task.Run(() =>
                {
                    var bytes = File.ReadAllBytes(path);
                    return Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase)
                        ? (object)GifImage.Decode(bytes, maxFrameCount: 1) : bytes;
                });
                while (!task.IsCompleted) yield return null;
                if (!task.IsFaulted)
                {
                    try
                    {
                        Texture2D full;
                        if (task.Result is GifImage g)
                        {
                            full = new Texture2D(g.Width, g.Height, TextureFormat.RGBA32, false);
                            full.LoadRawTextureData(g.Frames[0]);
                            full.Apply(false);
                        }
                        else
                        {
                            full = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                            if (!ImageConversion.LoadImage(full, (byte[])task.Result, false)) { Destroy(full); full = null; }
                        }
                        if (full != null)
                        {
                            info = $"{full.width} × {full.height}";
                            tex = Shrink(full, full.width, full.height);
                            Destroy(full);
                        }
                    }
                    catch (Exception ex) { Plugin.Log.LogWarning("thumbnail failed: " + ex.Message); }
                }
            }
            else
            {
                // 動画：Windows のエクスプローラーと同じサムネイルを使う
                int w = 0, h = 0;
                var task = Task.Run(() => ShellThumbnail.Get(path, Size, out w, out h));
                while (!task.IsCompleted) yield return null;
                byte[] px = task.IsFaulted ? null : task.Result;
                if (px != null && w > 0 && h > 0)
                {
                    try
                    {
                        tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                        tex.LoadRawTextureData(px);
                        tex.Apply(false, true);
                    }
                    catch { if (tex != null) Destroy(tex); tex = null; }
                }
                else
                {
                    // 取り出せなかったとき（Windows 以外など）は、動画の少し先のコマを使う
                    Texture2D t = null;
                    yield return VideoFrame(path, r => t = r, s2 => { });
                    tex = t;
                }
                try { info = $"{new FileInfo(path).Length / 1048576.0:0.0} MB"; } catch { }
            }
            e.Tex = tex;
            e.Failed = tex == null;
            e.Info = info;
            cache[path] = e;
            Trim();
            working = false;
        }

        /// <summary>縮小してサムネイル用の小さな画像にする</summary>
        private static Texture2D Shrink(Texture src, int w, int h)
        {
            float s = Mathf.Min(1f, (float)Size / Mathf.Max(w, h));
            int tw = Mathf.Max(1, Mathf.RoundToInt(w * s)), th = Mathf.Max(1, Mathf.RoundToInt(h * s));
            var rt = RenderTexture.GetTemporary(tw, th, 0, RenderTextureFormat.ARGB32);
            var prev = RenderTexture.active;
            Graphics.Blit(src, rt);
            RenderTexture.active = rt;
            var t = new Texture2D(tw, th, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(0, 0, tw, th), 0, 0);
            t.Apply(false, true);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            return t;
        }

        private IEnumerator VideoFrame(string path, Action<Texture2D> done, Action<string> setInfo)
        {
            if (vp == null)
            {
                var go = new GameObject("VideoMonitorThumbPlayer");
                go.transform.SetParent(transform, false);
                vp = go.AddComponent<VideoPlayer>();
                vp.playOnAwake = false;
                vp.renderMode = VideoRenderMode.APIOnly;
                vp.audioOutputMode = VideoAudioOutputMode.None;
                vp.skipOnDrop = true;
                vp.isLooping = false;
            }
            bool error = false, ready = false;
            VideoPlayer.ErrorEventHandler onError = (p, m) => error = true;
            VideoPlayer.FrameReadyEventHandler onFrame = (p, f) => ready = true;
            vp.errorReceived += onError;
            vp.frameReady += onFrame;
            try
            {
                vp.source = VideoSource.Url;
                vp.url = path;
                vp.Prepare();
                float t = 0f;
                while (!vp.isPrepared && !error && t < 6f) { t += Time.unscaledDeltaTime; yield return null; }
                if (!vp.isPrepared || error) { done(null); yield break; }

                double len = vp.length;
                if (len > 0) setInfo($"{(int)vp.width} × {(int)vp.height}　{(int)(len / 60)}:{(int)(len % 60):00}");
                // 真っ黒な最初のコマを避けて、少し先（長さの1割、最大10秒）を使う
                long frame = (long)Math.Min(vp.frameCount / 10, vp.frameRate * 10);
                vp.sendFrameReadyEvents = true;
                vp.frame = Math.Max(0, frame);
                vp.Play();
                t = 0f;
                while (!ready && !error && t < 5f) { t += Time.unscaledDeltaTime; yield return null; }
                vp.Pause();
                if (!ready || vp.texture == null) { done(null); yield break; }
                done(Shrink(vp.texture, vp.texture.width, vp.texture.height));
            }
            finally
            {
                vp.errorReceived -= onError;
                vp.frameReady -= onFrame;
                vp.sendFrameReadyEvents = false;
                vp.Stop();
            }
        }

        private void Trim()
        {
            if (cache.Count <= CacheMax) return;
            var list = new List<KeyValuePair<string, Entry>>(cache);
            list.Sort((a, b) => a.Value.Used.CompareTo(b.Value.Used));
            for (int i = 0; i < list.Count - CacheMax; i++)
            {
                if (list[i].Value.Tex != null) Destroy(list[i].Value.Tex);
                cache.Remove(list[i].Key);
            }
        }

        // ---------- 選ぶ画面に出すプレビュー欄 ----------

        private static GUIStyle labelStyle;

        /// <summary>プレビュー欄を描く（ファイル一覧の右側）。path はマウスを乗せているファイル</summary>
        internal static void DrawPanel(string path, float width)
        {
            if (labelStyle == null) labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true, alignment = TextAnchor.UpperCenter };
            GUILayout.BeginVertical(GUILayout.Width(width));
            var r = GUILayoutUtility.GetRect(width, width * 0.75f, GUILayout.Width(width), GUILayout.Height(width * 0.75f));
            GUI.Box(r, GUIContent.none);
            string text = L.T("ファイルにマウスを乗せると\nここにサムネイルが出ます", "Hover over a file\nto see its thumbnail here");
            string info = null;
            if (!string.IsNullOrEmpty(path))
            {
                var tex = Get(path, out bool failed, out info);
                if (tex != null)
                {
                    var inner = new Rect(r.x + 4, r.y + 4, r.width - 8, r.height - 8);
                    GUI.DrawTexture(inner, tex, ScaleMode.ScaleToFit, true);
                    text = null;
                }
                else text = failed ? L.T("サムネイルを作れませんでした", "Could not create a thumbnail") : L.T("読み込み中…", "Loading...");
            }
            if (text != null) GUI.Label(new Rect(r.x + 8, r.y + r.height / 2f - 24, r.width - 16, 60), text, labelStyle);
            if (!string.IsNullOrEmpty(path)) GUILayout.Label(Path.GetFileName(path), labelStyle);
            if (!string.IsNullOrEmpty(info)) GUILayout.Label(info, labelStyle);
            GUILayout.FlexibleSpace();
            GUILayout.EndVertical();
        }

        /// <summary>直前に描いたボタンにマウスが乗っていれば true（描画のときだけ判定）</summary>
        internal static bool Hovered()
        {
            var ev = Event.current;
            return ev.type == EventType.Repaint && GUILayoutUtility.GetLastRect().Contains(ev.mousePosition);
        }
    }
}
