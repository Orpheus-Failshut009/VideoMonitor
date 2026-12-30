using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.Networking;

namespace VideoMonitor
{
    /// <summary>
    /// YouTube / ニコニコ用の「画面に出ないブラウザ」(Electron) を管理する。
    ///  - 初回に Electron 本体を GitHub から自動ダウンロードして展開
    ///  - ゲーム起動中に1つだけ起動し、モニター1台につきブラウザのウィンドウを1つ使う
    ///  - 映像フレームは TCP(127.0.0.1) で受け取り、各モニターのテクスチャに転送する
    /// </summary>
    public class BrowserHost : MonoBehaviour
    {
        internal enum HostState { Idle, Downloading, Extracting, Starting, Connected, Failed }

        internal static BrowserHost Instance;
        internal static HostState State = HostState.Idle;
        internal static float DownloadProgress;

        // ---------- 受信した映像フレーム ----------
        internal class Frame
        {
            public readonly object Lock = new object();
            public byte[] Writing, Ready, Reading;
            public int ReadyW, ReadyH, ReadingW, ReadingH;
            public bool HasNew;
        }

        [Serializable]
        public class Msg
        {
            public string type;
            public bool hasVideo, playing, paused, ad, skip, ok;
            public string title, desc, url, msg, version, chrome;
            public int code;
            public float t, d;
        }

        private static readonly Dictionary<int, Frame> frames = new Dictionary<int, Frame>();
        private static readonly Queue<KeyValuePair<int, string>> inbox = new Queue<KeyValuePair<int, string>>();
        private static readonly List<KeyValuePair<int, string>> pending = new List<KeyValuePair<int, string>>();
        internal static event Action<int, Msg> OnMessage;

        private TcpListener listener;
        private TcpClient client;
        private NetworkStream stream;
        private readonly object sendLock = new object();
        private Process proc;
        private Thread readThread;
        private volatile bool connected;
        private float startTime;

        // 初期設定のバージョンは、公式の SHASUMS256.txt と照合済みのハッシュ値をここに固定しておく
        // （ダウンロード元が差し替えられても、偽物を使わないため）
        internal const string PinnedVersion = "44.5.1";
        private const string PinnedZipSha256 = "9b382492dcfee91f8f9e92c91f7972550a1b95d2299cac72279dab33a600d7db";
        private const string PinnedExeSha256 = "49b61a030a520fc36a4b8fa5cce53fb4e935a7bdbbe4b80e9222f598e49cc7fa";

        private static string ElectronVersion => Plugin.ElectronVersion.Value.Trim().TrimStart('v');
        private static string VerifiedMarker => Path.Combine(ElectronDir, "videomonitor-verified.txt");
        private static string BrowserRoot => Path.Combine(Plugin.PluginFolder, "browser");
        private static string ElectronDir => Path.Combine(BrowserRoot, "electron-" + ElectronVersion);
        private static string ElectronExe => Path.Combine(ElectronDir, "electron.exe");
        private static string AppDir => Path.Combine(Plugin.PluginFolder, "browser-app");

        private void Awake()
        {
            Instance = this;
            Application.quitting += Shutdown;
        }

        // ---------- 外部から使う ----------

        internal static void Send(int id, string cmdJson)
        {
            if (Instance == null) return;
            Instance.EnsureRunning();
            Instance.SendRaw(cmdJson, id);
        }

        internal static void Load(int id, string url, float volume, int loops, bool comments, bool audioOnly = false)
        {
            Send(id, "{\"cmd\":\"load\",\"id\":" + id + ",\"url\":" + Json(url)
                + ",\"audio\":" + (audioOnly ? "true" : "false")
                + ",\"volume\":" + volume.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                + ",\"loops\":" + loops
                + ",\"comments\":" + (comments ? "true" : "false") + "}");
        }

        internal static void Comments(int id, bool on)
        {
            if (Instance == null || State != HostState.Connected) return;
            Instance.SendRaw("{\"cmd\":\"comments\",\"id\":" + id + ",\"on\":" + (on ? "true" : "false") + "}");
        }

        internal static void Command(int id, string cmd)
        {
            if (Instance == null || State != HostState.Connected) return;
            Instance.SendRaw("{\"cmd\":\"" + cmd + "\",\"id\":" + id + "}");
        }

        /// <summary>再生位置（秒）へ飛ぶ</summary>
        internal static void Seek(int id, float sec)
        {
            if (Instance == null || State != HostState.Connected) return;
            Instance.SendRaw("{\"cmd\":\"seek\",\"id\":" + id + ",\"t\":"
                + sec.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "}");
        }

        internal static void Volume(int id, float v)
        {
            if (Instance == null || State != HostState.Connected) return;
            Instance.SendRaw("{\"cmd\":\"volume\",\"id\":" + id + ",\"v\":"
                + v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "}");
        }

