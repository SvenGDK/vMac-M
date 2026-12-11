// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using VMacM.Xcode;
using IDataObject = System.Windows.Forms.IDataObject;

namespace VMacM.App
{
    /// <summary>
    /// Drag and drop between Windows and macOS's windows in Coherence.
    ///
    /// From Windows: files, folders and text dropped on one of macOS's windows. Files inside a
    /// folder Windows shares with the VM are in macOS already; others are copied into the VM's
    /// transfer folder first (Transfer.cs). The agent then brings them to the Mac's own disk, as
    /// macOS's apps take a dragged file from there alone, and drops them at the pointer as a drag
    /// within macOS would. So macOS gets copies, and never the files of Windows themselves. A note
    /// beside the pointer shows how far a copy that takes a while is, with a button to end it.
    ///
    /// To Windows: the agent says when a drag begins in macOS and what it carries. Once the pointer
    /// leaves macOS's windows with it, Windows' own drag begins beside macOS's, which waits where it
    /// was: over macOS's windows again, macOS's drag goes on, and ends there as any drag within
    /// macOS. Dropped on Windows, the files come out of macOS through the transfer folder, where
    /// they are not in a shared folder anyway, and macOS's drag is called off.
    /// </summary>
    sealed partial class CoherenceController
    {
        /// <summary>What a drag that began in macOS carries, as the agent named it.</summary>
        sealed class GuestDrag
        {
            public List<(string Path, bool Folder, long Size)> Files = new List<(string, bool, long)>();
            public string Text;
        }

        /// <summary>A drop of Windows on its way into macOS.</summary>
        sealed class DropIn
        {
            public long Id;
            public TransferNote Note;
            /// <summary>Its folder in the transfer folder, where it has one.</summary>
            public string Batch;
            /// <summary>The bytes Windows copies into the transfer folder, and those macOS copies to its disk.</summary>
            public long HostBytes, Bytes;
            public readonly CancellationTokenSource Cancel = new CancellationTokenSource();
            /// <summary>The agent has it.</summary>
            public bool Sent;
            /// <summary>The agent drops it this moment: Windows' pointer says nothing to macOS.</summary>
            public bool Holding;
            public DateTime Began = DateTime.UtcNow, Heard = DateTime.UtcNow, HeldSince;
            public Point At;
            public System.Windows.Forms.Timer Watch;
        }

        GuestDrag guestDrag;
        DragOut dragOut, exporting;
        DropIn dropIn;
        long dropSerial;
        bool toldNoTransfer;

        bool DragAndDrop => Vm.Settings.DragAndDrop && Session.AgentReady;

        // ------------------------------------------------------------------ from Windows

        /// <summary>Whether one of macOS's windows takes what a drag of Windows carries: files, folders or text, one drop at a time.</summary>
        public bool Takes(IDataObject data)
        {
            if (!Active || !DragAndDrop || data == null || dropIn != null || input == null)
                return false;
            return data.GetDataPresent(DataFormats.FileDrop) || data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text);
        }

        /// <summary>A drag of Windows moves over one of macOS's windows: macOS's pointer goes along, so its apps show what lies under it.</summary>
        public void Hover(Point screen) => input?.Move(screen);

        /// <summary>The point of macOS's screen, in its points, that lies at a point of Windows' screen.</summary>
        (double x, double y) ToMac(Point screen) =>
            (Math.Max(0, Math.Min(screenW - 1, (screen.X - originX) / scale)), Math.Max(0, Math.Min(screenH - 1, (screen.Y - originY) / scale)));

        /// <summary>Files, folders or text of Windows were dropped on a window of macOS, at a point of Windows' screen.</summary>
        public void DropFromWindows(IDataObject data, Point screen, CoherenceWindow onto)
        {
            string[] paths = data.GetDataPresent(DataFormats.FileDrop) ? data.GetData(DataFormats.FileDrop) as string[] : null;
            string text = paths == null || paths.Length == 0
                ? (data.GetData(DataFormats.UnicodeText) ?? data.GetData(DataFormats.Text)) as string : null;
            if ((paths == null || paths.Length == 0) && string.IsNullOrEmpty(text))
                return;
            var (x, y) = ToMac(screen);
            var drop = new DropIn { Id = ++dropSerial, At = screen };
            drop.Note = new TransferNote($"Copying to {Vm.DisplayName}", () => CancelDrop(drop));
            drop.Watch = new System.Windows.Forms.Timer { Interval = 250 };
            drop.Watch.Tick += (s, e) => WatchDrop(drop);
            drop.Watch.Start();
            dropIn = drop;
            if (paths != null && paths.Length > 0)
                SendFiles(drop, paths, x, y, onto.Mac);
            else
                SendDrop(drop, x, y, onto.Mac, null, text);
        }

