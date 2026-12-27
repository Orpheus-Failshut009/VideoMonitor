using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace VideoMonitor
{
    /// <summary>
    /// Unityで直接再生できない動画（VP9のwebm、mkvなど）を ffmpeg で mp4 (H.264 + AAC) に変換する。
    /// 変換結果は cache フォルダに保存し、同じ動画は2回目から変換しない。
    /// </summary>
    internal static class Converter
    {
        internal enum JobState { Running, Done, Failed, Cancelled }

        internal class Job
        {
            public volatile JobState State = JobState.Running;
            public volatile int Percent;
            public string Output;
            public string Error;
            internal Process Proc;
            internal string Temp;

            public void Cancel()
            {
                if (State != JobState.Running) return;
                State = JobState.Cancelled;
                try { if (Proc != null && !Proc.HasExited) Proc.Kill(); } catch { }
            }
        }

        private static string Ext(string path)
        {
            try
            {
                string p = path;
                int q = p.IndexOf('?');
                if (q >= 0) p = p.Substring(0, q);
                return Path.GetExtension(p).TrimStart('.').ToLowerInvariant();
            }
            catch { return ""; }
        }

        internal static bool ShouldAlwaysConvert(string source)
        {
            string ext = Ext(source);
            if (ext.Length == 0) return false;
            foreach (var e in Plugin.AlwaysConvertExt.Value.Split(','))
                if (e.Trim().TrimStart('.').ToLowerInvariant() == ext) return true;
            return false;
        }

        /// <summary>元の動画に対応する変換済みファイルのパス（存在するとは限らない）</summary>
        internal static string CachedPath(string source, bool audio = false)
        {
            try
            {
                string key = source;
                bool isFile = !source.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                           && !source.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                if (isFile && File.Exists(source))
                {
                    var fi = new FileInfo(source);
                    key += "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                }
                string hash;
                using (var md5 = MD5.Create())
                {
                    var b = md5.ComputeHash(Encoding.UTF8.GetBytes(key));
                    var sb = new StringBuilder();
                    for (int i = 0; i < 6; i++) sb.Append(b[i].ToString("x2"));
                    hash = sb.ToString();
                }
                string name = isFile ? Path.GetFileNameWithoutExtension(source) : "web";
                foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
                if (name.Length > 40) name = name.Substring(0, 40);
                return Path.Combine(Plugin.CacheFolder, name + "_" + hash + (audio ? ".ogg" : ".mp4"));
            }
            catch
            {
                return null;
            }
        }

        internal static string FindFfmpeg()
        {
            var candidates = new List<string>();
            string cfg = (Plugin.FfmpegPath.Value ?? "").Trim().Trim('"');
            if (cfg.Length > 0)
                candidates.Add(Directory.Exists(cfg) ? Path.Combine(cfg, "ffmpeg.exe") : cfg);

            candidates.Add(Path.Combine(Plugin.PluginFolder, "ffmpeg.exe"));
            candidates.Add(Path.Combine(Plugin.PluginFolder, "ffmpeg", "bin", "ffmpeg.exe"));
            candidates.Add(Path.Combine(Plugin.PluginFolder, "ffmpeg", "ffmpeg.exe"));

            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "";
            if (local.Length > 0)
            {
                candidates.Add(Path.Combine(local, @"Microsoft\WinGet\Links\ffmpeg.exe"));
                try
                {
                    string pk = Path.Combine(local, @"Microsoft\WinGet\Packages");
                    if (Directory.Exists(pk))
                        foreach (var d in Directory.GetDirectories(pk, "*FFmpeg*"))
                            foreach (var f in Directory.GetFiles(d, "ffmpeg.exe", SearchOption.AllDirectories))
                                candidates.Add(f);
                }
                catch { }
            }
            string home = Environment.GetEnvironmentVariable("USERPROFILE") ?? "";
            if (home.Length > 0) candidates.Add(Path.Combine(home, @"scoop\shims\ffmpeg.exe"));
            candidates.Add(@"C:\ProgramData\chocolatey\bin\ffmpeg.exe");
            candidates.Add(@"C:\ffmpeg\bin\ffmpeg.exe");

            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                if (string.IsNullOrEmpty(dir)) continue;
                try { candidates.Add(Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe")); } catch { }
            }

            foreach (var c in candidates)
            {
                try { if (File.Exists(c)) return c; } catch { }
            }
            return null;
        }

        private static readonly Regex DurationRx = new Regex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
        private static readonly Regex TimeRx = new Regex(@"time=\s*(\d+):(\d+):(\d+(?:\.\d+)?)");

        private static double ToSeconds(Match m) =>
            int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60
            + double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);

        /// <param name="audio">true なら音声だけを ogg (Vorbis) に変換する（音楽機器用）</param>
        internal static Job Start(string ffmpeg, string source, bool audio = false)
        {
            var job = new Job();
            job.Output = CachedPath(source, audio);
            try
            {
                Directory.CreateDirectory(Plugin.CacheFolder);
                job.Temp = job.Output + ".part";
                if (File.Exists(job.Temp)) File.Delete(job.Temp);

                string args = audio
                    ? "-hide_banner -nostdin -y " +
                      $"-i \"{source}\" " +
                      "-vn -map 0:a:0 -c:a libvorbis -q:a 5 -ac 2 -f ogg " +
                      $"\"{job.Temp}\""
                    : "-hide_banner -nostdin -y " +
                    $"-i \"{source}\" " +
                    "-map 0:v:0 -map 0:a:0? " +
                    "-vf \"scale='min(1920,iw)':-2\" " +
                    "-c:v libx264 -preset veryfast -crf 22 -pix_fmt yuv420p " +
                    "-c:a aac -b:a 160k -ac 2 " +
                    "-movflags +faststart -f mp4 " +
                    $"\"{job.Temp}\"";
                Plugin.Log.LogInfo($"ffmpeg: {ffmpeg} {args}");

                var psi = new ProcessStartInfo(ffmpeg, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    StandardErrorEncoding = Encoding.UTF8,
                    StandardOutputEncoding = Encoding.UTF8,
                };
                var proc = new Process { StartInfo = psi };
                job.Proc = proc;
                proc.Start();

                var thread = new Thread(() => Watch(job)) { IsBackground = true, Name = "VideoMonitor-ffmpeg" };
                thread.Start();
            }
            catch (Exception e)
            {
                job.Error = e.Message;
                job.State = JobState.Failed;
            }
            return job;
        }

        private static void Watch(Job job)
        {
            var tail = new Queue<string>();
            double duration = 0;
            try
            {
                // 標準出力は使わないが、詰まらないように読み捨てる
                job.Proc.OutputDataReceived += (s, e) => { };
                job.Proc.BeginOutputReadLine();

                // ffmpeg の進捗は \r 区切りで出るので1文字ずつ読む
                var reader = job.Proc.StandardError;
                var line = new StringBuilder();
                int ch;
                while ((ch = reader.Read()) >= 0)
                {
                    if (ch != '\r' && ch != '\n') { line.Append((char)ch); continue; }
                    if (line.Length == 0) continue;
                    string l = line.ToString();
                    line.Length = 0;

                    tail.Enqueue(l);
                    while (tail.Count > 12) tail.Dequeue();

                    if (duration <= 0)
                    {
                        var dm = DurationRx.Match(l);
                        if (dm.Success) duration = ToSeconds(dm);
                    }
                    var tm = TimeRx.Match(l);
                    if (tm.Success && duration > 0)
                        job.Percent = Math.Max(0, Math.Min(99, (int)(ToSeconds(tm) / duration * 100)));
                }
                job.Proc.WaitForExit();

                if (job.State == JobState.Cancelled)
                {
                    TryDelete(job.Temp);
                    return;
                }
                if (job.Proc.ExitCode == 0 && File.Exists(job.Temp))
                {
                    if (File.Exists(job.Output)) File.Delete(job.Output);
                    File.Move(job.Temp, job.Output);
                    job.Percent = 100;
                    job.State = JobState.Done;
                }
                else
                {
                    job.Error = $"exit code {job.Proc.ExitCode}: " + string.Join(" | ", tail.ToArray());
                    TryDelete(job.Temp);
                    job.State = JobState.Failed;
                }
            }
            catch (Exception e)
            {
                if (job.State == JobState.Running)
                {
                    job.Error = e.Message;
                    job.State = JobState.Failed;
                }
                TryDelete(job.Temp);
            }
        }

        private static void TryDelete(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
