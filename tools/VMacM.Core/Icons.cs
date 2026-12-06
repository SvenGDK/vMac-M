// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace VMacM
{
    /// <summary>Icons of VMs: an .ico file in the VM's folder, which shortcuts and its window show.</summary>
    public static class Icons
    {
        static readonly int[] Sizes = { 256, 64, 48, 32, 24, 16 };

        /// <summary>Gives a VM an icon from an .ico, .png, .jpg, .bmp or .gif file; null gives it vMac-M's again.</summary>
        public static void SetVmIcon(Vm vm, string source)
        {
            string target = Path.Combine(vm.Dir, "icon.ico");
            if (string.IsNullOrEmpty(source))
            {
                if (File.Exists(target))
                    File.Delete(target);
                vm.Settings.CustomIcon = false;
            }
            else
            {
                if (!File.Exists(source))
                    throw new VMacException($"There is no file {source}.");
                string temp = target + ".new";
                if (string.Equals(Path.GetExtension(source), ".ico", StringComparison.OrdinalIgnoreCase))
                {
                    using (var test = new Icon(source))
                    {
                        // Windows reads it: it is an icon
                    }
                    File.Copy(source, temp, true);
                }
                else
                {
                    using (Image image = LoadImage(source))
                        WriteIco(image, temp);
                }
                if (File.Exists(target))
                    File.Delete(target);
                File.Move(temp, target);
                vm.Settings.CustomIcon = true;
            }
            vm.Save();
            Shortcuts.Refresh(vm);
            Log.Info($"{vm.Name}: {(vm.Settings.CustomIcon ? "an icon of its own" : "vMac-M's icon")}");
        }

        static Image LoadImage(string file)
        {
            try
            {
                // A copy in memory: Image.FromFile holds the file until it is disposed.
                using (var s = new MemoryStream(File.ReadAllBytes(file)))
                using (Image i = Image.FromStream(s))
                    return new Bitmap(i);
            }
            catch (ArgumentException)
            {
                throw new VMacException($"{file} is no picture Windows can read: give an .ico, .png, .jpg, .bmp or .gif file.");
            }
        }

        /// <summary>An .ico file with the picture at every size Windows asks for, each as PNG.</summary>
        public static void WriteIco(Image image, string file)
        {
            var pngs = new List<byte[]>();
            foreach (int size in Sizes)
                pngs.Add(Png(image, size));
            using (var f = new FileStream(file, FileMode.Create, FileAccess.Write))
            using (var w = new BinaryWriter(f))
            {
                w.Write((ushort)0);
                w.Write((ushort)1);
                w.Write((ushort)Sizes.Length);
                int offset = 6 + 16 * Sizes.Length;
                for (int i = 0; i < Sizes.Length; i++)
                {
                    w.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                    w.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                    w.Write((byte)0);
                    w.Write((byte)0);
                    w.Write((ushort)1);
                    w.Write((ushort)32);
                    w.Write(pngs[i].Length);
                    w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (byte[] png in pngs)
                    w.Write(png);
            }
        }

        /// <summary>The picture in a square of @size pixels, its sides kept, the rest transparent.</summary>
        public static byte[] Png(Image image, int size)
        {
            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    double scale = Math.Min((double)size / image.Width, (double)size / image.Height);
                    int w = Math.Max(1, (int)Math.Round(image.Width * scale)), h = Math.Max(1, (int)Math.Round(image.Height * scale));
                    using (var attributes = new ImageAttributes())
                    {
                        attributes.SetWrapMode(WrapMode.TileFlipXY); // no dark seam at the edges
                        g.DrawImage(image, new Rectangle((size - w) / 2, (size - h) / 2, w, h), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
                    }
                }
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }
    }
}
