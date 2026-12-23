using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace RoslynRules.Profiling
{
    /// <summary>
    /// Writes a report in the speedscope evented format
    /// (https://www.speedscope.app/file-format-schema.json).
    /// </summary>
    internal static class SpeedscopeExporter
    {
        public static string Export(ProfileReport report, IReadOnlyDictionary<Guid, string> ruleNames)
        {
            var frames = new Dictionary<string, int>();
            var lanes = AssignLanes(report.Roots);

            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteString("$schema", "https://www.speedscope.app/file-format-schema.json");
                json.WriteString("exporter", "RoslynRules");
                json.WriteString("name", "RoslynRules profile");
                json.WriteNumber("activeProfileIndex", 0);

                json.WriteStartArray("profiles");
                for (var i = 0; i < lanes.Count; i++)
                {
                    json.WriteStartObject();
                    json.WriteString("type", "evented");
                    json.WriteString("name", lanes.Count == 1 ? "Rules" : $"Lane {i + 1}");
                    json.WriteString("unit", "milliseconds");
                    json.WriteNumber("startValue", ProfileReport.ToMs(lanes[i][0].StartTicks));
                    json.WriteNumber("endValue", ProfileReport.ToMs(lanes[i][^1].EndTicks));
                    json.WriteStartArray("events");
                    foreach (var root in lanes[i])
                        WriteEvents(json, root, frames, ruleNames);
                    json.WriteEndArray();
                    json.WriteEndObject();
                }
                json.WriteEndArray();

                json.WriteStartObject("shared");
                json.WriteStartArray("frames");
                foreach (var name in frames.OrderBy(f => f.Value).Select(f => f.Key))
                {
                    json.WriteStartObject();
                    json.WriteString("name", name);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();

                json.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
        }

        /// <summary>
        /// Puts each top-level invocation on the first lane that is free when it starts. A flame graph
        /// can only show one thing at a time per lane, and overlapping rules may even share a thread.
        /// </summary>
        private static List<List<ProfileNode>> AssignLanes(IReadOnlyList<ProfileNode> roots)
        {
            var lanes = new List<List<ProfileNode>>();
            foreach (var root in roots)
            {
                var lane = lanes.Find(l => l[^1].EndTicks <= root.StartTicks);
                if (lane is null)
                    lanes.Add(lane = new List<ProfileNode>());
                lane.Add(root);
            }
            return lanes;
        }

        private static void WriteEvents(Utf8JsonWriter json, ProfileNode node, Dictionary<string, int> frames,
            IReadOnlyDictionary<Guid, string> ruleNames)
        {
            var name = FrameName(node, ruleNames);
            if (!frames.TryGetValue(name, out var frame))
                frames[name] = frame = frames.Count;

            WriteEvent(json, "O", frame, node.StartTicks);
            foreach (var child in node.Children)
                WriteEvents(json, child, frames, ruleNames);
            WriteEvent(json, "C", frame, node.EndTicks);
        }

        private static void WriteEvent(Utf8JsonWriter json, string type, int frame, long ticks)
        {
            json.WriteStartObject();
            json.WriteString("type", type);
            json.WriteNumber("frame", frame);
            json.WriteNumber("at", ProfileReport.ToMs(ticks));
            json.WriteEndObject();
        }

        private static string FrameName(ProfileNode node, IReadOnlyDictionary<Guid, string> ruleNames)
        {
            var name = node.Description;
            if (node.DependsOnRuleId is { } id && ruleNames.TryGetValue(id, out var dependency))
                name += $" (after {dependency})";

            return node.Outcome switch
            {
                RuleOutcome.Passed => name,
                RuleOutcome.Failed => name + " [failed]",
                RuleOutcome.Threw => name + " [threw]",
                RuleOutcome.TimedOut => name + " [timed out]",
                RuleOutcome.Cached => name + " [cached]",
                RuleOutcome.Cancelled => name + " [cancelled]",
                _ => name + " [skipped]"
            };
        }
    }
}
