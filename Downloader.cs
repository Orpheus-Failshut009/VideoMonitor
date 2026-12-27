using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace VideoMonitor
{
    /// <summary>
    /// 動画ファイルの直リンクを、手元に1回だけダウンロードする。
    ///  - 全体で同時に1本だけ（順番待ち）
    ///  - 同じURLを複数のモニターが要求しても、ダウンロードは1回にまとめる
    ///  - サイトに「アクセスが多すぎる」(429/503) と言われたら、そのサイトには10分間取りに行かない
    ///  - 自動での再試行はしない
    ///  - サイトに断られた(401/403/404など)・動画ではなくWebページだった場合は、そこで終わり
    ///    （直接再生や変換で取りに行き直さない＝1回の入力につきアクセスは最大1回）
    /// </summary>
    internal class Downloader : MonoBehaviour
    {
        internal enum Result { Ok, Failed, Blocked, Refused, NotVideo }

        private class Task
        {
            public string Url, Local;
            public readonly List<Action<Result, string>> Callbacks = new List<Action<Result, string>>();
        }

        private static Downloader instance;
        private static readonly Dictionary<string, Task> tasks = new Dictionary<string, Task>();
        private static readonly Queue<Task> queue = new Queue<Task>();
        private static readonly Dictionary<string, float> hostBlockedUntil = new Dictionary<string, float>();
        private static Task active;
        private const float BackoffSeconds = 600f;

        private void Awake() => instance = this;

        internal static bool IsBusy(string url) => url != null && tasks.ContainsKey(url);

        /// <summary>
        /// ダウンロード済みならすぐ、そうでなければ完了時に callback(結果, 手元のパス or エラー) を呼ぶ。
        /// </summary>
        internal static void Request(string url, Action<Result, string> callback)
        {
            // 以前のバージョンでURLから変換済みのものがあればそれを使う
            string oldConv = Converter.CachedPath(url);
            if (oldConv != null && File.Exists(oldConv)) { callback(Result.Ok, oldConv); return; }

            string local = LocalPath(url);
            if (File.Exists(local)) { callback(Result.Ok, local); return; }

            string host = Host(url);
            if (hostBlockedUntil.TryGetValue(host, out float until) && Time.unscaledTime < until)
            {
                int min = Mathf.CeilToInt((until - Time.unscaledTime) / 60f);
                callback(Result.Blocked, L.T($"{host} から混雑の応答があったため、あと約{min}分は取りに行きません", $"{host} reported it is busy, so it will not be accessed for about {min} more minutes"));
                return;
            }

            if (tasks.TryGetValue(url, out var t))
            {
                t.Callbacks.Add(callback);
                Plugin.Message(L.T("同じ動画をダウンロード中です。終わり次第再生します", "This video is already downloading. It will play when finished"));
                return;
            }
            t = new Task { Url = url, Local = local };
            t.Callbacks.Add(callback);
            tasks[url] = t;
            queue.Enqueue(t);
            if (active != null) Plugin.Message(L.T($"ダウンロードの順番待ちです（{queue.Count}件待ち）", $"Waiting to download ({queue.Count} in queue)"));
            if (active == null && instance != null) instance.StartCoroutine(instance.Run());
        }

        internal static string LocalPath(string url)
        {
            string path = url;
            int q = path.IndexOfAny(new[] { '?', '#' });
            if (q >= 0) path = path.Substring(0, q);
            string file = "";
            try { file = Path.GetFileName(Uri.UnescapeDataString(path)); } catch { }
            string ext = "";
            try { ext = Path.GetExtension(file).ToLowerInvariant(); } catch { }
            if (ext.Length < 2 || ext.Length > 6) ext = ".mp4";
            string name = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrEmpty(name)) name = "video";
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            if (name.Length > 40) name = name.Substring(0, 40);

            string hash;
            using (var md5 = MD5.Create())
            {
                var b = md5.ComputeHash(Encoding.UTF8.GetBytes(url));
                var sb = new StringBuilder();
                for (int i = 0; i < 6; i++) sb.Append(b[i].ToString("x2"));
                hash = sb.ToString();
            }
            return Path.Combine(Plugin.CacheFolder, "dl_" + name + "_" + hash + ext);
        }

        /// <summary>Content-Type から、動画ファイルらしいかどうか</summary>
        private static bool LooksLikeVideo(string contentType, string url)
        {
            string ct = contentType.ToLowerInvariant();
            if (ct.StartsWith("video/") || ct.StartsWith("audio/")) return true;
            if (ct.StartsWith("text/") || ct.Contains("html") || ct.Contains("json")
                || ct.Contains("xml") || ct.Contains("javascript") || ct.StartsWith("image/")) return false;
            // application/octet-stream など、どちらとも言えないときは拡張子で判断
            string ext = "";
            try
            {
                string path = url;
                int q = path.IndexOfAny(new[] { '?', '#' });
                if (q >= 0) path = path.Substring(0, q);
                ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            }
            catch { }
            foreach (var e in Plugin.Extensions.Value.Split(','))
                if (e.Trim().TrimStart('.').ToLowerInvariant() == ext && ext.Length > 0) return true;
            return false;
        }

        private static string Host(string url)
        {
            try { return new Uri(url).Host.ToLowerInvariant(); } catch { return url; }
        }

        private IEnumerator Run()
        {
            while (queue.Count > 0)
            {
                active = queue.Dequeue();
                yield return DownloadOne(active);
                tasks.Remove(active.Url);
                active = null;
            }
        }

        private IEnumerator DownloadOne(Task t)
        {
            Directory.CreateDirectory(Plugin.CacheFolder);
            string part = t.Local + ".part";
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            Plugin.Log.LogInfo($"Downloading direct link once: {t.Url} -> {t.Local}");
            Plugin.Message(L.T("動画をダウンロード中…（初回のみ）", "Downloading video... (first time only)"));

            Result result;
            string info;
            using (var req = UnityWebRequest.Get(t.Url))
            {
                req.downloadHandler = new DownloadHandlerFile(part) { removeFileOnAbort = true };
                var op = req.SendWebRequest();
                float msgTimer = 3f;
                bool notVideo = false;
                string contentType = null;
                while (!op.isDone)
                {
                    // 中身の種類が分かった時点で、動画でなければすぐやめる
                    // （エラー応答のページは種類を見ずに、下のHTTPコードで判断する）
                    if (contentType == null && (req.responseCode == 200 || req.responseCode == 206))
                    {
                        string ct = req.GetResponseHeader("Content-Type");
                        if (!string.IsNullOrEmpty(ct))
                        {
                            contentType = ct;
                            if (!LooksLikeVideo(ct, t.Url))
                            {
                                notVideo = true;
                                req.Abort();
                                break;
                            }
                        }
                    }
                    msgTimer -= Time.unscaledDeltaTime;
                    if (msgTimer <= 0f)
                    {
                        msgTimer = 3f;
                        float mb = req.downloadedBytes / (1024f * 1024f);
                        string pct = req.downloadProgress > 0f && req.downloadProgress < 1f
                            ? $" {Mathf.RoundToInt(req.downloadProgress * 100)}%" : "";
                        Plugin.Message(L.T($"動画をダウンロード中…{pct} ({mb:0.0}MB)", $"Downloading video... {pct} ({mb:0.0}MB)"));
                    }
                    yield return null;
                }

                long code = req.responseCode;
                if (!notVideo && contentType == null && req.result == UnityWebRequest.Result.Success
                    && (code == 200 || code == 206))
                {
                    // ヘッダーを見る前に終わった小さなファイル
                    string ct = req.GetResponseHeader("Content-Type");
                    if (!string.IsNullOrEmpty(ct) && !LooksLikeVideo(ct, t.Url)) notVideo = true;
                }
                if (notVideo)
                {
                    result = Result.NotVideo;
                    info = L.T("動画ファイルのURLではありません（Webページなど）", "This URL is not a video file (it may be a web page)");
                    Plugin.Log.LogInfo($"Not a video file: {t.Url} (Content-Type: {contentType})");
                }
                else if (code == 401 || code == 403 || code == 404 || code == 410 || code == 451)
                {
                    result = Result.Refused;
                    info = L.T($"サイトに取得を断られました（HTTP {code}）", $"The site refused the download (HTTP {code})");
                }
                else if (code == 429 || code == 503)
                {
                    string host = Host(t.Url);
                    hostBlockedUntil[host] = Time.unscaledTime + BackoffSeconds;
                    result = Result.Blocked;
                    info = L.T($"{host} が混雑しているため（HTTP {code}）、10分間は取りに行きません", $"{host} is busy (HTTP {code}), so it will not be accessed for 10 minutes");
                    Plugin.Log.LogWarning($"Host {host} answered {code}; backing off for {BackoffSeconds}s");
                }
                else if (req.result == UnityWebRequest.Result.Success)
                {
                    result = Result.Ok;
                    info = t.Local;
                    try
                    {
                        if (File.Exists(t.Local)) File.Delete(t.Local);
                        File.Move(part, t.Local);
                        if (new FileInfo(t.Local).Length == 0) { result = Result.Failed; info = "empty file"; }
                    }
                    catch (Exception e) { result = Result.Failed; info = e.Message; }
                }
                else
                {
                    result = Result.Failed;
                    info = $"{req.error} (HTTP {code})";
                }
            }
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            Plugin.Log.LogInfo($"Download {result}: {info}");

            foreach (var cb in t.Callbacks)
            {
                try { cb(result, info); }
                catch (Exception e) { Plugin.Log.LogWarning("download callback failed: " + e.Message); }
            }
        }
    }
}
