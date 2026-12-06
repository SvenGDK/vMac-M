// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace VMacM.Xcode
{
    /// <summary>
    /// Writes an Xcode project file (project.pbxproj), the old-style property list Xcode keeps a
    /// project in, the way Xcode writes it: objects in sections by kind, each with its comment.
    /// Object IDs come from a hash of the project's name and the object's role, so the same project
    /// gets the same file.
    /// </summary>
    public sealed class Pbxproj
    {
        public sealed class Ref
        {
            public string Id;
            public string Comment;
            public override string ToString() => Id;
        }

        public sealed class Obj
        {
            public string Id;
            public string Isa;
            public string Comment;
            public bool OneLine;
            public readonly SortedDictionary<string, object> Props = new SortedDictionary<string, object>(StringComparer.Ordinal);
            public Ref Ref => new Ref { Id = Id, Comment = Comment };

            public Obj Set(string key, object value)
            {
                Props[key] = value;
                return this;
            }
        }

        readonly string seed;
        readonly List<Obj> objects = new List<Obj>();

        public Pbxproj(string seed) { this.seed = seed; }

        public string Id(string role)
        {
            using (var sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(seed + "\u0000" + role));
                return string.Concat(h.Take(12).Select(b => b.ToString("X2")));
            }
        }

        public Obj Add(string role, string isa, string comment = null, bool oneLine = false)
        {
            var o = new Obj { Id = Id(role), Isa = isa, Comment = comment, OneLine = oneLine };
            objects.Add(o);
            return o;
        }

        static readonly Regex Plain = new Regex(@"^[A-Za-z0-9_./]+$");

        static string Quote(string s)
        {
            if (s.Length > 0 && Plain.IsMatch(s))
                return s;
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.Append('"').ToString();
        }

        static string Value(object v, int indent, bool oneLine)
        {
            switch (v)
            {
                case null:
                    return "\"\"";
                case Ref r:
                    return r.Comment != null ? $"{r.Id} /* {r.Comment} */" : r.Id;
                case string s:
                    return Quote(s);
                case int i:
                    return i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                case bool b:
                    return b ? "1" : "0";
                case IDictionary<string, object> d:
                {
                    var keys = d.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
                    if (oneLine)
                        return "{" + string.Concat(keys.Select(k => $"{Quote(k)} = {Value(d[k], 0, true)}; ")) + "}";
                    var sb = new StringBuilder("{\n");
                    foreach (string k in keys)
                        sb.Append('\t', indent + 1).Append(Quote(k)).Append(" = ").Append(Value(d[k], indent + 1, false)).Append(";\n");
                    return sb.Append('\t', indent).Append('}').ToString();
                }
                case System.Collections.IEnumerable list:
                {
                    var items = list.Cast<object>().ToList();
                    if (oneLine)
                        return "(" + string.Concat(items.Select(x => Value(x, 0, true) + ", ")) + ")";
                    var sb = new StringBuilder("(\n");
                    foreach (object x in items)
                        sb.Append('\t', indent + 1).Append(Value(x, indent + 1, false)).Append(",\n");
                    return sb.Append('\t', indent).Append(')').ToString();
                }
                default:
                    return Quote(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        public string Write(Obj root)
        {
            var sb = new StringBuilder();
            sb.Append("// !$*UTF8*$!\n{\n\tarchiveVersion = 1;\n\tclasses = {\n\t};\n\tobjectVersion = 77;\n\tobjects = {\n");
            foreach (var section in objects.GroupBy(o => o.Isa).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                sb.Append($"\n/* Begin {section.Key} section */\n");
                foreach (Obj o in section.OrderBy(o => o.Id, StringComparer.Ordinal))
                {
                    string head = o.Comment != null ? $"{o.Id} /* {o.Comment} */" : o.Id;
                    if (o.OneLine)
                    {
                        sb.Append("\t\t").Append(head).Append(" = {isa = ").Append(o.Isa).Append("; ");
                        foreach (var kv in o.Props)
                            sb.Append(Quote(kv.Key)).Append(" = ").Append(Value(kv.Value, 0, true)).Append("; ");
                        sb.Append("};\n");
                    }
                    else
                    {
                        sb.Append("\t\t").Append(head).Append(" = {\n\t\t\tisa = ").Append(o.Isa).Append(";\n");
                        foreach (var kv in o.Props)
                            sb.Append("\t\t\t").Append(Quote(kv.Key)).Append(" = ").Append(Value(kv.Value, 3, false)).Append(";\n");
                        sb.Append("\t\t};\n");
                    }
                }
                sb.Append($"/* End {section.Key} section */\n");
            }
            sb.Append("\t};\n\trootObject = ").Append(root.Id).Append(" /* Project object */;\n}\n");
            return sb.ToString();
        }
    }
}