        void SendFiles(DropIn drop, string[] paths, double x, double y, MacWindow target)
        {
            // What lies in a folder Windows shares with the VM is in macOS already.
            MacPathMap map = null;
            try
            {
                map = MacPathMap.For(Vm);
            }
            catch (Exception e) when (e is VMacException || e is IOException)
            {
                Log.Warn($"{Vm.Name}: drag and drop: {e.Message}");
            }
            var mac = new string[paths.Length];
            var copy = new List<int>();
            for (int i = 0; i < paths.Length; i++)
            {
                mac[i] = map?.ToMacShared(paths[i]);
                if (mac[i] == null)
                    copy.Add(i);
            }
            string macFolder = null;
            if (copy.Count > 0)
            {
                if (!Transfer.Has(Vm))
                {
                    EndDrop(drop);
                    host.Notify($"{Vm.DisplayName} takes files by drag and drop from its next start: shut it down and start it again. " +
                                "Files in a folder you share with it go now.", ToolTipIcon.Warning);
                    return;
                }
                (drop.Batch, macFolder) = Transfer.NewBatch(Vm, true);
            }
            string[] sources = copy.Select(i => paths[i]).ToArray();
            string folder = drop.Batch;
            Task.Run(() =>
            {
                try
                {
                    drop.Bytes = Transfer.Measure(paths).Bytes;
                    drop.HostBytes = sources.Length > 0 ? Transfer.Measure(sources).Bytes : 0;
                    long all = drop.HostBytes + drop.Bytes;
                    List<string> made = sources.Length > 0
                        ? Transfer.CopyIn(sources, folder, done => drop.Note.Report(done, all), () => drop.Cancel.IsCancellationRequested)
                        : new List<string>();
                    host.Post(() =>
                    {
                        if (dropIn != drop)
                            return;
                        for (int k = 0; k < copy.Count && k < made.Count; k++)
                            mac[copy[k]] = macFolder + "/" + Path.GetFileName(made[k]);
                        string[] there = mac.Where(p => p != null).ToArray();
                        if (there.Length > 0 && Active)
                            SendDrop(drop, x, y, target, there, null);
                        else
                            EndDrop(drop);
                    });
                }
                catch (OperationCanceledException)
                {
                    // CancelDrop() ended it, and takes the folder away.
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    host.Post(() =>
                    {
                        if (dropIn != drop)
                            return;
                        EndDrop(drop);
                        host.Notify($"The files did not go to {Vm.DisplayName}: {e.Message}", ToolTipIcon.Warning);
                    });
                }
            });
        }

        void SendDrop(DropIn drop, double x, double y, MacWindow target, string[] files, string text)
        {
            if (input == null || dropIn != drop || Session.Ended)
            {
                EndDrop(drop);
                return;
            }
            drop.Sent = true;
            drop.Heard = DateTime.UtcNow;
            // The window the drop is for comes to the front in macOS, as it lies in Windows: no other window of macOS gets the drop.
            if (target != null && target.Layer == 0)
                Session.Send(AgentMessage.Activate, new Dictionary<string, object> { ["pid"] = target.Pid, ["id"] = target.Id });
            var m = new Dictionary<string, object> { ["id"] = drop.Id, ["x"] = Math.Round(x), ["y"] = Math.Round(y) };
            if (files != null)
            {
                m["files"] = files;
                // Those of the transfer folder come to the Mac's disk first; a file of a shared folder is dropped where it is.
                m["copy"] = files.Select(f => f.StartsWith(Transfer.MacRoot + "/", StringComparison.Ordinal)).ToArray();
            }
            if (text != null)
                m["text"] = text;
            Session.Send(AgentMessage.Drop, m);
        }

