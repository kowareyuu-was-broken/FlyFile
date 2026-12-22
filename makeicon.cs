// Генератор flyfile.ico: мультимасштабная 32-битная иконка (BGRA + AND-маска).
// КОРНЕВОЙ ФИКС: в ICONDIR поле Type (значение 1) находится на смещении 2,
// а Count — на смещении 4. Ранее Type оставалось равным 0, и все валидаторы
// (GDI LoadImage, rc.exe, .NET Icon) отклоняли файл.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

class MakeIcon
{
    static void WriteU16(byte[] b, int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
    static void WriteU32(byte[] b, int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24); }

    // Логотип: скруглённый бейдж с синим градиентом + белая стрелка "полёт/сброс".
    static Bitmap DrawLogo(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.CompositingMode = CompositingMode.SourceOver;
            float u = size / 120f;
            float x = 8f * u, y = 8f * u, w = 104f * u, h = 104f * u;
            float d = 28f * u; // диаметр скругления
            var badge = new RectangleF(x, y, w, h);
            using (var brush = new LinearGradientBrush(badge,
                Color.FromArgb(0x1d, 0x4e, 0xd8), Color.FromArgb(0x3b, 0x82, 0xf6),
                LinearGradientMode.ForwardDiagonal))
            using (var path = new GraphicsPath())
            {
                path.AddArc(x, y, d, d, 180, 90);
                path.AddArc(x + w - d, y, d, d, 270, 90);
                path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
                path.AddArc(x, y + h - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(brush, path);
            }
            // стрелка: основание + вертикаль +chevron (символ "вылетающего файла")
            using (var p = new Pen(Color.White, 8f * u))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawLine(p, 32f * u, 92f * u, 88f * u, 92f * u);
            }
            using (var p = new Pen(Color.White, 10f * u))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                g.DrawLine(p, 60f * u, 26f * u, 60f * u, 58f * u);
                g.DrawLines(p, new PointF[] {
                    new PointF(44f * u, 56f * u), new PointF(60f * u, 72f * u), new PointF(76f * u, 56f * u) });
            }
        }
        return bmp;
    }

    // DIB-блок: BITMAPINFOHEADER(40) + BGRA снизу вверх + AND-маска (все 0 — альфа решает).
    static byte[] DibFor(Bitmap bmp, int size)
    {
        int stride = size * 4;
        int maskStride = ((size + 31) / 32) * 4;
        int imgLen = 40 + stride * size + maskStride * size;
        var data = new byte[imgLen];
        WriteU32(data, 0, 40);            // biSize
        WriteU32(data, 4, size);          // biWidth
        WriteU32(data, 8, size * 2);      // biHeight = 2*h (заголовок+маска)
        WriteU16(data, 12, 1);            // biPlanes
        WriteU16(data, 14, 32);           // biBitCount
        WriteU32(data, 16, 0);            // biCompression = BI_RGB
        WriteU32(data, 20, imgLen - 40);  // biSizeImage
        var rect = new Rectangle(0, 0, size, size);
        var bits = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        for (int row = 0; row < size; row++)
        {
            // DIB хранит строки снизу вверх
            int src = (size - 1 - row) * bits.Stride;
            Marshal.Copy(IntPtr.Add(bits.Scan0, src), data, 40 + row * stride, stride);
        }
        bmp.UnlockBits(bits);
        return data;
    }

    static void Main(string[] args)
    {
        int[] sizes = { 16, 24, 32, 48, 64 };
        int count = sizes.Length;
        int headerLen = 6 + 16 * count;
        // размер каждой картинки
        int[] imgLens = new int[count];
        int total = headerLen;
        for (int i = 0; i < count; i++)
        {
            int s = sizes[i];
            int stride = s * 4, maskStride = ((s + 31) / 32) * 4;
            imgLens[i] = 40 + stride * s + maskStride * s;
            total += imgLens[i];
        }
        var ico = new byte[total];
        // ICONDIR: reserved=0, TYPE=1 (смещение 2!), count
        WriteU16(ico, 0, 0);   // reserved
        WriteU16(ico, 2, 1);   // type = icon  <-- ФИКС
        WriteU16(ico, 4, count);
        int off = headerLen;
        for (int i = 0; i < count; i++)
        {
            int s = sizes[i];
            var bmp = DrawLogo(s);
            byte[] dib = DibFor(bmp, s);
            bmp.Dispose();
            ico[6 + 16 * i] = (byte)(s > 256 ? 0 : s);   // w (0 = 256)
            ico[7 + 16 * i] = (byte)(s > 256 ? 0 : s);   // h
            ico[8 + 16 * i] = 0;                          // colors
            ico[9 + 16 * i] = 0;                          // reserved
            WriteU16(ico, 10 + 16 * i, 1);                // planes
            WriteU16(ico, 12 + 16 * i, 32);               // bitCount
            WriteU32(ico, 14 + 16 * i, imgLens[i]);       // size
            WriteU32(ico, 18 + 16 * i, off);              // offset
            Array.Copy(dib, 0, ico, off, imgLens[i]);
            off += imgLens[i];
        }
        File.WriteAllBytes("flyfile.ico", ico);
        Console.WriteLine("flyfile.ico: " + ico.Length + " bytes, images: " + count);
        // печатаем заголовок для контроля
        Console.WriteLine("ICO header: " + ico[0].ToString("x2") + " " + ico[1].ToString("x2") + " " +
            ico[2].ToString("x2") + " " + ico[3].ToString("x2") + " " + ico[4].ToString("x2") + " " + ico[5].ToString("x2"));
    }
}