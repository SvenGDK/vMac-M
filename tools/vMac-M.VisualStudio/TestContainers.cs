// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestWindow.Extensibility;

namespace VMacM.VisualStudio
{
    /// <summary>
    /// The test containers of Test Explorer for projects of the Mac: each project's NAME.mactests,
    /// which vMac-M.Mac.targets writes on each build. vMac-M's test adapter lists and runs their tests
    /// in macOS. Test Explorer asks again after each build and as projects come and go.
    /// </summary>
    [Export(typeof(ITestContainerDiscoverer))]
    public sealed class MacTestContainerDiscoverer : ITestContainerDiscoverer
    {
        public const string Executor = "executor://vmac-m/xcode";
        static readonly object Gate = new object();
        static List<string> sources = new List<string>();
        static event EventHandler Changed;
        static Follower follower;

        public MacTestContainerDiscoverer()
        {
            Changed += (s, e) => TestContainersUpdated?.Invoke(this, EventArgs.Empty);
        }

        public Uri ExecutorUri { get; } = new Uri(Executor);

        public event EventHandler TestContainersUpdated;

        public IEnumerable<ITestContainer> TestContainers
        {
            get
            {
                List<string> now;
                lock (Gate)
                    now = sources.ToList();
                var list = new List<ITestContainer>();
                foreach (string s in now.Where(File.Exists))
                {
                    DateTime stamp = File.GetLastWriteTimeUtc(s);
                    if (HasTests(s, stamp))
                        list.Add(new MacTestContainer(this, s, stamp));
                }
                return list;
            }
        }

        static readonly Dictionary<string, KeyValuePair<DateTime, bool>> Known =
            new Dictionary<string, KeyValuePair<DateTime, bool>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Whether the container's project declares tests, found the way vMac-M's test adapter finds them.
        /// Test Explorer warns about each container without tests, and a project without a test target
        /// (a command-line tool, a plain app) has none. Each build writes the container anew, and only
        /// then is the project looked at again.
        /// </summary>
        static bool HasTests(string source, DateTime stamp)
        {
            lock (Known)
                if (Known.TryGetValue(source, out KeyValuePair<DateTime, bool> k) && k.Key == stamp)
                    return k.Value;
            bool has;
            try
            {
                var d = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(File.ReadAllText(source, System.Text.Encoding.UTF8))
                    as Dictionary<string, object>;
                string project = d != null && d.TryGetValue("project", out object p) ? Convert.ToString(p)?.Trim() : null;
                has = string.IsNullOrEmpty(project) || VMacM.TestAdapter.StaticTests.Find(project).Count > 0;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException ||
                                      e is InvalidOperationException || e is NotSupportedException)
            {
                // The adapter reads it too, and says in Test Explorer's output what is wrong with it.
                has = true;
            }
            lock (Known)
                Known[source] = new KeyValuePair<DateTime, bool>(stamp, has);
            return has;
        }

        /// <summary>Follows the solution's builds and projects; the package calls it once, on the UI thread.</summary>
        public static void Follow()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (follower != null)
                return;
            follower = new Follower();
            if (Package.GetGlobalService(typeof(SVsSolutionBuildManager)) is IVsSolutionBuildManager sbm)
                sbm.AdviseUpdateSolutionEvents(follower, out uint _);
            if (Package.GetGlobalService(typeof(SVsSolution)) is IVsSolution solution)
                solution.AdviseSolutionEvents(follower, out uint _);
            follower.Refresh();
        }

        static void Publish(List<string> list)
        {
            lock (Gate)
                sources = list;
            Changed?.Invoke(null, EventArgs.Empty);
        }

        sealed class Follower : IVsUpdateSolutionEvents, IVsSolutionEvents
        {
            /// <summary>The container of each project of the Mac, where its build writes it.</summary>
            public void Refresh()
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var list = new List<string>();
                foreach (IVsHierarchy h in MacProjects.All())
                {
                    string file = MacProjects.ProjectFile(h);
                    string intermediate = MacProjects.Property(h, "IntermediateOutputPath");
                    if (file == null || string.IsNullOrEmpty(intermediate))
                        continue;
                    list.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file), intermediate,
                        Path.GetFileNameWithoutExtension(file) + ".mactests")));
                }
                Publish(list);
            }

            public int UpdateSolution_Begin(ref int pfCancelUpdate) => VSConstants.S_OK;

            public int UpdateSolution_Done(int fSucceeded, int fModified, int fCancelCommand)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                Refresh();
                return VSConstants.S_OK;
            }

            public int UpdateSolution_StartUpdate(ref int pfCancelUpdate) => VSConstants.S_OK;
            public int UpdateSolution_Cancel() => VSConstants.S_OK;
            public int OnActiveProjectCfgChange(IVsHierarchy pIVsHierarchy)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                Refresh();
                return VSConstants.S_OK;
            }

            public int OnAfterOpenProject(IVsHierarchy pHierarchy, int fAdded)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                Refresh();
                return VSConstants.S_OK;
            }

            public int OnQueryCloseProject(IVsHierarchy pHierarchy, int fRemoving, ref int pfCancel) => VSConstants.S_OK;
            public int OnBeforeCloseProject(IVsHierarchy pHierarchy, int fRemoved) => VSConstants.S_OK;

            public int OnAfterLoadProject(IVsHierarchy pStubHierarchy, IVsHierarchy pRealHierarchy)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                Refresh();
                return VSConstants.S_OK;
            }

            public int OnQueryUnloadProject(IVsHierarchy pRealHierarchy, ref int pfCancel) => VSConstants.S_OK;
            public int OnBeforeUnloadProject(IVsHierarchy pRealHierarchy, IVsHierarchy pStubHierarchy) => VSConstants.S_OK;

            public int OnAfterOpenSolution(object pUnkReserved, int fNewSolution)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                Refresh();
                return VSConstants.S_OK;
            }

            public int OnQueryCloseSolution(object pUnkReserved, ref int pfCancel) => VSConstants.S_OK;
            public int OnBeforeCloseSolution(object pUnkReserved) => VSConstants.S_OK;

            public int OnAfterCloseSolution(object pUnkReserved)
            {
                Publish(new List<string>());
                return VSConstants.S_OK;
            }
        }
    }

    /// <summary>A project's NAME.mactests at the time of its last write: a newer one means new tests to list.</summary>
    sealed class MacTestContainer : ITestContainer
    {
        readonly DateTime stamp;

        public MacTestContainer(ITestContainerDiscoverer discoverer, string source, DateTime stamp)
        {
            Discoverer = discoverer;
            Source = source;
            this.stamp = stamp;
        }

        public ITestContainerDiscoverer Discoverer { get; }
        public string Source { get; }
        public IEnumerable<Guid> DebugEngines => Enumerable.Empty<Guid>();
        public FrameworkVersion TargetFramework => FrameworkVersion.Framework45;
        public Architecture TargetPlatform => Architecture.AnyCPU;
        public bool IsAppContainerTestContainer => false;

        public Microsoft.VisualStudio.TestWindow.Extensibility.Model.IDeploymentData DeployAppContainer() => null;

        public int CompareTo(ITestContainer other)
        {
            if (!(other is MacTestContainer o))
                return -1;
            int byName = string.Compare(Source, o.Source, StringComparison.OrdinalIgnoreCase);
            return byName != 0 ? byName : stamp.CompareTo(o.stamp);
        }

        public ITestContainer Snapshot() => new MacTestContainer(Discoverer, Source, stamp);
    }
}
