// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System.Collections.Generic;
using System.Linq;

namespace VMacM.Xcode
{
    /// <summary>A test as the project's sources declare it, with the identifier xcodebuild or swift test takes.</summary>
    public sealed class SourceTest
    {
        /// <summary>What "xcode-test --only" takes: Target/Suite/test, or Module.Suite/test for a package.</summary>
        public string Id;
        public string Target;
        public string Suite;
        public string Name;
        /// <summary>The source file of Windows that declares it; null where the sources do not say.</summary>
        public string File;
        /// <summary>Its line there, counted from 1; 0 where unknown.</summary>
        public int Line;
    }

    /// <summary>
    /// The tests of a project of the Mac, read on Windows from the project and its source files:
    /// what an editor lists before anything is built, with no VM. Visual Studio's test adapter
    /// finds them the same way (StaticTests, the file both compile).
    /// </summary>
    public static class SourceTests
    {
        public static List<SourceTest> Find(MacProject project) =>
            TestAdapter.StaticTests.Find(project.WindowsPath)
                .Select(t => new SourceTest { Id = t.Id, Target = t.Target, Suite = t.Suite, Name = t.Name, File = t.File, Line = t.Line })
                .ToList();
    }
}
