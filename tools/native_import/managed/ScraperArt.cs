using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;

namespace KNL.Import
{
    static class ScraperArt
    {
        const int W = 256;
        const int H = 360;
        const int Waterline = 252;

        [DllImport("knlcore")]
        static extern int knl_write_png_rgba(string path, int w, int h, byte[] rgba);

        struct RawImg { public int w, h; public byte[] rgba; }

        static byte[] ReadPackEntry(string packPath, string targetName)
        {
            if (!File.Exists(packPath)) return null;
            using (var fs = File.OpenRead(packPath))
            using (var br = new BinaryReader(fs))
            {
                if (fs.Length < 12) return null;
                byte[] magic = br.ReadBytes(4);
                if (magic[0] != 'K' || magic[1] != 'N' || magic[2] != 'L' || magic[3] != 'P') return null;
                br.ReadUInt32(); // version
                uint count = br.ReadUInt32();
                for (uint i = 0; i < count; i++)
                {
                    ushort nlen = br.ReadUInt16();
                    string name = Encoding.UTF8.GetString(br.ReadBytes(nlen));
                    ulong off = br.ReadUInt64();
                    uint len = br.ReadUInt32();
                    if (name == targetName)
                    {
                        fs.Position = (long)off;
                        return br.ReadBytes((int)len);
                    }
                }
            }
            return null;
        }

        static RawImg DecodeRaw(byte[] blob)
        {
            if (blob == null || blob.Length < 8) return default(RawImg);
            int off = 0;
            if (blob.Length >= 12 && blob[0] == 'K' && blob[1] == 'N' && blob[2] == 'L' && blob[3] == 'R') off = 4;
            int w = BitConverter.ToInt32(blob, off);
            int h = BitConverter.ToInt32(blob, off + 4);
            int need = w * h * 4;
            if (w <= 0 || h <= 0 || blob.Length < off + 8 + need) return default(RawImg);
            var px = new byte[need];
            Buffer.BlockCopy(blob, off + 8, px, 0, need);
            return new RawImg { w = w, h = h, rgba = px };
        }

        static void BlendPixel(byte[] buf, int x, int y, int r, int g, int b, int a)
        {
            if (x < 0 || x >= W || y < 0 || y >= H || a <= 0) return;
            int idx = (y * W + x) * 4;
            if (a >= 255)
            {
                buf[idx] = (byte)r; buf[idx + 1] = (byte)g; buf[idx + 2] = (byte)b; buf[idx + 3] = 255;
                return;
            }
            int ia = 255 - a;
            buf[idx] = (byte)((r * a + buf[idx] * ia) / 255);
            buf[idx + 1] = (byte)((g * a + buf[idx + 1] * ia) / 255);
            buf[idx + 2] = (byte)((b * a + buf[idx + 2] * ia) / 255);
            buf[idx + 3] = 255;
        }

        static void FillRect(byte[] buf, int x0, int y0, int x1, int y1, int r, int g, int b, int a)
        {
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    BlendPixel(buf, x, y, r, g, b, a);
        }

        static void FillTriangle(byte[] buf, int xTop, int yTop, int xLeft, int xRight, int yBot, int r, int g, int b)
        {
            int h = Math.Max(1, yBot - yTop);
            for (int y = yTop; y <= yBot; y++)
            {
                float t = (y - yTop) / (float)h;
                int xl = (int)Math.Round(xTop + (xLeft - xTop) * t);
                int xr = (int)Math.Round(xTop + (xRight - xTop) * t);
                for (int x = xl; x <= xr; x++) BlendPixel(buf, x, y, r, g, b, 255);
            }
        }

        static void FindBBox(RawImg img, int x0, int y0, int x1, int y1, out int bx0, out int by0, out int bx1, out int by1)
        {
            bx0 = x1; by0 = y1; bx1 = x0; by1 = y0;
            for (int y = y0; y < y1; y++)
            {
                int row = y * img.w;
                for (int x = x0; x < x1; x++)
                {
                    if (img.rgba[(row + x) * 4 + 3] > 0)
                    {
                        if (x < bx0) bx0 = x;
                        if (x > bx1) bx1 = x;
                        if (y < by0) by0 = y;
                        if (y > by1) by1 = y;
                    }
                }
            }
            if (bx0 > bx1) { bx0 = x0; bx1 = x1 - 1; by0 = y0; by1 = y1 - 1; }
        }

