// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace VMacM
{
    /// <summary>
    /// Where the time of macOS's graphics requests goes, measured on a running VM: from macOS's
    /// hand-over of a request to QEMU, to Reims, to the GPU, and back to macOS. The graphics card
    /// of the VM times each request while the trace is on (its x-request-trace property), and a
    /// vCPU tells when macOS takes the card's interrupt; this class asks for the trace, waits,
    /// reads the card's report and puts it into the steps a request goes through.
    /// </summary>
    public sealed class GraphicsTrace
    {
        /// <summary>The card in QEMU's tree of devices.</summary>
        const string Card = "/machine/peripheral/gfx";

        /// <summary>The shortest and the longest trace, in seconds.</summary>
        public const int LeastSeconds = 1, MostSeconds = 600;

        /// <summary>One part the card timed: how many times, and its times in milliseconds.</summary>
        public sealed class Part
        {
            public string Key;
            public long Count;
            public double Mean, Median, High, Longest = -1;
        }

        /// <summary>A step of a request's way: from one of its five moments to the next.</summary>
        public sealed class Step
        {
            /// <summary>submit, accept, gpu or notice.</summary>
            public string Key;
            public string From, To;
            /// <summary>Where to look first where this step is the longest.</summary>
            public string LookAt;
            /// <summary>Its average in milliseconds; -1 where the VM does not measure it.</summary>
            public double Mean = -1;
        }

        /// <summary>How long the trace ran, in seconds.</summary>
        public double Seconds;
        /// <summary>The requests (command buffers) macOS sent meanwhile.</summary>
        public long Requests;
        /// <summary>Those sent while none of their queue was under way: macOS waited for each.</summary>
        public long OneAtATime;
        /// <summary>How long macOS builds a request before it hands it over; -1 where not measured.</summary>
        public double Build = -1;
        /// <summary>From macOS's take of the interrupt to its next request, for requests one at a time, as it usually is; -1. For scripts: it holds the time an app rests between its requests.</summary>
        public double GoesOn = -1;
        /// <summary>Whether the fourth step ends as macOS takes the interrupt; else as QEMU raises it.</summary>
        public bool InterruptTimed;
        public Step[] Steps = new Step[0];
        /// <summary>The frames shown, and from a frame's hand-over to its showing and on to macOS's answer, in milliseconds.</summary>
        public long Frames;
        public double Show = -1, ShowLongest = -1, Answer = -1;
        /// <summary>Whether Reims' runtime gave its numbers: the pipelines made and the waits for one.</summary>
        public bool HasShaders;
        public long Pipelines, ShaderWaits;
        public double PipelineTime, ShaderWait;
        /// <summary>Every part the card timed, by its name in Reims' log.</summary>
        public List<Part> Parts = new List<Part>();

        /// <summary>What each part is, by its name in Reims' log.</summary>
        static readonly (string Key, string What)[] PartNames =
        {
            ("g_encode", "macOS builds the request"),
            ("g_post", "macOS's commit call until the request lies on its ring"),
            ("g_queued", "the request waits for the one before it"),
            ("u1_woken", "ring to Reims' thread, which slept"),
            ("u1_awake", "ring to Reims' thread, which was awake"),
            ("c_take", "macOS's commit call until Reims takes the request"),
            ("u2_wake", "Reims' thread wakes"),
            ("u3_gate", "the request waits for messages sent before it"),
            ("u4_begin", "Reims begins the request"),
            ("u4_lane", "hand-over to another thread of Reims"),
            ("u5_walk", "Reims reads the request's commands"),
            ("u6_commit", "Reims commits the request"),
            ("u7_rt", "the commit call into the runtime"),
            ("up", "Reims takes the request until it has passed it on"),
            ("commit_to_scheduled", "the runtime schedules the request"),
            ("scheduled_to_gpu_start", "the GPU's driver takes it and the GPU begins"),
            ("gpu_run", "the GPU works"),
            ("gpu_end_to_handler", "the GPU's end until the runtime tells Reims"),
            ("d2_handler", "the runtime's note reaches Reims"),
            ("d3_ours", "Reims handles the completion"),
            ("d4_order", "the completion waits for its turn"),
            ("d5_post", "the completion goes on macOS's ring"),
            ("d6_raise", "QEMU raises the interrupt"),
            ("down", "the runtime's note until the interrupt is raised"),
            ("d7_taken", "the interrupt is raised until macOS takes it"),
            ("gap", "the interrupt until Reims takes macOS's next request"),
            ("g_began", "the interrupt until macOS begins its next request"),
            ("g_commit", "the interrupt until macOS commits its next request"),
        };

        /// <summary>
        /// Times the graphics requests of a running VM for @seconds and returns what the card
        /// measured. @cancelled ends the wait early; the trace is turned off either way.
        /// </summary>
        public static GraphicsTrace Measure(Vm vm, int seconds, Func<bool> cancelled = null)
        {
            if (seconds < LeastSeconds || seconds > MostSeconds)
                throw new VMacException($"A trace runs for {LeastSeconds} to {MostSeconds} seconds.");
            if (!vm.IsRunning)
                throw new VMacException($"{vm.DisplayName} is not running. \"vmacmctl start {vm.Name}\" starts it.");
            using (var qmp = new QmpClient(vm.Socket("vmac-qmp"), 5000))
            {
                Turn(qmp, vm, true);
                try
                {
                    DateTime until = DateTime.UtcNow.AddSeconds(seconds);
                    while (DateTime.UtcNow < until && !qmp.IsClosed && cancelled?.Invoke() != true)
                        Thread.Sleep(50);
                    if (qmp.IsClosed)
                        throw new VMacException($"{vm.DisplayName} stopped while its graphics requests were timed.");
                    string report = qmp.Execute("qom-get", new Dictionary<string, object> { ["path"] = Card, ["property"] = "x-request-trace-report" }) as string;
                    return Parse(report);
                }
                finally
                {
                    if (!qmp.IsClosed)
                    {
                        try
                        {
                            Turn(qmp, vm, false);
                        }
                        catch (VMacException)
                        {
                            // The VM stopped meanwhile: nothing is timed any more.
                        }
                    }
                }
            }
        }

        static void Turn(QmpClient qmp, Vm vm, bool on)
        {
            try
            {
                qmp.Execute("qom-set", new Dictionary<string, object> { ["path"] = Card, ["property"] = "x-request-trace", ["value"] = on });
            }
            catch (VMacException e) when (e.Message.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new VMacException($"{vm.DisplayName} runs with programs that do not time graphics requests. " +
                                        "Update vMac-M, then shut the VM down and start it again.", e);
            }
        }

        /// <summary>The trace of the card's report, the JSON line Reims writes (rvg_request_trace_report).</summary>
        public static GraphicsTrace Parse(string report)
        {
            if (string.IsNullOrWhiteSpace(report))
                throw new VMacException("The VM's graphics card gave no report: nothing was timed.");
            Dictionary<string, object> all;
            try
            {
                all = Json.Parse(report);
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
            {
                throw new VMacException("The VM's graphics card gave a report vMac-M cannot read.", e);
            }
            var t = new GraphicsTrace { Seconds = all.Num("nanoseconds") / 1e9 };
            Dictionary<string, object> counts = all.Obj("counts"), spans = all.Obj("spans"), rt = all.Obj("rt");
            t.Requests = counts.Long("takes");
            t.OneAtATime = counts.Long("serial");

            foreach ((string key, string _) in PartNames)
            {
                Dictionary<string, object> p = spans.Obj(key) ?? rt.Obj(key);
                long n = p.Long("n");
                if (n <= 0)
                    continue;
                t.Parts.Add(new Part
                {
                    Key = key,
                    Count = n,
                    Mean = p.Num("sum") / n / 1e6,
                    Median = p.Num("p50") / 1e6,
                    High = p.Num("p95") / 1e6,
                    Longest = p.Get("max") == null ? -1 : p.Num("max") / 1e6,
                });
            }
            double Mean(string key) => t.Parts.FirstOrDefault(p => p.Key == key)?.Mean ?? -1;
            double Sum(params string[] keys)
            {
                double[] means = keys.Select(Mean).ToArray();
                return means.Any(m => m < 0) ? -1 : means.Sum();
            }

            t.Build = Mean("g_encode");
            t.InterruptTimed = Mean("d7_taken") >= 0;
            double notice = Sum("gpu_end_to_handler", "down");
            if (notice >= 0 && t.InterruptTimed)
                notice += Mean("d7_taken");
            t.Steps = new[]
            {
                new Step
                {
                    Key = "submit", From = "macOS hands a request over", To = "QEMU has it", Mean = Mean("c_take"),
                    LookAt = "how fast macOS's processors run in the VM, and the card's registers",
                },
                new Step
                {
                    Key = "accept", From = "QEMU has it", To = "Reims passed it on", Mean = Mean("up"),
                    LookAt = "the card in QEMU and Reims: their threads and locks, and how Reims reads a request",
                },
                new Step
                {
                    Key = "gpu", From = "Reims passed it on", To = "the GPU finished", Mean = Sum("commit_to_scheduled", "scheduled_to_gpu_start", "gpu_run"),
                    LookAt = "shaders, the work a request asks for, and the GPU and its driver",
                },
                new Step
                {
                    Key = "notice", From = "the GPU finished", To = t.InterruptTimed ? "macOS takes the interrupt" : "QEMU raised the interrupt", Mean = notice,
                    LookAt = "how the completion is handled, the interrupt's way to macOS, and how macOS schedules its threads",
                },
            };
            Part began = t.Parts.FirstOrDefault(p => p.Key == "g_began");
            if (began != null)
                t.GoesOn = Math.Max(0, began.Median - (t.Parts.FirstOrDefault(p => p.Key == "d7_taken")?.Median ?? 0));

            Dictionary<string, object> presents = all.Obj("presents");
            t.Frames = presents.Long("n");
            if (t.Frames > 0)
            {
                t.Show = presents.Num("take_to_show") / t.Frames / 1e6;
                t.ShowLongest = presents.Num("take_to_show_max") / 1e6;
                t.Answer = presents.Num("show_to_answer") / t.Frames / 1e6;
            }
            if (all.Obj("rt_counts") is Dictionary<string, object> shaders)
            {
                t.HasShaders = true;
                t.Pipelines = shaders.Long("pipelines");
                t.PipelineTime = shaders.Num("pipeline_creation") / 1e6;
                t.ShaderWaits = shaders.Long("first_use_waits");
                t.ShaderWait = shaders.Num("first_use_wait") / 1e6;
            }
            return t;
        }

        /// <summary>The step that takes the longest; null where none is measured.</summary>
        public Step Longest => Steps.Where(s => s.Mean >= 0).OrderByDescending(s => s.Mean).FirstOrDefault();

        static string Ms(double ms) => ms.ToString(ms >= 100 ? "0" : ms >= 10 ? "0.0" : ms >= 1 ? "0.00" : "0.000", CultureInfo.InvariantCulture) + " ms";

        static string Count(long n) => n.ToString("#,0", CultureInfo.InvariantCulture);

        /// <summary>The trace as lines for a person: the steps with their averages and shares, then what stands out.</summary>
        public List<string> Lines(string vmName)
        {
            var lines = new List<string>();
            if (Requests == 0)
            {
                lines.Add($"macOS on {vmName} sent no graphics request in {Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s: its screen stood still.");
                lines.Add("Move a window, scroll or play a video in macOS while the trace runs.");
                return lines;
            }
            lines.Add($"macOS on {vmName} sent {Count(Requests)} graphics requests in {Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s, " +
                      $"{Count((long)Math.Round(Requests / Math.Max(Seconds, 0.001)))} a second.");
            lines.Add("");
            double total = Steps.Where(s => s.Mean >= 0).Sum(s => s.Mean);
            int from = Steps.Max(s => s.From.Length), to = Steps.Max(s => s.To.Length);
            lines.Add("  " + "A request's way".PadRight(from + 4 + to) + "   " + "average".PadLeft(9) + "share".PadLeft(8));
            foreach (Step s in Steps)
            {
                string time = s.Mean < 0 ? "not measured" : Ms(s.Mean).PadLeft(9);
                string share = s.Mean < 0 || total <= 0 ? "" : (Math.Round(100 * s.Mean / total).ToString("0", CultureInfo.InvariantCulture) + " %").PadLeft(8);
                lines.Add($"  {s.From.PadRight(from)} -> {s.To.PadRight(to)}   {time}{share}");
            }
            lines.Add("");
            if (Build >= 0)
                lines.Add($"Before the hand-over, macOS builds a request for {Ms(Build)} on average.");
            Step longest = Longest;
            if (longest != null && total > 0)
            {
                if (Build > total)
                    lines.Add("Most of the time is macOS's own work before the hand-over: look first at how fast macOS's processors run in the VM.");
                else
                    lines.Add($"The longest step is \"{longest.From} -> {longest.To}\": look first at {longest.LookAt}.");
            }
            if (Frames > 0)
            {
                lines.Add($"Frames: {Count(Frames)} shown, {(Frames / Math.Max(Seconds, 0.001)).ToString("0.0", CultureInfo.InvariantCulture)} a second. " +
                          $"A finished frame is on its way to the screen {Ms(Show)} later (longest {Ms(ShowLongest)}); " +
                          $"macOS hears of it {Ms(Answer)} after that, at its screen's next refresh.");
            }
            else
                lines.Add("Frames: none shown meanwhile.");
            if (HasShaders)
            {
                string made = Pipelines == 0 ? "no pipeline made" : $"{Count(Pipelines)} {(Pipelines == 1 ? "pipeline" : "pipelines")} made in {Ms(PipelineTime)}";
                string waited = ShaderWaits == 0 ? "no request waited for one" : $"{Count(ShaderWaits)} {(ShaderWaits == 1 ? "request" : "requests")} waited {Ms(ShaderWait)} for one";
                lines.Add($"Shaders: {made}; {waited}.");
            }
            return lines;
        }

        /// <summary>Every part the card timed, as a table for a person.</summary>
        public List<string> PartLines()
        {
            var lines = new List<string>();
            if (Parts.Count == 0)
                return lines;
            int what = PartNames.Max(p => p.What.Length);
            lines.Add("  " + "Part".PadRight(what) + "      count    average     usual      95 %    longest");
            foreach (Part p in Parts)
            {
                string name = PartNames.First(n => n.Key == p.Key).What;
                lines.Add($"  {name.PadRight(what)} {Count(p.Count),10} {Ms(p.Mean),10} {Ms(p.Median),9} {Ms(p.High),9} {(p.Longest < 0 ? "" : Ms(p.Longest)),10}");
            }
            return lines;
        }

        /// <summary>The trace for a script: the steps, the frames, the shaders and every part, times in milliseconds.</summary>
        public Dictionary<string, object> ToJson()
        {
            object Time(double ms) => ms < 0 ? null : (object)Math.Round(ms, 6);
            var o = new Dictionary<string, object>
            {
                ["seconds"] = Math.Round(Seconds, 3),
                ["requests"] = Requests,
                ["oneAtATime"] = OneAtATime,
                ["buildMs"] = Time(Build),
                ["goesOnMs"] = Time(GoesOn),
                ["interruptTimed"] = InterruptTimed,
                ["steps"] = Steps.Select(s => (object)new Dictionary<string, object>
                {
                    ["step"] = s.Key, ["from"] = s.From, ["to"] = s.To, ["meanMs"] = Time(s.Mean),
                }).ToList(),
                ["longestStep"] = Longest?.Key,
                ["frames"] = new Dictionary<string, object>
                {
                    ["shown"] = Frames, ["showMs"] = Time(Show), ["showLongestMs"] = Time(ShowLongest), ["answerMs"] = Time(Answer),
                },
                ["parts"] = Parts.Select(p => (object)new Dictionary<string, object>
                {
                    ["part"] = p.Key, ["what"] = PartNames.First(n => n.Key == p.Key).What, ["count"] = p.Count, ["meanMs"] = Time(p.Mean), ["medianMs"] = Time(p.Median),
                    ["p95Ms"] = Time(p.High), ["longestMs"] = Time(p.Longest),
                }).ToList(),
            };
            if (HasShaders)
            {
                o["shaders"] = new Dictionary<string, object>
                {
                    ["pipelines"] = Pipelines, ["pipelineMs"] = Time(PipelineTime), ["waits"] = ShaderWaits, ["waitMs"] = Time(ShaderWait),
                };
            }
            return o;
        }
    }
}
