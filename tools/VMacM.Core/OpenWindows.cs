// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;

namespace VMacM
{
    /// <summary>A macOS window among the others, as far as what it covers goes, in macOS's points.</summary>
    public struct StackedWindow
    {
        public long Id;
        public PixelEdges Frame;
        /// <summary>Its shadow lies around its frame, as an app's window's does. A menu's window holds its shadow itself.</summary>
        public bool Shadowed;
        /// <summary>A menu, a tooltip, an alert: its window of Windows lies over all others, at the same place.</summary>
        public bool Overlay;
        /// <summary>The window it belongs to, as a sheet or a popover does, which moves with it; 0: none.</summary>
        public long Parent;
    }

    /// <summary>
    /// Which of macOS's windows lie open in macOS: no other window of macOS's covers a pixel of them, nor does
    /// its shadow. For such a window the picture of macOS's whole screen has its newest pixels, so Coherence
    /// draws it from that, and macOS's window server need not draw it a second time. What is small and lies
    /// over a window on Windows too, a menu, a tooltip, or a sheet of its own, leaves a hole in it: the window
    /// keeps there what it showed, and nobody sees it.
    /// </summary>
    public static class OpenWindows
    {
        /// <summary>How far macOS's widest shadow reaches, the one of the window in front (macOS 27.2.1): to its sides, above and below it, in points.</summary>
        public const double ShadowSides = 56, ShadowAbove = 38, ShadowBelow = 74;

        /// <summary>The most holes of a window: with more over it, it doesn't lie open.</summary>
        public const int MostHoles = 8;

        /// <summary>
        /// Whether window @index of @frontToBack lies open, and all of it within @screen; @holes: what of it
        /// other windows cover all the same, in macOS's points on the screen.
        /// </summary>
        public static bool LiesOpen(IList<StackedWindow> frontToBack, int index, PixelEdges screen, List<PixelEdges> holes)
        {
            holes.Clear();
            StackedWindow w = frontToBack[index];
            PixelEdges f = w.Frame;
            if (f.Left < screen.Left || f.Top < screen.Top || f.Right > screen.Right || f.Bottom > screen.Bottom)
                return false;
            for (int i = 0; i < index; i++)
            {
                StackedWindow o = frontToBack[i];
                double sides = o.Shadowed ? ShadowSides : 0, above = o.Shadowed ? ShadowAbove : 0, below = o.Shadowed ? ShadowBelow : 0;
                var hole = new PixelEdges(Math.Max(f.Left, o.Frame.Left - sides), Math.Max(f.Top, o.Frame.Top - above),
                    Math.Min(f.Right, o.Frame.Right + sides), Math.Min(f.Bottom, o.Frame.Bottom + below));
                if (hole.Width <= 0 || hole.Height <= 0)
                    continue;
                if (!o.Overlay && (o.Parent == 0 || o.Parent != w.Id) || holes.Count == MostHoles)
                    return false;
                holes.Add(hole);
            }
            return true;
        }
    }

    /// <summary>
    /// Whether one window is drawn from the picture of macOS's screen (Follows), and whether macOS takes pictures
    /// of the window itself meanwhile (Rests: none).
    ///
    /// vMac-M hears of a window's place a moment after macOS drew it there. So a window that moved, or whose edge or
    /// title bar the mouse holds, shows its own pictures until it stood still for a moment. A new window that lies
    /// open is drawn from the screen from its first picture on.
    ///
    /// macOS 27's glass, of which its menus and popovers are made, mixes with what lies behind it, and is grey in a
    /// picture of the window alone. So such a window is drawn from the screen for as long as it lies open, also while
    /// it moves or grows: what it shows may lag behind its place by a frame then.
    ///
    /// The window's own picture still gives its corners, its shadow and what is translucent in it. It rests once
    /// macOS's side said that the window is opaque all over, and nothing of it changed for a moment: a window that
    /// comes to the front, or goes behind, has another shadow.
    ///
    /// While a person drags something in macOS, its picture lies in a clear window as large as the screen. Every
    /// window is drawn from the screen then, covered or not, and so shows it as it passes over.
    /// </summary>
    public sealed class FollowRule
    {
        /// <summary>How long a window must have stood still to be drawn from the screen again: longer than vMac-M's agent takes to tell its place.</summary>
        public static readonly TimeSpan Still = TimeSpan.FromMilliseconds(300);
        /// <summary>How long nothing of it may have changed before its own pictures rest.</summary>
        public static readonly TimeSpan Settled = TimeSpan.FromMilliseconds(500);

        readonly bool overlay;
        PixelEdges frame;
        bool front, known, isNew = true;
        DateTime moved, changed;

        /// <param name="overlay">A menu, a tooltip, an alert.</param>
        public FollowRule(bool overlay = false) { this.overlay = overlay; }

        /// <summary>The window belongs to another one, as a sheet or a popover does.</summary>
        public bool Attached { get; set; }

        /// <summary>Whether the window is opaque all over, as macOS's side saw it at this size; null: it has not said.</summary>
        public bool? Solid { get; set; }

        /// <summary>The window is drawn from the picture of macOS's screen.</summary>
        public bool Follows { get; private set; }

        /// <summary>macOS takes no pictures of the window itself.</summary>
        public bool Rests { get; private set; }

        /// <summary>The window is of glass, as far as anybody knows: a menu, or what belongs to another window and is not opaque all over, a popover.</summary>
        public bool Glass => overlay || Attached && Solid != true;

        static bool Same(PixelEdges a, PixelEdges b) => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

        /// <summary>
        /// The window lies at @frame now, in front of macOS's others or not, open or not (OpenWindows), its edge or title
        /// bar @held by the mouse or not; @pictured: its first own picture came; @dragging: something is dragged in macOS.
        /// </summary>
        public void Update(DateTime now, PixelEdges frame, bool front, bool open, bool held, bool pictured, bool dragging = false)
        {
            bool sized = known && (this.frame.Width != frame.Width || this.frame.Height != frame.Height);
            bool movedNow = known && !Same(this.frame, frame);
            if (sized)
                Solid = null;
            if (!known || movedNow || this.front != front || !pictured)
                changed = now;
            if (!open || held || movedNow)
            {
                moved = now;
                isNew = false;
            }
            known = true;
            this.frame = frame;
            this.front = front;
            // Of what belongs to another window its shape alone is clear: a popover's arrow, a menu's corners.
            bool opaque = overlay || Attached || (isNew ? Solid != false : Solid == true);
            bool still = !held && (isNew || now - moved >= Still);
            bool before = Follows;
            Follows = dragging ? pictured && (Glass || Solid != false) : open && opaque && (Glass || still);
            if (Follows != before)
                changed = now;
            Rests = Follows && pictured && (overlay || Solid == true) && now - changed >= Settled;
        }
    }
}
