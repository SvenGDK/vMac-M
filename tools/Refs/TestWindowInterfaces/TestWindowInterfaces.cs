// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// The part of Visual Studio's Microsoft.VisualStudio.TestWindow.Interfaces that vMac-M's test
// container discoverer implements, as an assembly of version 11.0.0.0. Visual Studio 2022 and 2026
// redirect every older version to their own assembly, so one build of the extension serves both;
// this assembly is only compiled against and never ships.
using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;

[assembly: AssemblyVersion("11.0.0.0")]
[assembly: AssemblyFileVersion("11.0.0.0")]

namespace Microsoft.VisualStudio.TestWindow.Extensibility
{
    public interface ITestContainerDiscoverer
    {
        Uri ExecutorUri { get; }
        IEnumerable<ITestContainer> TestContainers { get; }
        event EventHandler TestContainersUpdated;
    }

    public interface ITestContainer
    {
        ITestContainerDiscoverer Discoverer { get; }
        string Source { get; }
        IEnumerable<Guid> DebugEngines { get; }
        FrameworkVersion TargetFramework { get; }
        Architecture TargetPlatform { get; }
        bool IsAppContainerTestContainer { get; }
        Model.IDeploymentData DeployAppContainer();
        int CompareTo(ITestContainer other);
        ITestContainer Snapshot();
    }
}

namespace Microsoft.VisualStudio.TestWindow.Extensibility.Model
{
    /// <summary>Only named in ITestContainer's signature: vMac-M deploys no app container.</summary>
    public interface IDeploymentData
    {
    }
}
