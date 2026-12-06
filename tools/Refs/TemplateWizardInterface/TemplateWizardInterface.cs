// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// The part of Visual Studio's Microsoft.VisualStudio.TemplateWizardInterface that vMac-M's project
// templates use, as a reference assembly of version 8.0.0.0. Visual Studio 2022 and 2026 redirect
// that version to their own assembly, so one build of the extension serves both; this assembly is
// only compiled against and never ships.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;

[assembly: AssemblyVersion("8.0.0.0")]
[assembly: AssemblyFileVersion("8.0.0.0")]
// Loadable, not marked as a reference assembly: the Visual Studio SDK's CreatePkgDef loads the
// extension's types, and with them this assembly, to find the package's registrations.

namespace Microsoft.VisualStudio.TemplateWizard
{
    public enum WizardRunKind
    {
        AsNewItem = 1,
        AsNewProject = 2,
        AsMultiProject = 3,
    }

    public interface IWizard
    {
        void RunStarted(object automationObject, Dictionary<string, string> replacementsDictionary, WizardRunKind runKind, object[] customParams);
        void ProjectFinishedGenerating(EnvDTE.Project project);
        void ProjectItemFinishedGenerating(EnvDTE.ProjectItem projectItem);
        bool ShouldAddProjectItem(string filePath);
        void BeforeOpeningFile(EnvDTE.ProjectItem projectItem);
        void RunFinished();
    }

    [Serializable]
    public class WizardBackoutException : Exception
    {
        public WizardBackoutException() { throw null; }
        public WizardBackoutException(string message) { throw null; }
        public WizardBackoutException(string message, Exception innerException) { throw null; }
        protected WizardBackoutException(SerializationInfo info, StreamingContext context) { throw null; }
    }

    [Serializable]
    public class WizardCancelledException : Exception
    {
        public WizardCancelledException() { throw null; }
        public WizardCancelledException(string message) { throw null; }
        public WizardCancelledException(string message, Exception innerException) { throw null; }
        protected WizardCancelledException(SerializationInfo info, StreamingContext context) { throw null; }
    }
}
