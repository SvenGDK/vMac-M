// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using VMacM.Cli;

namespace VMacM.Vmacmsrvctl
{
    /// <summary>vmacmsrvctl check: looks over this PC, vMac-M's setup and each VM, and says what is wrong and what to do.</summary>
    static class CheckCommand
    {
        public static void Register(Cli.Program p)
        {
            p.Add("check", "[-j]",
                    "Looks over this PC, vMac-M's programs, its setup in Windows, the developer tools and each VM, and says what does not work " +
                    "and what to do about it. It changes nothing. It ends with 1 where it finds a problem.", Check)
                .Opt("json", help: "JSON", shortName: "j");
        }

        static int Check(Args a)
        {
            List<Finding> found = Checkup.Run();
            if (a.Has("json"))
            {
                Output.Json(found.Select(f => new Dictionary<string, object>
                {
                    ["area"] = f.Area, ["state"] = f.State, ["text"] = f.Text, ["fix"] = f.Fix,
                }).ToList());
            }
            else
            {
                foreach (string line in Checkup.Lines(found))
                    Console.WriteLine(line);
            }
            return found.Any(f => f.State == Finding.Problem) ? 1 : 0;
        }
    }
}
