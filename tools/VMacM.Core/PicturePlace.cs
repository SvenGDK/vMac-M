// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;

namespace VMacM
{
    /// <summary>A rectangle of Windows' screen or of a picture, in pixels, by its edges.</summary>
    public struct PixelEdges
    {
        public double Left, Top, Right, Bottom;

        public PixelEdges(double left, double top, double right, double bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public double Width => Right - Left;
        public double Height => Bottom - Top;

        public override string ToString() => FormattableString.Invariant($"{Left},{Top} {Right},{Bottom}");
    }

    /// <summary>How a picture goes onto Windows' screen (PicturePlace.Lay).</summary>
    public struct PictureLayout
    {
        /// <summary>Pixels of Windows' screen for a pixel of the picture.</summary>
        public double Scale;
        /// <summary>The surface's left top corner, on Windows' screen.</summary>
        public double Left, Top;
        /// <summary>The window that shows what of the picture lies outside macOS's window: its shadow.</summary>
        public PixelEdges Around;
        /// <summary>The parts of the surface that window shows, in the surface's own pixels: above, below, left and right of macOS's window.</summary>
        public PixelEdges[] Strips;
    }

    /// <summary>
    /// Where the picture of a macOS window lies on Windows' screen, in Coherence with a surface for each
    /// window. The surface holds the picture with the window's frame at Edge pixels from its left and its
    /// top, and macOS's shadow around it. Its size follows macOS's drawing, while the window's place comes
    /// from vMac-M's agent, a moment before or after it. While a window is resized the two differ, so the
    /// picture is held by the side that stands still: by its right edge where the left one is dragged.
    /// </summary>
    public sealed class PicturePlace
    {
        /// <summary>Where a window's frame starts in its surface, in pixels (the driver's RGFX_WINDOW_EDGE).</summary>
        public const int Edge = 160;

        /// <summary>Past every picture, for the sides of a strip that have no end.</summary>
        const double Far = 100000;

        // The window as macOS places it, in points, with the room a menu's window keeps for its shadow.
        double x, y, w, h;
        bool known;
        // As the window last changed its size, its right side stood still, or its bottom.
        bool byRight, byBottom;

        /// <summary>The picture's frame in pixels; 0 while there is none.</summary>
        public int Width { get; private set; }
        public int Height { get; private set; }
        public bool HasPicture => Width > 0 && Height > 0;

        static bool Same(double a, double b) => Math.Abs(a - b) < 0.5;

        /// <summary>The agent's word on the window's frame, in points.</summary>
        public void Moved(double left, double top, double width, double height)
        {
            if (known)
            {
                byRight = Held(byRight, x, w, left, width);
                byBottom = Held(byBottom, y, h, top, height);
            }
            known = true;
            x = left;
            y = top;
            w = width;
            h = height;
        }

        static bool Held(bool before, double start, double length, double newStart, double newLength)
        {
            if (Same(length, newLength))
                return before && Same(start, newStart);
            return !Same(start, newStart) && Same(start + length, newStart + newLength);
        }

        /// <summary>The surface shows a picture whose window's frame has this many pixels from now on; 0: none.</summary>
        public void Pictured(int width, int height)
        {
            Width = Math.Max(0, width);
            Height = Math.Max(0, height);
        }

        static double Start(double start, double length, double picture, bool held) =>
            held && !(Math.Abs(picture - length) <= 1) ? start + length - picture : start;

        /// <summary>
        /// Lays the picture out: macOS's screen starts at @originX, @originY of Windows' screen with @scale pixels for a
        /// point, the picture has @pixels for a point, and @window is the window of Windows that stands for macOS's.
        /// </summary>
        public PictureLayout Lay(double originX, double originY, double scale, double pixels, PixelEdges window)
        {
            double s = scale / Math.Max(0.1, pixels);
            // A pixel of macOS for one of Windows, whatever rounding made of the two sizes: then no pixel is mixed with its neighbours.
            if (Math.Abs(s - 1) < 0.002)
                s = 1;
            double left = Math.Round(originX + Start(x, w, Width / pixels, byRight) * scale);
            double top = Math.Round(originY + Start(y, h, Height / pixels, byBottom) * scale);
            var l = new PictureLayout { Scale = s, Left = left - Edge * s, Top = top - Edge * s };
            double room = Math.Ceiling(Edge * s);
            l.Around = new PixelEdges(Math.Min(window.Left, left) - room, Math.Min(window.Top, top) - room,
                Math.Max(window.Right, Math.Ceiling(left + Width * s)) + room, Math.Max(window.Bottom, Math.Ceiling(top + Height * s)) + room);
            // The window's edges in the surface's pixels: the two windows meet there, and no pixel is in both or in neither.
            double wl = (window.Left - l.Left) / s, wt = (window.Top - l.Top) / s, wr = (window.Right - l.Left) / s, wb = (window.Bottom - l.Top) / s;
            l.Strips = new[]
            {
                new PixelEdges(-Far, -Far, Far, wt),
                new PixelEdges(-Far, wb, Far, Far),
                new PixelEdges(-Far, wt, wl, wb),
                new PixelEdges(wr, wt, Far, wb),
            };
            return l;
        }
    }
}