        /// <summary>Four times a second while a drop is on its way: its note shows once it takes a while, and an agent that went silent ends it.</summary>
        void WatchDrop(DropIn drop)
        {
            if (dropIn != drop)
            {
                drop.Watch.Dispose();
                return;
            }
            DateTime now = DateTime.UtcNow;
            if (!drop.Holding && !drop.Note.Shown && (now - drop.Began).TotalMilliseconds > 700)
                drop.Note.ShowAt(drop.At);
            // The agent's part with the pointer takes under a second: Windows' pointer is macOS's again after that, whatever became of it.
            if (drop.Holding && (now - drop.HeldSince).TotalSeconds > 6)
            {
                drop.Holding = false;
                input?.Hold(false);
            }
            if (drop.Sent && ((now - drop.Heard).TotalSeconds > 30 || Session.Ended))
            {
                EndDrop(drop);
                host.Notify($"{Vm.DisplayName} did not take what you dropped: its tools stopped answering.", ToolTipIcon.Warning);
            }
        }

        void CancelDrop(DropIn drop)
        {
            drop.Cancel.Cancel();
            if (drop.Sent && !Session.Ended)
                Session.Send(AgentMessage.Drop, new Dictionary<string, object> { ["id"] = drop.Id, ["cancel"] = true });
            EndDrop(drop);
        }

        void EndDrop(DropIn drop)
        {
            if (dropIn == drop)
                dropIn = null;
            drop.Watch?.Dispose();
            drop.Note.Close();
            if (drop.Holding)
            {
                drop.Holding = false;
                input?.Hold(false);
            }
            // What the transfer folder held of it has done its part: macOS has its own copies, or wants none.
            string batch = drop.Batch;
            drop.Batch = null;
            if (batch != null)
            {
                Task.Run(() =>
                {
                    // A copy that was ended lets go of its last file first.
                    Thread.Sleep(300);
                    Transfer.Remove(batch);
                });
            }
        }

        /// <summary>The agent's word on a drop it works on: how far its copy is, or that it drops now. On the app's thread.</summary>
        public void OnDropping(Dictionary<string, object> json)
        {
            DropIn drop = dropIn;
            if (drop == null || json.Long("id") != drop.Id)
                return;
            drop.Heard = DateTime.UtcNow;
            if (json.Bool("begin"))
            {
                drop.Note.Close();
                drop.Holding = true;
                drop.HeldSince = DateTime.UtcNow;
                input?.Hold(true);
                return;
            }
            drop.Note.Report(drop.HostBytes + json.Long("copied"), drop.HostBytes + drop.Bytes);
        }

        /// <summary>The agent's word on how a drop ended: on the app's thread.</summary>
        public void OnDropped(Dictionary<string, object> json)
        {
            DropIn drop = dropIn;
            if (drop == null || json.Long("id") != drop.Id)
                return;
            EndDrop(drop);
            if (json.Bool("ok"))
                return;
            switch (json.Str("why"))
            {
                case "cancelled":
                    break;
                case "accessibility":
                    host.Notify($"macOS takes what you drop once vMac-M Agent is allowed in {Vm.DisplayName}'s System Settings > Privacy & Security > " +
                                "Accessibility. The Control Center asks macOS for it: VM > Ask macOS for permissions.", ToolTipIcon.Warning);
                    break;
                case "volumes":
                    host.Notify($"macOS did not let vMac-M Agent read the files. In {Vm.DisplayName}, open System Settings > Privacy & Security > " +
                                "Files & Folders and switch Network Volumes on for vMac-M Agent, then drop them again.", ToolTipIcon.Warning);
                    break;
                case "refused":
                    host.Notify($"The app in {Vm.DisplayName} did not take what you dropped there.");
                    break;
                case "copy":
                    host.Notify($"The files did not reach {Vm.DisplayName}'s disk: it may be full.", ToolTipIcon.Warning);
                    break;
                default:
                    host.Notify($"{Vm.DisplayName} could not take what you dropped.", ToolTipIcon.Warning);
                    break;
            }
        }

        // -------------------------------------------------------------------- to Windows

