using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Video;

namespace VideoMonitor
{
    /// <summary>
    /// 「1本の動画の再生」。同じURL/ファイルを映すモニターは、すべて同じ Session を共有する
    /// （同じ動画を何台に映しても、通信・再生は1本分だけ）。
    /// 見ているモニターが0台になったら Session は破棄される。
    /// </summary>
    internal abstract class Session
    {
        internal enum Category { Online, Local }

        internal string Key;
        internal readonly List<VideoScreen> Subscribers = new List<VideoScreen>();
        internal bool AutoPaused;
        private float autoTimer;

        internal abstract Category Kind { get; }
        internal abstract Texture Texture { get; }
        internal abstract bool Flip { get; }
        internal abstract bool HasFrame { get; }
        internal abstract bool IsPlaying { get; }
        internal abstract string BusyText { get; }   // 変換中など。null なら操作可能
        internal virtual bool IsNico => false;
        internal virtual bool IsYouTube => false;
        internal virtual bool CommentsOn => false;
        internal virtual string Title => null;

        // ---- シークバー用 ----
        /// <summary>今の再生位置（秒）</summary>
        internal virtual float Position => 0f;
        /// <summary>全体の長さ（秒）。分からない・生放送なら 0</summary>
        internal virtual float Duration => 0f;
        /// <summary>今シークできるか（読み込み中・変換中・広告中などは false）</summary>
        internal virtual bool CanSeek => false;
        /// <summary>生放送など、長さが無いもの</summary>
        internal virtual bool IsLive => false;
        /// <summary>指定の位置（秒）へ飛ぶ</summary>
        internal virtual void Seek(float sec) { }

        // 音楽機器（プレイリスト）用：最後まで再生した / 再生できなかった
        internal bool Ended;
        internal bool Failed;

        internal abstract void Start();
        protected abstract void PauseCore();
        protected abstract void ResumeCore();
        internal abstract void Dispose();
        internal virtual void ToggleComments() { }
        internal virtual void SkipAd() { Plugin.Message(L.T("広告スキップはYouTubeのときだけ使えます", "Skip ad only works with YouTube")); }
        protected virtual void Tick() { }

        /// <summary>見ているモニターのうち、いちばん大きく聞こえるべき音量</summary>
        protected float TargetVolume()
        {
            float v = 0f;
            foreach (var s in Subscribers)
                if (s != null) v = Mathf.Max(v, s.ListenVolume());
            return v;
        }

        internal void Update()
        {
            Tick();
            UpdateAutoPause(false);
        }

        /// <summary>ユーザーが「再生/一時停止」を押した</summary>
        internal void TogglePauseByUser()
        {
            if (BusyText != null) { Plugin.Message(BusyText); return; }
            if (AutoPaused) { AutoPaused = false; ResumeCore(); return; }
            if (IsPlaying) PauseCore();
            else ResumeCore();
        }

        /// <summary>離れた・モニターが無効になったときの自動一時停止</summary>
        internal void UpdateAutoPause(bool immediate)
        {
            if (!immediate)
            {
                autoTimer -= Time.unscaledDeltaTime;
                if (autoTimer > 0f) return;
                autoTimer = 0.5f;
            }
            if (BusyText != null) return;
            if (!Plugin.AutoPause.Value)
            {
                if (AutoPaused) { AutoPaused = false; ResumeCore(); }
                return;
            }
            float limit = Mathf.Max(5f, Plugin.AutoPauseDistance.Value);
            bool anyNear = false, anyNearForResume = false, unknown = false;
            foreach (var s in Subscribers)
            {
                if (s == null || !s.isActiveAndEnabled) continue;
                float d = s.PlayerDistance();
                if (d < 0f) { unknown = true; continue; }
                if (d <= limit) anyNear = true;
                if (d < limit - 3f) anyNearForResume = true;
            }
            if (unknown) return;
            if (!AutoPaused && IsPlaying && !anyNear)
            {
                AutoPaused = true;
                PauseCore();
                Plugin.Log.LogInfo($"[{Key}] auto pause (no monitor nearby)");
            }
            else if (AutoPaused && anyNearForResume)
            {
                AutoPaused = false;
                ResumeCore();
                Plugin.Log.LogInfo($"[{Key}] auto resume");
            }
        }
    }