        static void BlitScaled(byte[] dst, RawImg src, int sx0, int sy0, int sw, int sh, int dx0, int dy0, int dw, int dh, bool nearest, bool shadow)
        {
            for (int dy = 0; dy < dh; dy++)
            {
                float fy = (dy + 0.5f) * sh / dh - 0.5f;
                int yA = Math.Max(0, Math.Min(sh - 1, nearest ? (int)((dy * sh) / dh) : (int)Math.Floor(fy)));
                int yB = Math.Min(sh - 1, yA + 1);
                float ty = nearest ? 0f : Math.Max(0f, fy - yA);
                for (int dx = 0; dx < dw; dx++)
                {
                    float fx = (dx + 0.5f) * sw / dw - 0.5f;
                    int xA = Math.Max(0, Math.Min(sw - 1, nearest ? (int)((dx * sw) / dw) : (int)Math.Floor(fx)));
                    int xB = Math.Min(sw - 1, xA + 1);
                    float tx = nearest ? 0f : Math.Max(0f, fx - xA);
                    int i00 = ((sy0 + yA) * src.w + (sx0 + xA)) * 4;
                    int r, g, b, a;
                    if (nearest)
                    {
                        r = src.rgba[i00]; g = src.rgba[i00 + 1]; b = src.rgba[i00 + 2]; a = src.rgba[i00 + 3];
                    }
                    else
                    {
                        int i10 = ((sy0 + yA) * src.w + (sx0 + xB)) * 4;
                        int i01 = ((sy0 + yB) * src.w + (sx0 + xA)) * 4;
                        int i11 = ((sy0 + yB) * src.w + (sx0 + xB)) * 4;
                        float w00 = (1f - tx) * (1f - ty), w10 = tx * (1f - ty), w01 = (1f - tx) * ty, w11 = tx * ty;
                        float af = src.rgba[i00 + 3] * w00 + src.rgba[i10 + 3] * w10 + src.rgba[i01 + 3] * w01 + src.rgba[i11 + 3] * w11;
                        a = (int)(af + 0.5f);
                        if (a <= 0) continue;
                        float aw00 = src.rgba[i00 + 3] * w00, aw10 = src.rgba[i10 + 3] * w10, aw01 = src.rgba[i01 + 3] * w01, aw11 = src.rgba[i11 + 3] * w11;
                        float wsum = Math.Max(1e-4f, aw00 + aw10 + aw01 + aw11);
                        r = (int)((src.rgba[i00] * aw00 + src.rgba[i10] * aw10 + src.rgba[i01] * aw01 + src.rgba[i11] * aw11) / wsum + 0.5f);
                        g = (int)((src.rgba[i00 + 1] * aw00 + src.rgba[i10 + 1] * aw10 + src.rgba[i01 + 1] * aw01 + src.rgba[i11 + 1] * aw11) / wsum + 0.5f);
                        b = (int)((src.rgba[i00 + 2] * aw00 + src.rgba[i10 + 2] * aw10 + src.rgba[i01 + 2] * aw01 + src.rgba[i11 + 2] * aw11) / wsum + 0.5f);
                    }
                    if (a <= 0) continue;
                    if (shadow) BlendPixel(dst, dx0 + dx, dy0 + dy, 6, 8, 18, (a * 165) / 255);
                    else BlendPixel(dst, dx0 + dx, dy0 + dy, r, g, b, a);
                }
            }
        }

