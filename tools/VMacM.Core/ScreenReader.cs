// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM
{
    /// <summary>A line of text on a VM's screen, with the place it stands at in the picture's pixels.</summary>
    public sealed class ScreenLine
    {
        public string Text;
        public Rectangle Box;
        /// <summary>The text as comparisons take it: small letters and digits alone, and what a reader mixes up (l, I, 1) as one letter.</summary>
        public string Plain => ScreenReader.Plain(Text);
    }

    /// <summary>
    /// Reads the text on a VM's screen: a picture of it through QEMU, and Windows' own text
    /// recognition. Windows brings that with its language packs; it is reached through the
    /// Windows Runtime types .NET loads by name, so vMac-M's build needs no Windows SDK for it.
    /// </summary>
    public static class ScreenReader
    {
        static Type engineType, decoderType, bitmapType, resultType;
        static MethodInfo asRandomAccessStream, asTask;
        static string unavailable;
        static bool loaded;

        static void Load()
        {
            if (loaded)
                return;
            loaded = true;
            try
            {
                engineType = Type.GetType("Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType=WindowsRuntime", true);
                resultType = Type.GetType("Windows.Media.Ocr.OcrResult, Windows.Foundation, ContentType=WindowsRuntime", true);
                decoderType = Type.GetType("Windows.Graphics.Imaging.BitmapDecoder, Windows.Foundation, ContentType=WindowsRuntime", true);
                bitmapType = Type.GetType("Windows.Graphics.Imaging.SoftwareBitmap, Windows.Foundation, ContentType=WindowsRuntime", true);
                Assembly runtime = Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
                asRandomAccessStream = runtime.GetType("System.IO.WindowsRuntimeStreamExtensions", true).GetMethod("AsRandomAccessStream", new[] { typeof(Stream) });
                asTask = runtime.GetType("System.WindowsRuntimeSystemExtensions", true).GetMethods()
                    .First(m => m.Name == "AsTask" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1 &&
                                m.GetParameters()[0].ParameterType.Name.StartsWith("IAsyncOperation`1", StringComparison.Ordinal));
            }
            catch (Exception e) when (e is TypeLoadException || e is FileNotFoundException || e is FileLoadException || e is InvalidOperationException ||
                                      e is PlatformNotSupportedException || e is BadImageFormatException)
            {
                unavailable = "This Windows has no text recognition for programs (" + e.Message + ").";
            }
        }

        static object Await(object operation, Type result)
        {
            var task = (Task)asTask.MakeGenericMethod(result).Invoke(null, new[] { operation });
            if (!task.Wait(TimeSpan.FromSeconds(60)))
                throw new VMacException("Windows' text recognition does not answer.");
            return task.GetType().GetProperty("Result").GetValue(task);
        }

        public static string Plain(string text)
        {
            var sb = new StringBuilder();
            foreach (char c in (text ?? "").ToLowerInvariant())
            {
                if (c == 'l' || c == '1' || c == '|')
                    sb.Append('i');
                else if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                    sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>The lines of text in a picture file. @size gets the picture's size in pixels.</summary>
        public static List<ScreenLine> ReadFile(string picture, out Size size)
        {
            Load();
            if (unavailable != null)
                throw new VMacException(unavailable);
            var lines = new List<ScreenLine>();
            try
            {
                using (FileStream file = File.OpenRead(picture))
                {
                    object stream = asRandomAccessStream.Invoke(null, new object[] { file });
                    MethodInfo create = decoderType.GetMethods().First(m => m.Name == "CreateAsync" && m.GetParameters().Length == 1);
                    dynamic decoder = Await(create.Invoke(null, new[] { stream }), decoderType);
                    dynamic bitmap = Await(decoder.GetSoftwareBitmapAsync(), bitmapType);
                    size = new Size((int)bitmap.PixelWidth, (int)bitmap.PixelHeight);
                    dynamic engine = engineType.GetMethod("TryCreateFromUserProfileLanguages").Invoke(null, null);
                    if (engine == null)
                        throw new VMacException("Windows has no text recognition for the languages of this account: add one of them with its language pack " +
                                                "in Settings > Time & language > Language & region.");
                    dynamic result = Await(engine.RecognizeAsync(bitmap), resultType);
                    foreach (dynamic line in result.Lines)
                    {
                        double left = double.MaxValue, top = double.MaxValue, right = 0, bottom = 0;
                        foreach (dynamic word in line.Words)
                        {
                            dynamic r = word.BoundingRect;
                            left = Math.Min(left, (double)r.X);
                            top = Math.Min(top, (double)r.Y);
                            right = Math.Max(right, (double)r.X + (double)r.Width);
                            bottom = Math.Max(bottom, (double)r.Y + (double)r.Height);
                        }
                        if (right > left)
                            lines.Add(new ScreenLine { Text = (string)line.Text, Box = Rectangle.FromLTRB((int)left, (int)top, (int)right, (int)bottom) });
                    }
                }
            }
            catch (TargetInvocationException e)
            {
                throw new VMacException("Windows' text recognition failed: " + (e.InnerException?.Message ?? e.Message));
            }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException e)
            {
                throw new VMacException("Windows' text recognition answered in a form vMac-M does not read: " + e.Message);
            }
            return lines;
        }

        /// <summary>The lines of text on a running VM's screen.</summary>
        public static List<ScreenLine> Read(Vm vm, out Size size)
        {
            string picture = Path.Combine(vm.Dir, "screen-" + Guid.NewGuid().ToString("n").Substring(0, 8) + ".png");
            try
            {
                ScreenPicture.Save(vm, picture);
                return ReadFile(picture, out size);
            }
            finally
            {
                try
                {
                    File.Delete(picture);
                }
                catch (IOException)
                {
                }
            }
        }

        /// <summary>
        /// Clicks at a place of the VM's screen, given in the pixels of a picture of @screen's size.
        /// The pointer goes there in two moves and rests a moment: macOS takes a click right after
        /// a jump of the pointer for the place the pointer came from.
        /// </summary>
        public static void Click(Vm vm, Point at, Size screen)
        {
            Dictionary<string, object> Abs(string axis, int value) => new Dictionary<string, object>
            {
                ["type"] = "abs", ["data"] = new Dictionary<string, object> { ["axis"] = axis, ["value"] = value },
            };
            Dictionary<string, object> Button(bool down) => new Dictionary<string, object>
            {
                ["type"] = "btn", ["data"] = new Dictionary<string, object> { ["down"] = down, ["button"] = "left" },
            };
            int X(int px) => Math.Max(0, Math.Min(32767, (int)Math.Round(px * 32767.0 / Math.Max(1, screen.Width - 1))));
            int Y(int px) => Math.Max(0, Math.Min(32767, (int)Math.Round(px * 32767.0 / Math.Max(1, screen.Height - 1))));
            using (var qmp = new QmpClient(vm.Socket("vmac-qmp"), 5000))
            {
                void Send(params Dictionary<string, object>[] events) =>
                    qmp.Execute("input-send-event", new Dictionary<string, object> { ["events"] = events });
                Send(Abs("x", X(at.X - 12)), Abs("y", Y(at.Y - 6)));
                Thread.Sleep(250);
                Send(Abs("x", X(at.X)), Abs("y", Y(at.Y)));
                Thread.Sleep(400);
                Send(Button(true));
                Thread.Sleep(120);
                Send(Button(false));
            }
        }
    }

    /// <summary>
    /// macOS's first-run assistant for a new account: the window that asks to sign in to an
    /// Apple Account and to choose settings before the desktop shows. The account's own record
    /// of the assistant keeps most of its pages away; the page for the Apple Account comes all
    /// the same (macOS 27.2.1). This reads the page's words from the screen and clicks the choice
    /// that sets nothing up, page by page, until the assistant has ended.
    /// </summary>
    public static class FirstRunAssistant
    {
        /// <summary>
        /// The words to click, the first that the screen shows: each declines, skips or goes on.
        /// A text ending in = must be the whole line (Skip, not Don't Skip).
        /// </summary>
        static readonly string[] Choices =
        {
            "Sign in Later in Settings", "Other Sign-In Options", "Set Up Later", "Skip=", "Not Now", "Don't Share", "Don't Use", "Later=",
            "Continue Without", "Agree=", "Continue=", "Done=", "Get Started", "OK=",
        };

        public static bool Shows(Vm vm, CancellationToken cancel = default) =>
            GuestRun.Run(vm, GuestCommand.Shell("/usr/bin/pgrep -x 'Setup Assistant' >/dev/null && echo yes; true"), 120, cancel).Text.Contains("yes");

        /// <summary>
        /// Takes the assistant through its pages. It fails where a page shows nothing this knows
        /// to click, or the assistant has not ended after @seconds; the picture of the screen it
        /// stopped at is kept in the VM's folder, and the message names it.
        /// </summary>
        public static void Finish(Vm vm, Action<string> say, int seconds = 900, CancellationToken cancel = default)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            string lastScreen = null;
            int same = 0;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (!Shows(vm, cancel))
                    return;
                List<ScreenLine> lines = ScreenReader.Read(vm, out Size size);
                ScreenLine target = null;
                string choice = null;
                foreach (string c in Choices)
                {
                    bool whole = c.EndsWith("=", StringComparison.Ordinal);
                    string plain = ScreenReader.Plain(c);
                    target = lines.FirstOrDefault(l => whole ? l.Plain == plain : l.Plain.Contains(plain));
                    if (target != null)
                    {
                        choice = c.TrimEnd('=');
                        break;
                    }
                }
                string screen = string.Join("|", lines.Select(l => l.Plain));
                same = screen == lastScreen ? same + 1 : 0;
                lastScreen = screen;
                if (DateTime.UtcNow > until || same >= 8 || (target == null && same >= 4))
                {
                    string kept = Path.Combine(vm.Dir, "first-run-assistant.png");
                    try
                    {
                        ScreenPicture.Save(vm, kept);
                    }
                    catch (Exception e) when (e is VMacException || e is IOException)
                    {
                        kept = null;
                    }
                    throw new VMacException($"macOS's first-run assistant in {vm.DisplayName} shows a page vMac-M does not know how to answer" +
                                            (kept != null ? $" ({kept})" : "") + $". Go through it once in the VM's window (\"vmacmctl stop {vm.Name}\", " +
                                            $"\"vmacmctl start {vm.Name} --view window\"), shut the VM down, and run the build again: it goes on from here.");
                }
                if (target != null)
                {
                    say?.Invoke($"The first-run assistant: choosing \"{choice}\"");
                    // A choice with an arrow after it is a menu: the click goes on its words, left of the arrow.
                    ScreenReader.Click(vm, new Point(target.Box.Left + Math.Min(target.Box.Width / 2, 60), target.Box.Top + target.Box.Height / 2), size);
                }
                if (cancel.WaitHandle.WaitOne(3000))
                    cancel.ThrowIfCancellationRequested();
            }
        }
    }
}