    // =====================================================================
    //  ローカルファイル / 直リンク（Unity の VideoPlayer で再生）
    // =====================================================================
    internal class VideoSession : Session
    {
        private readonly string source;      // 元のファイル（またはストリーミングするURL）
        private readonly bool isStream;
        private readonly bool managed;   // プレイリストの1曲：ループせず、終わり・失敗を知らせる
        private GameObject host;
        private VideoPlayer player;
        private AudioSource audioSrc;
        private RenderTexture rt;
        private bool prepared;
        private bool triedConvert;
        private float prepareStarted = -1f;
        private Converter.Job job;
        private float jobMsgTimer;

        internal VideoSession(string key, string source, bool isStream, bool managed = false)
        {
            this.managed = managed;
            Key = key;
            this.source = source;
            this.isStream = isStream;
        }

        internal override Category Kind => isStream ? Category.Online : Category.Local;
        internal override Texture Texture => rt;
        internal override bool Flip => false;
        internal override bool HasFrame => prepared && player != null && !string.IsNullOrEmpty(player.url);
        internal override bool IsPlaying => player != null && player.isPlaying;
        internal override string BusyText => job != null ? L.T($"変換中です {job.Percent}%", $"Converting {job.Percent}%") : null;

        // シークバー：Unity の VideoPlayer は再生位置（time）を読み書きできる
        internal override float Position => prepared && player != null ? (float)player.time : 0f;
        internal override float Duration => prepared && player != null ? (float)player.length : 0f;
        internal override bool CanSeek => prepared && job == null && player != null && player.canSetTime && player.length > 0.5;
        internal override void Seek(float sec)
        {
            if (!CanSeek) return;
            player.time = Mathf.Clamp(sec, 0f, (float)player.length - 0.2f);
        }

        internal override void Start()
        {
            host = new GameObject("VideoMonitorSession");
            UnityEngine.Object.DontDestroyOnLoad(host);
            rt = new RenderTexture(Plugin.TextureWidth.Value, Plugin.TextureHeight.Value, 0);
            rt.Create();

            audioSrc = host.AddComponent<AudioSource>();
            audioSrc.playOnAwake = false;
            audioSrc.spatialBlend = 0f; // 距離による音量は自前で計算する
            audioSrc.volume = 0f;

            player = host.AddComponent<VideoPlayer>();
            player.playOnAwake = false;
            player.source = VideoSource.Url;
            player.renderMode = VideoRenderMode.RenderTexture;
            player.targetTexture = rt;
            player.aspectRatio = VideoAspectRatio.FitInside;
            player.audioOutputMode = VideoAudioOutputMode.AudioSource;
            player.controlledAudioTrackCount = 1;
            player.EnableAudioTrack(0, true);
            player.SetTargetAudioSource(0, audioSrc);
            player.prepareCompleted += OnPrepared;
            player.errorReceived += OnError;
            player.loopPointReached += _ => { if (managed) { Plugin.Log.LogInfo($"[{Key}] finished"); Ended = true; } };

            // ネット上のURLを直接再生するときは、変換（ffmpegでの再取得）はしない
            if (isStream) { triedConvert = true; StartPlayer(source); return; }

            // 変換済みならそれを使う。最初から変換すべき形式なら変換する
            string cached = Converter.CachedPath(source);
            if (cached != null && File.Exists(cached))
            {
                Plugin.Log.LogInfo("Using converted cache: " + cached);
                triedConvert = true;
                StartPlayer(cached);
            }
            else if (Converter.ShouldAlwaysConvert(source)) StartConvert();
            else StartPlayer(source);
        }

        private void StartPlayer(string url)
        {
            prepared = false;
            player.Stop();
            player.isLooping = !managed && Plugin.Loop.Value;
            player.url = url;
            Plugin.Message(L.T("読み込み中…", "Loading..."));
            player.Prepare();
            prepareStarted = Time.unscaledTime;
        }