        internal static void Close(int id)
        {
            // ブラウザの起動待ちの間に閉じられた場合、送る前の load を取り消す
            // （取り消さないと、起動後に読み込まれて音だけ流れ続ける）
            lock (pending) pending.RemoveAll(p => p.Key == id);
            if (Instance != null && Instance.connected)
                Instance.SendRaw("{\"cmd\":\"close\",\"id\":" + id + "}", id);
            lock (frames) frames.Remove(id);
        }

        /// <summary>新しいフレームがあれば取り出す（メインスレッド用）。使い終わったら何もしなくてよい。</summary>
        internal static bool TryTakeFrame(int id, out byte[] data, out int w, out int h)
        {
            data = null; w = h = 0;
            Frame f;
            lock (frames) { if (!frames.TryGetValue(id, out f)) return false; }
            lock (f.Lock)
            {
                if (!f.HasNew) return false;
                var tmp = f.Reading; f.Reading = f.Ready; f.Ready = tmp;
                f.ReadingW = f.ReadyW; f.ReadingH = f.ReadyH;
                f.HasNew = false;
                data = f.Reading; w = f.ReadingW; h = f.ReadingH;
                return data != null;
            }
        }

        internal static string Json(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        // ---------- 起動まわり ----------

        private void SendRaw(string json, int id = -1)
        {
            if (!connected)
            {
                lock (pending) pending.Add(new KeyValuePair<int, string>(id, json));
                return;
            }
            try
            {
                var b = Encoding.UTF8.GetBytes(json + "\n");
                lock (sendLock) stream.Write(b, 0, b.Length);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("browser send failed: " + e.Message);
                Disconnect();
            }
        }

        private void EnsureRunning()
        {
            if (State == HostState.Downloading || State == HostState.Extracting
                || State == HostState.Starting || State == HostState.Connected) return;
            StartCoroutine(StartRoutine());
        }

        private IEnumerator StartRoutine()
        {
            if (!Directory.Exists(AppDir) || !File.Exists(Path.Combine(AppDir, "main.js")))
            {
                Fail(L.T("browser-app フォルダが見つかりません: ", "browser-app folder not found: ") + AppDir);
                yield break;
            }
            // 検証済みの印が無い（以前のバージョンで入れたものなど）→ 中身を確かめる
            if (File.Exists(ElectronExe) && !File.Exists(VerifiedMarker))
            {
                bool ok = false;
                if (ElectronVersion == PinnedVersion)
                {
                    string h = null;
                    var t = new Thread(() => h = Sha256(ElectronExe)) { IsBackground = true };
                    t.Start();
                    while (t.IsAlive) yield return null;
                    ok = h == PinnedExeSha256;
                    Plugin.Log.LogInfo($"Existing browser check: {(ok ? "OK" : "mismatch " + h)}");
                    if (ok) WriteMarker("exe " + h);
                }
                if (!ok)
                {
                    Plugin.Message(L.T("ブラウザ部品を確認できなかったので、取り直します", "Could not verify the browser component, downloading it again"));
                    try { Directory.Delete(ElectronDir, true); } catch (Exception e) { Plugin.Log.LogWarning("delete failed: " + e.Message); }
                }
            }
            if (!File.Exists(ElectronExe))
            {
                yield return Download();
                if (State == HostState.Failed) yield break;
            }
            StartProcess();
        }

        private IEnumerator Download()
        {
            State = HostState.Downloading;
            DownloadProgress = 0f;
            Directory.CreateDirectory(BrowserRoot);
            string ver = ElectronVersion;
            string url = $"https://github.com/electron/electron/releases/download/v{ver}/electron-v{ver}-win32-x64.zip";
            string zip = Path.Combine(BrowserRoot, $"electron-v{ver}.zip");
            string part = zip + ".part";
            Plugin.Log.LogInfo("Downloading browser: " + url);
            Plugin.Message(L.T("ブラウザ部品をダウンロードします（約120MB・初回のみ）", "Downloading the browser component (about 120 MB, first time only)"));

            using (var req = UnityWebRequest.Get(url))
            {
                req.downloadHandler = new DownloadHandlerFile(part) { removeFileOnAbort = true };
                req.timeout = 0;
                var op = req.SendWebRequest();
                float msgTimer = 0f;
                while (!op.isDone)
                {
                    DownloadProgress = req.downloadProgress;
                    msgTimer -= Time.unscaledDeltaTime;
                    if (msgTimer <= 0f)
                    {
                        msgTimer = 3f;
                        Plugin.Message(L.T($"ブラウザ部品をダウンロード中… {Mathf.RoundToInt(DownloadProgress * 100)}%（初回のみ）", $"Downloading the browser component... {Mathf.RoundToInt(DownloadProgress * 100)}% (first time only)"));
                    }
                    yield return null;
                }
                if (req.result != UnityWebRequest.Result.Success)
                {
                    Fail(L.T("ダウンロードに失敗しました: ", "Download failed: ") + req.error);
                    yield break;
                }
            }

            // ---- 正しいファイルか確認（公式のハッシュ値と照合） ----
            string expected = null;
            if (ver == PinnedVersion) expected = PinnedZipSha256;
            else
            {
                string sumsUrl = $"https://github.com/electron/electron/releases/download/v{ver}/SHASUMS256.txt";
                using (var sreq = UnityWebRequest.Get(sumsUrl))
                {
                    yield return sreq.SendWebRequest();
                    if (sreq.result == UnityWebRequest.Result.Success)
                    {
                        string want = $"electron-v{ver}-win32-x64.zip";
                        foreach (var line in sreq.downloadHandler.text.Split('\n'))
                        {
                            var parts = line.Trim().Split(new[] { ' ' }, 2);
                            if (parts.Length == 2 && parts[1].Trim().TrimStart('*') == want) { expected = parts[0].ToLowerInvariant(); break; }
                        }
                    }
                }
            }
            string actual = null;
            var ht = new Thread(() => { try { actual = Sha256(part); } catch { } }) { IsBackground = true };
            ht.Start();
            while (ht.IsAlive) yield return null;
            if (expected == null || actual != expected)
            {
                try { File.Delete(part); } catch { }
                Plugin.Log.LogError($"Browser download verification failed (expected {expected ?? "unknown"}, got {actual})");
                Fail(L.T("ダウンロードしたブラウザ部品が正しいものか確認できなかったので、使いません", "Could not verify the downloaded browser component, so it will not be used"));
                yield break;
            }
            Plugin.Log.LogInfo("Browser download verified (sha256 " + actual + ")");

            State = HostState.Extracting;
            Plugin.Message(L.T("ブラウザ部品を展開しています…", "Extracting the browser component..."));
            string tmpDir = ElectronDir + ".tmp";
            string error = null;
            var t = new Thread(() =>
            {
                try
                {
                    if (File.Exists(zip)) File.Delete(zip);
                    File.Move(part, zip);
                    if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
                    ZipFile.ExtractToDirectory(zip, tmpDir);
                    if (Directory.Exists(ElectronDir)) Directory.Delete(ElectronDir, true);
                    Directory.Move(tmpDir, ElectronDir);
                    File.Delete(zip);
                }
                catch (Exception e) { error = e.Message; }
            }) { IsBackground = true };
            t.Start();
            while (t.IsAlive) yield return null;
            if (error != null || !File.Exists(ElectronExe))
            {
                Fail(L.T("展開に失敗しました: ", "Extraction failed: ") + (error ?? L.T("electron.exe がありません", "electron.exe is missing")));
                yield break;
            }
            WriteMarker("zip " + actual);
            Plugin.Log.LogInfo("Browser installed: " + ElectronDir);
        }

        private static string Sha256(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                var b = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                foreach (var x in b) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }

        private static void WriteMarker(string info)
        {
            try { File.WriteAllText(VerifiedMarker, $"verified {DateTime.Now:yyyy-MM-dd HH:mm} {info}\n"); }
            catch (Exception e) { Plugin.Log.LogWarning("marker write failed: " + e.Message); }
        }

        private void StartProcess()
        {
            State = HostState.Starting;
            startTime = Time.unscaledTime;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;

                string args = $"\"{AppDir}\" --vm-port={port} --vm-width={Plugin.BrowserWidth.Value} "
                            + $"--vm-height={Plugin.BrowserHeight.Value} --vm-fps={Plugin.BrowserFps.Value}";
                var psi = new ProcessStartInfo(ElectronExe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = ElectronDir,
                };
                // 他のElectronアプリ用の設定が紛れ込まないように
                psi.EnvironmentVariables.Remove("ELECTRON_RUN_AS_NODE");
                proc = Process.Start(psi);
                Plugin.Log.LogInfo($"Browser started (pid {proc.Id}, port {port})");

                var accept = new Thread(AcceptLoop) { IsBackground = true, Name = "VideoMonitor-accept" };
                accept.Start();
            }
            catch (Exception e)
            {
                Fail(L.T("ブラウザを起動できませんでした: ", "Could not start the browser: ") + e.Message);
            }
        }

