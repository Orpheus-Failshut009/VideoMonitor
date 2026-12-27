using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace VideoMonitor
{
    /// <summary>
    /// Windows のエクスプローラーと同じサムネイルを取り出す（IShellItemImageFactory）。
    /// Mono の COM 連携に頼らず、関数表を直接呼ぶ。STA の専用スレッドで動かす。
    /// 戻り値は RGBA32・下の行から（Unity の Texture2D にそのまま入れられる形）。
    /// </summary>
    internal static class ShellThumbnail
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAP
        {
            public int bmType, bmWidth, bmHeight, bmWidthBytes;
            public ushort bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IntPtr ppv);

        [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, int coInit);
        [DllImport("ole32.dll")] private static extern void CoUninitialize();
        [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int size, ref BITMAP bmp);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetImageFn(IntPtr self, SIZE size, int flags, out IntPtr hbitmap);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint ReleaseFn(IntPtr self);

        private static Guid IID_IShellItemImageFactory = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");

        private const int SIIGBF_BIGGERSIZEOK = 0x1;
        private const int SIIGBF_THUMBNAILONLY = 0x8;

        /// <summary>サムネイルを取り出す（作れなければ null）。少し時間がかかることがあるので、メインスレッド以外から呼ぶ</summary>
        internal static byte[] Get(string path, int size, out int width, out int height)
        {
            byte[] result = null;
            int w = 0, h = 0;
            Exception err = null;
            // シェルの COM は STA のスレッドで呼ぶのが安全
            var t = new Thread(() =>
            {
                try { result = GetOnThisThread(path, size, out w, out h); }
                catch (Exception e) { err = e; }
            });
            try { t.SetApartmentState(ApartmentState.STA); } catch { }
            t.IsBackground = true;
            t.Start();
            if (!t.Join(15000)) { width = height = 0; return null; }
            if (err != null) Plugin.Log.LogWarning("shell thumbnail failed: " + err.Message);
            width = w; height = h;
            return result;
        }

        private static byte[] GetOnThisThread(string path, int size, out int width, out int height)
        {
            width = height = 0;
            int hrInit = CoInitializeEx(IntPtr.Zero, 0x2 /* COINIT_APARTMENTTHREADED */);
            IntPtr factory = IntPtr.Zero, hbmp = IntPtr.Zero;
            try
            {
                var iid = IID_IShellItemImageFactory;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory) != 0 || factory == IntPtr.Zero) return null;
                IntPtr vtable = Marshal.ReadIntPtr(factory);
                var getImage = (GetImageFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size), typeof(GetImageFn));
                var sz = new SIZE { cx = size, cy = size };
                // 本物のサムネイル（動画のコマなど）が無ければ、ファイルのアイコンを使う
                if (getImage(factory, sz, SIIGBF_BIGGERSIZEOK | SIIGBF_THUMBNAILONLY, out hbmp) != 0 || hbmp == IntPtr.Zero)
                    if (getImage(factory, sz, SIIGBF_BIGGERSIZEOK, out hbmp) != 0 || hbmp == IntPtr.Zero) return null;

                var bm = new BITMAP();
                if (GetObject(hbmp, Marshal.SizeOf(typeof(BITMAP)), ref bm) == 0) return null;
                int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
                if (w <= 0 || h <= 0) return null;
                var bi = new BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                    biWidth = w,
                    biHeight = h,       // 正の値 = 下の行から（Unity と同じ）
                    biPlanes = 1,
                    biBitCount = 32,
                };
                var bgra = new byte[w * h * 4];
                IntPtr dc = GetDC(IntPtr.Zero);
                int lines;
                try { lines = GetDIBits(dc, hbmp, 0, (uint)h, bgra, ref bi, 0); }
                finally { ReleaseDC(IntPtr.Zero, dc); }
                if (lines == 0) return null;

                // BGRA → RGBA。透明度が全部 0 の画像は不透明として扱う
                bool anyAlpha = false;
                for (int i = 3; i < bgra.Length; i += 4) if (bgra[i] != 0) { anyAlpha = true; break; }
                var rgba = new byte[bgra.Length];
                for (int i = 0; i < bgra.Length; i += 4)
                {
                    byte a = anyAlpha ? bgra[i + 3] : (byte)255;
                    byte b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
                    // 透明度付きのアイコンは色に透明度が掛かっているので戻す
                    if (anyAlpha && a > 0 && a < 255)
                    {
                        r = (byte)Math.Min(255, r * 255 / a);
                        g = (byte)Math.Min(255, g * 255 / a);
                        b = (byte)Math.Min(255, b * 255 / a);
                    }
                    rgba[i] = r; rgba[i + 1] = g; rgba[i + 2] = b; rgba[i + 3] = a;
                }
                width = w; height = h;
                return rgba;
            }
            finally
            {
                if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
                if (factory != IntPtr.Zero)
                {
                    try
                    {
                        IntPtr vtable = Marshal.ReadIntPtr(factory);
                        var release = (ReleaseFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, 2 * IntPtr.Size), typeof(ReleaseFn));
                        release(factory);
                    }
                    catch { }
                }
                if (hrInit >= 0) CoUninitialize();
            }
        }
    }
}
