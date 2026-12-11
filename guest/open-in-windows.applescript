-- vMac-M by SvenGDK
-- Copyright (C) 2026 SvenGDK
-- SPDX-License-Identifier: GPL-2.0-or-later
--
-- The app "Open in Windows": files dropped on it, or opened with it from Finder's Open With,
-- open in the program Windows has for them. vMac-M's installer makes the app from this script,
-- and names the kind of all files in it, so that Finder lists it under Open With for every file.

on open theItems
	set theFiles to ""
	repeat with anItem in theItems
		set theFiles to theFiles & " " & quoted form of POSIX path of anItem
	end repeat
	try
		do shell script "/usr/local/bin/vmac-open" & theFiles
	on error theReason
		display alert "Open in Windows" message theReason
	end try
end open

on run
	display alert "Open in Windows" message "Drop files on this app, or choose it under Open With in Finder: Windows opens them with its own programs, and what you save there comes back to the files. In Terminal, vmac-open does the same."
end run