        private void AcceptLoop()
        {
            try
            {
                client = listener.AcceptTcpClient();
                client.NoDelay = true;
                client.ReceiveBufferSize = 8 * 1024 * 1024;
                stream = client.GetStream();
                listener.Stop();
                connected = true;
                readThread = new Thread(ReadLoop) { IsBackground = true, Name = "VideoMonitor-read" };
                readThread.Start();
            }
            catch (Exception e)
            {
                if (State == HostState.Starting) Plugin.Log.LogWarning("accept failed: " + e.Message);
            }
        }

        private void ReadLoop()
        {
            var head = new byte[21];
            var jsonBuf = new byte[4096];
            try
            {
                while (connected)
                {
                    ReadExactly(head, 21);
                    if (head[0] != 'V' || head[1] != 'M' || head[2] != 'O' || head[3] != 'N')
                        throw new IOException("bad packet header");
                    int type = head[4];
                    int id = BitConverter.ToInt32(head, 5);
                    int w = BitConverter.ToInt32(head, 9);
                    int h = BitConverter.ToInt32(head, 13);
                    int len = BitConverter.ToInt32(head, 17);
                    if (len < 0 || len > 64 * 1024 * 1024) throw new IOException("bad length " + len);

                    if (type == 1)
                    {
                        Frame f;
                        lock (frames)
                        {
                            if (!frames.TryGetValue(id, out f)) { f = new Frame(); frames[id] = f; }
                        }
                        if (f.Writing == null || f.Writing.Length != len) f.Writing = new byte[len];
                        ReadExactly(f.Writing, len);
                        if (len != w * h * 4) continue;
                        lock (f.Lock)
                        {
                            var tmp = f.Ready; f.Ready = f.Writing; f.Writing = tmp;
                            f.ReadyW = w; f.ReadyH = h; f.HasNew = true;
                        }
                    }
                    else
                    {
                        if (jsonBuf.Length < len) jsonBuf = new byte[len];
                        ReadExactly(jsonBuf, len);
                        string s = Encoding.UTF8.GetString(jsonBuf, 0, len);
                        lock (inbox) inbox.Enqueue(new KeyValuePair<int, string>(id, s));
                    }
                }
            }
            catch (Exception e)
            {
                if (connected) Plugin.Log.LogWarning("browser connection closed: " + e.Message);
                connected = false;
            }
        }