        /// <summary>The agent's word that a drag began in macOS, with what it carries, or ended: on the app's thread.</summary>
        public void OnDrag(Dictionary<string, object> json)
        {
            if (!json.Bool("active"))
            {
                guestDrag = null;
                return;
            }
            var drag = new GuestDrag { Text = json.Str("text") };
            foreach (var f in (json.List("files") ?? new List<object>()).OfType<Dictionary<string, object>>())
            {
                string path = f.Str("path");
                if (!string.IsNullOrEmpty(path))
                    drag.Files.Add((path, f.Bool("folder"), f.Long("size")));
            }
            guestDrag = drag.Files.Count > 0 || !string.IsNullOrEmpty(drag.Text) ? drag : null;
        }

        /// <summary>
        /// The pointer moved with the left button down, on a window of macOS that holds the mouse.
        /// With a drag of macOS in hand, over a window that is none of macOS's: Windows' drag begins.
        /// Returns whether it did, and has ended.
        /// </summary>
        public bool PointerMoved(Form form, Point screen)
        {
            if (guestDrag == null || dragOut != null || dropIn != null || !DragAndDrop || !Active || input == null)
                return false;
            IntPtr under = Win32.GetAncestor(Win32.WindowFromPoint(new Win32.POINT { X = screen.X, Y = screen.Y }), 2 /* GA_ROOT */);
            if (under == IntPtr.Zero || Owns(under))
                return false;
            var data = new DragOut(this, guestDrag);
            if (data.Empty)
            {
                // Files alone, and no way out for them: said once, and the drag stays macOS's.
                guestDrag = null;
                if (!toldNoTransfer)
                {
                    toldNoTransfer = true;
                    host.Notify($"{Vm.DisplayName} gives files to Windows by drag and drop from its next start: shut it down and start it again.", ToolTipIcon.Warning);
                }
                return false;
            }
            DragToWindows(form, data);
            return true;
        }

        void DragToWindows(Form form, DragOut data)
        {
            dragOut = data;
            // macOS's drag waits where it is, its button down: over macOS's windows again, it goes on.
            input.Hold(true);
            form.Capture = false;
            DragDropEffects effect = DragDropEffects.None;
            try
            {
                effect = form.DoDragDrop(data, DragDropEffects.Copy);
            }
            catch (Exception e) when (e is ExternalException || e is InvalidOperationException)
            {
                Log.Warn($"{Vm.Name}: drag and drop: {e.Message}");
            }
            dragOut = null;
            guestDrag = null;
            if (input == null)
            {
                // Coherence ended meanwhile.
                data.Forget();
                return;
            }
            input.Hold(false);
            if (data.EndedInMacos)
            {
                // Dropped on a window of macOS: its own drag ended there, as the button went up.
                data.Forget();
                return;
            }
            // Dropped on Windows, or given up: macOS's drag is called off where it waits, and nothing moves in macOS.
            // Escape first, and the button a moment later: the keyboard and the mouse are two devices to macOS,
            // and a button that went up before the key had dropped the things where the pointer waited.
            input.KeyEvent(0x01, 0x1B, true);
            input.KeyEvent(0x01, 0x1B, false);
            input.Pause(200);
            input.Button("left", false, 0);
            if (effect == DragDropEffects.None || !data.Asked)
                data.Forget();
        }

        /// <summary>Windows' drag of macOS's own things is over one of macOS's windows: macOS's drag goes on there. Returns whether it is that drag.</summary>
        public bool DragCameBack(IDataObject data, Point screen)
        {
            if (dragOut == null || input == null || !data.GetDataPresent(OwnDrag))
                return false;
            input.Hold(false);
            input.Move(screen);
            return true;
        }

        /// <summary>Windows' drag of macOS's own things left macOS's window again: macOS's drag waits.</summary>
        public void DragLeftAgain()
        {
            if (dragOut != null)
                input?.Hold(true);
        }

        /// <summary>Windows' drag of macOS's own things was dropped on one of macOS's windows: the button goes up in macOS, where its own drag ends.</summary>
        public void DropCameBack(Point screen)
        {
            if (dragOut == null || input == null)
                return;
            dragOut.EndedInMacos = true;
            input.Hold(false);
            input.Move(screen);
            input.Button("left", false, 0);
        }

        /// <summary>The agent's word that the files of a drag are in the transfer folder, or did not get there: on the app's thread.</summary>
        public void OnExported(Dictionary<string, object> json) => exporting?.Exported(json.Str("batch"), json.Bool("ok"), json.Bool("denied"));

