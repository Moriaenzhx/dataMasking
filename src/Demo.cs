using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Windows.Media.Imaging;

namespace ScreenPrivacy
{
    internal static class Demo
    {
        internal static Picture Create()
        {
            using (var image = new Bitmap(1360, 760, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(image))
            {
                g.Clear(C("#102333"));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                Fill(g, "#57CFBB", 42, 42, 6, 36);
                Text(g, "运营数据总览", 62, 31, 35, "#F1F7FA", true);
                Text(g, "虚构示例", 1190, 42, 21, "#A7BEC9", false);
                Card(g, 40, "交易金额", "86,432.50", "#8CE7D2");
                Card(g, 474, "访问人数", "12,705", "#DCEBFA");
                Card(g, 908, "设备在线率", "96.8%", "#A3C7FA");

                Fill(g, "#193345", 40, 292, 742, 422);
                Text(g, "近七日订单", 68, 315, 25, "#EAF4F8", true);
                for (int i = 0; i < 4; i++) Fill(g, "#2C4557", 76, 396 + i * 74, 666, 1);
                int[] values = { 83, 131, 103, 172, 155, 126, 195 };
                string[] days = { "周一", "周二", "周三", "周四", "周五", "周六", "周日" };
                for (int i = 0; i < values.Length; i++)
                {
                    int x = 102 + i * 94;
                    Fill(g, i == 6 ? "#81DFCA" : "#4F9FAD", x, 618 - values[i], 36, values[i]);
                    Text(g, days[i], x - 3, 639, 18, "#B8CDD5", false);
                }
                Fill(g, "#193345", 802, 292, 518, 422);
                Text(g, "项目记录", 828, 315, 25, "#EAF4F8", true);
                string[] keys = { "客户名称", "项目编号", "交付日期" };
                string[] data = { "云杉工坊", "DE-7081", "2026-06-18" };
                for (int i = 0; i < keys.Length; i++)
                {
                    int y = 394 + i * 94;
                    Text(g, keys[i], 830, y, 20, "#A9C0CC", false);
                    Text(g, data[i], 1024, y - 2, 23, "#F1F6F8", true);
                    Fill(g, "#2C4557", 830, y + 54, 457, 1);
                }
                using (var memory = new MemoryStream())
                {
                    image.Save(memory, ImageFormat.Png);
                    memory.Position = 0;
                    var decoder = new PngBitmapDecoder(memory, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    return Picture.FromBitmap(decoder.Frames[0], "运营大屏 · 示例");
                }
            }
        }

        private static void Card(Graphics g, int x, string heading, string value, string color)
        {
            Fill(g, "#193345", x, 110, 412, 160);
            Text(g, heading, x + 28, 131, 21, "#B8CDD5", false);
            Text(g, value, x + 25, 174, 47, color, true);
        }
        private static Color C(string hex) { return ColorTranslator.FromHtml(hex); }
        private static void Fill(Graphics g, string color, int x, int y, int w, int h)
        {
            using (var brush = new SolidBrush(C(color))) g.FillRectangle(brush, x, y, w, h);
        }
        private static void Text(Graphics g, string text, int x, int y, float size, string color, bool bold)
        {
            using (var font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(C(color))) g.DrawString(text, font, brush, x, y);
        }
    }
}
