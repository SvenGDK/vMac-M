// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace VMacM
{
    /// <summary>
    /// A TOML file as reims-ctl writes a VM's settings (vm.toml): tables of keys with strings,
    /// integers, booleans and arrays of strings. A change rewrites only the key it changes, and
    /// every other line stays as it was.
    /// </summary>
    public sealed class TomlDocument
    {
        sealed class Entry
        {
            public string Section;
            public string Key;
            public object Value;
            public int First, Last; // the lines it takes
        }

        readonly List<string> lines = new List<string>();
        readonly List<Entry> entries = new List<Entry>();

        public static TomlDocument Load(string path)
        {
            var doc = new TomlDocument();
            doc.Parse(File.ReadAllText(Paths.Long(path), Encoding.UTF8));
            return doc;
        }

        public static TomlDocument FromText(string text)
        {
            var doc = new TomlDocument();
            doc.Parse(text);
            return doc;
        }

        public void Save(string path)
        {
            string text = ToString();
            string tmp = path + ".tmp";
            File.WriteAllText(Paths.Long(tmp), text, new UTF8Encoding(false));
            if (File.Exists(Paths.Long(path)))
                File.Replace(Paths.Long(tmp), Paths.Long(path), null);
            else
                File.Move(Paths.Long(tmp), Paths.Long(path));
        }

        public override string ToString() => string.Join("\n", lines) + (lines.Count > 0 && lines[lines.Count - 1].Length > 0 ? "\n" : "");

        public object Get(string section, string key) =>
            entries.FirstOrDefault(e => e.Section == (section ?? "") && e.Key == key)?.Value;

        public string GetString(string section, string key) => Get(section, key) as string;

        public long? GetInt(string section, string key) => Get(section, key) is long v ? v : (long?)null;

        public bool? GetBool(string section, string key) => Get(section, key) is bool v ? v : (bool?)null;

        public List<string> GetStrings(string section, string key) =>
            Get(section, key) is List<object> list ? list.Select(o => o?.ToString() ?? "").ToList() : null;

        public IEnumerable<string> Keys(string section) =>
            entries.Where(e => e.Section == (section ?? "")).Select(e => e.Key);

        /// <summary>Sets a key: a string, a long or int, a bool, or a list of strings.</summary>
        public void Set(string section, string key, object value)
        {
            section = section ?? "";
            string line = key + " = " + Format(value);
            Entry e = entries.FirstOrDefault(x => x.Section == section && x.Key == key);
            if (e != null)
            {
                int removed = e.Last - e.First + 1;
                lines.RemoveRange(e.First, removed);
                lines.Insert(e.First, line);
                Reparse();
                return;
            }
            // A new key goes after the last key of its table, or into a new table at the end.
            Entry last = entries.LastOrDefault(x => x.Section == section);
            int at;
            if (last != null)
                at = last.Last + 1;
            else if (section.Length == 0)
                at = FirstTableLine();
            else
            {
                if (lines.Count > 0 && lines[lines.Count - 1].Length > 0)
                    lines.Add("");
                lines.Add("[" + section + "]");
                at = lines.Count;
            }
            lines.Insert(at, line);
            Reparse();
        }

        public void Remove(string section, string key)
        {
            Entry e = entries.FirstOrDefault(x => x.Section == (section ?? "") && x.Key == key);
            if (e == null)
                return;
            lines.RemoveRange(e.First, e.Last - e.First + 1);
            Reparse();
        }

        int FirstTableLine()
        {
            for (int i = 0; i < lines.Count; i++)
                if (lines[i].TrimStart().StartsWith("[", StringComparison.Ordinal))
                {
                    // before the blank lines that lead to the table
                    int at = i;
                    while (at > 0 && lines[at - 1].Trim().Length == 0)
                        at--;
                    return at;
                }
            return lines.Count;
        }

        void Reparse()
        {
            string text = string.Join("\n", lines);
            lines.Clear();
            entries.Clear();
            Parse(text);
        }

        void Parse(string text)
        {
            lines.AddRange(text.Replace("\r\n", "\n").Split('\n'));
            if (lines.Count > 0 && lines[lines.Count - 1].Length == 0)
                lines.RemoveAt(lines.Count - 1);
            string section = "";
            for (int i = 0; i < lines.Count; i++)
            {
                string t = lines[i].Trim();
                if (t.Length == 0 || t[0] == '#')
                    continue;
                if (t[0] == '[')
                {
                    string inner = t.StartsWith("[[", StringComparison.Ordinal) ? t.Substring(2, t.IndexOf("]]", StringComparison.Ordinal) - 2)
                                                                               : t.Substring(1, t.IndexOf(']') - 1);
                    section = inner.Trim();
                    continue;
                }
                int eq = IndexOfEquals(t);
                if (eq <= 0)
                    continue;
                string key = Unquote(t.Substring(0, eq).Trim());
                // A value may run over several lines: an array, until its brackets close.
                var sb = new StringBuilder(t.Substring(eq + 1).Trim());
                int first = i;
                while (!Complete(sb.ToString()) && i + 1 < lines.Count)
                {
                    i++;
                    sb.Append('\n').Append(lines[i]);
                }
                int pos = 0;
                object value = ParseValue(sb.ToString(), ref pos);
                entries.Add(new Entry { Section = section, Key = key, Value = value, First = first, Last = i });
            }
        }

        static int IndexOfEquals(string t)
        {
            bool quoted = false;
            for (int i = 0; i < t.Length; i++)
            {
                if (t[i] == '"' || t[i] == '\'')
                    quoted = !quoted;
                else if (t[i] == '=' && !quoted)
                    return i;
            }
            return -1;
        }

        static string Unquote(string key) =>
            key.Length >= 2 && (key[0] == '"' || key[0] == '\'') ? key.Substring(1, key.Length - 2) : key;

        /// <summary>Whether the text holds a whole value: its arrays' brackets all close.</summary>
        static bool Complete(string text)
        {
            int depth = 0;
            char quote = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (c == '\\' && quote == '"')
                        i++;
                    else if (c == quote)
                        quote = '\0';
                    continue;
                }
                if (c == '"' || c == '\'')
                    quote = c;
                else if (c == '#')
                {
                    int nl = text.IndexOf('\n', i);
                    if (nl < 0)
                        break;
                    i = nl;
                }
                else if (c == '[')
                    depth++;
                else if (c == ']')
                    depth--;
            }
            return depth <= 0;
        }

        static void SkipSpace(string s, ref int pos)
        {
            while (pos < s.Length)
            {
                if (char.IsWhiteSpace(s[pos]) || s[pos] == ',')
                    pos++;
                else if (s[pos] == '#')
                {
                    int nl = s.IndexOf('\n', pos);
                    pos = nl < 0 ? s.Length : nl + 1;
                }
                else
                    break;
            }
        }

        static object ParseValue(string s, ref int pos)
        {
            SkipSpace(s, ref pos);
            if (pos >= s.Length)
                return null;
            char c = s[pos];
            if (c == '"')
            {
                var sb = new StringBuilder();
                pos++;
                while (pos < s.Length && s[pos] != '"')
                {
                    if (s[pos] == '\\' && pos + 1 < s.Length)
                    {
                        pos++;
                        switch (s[pos])
                        {
                            case 'n': sb.Append('\n'); break;
                            case 't': sb.Append('\t'); break;
                            case 'r': sb.Append('\r'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'u':
                                sb.Append((char)Convert.ToInt32(s.Substring(pos + 1, 4), 16));
                                pos += 4;
                                break;
                            case 'U':
                                sb.Append(char.ConvertFromUtf32(Convert.ToInt32(s.Substring(pos + 1, 8), 16)));
                                pos += 8;
                                break;
                            default: sb.Append(s[pos]); break;
                        }
                    }
                    else
                        sb.Append(s[pos]);
                    pos++;
                }
                pos++;
                return sb.ToString();
            }
            if (c == '\'')
            {
                int end = s.IndexOf('\'', pos + 1);
                if (end < 0)
                    end = s.Length;
                string v = s.Substring(pos + 1, end - pos - 1);
                pos = end + 1;
                return v;
            }
            if (c == '[')
            {
                var list = new List<object>();
                pos++;
                while (true)
                {
                    SkipSpace(s, ref pos);
                    if (pos >= s.Length || s[pos] == ']')
                    {
                        pos++;
                        break;
                    }
                    list.Add(ParseValue(s, ref pos));
                }
                return list;
            }
            int start = pos;
            while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] != ',' && s[pos] != ']' && s[pos] != '#')
                pos++;
            string word = s.Substring(start, pos - start);
            if (word == "true")
                return true;
            if (word == "false")
                return false;
            if (long.TryParse(word.Replace("_", ""), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l))
                return l;
            if (double.TryParse(word.Replace("_", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                return d;
            return word;
        }

        public static string Format(object value)
        {
            switch (value)
            {
                case null: return "\"\"";
                case string s: return Quote(s);
                case bool b: return b ? "true" : "false";
                case int i: return i.ToString(CultureInfo.InvariantCulture);
                case long l: return l.ToString(CultureInfo.InvariantCulture);
                case double d: return d.ToString("R", CultureInfo.InvariantCulture);
                case IEnumerable<string> list:
                    var items = list.ToList();
                    if (items.Count == 0)
                        return "[]";
                    return "[\n" + string.Concat(items.Select(x => "    " + Quote(x) + ",\n")) + "]";
                default: throw new ArgumentException("TOML cannot hold " + value.GetType().Name);
            }
        }

        public static string Quote(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }
}