        /// <summary>Coherence ends: what was on its way between the two stops.</summary>
        void EndDragDrop()
        {
            if (dropIn != null)
                CancelDrop(dropIn);
            exporting?.Fail();
            guestDrag = null;
        }

        /// <summary>
        /// What Windows' drag of a macOS drag carries: the files' places on Windows, known at once, and
        /// the files themselves once Windows drops them. A file in a folder Windows shares with the VM
        /// is where it is; the others are asked of the agent, which copies them into the transfer
        /// folder, a moment after the drag left macOS's windows, or at once where a program asks for
        /// them. At the drop, the answer waits for that copy. Explorer and other programs that know
        /// how ask for the files beside their own work (IDataObjectAsyncCapability), so their windows
        /// stay alive during the wait, and say when they are done with them.
        /// </summary>
        sealed class DragOut : DataObject, IDataObjectAsyncCapability
        {
            readonly CoherenceController owner;
            readonly string[] windows;
            readonly List<string> export = new List<string>();
            readonly string batchFolder, batchMac, text;
            readonly long bytes;
            readonly System.Windows.Forms.Timer later = new System.Windows.Forms.Timer { Interval = 400 };
            bool started, done, failed, denied, forgotten, inOperation;
            TransferNote note;

            public bool EndedInMacos;
            /// <summary>Whether a program of Windows asked for the files: one may have taken them.</summary>
            public bool Asked { get; private set; }
            /// <summary>Nothing of the drag can go to Windows.</summary>
            public bool Empty => windows.Length == 0 && string.IsNullOrEmpty(text);

            public DragOut(CoherenceController owner, GuestDrag drag)
            {
                this.owner = owner;
                text = drag.Text;
                SetData(OwnDrag, "1");
                if (!string.IsNullOrEmpty(text))
                    SetData(DataFormats.UnicodeText, text);
                if (drag.Files.Count == 0)
                {
                    windows = new string[0];
                    done = true;
                    return;
                }
                MacPathMap map = null;
                try
                {
                    map = MacPathMap.For(owner.Vm);
                }
                catch (Exception e) when (e is VMacException || e is IOException)
                {
                    Log.Warn($"{owner.Vm.Name}: drag and drop: {e.Message}");
                }
                var places = new string[drag.Files.Count];
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool transfer = Transfer.Has(owner.Vm);
                for (int i = 0; i < drag.Files.Count; i++)
                {
                    string shared = map?.ToWindows(drag.Files[i].Path);
                    if (shared != null && (File.Exists(shared) || Directory.Exists(shared)))
                    {
                        places[i] = shared;
                        continue;
                    }
                    if (!transfer)
                        continue;
                    // Two files of one name from different folders can't lie in one: the second stays in macOS.
                    string name = drag.Files[i].Path.TrimEnd('/');
                    name = name.Substring(name.LastIndexOf('/') + 1);
                    if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !names.Add(name))
                        continue;
                    if (batchFolder == null)
                        (batchFolder, batchMac) = Transfer.NewBatch(owner.Vm, false);
                    places[i] = Path.Combine(batchFolder, name);
                    export.Add(drag.Files[i].Path);
                    bytes += drag.Files[i].Size;
                }
                windows = places.Where(p => p != null).ToArray();
                done = export.Count == 0;
                later.Tick += (s, e) => Start();
                if (!done)
                    later.Start();
            }

            /// <summary>Asks the agent for the files, once: it copies one drag's at a time, so a drag before this one that still waits gets none.</summary>
            void Start()
            {
                later.Stop();
                if (started || done || forgotten)
                    return;
                started = true;
                if (owner.exporting != this)
                    owner.exporting?.Fail();
                owner.exporting = this;
                owner.Session.Send(AgentMessage.Export, new Dictionary<string, object> { ["batch"] = batchMac, ["files"] = export.ToArray() });
            }

            public void Exported(string batch, bool ok, bool notAllowed)
            {
                if (batch != batchMac || done)
                    return;
                done = true;
                failed = !ok;
                denied = notAllowed;
            }

            public void Fail()
            {
                if (done)
                    return;
                done = true;
                failed = true;
            }