        public static bool GenerateFromPack(string packPath, string outPath)
        {
            var logo = DecodeRaw(ReadPackEntry(packPath, "textures/resources.assets/21"));
            if (logo.rgba == null) logo = DecodeRaw(ReadPackEntry(packPath, "textures/sharedassets0.assets/80"));
            if (logo.rgba == null) return false;
            var crown = DecodeRaw(ReadPackEntry(packPath, "textures/sharedassets0.assets/43"));

            var buf = new byte[W * H * 4];
            float[] stopT = { 0f, 0.38f, 0.72f, 0.92f, 1f };
            int[,] stopC = { { 10, 14, 34 }, { 22, 32, 68 }, { 48, 46, 84 }, { 98, 66, 86 }, { 132, 86, 82 } };
            for (int y = 0; y < Waterline; y++)
            {
                float t = y / (float)(Waterline - 1);
                int r = stopC[4, 0], g = stopC[4, 1], b = stopC[4, 2];
                for (int s = 0; s < 4; s++)
                {
                    if (t >= stopT[s] && t <= stopT[s + 1])
                    {
                        float u = (t - stopT[s]) / Math.Max(1e-6f, stopT[s + 1] - stopT[s]);
                        r = (int)(stopC[s, 0] + (stopC[s + 1, 0] - stopC[s, 0]) * u + 0.5f);
                        g = (int)(stopC[s, 1] + (stopC[s + 1, 1] - stopC[s, 1]) * u + 0.5f);
                        b = (int)(stopC[s, 2] + (stopC[s + 1, 2] - stopC[s, 2]) * u + 0.5f);
                        break;
                    }
                }
                for (int x = 0; x < W; x++) BlendPixel(buf, x, y, r, g, b, 255);
            }

            int[,] stars = {
                {28,22,210},{54,44,170},{76,18,240},{112,26,160},{158,20,220},{192,34,180},{222,24,230},{236,56,160},
                {36,72,150},{206,78,175},{88,62,145},{168,54,155},{18,48,165},{240,88,130},{62,92,120},{190,96,135}
            };
            for (int i = 0; i < stars.GetLength(0); i++)
                FillRect(buf, stars[i, 0], stars[i, 1], stars[i, 0] + 1, stars[i, 1] + 1, 240, 232, 205, stars[i, 2]);

            for (int y = 18; y < 132; y++)
                for (int x = 60; x < W - 60; x++)
                {
                    double d = Math.Sqrt((x - W * 0.5) * (x - W * 0.5) + (y - 74.0) * (y - 74.0));
                    if (d < 54.0)
                    {
                        double f = 1.0 - d / 54.0;
                        BlendPixel(buf, x, y, 245, 200, 110, (int)(f * f * 82.0));
                    }
                }

            int[,] trees = {
                {8,38,14},{24,48,16},{42,34,13},{58,52,18},{78,30,12},{96,26,11},
                {160,28,11},{178,34,13},{196,50,17},{214,38,14},{230,46,16},{246,36,14}
            };
            for (int i = 0; i < trees.GetLength(0); i++)
            {
                int tx = trees[i, 0], th = trees[i, 1], tw = trees[i, 2];
                for (int tier = 0; tier < 3; tier++)
                {
                    int yTop = Waterline - th + tier * (th / 4);
                    int yBot = Waterline - (2 - tier) * (th / 5);
                    int wt = Math.Max(4, (int)(tw * (0.55f + 0.25f * tier)));
                    FillTriangle(buf, tx, yTop, tx - wt, tx + wt, yBot, 14, 18, 34);
                }
            }
            FillRect(buf, 104, Waterline - 28, 152, Waterline, 14, 18, 34, 255);
            for (int bx = 104; bx < 152; bx += 8) FillRect(buf, bx, Waterline - 34, bx + 4, Waterline - 28, 14, 18, 34, 255);
            foreach (int wx in new[] { 114, 126, 138 }) FillRect(buf, wx, Waterline - 20, wx + 3, Waterline - 14, 242, 186, 84, 230);
            FillRect(buf, 0, Waterline - 6, W - 1, Waterline, 10, 14, 28, 255);

            int waterH = H - Waterline;
            for (int dy = 0; dy < waterH; dy++)
            {
                int y = Waterline + dy;
                int sy = Math.Max(0, Waterline - 1 - (int)(dy / 0.85));
                double depth = dy / (double)Math.Max(1, waterH - 1);
                int ripple = (int)Math.Round(Math.Sin(dy * 0.65) * (1.2 + 2.5 * depth));
                double k = 0.42 + 0.44 * depth;
                for (int x = 0; x < W; x++)
                {
                    int sx = Math.Min(W - 1, Math.Max(0, x + ripple));
                    int si = (sy * W + sx) * 4;
                    int r = (int)(buf[si] + (14 - buf[si]) * k);
                    int g = (int)(buf[si + 1] + (24 - buf[si + 1]) * k);
                    int b = (int)(buf[si + 2] + (48 - buf[si + 2]) * k);
                    if (dy % 6 == 2 && x >= 88 && x <= 168) { r = Math.Min(255, r + 14); g = Math.Min(255, g + 12); b = Math.Min(255, b + 8); }
                    BlendPixel(buf, x, y, r, g, b, 255);
                }
            }

            if (crown.rgba != null)
            {
                int fw = crown.w >= crown.h * 2 ? crown.h : crown.w;
                int fidx = Math.Min(7, Math.Max(0, crown.w / fw - 1));
                int cx0, cy0, cx1, cy1;
                FindBBox(crown, fidx * fw, 0, (fidx + 1) * fw, crown.h, out cx0, out cy0, out cx1, out cy1);
                int cw = cx1 - cx0 + 1, ch = cy1 - cy0 + 1;
                int dw = cw * 2, dh = ch * 2;
                int dx = (W - dw) / 2, dy = 56;
                BlitScaled(buf, crown, cx0, cy0, cw, ch, dx + 2, dy + 3, dw, dh, true, true);
                BlitScaled(buf, crown, cx0, cy0, cw, ch, dx, dy, dw, dh, true, false);
            }

            {
                int lx0, ly0, lx1, ly1;
                FindBBox(logo, 0, 0, logo.w, logo.h, out lx0, out ly0, out lx1, out ly1);
                int lw = lx1 - lx0 + 1, lh = ly1 - ly0 + 1;
                float scale = Math.Min((W - 26f) / lw, 120f / lh);
                int dw = Math.Max(1, (int)Math.Round(lw * scale));
                int dh = Math.Max(1, (int)Math.Round(lh * scale));
                int dx = (W - dw) / 2, dy = 126;
                BlitScaled(buf, logo, lx0, ly0, lw, lh, dx, dy + 4, dw, dh, false, true);
                BlitScaled(buf, logo, lx0, ly0, lw, lh, dx, dy, dw, dh, false, false);
            }

            // Border frame
            FillRect(buf, 0, 0, W - 1, 1, 10, 12, 24, 255); FillRect(buf, 0, H - 2, W - 1, H - 1, 10, 12, 24, 255);
            FillRect(buf, 0, 0, 1, H - 1, 10, 12, 24, 255); FillRect(buf, W - 2, 0, W - 1, H - 1, 10, 12, 24, 255);
            FillRect(buf, 4, 4, W - 5, 4, 196, 154, 72, 220); FillRect(buf, 4, H - 5, W - 5, H - 5, 196, 154, 72, 220);
            FillRect(buf, 4, 4, 4, H - 5, 196, 154, 72, 220); FillRect(buf, W - 5, 4, W - 5, H - 5, 196, 154, 72, 220);
            FillRect(buf, 6, 6, W - 7, 6, 98, 74, 38, 160); FillRect(buf, 6, H - 7, W - 7, H - 7, 98, 74, 38, 160);
            FillRect(buf, 6, 6, 6, H - 7, 98, 74, 38, 160); FillRect(buf, W - 7, 6, W - 7, H - 7, 98, 74, 38, 160);
            int[,] rivets = { { 5, 5 }, { W - 7, 5 }, { 5, H - 7 }, { W - 7, H - 7 } };
            for (int i = 0; i < 4; i++) FillRect(buf, rivets[i, 0], rivets[i, 1], rivets[i, 0] + 1, rivets[i, 1] + 1, 242, 206, 114, 255);

            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            string tmp = outPath + ".tmp";
            if (knl_write_png_rgba(tmp, W, H, buf) != 0) return false;
            if (File.Exists(outPath)) File.Delete(outPath);
            File.Move(tmp, outPath);
            return true;
        }

        public static void EnsureForInstall(string gameRoot)
        {
            try
            {
                string full = Path.GetFullPath(gameRoot);
                string gamesDir = Path.GetDirectoryName(full);
                if (string.IsNullOrEmpty(gamesDir) || !string.Equals(Path.GetFileName(gamesDir), "Games", StringComparison.OrdinalIgnoreCase))
                    return;
                string portsDir = Path.GetDirectoryName(gamesDir);
                if (string.IsNullOrEmpty(portsDir)) return;
                string imgPath = Path.Combine(portsDir, "Imgs", "Kingdom New Lands.png");
                if (File.Exists(imgPath)) return;
                string packPath = Path.Combine(full, "data", "kingdom.knlpack");
                if (!File.Exists(packPath)) return;
                GenerateFromPack(packPath, imgPath);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Scraper art generation skipped: " + e.Message);
            }
        }
    }
}