        private bool TryConvertFallback(string reason)
        {
            if (triedConvert || player.url != source) return false;
            Plugin.Log.LogInfo($"Direct playback failed ({reason}), trying conversion");
            return StartConvert();
        }

        private bool StartConvert()
        {
            triedConvert = true;
            string ffmpeg = Converter.FindFfmpeg();
            if (ffmpeg == null)
            {
                Notify(L.T("この形式は変換が必要です。ffmpeg.exe を BepInEx\\plugins\\VideoMonitor に置いてください", "This format needs conversion. Put ffmpeg.exe in BepInEx\\plugins\\VideoMonitor"));
                Plugin.Log.LogWarning("ffmpeg not found; cannot convert " + source);
                Failed = true;
                return false;
            }
            prepared = false;
            player.Stop();
            job = Converter.Start(ffmpeg, source);
            jobMsgTimer = 0f;
            Plugin.Message(L.T("再生できる形式に変換しています…（初回のみ）", "Converting to a playable format... (first time only)"));
            return true;
        }

        private void OnPrepared(VideoPlayer vp)
        {
            prepareStarted = -1f;
            Plugin.Log.LogInfo($"Prepared: {vp.width}x{vp.height}, {vp.length:0.0}s, audio tracks {vp.audioTrackCount}");
            if ((vp.width == 0 || vp.height == 0) && TryConvertFallback("no video size")) return;
            prepared = true;
            if (!AutoPaused) vp.Play();
        }

        private void OnError(VideoPlayer vp, string message)
        {
            prepareStarted = -1f;
            Plugin.Log.LogWarning("Video error: " + message);
            if (TryConvertFallback("error")) return;
            prepared = false;
            Failed = true;
            Notify(L.T("再生できませんでした（形式未対応か、URLが動画ファイルを直接指していない可能性）", "Could not play (unsupported format, or the URL does not point directly to a video file)"));
        }

        // プレイリストの再生中は、失敗のメッセージはプレイリスト側（曲を飛ばした、など）で出す
        private void Notify(string text)
        {
            if (!managed) Plugin.Message(text);
        }

        protected override void PauseCore()
        {
            if (player != null && player.isPlaying) player.Pause();
        }

        protected override void ResumeCore()
        {
            if (player == null || string.IsNullOrEmpty(player.url) || job != null) return;
            player.Play();
        }

