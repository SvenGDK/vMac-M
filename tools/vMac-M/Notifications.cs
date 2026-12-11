// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security;
using System.Text;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>
    /// Windows' notifications ("toasts"), through the Windows Runtime's own interfaces: the app is
    /// a program of the .NET Framework, which reaches them as COM interfaces. A notification shows
    /// under vMac-M's name and icon, stays in Windows' notification center, and tells the app when
    /// a person chooses it, one of its buttons, or closes it.
    /// </summary>
    static class Toasts
    {
        [ComImport, Guid("50AC103F-D235-4598-BBEF-98FE4D1A3AD4"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        interface IToastNotificationManagerStatics
        {
            IToastNotifier CreateToastNotifier();
            IToastNotifier CreateToastNotifierWithId([MarshalAs(UnmanagedType.HString)] string applicationId);
            [return: MarshalAs(UnmanagedType.IInspectable)] object GetTemplateContent(int type);
        }

        [ComImport, Guid("7AB93C52-0E48-4750-BA9D-1A4113981847"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        interface IToastNotificationManagerStatics2
        {
            IToastNotificationHistory History { get; }
        }

        [ComImport, Guid("5CADDC63-01D3-4C97-986F-0533483FEE14"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        interface IToastNotificationHistory
        {
            void RemoveGroup([MarshalAs(UnmanagedType.HString)] string group);
            void RemoveGroupWithId([MarshalAs(UnmanagedType.HString)] string group, [MarshalAs(UnmanagedType.HString)] string applicationId);
            void RemoveGroupedTagWithId([MarshalAs(UnmanagedType.HString)] string tag, [MarshalAs(UnmanagedType.HString)] string group,
                                        [MarshalAs(UnmanagedType.HString)] string applicationId);
            void RemoveGroupedTag([MarshalAs(UnmanagedType.HString)] string tag, [MarshalAs(UnmanagedType.HString)] string group);
            void Remove([MarshalAs(UnmanagedType.HString)] string tag);
            void Clear();
            void ClearWithId([MarshalAs(UnmanagedType.HString)] string applicationId);
        }

        [ComImport, Guid("75927B93-03F3-41EC-91D3-6E5BAC1B38E7"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        interface IToastNotifier
        {
            void Show(IToastNotification notification);
            void Hide(IToastNotification notification);
            /// <summary>0: notifications show; else why the person, a policy or a manifest keeps them from it.</summary>
            int Setting { get; }
        }

        [ComImport, Guid("04124B20-82C6-4229-B109-FD9ED4662B53"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        interface IToastNotificationFactory
        {
            IToastNotification CreateToastNotification([MarshalAs(UnmanagedType.IInspectable)] object content);
        }

        [ComImport, Guid("997E2675-059E-4E60-8B06-1760917C8B80"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        interface IToastNotification
        {
            [return: MarshalAs(UnmanagedType.IInspectable)] object GetContent();
            void SetExpirationTime(IntPtr value);
            IntPtr GetExpirationTime();
            EventRegistrationToken AddDismissed(IToastDismissedHandler handler);
            void RemoveDismissed(EventRegistrationToken token);
            EventRegistrationToken AddActivated(IToastActivatedHandler handler);
            void RemoveActivated(EventRegistrationToken token);
            EventRegistrationToken AddFailed(IntPtr handler);
            void RemoveFailed(EventRegistrationToken token);
        }

        [ComImport, Guid("9DFB9FD1-143A-490E-90BF-B9FBA7132DE7"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        interface IToastNotification2
        {
            string Tag { [param: MarshalAs(UnmanagedType.HString)] set; [return: MarshalAs(UnmanagedType.HString)] get; }
            string Group { [param: MarshalAs(UnmanagedType.HString)] set; [return: MarshalAs(UnmanagedType.HString)] get; }
            bool SuppressPopup { set; get; }
        }

        [ComImport, Guid("6CD0E74E-EE65-4489-9EBF-CA43E87BA637"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        interface IXmlDocumentIO
        {
            void LoadXml([MarshalAs(UnmanagedType.HString)] string xml);
        }

        [ComImport, Guid("E3BF92F3-C197-436F-8265-0625824F8DAC"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        interface IToastActivatedEventArgs
        {
            string Arguments { [return: MarshalAs(UnmanagedType.HString)] get; }
        }

        [ComImport, Guid("3F89D935-D9CB-4538-A0F0-FFE7659938F8"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        interface IToastDismissedEventArgs
        {
            /// <summary>0: the person closed it; 1: the app hid it; 2: its time on the screen ran out.</summary>
            int Reason { get; }
        }

        // The handlers of a notification's events: TypedEventHandler of ToastNotification and Object, and of ToastDismissedEventArgs.
        [ComImport, Guid("AB54DE2D-97D9-5528-B6AD-105AFE156530"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IToastActivatedHandler
        {
            void Invoke(IToastNotification sender, [MarshalAs(UnmanagedType.IInspectable)] object args);
        }

        [ComImport, Guid("61C2402F-0ED0-5A18-AB69-59F4AA99A368"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IToastDismissedHandler
        {
            void Invoke(IToastNotification sender, IToastDismissedEventArgs args);
        }

        [DllImport("combase.dll", PreserveSig = false)]
        static extern void RoGetActivationFactory([MarshalAs(UnmanagedType.HString)] string classId, [In] ref Guid iid,
                                                  [MarshalAs(UnmanagedType.IInspectable)] out object factory);

        [DllImport("combase.dll", PreserveSig = false)]
        static extern void RoActivateInstance([MarshalAs(UnmanagedType.HString)] string classId,
                                              [MarshalAs(UnmanagedType.IInspectable)] out object instance);

        sealed class Handler : IToastActivatedHandler, IToastDismissedHandler
        {
            readonly Action<string> activated;
            readonly Action<int> dismissed;

            public Handler(Action<string> activated, Action<int> dismissed)
            {
                this.activated = activated;
                this.dismissed = dismissed;
            }

            public void Invoke(IToastNotification sender, object args)
            {
                string arguments = "";
                try
                {
                    arguments = (args as IToastActivatedEventArgs)?.Arguments ?? "";
                }
                catch (Exception e) when (e is COMException || e is InvalidCastException)
                {
                }
                activated(arguments);
            }

            public void Invoke(IToastNotification sender, IToastDismissedEventArgs args)
            {
                int reason = 2;
                try
                {
                    reason = args.Reason;
                }
                catch (COMException)
                {
                }
                dismissed(reason);
            }
        }

        /// <summary>A notification on Windows' screen or in its notification center: kept while its events matter.</summary>
        public sealed class Shown
        {
            // The notification and its handlers, as objects: their types are this class's own.
            internal object Toast, Handler;
            public string Tag, Group;
        }

        static string app;
        static bool looked;
        static IToastNotifier notifier;
        static IToastNotificationFactory factory;

        /// <summary>
        /// The ID Windows knows vMac-M by for its notifications, which "vmacmsrvctl setup" registers
        /// with vMac-M's name and icon (Setup.cs). Null where it is not registered, as in a portable
        /// installation: Windows shows no notification of an app it can't name.
        /// </summary>
        public static string App
        {
            get
            {
                if (looked)
                    return app;
                looked = true;
                if (Setup.NotificationsRegistered)
                    app = Setup.NotificationId;
                else
                    Log.Info("notifications: vMac-M is not set up in Windows, so its notifications show as notes of its icon in the notification area");
                return app;
            }
        }

        /// <summary>Whether Windows shows this app's notifications: it has a name for it, and nobody turned them off.</summary>
        public static bool Available
        {
            get
            {
                if (App == null)
                    return false;
                try
                {
                    int setting = Notifier().Setting;
                    if (setting != 0 && !saidWhy)
                    {
                        saidWhy = true;
                        Log.Info("notifications: Windows shows none of vMac-M's: " +
                                 (setting == 1 ? "they are turned off for vMac-M in Windows' settings" :
                                  setting == 2 ? "they are turned off in Windows' settings" : "a policy turns them off"));
                    }
                    return setting == 0;
                }
                catch (Exception e) when (e is COMException || e is InvalidCastException || e is EntryPointNotFoundException || e is DllNotFoundException ||
                                          e is TypeLoadException || e is MarshalDirectiveException)
                {
                    if (!saidWhy)
                    {
                        saidWhy = true;
                        Log.Info($"notifications: Windows shows none of vMac-M's under the ID {App}: {e.Message}");
                    }
                    return false;
                }
            }
        }

        static bool saidWhy;

        static IToastNotifier Notifier()
        {
            if (notifier != null)
                return notifier;
            Guid iid = typeof(IToastNotificationManagerStatics).GUID;
            RoGetActivationFactory("Windows.UI.Notifications.ToastNotificationManager", ref iid, out object manager);
            notifier = ((IToastNotificationManagerStatics)manager).CreateToastNotifierWithId(App);
            iid = typeof(IToastNotificationFactory).GUID;
            RoGetActivationFactory("Windows.UI.Notifications.ToastNotification", ref iid, out object f);
            factory = (IToastNotificationFactory)f;
            return notifier;
        }

        static string Short(string s) => s.Length > 64 ? s.Substring(0, 64) : s;

        /// <summary>
        /// Shows a notification: its title and text, a smaller line below them, an icon in place of
        /// the app's, and buttons. @activated gets "" for a click on the notification and a button's
        /// number for a click on it; @dismissed runs where the person closes it. Both run on a thread
        /// of Windows' own. @tag and @group name it, for <see cref="Remove"/>.
        /// </summary>
        public static Shown Show(string tag, string group, string title, string text, string attribution, string iconFile, IList<string> buttons,
                                 Action<string> activated, Action dismissed)
        {
            var xml = new StringBuilder();
            xml.Append("<toast><visual><binding template=\"ToastGeneric\">");
            xml.Append("<text>").Append(SecurityElement.Escape(title ?? "")).Append("</text>");
            if (!string.IsNullOrEmpty(text))
                xml.Append("<text>").Append(SecurityElement.Escape(text)).Append("</text>");
            if (!string.IsNullOrEmpty(attribution))
                xml.Append("<text placement=\"attribution\">").Append(SecurityElement.Escape(attribution)).Append("</text>");
            if (!string.IsNullOrEmpty(iconFile) && File.Exists(iconFile))
                xml.Append("<image placement=\"appLogoOverride\" src=\"").Append(SecurityElement.Escape(new Uri(iconFile).AbsoluteUri)).Append("\"/>");
            xml.Append("</binding></visual>");
            if (buttons != null && buttons.Count > 0)
            {
                xml.Append("<actions>");
                // Windows shows five buttons at most.
                for (int i = 0; i < buttons.Count && i < 5; i++)
                    xml.Append("<action content=\"").Append(SecurityElement.Escape(buttons[i])).Append("\" arguments=\"").Append(i).Append("\"/>");
                xml.Append("</actions>");
            }
            xml.Append("</toast>");

            IToastNotifier n = Notifier();
            RoActivateInstance("Windows.Data.Xml.Dom.XmlDocument", out object document);
            ((IXmlDocumentIO)document).LoadXml(xml.ToString());
            IToastNotification toast = factory.CreateToastNotification(document);
            var two = (IToastNotification2)toast;
            two.Tag = Short(tag);
            two.Group = Short(group);
            var handler = new Handler(activated, reason =>
            {
                if (reason == 0)
                    dismissed();
            });
            toast.AddActivated(handler);
            toast.AddDismissed(handler);
            n.Show(toast);
            return new Shown { Toast = toast, Handler = handler, Tag = Short(tag), Group = Short(group) };
        }

        static IToastNotificationHistory History()
        {
            Guid iid = typeof(IToastNotificationManagerStatics2).GUID;
            RoGetActivationFactory("Windows.UI.Notifications.ToastNotificationManager", ref iid, out object manager);
            return ((IToastNotificationManagerStatics2)manager).History;
        }

        /// <summary>Takes one notification off the screen and out of the notification center.</summary>
        public static void Remove(string tag, string group)
        {
            try
            {
                if (App != null)
                    History().RemoveGroupedTagWithId(Short(tag), Short(group), App);
            }
            catch (Exception e) when (e is COMException || e is InvalidCastException)
            {
            }
        }

        /// <summary>Takes every notification of a group, a VM's, off the screen and out of the notification center.</summary>
        public static void RemoveGroup(string group)
        {
            try
            {
                if (App != null)
                    History().RemoveGroupWithId(Short(group), App);
            }
            catch (Exception e) when (e is COMException || e is InvalidCastException)
            {
            }
        }
    }

    /// <summary>
    /// macOS's notifications in Windows. The agent names the notifications on macOS's screen, each
    /// with an ID of its own; a new one shows in Windows, with its app's icon and its buttons. A
    /// click on it opens it in macOS, as a click there does, and brings macOS's window up; closing
    /// it closes macOS's. Where Windows shows no notifications of vMac-M (a portable installation
    /// registers nothing in Windows to show them under), a note of the icon in the notification
    /// area says what came.
    /// </summary>
    sealed class NotificationBridge
    {
        sealed class Item
        {
            public string Id, App, Title, Subtitle, Body;
            public List<string> Actions = new List<string>();
            public Toasts.Shown Shown;
        }

        readonly AppHost host;
        // Per VM: the notifications Windows shows, by macOS's ID of each.
        readonly Dictionary<string, Dictionary<string, Item>> shown = new Dictionary<string, Dictionary<string, Item>>(StringComparer.OrdinalIgnoreCase);
        // Per VM: the notifications that wait for their app's icon, and the icons that came.
        readonly Dictionary<string, List<Item>> waiting = new Dictionary<string, List<Item>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, DateTime> asked = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        readonly System.Windows.Forms.Timer overdue = new System.Windows.Forms.Timer { Interval = 400 };
        bool told;

        public NotificationBridge(AppHost host)
        {
            this.host = host;
            overdue.Tick += (s, e) => ShowOverdue();
            CleanOldIcons();
        }

        static string IconRoot => Path.Combine(Path.GetTempPath(), "vMac-M Notifications");

        static void CleanOldIcons()
        {
            try
            {
                if (Directory.Exists(IconRoot))
                    Directory.Delete(IconRoot, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Windows still shows a notification with one of them
            }
        }

        static string Safe(string s)
        {
            var chars = (s ?? "").Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == ' ' ? c : '-').ToArray();
            string r = new string(chars).Trim();
            return r.Length > 60 ? r.Substring(0, 60) : r.Length == 0 ? "app" : r;
        }

        static string IconFile(Vm vm, string app) => Path.Combine(IconRoot, Safe(vm.Name), Safe(app) + ".png");

        /// <summary>The agent's list of the notifications on macOS's screen: on the app's thread.</summary>
        public void OnList(VmSession s, Dictionary<string, object> json)
        {
            if (!shown.TryGetValue(s.Vm.Name, out var known))
                shown[s.Vm.Name] = known = new Dictionary<string, Item>(StringComparer.Ordinal);
            foreach (var o in (json.List("items") ?? new List<object>()).OfType<Dictionary<string, object>>())
            {
                string id = o.Str("id");
                if (string.IsNullOrEmpty(id) || known.ContainsKey(id))
                    continue;
                var item = new Item
                {
                    Id = id, App = o.Str("app") ?? "", Title = o.Str("title") ?? "", Subtitle = o.Str("subtitle") ?? "", Body = o.Str("body") ?? "",
                    Actions = (o.List("actions") ?? new List<object>()).Select(a => a as string ?? "").ToList(),
                };
                // macOS draws a notification before it fills in its texts: one without any waits for the list that has them.
                if (item.Title.Length == 0 && item.Subtitle.Length == 0 && item.Body.Length == 0)
                    continue;
                known[id] = item;
                // Its app's icon first, where the agent has not sent it yet: a moment's wait at most.
                if (item.App.Length > 0 && !File.Exists(IconFile(s.Vm, item.App)))
                {
                    string key = s.Vm.Name + "\n" + item.App;
                    if (!asked.ContainsKey(key))
                    {
                        asked[key] = DateTime.UtcNow;
                        s.Send(AgentMessage.IconRequest, new Dictionary<string, object> { ["name"] = item.App });
                    }
                    if ((DateTime.UtcNow - asked[key]).TotalSeconds < 1.5)
                    {
                        if (!waiting.TryGetValue(s.Vm.Name, out var list))
                            waiting[s.Vm.Name] = list = new List<Item>();
                        list.Add(item);
                        overdue.Start();
                        continue;
                    }
                }
                Show(s, item);
            }
        }

        /// <summary>An app's icon, by the name its notifications carry: those that waited for it show now.</summary>
        public void OnIcon(VmSession s, Dictionary<string, object> json, byte[] png)
        {
            string app = json.Str("name");
            if (string.IsNullOrEmpty(app))
                return;
            if (png != null && png.Length > 0)
            {
                try
                {
                    string file = IconFile(s.Vm, app);
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    File.WriteAllBytes(file, png);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Log.Warn($"{s.Vm.Name}: notifications: {e.Message}");
                }
            }
            if (!waiting.TryGetValue(s.Vm.Name, out var list))
                return;
            foreach (Item item in list.Where(i => i.App == app).ToList())
            {
                list.Remove(item);
                Show(s, item);
            }
        }

        /// <summary>Shows what waited for an icon that did not come: an app macOS finds no icon of.</summary>
        void ShowOverdue()
        {
            bool any = false;
            foreach (var kv in waiting.ToList())
            {
                VmSession s = host.SessionOf(kv.Key);
                foreach (Item item in kv.Value.ToList())
                {
                    string key = kv.Key + "\n" + item.App;
                    if (s != null && asked.TryGetValue(key, out DateTime at) && (DateTime.UtcNow - at).TotalSeconds < 1.5)
                    {
                        any = true;
                        continue;
                    }
                    kv.Value.Remove(item);
                    if (s != null)
                        Show(s, item);
                }
            }
            if (!any)
                overdue.Stop();
        }

        void Show(VmSession s, Item item)
        {
            Vm vm = s.Vm;
            string title = item.Title.Length > 0 ? item.Title : item.App.Length > 0 ? item.App : vm.DisplayName;
            string text = string.Join("\n", new[] { item.Subtitle, item.Body }.Where(t => t.Length > 0));
            string attribution = item.App.Length > 0 && item.App != title ? item.App + " · " + vm.DisplayName : vm.DisplayName;
            // Its own buttons: what stands between "Show Details" and "Close", which Windows has in its own way.
            List<string> buttons = item.Actions.Count > 2 ? item.Actions.Skip(1).Take(item.Actions.Count - 2).ToList() : new List<string>();
            if (Toasts.Available)
            {
                try
                {
                    string name = vm.Name, id = item.Id, app = item.App;
                    item.Shown = Toasts.Show(id, name, title, text, attribution, IconFile(vm, item.App), buttons,
                        arguments => host.Post(() => Act(name, id, app, arguments.Length == 0 ? "press" : (int.Parse(arguments) + 1).ToString())),
                        () => host.Post(() => Act(name, id, app, "close")));
                    // The app alone: what a notification says stays out of the log.
                    Log.Info($"{vm.Name}: a notification of {(item.App.Length > 0 ? item.App : "macOS")} shows in Windows");
                    return;
                }
                catch (Exception e) when (e is COMException || e is InvalidCastException || e is ArgumentException || e is UnauthorizedAccessException)
                {
                    Log.Warn($"{vm.Name}: Windows did not show a notification of macOS: {e.Message}");
                }
            }
            if (!told)
            {
                told = true;
                Log.Info("macOS's notifications show as notes of vMac-M's icon in the notification area");
            }
            host.Notify((item.App.Length > 0 && item.App != title ? item.App + ": " : "") + title + (text.Length > 0 ? "\n" + text : ""));
        }

        /// <summary>A person chose Windows' copy of a notification, one of its buttons, or closed it: macOS does the same with its own.</summary>
        void Act(string vmName, string id, string app, string action)
        {
            VmSession s = host.SessionOf(vmName);
            if (s == null || !s.AgentReady)
                return;
            s.Send(AgentMessage.NotificationAction, new Dictionary<string, object> { ["id"] = id, ["action"] = action, ["app"] = app });
            if (action != "close")
                host.BringUp(s.Vm);
            if (shown.TryGetValue(vmName, out var known) && known.TryGetValue(id, out Item item) && item.Shown != null)
            {
                // Windows keeps a notification a person clicked in its notification center: it is done with.
                Toasts.Remove(item.Shown.Tag, item.Shown.Group);
                item.Shown = null;
            }
        }

        /// <summary>A VM stopped, or its macOS signed out: its notifications leave Windows, as nothing answers a click on them.</summary>
        public void Forget(Vm vm)
        {
            if (shown.Remove(vm.Name))
                Toasts.RemoveGroup(vm.Name);
            waiting.Remove(vm.Name);
            foreach (string key in asked.Keys.Where(k => k.StartsWith(vm.Name + "\n", StringComparison.OrdinalIgnoreCase)).ToList())
                asked.Remove(key);
        }

        /// <summary>The app ends: nothing would answer a click on what Windows still shows.</summary>
        public void Dispose()
        {
            overdue.Dispose();
            foreach (string vm in shown.Keys.ToList())
                Toasts.RemoveGroup(vm);
            shown.Clear();
        }
    }
}