        private void ReadExactly(byte[] buf, int n)
        {
            int off = 0;
            while (off < n)
            {
                int r = stream.Read(buf, off, n - off);
                if (r <= 0) throw new IOException("disconnected");
                off += r;
            }
        }

        private void Update()
        {
            if (State == HostState.Starting)
            {
                if (connected)
                {
                    State = HostState.Connected;
                    List<KeyValuePair<int, string>> q;
                    lock (pending) { q = new List<KeyValuePair<int, string>>(pending); pending.Clear(); }
                    foreach (var j in q) SendRaw(j.Value, j.Key);
                }
                else if (Time.unscaledTime - startTime > 30f || (proc != null && proc.HasExited))
                {
                    Fail(L.T("ブラウザが応答しません", "The browser is not responding") + (proc != null && proc.HasExited ? L.T($"（終了コード {proc.ExitCode}）", $" (exit code {proc.ExitCode})") : ""));
                }
            }
            else if (State == HostState.Connected && !connected)
            {
                Plugin.Message(L.T("ブラウザが終了しました。もう一度再生すると起動し直します", "The browser has closed. Play again to restart it"));
                Disconnect();
            }

            // 受信した状態メッセージを処理
            while (true)
            {
                KeyValuePair<int, string> m;
                lock (inbox)
                {
                    if (inbox.Count == 0) break;
                    m = inbox.Dequeue();
                }
                Msg msg = null;
                try { msg = JsonUtility.FromJson<Msg>(m.Value); } catch { }
                if (msg == null) continue;
                if (msg.type == "log") Plugin.Log.LogInfo("[browser] " + msg.msg);
                else if (msg.type == "hello") Plugin.Log.LogInfo($"Browser connected: Electron {msg.version}, Chrome {msg.chrome}");
                else if (msg.type == "error") Plugin.Log.LogWarning($"[browser {m.Key}] error {msg.code} {msg.desc} {msg.url}");
                OnMessage?.Invoke(m.Key, msg);
            }
        }

        private void Fail(string message)
        {
            Plugin.Log.LogError(message);
            Plugin.Message(message);
            Disconnect();
            State = HostState.Failed;
        }

        private void Disconnect()
        {
            connected = false;
            try { stream?.Close(); } catch { }
            try { client?.Close(); } catch { }
            try { listener?.Stop(); } catch { }
            try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
            stream = null; client = null; listener = null; proc = null;
            lock (pending) pending.Clear();
            lock (frames) frames.Clear();
            State = HostState.Idle;
        }

        private void Shutdown()
        {
            try { if (connected) SendRaw("{\"cmd\":\"quit\"}"); } catch { }
            Disconnect();
        }

        private void OnDestroy() => Shutdown();
    }
}
