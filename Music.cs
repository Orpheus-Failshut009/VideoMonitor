using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Video;

namespace VideoMonitor
{
    // =====================================================================
    //  音楽機器（DJブース・ミニコンポ）用：ローカルの曲を音だけで再生する
    //   - mp3 / ogg / wav … そのまま AudioClip として読み込む
    //   - mp4 / m4a / webm など … VideoPlayer で音だけ再生（だめなら ffmpeg で ogg に変換）
    //   - それ以外（flac / opus / wma / mkv …）… ffmpeg で ogg に変換してから再生（初回のみ）
    // =====================================================================
    internal class AudioSession : Session
    {
        private static readonly HashSet<string> ClipExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".mp3", ".ogg", ".oga", ".wav" };
        private static readonly HashSet<string> PlayerExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".mp4", ".m4a", ".m4v", ".mov", ".webm", ".aac" };

        private readonly string source;
        private GameObject host;
        private AudioSource src;
        private VideoPlayer vp;
        private RenderTexture rt;
        private UnityWebRequest req;
        private AudioClip clip;
        private Converter.Job job;
        private float jobMsgTimer;
        private bool triedConvert;
        private bool paused;          // 一時停止中（ユーザー or 自動）
        private bool wasPlaying;
        private float loadStarted = -1f;

        internal AudioSession(string key, string source)
        {
            Key = key;
            this.source = source;
        }

        internal override Category Kind => Category.Local;
        internal override Texture Texture => null;
        internal override bool Flip => false;
        internal override bool HasFrame => false;
        internal override bool IsPlaying =>
            (vp != null && vp.isPlaying) || (vp == null && src != null && src.isPlaying);
        internal override string BusyText => job != null ? L.T($"変換中です {job.Percent}%", $"Converting {job.Percent}%") : null;
        internal override string Title => Path.GetFileNameWithoutExtension(source);

        // シークバー：AudioClip は AudioSource.time、mp4 などは VideoPlayer.time で位置を読み書きする
        internal override float Position =>
            vp != null ? (vp.isPrepared ? (float)vp.time : 0f) : (src != null && src.clip != null ? src.time : 0f);
        internal override float Duration =>
            vp != null ? (vp.isPrepared ? (float)vp.length : 0f) : (clip != null ? clip.length : 0f);
        internal override bool CanSeek => job == null && Duration > 0.5f && (vp == null || vp.canSetTime);
        internal override void Seek(float sec)
        {
            if (!CanSeek) return;
            sec = Mathf.Clamp(sec, 0f, Duration - 0.2f);
            if (vp != null) vp.time = sec;
            else if (src != null && src.clip != null) src.time = sec;
        }

        internal override void Start()
        {
            host = new GameObject("VideoMonitorAudio");
            UnityEngine.Object.DontDestroyOnLoad(host);
            src = host.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = false;
            src.spatialBlend = 0f; // 距離による音量は自前で計算する
            src.volume = 0f;

            string ext = SafeExt(source);
            string cached = Converter.CachedPath(source, audio: true);
            if (cached != null && File.Exists(cached)) { triedConvert = true; LoadClip(cached); }
            else if (ClipExt.Contains(ext)) LoadClip(source);
            else if (PlayerExt.Contains(ext)) StartVideoPlayer(source);
            else StartConvert();
        }

        private static string SafeExt(string p)
        {
            try { return Path.GetExtension(p) ?? ""; } catch { return ""; }
        }

        private static AudioType TypeOf(string path)
        {
            switch (SafeExt(path).ToLowerInvariant())
            {
                case ".mp3": return AudioType.MPEG;
                case ".wav": return AudioType.WAV;
                default: return AudioType.OGGVORBIS;
            }
        }

        // ---------- AudioClip で再生 ----------
        private void LoadClip(string path)
        {
            DisposeVideoPlayer();
            string uri;
            try { uri = new Uri(Path.GetFullPath(path)).AbsoluteUri; }
            catch { uri = "file:///" + path.Replace('\\', '/'); }
            req = UnityWebRequestMultimedia.GetAudioClip(uri, TypeOf(path));
            var dh = req.downloadHandler as DownloadHandlerAudioClip;
            if (dh != null) dh.compressed = true; // 長い曲でもメモリを食わないように
            req.SendWebRequest();
            loadStarted = Time.unscaledTime;
        }

        private void OnClipLoaded()
        {
            var r = req;
            req = null;
            loadStarted = -1f;
            AudioClip c = null;
            string err = null;
            try
            {
                if (r.result == UnityWebRequest.Result.Success) c = DownloadHandlerAudioClip.GetContent(r);
                else err = r.error;
            }
            catch (Exception e) { err = e.Message; }
            r.Dispose();
            if (c == null || c.length <= 0f)
            {
                if (c != null) UnityEngine.Object.Destroy(c);
                Plugin.Log.LogWarning($"[{Key}] audio load failed: {err ?? "empty clip"}");
                if (!TryConvertFallback("load failed")) Fail(L.T("この曲は読み込めませんでした", "Could not load this song"));
                return;
            }
            clip = c;
            src.clip = clip;
            Plugin.Log.LogInfo($"[{Key}] audio ready: {clip.length:0.0}s");
            if (!AutoPaused && !paused) src.Play();
        }

        // ---------- VideoPlayer で音だけ再生 ----------
        private void StartVideoPlayer(string path)
        {
            if (rt == null) { rt = new RenderTexture(16, 16, 0); rt.Create(); }
            vp = host.AddComponent<VideoPlayer>();
            vp.playOnAwake = false;
            vp.source = VideoSource.Url;
            vp.renderMode = VideoRenderMode.RenderTexture;
            vp.targetTexture = rt;
            vp.isLooping = false;
            vp.audioOutputMode = VideoAudioOutputMode.AudioSource;
            vp.controlledAudioTrackCount = 1;
            vp.EnableAudioTrack(0, true);
            vp.SetTargetAudioSource(0, src);
            vp.prepareCompleted += OnPrepared;
            vp.errorReceived += OnVideoError;
            vp.loopPointReached += OnVideoEnd;
            vp.url = path;
            vp.Prepare();
            loadStarted = Time.unscaledTime;
        }

        private void OnPrepared(VideoPlayer p)
        {
            loadStarted = -1f;
            Plugin.Log.LogInfo($"[{Key}] prepared: {p.length:0.0}s, audio tracks {p.audioTrackCount}");
            if (p.audioTrackCount == 0)
            {
                if (!TryConvertFallback("no audio track")) Fail(L.T("この曲は再生できませんでした（音声がありません）", "Could not play this song (no audio)"));
                return;
            }
            if (!AutoPaused && !paused) p.Play();
        }

        private void OnVideoError(VideoPlayer p, string message)
        {
            loadStarted = -1f;
            Plugin.Log.LogWarning($"[{Key}] player error: {message}");
            if (!TryConvertFallback("error")) Fail(L.T("この曲は再生できませんでした", "Could not play this song"));
        }

        private void OnVideoEnd(VideoPlayer p)
        {
            Plugin.Log.LogInfo($"[{Key}] finished");
            Ended = true;
        }

        private void DisposeVideoPlayer()
        {
            if (vp == null) return;
            try { vp.Stop(); } catch { }
            UnityEngine.Object.Destroy(vp);
            vp = null;
        }

        // ---------- 変換 ----------
        private bool TryConvertFallback(string reason)
        {
            if (triedConvert) return false;
            Plugin.Log.LogInfo($"[{Key}] direct playback failed ({reason}), trying conversion");
            return StartConvert();
        }

        private bool StartConvert()
        {
            triedConvert = true;
            DisposeVideoPlayer();
            string ffmpeg = Converter.FindFfmpeg();
            if (ffmpeg == null)
            {
                Plugin.Log.LogWarning("ffmpeg not found; cannot convert " + source);
                Fail(L.T("この形式は変換が必要です。ffmpeg を入れてください（README 参照）", "This format needs conversion. Please install ffmpeg (see README)"));
                return true; // 失敗として処理済み
            }
            job = Converter.Start(ffmpeg, source, audio: true);
            jobMsgTimer = 0f;
            Plugin.Message(L.T("再生できる形式に変換しています…（初回のみ）", "Converting to a playable format... (first time only)"));
            return true;
        }

        private void Fail(string message)
        {
            if (Failed) return;
            Failed = true;
            Plugin.Log.LogWarning($"[{Key}] failed: {message}");
            if (Subscribers.Count > 0 && Subscribers[0] != null && !Subscribers[0].InPlaylist) Plugin.Message(message);
        }

        // ---------- 共通 ----------
        protected override void PauseCore()
        {
            paused = true;
            if (vp != null) { if (vp.isPlaying) vp.Pause(); }
            else if (src != null && src.isPlaying) src.Pause();
        }

        protected override void ResumeCore()
        {
            paused = false;
            if (job != null) return;
            if (vp != null) { if (vp.isPrepared) vp.Play(); return; }
            if (src == null || src.clip == null) return;
            if (src.time > 0f) src.UnPause();
            else src.Play();
        }

        protected override void Tick()
        {
            if (req != null && req.isDone) OnClipLoaded();
            if (loadStarted > 0f && Time.unscaledTime - loadStarted > 30f)
            {
                loadStarted = -1f;
                Plugin.Log.LogWarning($"[{Key}] load timed out");
                if (req != null) { req.Abort(); req.Dispose(); req = null; }
                if (!TryConvertFallback("timeout")) Fail(L.T("読み込みがタイムアウトしました", "Loading timed out"));
            }
            if (job != null)
            {
                if (job.State == Converter.JobState.Running)
                {
                    jobMsgTimer -= Time.unscaledDeltaTime;
                    if (jobMsgTimer <= 0f) { jobMsgTimer = 3f; Plugin.Message(L.T($"変換中… {job.Percent}%", $"Converting... {job.Percent}%")); }
                }
                else
                {
                    var done = job;
                    job = null;
                    if (done.State == Converter.JobState.Done)
                    {
                        Plugin.Log.LogInfo("Conversion finished: " + done.Output);
                        LoadClip(done.Output);
                    }
                    else if (done.State == Converter.JobState.Failed)
                    {
                        Plugin.Log.LogWarning("Conversion failed: " + done.Error);
                        Fail(L.T("変換に失敗しました（詳しくはログ）", "Conversion failed (see the log for details)"));
                    }
                }
            }

            if (src != null)
            {
                src.volume = TargetVolume();
                // AudioClip の再生が最後まで行った（一時停止ではなく止まった）
                if (vp == null && src.clip != null)
                {
                    bool now = src.isPlaying;
                    if (wasPlaying && !now && !paused && !AutoPaused && !Ended)
                    {
                        Plugin.Log.LogInfo($"[{Key}] finished");
                        Ended = true;
                    }
                    wasPlaying = now;
                }
            }
        }

        internal override void Dispose()
        {
            if (job != null) { job.Cancel(); job = null; }
            if (req != null) { try { req.Abort(); req.Dispose(); } catch { } req = null; }
            DisposeVideoPlayer();
            if (src != null) src.Stop();
            if (host != null) UnityEngine.Object.Destroy(host);
            if (clip != null) UnityEngine.Object.Destroy(clip);
            if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); }
        }
    }

    // =====================================================================
    //  プレイリスト（名前付き・どの機器からでも使える。動画用と音楽用は別々）
    //  保存先: BepInEx\config\VideoMonitor_playlists\<名前>.txt（音楽用）
    //          BepInEx\config\VideoMonitor_video_playlists\<名前>.txt（動画用）
    //  1行1曲。手で書き換えても可
    // =====================================================================
    internal enum RepeatMode { Off, All, One }

    internal class Playlist
    {
        internal class Entry
        {
            public string Source;
            public string Title;
            public string Label
            {
                get
                {
                    if (!string.IsNullOrEmpty(Title)) return Title;
                    string s = Source ?? "";
                    if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return s;
                    try { return Path.GetFileName(s); } catch { return s; }
                }
            }
        }

        public string Name;
        public bool Video;   // true = モニター（動画）用、false = 音楽機器用
        public bool Shuffle;
        public RepeatMode Repeat = RepeatMode.All;
        public readonly List<Entry> Items = new List<Entry>();

        internal Playlist Clone()
        {
            var p = new Playlist { Name = Name, Video = Video, Shuffle = Shuffle, Repeat = Repeat };
            foreach (var e in Items) p.Items.Add(new Entry { Source = e.Source, Title = e.Title });
            return p;
        }
    }

    internal static class Playlists
    {
        internal static string FolderOf(bool video) =>
            Path.Combine(BepInEx.Paths.ConfigPath, video ? "VideoMonitor_video_playlists" : "VideoMonitor_playlists");
        internal static event Action<string, bool> Changed; // 保存されたプレイリストの名前, 動画用か

        private static string FileOf(string name, bool video)
        {
            string Folder = FolderOf(video);
            var sb = new StringBuilder();
            foreach (char c in name.Trim())
                sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
            string f = sb.ToString().Trim('.', ' ');
            if (f.Length == 0) f = "playlist";
            if (f.Length > 60) f = f.Substring(0, 60);
            return Path.Combine(Folder, f + ".txt");
        }

        internal static List<string> Names(bool video)
        {
            string Folder = FolderOf(video);
            var list = new List<string>();
            try
            {
                if (!Directory.Exists(Folder)) return list;
                foreach (var f in Directory.GetFiles(Folder, "*.txt"))
                {
                    var p = Read(f, video);
                    if (p != null) list.Add(p.Name);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("playlist list failed: " + e.Message); }
            list.Sort(StringComparer.CurrentCultureIgnoreCase);
            return list;
        }

        internal static bool Exists(string name, bool video) => Load(name, video) != null;

        internal static Playlist Load(string name, bool video)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string Folder = FolderOf(video);
            try
            {
                string f = FileOf(name, video);
                if (File.Exists(f))
                {
                    var p = Read(f, video);
                    if (p != null && p.Name == name) return p;
                }
                // ファイル名がずれている場合（手で作ったなど）は全体から探す
                if (!Directory.Exists(Folder)) return null;
                foreach (var x in Directory.GetFiles(Folder, "*.txt"))
                {
                    var p = Read(x, video);
                    if (p != null && p.Name == name) return p;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("playlist load failed: " + e.Message); }
            return null;
        }

        private static Playlist Read(string file, bool video)
        {
            try
            {
                var p = new Playlist { Name = Path.GetFileNameWithoutExtension(file), Video = video };
                foreach (var raw in File.ReadAllLines(file, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("#"))
                    {
                        int eq = line.IndexOf('=');
                        if (eq < 0) continue;
                        string k = line.Substring(1, eq - 1).Trim().ToLowerInvariant();
                        string v = line.Substring(eq + 1).Trim();
                        if (k == "name" && v.Length > 0) p.Name = v;
                        else if (k == "shuffle") p.Shuffle = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                        else if (k == "repeat")
                            p.Repeat = v == "one" ? RepeatMode.One : v == "off" ? RepeatMode.Off : RepeatMode.All;
                        continue;
                    }
                    int tab = line.IndexOf('\t');
                    var e = tab >= 0
                        ? new Playlist.Entry { Source = line.Substring(0, tab).Trim(), Title = line.Substring(tab + 1).Trim() }
                        : new Playlist.Entry { Source = line };
                    if (e.Source.Length > 0) p.Items.Add(e);
                }
                return p;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"playlist read failed ({file}): {e.Message}");
                return null;
            }
        }

        internal static void Save(Playlist p)
        {
            try
            {
                Directory.CreateDirectory(FolderOf(p.Video));
                var sb = new StringBuilder();
                sb.Append("# Video Monitor playlist（1行1曲: ファイルのパス or URL [タブ] 表示名）\r\n");
                sb.Append("#name=").Append(p.Name).Append("\r\n");
                sb.Append("#shuffle=").Append(p.Shuffle ? "1" : "0").Append("\r\n");
                sb.Append("#repeat=").Append(p.Repeat == RepeatMode.One ? "one" : p.Repeat == RepeatMode.Off ? "off" : "all").Append("\r\n");
                foreach (var e in p.Items)
                {
                    string src = (e.Source ?? "").Replace("\t", " ").Replace("\r", "").Replace("\n", "");
                    sb.Append(src);
                    if (!string.IsNullOrEmpty(e.Title)) sb.Append('\t').Append(e.Title.Replace("\t", " ").Replace("\r", "").Replace("\n", " "));
                    sb.Append("\r\n");
                }
                File.WriteAllText(FileOf(p.Name, p.Video), sb.ToString(), new UTF8Encoding(false));
                Changed?.Invoke(p.Name, p.Video);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("playlist save failed: " + e.Message);
                Plugin.Message(L.T("プレイリストを保存できませんでした", "Could not save the playlist"));
            }
        }

        /// <summary>同じ名前が無ければ空のプレイリストを作る。作った名前を返す</summary>
        internal static string Create(string baseName, bool video)
        {
            string name = string.IsNullOrWhiteSpace(baseName) ? L.T("プレイリスト", "Playlist") : baseName.Trim();
            string n = name;
            for (int i = 2; Exists(n, video) || File.Exists(FileOf(n, video)); i++) n = $"{name} ({i})";
            Save(new Playlist { Name = n, Video = video });
            return n;
        }

        internal static bool Rename(string from, string to, bool video)
        {
            to = (to ?? "").Trim();
            if (to.Length == 0 || to == from) return false;
            if (Exists(to, video) || File.Exists(FileOf(to, video))) { Plugin.Message(L.T("同じ名前のプレイリストがあります", "A playlist with the same name already exists")); return false; }
            var p = Load(from, video);
            if (p == null) return false;
            Delete(from, video);
            p.Name = to;
            Save(p);
            return true;
        }

        internal static void Delete(string name, bool video)
        {
            string Folder = FolderOf(video);
            try
            {
                string f = FileOf(name, video);
                if (File.Exists(f)) { var p = Read(f, video); if (p != null && p.Name == name) { File.Delete(f); return; } }
                if (!Directory.Exists(Folder)) return;
                foreach (var x in Directory.GetFiles(Folder, "*.txt"))
                {
                    var p = Read(x, video);
                    if (p != null && p.Name == name) { File.Delete(x); return; }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("playlist delete failed: " + e.Message); }
        }

        /// <summary>ネットの曲の題名がわかったら、プレイリストに書き残す（次から一覧に題名が出る）</summary>
        internal static void RememberTitle(string name, string source, string title, bool video)
        {
            if (string.IsNullOrEmpty(title)) return;
            var p = Load(name, video);
            if (p == null) return;
            bool changed = false;
            foreach (var e in p.Items)
                if (e.Source == source && string.IsNullOrEmpty(e.Title)) { e.Title = title; changed = true; }
            if (changed) Save(p);
        }

        internal static string CleanTitle(string t)
        {
            if (string.IsNullOrEmpty(t)) return t;
            t = t.Trim();
            foreach (var suf in new[] { " - YouTube", " - ニコニコ動画", " - niconico" })
                if (t.EndsWith(suf)) t = t.Substring(0, t.Length - suf.Length).Trim();
            if (t == "YouTube" || t == "niconico" || t.StartsWith("http")) return null;
            return t;
        }
    }
}
