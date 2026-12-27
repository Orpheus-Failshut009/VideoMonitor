using System.Collections.Generic;
using UnityEngine;

namespace VideoMonitor
{
    /// <summary>
    /// 動画・曲が聞こえる範囲にいる間だけ、ゲームのBGMを小さくして消す（約1秒でフェード）。
    /// ゲーム側の音量（設定・BGMの切り替えフェード）は変えずに、鳴らす直前（LateUpdate）だけ倍率をかけ、
    /// 次のフレームの最初（Update）で元に戻す。
    /// </summary>
    public class BgmDucker : MonoBehaviour
    {
        private class Applied { public AudioSource Src; public float Set; public float Base; }

        private readonly List<Applied> applied = new List<Applied>();
        private readonly List<AudioSource> bgms = new List<AudioSource>();
        private float factor = 1f;
        private float scanTimer;
        private bool lastWant;

        private void Update() => Restore();

        private void Restore()
        {
            foreach (var a in applied)
            {
                // ゲームがその間に音量を変えていなければ、元の音量に戻す
                if (a.Src != null && Mathf.Abs(a.Src.volume - a.Set) < 0.0001f) a.Src.volume = a.Base;
            }
            applied.Clear();
        }

        private void LateUpdate()
        {
            bool want = Plugin.MuteGameBgm.Value && VideoScreen.AnyAudible();
            if (want != lastWant)
            {
                lastWant = want;
                Plugin.Log.LogInfo(want ? "Game BGM muted (video/music audible)" : "Game BGM restored");
            }
            factor = Mathf.MoveTowards(factor, want ? 0f : 1f, Time.unscaledDeltaTime);
            if (factor >= 0.999f) return;

            scanTimer -= Time.unscaledDeltaTime;
            if (scanTimer <= 0f)
            {
                scanTimer = 0.5f;
                bgms.Clear();
                foreach (var s in FindObjectsOfType<AudioSource>())
                    if (s != null && s.gameObject.name == "BGM") bgms.Add(s);
            }
            foreach (var s in bgms)
            {
                if (s == null) continue;
                float b = s.volume;
                s.volume = b * factor;
                applied.Add(new Applied { Src = s, Set = s.volume, Base = b });
            }
        }

        private void OnDisable() => Restore();
    }
}
