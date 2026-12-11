// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VMacMSetup
{
    /// <summary>What Setup's windows share with the Control Center's: the font of Windows' dialogs, its spacing, the app's icon.</summary>
    static class Ui
    {
        /// <summary>The font of every window. /render puts another size in its place, to show a page at another scale.</summary>
        public static Font BaseFont { get; private set; } = SystemFonts.MessageBoxFont;

        /// <summary>The dots an inch the windows are built for; Windows Forms scales them from this to the screen's.</summary>
        public static float DesignDpi { get; private set; } = 96f;

        static Font bold, title, mono;
        static Icon icon;

        public static Font Bold => bold ?? (bold = new Font(BaseFont, FontStyle.Bold));
        /// <summary>The font of a page's title: a third larger, as the first line of Windows' own dialogs.</summary>
        public static Font Title => title ?? (title = new Font(BaseFont.FontFamily, BaseFont.SizeInPoints * 4f / 3f));
        /// <summary>For the license, whose lines are set for letters of one width.</summary>
        public static Font Mono => mono ?? (mono = new Font("Consolas", BaseFont.SizeInPoints));

        public static readonly Color Good = Color.FromArgb(16, 124, 16);
        public static readonly Color Bad = Color.FromArgb(196, 43, 28);
        public static readonly Color Caution = Color.FromArgb(157, 93, 0);
        public static readonly Color Accent = Color.FromArgb(0, 95, 184);

        /// <summary>
        /// Shows the windows as a screen of another scale would: 1 for 100 %, 1.5 for 150 %. The font takes the
        /// size it has there, and Windows Forms scales every measure by the same factor.
        /// </summary>
        public static void Simulate(float scale)
        {
            float dpi;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                dpi = g.DpiX;
            Font system = SystemFonts.MessageBoxFont;
            BaseFont = new Font(system.FontFamily, system.SizeInPoints * scale * 96f / dpi);
            DesignDpi = dpi / scale;
            bold = title = mono = null;
        }

        public static Icon AppIcon
        {
            get
            {
                if (icon == null)
                    using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("vmac-m.ico"))
                        icon = s != null ? new Icon(s) : SystemIcons.Application;
                return icon;
            }
        }

        /// <summary>The app's icon as a picture of a size.</summary>
        public static Bitmap AppPicture(int size)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("vmac-m.ico"))
            {
                if (s == null)
                    return SystemIcons.Application.ToBitmap();
                using (var sized = new Icon(s, size, size))
                    return sized.ToBitmap();
            }
        }

        /// <summary>A paragraph: it wraps at the width of its page.</summary>
        public static Label Text(string text) => new Label { Text = text, AutoSize = false, UseMnemonic = false, Margin = new Padding(0, 0, 0, 8) };

        /// <summary>The heading of a part of a page.</summary>
        public static Label Caption(string text) => new Label { Text = text, AutoSize = false, UseMnemonic = false, Font = Bold, Margin = new Padding(0, 8, 0, 4) };

        /// <summary>A line of explanation, in gray; @indent puts it under the text of a check box.</summary>
        public static Label Note(string text, bool indent = false) => new Label
        {
            Text = text, AutoSize = false, UseMnemonic = false, ForeColor = SystemColors.GrayText,
            Margin = new Padding(indent ? 19 : 0, 0, 0, 8),
        };

        public static Button Button(string text) => new Button { Text = text, AutoSize = true, MinimumSize = new Size(88, 28), UseMnemonic = false };

        /// <summary>Draws the sign of a line into a square.</summary>
        public static void DrawMark(Graphics g, Mark mark, RectangleF box)
        {
            if (mark == Mark.None)
                return;
            SmoothingMode before = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = box.Width, x = box.X, y = box.Y;
            float width = Math.Max(1.5f, s / 8f);
            switch (mark)
            {
                case Mark.Ok:
                    using (var pen = new Pen(Good, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawLines(pen, new[] { new PointF(x + s * 0.16f, y + s * 0.54f), new PointF(x + s * 0.40f, y + s * 0.78f), new PointF(x + s * 0.86f, y + s * 0.24f) });
                    break;
                case Mark.Fail:
                    using (var pen = new Pen(Bad, width) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(pen, x + s * 0.22f, y + s * 0.22f, x + s * 0.78f, y + s * 0.78f);
                        g.DrawLine(pen, x + s * 0.78f, y + s * 0.22f, x + s * 0.22f, y + s * 0.78f);
                    }
                    break;
                case Mark.Warn:
                    using (var fill = new SolidBrush(Caution))
                    using (var pen = new Pen(Color.White, width) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.FillEllipse(fill, x + s * 0.08f, y + s * 0.08f, s * 0.84f, s * 0.84f);
                        g.DrawLine(pen, x + s * 0.5f, y + s * 0.26f, x + s * 0.5f, y + s * 0.54f);
                        g.FillEllipse(Brushes.White, x + s * 0.5f - width * 0.6f, y + s * 0.68f - width * 0.6f, width * 1.2f, width * 1.2f);
                    }
                    break;
                case Mark.Running:
                    using (var fill = new SolidBrush(Accent))
                        g.FillPolygon(fill, new[] { new PointF(x + s * 0.28f, y + s * 0.18f), new PointF(x + s * 0.82f, y + s * 0.5f), new PointF(x + s * 0.28f, y + s * 0.82f) });
                    break;
                case Mark.Pending:
                    using (var pen = new Pen(SystemColors.GrayText, Math.Max(1f, width * 0.6f)))
                        g.DrawEllipse(pen, x + s * 0.3f, y + s * 0.3f, s * 0.4f, s * 0.4f);
                    break;
                case Mark.Skipped:
                    using (var pen = new Pen(SystemColors.GrayText, width) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLine(pen, x + s * 0.28f, y + s * 0.5f, x + s * 0.72f, y + s * 0.5f);
                    break;
                case Mark.Bullet:
                    using (var fill = new SolidBrush(SystemColors.ControlText))
                        g.FillEllipse(fill, x + s * 0.36f, y + s * 0.36f, s * 0.28f, s * 0.28f);
                    break;
            }
            g.SmoothingMode = before;
        }
    }

    /// <summary>
    /// What every window of Setup shares, as the Control Center's AppForm: the font, and the scaling. Layout
    /// waits until the window loads; then Windows Forms scales the whole window once, from the sizes it was
    /// built with, for a screen at 100 %, to the screen's.
    /// </summary>
    class SetupForm : Form
    {
        bool layoutResumed;

        public SetupForm()
        {
            SuspendLayout();
            Font = Ui.BaseFont;
            AutoScaleDimensions = new SizeF(Ui.DesignDpi, Ui.DesignDpi);
            AutoScaleMode = AutoScaleMode.Dpi;
            Icon = Ui.AppIcon;
            StartPosition = FormStartPosition.CenterScreen;
        }

        protected override void OnLoad(EventArgs e)
        {
            if (!layoutResumed)
            {
                layoutResumed = true;
                ResumeLayout(false);
                PerformLayout();
            }
            base.OnLoad(e);
        }

        /// <summary>
        /// The window moved to a screen of another scale. Windows Forms scales the window and its font; a
        /// control with a font of its own, as a heading has, keeps that font's size, so this scales those.
        /// </summary>
        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (!e.Cancel && e.DeviceDpiOld > 0)
                ScaleOwnFonts((float)e.DeviceDpiNew / e.DeviceDpiOld);
        }

        public void ScaleOwnFonts(float factor)
        {
            ScaleOwnFonts(this, factor);
            PerformLayout();
        }

        static void ScaleOwnFonts(Control parent, float factor)
        {
            foreach (Control c in parent.Controls)
            {
                // A control without a font of its own has its parent's, the very same one.
                if (!ReferenceEquals(c.Font, parent.Font))
                    c.Font = new Font(c.Font.FontFamily, c.Font.SizeInPoints * factor, c.Font.Style);
                ScaleOwnFonts(c, factor);
                (c as Stack)?.PerformLayout();
            }
        }
    }

    /// <summary>
    /// Controls one below the other, each as wide as the panel, with text that wraps at that width. Windows
    /// Forms' own panels wrap text only at widths fixed in advance, which no longer fit once a window scales.
    /// </summary>
    class Stack : Panel
    {
        readonly HashSet<Control> wide = new HashSet<Control>();
        Control rest;

        /// <summary>Adds a control below the others. With @fill it takes the panel's width; text, lists and panels do so anyway.</summary>
        public T Add<T>(T control, bool fill = false) where T : Control
        {
            if (fill)
                wide.Add(control);
            Controls.Add(control);
            return control;
        }

        /// <summary>Adds the control that takes the height the others leave.</summary>
        public T AddRest<T>(T control) where T : Control
        {
            rest = control;
            wide.Add(control);
            Controls.Add(control);
            return control;
        }

        static bool Wraps(Control c) => c is Label && !(c is LinkLabel) || c is Stack || c is Row || c is LinesBox;

        static int HeightOf(Control c, int width) =>
            Wraps(c) || c is ButtonBase || c is LinkLabel ? c.GetPreferredSize(new Size(width, 0)).Height : c.Height;

        int Arrange(int width, int height, bool place)
        {
            int inner = Math.Max(0, width - Padding.Horizontal);
            var rows = new List<KeyValuePair<Control, int>>();
            int used = Padding.Vertical;
            foreach (Control c in Controls)
            {
                if (!c.Visible)
                    continue;
                int h = c == rest ? 0 : HeightOf(c, Math.Max(0, inner - c.Margin.Horizontal));
                rows.Add(new KeyValuePair<Control, int>(c, h));
                used += h + c.Margin.Vertical;
            }
            int left = Math.Max(48, height - used);
            if (!place)
                return used + (rest != null && rest.Visible ? rest.Height : 0);
            int y = Padding.Top + AutoScrollPosition.Y;
            foreach (var row in rows)
            {
                Control c = row.Key;
                int w = Math.Max(0, inner - c.Margin.Horizontal);
                int h = c == rest ? left : row.Value;
                if (!Wraps(c) && !wide.Contains(c))
                    w = Math.Min(w, c is ButtonBase || c is LinkLabel ? c.GetPreferredSize(Size.Empty).Width : c.Width);
                c.SetBounds(Padding.Left + c.Margin.Left + AutoScrollPosition.X, y + c.Margin.Top, w, h);
                y += h + c.Margin.Vertical;
            }
            return used + (rest != null && rest.Visible ? left : 0);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int needed = Arrange(ClientSize.Width, ClientSize.Height, true);
            if (AutoScroll)
                AutoScrollMinSize = new Size(0, needed);
            base.OnLayout(e);
        }

        public override Size GetPreferredSize(Size proposed)
        {
            int width = proposed.Width > 0 ? proposed.Width : Width;
            return new Size(width, Arrange(width, 0, false));
        }
    }

    /// <summary>Controls side by side, centered on one line. The one marked takes the width the others leave.</summary>
    class Row : Panel
    {
        Control wide;

        public T Add<T>(T control, bool fill = false) where T : Control
        {
            if (fill)
                wide = control;
            Controls.Add(control);
            return control;
        }

        static Size SizeOf(Control c)
        {
            if (c is ButtonBase || c is Label)
                return c.GetPreferredSize(Size.Empty);
            return c.Size;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            var sizes = Controls.Cast<Control>().Where(c => c.Visible).ToDictionary(c => c, SizeOf);
            int fixedWidth = sizes.Where(s => s.Key != wide).Sum(s => s.Value.Width + s.Key.Margin.Horizontal);
            int height = sizes.Count > 0 ? sizes.Max(s => s.Value.Height) : 0;
            int x = 0;
            foreach (Control c in Controls)
            {
                if (!c.Visible)
                    continue;
                Size s = sizes[c];
                int w = c == wide ? Math.Max(40, ClientSize.Width - fixedWidth - c.Margin.Horizontal) : s.Width;
                c.SetBounds(x + c.Margin.Left, (height - s.Height) / 2, w, s.Height);
                x += w + c.Margin.Horizontal;
            }
            base.OnLayout(e);
        }

        public override Size GetPreferredSize(Size proposed)
        {
            var sizes = Controls.Cast<Control>().Where(c => c.Visible).Select(c => new { c, s = SizeOf(c) }).ToList();
            int height = sizes.Count > 0 ? sizes.Max(x => x.s.Height) : 0;
            int width = proposed.Width > 0 ? proposed.Width : sizes.Sum(x => x.s.Width + x.c.Margin.Horizontal);
            return new Size(width, height);
        }
    }

    /// <summary>A line of a list: its sign, a title that all lines of the list give the same width, and its text.</summary>
    sealed class Line
    {
        public Mark Mark;
        public string Title, Text;
        /// <summary>A word at the line's right end, in gray, such as "current".</summary>
        public string Side;
        public bool Strong;
        public Color Color = Color.Empty;

        public Line() { }

        public Line(Mark mark, string text)
        {
            Mark = mark;
            Text = text;
        }
    }

    /// <summary>
    /// A list of lines with a sign before each: the check of this PC, the steps of the installation, what a
    /// removal does. It draws itself, with text that wraps, and is as tall as its lines.
    /// </summary>
    sealed class LinesBox : Control
    {
        public readonly List<Line> Lines = new List<Line>();
        const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;

        public LinesBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Margin = new Padding(0, 0, 0, 8);
        }

        public void Set(IEnumerable<Line> lines)
        {
            Lines.Clear();
            Lines.AddRange(lines);
            Changed();
        }

        /// <summary>The lines changed: their heights may have, and with them the place of what is below.</summary>
        public void Changed()
        {
            AccessibleName = string.Join(". ", Lines.Select(l => (l.Title != null ? l.Title + ": " : "") + l.Text));
            Invalidate();
            Parent?.PerformLayout();
        }

        int MarkSize => Font.Height;
        int Gap => Math.Max(4, Font.Height / 2);
        int Space => Math.Max(3, Font.Height / 3);

        Font bold;

        /// <summary>The list's own font in bold: it follows the font as that changes with the screen's scale.</summary>
        Font Bold => bold ?? (bold = new Font(Font, FontStyle.Bold));

        protected override void OnFontChanged(EventArgs e)
        {
            bold = null;
            base.OnFontChanged(e);
            Invalidate();
        }

        int TitleWidth()
        {
            int width = 0;
            foreach (Line l in Lines.Where(l => !string.IsNullOrEmpty(l.Title)))
                width = Math.Max(width, TextRenderer.MeasureText(l.Title, Bold, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width);
            return width > 0 ? width + Gap * 2 : 0;
        }

        /// <summary>The rectangle of each line's text at a width, and the height of the whole.</summary>
        List<Rectangle> Measure(int width, out int total)
        {
            var rows = new List<Rectangle>();
            int x = MarkSize + Gap + TitleWidth(), y = 0;
            foreach (Line l in Lines)
            {
                int side = string.IsNullOrEmpty(l.Side) ? 0 : TextRenderer.MeasureText(l.Side, Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + Gap;
                int w = Math.Max(40, width - x - side);
                int h = Math.Max(MarkSize, TextRenderer.MeasureText(l.Text ?? "", l.Strong ? Bold : Font, new Size(w, int.MaxValue), Flags).Height);
                rows.Add(new Rectangle(x, y, w, h));
                y += h + Space;
            }
            total = Math.Max(0, y - Space);
            return rows;
        }

        public override Size GetPreferredSize(Size proposed)
        {
            int width = proposed.Width > 0 ? proposed.Width : Width;
            Measure(width, out int total);
            return new Size(width, total);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var rows = Measure(ClientSize.Width, out _);
            int titles = TitleWidth();
            for (int i = 0; i < Lines.Count; i++)
            {
                Line l = Lines[i];
                Rectangle r = rows[i];
                Ui.DrawMark(e.Graphics, l.Mark, new RectangleF(0, r.Y + (Math.Min(r.Height, Font.Height) - MarkSize) / 2f, MarkSize, MarkSize));
                Color color = !Enabled ? SystemColors.GrayText : l.Color.IsEmpty ? ForeColor : l.Color;
                if (titles > 0 && !string.IsNullOrEmpty(l.Title))
                    TextRenderer.DrawText(e.Graphics, l.Title, Bold, new Rectangle(MarkSize + Gap, r.Y, titles, r.Height), color, Flags);
                TextRenderer.DrawText(e.Graphics, l.Text ?? "", l.Strong ? Bold : Font, r, color, Flags);
                if (!string.IsNullOrEmpty(l.Side))
                    TextRenderer.DrawText(e.Graphics, l.Side, Font, new Rectangle(r.Right, r.Y, ClientSize.Width - r.Right, r.Height), SystemColors.GrayText,
                        TextFormatFlags.Right | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
        }
    }

    /// <summary>A box for a number or a size that shows, while it is empty, what happens if it stays empty.</summary>
    sealed class HintBox : TextBox
    {
        string hint = "";

        public string Hint
        {
            get => hint;
            set
            {
                hint = value ?? "";
                if (IsHandleCreated)
                    SendMessage(Handle, 0x1501 /* EM_SETCUEBANNER */, (IntPtr)1, hint);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (hint.Length > 0)
                SendMessage(Handle, 0x1501, (IntPtr)1, hint);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, string lParam);
    }

    /// <summary>
    /// Windows' own dialog for a folder, the one Explorer's programs show, as the Control Center has it:
    /// Windows Forms' FolderBrowserDialog of the .NET Framework shows the old tree of folders instead.
    /// </summary>
    static class FolderPicker
    {
        const uint FOS_NOCHANGEDIR = 0x8, FOS_PICKFOLDERS = 0x20, FOS_FORCEFILESYSTEM = 0x40;
        const uint SIGDN_FILESYSPATH = 0x80058000;
        const int ERROR_CANCELLED = unchecked((int)0x800704C7);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialog
        {
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
        interface IFileDialog
        {
            [PreserveSig]
            int Show(IntPtr parent);
            void SetFileTypes(uint count, IntPtr specs);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr sink, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, int place);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int result);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        interface IShellItem
        {
            void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid interfaceId, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid interfaceId, out IShellItem item);

        /// <summary>Asks for a folder: its path, or null where the person cancelled. It opens at @start, or at the nearest folder above it that exists.</summary>
        public static string Pick(IWin32Window owner, string title, string start = null)
        {
            var dialog = (IFileDialog)new FileOpenDialog();
            try
            {
                dialog.GetOptions(out uint options);
                dialog.SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR);
                dialog.SetTitle(title);
                try
                {
                    while (!string.IsNullOrEmpty(start) && !Directory.Exists(start))
                        start = Path.GetDirectoryName(start);
                    if (!string.IsNullOrEmpty(start))
                    {
                        Guid shellItem = typeof(IShellItem).GUID;
                        SHCreateItemFromParsingName(start, IntPtr.Zero, ref shellItem, out IShellItem folder);
                        dialog.SetFolder(folder);
                    }
                }
                catch (Exception e) when (e is COMException || e is ArgumentException || e is IOException)
                {
                    // A folder the shell does not know: the dialog opens where it last was.
                }
                int hr = dialog.Show(owner?.Handle ?? IntPtr.Zero);
                if (hr == ERROR_CANCELLED)
                    return null;
                Marshal.ThrowExceptionForHR(hr);
                dialog.GetResult(out IShellItem result);
                result.GetDisplayName(SIGDN_FILESYSPATH, out string path);
                return path;
            }
            finally
            {
                Marshal.ReleaseComObject(dialog);
            }
        }
    }
}