            /// <summary>The drag is over and Windows has what it wanted of it, or nothing: a copy that runs ends, and its folder goes.</summary>
            public void Forget()
            {
                if (forgotten)
                    return;
                forgotten = true;
                later.Dispose();
                if (batchFolder == null)
                    return;
                if (started && !done && owner.exporting == this && !owner.Session.Ended)
                    owner.Session.Send(AgentMessage.Export, new Dictionary<string, object> { ["batch"] = "", ["files"] = new string[0] });
                Fail();
                if (owner.exporting == this)
                    owner.exporting = null;
                string folder = batchFolder;
                Task.Run(() =>
                {
                    Thread.Sleep(500);
                    Transfer.Remove(folder);
                });
            }

            public override string[] GetFormats(bool autoConvert)
            {
                var formats = base.GetFormats(autoConvert).ToList();
                if (windows.Length > 0)
                    formats.Add(DataFormats.FileDrop);
                return formats.ToArray();
            }

            public override bool GetDataPresent(string format, bool autoConvert) =>
                (format == DataFormats.FileDrop && windows.Length > 0) || base.GetDataPresent(format, autoConvert);

            public override object GetData(string format, bool autoConvert)
            {
                if (format != DataFormats.FileDrop || windows.Length == 0)
                    return base.GetData(format, autoConvert);
                Asked = true;
                Start();
                // While the button is down, a program asks what the drag carries: names are enough.
                // Once it is up, the drop is made, and the files must be there.
                if ((Control.MouseButtons & MouseButtons.Left) == 0)
                    Wait();
                return failed ? null : windows;
            }

            /// <summary>Waits for the agent's copy, with a note of how far it is; the app's windows live on meanwhile.</summary>
            void Wait()
            {
                if (done)
                    return;
                DateTime began = DateTime.UtcNow, measured = DateTime.MinValue;
                Point at = System.Windows.Forms.Cursor.Position;
                while (!done && !owner.Session.Ended)
                {
                    DateTime now = DateTime.UtcNow;
                    if (note == null && (now - began).TotalMilliseconds > 500)
                    {
                        note = new TransferNote($"Getting files from {owner.Vm.DisplayName}", Fail);
                        note.ShowAt(at);
                    }
                    if (note != null && bytes > 0 && (now - measured).TotalMilliseconds > 500)
                    {
                        measured = now;
                        try
                        {
                            note.Report(Transfer.Measure(new[] { batchFolder }).Bytes, bytes);
                        }
                        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                        {
                            // a file the agent writes this moment
                        }
                    }
                    Application.DoEvents();
                    Thread.Sleep(20);
                }
                if (!done)
                    Fail();
                note?.Close();
                note = null;
                if (failed)
                {
                    if (owner.exporting == this && started && !owner.Session.Ended)
                        owner.Session.Send(AgentMessage.Export, new Dictionary<string, object> { ["batch"] = "", ["files"] = new string[0] });
                    owner.host.Notify(denied
                        ? $"macOS did not let vMac-M Agent reach the files. In {owner.Vm.DisplayName}, open System Settings > Privacy & Security > " +
                          "Files & Folders and switch on what vMac-M Agent lists there, then drag them again."
                        : $"The files did not come out of {owner.Vm.DisplayName}.", ToolTipIcon.Warning);
                }
            }

            // IDataObjectAsyncCapability: a program that copies the files beside its own work says when it begins and ends.
            public void SetAsyncMode(bool doOpAsync)
            {
            }

            public void GetAsyncMode(out bool isOpAsync) => isOpAsync = windows.Length > 0;

            public void StartOperation(IBindCtx reserved) => inOperation = true;

            public void InOperation(out bool inAsyncOp) => inAsyncOp = inOperation;

