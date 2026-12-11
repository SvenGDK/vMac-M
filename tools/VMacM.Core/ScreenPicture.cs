// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VMacM
{
    /// <summary>
    /// Pictures of a running VM's screen, which QEMU itself writes: they show what macOS draws also
    /// while the VM's window is hidden, in Coherence, or the VM runs with no window.
    /// </summary>
    public static class ScreenPicture
    {
        /// <summary>Where a picture goes that is given no place: Pictures\vMac-M, named after the VM and the time.</summary>
        public static string DefaultFile(Vm vm) =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "vMac-M", $"{vm.DisplayName} {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png");

        /// <summary>The picture format a file's name asks for; null where vMac-M writes none of that name.</summary>
        public static ImageFormat FormatOf(string file)
        {
            switch (Path.GetExtension(file).ToLowerInvariant())
            {
                case ".png": return ImageFormat.Png;
                case ".jpg": case ".jpeg": return ImageFormat.Jpeg;
                case ".bmp": return ImageFormat.Bmp;
                default: return null;
            }
        }

        /// <summary>Saves a picture of the VM's screen as @file: .png, .jpg or .bmp.</summary>
        public static void Save(Vm vm, string file)
        {
            ImageFormat format = FormatOf(file) ?? throw new VMacException("The picture's file ends in .png, .jpg or .bmp.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
            // QEMU writes the screen as a plain picture file (PPM), which becomes the file asked for.
            string raw = Path.Combine(vm.Dir, "screen-" + Guid.NewGuid().ToString("n").Substring(0, 8) + ".ppm");
            try
            {
                using (var qmp = new QmpClient(vm.Socket("vmac-qmp"), 5000))
                    qmp.Execute("screendump", new Dictionary<string, object> { ["filename"] = raw }, 30000);
                using (Bitmap picture = ReadPpm(raw))
                    picture.Save(file, format);
            }
            finally
            {
                if (File.Exists(raw))
                    File.Delete(raw);
            }
        }

        /// <summary>Reads a PPM picture as QEMU writes it: "P6", width, height and 255, then three bytes a pixel.</summary>
        static Bitmap ReadPpm(string file)
        {
            byte[] data = File.ReadAllBytes(file);
            int pos = 0;
            string Word()
            {
                while (pos < data.Length && (data[pos] == ' ' || data[pos] == '\n' || data[pos] == '\r' || data[pos] == '\t'))
                    pos++;
                // A line of comment.
                while (pos < data.Length && data[pos] == '#')
                {
                    while (pos < data.Length && data[pos] != '\n')
                        pos++;
                    pos++;
                }
                int start = pos;
                while (pos < data.Length && data[pos] != ' ' && data[pos] != '\n' && data[pos] != '\r' && data[pos] != '\t')
                    pos++;
                return Encoding.ASCII.GetString(data, start, pos - start);
            }
            if (Word() != "P6" || !int.TryParse(Word(), out int width) || !int.TryParse(Word(), out int height) || Word() != "255" ||
                width <= 0 || height <= 0 || width > 32768 || height > 32768)
                throw new VMacException("QEMU's picture of the screen is in a form vMac-M does not read.");
            pos++; // the one white space after the header
            if ((long)width * height * 3 > data.Length - pos)
                throw new VMacException("QEMU's picture of the screen is cut short.");
            var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            BitmapData bits = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                var row = new byte[bits.Stride];
                for (int y = 0; y < height; y++)
                {
                    int from = pos + y * width * 3;
                    // PPM has red first; Windows' bitmaps blue.
                    for (int x = 0; x < width; x++)
                    {
                        row[x * 3] = data[from + x * 3 + 2];
                        row[x * 3 + 1] = data[from + x * 3 + 1];
                        row[x * 3 + 2] = data[from + x * 3];
                    }
                    Marshal.Copy(row, 0, bits.Scan0 + y * bits.Stride, bits.Stride);
                }
            }
            finally
            {
                bitmap.UnlockBits(bits);
            }
            return bitmap;
        }
    }
}
