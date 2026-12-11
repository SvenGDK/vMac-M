// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// The lists the extension offers that vmacmctl defines: the templates of xcode-new, the methods
// of xcode-archive, the configurations of a build.

export interface Choice {
    /** What the command takes. */
    value: string;
    label: string;
    detail: string;
}

/** The templates of "vmacmctl xcode-new", named as Visual Studio's New Project names them. */
export const TEMPLATES: readonly Choice[] = [
    { value: 'ios-app', label: 'iOS App (SwiftUI)', detail: 'An iPhone and iPad app with unit tests' },
    { value: 'macos-app', label: 'macOS App (SwiftUI)', detail: 'A Mac app with unit tests' },
    { value: 'multiplatform-app', label: 'iOS and macOS App (SwiftUI)', detail: 'One app for both, with unit tests' },
    { value: 'ios-app-objc', label: 'iOS App (Objective-C)', detail: 'A UIKit app in Objective-C that calls a class written in Swift, with unit tests' },
    { value: 'macos-tool', label: 'Command Line Tool (Swift)', detail: 'A program for the Terminal' },
    { value: 'macos-tool-objc', label: 'Command Line Tool (Objective-C)', detail: 'The same in Objective-C' },
    { value: 'swift-package', label: 'Swift Package (Library)', detail: 'A library with Swift Testing tests' },
    { value: 'swift-executable', label: 'Swift Package (Executable)', detail: 'A command line program as a package' },
];

/** The methods of "vmacmctl xcode-archive --method": how Xcode exports an archive. */
export const ARCHIVE_METHODS: readonly Choice[] = [
    { value: 'debugging', label: 'Debugging', detail: 'For your own devices, signed for development' },
    { value: 'release-testing', label: 'Release Testing', detail: 'For the devices registered in your developer account' },
    { value: 'app-store-connect', label: 'App Store Connect', detail: 'For TestFlight and the App Store' },
    { value: 'enterprise', label: 'Enterprise', detail: 'For the people of your organization, with an enterprise account' },
    { value: 'developer-id', label: 'Developer ID', detail: 'A Mac app for download, signed with your Developer ID' },
    { value: 'mac-application', label: 'Mac Application', detail: 'A copy of the Mac app, as the archive holds it' },
];

export const CONFIGURATIONS: readonly string[] = ['Debug', 'Release'];

/** A project's name must be one a folder of Windows can have. */
export function projectNameProblem(name: string): string | undefined {
    if (name.trim().length === 0)
        return 'Give the project a name.';
    if (name !== name.trim())
        return 'The name can\'t start or end with a space.';
    if (/[<>:"/\\|?*\u0000-\u001f]/.test(name) || /[. ]$/.test(name))
        return 'The name can\'t have < > : " / \\ | ? * in it, nor end with a dot.';
    return undefined;
}

/** A payload for a test push notification, where the person has none. */
export const SAMPLE_PUSH = JSON.stringify({ aps: { alert: { title: 'vMac-M', body: 'A test push notification' }, sound: 'default' } }, null, 2) + '\n';
