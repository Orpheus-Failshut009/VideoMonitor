using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Video;

namespace VideoMonitor
{
    // 仕組み:
    //  - モニター家具そのものはゲーム公式のWorkshopローカルアイテム
    //    (Mad Island_Data/StreamingAssets/MOD/Contents/VideoMonitor) として追加される。
    //    アイテムキーは "ws_" + フォルダ名 = "ws_VideoMonitor"。
    //  - このプラグインは、置かれたモニターを見つけて画面部分に動画を貼り、
    //    家具を調べたときのメニューに操作ボタンを追加する。
    [BepInPlugin(GUID, NAME, VERSION)]
    public class Plugin : BaseUnityPlugin
    {
        public const string GUID = "madisland.videomonitor";
        public const string NAME = "Video Monitor";
        public const string VERSION = "0.21.0";

        // ゲーム本体の propActProgress と被らない独自の値
        internal const int PANEL_STATE = 9137;

        internal static Plugin Instance;
        internal static ManualLogSource Log;

        internal static ConfigEntry<string> ItemKeys;

        internal static ConfigEntry<string> MusicItemKeys;

        private static bool InList(string list, string key)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(list)) return false;
            foreach (var k in list.Split(','))
                if (k.Trim() == key) return true;
            return false;
        }
        internal static bool IsMonitorKey(string key) => InList(ItemKeys.Value, key);
        internal static bool IsMusicKey(string key) => InList(MusicItemKeys.Value, key);
        internal static bool IsDeviceKey(string key) => IsMonitorKey(key) || IsMusicKey(key);
        internal static bool IsFrameKey(string key) => PhotoFrame.IsBuiltInKey(key) || InList(FrameItemKeys.Value, key);

        // ---- 額縁・フォトフレーム ----
        internal static ConfigEntry<string> FrameItemKeys;
        internal static ConfigEntry<string> FrameImagesFolder;
        internal static ConfigEntry<string> FrameExtraFolders;
        internal static ConfigEntry<bool> FrameShowPictures;
        internal static ConfigEntry<float> FrameDefaultInterval;
        internal static ConfigEntry<int> FrameMaxTextureSize;
        internal static ConfigEntry<float> FrameActiveDistance;

        // ---- ドローン ----
        internal static ConfigEntry<KeyCode> DroneRemoteKey;
        internal static ConfigEntry<bool> DroneRemoteHint;
        internal static ConfigEntry<bool> ListenFromDrone;

        /// <summary>
        /// ゲームの操作のオン・オフ。ドローン操作中はオンに戻さない
        /// （戻すとドローンと一緒にプレイヤーまで動いてしまうため。ドローンを終えるとゲームが戻す）
        /// </summary>
        internal static void SetGameControl(bool on)
        {
            if (on && DroneRemote.DroneActive) return;
            try { MN?.gameMN?.Controlable(state: on); } catch { }
        }

        /// <summary>音を聞く位置（距離で音量や自動一時停止を決める）。ドローン操作中はドローンの位置</summary>
        internal static Vector3? ListenPosition()
        {
            if (ListenFromDrone.Value)
            {
                var d = DroneRemote.Drone;
                if (d != null) return d.position;
            }
            var mn = MN;
            if (mn == null || mn.gameMN == null || mn.gameMN.player == null) return null;
            return mn.gameMN.player.transform.position;
        }
        /// <summary>画像フォルダ（初期値：Mad Island_Data\StreamingAssets\MOD\Images）</summary>
        internal static string ImagesFolder
        {
            get
            {
                var v = (FrameImagesFolder.Value ?? "").Trim().Trim('"');
                return string.IsNullOrEmpty(v) ? Path.Combine(Application.streamingAssetsPath, "MOD", "Images") : v;
            }
        }
        internal static ConfigEntry<bool> Loop;
        internal static ConfigEntry<float> DefaultVolume;
        internal static ConfigEntry<float> HearNear;
        internal static ConfigEntry<float> HearFar;
        internal static ConfigEntry<bool> AutoPause;
        internal static ConfigEntry<bool> MuteGameBgm;
        internal static ConfigEntry<bool> VideoAutoPlayOnLoad;
        internal static ConfigEntry<bool> MusicAutoPlayOnLoad;
        internal static ConfigEntry<bool> WalkmanAutoPlayOnLoad;
        internal static ConfigEntry<float> DelaySeconds;
        internal static ConfigEntry<bool> AutoGlowDefault;
        internal static ConfigEntry<string> WalkmanItemKey;
        internal static float LastSceneLoad = -1000f;
        // ロードしてから「ゲームが動いていた」時間。読み込み中の長い止まり（1フレームに数十秒など）は数えない
        internal static float ActiveSinceLoad;
        internal static ConfigEntry<bool> NicoComments;
        internal static ConfigEntry<int> MaxOnlinePlayers;
        internal static ConfigEntry<bool> LocalUnlimited;
        internal static ConfigEntry<int> MaxLocalPlayers;
        internal static ConfigEntry<bool> WebLoop;
        internal static ConfigEntry<int> WebLoopCount;

        // 設定ファイルを直接書き換えても超えられない上限
        internal const int MaxOnlineHard = 5;
        internal const int MaxLocalHard = 10;
        internal const int MaxWebLoopCount = 50;

        /// <summary>同時再生の上限（0 = 上限なし）</summary>
        internal static int LimitFor(Session.Category c)
        {
            if (c == Session.Category.Online) return Mathf.Clamp(MaxOnlinePlayers.Value, 1, MaxOnlineHard);
            if (LocalUnlimited.Value) return 0;
            return Mathf.Clamp(MaxLocalPlayers.Value, 1, MaxLocalHard);
        }
        internal static ConfigEntry<bool> DownloadDirectLinks;
        internal static ConfigEntry<float> AutoPauseDistance;
        internal static ConfigEntry<int> TextureWidth;
        internal static ConfigEntry<int> TextureHeight;
        internal static ConfigEntry<Vector2> ScreenCenterPx;
        internal static ConfigEntry<Vector2> ScreenSizePx;
        internal static ConfigEntry<Vector2> ImageSizePx;
        internal static ConfigEntry<string> ExtraFolders;
        internal static ConfigEntry<bool> IncludeWindowsVideos;
        internal static ConfigEntry<string> Extensions;
        internal static ConfigEntry<string> FfmpegPath;
        internal static ConfigEntry<string> AlwaysConvertExt;
        internal static ConfigEntry<float> PickerScale;
        internal static ConfigEntry<string> ElectronVersion;
        internal static ConfigEntry<int> BrowserWidth;
        internal static ConfigEntry<int> BrowserHeight;
        internal static ConfigEntry<int> BrowserFps;
        internal static ConfigEntry<string> MusicExtensions;
        internal static ConfigEntry<bool> IncludeWindowsMusic;
        internal static ConfigEntry<string> MusicExtraFolders;

        internal static string VideoFolder;
        internal static string MusicFolder;
        internal static string PluginFolder;
        internal static string CacheFolder;
        private static string urlStorePath;
        private static readonly Dictionary<string, string> savedUrls = new Dictionary<string, string>();

        private float scanTimer;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            MigrateOldConfig();

            ItemKeys = Config.Bind("General", "ItemKeys", "ws_VideoMonitor,ws_VideoMonitorWall",
                "Item keys of furniture that shows videos (comma separated; for Workshop items, ws_ + folder name)\n動画を映す家具のアイテムキー（カンマ区切り。Workshopアイテムなら ws_フォルダ名）");
            MusicItemKeys = Config.Bind("General", "MusicItemKeys", "ws_VideoMonitorDJBooth,ws_VideoMonitorMiniCompo",
                "Item keys of furniture that plays music (audio only, playlists) (comma separated)\n音楽を流す家具（音だけ再生・プレイリスト）のアイテムキー（カンマ区切り）");
            MusicExtensions = Config.Bind("Music", "Extensions", "mp3,ogg,wav,m4a,aac,flac,opus,wma,mp4,m4v,mov,webm,mkv",
                "File extensions shown in the music device file picker (other than mp3/ogg/wav/mp4/m4a/webm are converted with ffmpeg)\n音楽機器のファイル選択に表示する拡張子（mp3/ogg/wav/mp4/m4a/webm 以外は ffmpeg で変換して再生）");
            IncludeWindowsMusic = Config.Bind("Music", "IncludeWindowsMusic", true,
                "Also show the Windows \"Music\" folder in the file picker\nWindowsの「ミュージック」フォルダもファイル選択に出す");
            MusicExtraFolders = Config.Bind("Music", "ExtraFolders", "",
                "Extra folders shown in the music device file picker (separated by ;)\n音楽機器のファイル選択に追加で出すフォルダ（; 区切り）");
            Loop = Config.Bind("Playback", "Loop", true, "Loop local videos and direct-link videos\nローカル動画・直リンク動画をループ再生する");
            MaxOnlinePlayers = Config.Bind("Limits", "MaxOnlinePlayers", 2,
                new ConfigDescription($"How many devices can play the same online video (YouTube, Niconico, direct links) at once (1-{MaxOnlineHard}). Monitors and music devices are counted together\nYouTube・ニコニコ・直接再生のネット動画は、同じ動画を何台まで同時に再生できるか（1～{MaxOnlineHard}）。モニターと音楽機器の合計で数える",
                    new AcceptableValueRange<int>(1, MaxOnlineHard)));
            LocalUnlimited = Config.Bind("Limits", "LocalUnlimited", true,
                "No limit on simultaneous playback of local videos (files on your PC and downloaded direct links)\nローカル動画（PC内のファイル・ダウンロード済みの直リンク）は同時再生数を無制限にする");
            MaxLocalPlayers = Config.Bind("Limits", "MaxLocalPlayers", 5,
                new ConfigDescription($"When LocalUnlimited is false, how many monitors can show local videos at once (1-{MaxLocalHard})\nLocalUnlimited が false のとき、ローカル動画を同時に何台のモニターまで映せるか（1～{MaxLocalHard}）",
                    new AcceptableValueRange<int>(1, MaxLocalHard)));
            WebLoop = Config.Bind("Browser", "WebLoop", false,
                "Loop YouTube / Niconico videos (off by default to avoid inflating view counts)\nYouTube・ニコニコの動画をループ再生する（再生回数の水増しを防ぐため初期値はオフ）");
            WebLoopCount = Config.Bind("Browser", "WebLoopCount", 1,
                new ConfigDescription($"When WebLoop is on, how many times to repeat after the first play (1-{MaxWebLoopCount})\nWebLoop がオンのとき、最初の再生のあと何回繰り返すか（1～{MaxWebLoopCount}）",
                    new AcceptableValueRange<int>(1, MaxWebLoopCount)));
            DefaultVolume = Config.Bind("Playback", "DefaultVolume", 0.6f,
                new ConfigDescription("Initial volume\n最初の音量", new AcceptableValueRange<float>(0f, 1f)));
            HearNear = Config.Bind("Playback", "HearNear", 6f, "Full volume up to this distance\nこの距離まではフル音量");
            DelaySeconds = Config.Bind("Playback", "DelaySeconds", 10f,
                new ConfigDescription("Wait time (seconds) of the \"Play/Pause in N sec\" button\n「○秒後に再生／一時停止」ボタンの待ち時間（秒）", new AcceptableValueRange<float>(1f, 120f)));
            AutoGlowDefault = Config.Bind("Screen", "AutoGlowDefault", false,
                "Default auto glow for newly placed monitors (keeps the screen at a constant brightness regardless of surroundings)\n新しく置いたモニターのオートグロウ（周りの明るさに関係なく画面を一定の明るさで光らせる）の初期値");
            HearFar = Config.Bind("Playback", "HearFar", 30f, "Silent beyond this distance\nこの距離より離れると無音");
            DownloadDirectLinks = Config.Bind("Playback", "DownloadDirectLinks", true,
                "Download direct video links (https://...mp4 etc.) once and play the local copy afterwards (reduces load on the site)\n動画ファイルの直リンク(https://～.mp4 など)は最初に1回だけダウンロードし、以降は手元のファイルを再生する（サイトへの負荷を減らす）");
            NicoComments = Config.Bind("Browser", "NicoComments", true,
                "Show Niconico comments from the start (can be toggled anytime in the monitor menu)\nニコニコ動画のコメントを最初から表示するか（モニターのメニューでいつでも切り替え可）");
            AutoPause = Config.Bind("Playback", "AutoPause", true,
                "Pause automatically when you walk away from a monitor and resume when you come back\nモニターから離れたら自動で一時停止し、戻ったら続きから再生する");
            MuteGameBgm = Config.Bind("Playback", "MuteGameBgm", true,
                "Mute the game BGM while you are within hearing range of a playing monitor or music device (comes back when you leave or pause; ambient sounds, effects and voices are unaffected)\n再生中のモニター・音楽機器の音が聞こえる範囲にいる間、ゲームのBGMを消す（離れる・一時停止で戻る。環境音・効果音・声はそのまま）");
            VideoAutoPlayOnLoad = Config.Bind("AutoPlay", "MonitorOnLoad", false,
                "When loading the game, automatically play the last video (or playlist) on monitors\nゲームをロードしたとき、モニターで前回の動画（またはプレイリスト）を自動で再生する");
            MusicAutoPlayOnLoad = Config.Bind("AutoPlay", "MusicOnLoad", false,
                "When loading the game, automatically play the last song (or playlist) on DJ Booths and Mini Stereos\nゲームをロードしたとき、DJブース・ミニコンポで前回の曲（またはプレイリスト）を自動で再生する");
            WalkmanAutoPlayOnLoad = Config.Bind("AutoPlay", "WalkmanOnLoad", false,
                "When loading the game, automatically play the last song (or playlist) on the Walkman if you carry one\nゲームをロードしたとき、ウォークマンを持っていれば前回の曲（またはプレイリスト）を自動で再生する");
            WalkmanItemKey = Config.Bind("General", "WalkmanItemKey", "ws_VideoMonitorWalkman",
                "Item key of the Walkman (music player used from the inventory)\nウォークマン（持ち物から使う音楽プレーヤー）のアイテムキー");
            AutoPauseDistance = Config.Bind("Playback", "AutoPauseDistance", 35f,
                "Pause automatically beyond this distance (resumes 3 m closer when you come back)\nこの距離より離れたら自動で一時停止（戻るときは3m手前で再開）");
            TextureWidth = Config.Bind("Screen", "TextureWidth", 1280, "Internal video resolution (width)\n映像の内部解像度（横）");
            TextureHeight = Config.Bind("Screen", "TextureHeight", 720, "Internal video resolution (height)\n映像の内部解像度（縦）");
            ImageSizePx = Config.Bind("Screen", "ImageSizePx", new Vector2(1024, 832),
                "Pixel size of the whole monitor image\nモニター画像全体のピクセルサイズ");
            ScreenCenterPx = Config.Bind("Screen", "ScreenCenterPx", new Vector2(511.5f, 310.5f),
                "Pixel position of the screen center in the monitor image (origin top-left)\nモニター画像の中で画面の中心になるピクセル位置（左上原点）");
            ScreenSizePx = Config.Bind("Screen", "ScreenSizePx", new Vector2(920, 518),
                "Pixel size of the screen area in the monitor image\nモニター画像の画面部分のピクセルサイズ");

            ExtraFolders = Config.Bind("Files", "ExtraFolders", "",
                "Extra folders shown in the file picker (separated by ;, e.g. D:\\Videos;E:\\Anime)\nファイル選択に追加で出すフォルダ（; 区切り。例: D:\\動画;E:\\アニメ）");
            IncludeWindowsVideos = Config.Bind("Files", "IncludeWindowsVideos", true,
                "Also show the Windows \"Videos\" folder in the file picker\nWindowsの「ビデオ」フォルダもファイル選択に出す");
            Extensions = Config.Bind("Files", "Extensions", "mp4,m4v,mov,webm,mkv,avi,wmv,flv,ogv,ts,m2ts,mpg,mpeg",
                "File extensions shown in the file picker\nファイル選択に表示する拡張子");
            PickerScale = Config.Bind("Files", "PickerScale", 1f, "Size of the file picker (scale)\nファイル選択画面の大きさ（倍率）");
            FfmpegPath = Config.Bind("Convert", "FfmpegPath", "",
                "Location of ffmpeg.exe (if empty, searched automatically in the VideoMonitor folder, winget, then PATH)\nffmpeg.exe の場所（空なら VideoMonitor フォルダ → winget → PATH の順に自動で探す）");
            AlwaysConvertExt = Config.Bind("Convert", "AlwaysConvertExt", "mkv,avi,flv,ts,m2ts,mpg,mpeg",
                "Extensions converted right away without trying direct playback (webm is tried directly first, then converted if needed)\n直接再生を試さずに最初から変換する拡張子（webm は直接再生を試し、ダメなら変換）");

            Recipes.Bind(Config);
            FrameItemKeys = Config.Bind("Frame", "ItemKeys", "ws_VideoMonitorFrame,ws_VideoMonitorFrameV,ws_VideoMonitorPhotoFrame,ws_VideoMonitorPhotoFrameV",
                "Item keys of furniture that shows images (picture frames, photo frames)\n画像を表示する家具（額縁・フォトフレーム）のアイテム名");
            FrameImagesFolder = Config.Bind("Frame", "ImagesFolder", "",
                "Image folder. If empty, Mad Island_Data\\StreamingAssets\\MOD\\Images\n画像フォルダ。空欄なら Mad Island_Data\\StreamingAssets\\MOD\\Images");
            FrameExtraFolders = Config.Bind("Frame", "ExtraFolders", "",
                "Extra folders shown in the image picker (separated by ;)\n画像を選ぶ画面に追加するフォルダ（; 区切り）");
            FrameShowPictures = Config.Bind("Frame", "ShowWindowsPictures", true,
                "Also show the Windows \"Pictures\" folder in the image picker\n画像を選ぶ画面に Windows の「ピクチャ」フォルダも出す");
            FrameDefaultInterval = Config.Bind("Frame", "DefaultInterval", 10f,
                "Default slideshow interval (seconds). Can be changed per frame in its menu\nスライドショーの切り替え間隔の初期値（秒）。額ごとにメニューで変えられる");
            FrameMaxTextureSize = Config.Bind("Frame", "MaxTextureSize", 2048,
                "Images larger than this are scaled down when loaded (px), to save memory\nこれより大きい画像は縮小して読み込む（px）。メモリの節約用");
            FrameActiveDistance = Config.Bind("Frame", "ActiveDistance", 40f,
                "Frames farther than this stop GIF animation and slideshows\nこの距離より離れた額は、GIF アニメとスライドショーを止める");
            DroneRemoteKey = Config.Bind("Drone", "RemoteKey", KeyCode.N,
                "Key to open the Video Monitor remote while flying the drone (do not use M, it is the game map key)\nドローン操作中に Video Monitor のリモコンを開くキー（M はゲームのマップと重なるので使わない）");
            // v0.15.0 の初期値 M はマップを開くキーと重なっていたので N に移す
            if (DroneRemoteKey.Value == KeyCode.M) DroneRemoteKey.Value = KeyCode.N;
            DroneRemoteHint = Config.Bind("Drone", "ShowHint", true,
                "Show the remote key at the bottom left while flying the drone\nドローン操作中、画面の左下にリモコンのキーを表示する");
            ListenFromDrone = Config.Bind("Drone", "ListenFromDrone", true,
                "While flying the drone, hear sound from the drone's position (monitors near the drone are louder)\nドローン操作中は、ドローンの位置で音を聞く（ドローンに近いモニターの音が大きくなる）");
            ElectronVersion = Config.Bind("Browser", "ElectronVersion", "44.5.1",
                "Version of the browser (Electron) used for YouTube/Niconico. Changing it re-downloads it next time\nYouTube/ニコニコ用ブラウザ(Electron)のバージョン。変えると次回に自動で取り直す");
            BrowserWidth = Config.Bind("Browser", "Width", 960, "Horizontal resolution of browser video (higher is sharper but heavier)\nブラウザ映像の横解像度（大きいほど綺麗で重い）");
            BrowserHeight = Config.Bind("Browser", "Height", 540, "Vertical resolution of browser video\nブラウザ映像の縦解像度");
            BrowserFps = Config.Bind("Browser", "Fps", 30, "Frame rate of browser video\nブラウザ映像のフレームレート");

            PluginFolder = Path.GetDirectoryName(Info.Location);
            VideoFolder = Path.Combine(PluginFolder, "videos");
            CacheFolder = Path.Combine(PluginFolder, "cache");
            MusicFolder = Path.Combine(PluginFolder, "music");
            gameObject.AddComponent<FilePicker>();
            gameObject.AddComponent<PlaylistWindow>();
            gameObject.AddComponent<BgmDucker>();
            gameObject.AddComponent<Walkman>();
            gameObject.AddComponent<ImagePicker>();
            gameObject.AddComponent<TrimWindow>();
            gameObject.AddComponent<Thumbnails>();
            gameObject.AddComponent<DroneRemote>();
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += (sc, mode) =>
            {
                LastSceneLoad = Time.unscaledTime;
                ActiveSinceLoad = 0f;
                worldPending = true;
                Walkman.OnSceneLoaded();
            };
            gameObject.AddComponent<BrowserHost>();
            gameObject.AddComponent<SessionManager>();
            gameObject.AddComponent<Downloader>();
            try { Directory.CreateDirectory(VideoFolder); } catch { }
            try { Directory.CreateDirectory(MusicFolder); } catch { }
            urlStorePath = Path.Combine(Paths.ConfigPath, "VideoMonitor_urls.txt");
            LoadUrls();
            PhotoFrame.LoadStore();
            PhotoFrame.LoadCrops();
            try { Directory.CreateDirectory(ImagesFolder); } catch { }

            new Harmony(GUID).PatchAll(typeof(Patches));
            new Harmony(GUID).PatchAll(typeof(WalkmanPatches));
            new Harmony(GUID).PatchAll(typeof(Recipes));
            Log.LogInfo($"{NAME} {VERSION} loaded. Video folder: {VideoFolder}");
        }

        /// <summary>識別名を変える前の設定ファイル（○○.madisland.videomonitor.cfg）があれば引き継ぐ</summary>
        private void MigrateOldConfig()
        {
            try
            {
                string mine = Path.Combine(Paths.ConfigPath, GUID + ".cfg");
                foreach (var f in Directory.GetFiles(Paths.ConfigPath, "*." + GUID + ".cfg"))
                {
                    if (string.Equals(Path.GetFullPath(f), Path.GetFullPath(mine), StringComparison.OrdinalIgnoreCase)) continue;
                    if (!File.Exists(mine))
                    {
                        File.Copy(f, mine);
                        Config.Reload();
                        Logger.LogInfo("Migrated settings from an older config file");
                    }
                    File.Delete(f);
                }
            }
            catch (Exception e) { Logger.LogWarning("config migration failed: " + e.Message); }
        }

        private GameObject lastPlayer;
        private bool hadPlayer;
        private static bool worldPending = true; // シーンを読み込んだ（セーブのロード）あと、まだプレイヤーが現れていない

        private void Update()
        {
            Patches.RefreshIfOpen();
            ActiveSinceLoad += Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            // セーブデータを読み込んで島に入った（プレイヤーが新しく現れた）時刻を覚えておく（ロード後の自動再生用）
            try
            {
                var pl = MN != null && MN.gameMN != null ? MN.gameMN.player : null;
                if (pl != null && pl != lastPlayer)
                {
                    // 前のプレイヤーが残っている（消えていない）なら、キャラクターの交代。ロードではないので自動再生しない。
                    // ただしロード直後（30秒以内）は、ゲームが読み込みの途中でプレイヤーを作り直すので、ロードの続きとみなす
                    bool swapped = hadPlayer && lastPlayer != null && !worldPending
                                   && ActiveSinceLoad > 30f;
                    lastPlayer = pl;
                    hadPlayer = true;
                    if (swapped)
                        Log.LogInfo("Player character changed (no auto play)");
                    else
                    {
                        bool again = !worldPending;   // ロード直後の作り直し（2回目）
                        worldPending = false;
                        if (!again) { LastSceneLoad = Time.unscaledTime; ActiveSinceLoad = 0f; }
                        Log.LogInfo(again ? "World loaded (player re-created during load)" : "World loaded (player appeared)");
                        Walkman.OnWorldReady();
                    }
                }
            }
            catch { }
            scanTimer -= Time.unscaledDeltaTime;
            if (scanTimer > 0f) return;
            scanTimer = 1.5f;
            try
            {
                foreach (var info in FindObjectsOfType<ItemInfo>())
                {
                    if (IsDeviceKey(info.itemKey) && info.GetComponent<VideoScreen>() == null)
                        info.gameObject.AddComponent<VideoScreen>();
                    else if (IsFrameKey(info.itemKey) && info.GetComponent<PhotoFrame>() == null)
                        info.gameObject.AddComponent<PhotoFrame>();
                }
            }
            catch (Exception e)
            {
                Log.LogWarning("scan failed: " + e.Message);
            }
        }

        // ---------- 共通 ----------

        private static ManagersScript mnCache;
        internal static ManagersScript MN
        {
            get
            {
                if (mnCache == null)
                {
                    var go = GameObject.Find("Managers");
                    if (go != null) mnCache = go.GetComponent<ManagersScript>();
                }
                return mnCache;
            }
        }

        internal static void Message(string text)
        {
            var mn = MN;
            try { mn.eventMN.StartCoroutine(mn.eventMN.GoCautionSt(text)); }
            catch { Log.LogInfo(text); }
        }

        // ---------- URLの記憶（モニターの置き場所ごと） ----------

        internal static string PosKey(Vector3 p) =>
            $"{Mathf.RoundToInt(p.x * 10)},{Mathf.RoundToInt(p.y * 10)},{Mathf.RoundToInt(p.z * 10)}";

        internal static string GetSavedUrl(string key) =>
            savedUrls.TryGetValue(key, out var u) ? u : "";

        internal static void SetSavedUrl(string key, string url)
        {
            savedUrls[key] = url ?? "";
            try
            {
                var lines = new List<string>();
                foreach (var kv in savedUrls)
                    if (!string.IsNullOrEmpty(kv.Value)) lines.Add(kv.Key + "\t" + kv.Value);
                File.WriteAllLines(urlStorePath, lines.ToArray());
            }
            catch (Exception e) { Log.LogWarning("url save failed: " + e.Message); }
        }

        private static void LoadUrls()
        {
            try
            {
                if (!File.Exists(urlStorePath)) return;
                foreach (var line in File.ReadAllLines(urlStorePath))
                {
                    int tab = line.IndexOf('\t');
                    if (tab > 0) savedUrls[line.Substring(0, tab)] = line.Substring(tab + 1);
                }
            }
            catch (Exception e) { Log.LogWarning("url load failed: " + e.Message); }
        }

        // ---------- 入力を再生できる形に直す ----------

        internal enum SourceKind { Empty, File, Http, Web, NotFound }

        internal static SourceKind Resolve(string input, out string resolved, bool music = false)
        {
            resolved = (input ?? "").Trim().Trim('"', '\'', ' ');
            if (resolved.Length == 0) return SourceKind.Empty;

            string lower = resolved.ToLowerInvariant();
            if (lower.Contains("youtube.com/") || lower.Contains("youtu.be/")
                || lower.Contains("nicovideo.jp/") || lower.Contains("nico.ms/"))
                return SourceKind.Web;

            if (lower.StartsWith("http://") || lower.StartsWith("https://"))
                return SourceKind.Http;

            if (lower.StartsWith("file://"))
                resolved = new Uri(resolved).LocalPath;

            // ファイル名だけなら videos（音楽機器は music）フォルダから探す
            if (!Path.IsPathRooted(resolved))
                resolved = Path.Combine(music ? MusicFolder : VideoFolder, resolved);

            return File.Exists(resolved) ? SourceKind.File : SourceKind.NotFound;
        }
    }

    /// <summary>
    /// モニター1台（または音楽機器1台）。自分では再生せず、Session（再生そのもの）の映像を画面に貼るだけ。
    /// 同じ動画を選んだモニター同士は、同じ Session を共有する。
    /// 音楽機器（DJブース・ミニコンポ）は音だけを再生し、プレイリストで次の曲へ進む（再生は共有しない）。
    /// </summary>
    public class VideoScreen : MonoBehaviour
    {
        internal const string PlaylistPrefix = "playlist:";
        private static readonly List<VideoScreen> all = new List<VideoScreen>();
        internal static IEnumerable<VideoScreen> All => all;

        private GameObject screen;
        private Material screenMat;
        private Mesh mesh;
        private bool built;
        private bool flipped;
        private float volume;
        private Session session;
        private int waitToken;          // 直リンクのダウンロード待ち（0 = 待っていない）
        private string waitingUrl;

        // ---- 画面の明るさ（モニターごと。置き場所で覚える） ----
        private Shader litShader, glowShader;
        private bool shaderLogged;
        internal bool AutoGlow { get; private set; }
        internal float Brightness { get; private set; } = 1f;
        private bool dispLoaded;
        private float glowTimer;
        private string DispKey => "disp:" + Plugin.PosKey(transform.position);

        // ---- ○秒後に再生／一時停止（動画の編集点を作りやすくする） ----
        private float delayAt = -1f;
        private bool delayPlay;
        internal bool DelayActive => delayAt > 0f;
        internal int DelayRemaining => Mathf.Max(0, Mathf.CeilToInt(delayAt - Time.unscaledTime));

        // ---- 音楽機器 ----
        internal bool IsMusic { get; private set; }
        internal bool IsPortable { get; private set; }   // ウォークマン（持ち物）
        internal string DeviceName { get; private set; } = "";
        private Playlist playlist;       // 再生中のプレイリスト（null = 1曲だけの再生）
        private List<int> order;
        private int pos;
        private int fails;               // 続けて再生できなかった曲の数
        private bool listFinished;
        private bool lastStartRefused;   // 同時再生の上限で断られた
        private string trackSource;      // 今の曲（入力どおりの文字列）
        private bool titleSaved;

        private string StoreKey => IsPortable ? "walkman" : Plugin.PosKey(transform.position);
        internal string Url => Plugin.GetSavedUrl(StoreKey);
        private void SaveUrl(string v) => Plugin.SetSavedUrl(StoreKey, v);
        // プレイリストで最後に流していた曲（番号|曲の場所）。次に再生するとき、この曲から始める
        private string TrackKey => StoreKey + "#track";
        // 「停止」を押して止めた（ロード後の自動再生をしない）。再生を始めると消える
        private string StoppedKey => StoreKey + "#stopped";
        internal bool StoppedByUser => Plugin.GetSavedUrl(StoppedKey) == "1";
        private void MarkStopped(bool on)
        {
            if (StoppedByUser != on) Plugin.SetSavedUrl(StoppedKey, on ? "1" : "");
        }

        private void SaveTrack()
        {
            if (playlist == null || order == null || pos < 0 || pos >= order.Count) return;
            int i = order[pos];
            string v = i + "|" + playlist.Items[i].Source;
            if (Plugin.GetSavedUrl(TrackKey) != v) Plugin.SetSavedUrl(TrackKey, v);
        }

        /// <summary>前回最後に流していた曲の番号（見つからなければ -1）</summary>
        private int SavedTrack(Playlist p)
        {
            string v = Plugin.GetSavedUrl(TrackKey);
            int bar = v.IndexOf('|');
            if (bar <= 0) return -1;
            string src = v.Substring(bar + 1);
            if (int.TryParse(v.Substring(0, bar), out var i) && i >= 0 && i < p.Items.Count && p.Items[i].Source == src) return i;
            // 曲を並べ替えた・消したとき：同じ曲を探す
            for (int k = 0; k < p.Items.Count; k++) if (p.Items[k].Source == src) return k;
            return -1;
        }
        internal bool IsPlaying => session != null && session.IsPlaying && !session.AutoPaused;
        internal bool InBrowser => session is BrowserSession;
        internal bool IsNico => session != null && session.IsNico;
        internal bool IsYouTube => session != null && session.IsYouTube;
        internal bool CommentsOn => session != null && session.CommentsOn;
        internal float Volume => volume;
        internal bool InPlaylist => playlist != null;
        internal string PlaylistName => playlist != null ? playlist.Name : null;
        internal string SavedPlaylistName =>
            Url.StartsWith(PlaylistPrefix) ? Url.Substring(PlaylistPrefix.Length) : null;
        /// <summary>URL入力欄・ファイル選択の初期値</summary>
        internal string InputDefault =>
            Url.StartsWith(PlaylistPrefix) ? (trackSource ?? "") : Url;
        /// <summary>今の曲・動画の表示名</summary>
        internal string NowLabel
        {
            get
            {
                if (playlist != null && order != null && pos >= 0 && pos < order.Count) return playlist.Items[order[pos]].Label;
                string t = session != null ? Playlists.CleanTitle(session.Title) : null;
                if (!string.IsNullOrEmpty(t)) return t;
                return string.IsNullOrEmpty(trackSource) ? "" : new Playlist.Entry { Source = trackSource }.Label;
            }
        }

        private void Awake()
        {
            var info = GetComponent<ItemInfo>();
            IsMusic = info != null && Plugin.IsMusicKey(info.itemKey);
            if (info != null) DeviceName = info.itemKey == "ws_VideoMonitorDJBooth" ? L.T("DJブース", "DJ Booth")
                : info.itemKey == "ws_VideoMonitorMiniCompo" ? L.T("ミニコンポ", "Mini Stereo") : (IsMusic ? L.T("音楽機器", "Music device") : L.T("モニター", "Monitor"));
            all.Add(this);
            Playlists.Changed += OnPlaylistSaved;
        }

        /// <summary>ウォークマン（持ち物の音楽プレーヤー）として使う</summary>
        internal void InitPortable()
        {
            IsMusic = true;
            IsPortable = true;
            DeviceName = L.T("ウォークマン", "Walkman");
        }

        private void Start()
        {
            volume = Plugin.DefaultVolume.Value;
            // ゲームのロード直後に置いてあった機器は、設定でオンなら前回の続きを自動で再生する
            if (!IsPortable && (IsMusic ? Plugin.MusicAutoPlayOnLoad.Value : Plugin.VideoAutoPlayOnLoad.Value))
                StartCoroutine(AutoPlay(Time.unscaledTime));
        }

        private IEnumerator AutoPlay(float createdAt)
        {
            // プレイヤーが現れる（島に入る）まで待つ。機器が見つかるのとどちらが先でもよいように
            float limit = Time.unscaledTime + 120f;
            while (Time.unscaledTime < limit)
            {
                var mn = Plugin.MN;
                if (mn != null && mn.gameMN != null && mn.gameMN.player != null && Plugin.LastSceneLoad > 0f) break;
                yield return new WaitForSecondsRealtime(1f);
            }
            // 島に入ったときから置いてあった機器だけ（あとから設置した機器は勝手に鳴らさない）
            if (Mathf.Abs(createdAt - Plugin.LastSceneLoad) > 90f) yield break;
            yield return new WaitForSecondsRealtime(3f);
            if (this == null || session != null || waitingUrl != null || string.IsNullOrEmpty(Url)) yield break;
            // 近くの機器はすぐ、遠い機器はプレイヤーが近づいたときに初めて読み込む（サイトへのアクセスとPCの負担を減らす）
            autoPending = true;
            Plugin.Log.LogInfo($"Auto play on load ({DeviceName}): waiting until the player is nearby: {Url}");
        }

        private bool autoPending;   // ロード後の自動再生：プレイヤーが近づくのを待っている

        private bool PlayerNearForAutoPlay()
        {
            if (!isActiveAndEnabled) return false;
            if (!Plugin.AutoPause.Value) return true; // 自動一時停止を使わない設定なら、距離に関係なく流す
            float d = PlayerDistance();
            return d >= 0f && d < Mathf.Max(5f, Plugin.AutoPauseDistance.Value) - 3f;
        }

        private void CheckAutoPlay()
        {
            if (!autoPending) return;
            if (session != null || waitingUrl != null || string.IsNullOrEmpty(Url) || StoppedByUser) { autoPending = false; return; }
            if (!PlayerNearForAutoPlay()) return;
            autoPending = false;
            Plugin.Log.LogInfo($"Auto play on load ({DeviceName}): {Url}");
            TogglePause();
        }

        private bool Build()
        {
            if (built) return true;
            var sprite = GetComponentInChildren<SpriteRenderer>(true);
            if (sprite == null)
            {
                Plugin.Log.LogWarning("monitor sprite not found on " + name);
                return false;
            }

            // 画面用の板ポリゴンを、モニター画像の子として画面位置に置く
            screen = new GameObject("VideoMonitorScreen");
            screen.layer = sprite.gameObject.layer;
            screen.transform.SetParent(sprite.transform, false);
            Vector2 img = Plugin.ImageSizePx.Value;
            Vector2 c = Plugin.ScreenCenterPx.Value;
            Vector2 s = Plugin.ScreenSizePx.Value;
            // スプライトはピボット中央・100px = 1単位
            screen.transform.localPosition = new Vector3((c.x - img.x / 2f) / 100f, (img.y / 2f - c.y) / 100f, -0.01f);
            screen.transform.localRotation = Quaternion.identity;
            screen.transform.localScale = new Vector3(s.x / 100f, s.y / 100f, 1f);

            var mf = screen.AddComponent<MeshFilter>();
            mesh = BuildQuad();
            mf.mesh = mesh;
            var mr = screen.AddComponent<MeshRenderer>();

            Shader shader = sprite.sharedMaterial != null ? sprite.sharedMaterial.shader : null;
            if (shader == null) shader = Shader.Find("Sprites/Default");
            screenMat = new Material(shader);
            screenMat.color = Color.white;
            litShader = shader;
            mr.sharedMaterial = screenMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.sortingLayerID = sprite.sortingLayerID;
            mr.sortingOrder = sprite.sortingOrder + 1;
            screen.SetActive(false);

            built = true;
            LoadDisplay();
            ApplyDisplay();
            return true;
        }

        // ---------- 画面の明るさ・オートグロウ ----------

        private void LoadDisplay()
        {
            dispLoaded = true;
            AutoGlow = Plugin.AutoGlowDefault.Value;
            Brightness = 1f;
            var v = Plugin.GetSavedUrl(DispKey);
            if (string.IsNullOrEmpty(v)) return;
            var p = v.Split('|');
            if (p.Length > 0) AutoGlow = p[0] == "1";
            if (p.Length > 1 && float.TryParse(p[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var b)) Brightness = Mathf.Clamp(b, 0.1f, 3f);
        }

        private void SaveDisplay() =>
            Plugin.SetSavedUrl(DispKey, (AutoGlow ? "1" : "0") + "|" + Brightness.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));

        /// <summary>
        /// オートグロウ：画面を光らせて、昼も夜も（周りの明るさに関係なく）同じ明るさで映す。
        /// ゲームは夜になると「環境光」を暗くするので、光の影響を受けない描き方に切り替える。
        /// 切り替えられない（もともと光の影響を受けない描き方だった）ときは、暗くなった分だけ明るくする。
        /// </summary>
        private void ApplyDisplay()
        {
            if (screenMat == null) return;
            if (!dispLoaded) LoadDisplay();
            if (glowShader == null) glowShader = Shader.Find("Sprites/Default");
            bool canSwitch = glowShader != null && litShader != null && glowShader != litShader;
            if (!shaderLogged)
            {
                shaderLogged = true;
                Plugin.Log.LogInfo($"screen shader: {(litShader != null ? litShader.name : "?")} / glow: {(canSwitch ? glowShader.name : "(compensate)")}");
            }
            float k = Brightness;
            if (AutoGlow)
            {
                if (canSwitch) { if (screenMat.shader != glowShader) screenMat.shader = glowShader; }
                else k *= AmbientCompensation();
            }
            else if (litShader != null && screenMat.shader != litShader) screenMat.shader = litShader;
            screenMat.color = new Color(k, k, k, 1f);
        }

        private static float AmbientCompensation()
        {
            float l = RenderSettings.ambientLight.grayscale;
            return 1f / Mathf.Clamp(l, 0.25f, 1f);
        }

        internal void ToggleAutoGlow()
        {
            if (!dispLoaded) LoadDisplay();
            AutoGlow = !AutoGlow;
            SaveDisplay();
            ApplyDisplay();
            Plugin.Message(AutoGlow ? L.T("オートグロウ: ON（周りが暗くても画面の明るさを保ちます）", "Auto glow: ON (keeps the screen bright even in the dark)") : L.T("オートグロウ: OFF", "Auto glow: OFF"));
        }

        internal void CycleBrightness()
        {
            if (!dispLoaded) LoadDisplay();
            float[] steps = { 0.5f, 0.75f, 1f, 1.25f, 1.5f };
            int idx = 0;
            for (int i = 0; i < steps.Length; i++)
                if (Brightness > steps[i] - 0.01f) idx = i;
            Brightness = steps[(idx + 1) % steps.Length];
            SaveDisplay();
            ApplyDisplay();
            Plugin.Message(L.T($"画面の明るさ {Mathf.RoundToInt(Brightness * 100)}%", $"Screen brightness {Mathf.RoundToInt(Brightness * 100)}%"));
        }

        // ---------- ○秒後に再生／一時停止 ----------

        internal void ToggleDelayed()
        {
            float sec = Mathf.Max(1f, Plugin.DelaySeconds.Value);
            if (DelayActive)
            {
                delayAt = -1f;
                Plugin.Message(L.T("予約を取り消しました", "Timer canceled"));
                return;
            }
            if (!IsPlaying && session == null && waitingUrl == null && string.IsNullOrEmpty(Url))
            {
                Plugin.Message(L.T("再生するものが選ばれていません", "Nothing is selected to play"));
                return;
            }
            delayPlay = !IsPlaying;
            delayAt = Time.unscaledTime + sec;
            Plugin.Log.LogInfo($"{DeviceName}: {(delayPlay ? "play" : "pause")} in {sec:0.#}s");
            Plugin.Message(L.T($"{Mathf.RoundToInt(sec)}秒後に{(delayPlay ? "再生" : "一時停止")}します", $"{(delayPlay ? "Playing" : "Pausing")} in {Mathf.RoundToInt(sec)} seconds"));
        }

        private void CheckDelayed()
        {
            if (delayAt <= 0f || Time.unscaledTime < delayAt) return;
            delayAt = -1f;
            Plugin.Log.LogInfo($"{DeviceName}: delayed {(delayPlay ? "play" : "pause")}");
            if (delayPlay != IsPlaying) TogglePause();
        }

        private static Mesh BuildQuad()
        {
            var m = new Mesh();
            m.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, -0.5f, 0),
                new Vector3(-0.5f, 0.5f, 0), new Vector3(0.5f, 0.5f, 0)
            };
            m.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
            m.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            m.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        // ブラウザの映像は上下が逆なので、UVを反転して貼る
        private void SetFlip(bool flip)
        {
            if (mesh == null || flip == flipped) return;
            flipped = flip;
            mesh.uv = flip
                ? new[] { new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 0), new Vector2(1, 0) }
                : new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
        }

        /// <summary>プレイヤーとの距離。分からなければ -1</summary>
        internal float PlayerDistance()
        {
            if (IsPortable) return 0f; // 持ち歩いているので、いつもすぐそば
            var lp = Plugin.ListenPosition();
            return lp.HasValue ? Vector3.Distance(lp.Value, transform.position) : -1f;
        }

        /// <summary>このモニターから聞こえるべき音量（無効なモニターは0）</summary>
        internal float ListenVolume()
        {
            if (!isActiveAndEnabled) return 0f;
            float v = volume;
            float d = PlayerDistance();
            if (d >= 0f)
            {
                float near = Plugin.HearNear.Value, far = Mathf.Max(near + 0.1f, Plugin.HearFar.Value);
                v *= 1f - Mathf.Clamp01((d - near) / (far - near));
            }
            return v;
        }

        // ---------- 操作 ----------

        /// <summary>URL入力・ファイル選択からの再生（1曲 / 1本だけ）</summary>
        internal void PlayUrl(string input)
        {
            autoPending = false;
            // プレイリストの再生中は、プレイリストを続ける
            //  - 選んだ曲がプレイリストにあれば、その曲へ移る（終わったらその次の曲）
            //  - 無ければ、その曲を挟んで流し、終わったらプレイリストの続き（今の曲の次）へ
            // 1曲だけの再生に戻したいときは「プレイリスト再生をやめる」を使う
            if (playlist != null && order != null && order.Count > 0 && !listFinished)
            {
                int idx = playlist.Items.FindIndex(e => SameSource(e.Source, input));
                if (idx >= 0)
                {
                    int at = order.IndexOf(idx);
                    pos = at >= 0 ? at : pos;
                    fails = 0;
                    Plugin.Log.LogInfo($"Playlist '{playlist.Name}': jump to {pos + 1}/{order.Count}");
                    PlayCurrent();
                    return;
                }
                Plugin.Log.LogInfo($"Playlist '{playlist.Name}': extra track (then continue): {input}");
                Plugin.Message(L.T("この1曲のあと、プレイリストの続きを流します", "After this song, the playlist will continue"));
                extraTrack = StartSource(input, save: false);
                if (!extraTrack && !lastStartRefused) OnTrackFailed();
                return;
            }
            playlist = null; // この1曲だけ
            StartSource(input, save: true);
        }

        private bool extraTrack;   // プレイリストの途中に挟んだ1曲（終わったら続きへ）

        /// <summary>同じ曲か（YouTube・ニコニコは動画ID、ファイルはフルパスで比べる）</summary>
        private bool SameSource(string a, string b)
        {
            var ka = Plugin.Resolve(a, out string ra, IsMusic);
            var kb = Plugin.Resolve(b, out string rb, IsMusic);
            if (ka != kb) return false;
            if (ka == Plugin.SourceKind.Web)
                return SessionManager.WebKey(ra, out _, out _) == SessionManager.WebKey(rb, out _, out _);
            if (ka == Plugin.SourceKind.File || ka == Plugin.SourceKind.NotFound)
                return SessionManager.FileKey(ra) == SessionManager.FileKey(rb);
            return string.Equals(ra, rb, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>プレイリスト再生をやめて、1曲だけの再生に戻す（今の曲は最後まで流れる）</summary>
        internal void LeavePlaylist()
        {
            if (playlist == null) return;
            Plugin.Log.LogInfo($"Playlist '{playlist.Name}' left (single track mode)");
            playlist = null;
            extraTrack = false;
            listFinished = false;
            if (!string.IsNullOrEmpty(trackSource)) SaveUrl(trackSource);
            Plugin.Message(L.T("プレイリスト再生をやめました（今の" + Unit + "は最後まで流れます）", "Stopped the playlist (the current " + Unit + " will play to the end)"));
        }

        /// <summary>再生を始める。始められなかったら false</summary>
        private bool StartSource(string input, bool save)
        {
            lastStartRefused = false;
            var kind = Plugin.Resolve(input, out string resolved, IsMusic);
            Plugin.Log.LogInfo($"PlayUrl: input=\"{input}\" kind={kind} resolved=\"{resolved}\"");
            switch (kind)
            {
                case Plugin.SourceKind.Empty:
                    if (!InPlaylist) Plugin.Message(L.T("URLかファイル名を入力してください", "Please enter a URL or file name"));
                    return false;
                case Plugin.SourceKind.NotFound:
                    if (!InPlaylist) Plugin.Message(L.T("ファイルが見つかりません: ", "File not found: ") + resolved);
                    return false;
            }
            if (!IsMusic && !Build()) return false;
            if (save) SaveUrl(input.Trim());
            Detach();
            trackSource = input.Trim();
            titleSaved = false;

            switch (kind)
            {
                case Plugin.SourceKind.Web:
                {
                    string key = SessionManager.WebKey(resolved, out bool nico, out bool yt);
                    if (Private)
                    {
                        string mkey = MusicKey(key);
                        bool audio = IsMusic;
                        Attach(SessionManager.Acquire(mkey, Session.Category.Online,
                            () => new BrowserSession(mkey, resolved, nico, yt, audioOnly: audio, managed: true), this));
                    }
                    else
                    {
                        Attach(SessionManager.Acquire(key, Session.Category.Online,
                            () => new BrowserSession(key, resolved, nico, yt), this));
                    }
                    break;
                }
                case Plugin.SourceKind.Http:
                    if (Plugin.DownloadDirectLinks.Value) { RequestDownload(resolved); return true; }
                    AttachStream(resolved);
                    break;
                default:
                    AttachFile(resolved);
                    break;
            }
            if (session == null) lastStartRefused = true;
            return session != null;
        }

        // 音楽機器・プレイリスト再生中のモニターは、同じ曲でもほかの機器と共有しない（プレイリストがそれぞれ進むため）
        private bool Private => IsMusic || playlist != null;
        private string Unit => IsMusic ? L.T("曲", "song") : L.T("動画", "video");
        private string MusicKey(string key) => "m" + GetInstanceID() + "|" + key;

        private void AttachFile(string path)
        {
            if (IsMusic)
            {
                string mkey = MusicKey(SessionManager.FileKey(path));
                Attach(SessionManager.Acquire(mkey, Session.Category.Local, () => new AudioSession(mkey, path), this));
                return;
            }
            if (playlist != null)
            {
                string pkey = MusicKey(SessionManager.FileKey(path));
                Attach(SessionManager.Acquire(pkey, Session.Category.Local,
                    () => new VideoSession(pkey, path, isStream: false, managed: true), this));
                return;
            }
            string key = SessionManager.FileKey(path);
            Attach(SessionManager.Acquire(key, Session.Category.Local,
                () => new VideoSession(key, path, isStream: false), this));
        }

        private void AttachStream(string url)
        {
            if (IsMusic)
            {
                string mkey = MusicKey("http:" + url);
                Attach(SessionManager.Acquire(mkey, Session.Category.Online, () => new AudioSession(mkey, url), this));
                return;
            }
            if (playlist != null)
            {
                string pkey = MusicKey("http:" + url);
                Attach(SessionManager.Acquire(pkey, Session.Category.Online,
                    () => new VideoSession(pkey, url, isStream: true, managed: true), this));
                return;
            }
            string key = "http:" + url;
            Attach(SessionManager.Acquire(key, Session.Category.Online,
                () => new VideoSession(key, url, isStream: true), this));
        }

        private void RequestDownload(string url)
        {
            int token = ++waitToken;
            waitingUrl = url;
            Downloader.Request(url, (result, info) =>
            {
                if (this == null || token != waitToken) return; // その間に停止・別の動画に変わった
                waitToken++;
                waitingUrl = null;
                switch (result)
                {
                    case Downloader.Result.Ok:
                        AttachFile(info);
                        if (session == null && InPlaylist) StopPlaylist(null); // 上限で断られた
                        break;
                    default:
                        // 失敗したら、直接再生や変換で取りに行き直すことはしない（アクセスは1回だけ）
                        Plugin.Log.LogWarning($"Download {result}: {info}");
                        if (InPlaylist) { OnTrackFailed(); break; }
                        Plugin.Message(result == Downloader.Result.Failed ? L.T("ダウンロードできませんでした: ", "Could not download: ") + info : info);
                        break;
                }
            });
        }

        private void Attach(Session s)
        {
            session = s;
            if (s != null) MarkStopped(false);
        }

        /// <summary>このモニターを今の再生から外す（他のモニターが見ていれば再生は続く）</summary>
        private void Detach()
        {
            waitToken++;
            waitingUrl = null;
            if (session != null)
            {
                SessionManager.Release(session, this);
                session = null;
            }
            if (screen != null) screen.SetActive(false);
        }

        internal void TogglePause()
        {
            autoPending = false;
            Plugin.Log.LogInfo($"TogglePause: session={(session != null ? session.Key : "none")} playing={IsPlaying} saved=\"{Url}\"");
            if (waitingUrl != null) { Plugin.Message(L.T("ダウンロード中です", "Downloading")); return; }
            if (session == null)
            {
                if (playlist != null)
                {
                    if (listFinished) RestartPlaylist();
                    else { fails = 0; PlayCurrent(); }
                    return;
                }
                string saved = Url;
                if (saved.StartsWith(PlaylistPrefix)) PlayPlaylist(saved.Substring(PlaylistPrefix.Length), resume: true);
                else if (!string.IsNullOrEmpty(saved)) PlayUrl(saved);
                else Plugin.Message(IsMusic ? L.T("先に曲かプレイリストを選んでください", "Choose a song or playlist first") : L.T("先にURLかプレイリストを選んでください", "Choose a URL or playlist first"));
                return;
            }
            if ((IsMusic || playlist != null) && (session.Ended || session.Failed))
            {
                // 1曲だけの再生が終わったあと：もう一度最初から
                if (playlist != null) { fails = 0; PlayCurrent(); }
                else if (!string.IsNullOrEmpty(trackSource)) StartSource(trackSource, save: false);
                return;
            }
            session.TogglePauseByUser();
        }

        /// <summary>停止：この動画を映している全モニターで止める</summary>
        internal void StopVideo()
        {
            autoPending = false;
            MarkStopped(true);
            waitToken++;
            waitingUrl = null;
            if (session == null) { if (screen != null) screen.SetActive(false); return; }
            int n = SessionManager.StopAll(session);
            session = null;
            if (screen != null) screen.SetActive(false);
            if (n > 1) Plugin.Message(L.T($"停止しました（この動画を映していた{n}台すべて）", $"Stopped (all {n} devices showing this video)"));
        }

        /// <summary>別のモニターで「停止」が押された</summary>
        internal void OnSessionStopped(Session s)
        {
            if (session != s) return;
            session = null;
            MarkStopped(true); // ほかの機器で「停止」された
            if (screen != null) screen.SetActive(false);
        }

        internal void CycleVolume()
        {
            float[] steps = { 1f, 0.6f, 0.3f, 0.1f, 0f };
            int idx = 0;
            for (int i = 0; i < steps.Length; i++)
                if (volume > steps[i] - 0.01f) { idx = i; break; }
            volume = steps[(idx + 1) % steps.Length];
            Plugin.Message(L.T($"音量 {Mathf.RoundToInt(volume * 100)}%", $"Volume {Mathf.RoundToInt(volume * 100)}%"));
        }

        internal void SkipAd() { if (session != null) session.SkipAd(); }

        // ---- シークバー ----
        internal float SeekPosition => session != null ? session.Position : 0f;
        internal float SeekDuration => session != null ? session.Duration : 0f;
        internal bool CanSeek => session != null && session.CanSeek;
        internal bool IsLive => session != null && session.IsLive;
        internal void SeekTo(float sec)
        {
            if (session == null || !session.CanSeek) return;
            Plugin.Log.LogInfo($"[{session.Key}] seek to {sec:0.0}s / {session.Duration:0.0}s");
            session.Seek(sec);
        }
        internal void ToggleComments() { if (session != null) session.ToggleComments(); }

        // ---------- プレイリスト（音楽機器） ----------

        /// <summary>名前のプレイリストを再生する。startIndex は最初に流す曲（-1 なら先頭・シャッフル時はランダム）</summary>
        internal void PlayPlaylist(string name, int startIndex = -1, bool resume = false)
        {
            autoPending = false;
            var p = Playlists.Load(name, !IsMusic);
            if (p == null) { Plugin.Message(L.T($"プレイリスト「{name}」が見つかりません", $"Playlist \"{name}\" not found")); return; }
            if (p.Items.Count == 0) { Plugin.Message(L.T($"プレイリストに{Unit}がありません", $"The playlist has no {Unit}s")); return; }
            playlist = p;
            listFinished = false;
            fails = 0;
            if (resume && startIndex < 0)
            {
                startIndex = SavedTrack(p);
                if (startIndex >= 0) Plugin.Log.LogInfo($"Playlist '{p.Name}': resume from track {startIndex + 1}");
            }
            BuildOrder(startIndex);
            SaveUrl(PlaylistPrefix + p.Name);
            Plugin.Log.LogInfo($"Playlist '{p.Name}' start ({p.Items.Count} tracks, shuffle={p.Shuffle}, repeat={p.Repeat})");
            PlayCurrent();
        }

        private void BuildOrder(int first)
        {
            int n = playlist.Items.Count;
            order = new List<int>(n);
            for (int i = 0; i < n; i++) order.Add(i);
            pos = 0;
            if (playlist.Shuffle)
            {
                var rnd = new System.Random();
                for (int i = n - 1; i > 0; i--) { int j = rnd.Next(i + 1); int t = order[i]; order[i] = order[j]; order[j] = t; }
                if (first >= 0 && first < n) { order.Remove(first); order.Insert(0, first); }
            }
            else if (first >= 0 && first < n) pos = first;
        }

        private void RestartPlaylist()
        {
            listFinished = false;
            fails = 0;
            BuildOrder(-1);
            PlayCurrent();
        }

        private void PlayCurrent()
        {
            if (playlist == null || order == null || order.Count == 0) return;
            if (pos < 0 || pos >= order.Count) pos = 0;
            listFinished = false;
            extraTrack = false;
            var e = playlist.Items[order[pos]];
            SaveTrack();
            Plugin.Log.LogInfo($"Playlist '{playlist.Name}' {pos + 1}/{order.Count}: {e.Source}");
            Plugin.Message($"♪ {pos + 1}/{order.Count}  {e.Label}");
            if (StartSource(e.Source, save: false)) return;
            if (lastStartRefused) { StopPlaylist(null); return; } // 同時再生の上限（メッセージは表示済み）
            OnTrackFailed();
        }

        /// <summary>次の曲へ（skip = ユーザーが「次の曲」を押した）</summary>
        private void Advance(bool skip)
        {
            if (!skip && playlist.Repeat == RepeatMode.One) { PlayCurrent(); return; }
            pos++;
            if (pos >= order.Count)
            {
                if (playlist.Repeat == RepeatMode.Off && !skip)
                {
                    StopPlaylist(L.T("プレイリストを最後まで再生しました", "Finished playing the playlist"));
                    return;
                }
                if (playlist.Repeat == RepeatMode.Off && skip)
                {
                    StopPlaylist(L.T($"プレイリストの最後の{Unit}でした", $"That was the last {Unit} in the playlist"));
                    return;
                }
                if (playlist.Shuffle) BuildOrder(-1);
                pos = 0;
            }
            PlayCurrent();
        }

        private void OnTrackEnded()
        {
            fails = 0;
            Advance(skip: false);
        }

        private void OnTrackFailed()
        {
            if (playlist == null) return;
            fails++;
            string label = order != null && pos >= 0 && pos < order.Count ? playlist.Items[order[pos]].Label : "";
            Plugin.Log.LogWarning($"Playlist '{playlist.Name}': skipped {label} (failures in a row: {fails})");
            int limit = Mathf.Min(3, order.Count);
            if (fails >= limit)
            {
                StopPlaylist(order.Count == 1 ? L.T($"この{Unit}は再生できませんでした", $"Could not play this {Unit}") : L.T($"続けて{fails}{(IsMusic ? "曲" : "本")}再生できなかったため、プレイリストを止めました", $"Stopped the playlist because {fails} {(IsMusic ? "songs" : "videos")} in a row could not be played"));
                return;
            }
            Plugin.Message(L.T($"再生できない{Unit}を飛ばしました: ", $"Skipped an unplayable {Unit}: ") + label);
            // 1曲リピートでも、再生できない曲は繰り返さずに次へ
            pos++;
            if (pos >= order.Count)
            {
                if (playlist.Repeat == RepeatMode.Off) { StopPlaylist(L.T("プレイリストを最後まで再生しました", "Finished playing the playlist")); return; }
                if (playlist.Shuffle) BuildOrder(-1);
                pos = 0;
            }
            PlayCurrent();
        }

        private void StopPlaylist(string message)
        {
            Detach();
            listFinished = true;
            pos = 0;
            if (message != null) Plugin.Message(message);
        }

        internal void Next()
        {
            if (playlist == null) { Plugin.Message(L.T("プレイリストの再生中に使えます", "Available while playing a playlist")); return; }
            if (listFinished) { RestartPlaylist(); return; }
            fails = 0;
            Advance(skip: true);
        }

        internal void Previous()
        {
            if (playlist == null) { Plugin.Message(L.T("プレイリストの再生中に使えます", "Available while playing a playlist")); return; }
            fails = 0;
            listFinished = false;
            pos = Mathf.Max(0, pos - 1);
            PlayCurrent();
        }

        private void Update()
        {
            CheckAutoPlay();
            CheckDelayed();
            if (session == null) return;
            // ネットの曲の題名がわかったら、プレイリストに書き残す
            if (playlist != null && !titleSaved && session is BrowserSession && session.IsPlaying)
            {
                string t = Playlists.CleanTitle(session.Title);
                if (!string.IsNullOrEmpty(t))
                {
                    titleSaved = true;
                    Playlists.RememberTitle(playlist.Name, trackSource, t, !IsMusic);
                }
            }
            if (playlist == null) return;
            if (extraTrack)
            {
                // 挟んだ1曲が終わった：プレイリストの続き（挟む前の曲の次）へ
                if (session.Ended || session.Failed)
                {
                    extraTrack = false;
                    fails = 0;
                    Advance(skip: true);
                }
                return;
            }
            if (session.Ended) OnTrackEnded();
            else if (session.Failed) OnTrackFailed();
        }

        // プレイリストが編集・保存された：再生中なら今の曲の位置を保ったまま反映する
        private void OnPlaylistSaved(string name, bool video)
        {
            if (this == null || playlist == null || playlist.Name != name || video == IsMusic) return;
            var p = Playlists.Load(name, video);
            if (p == null) return;
            string cur = order != null && pos >= 0 && pos < order.Count ? playlist.Items[order[pos]].Source : null;
            bool sameItems = p.Items.Count == playlist.Items.Count && p.Shuffle == playlist.Shuffle;
            if (sameItems)
                for (int i = 0; i < p.Items.Count; i++)
                    if (p.Items[i].Source != playlist.Items[i].Source) { sameItems = false; break; }
            var old = playlist;
            playlist = p;
            if (sameItems || p.Items.Count == 0) { if (p.Items.Count == 0) { order = new List<int>(); pos = 0; } return; }
            // 曲が増えた・減った・並べ替えた：今の曲を基準に順番を作り直す
            int idx = cur != null ? p.Items.FindIndex(x => x.Source == cur) : -1;
            if (p.Shuffle)
            {
                BuildOrder(idx);
                pos = 0;
            }
            else
            {
                BuildOrder(-1);
                pos = idx >= 0 ? idx : Mathf.Clamp(pos, 0, p.Items.Count - 1);
            }
        }

        /// <summary>再生中で、プレイヤーに音が聞こえている機器があるか（BGMを消す判定）</summary>
        internal static bool AnyAudible()
        {
            foreach (var v in all)
                if (v != null && v.IsPlaying && v.ListenVolume() > 0.02f) return true;
            return false;
        }

        internal static void OnPlaylistRenamed(string from, string to, bool video)
        {
            foreach (var v in all)
            {
                if (v == null || v.IsMusic == video) continue;
                if (v.playlist != null && v.playlist.Name == from) v.playlist.Name = to;
                if (v.Url == PlaylistPrefix + from) v.SaveUrl(PlaylistPrefix + to);
            }
        }

        internal static void OnPlaylistDeleted(string name, bool video)
        {
            foreach (var v in all)
            {
                if (v == null || v.IsMusic == video) continue;
                if (v.playlist != null && v.playlist.Name == name) v.playlist = null; // 今の曲は最後まで流す
                if (v.Url == PlaylistPrefix + name) v.SaveUrl("");
            }
        }

        /// <summary>ゲームの都合で一時停止する（ウォークマンを手放した・死んだなど）。止めたら true</summary>
        internal bool PauseByGame()
        {
            if (session == null || !session.IsPlaying || session.AutoPaused) return false;
            session.TogglePauseByUser();
            return true;
        }

        /// <summary>再生を止める（ロードし直したときのウォークマンなど）</summary>
        internal void StopQuietly()
        {
            Detach();
            // プレイリストは手放す。次に再生するときは保存したプレイリストを読み直し、最後に流していた曲から始める
            playlist = null;
            order = null;
            listFinished = false;
            pos = 0;
        }

        // ---------- 表示 ----------

        private void LateUpdate()
        {
            if (!built) return;
            // オートグロウ（明るさで補う方式のとき）：昼夜で環境光が変わるので、ときどき合わせ直す
            if (AutoGlow)
            {
                glowTimer -= Time.unscaledDeltaTime;
                if (glowTimer <= 0f) { glowTimer = 0.5f; ApplyDisplay(); }
            }
            bool show = session != null && session.HasFrame && session.Texture != null;
            if (show)
            {
                if (screenMat.mainTexture != session.Texture) screenMat.mainTexture = session.Texture;
                SetFlip(session.Flip);
            }
            if (screen.activeSelf != show) screen.SetActive(show);
        }

        // エリア移動などでモニターが無効になったら、すぐに自動一時停止を判定する
        private void OnDisable()
        {
            if (session != null) session.UpdateAutoPause(true);
        }

        private void OnDestroy()
        {
            all.Remove(this);
            Playlists.Changed -= OnPlaylistSaved;
            Detach();
            if (screenMat != null) Destroy(screenMat);
        }
    }

    internal static class Patches
    {
        private static VideoScreen current;
        private static PhotoFrame currentFrame;
        /// <summary>メニューを開いているモニター・音楽機器（シークバー用）。額縁のときは null</summary>
        internal static VideoScreen OpenScreen => current;

        // モニターを調べたときのメニューを独自のものに差し替える
        [HarmonyPrefix]
        [HarmonyPatch(typeof(UIManager), nameof(UIManager.PropPanelTypeChange))]
        private static bool PropPanelTypeChange_Prefix(UIManager __instance, InventorySlot tmpInv, GameObject other)
        {
            RestoreButtons(); // ほかの家具のメニューでは、ゲーム本来のボタン処理に戻す
            try
            {
                if (tmpInv != null || other == null) return true;
                var info = other.GetComponent<ItemInfo>();
                if (info == null) return true;
                bool isFrame = Plugin.IsFrameKey(info.itemKey);
                if (!isFrame && !Plugin.IsDeviceKey(info.itemKey)) return true;
                var mn = Plugin.MN;
                if (mn == null || mn.buildMN.tmpBuildManager != null) return true;

                if (isFrame)
                {
                    current = null;
                    currentFrame = other.GetComponent<PhotoFrame>() ?? other.AddComponent<PhotoFrame>();
                }
                else
                {
                    currentFrame = null;
                    current = other.GetComponent<VideoScreen>() ?? other.AddComponent<VideoScreen>();
                }
                // ゲーム本来の「サイズ変更」「位置調整」も使えるようにする
                canScale = other.GetComponent<BuildScaler>() != null;
                canMove = other.GetComponent<PositionEdit>() != null;
                mn.inventory.uiTarget = other;
                __instance.propActProgress = Plugin.PANEL_STATE;
                DrawButtons(__instance);
                __instance.PropPanelVisible(state: true, other.transform.position);
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("PropPanelTypeChange prefix: " + e);
                return true;
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(UIManager), nameof(UIManager.PropActionButton))]
        private static bool PropActionButton_Prefix(UIManager __instance, int id)
        {
            if (__instance.propActProgress != Plugin.PANEL_STATE) return true;
            try
            {
                if ((current == null && currentFrame == null) || id < 0 || id >= actions.Count) return false;
                var act = actions[id];
                Plugin.Log.LogInfo($"Monitor button {id} ({act})");
                // URL入力欄を開いたまま他のボタンを押したら、入力欄は確定せずに閉じる
                if (act == Act.Url && urlAsking) return false;
                if (act != Act.Url) CancelUrlAsk("other button");
                switch (act)
                {
                    case Act.PickImage: ImagePicker.Open(currentFrame); break;
                    case Act.SlideNext: currentFrame.NextSlide(1); break;
                    case Act.SlidePrev: currentFrame.NextSlide(-1); break;
                    case Act.SlidePause: currentFrame.TogglePause(); break;
                    case Act.SlideInterval: currentFrame.CycleInterval(); break;
                    case Act.SlideOrder: currentFrame.ToggleShuffle(); break;
                    case Act.FitMode: currentFrame.CycleMode(); break;
                    case Act.Trim: TrimWindow.Open(currentFrame); break;
                    case Act.ClearImage: currentFrame.Clear(); break;
                    case Act.BackColor: currentFrame.ToggleBack(); break;
                    case Act.Brightness: currentFrame.CycleBrightness(); break;
                    case Act.FollowDay: currentFrame.ToggleFollowDay(); break;
                    case Act.MatToggle: currentFrame.ToggleMat(); break;
                    case Act.Files: FilePicker.Open(current); break;
                    case Act.Playlist: PlaylistWindow.Open(current); break;
                    case Act.Next: current.Next(); break;
                    case Act.Prev: current.Previous(); break;
                    case Act.Url: __instance.StartCoroutine(AskUrl(__instance, current)); break;
                    case Act.Play: current.TogglePause(); break;
                    case Act.Stop: current.StopVideo(); break;
                    case Act.Volume: current.CycleVolume(); break;
                    case Act.Delay: current.ToggleDelayed(); break;
                    case Act.Glow: current.ToggleAutoGlow(); break;
                    case Act.Bright: current.CycleBrightness(); break;
                    case Act.SkipAd: current.SkipAd(); break;
                    case Act.Comments: current.ToggleComments(); break;
                    case Act.Scale:
                    case Act.Move:
                        // ゲーム本体の処理（サイズ変更 = 27, 物の位置調整 = 32）に任せる
                        __instance.propActProgress = 0;
                        __instance.propActionState[id] = act == Act.Scale ? 27 : 32;
                        return true;
                }
                DrawButtons(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("PropActionButton prefix: " + e);
            }
            return false;
        }

        // ゲームのメニューボタンの中には、押すと別の番号を伝えるものがある（7個目が6番ではなく5番になる）。
        // このMODのメニューを出している間だけ、各ボタンの処理を「自分の番号を伝える」ものに差し替え、
        // ほかのメニューに戻るときは元に戻す。
        private static readonly Dictionary<UnityEngine.UI.Button, UnityEngine.UI.Button.ButtonClickedEvent> savedClicks =
            new Dictionary<UnityEngine.UI.Button, UnityEngine.UI.Button.ButtonClickedEvent>();

        private static void RewireButtons(UIManager ui)
        {
            for (int i = 0; i < ui.propActionText.Length; i++)
            {
                var t = ui.propActionText[i];
                var btn = t != null ? t.transform.parent.GetComponent<UnityEngine.UI.Button>() : null;
                if (btn == null || savedClicks.ContainsKey(btn)) continue;
                savedClicks[btn] = btn.onClick;
                int idx = i;
                var ev = new UnityEngine.UI.Button.ButtonClickedEvent();
                ev.AddListener(() => ui.PropActionButton(idx));
                btn.onClick = ev;
            }
        }

        private static void RestoreButtons()
        {
            SeekBarUI.Hide(); // ほかの家具のメニューでは、シークバーを出さない
            if (savedClicks.Count == 0) return;
            foreach (var kv in savedClicks)
                if (kv.Key != null) kv.Key.onClick = kv.Value;
            savedClicks.Clear();
        }

        /// <summary>今押された（選択された）メニューボタンの番号。分からなければ -1</summary>
        private static int ClickedButtonIndex(UIManager ui)
        {
            try
            {
                if (ui.propActionText == null) return -1;
                // マウスで押したとき：カーソルの下にあるボタン
                Vector2 mouse = Input.mousePosition;
                for (int i = 0; i < ui.propActionText.Length; i++)
                {
                    var t = ui.propActionText[i];
                    var rt = t != null ? t.transform.parent as RectTransform : null;
                    if (rt == null || !rt.gameObject.activeInHierarchy) continue;
                    var canvas = rt.GetComponentInParent<Canvas>();
                    Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                    if (RectTransformUtility.RectangleContainsScreenPoint(rt, mouse, cam)) return i;
                }
                // キーボード・パッドで決定したとき：選択中のボタン
                var es = UnityEngine.EventSystems.EventSystem.current;
                var go = es != null ? es.currentSelectedGameObject : null;
                if (go == null) return -1;
                for (int i = 0; i < ui.propActionText.Length; i++)
                {
                    var t = ui.propActionText[i];
                    if (t == null) continue;
                    var btn = t.transform.parent;
                    if (btn != null && (go == btn.gameObject || go.transform.IsChildOf(btn))) return i;
                }
            }
            catch { }
            return -1;
        }

        private static float refreshTimer;
        private static bool lastPlaying, lastInPlaylist, lastDelay;

        // 再生状態が変わったらボタン表示（再生/一時停止）を更新
        internal static void RefreshIfOpen()
        {
            refreshTimer -= Time.unscaledDeltaTime;
            if (refreshTimer > 0f || (current == null && currentFrame == null)) return;
            refreshTimer = 0.3f;
            var mn = Plugin.MN;
            if (mn == null || mn.uiMN == null) return;
            var ui = mn.uiMN;
            if (ui.propActProgress != Plugin.PANEL_STATE || ui.propPanel == null || !ui.propPanel.activeSelf)
            {
                RestoreButtons();
                return;
            }
            if (current != null && (current.IsPlaying != lastPlaying || current.InPlaylist != lastInPlaylist
                                    || current.DelayActive || lastDelay))
            {
                lastPlaying = current.IsPlaying;
                lastInPlaylist = current.InPlaylist;
                lastDelay = current.DelayActive;
                DrawButtons(ui);
            }
        }

        private enum Act
        {
            Files, Url, Play, Stop, Volume, SkipAd, Comments, Scale, Move, Playlist, Next, Prev, Delay, Glow, Bright,
            PickImage, SlideNext, SlidePrev, SlidePause, SlideInterval, SlideOrder, FitMode, ClearImage, BackColor, MatToggle, Trim, Brightness, FollowDay
        }
        private static readonly List<Act> actions = new List<Act>();
        private static bool canScale, canMove;

        private static string GameText(UIManager ui, int textId, string fallback)
        {
            try
            {
                var t = Plugin.MN.textMN.actButtonTexts;
                if (t != null && textId < t.Length && !string.IsNullOrEmpty(t[textId])) return t[textId];
            }
            catch { }
            return fallback;
        }

        private static void DrawButtons(UIManager ui)
        {
            actions.Clear();
            var list = new List<string>();
            void Add(Act a, string label) { actions.Add(a); list.Add(label); }

            if (currentFrame != null)
            {
                var f = currentFrame;
                Add(Act.PickImage, L.T("画像を選ぶ", "Choose image"));
                if (f.IsSlideshow)
                {
                    Add(Act.SlideNext, L.T("次の画像", "Next image"));
                    Add(Act.SlidePrev, L.T("前の画像", "Previous image"));
                    Add(Act.SlidePause, f.Paused ? L.T("スライドショー再開", "Resume slideshow") : L.T("スライドショー一時停止", "Pause slideshow"));
                    Add(Act.SlideInterval, L.T("切り替え間隔: ", "Interval: ") + PhotoFrame.IntervalLabel(f.Interval));
                    Add(Act.SlideOrder, f.Shuffle ? L.T("順番: ランダム", "Order: random") : L.T("順番: 名前順", "Order: by name"));
                }
                Add(Act.FitMode, L.T("表示: ", "Display: ") + PhotoFrame.ModeLabel(f.Mode));
                Add(Act.MatToggle, f.NoMat ? L.T("白い縁: なし", "White mat: off") : L.T("白い縁: あり", "White mat: on"));
                if (f.ShownPath != null) Add(Act.Trim, f.HasCrop ? L.T("トリミング（設定済み）", "Trim (set)") : L.T("トリミング", "Trim"));
                Add(Act.BackColor, L.T("透過部分: ", "Transparent areas: ") + PhotoFrame.BackLabel(f.Back));
                Add(Act.Brightness, L.T($"明るさ: {f.Brightness}%", $"Brightness: {f.Brightness}%"));
                Add(Act.FollowDay, f.FollowDay ? L.T("昼夜の明るさ: 連動", "Day/night light: follow") : L.T("昼夜の明るさ: 固定", "Day/night light: fixed"));
                if (!string.IsNullOrEmpty(f.Source)) Add(Act.ClearImage, L.T("画像を外す", "Remove image"));
            }
            else
            {
            bool music = current != null && current.IsMusic;
            Add(Act.Files, music ? L.T("曲を選ぶ", "Choose song") : L.T("ファイルを選ぶ", "Choose file"));
            Add(Act.Url, L.T("URLを入力", "Enter URL"));
            Add(Act.Playlist, L.T("プレイリスト", "Playlist"));
            Add(Act.Play, current != null && current.IsPlaying ? L.T("一時停止", "Pause") : L.T("再生", "Play"));
            Add(Act.Stop, L.T("停止", "Stop"));
            if (current != null)
            {
                int sec = Mathf.RoundToInt(Mathf.Max(1f, Plugin.DelaySeconds.Value));
                Add(Act.Delay, current.DelayActive ? L.T($"予約取り消し（あと{current.DelayRemaining}秒）", $"Cancel timer ({current.DelayRemaining} sec left)")
                    : L.T($"{sec}秒後に{(current.IsPlaying ? "一時停止" : "再生")}", $"{(current.IsPlaying ? "Pause" : "Play")} in {sec} sec"));
            }
            if (current != null && current.InPlaylist) Add(Act.Next, music ? L.T("次の曲", "Next song") : L.T("次の動画", "Next video"));
            Add(Act.Volume, L.T($"音量 {Mathf.RoundToInt((current != null ? current.Volume : Plugin.DefaultVolume.Value) * 100)}%", $"Volume {Mathf.RoundToInt((current != null ? current.Volume : Plugin.DefaultVolume.Value) * 100)}%"));
            if (current != null && !music)
            {
                Add(Act.Glow, current.AutoGlow ? L.T("オートグロウ: ON", "Auto glow: ON") : L.T("オートグロウ: OFF", "Auto glow: OFF"));
                Add(Act.Bright, L.T($"画面の明るさ {Mathf.RoundToInt(current.Brightness * 100)}%", $"Screen brightness {Mathf.RoundToInt(current.Brightness * 100)}%"));
            }
            if (current != null && current.IsNico && !music) Add(Act.Comments, current.CommentsOn ? L.T("コメント: ON", "Comments: ON") : L.T("コメント: OFF", "Comments: OFF"));
            else if (current != null && current.IsYouTube) Add(Act.SkipAd, L.T("広告スキップ", "Skip ad"));
            }
            if (canScale) Add(Act.Scale, GameText(ui, 35, L.T("サイズ変更", "Resize")));
            if (canMove) Add(Act.Move, GameText(ui, 41, L.T("位置調整", "Adjust position")));

            string[] labels = list.ToArray();
            EnsureButtonCount(ui, labels.Length);
            // モニター・音楽機器のメニューの下にシークバーを出す（額縁では出さない）
            if (current != null) SeekBarUI.Show(ui);
            else SeekBarUI.Hide();
            RewireButtons(ui);
            for (int i = 0; i < ui.propActionText.Length; i++)
            {
                var btn = ui.propActionText[i].transform.parent.gameObject;
                if (i < labels.Length)
                {
                    ui.propActionText[i].text = labels[i];
                    if (ui.propActionState != null && i < ui.propActionState.Length) ui.propActionState[i] = 0;
                    btn.SetActive(true);
                }
                else btn.SetActive(false);
            }
        }

        // メニューのボタンが足りなければ、既存のボタンを複製して増やす
        private static void EnsureButtonCount(UIManager ui, int n)
        {
            int have = ui.propActionText.Length;
            if (have >= n || have == 0) return;
            Plugin.Log.LogInfo($"Adding prop buttons: {have} -> {n}");
            var texts = new List<TMPro.TextMeshProUGUI>(ui.propActionText);
            var states = new List<int>(ui.propActionState ?? new int[0]);
            while (states.Count < have) states.Add(0);

            var lastBtn = ui.propActionText[have - 1].transform.parent;
            Vector3 step = Vector3.zero;
            if (have >= 2)
                step = lastBtn.localPosition - ui.propActionText[have - 2].transform.parent.localPosition;
            bool hasLayout = lastBtn.parent != null
                && lastBtn.parent.GetComponent<UnityEngine.UI.LayoutGroup>() != null;

            for (int i = have; i < n; i++)
            {
                var clone = UnityEngine.Object.Instantiate(lastBtn.gameObject, lastBtn.parent);
                clone.name = "VideoMonitorPropButton" + i;
                clone.transform.SetSiblingIndex(lastBtn.GetSiblingIndex() + (i - have) + 1);
                if (!hasLayout) clone.transform.localPosition = lastBtn.localPosition + step * (i - have + 1);
                foreach (var comp in clone.GetComponentsInChildren<Component>(true))
                    if (comp != null && comp.GetType().Name.Contains("Locali")) UnityEngine.Object.Destroy(comp);
                var btn = clone.GetComponent<UnityEngine.UI.Button>();
                if (btn != null)
                {
                    int idx = i;
                    btn.onClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                    btn.onClick.AddListener(() => ui.PropActionButton(idx));
                }
                texts.Add(clone.GetComponentInChildren<TMPro.TextMeshProUGUI>(true));
                states.Add(0);
            }
            ui.propActionText = texts.ToArray();
            ui.propActionState = states.ToArray();
        }

        private static bool urlAsking;
        private static Action closeUrlField;

        // 入力欄を確定せずに閉じる（他のボタン・メニューを閉じたとき）
        private static void CancelUrlAsk(string reason)
        {
            if (!urlAsking) return;
            urlAsking = false;
            try { closeUrlField?.Invoke(); } catch (Exception e) { Plugin.Log.LogError("CancelUrlAsk: " + e); }
            closeUrlField = null;
            Plugin.Log.LogInfo($"URL input cancelled ({reason})");
        }

        private static bool PanelOpenFor(UIManager ui, VideoScreen target)
        {
            return ui.propActProgress == Plugin.PANEL_STATE && ui.propPanel != null
                && ui.propPanel.activeSelf && current == target;
        }

        // 看板の文字入力と同じ入力欄を使ってURLを受け取る
        internal static IEnumerator AskUrl(UIManager ui, VideoScreen target)
        {
            var mn = Plugin.MN;
            var field = ui.mainInputField;
            if (field == null)
            {
                Plugin.Log.LogError("mainInputField not found");
                yield break;
            }
            int oldLimit = field.characterLimit;
            var oldLineType = field.lineType;
            field.characterLimit = 0; // 看板用の文字数制限で長いURLが切れないように
            field.lineType = TMPro.TMP_InputField.LineType.SingleLine;

            bool submitted = false, cancelled = false;
            UnityEngine.Events.UnityAction<string> onSubmit = _ => submitted = true;
            field.onSubmit.AddListener(onSubmit);

            urlAsking = true;
            closeUrlField = () =>
            {
                field.onSubmit.RemoveListener(onSubmit);
                field.gameObject.SetActive(false);
                field.characterLimit = oldLimit;
                field.lineType = oldLineType;
                Plugin.SetGameControl(true);
            };

            mn.gameMN.Controlable(state: false);
            field.gameObject.SetActive(true);
            field.text = target.InputDefault;
            field.ActivateInputField();
            Plugin.Log.LogInfo($"URL input opened (limit was {oldLimit})");
            yield return null;

            string text = field.text;
            bool seenPanel = false;
            while (urlAsking && field.gameObject.activeSelf && !submitted)
            {
                text = field.text;
                if (Input.GetKeyDown(KeyCode.Escape)) { cancelled = true; break; }
                if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) { submitted = true; break; }
                // モニターのメニューが閉じられた（または別のモニターに切り替わった）ら確定せずに閉じる
                if (PanelOpenFor(ui, target)) seenPanel = true;
                else if (seenPanel) { CancelUrlAsk("menu closed"); break; }
                yield return null;
            }
            if (!urlAsking) yield break; // CancelUrlAsk で閉じ済み
            if (!string.IsNullOrEmpty(field.text)) text = field.text;

            urlAsking = false;
            closeUrlField?.Invoke();
            closeUrlField = null;

            // 入力欄が別の方法（OKボタンなど）で閉じられた場合も、Esc 以外は確定扱いにする
            Plugin.Log.LogInfo($"URL input closed: submitted={submitted} cancelled={cancelled} text=\"{text}\"");
            if (!cancelled && target != null) target.PlayUrl(text);
        }
    }
}