            public void EndOperation(int hResult, IBindCtx reserved, uint effects)
            {
                inOperation = false;
                // The program has its copies: those of the transfer folder go.
                owner.host.Post(Forget);
            }
        }
    }

    /// <summary>What a program that takes dropped files asks of their source to get them beside its own work, as Explorer does.</summary>
    [ComImport, Guid("3D8B0590-F691-11d2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDataObjectAsyncCapability
    {
        void SetAsyncMode([MarshalAs(UnmanagedType.Bool)] bool doOpAsync);
        void GetAsyncMode([MarshalAs(UnmanagedType.Bool)] out bool isOpAsync);
        void StartOperation(IBindCtx reserved);
        void InOperation([MarshalAs(UnmanagedType.Bool)] out bool inAsyncOp);
        void EndOperation(int hResult, IBindCtx reserved, uint effects);
    }

    /// <summary>A small note beside the pointer while files go to macOS or come from it: what happens, how far it is, and a button to end it.</summary>
    sealed class TransferNote
    {
        readonly string text;
        readonly Action cancel;
        Form form;
        Label label;
        ProgressBar bar;
        long lastDone = -1, lastOf;
        DateTime lastAt;
        bool closed;

        public TransferNote(string text, Action cancel)
        {
            this.text = text;
            this.cancel = cancel;
        }

        public bool Shown => form != null;

        sealed class Quiet : Form
        {
            protected override bool ShowWithoutActivation => true;

            protected override CreateParams CreateParams
            {
                get
                {
                    var cp = base.CreateParams;
                    // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST. Topmost by the style: a form with
                    // TopMost takes the keyboard as it shows, away from the macOS window the drop was for.
                    cp.ExStyle |= 0x08000000 | 0x80 | 0x8;
                    return cp;
                }
            }
        }

        /// <summary>Shows the note near a point of the screen: on the app's thread.</summary>
        public void ShowAt(Point near)
        {
            if (form != null || closed)
                return;
            form = new Quiet
            {
                FormBorderStyle = FormBorderStyle.FixedToolWindow, StartPosition = FormStartPosition.Manual, ShowInTaskbar = false,
                ControlBox = false, Text = "vMac-M", AutoScaleMode = AutoScaleMode.Dpi, Font = SystemFonts.MessageBoxFont,
            };
            float s = form.DeviceDpi / 96f;
            form.ClientSize = new Size((int)(300 * s), (int)(92 * s));
            label = new Label { Text = text, AutoEllipsis = true, Location = new Point((int)(10 * s), (int)(8 * s)), Size = new Size((int)(280 * s), (int)(18 * s)) };
            bar = new ProgressBar { Location = new Point((int)(10 * s), (int)(30 * s)), Size = new Size((int)(280 * s), (int)(16 * s)), Maximum = 1000 };
            var button = new Button { Text = "Cancel", Location = new Point((int)(215 * s), (int)(56 * s)), Size = new Size((int)(75 * s), (int)(26 * s)) };
            button.Click += (o, e) =>
            {
                Action end = cancel;
                Close();
                end?.Invoke();
            };
            form.Controls.Add(label);
            form.Controls.Add(bar);
            form.Controls.Add(button);
            Rectangle area = Screen.FromPoint(near).WorkingArea;
            form.Location = new Point(Math.Max(area.Left, Math.Min(area.Right - form.Width, near.X + 16)),
                                      Math.Max(area.Top, Math.Min(area.Bottom - form.Height, near.Y + 16)));
            form.Show();
            if (lastDone >= 0)
                Show(lastDone, lastOf);
        }

        void Show(long done, long of)
        {
            if (form == null || form.IsDisposed)
                return;
            bar.Value = of > 0 ? (int)Math.Max(0, Math.Min(1000, done * 1000 / of)) : 0;
            label.Text = of > 0 ? $"{text}: {VMacM.Cli.Output.Bytes(done)} of {VMacM.Cli.Output.Bytes(of)}" : text;
        }

        /// <summary>How far the transfer is: from any thread, ten times a second at most.</summary>
        public void Report(long done, long of)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - lastAt).TotalMilliseconds < 100 && done < of)
                return;
            lastAt = now;
            lastDone = done;
            lastOf = of;
            Form f = form;
            if (f == null || f.IsDisposed || !f.IsHandleCreated)
                return;
            try
            {
                if (f.InvokeRequired)
                    f.BeginInvoke((Action)(() => Show(done, of)));
                else
                    Show(done, of);
            }
            catch (InvalidOperationException)
            {
                // the note closed this moment
            }
        }

        /// <summary>Takes the note away for good: on the app's thread.</summary>
        public void Close()
        {
            closed = true;
            form?.Dispose();
            form = null;
        }
    }
}