        protected override void Tick()
        {
            if (prepareStarted > 0f && Time.unscaledTime - prepareStarted > 20f)
            {
                prepareStarted = -1f;
                Plugin.Log.LogWarning("Prepare timed out: " + player.url);
                if (!TryConvertFallback("timeout")) { Failed = true; Notify(L.T("読み込みがタイムアウトしました", "Loading timed out")); }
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
                        StartPlayer(done.Output);
                    }
                    else if (done.State == Converter.JobState.Failed)
                    {
                        Plugin.Log.LogWarning("Conversion failed: " + done.Error);
                        Failed = true;
                        Notify(L.T("変換に失敗しました（詳しくはログ）", "Conversion failed (see the log for details)"));
                    }
                }
            }
            if (audioSrc != null) audioSrc.volume = TargetVolume();
        }

        internal override void Dispose()
        {
            if (job != null) { job.Cancel(); job = null; }
            if (player != null) player.Stop();
            if (host != null) UnityEngine.Object.Destroy(host);
            if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); }
        }
    }

    // =====================================================================
    //  YouTube / ニコニコ（画面に出ないブラウザで公式プレーヤーを再生）
    // =====================================================================
    internal class BrowserSession : Session
    {
        private static int nextId;
        private readonly int id;
        private readonly string url;
        private readonly bool nico, youtube;
        private readonly bool audioOnly;
        private readonly bool managed;   // プレイリストの1曲（音楽機器も）：ループせず、終わり・失敗を知らせる
        private Texture2D tex;
        private string title;
        private bool everPlayed;
        private float startedAt;
        private bool playing;
        private bool comments;
        private float sentVolume = -1f;
        private float volTimer;
        // シークバー用：ブラウザから届いた再生位置・長さ（秒）と、届いた時刻
        private float posT, posD, posAt;
        private bool ad;

        internal BrowserSession(string key, string url, bool nico, bool youtube, bool audioOnly = false, bool managed = false)
        {
            this.audioOnly = audioOnly;
            this.managed = managed || audioOnly;
            Key = key;
            this.url = url;
            this.nico = nico;
            this.youtube = youtube;
            id = ++nextId;
            comments = Plugin.NicoComments.Value;
        }

        internal override Category Kind => Category.Online;
        internal override Texture Texture => tex;
        internal override bool Flip => true; // ブラウザの映像は上下が逆
        internal override bool HasFrame => tex != null;
        internal override bool IsPlaying => playing;
        internal override string BusyText => null;
        internal override bool IsNico => nico;
        internal override bool IsYouTube => youtube;
        internal override bool CommentsOn => comments;
        internal override string Title => title;

        // シークバー：位置はブラウザから約0.5秒ごとに届くので、その間は経過時間で補う
        internal override float Position
        {
            get
            {
                float t = posT + (playing ? Time.unscaledTime - posAt : 0f);
                return posD > 0f ? Mathf.Min(t, posD) : t;
            }
        }
        internal override float Duration => posD;
        internal override bool CanSeek => posD > 0.5f && !ad && !Ended && !Failed;
        internal override bool IsLive => everPlayed && posD <= 0f;
        internal override void Seek(float sec)
        {
            if (!CanSeek) return;
            sec = Mathf.Clamp(sec, 0f, posD - 0.5f);
            BrowserHost.Seek(id, sec);
            posT = sec;
            posAt = Time.unscaledTime;
        }

        private void SetPos(float t, float d)
        {
            posT = t;
            posD = d > 0f ? d : 0f;
            posAt = Time.unscaledTime;
        }

        internal override void Start()
        {
            BrowserHost.OnMessage += OnMessage;
            sentVolume = TargetVolume();
            int loops = Plugin.WebLoop.Value ? Mathf.Clamp(Plugin.WebLoopCount.Value, 1, Plugin.MaxWebLoopCount) : 0;
            // 音楽機器では、映像を送らず・コメントも描かず、1回だけ再生する（繰り返しはプレイリスト側で扱う）
            if (audioOnly) comments = false;
            if (managed) loops = 0;
            startedAt = Time.unscaledTime;
            BrowserHost.Load(id, url, sentVolume, loops, comments, audioOnly);
            if (!audioOnly) Plugin.Message(L.T("動画ページを読み込み中…", "Loading the video page..."));
        }

        private void OnMessage(int fromId, BrowserHost.Msg msg)
        {
            if (fromId != id) return;
            switch (msg.type)
            {
                case "state":
                    if (msg.playing && !playing) Plugin.Log.LogInfo($"[{Key}] playing: {msg.title}");
                    playing = msg.playing;
                    if (msg.playing) everPlayed = true;
                    if (!string.IsNullOrEmpty(msg.title)) title = msg.title;
                    ad = msg.ad;
                    SetPos(msg.t, msg.d);
                    break;
                case "time":
                    SetPos(msg.t, msg.d);
                    break;
                case "ended":
                    Plugin.Log.LogInfo($"[{Key}] finished (loops done)");
                    playing = false;
                    Ended = true;
                    break;
                case "error":
                    Plugin.Log.LogWarning($"[{Key}] error: {msg.desc}");
                    Failed = true;
                    if (!managed) Plugin.Message(L.T("読み込みに失敗しました: ", "Loading failed: ") + msg.desc);
                    break;
                case "skip":
                    if (!msg.ok) Plugin.Message(L.T("今はスキップできる広告がありません", "No skippable ad right now"));
                    break;
            }
        }

        protected override void PauseCore()
        {
            BrowserHost.Volume(id, 0f);
            sentVolume = 0f;
            BrowserHost.Command(id, "pause");
            playing = false;
        }

        protected override void ResumeCore()
        {
            BrowserHost.Command(id, "play");
            playing = true;
        }

        internal override void ToggleComments()
        {
            if (!nico) return;
            comments = !comments;
            BrowserHost.Comments(id, comments);
            Plugin.Message(comments ? L.T("コメント表示 ON", "Comments ON") : L.T("コメント表示 OFF", "Comments OFF"));
        }

        internal override void SkipAd()
        {
            if (youtube) BrowserHost.Command(id, "skipad");
            else base.SkipAd();
        }

        protected override void Tick()
        {
            // 音楽機器：一定時間たっても再生が始まらなければ「再生できなかった」扱い（次の曲へ）
            if (managed && !everPlayed && !Failed && !Ended)
            {
                if (BrowserHost.State == BrowserHost.HostState.Failed) Failed = true;
                else if (AutoPaused || BrowserHost.State != BrowserHost.HostState.Connected) startedAt += Time.unscaledDeltaTime;
                else if (Time.unscaledTime - startedAt > 45f)
                {
                    Plugin.Log.LogWarning($"[{Key}] did not start playing within 45s");
                    Failed = true;
                }
            }
            if (BrowserHost.TryTakeFrame(id, out byte[] data, out int w, out int h))
            {
                if (tex == null || tex.width != w || tex.height != h)
                {
                    if (tex != null) UnityEngine.Object.Destroy(tex);
                    tex = new Texture2D(w, h, TextureFormat.BGRA32, false)
                    {
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear,
                    };
                }
                tex.LoadRawTextureData(data);
                tex.Apply(false);
            }

            // 距離に応じた音量をブラウザへ（変化があったときだけ、最大5回/秒）
            volTimer -= Time.unscaledDeltaTime;
            if (volTimer <= 0f && !AutoPaused)
            {
                float v = TargetVolume();
                if (Mathf.Abs(v - sentVolume) > 0.02f || (v == 0f && sentVolume != 0f))
                {
                    sentVolume = v;
                    BrowserHost.Volume(id, v);
                }
                volTimer = 0.2f;
            }
        }

        internal override void Dispose()
        {
            BrowserHost.OnMessage -= OnMessage;
            BrowserHost.Close(id);
            if (tex != null) UnityEngine.Object.Destroy(tex);
        }
    }

    // =====================================================================
    //  Session の管理（共有・同時再生数の上限）
    // =====================================================================
    internal class SessionManager : MonoBehaviour
    {
        private static readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();

        private static readonly Regex YouTubeId = new Regex(
            @"(?:youtube\.com/(?:watch\?(?:.*&)?v=|shorts/|live/|embed/|v/)|youtu\.be/)([A-Za-z0-9_-]{11})",
            RegexOptions.IgnoreCase);
        private static readonly Regex NicoId = new Regex(
            @"(?:nicovideo\.jp/watch/|nico\.ms/)((?:sm|so|nm)?\d+)", RegexOptions.IgnoreCase);

        /// <summary>同じ動画なら同じキーになるように正規化する</summary>
        internal static string WebKey(string url, out bool nico, out bool youtube)
        {
            nico = youtube = false;
            var m = YouTubeId.Match(url);
            if (m.Success) { youtube = true; return "yt:" + m.Groups[1].Value; }
            m = NicoId.Match(url);
            if (m.Success) { nico = true; return "nico:" + m.Groups[1].Value.ToLowerInvariant(); }
            return "web:" + url;
        }

        internal static string FileKey(string path)
        {
            try { path = Path.GetFullPath(path); } catch { }
            return "file:" + path.ToLowerInvariant();
        }

        private static readonly Regex MusicPrefix = new Regex(@"^m-?\d+\|");

        /// <summary>音楽機器用の「機器ごとのキー」から、元の動画のキーを取り出す</summary>
        internal static string BaseKey(string key) => MusicPrefix.Replace(key ?? "", "");

        private static string UsageText(string key, Session.Category c, int limit) =>
            c == Session.Category.Online
                ? $"same video {CountSameVideo(BaseKey(key))}/{limit}"
                : $"Local devices {CountMonitors(c)}/{(limit > 0 ? limit.ToString() : "-")}";

        /// <summary>同じ動画（ネット）を再生している機器の台数（モニター・音楽機器の合計）</summary>
        internal static int CountSameVideo(string baseKey)
        {
            int n = 0;
            foreach (var s in sessions.Values) if (BaseKey(s.Key) == baseKey) n += s.Subscribers.Count;
            return n;
        }

        /// <summary>その種類の動画を映しているモニターの台数</summary>
        internal static int CountMonitors(Session.Category c)
        {
            int n = 0;
            foreach (var s in sessions.Values) if (s.Kind == c) n += s.Subscribers.Count;
            return n;
        }

        /// <summary>
        /// 同じキーの再生があればそれに加わる。無ければ上限を確認して新しく始める。
        /// 上限に達していれば null（メッセージ表示済み）。
        /// </summary>
        internal static Session Acquire(string key, Session.Category category, Func<Session> create, VideoScreen who)
        {
            int limit = Plugin.LimitFor(category);
            int using_;
            if (category == Session.Category.Online)
            {
                // ネット：同じ動画を何台で再生しているかで数える（モニター・音楽機器の合計）
                string bk = BaseKey(key);
                using_ = CountSameVideo(bk);
                if (sessions.TryGetValue(key, out var mine) && mine.Subscribers.Contains(who)) using_--;
                if (limit > 0 && using_ >= limit)
                {
                    Plugin.Message(L.T($"同じ動画・曲を再生できるのは{limit}台までです。ほかの機器で止めてください", $"The same video/song can play on up to {limit} devices. Stop it on another device"));
                    Plugin.Log.LogInfo($"Refused {key}: same-video limit {limit} reached ({using_} in use)");
                    return null;
                }
            }
            else
            {
                // ローカル：ローカルの動画・曲を再生している台数の合計で数える
                using_ = CountMonitors(category);
                if (limit > 0 && using_ >= limit)
                {
                    Plugin.Message(L.T($"同時再生の上限（ローカルの動画・曲は{limit}台まで。モニターと音楽機器の合計）に達しています。ほかの機器を停止してください", $"Reached the limit for simultaneous playback (local videos/songs: {limit} devices, monitors and music devices combined). Stop another device"));
                    Plugin.Log.LogInfo($"Refused {key}: {category} limit {limit} monitors reached ({using_} in use)");
                    return null;
                }
            }

            if (sessions.TryGetValue(key, out var existing))
            {
                if (!existing.Subscribers.Contains(who)) existing.Subscribers.Add(who);
                Plugin.Log.LogInfo($"[{key}] shared with another monitor ({existing.Subscribers.Count} monitors, {UsageText(key, category, limit)})");
                return existing;
            }

            var s = create();
            s.Subscribers.Add(who);
            sessions[key] = s;
            try { s.Start(); }
            catch (Exception e)
            {
                Plugin.Log.LogError("session start failed: " + e);
                sessions.Remove(key);
                s.Dispose();
                return null;
            }
            Plugin.Log.LogInfo($"[{key}] started ({UsageText(key, category, limit)})");
            return s;
        }

        /// <summary>この動画を止める（映している全モニターから外す）。外したモニター数を返す</summary>
        internal static int StopAll(Session s)
        {
            if (s == null) return 0;
            var subs = new List<VideoScreen>(s.Subscribers);
            foreach (var m in subs) if (m != null) m.OnSessionStopped(s);
            s.Subscribers.Clear();
            if (sessions.TryGetValue(s.Key, out var cur) && cur == s) sessions.Remove(s.Key);
            s.Dispose();
            Plugin.Log.LogInfo($"[{s.Key}] stopped on {subs.Count} monitor(s)");
            return subs.Count;
        }

        internal static void Release(Session s, VideoScreen who)
        {
            if (s == null) return;
            s.Subscribers.Remove(who);
            if (s.Subscribers.Count > 0) return;
            sessions.Remove(s.Key);
            s.Dispose();
            Plugin.Log.LogInfo($"[{s.Key}] closed");
        }

        private void Update()
        {
            if (sessions.Count == 0) return;
            foreach (var s in new List<Session>(sessions.Values))
            {
                s.Subscribers.RemoveAll(x => x == null);
                if (s.Subscribers.Count == 0) { Release(s, null); continue; }
                try { s.Update(); }
                catch (Exception e) { Plugin.Log.LogWarning($"[{s.Key}] update failed: {e.Message}"); }
            }
        }
    }
}
