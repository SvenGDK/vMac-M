// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace VMacM
{
    /// <summary>A value of a YAML file: a text, a list, or a mapping of names to values, with the line it began on.</summary>
    public sealed class YamlNode
    {
        public int Line;
        /// <summary>A text; null for a list, a mapping, and a name with nothing after it.</summary>
        public string Text;
        public List<YamlNode> Items;
        public List<KeyValuePair<string, YamlNode>> Pairs;
        /// <summary>Whether the text stood in quotes or was a block: such a text is never read as yes, no or a number.</summary>
        public bool Quoted;

        public bool IsList => Items != null;
        public bool IsMap => Pairs != null;
        public bool IsText => Text != null;
        public bool IsEmpty => Items == null && Pairs == null && Text == null;

        public YamlNode this[string key] => Pairs?.FirstOrDefault(p => p.Key == key).Value;

        public bool Has(string key) => Pairs != null && Pairs.Any(p => p.Key == key);

        public IEnumerable<string> Keys => Pairs?.Select(p => p.Key) ?? Enumerable.Empty<string>();

        /// <summary>The text of @key, or @fallback where the mapping has none. A list or mapping there is an error.</summary>
        public string Str(string key, string fallback = null)
        {
            YamlNode n = this[key];
            if (n == null || n.IsEmpty)
                return fallback;
            if (!n.IsText)
                throw new YamlException(n.Line, $"\"{key}\" takes one value, not a list or a group of settings.");
            return n.Text;
        }

        public bool Bool(string key, bool fallback)
        {
            YamlNode n = this[key];
            if (n == null || n.IsEmpty)
                return fallback;
            return n.AsBool(key);
        }

        public bool AsBool(string what)
        {
            if (!IsText)
                throw new YamlException(Line, $"\"{what}\" takes true or false.");
            switch (Text.ToLowerInvariant())
            {
                case "true": case "yes": case "on": return true;
                case "false": case "no": case "off": return false;
            }
            throw new YamlException(Line, $"\"{what}\" takes true or false, not \"{Text}\".");
        }

        public int Int(string key, int fallback, int min = int.MinValue, int max = int.MaxValue)
        {
            string s = Str(key);
            if (s == null)
                return fallback;
            if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) || v < min || v > max)
                throw new YamlException(this[key].Line, $"\"{key}\" takes a number" + (min != int.MinValue ? $" from {min} to {max}" : "") + $", not \"{s}\".");
            return v;
        }

        /// <summary>The values of @key as a list: a list's items, or the one value of a name that has just one.</summary>
        public List<YamlNode> List(string key)
        {
            YamlNode n = this[key];
            if (n == null || n.IsEmpty)
                return new List<YamlNode>();
            if (n.IsList)
                return n.Items;
            return new List<YamlNode> { n };
        }

        /// <summary>The texts of @key's list.</summary>
        public List<string> Strings(string key)
        {
            var list = new List<string>();
            foreach (YamlNode n in List(key))
            {
                if (!n.IsText)
                    throw new YamlException(n.Line, $"\"{key}\" lists plain values.");
                list.Add(n.Text);
            }
            return list;
        }

        /// <summary>Fails where the mapping has a name this program does not know: a mistyped setting would do nothing, unnoticed.</summary>
        public void Only(string where, params string[] known)
        {
            if (!IsMap)
                throw new YamlException(Line, $"{where} takes settings as \"name: value\" lines.");
            foreach (var p in Pairs)
                if (!known.Contains(p.Key))
                    throw new YamlException(p.Value.Line, $"{where} has no setting \"{p.Key}\". It takes: {string.Join(", ", known)}.");
        }
    }

    public sealed class YamlException : VMacException
    {
        public int Line { get; }
        public string Reason { get; }

        public YamlException(int line, string reason) : base($"line {line}: {reason}")
        {
            Line = line;
            Reason = reason;
        }
    }

    /// <summary>
    /// A reader for the part of YAML a vmacfile uses: mappings and lists by indentation, lists
    /// and mappings in brackets on one line, plain and quoted texts, and blocks of text (| and >).
    /// It knows no anchors, tags or several documents in one file, and says so where it meets them.
    /// </summary>
    public static class Yaml
    {
        sealed class Line
        {
            public int Number;
            public int Indent;
            /// <summary>The line without its indentation and without a comment at its end.</summary>
            public string Text;
            /// <summary>The line as it stands, for blocks of text.</summary>
            public string Raw;
            public bool Blank;
            /// <summary>A tab stands where the line's indentation ends: fine inside a block of text, a mistake anywhere else.</summary>
            public bool Tab;
        }

        sealed class Reader
        {
            public List<Line> Lines = new List<Line>();
            public int At;

            /// <summary>The next line that holds something, or null at the end.</summary>
            public Line Peek()
            {
                while (At < Lines.Count && Lines[At].Blank)
                    At++;
                if (At < Lines.Count && Lines[At].Tab)
                    throw new YamlException(Lines[At].Number, "The line is indented with a tab. Indent with spaces.");
                return At < Lines.Count ? Lines[At] : null;
            }
        }

        public static YamlNode Parse(string text)
        {
            var r = new Reader();
            int number = 0;
            string[] all = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            // The line end of the last line begins no further line.
            int count = all.Length > 0 && all[all.Length - 1].Length == 0 ? all.Length - 1 : all.Length;
            for (int i = 0; i < count; i++)
            {
                number++;
                string raw = number == 1 ? all[i].TrimStart('﻿') : all[i];
                int indent = 0;
                while (indent < raw.Length && raw[indent] == ' ')
                    indent++;
                bool tab = indent < raw.Length && raw[indent] == '\t';
                string body = StripComment(raw.Substring(indent)).Trim();
                r.Lines.Add(new Line { Number = number, Indent = indent, Text = body, Raw = raw, Blank = body.Length == 0, Tab = tab && body.Length > 0 });
            }
            Line first = r.Peek();
            if (first == null)
                return new YamlNode { Line = 1, Pairs = new List<KeyValuePair<string, YamlNode>>() };
            if (first.Text == "---")
            {
                r.At++;
                first = r.Peek();
                if (first == null)
                    return new YamlNode { Line = 1, Pairs = new List<KeyValuePair<string, YamlNode>>() };
            }
            YamlNode root = ParseBlock(r, first.Indent);
            Line rest = r.Peek();
            bool ended = false;
            if (rest != null && rest.Indent == 0 && rest.Text == "...")
            {
                // The document's end, which some tools write: nothing may follow it.
                r.At++;
                rest = r.Peek();
                ended = true;
            }
            if (rest != null)
                throw new YamlException(rest.Number, ended || IsDocumentMark(rest)
                    ? "The file holds a second document. One file holds one."
                    : "The line is indented less than what stands before it, or more than its place allows.");
            return root;
        }

        /// <summary>Cuts a comment off a line: a # at its start or after a space, outside quotes.</summary>
        static string StripComment(string s)
        {
            char quote = '\0';
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (quote != '\0')
                {
                    if (quote == '"' && c == '\\')
                        i++;
                    else if (c == quote)
                    {
                        if (quote == '\'' && i + 1 < s.Length && s[i + 1] == '\'')
                            i++;
                        else
                            quote = '\0';
                    }
                }
                else if ((c == '"' || c == '\'') && (i == 0 || s[i - 1] == ' ' || s[i - 1] == '\t' || s[i - 1] == '[' || s[i - 1] == ',' || s[i - 1] == '{' || s[i - 1] == ':'))
                    quote = c;
                else if (c == '#' && (i == 0 || s[i - 1] == ' ' || s[i - 1] == '\t'))
                    return s.Substring(0, i);
            }
            return s;
        }

        static bool IsItem(string text) => text == "-" || text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("-\t", StringComparison.Ordinal);

        /// <summary>A line that ends a document or begins another: --- or ... at the line's start.</summary>
        static bool IsDocumentMark(Line line) => line.Indent == 0 && (line.Text == "---" || line.Text == "...");

        /// <summary>The place of the colon that ends a name: followed by a space or the line's end, outside quotes; -1 where the line names nothing.</summary>
        static int KeyEnd(string s)
        {
            char quote = '\0';
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (quote != '\0')
                {
                    if (quote == '"' && c == '\\')
                        i++;
                    else if (c == quote)
                        quote = '\0';
                }
                else if ((c == '"' || c == '\'') && i == 0)
                    quote = c;
                else if (c == ':' && (i + 1 == s.Length || s[i + 1] == ' ' || s[i + 1] == '\t'))
                    return i;
                else if (i == 0 && (c == '[' || c == '{'))
                    return -1;
            }
            return -1;
        }

        static YamlNode ParseBlock(Reader r, int indent)
        {
            Line line = r.Peek();
            if (IsItem(line.Text))
                return ParseList(r, indent);
            if (KeyEnd(line.Text) >= 0)
                return ParseMap(r, indent);
            // A value on a line of its own
            r.At++;
            return Scalar(r, line, line.Text, indent);
        }

        static YamlNode ParseList(Reader r, int indent)
        {
            var node = new YamlNode { Line = r.Peek().Number, Items = new List<YamlNode>() };
            while (true)
            {
                Line line = r.Peek();
                if (line == null || line.Indent < indent || IsDocumentMark(line))
                    break;
                if (line.Indent > indent)
                    throw new YamlException(line.Number, "The line is indented more than the list it stands in.");
                if (!IsItem(line.Text))
                    break;
                string rest = line.Text.Length > 1 ? line.Text.Substring(2).TrimStart() : "";
                int inner = indent + (line.Text.Length - rest.Length);
                if (rest.Length == 0)
                {
                    r.At++;
                    Line next = r.Peek();
                    node.Items.Add(next != null && next.Indent > indent ? ParseBlock(r, next.Indent) : new YamlNode { Line = line.Number });
                }
                else if (KeyEnd(rest) >= 0 && rest[0] != '[' && rest[0] != '{')
                {
                    // "- name: value": a mapping that begins on the item's line, its further lines indented to match.
                    line.Text = rest;
                    line.Indent = inner;
                    node.Items.Add(ParseMap(r, inner));
                }
                else
                {
                    r.At++;
                    node.Items.Add(Scalar(r, line, rest, indent));
                }
            }
            return node;
        }

        static YamlNode ParseMap(Reader r, int indent)
        {
            var node = new YamlNode { Line = r.Peek().Number, Pairs = new List<KeyValuePair<string, YamlNode>>() };
            while (true)
            {
                Line line = r.Peek();
                if (line == null || line.Indent < indent || IsDocumentMark(line))
                    break;
                if (line.Indent > indent)
                    throw new YamlException(line.Number, "The line is indented more than the lines it belongs with.");
                if (IsItem(line.Text))
                    break;
                int end = KeyEnd(line.Text);
                if (end < 0)
                    throw new YamlException(line.Number, $"\"{Shorten(line.Text)}\" is no \"name: value\" line.");
                string key = Unquote(line.Text.Substring(0, end).Trim(), line.Number, out _);
                if (key.StartsWith("&", StringComparison.Ordinal) || key.StartsWith("*", StringComparison.Ordinal) || key.StartsWith("!", StringComparison.Ordinal))
                    throw new YamlException(line.Number, "Anchors, aliases and tags (&, *, !) are not read here: write the values out.");
                if (node.Pairs.Any(p => p.Key == key))
                    throw new YamlException(line.Number, $"\"{key}\" stands twice.");
                string rest = line.Text.Substring(end + 1).Trim();
                r.At++;
                YamlNode value;
                if (rest.Length == 0)
                {
                    Line next = r.Peek();
                    // A list may stand at the indentation of its name.
                    if (next != null && !IsDocumentMark(next) && (next.Indent > indent || (next.Indent == indent && IsItem(next.Text))))
                    {
                        value = ParseBlock(r, next.Indent);
                        // A message about the group names the line of its name, where a mistyped name stands.
                        value.Line = line.Number;
                    }
                    else
                        value = new YamlNode { Line = line.Number };
                }
                else
                    value = Scalar(r, line, rest, indent);
                node.Pairs.Add(new KeyValuePair<string, YamlNode>(key, value));
            }
            return node;
        }

        static string Shorten(string s) => s.Length > 40 ? s.Substring(0, 40) + "..." : s;

        /// <summary>A value that begins on @line: a text, a block of text, or a list or mapping in brackets.</summary>
        static YamlNode Scalar(Reader r, Line line, string text, int indent)
        {
            if (text.StartsWith("|", StringComparison.Ordinal) || text.StartsWith(">", StringComparison.Ordinal))
                return BlockText(r, line, text, indent);
            if (text.StartsWith("[", StringComparison.Ordinal) || text.StartsWith("{", StringComparison.Ordinal))
            {
                int at = 0;
                YamlNode flow = Flow(text, ref at, line.Number);
                if (text.Substring(at).Trim().Length > 0)
                    throw new YamlException(line.Number, $"There is text after the closing bracket: \"{Shorten(text.Substring(at).Trim())}\".");
                return flow;
            }
            if (text.StartsWith("&", StringComparison.Ordinal) || text.StartsWith("*", StringComparison.Ordinal) || text.StartsWith("!", StringComparison.Ordinal))
                throw new YamlException(line.Number, "Anchors, aliases and tags (&, *, !) are not read here: write the values out.");
            string value = Unquote(text, line.Number, out bool quoted);
            if (!quoted && (value == "~" || value == "null"))
                return new YamlNode { Line = line.Number };
            return new YamlNode { Line = line.Number, Text = value, Quoted = quoted };
        }

        /// <summary>A block of text after | (its lines kept) or > (its lines joined), with - or + for the line ends at its end.</summary>
        static YamlNode BlockText(Reader r, Line line, string header, int indent)
        {
            bool folded = header[0] == '>';
            char chomp = ' ';
            int block = -1;
            bool given = false;
            foreach (char c in header.Substring(1))
            {
                if ((c == '-' || c == '+') && chomp == ' ')
                    chomp = c;
                else if (c >= '1' && c <= '9' && block < 0)
                    // The text's indentation, counted from the line that names it: for a text whose first line is indented further.
                {
                    block = indent + (c - '0');
                    given = true;
                }
                else
                    throw new YamlException(line.Number, $"After {header[0]} stands - or +, and a digit for the text's indentation, not \"{header.Substring(1)}\".");
            }
            var lines = new List<string>();
            while (r.At < r.Lines.Count)
            {
                Line l = r.Lines[r.At];
                // Its comment is text here: the raw line counts.
                string raw = l.Raw;
                int ind = 0;
                while (ind < raw.Length && raw[ind] == ' ')
                    ind++;
                bool blank = raw.Trim().Length == 0;
                if (!blank && (ind <= indent || (given && ind < block)))
                    break;
                if (block < 0 && !blank)
                    block = ind;
                lines.Add(blank ? "" : raw.Substring(Math.Min(block, ind)).TrimEnd('\r'));
                r.At++;
            }
            int last = lines.Count;
            while (last > 0 && lines[last - 1].Length == 0)
                last--;
            var sb = new StringBuilder();
            if (folded)
            {
                for (int i = 0; i < last; i++)
                {
                    if (lines[i].Length == 0)
                        sb.Append('\n');
                    else
                    {
                        if (sb.Length > 0 && sb[sb.Length - 1] != '\n')
                            sb.Append(' ');
                        sb.Append(lines[i]);
                    }
                }
            }
            else
                sb.Append(string.Join("\n", lines.Take(last)));
            if (chomp != '-' && last > 0)
                sb.Append('\n');
            if (chomp == '+')
                for (int i = last; i < lines.Count; i++)
                    sb.Append('\n');
            return new YamlNode { Line = line.Number, Text = sb.ToString(), Quoted = true };
        }

        /// <summary>A text without its quotes, their escapes read; a plain text as it stands.</summary>
        static string Unquote(string s, int line, out bool quoted)
        {
            quoted = false;
            if (s.Length >= 1 && (s[0] == '\'' || s[0] == '"'))
            {
                // Where the quote closes: a doubled ' and a \" are part of the text.
                int close = -1;
                for (int i = 1; i < s.Length && close < 0; i++)
                {
                    if (s[0] == '"' && s[i] == '\\')
                        i++;
                    else if (s[i] == s[0])
                    {
                        if (s[0] == '\'' && i + 1 < s.Length && s[i + 1] == '\'')
                            i++;
                        else
                            close = i;
                    }
                }
                if (close < 0)
                    throw new YamlException(line, $"The quote of {Shorten(s)} is not closed on its line.");
                if (close != s.Length - 1)
                    throw new YamlException(line, $"There is text after the closing quote: \"{Shorten(s.Substring(close + 1).Trim())}\". A text with quotes in it goes in quotes as a whole.");
            }
            if (s.Length >= 2 && s[0] == '\'' && s[s.Length - 1] == '\'')
            {
                quoted = true;
                return s.Substring(1, s.Length - 2).Replace("''", "'");
            }
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                quoted = true;
                var sb = new StringBuilder();
                for (int i = 1; i < s.Length - 1; i++)
                {
                    char c = s[i];
                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }
                    if (++i >= s.Length - 1)
                        throw new YamlException(line, "A backslash stands at the end of a quoted text.");
                    switch (s[i])
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case '0': sb.Append('\0'); break;
                        case 'e': sb.Append('\u001b'); break;
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case ' ': sb.Append(' '); break;
                        case 'x':
                        case 'u':
                            int digits = s[i] == 'x' ? 2 : 4;
                            if (i + digits >= s.Length || !int.TryParse(s.Substring(i + 1, digits), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                                throw new YamlException(line, $"\\{s[i]} takes {digits} hexadecimal digits.");
                            sb.Append((char)code);
                            i += digits;
                            break;
                        default:
                            throw new YamlException(line, $"\\{s[i]} means nothing in a quoted text. Write \\\\ for a backslash, or use single quotes.");
                    }
                }
                return sb.ToString();
            }
            return s;
        }

        /// <summary>A list or a mapping in brackets, on one line.</summary>
        static YamlNode Flow(string s, ref int at, int line)
        {
            void Skip(ref int i)
            {
                while (i < s.Length && (s[i] == ' ' || s[i] == '\t'))
                    i++;
            }
            string Token(ref int i, string ends)
            {
                Skip(ref i);
                int start = i;
                if (i < s.Length && (s[i] == '"' || s[i] == '\''))
                {
                    char q = s[i++];
                    while (i < s.Length)
                    {
                        if (q == '"' && s[i] == '\\')
                            i++;
                        else if (s[i] == q)
                        {
                            if (q == '\'' && i + 1 < s.Length && s[i + 1] == '\'')
                                i++;
                            else
                                break;
                        }
                        i++;
                    }
                    if (i >= s.Length)
                        throw new YamlException(line, "A quote in the brackets is not closed.");
                    i++;
                    int after = i;
                    Skip(ref after);
                    if (after < s.Length && ends.IndexOf(s[after]) < 0)
                        throw new YamlException(line, $"There is text after the closing quote: \"{Shorten(s.Substring(after))}\". A text with quotes in it goes in quotes as a whole.");
                    return s.Substring(start, i - start);
                }
                while (i < s.Length && ends.IndexOf(s[i]) < 0)
                    i++;
                return s.Substring(start, i - start).Trim();
            }

            char open = s[at++];
            if (open == '[')
            {
                var node = new YamlNode { Line = line, Items = new List<YamlNode>() };
                while (true)
                {
                    Skip(ref at);
                    if (at >= s.Length)
                        throw new YamlException(line, "The list in brackets is not closed with ].");
                    if (s[at] == ']')
                    {
                        at++;
                        return node;
                    }
                    if (s[at] == '[' || s[at] == '{')
                        node.Items.Add(Flow(s, ref at, line));
                    else if (s[at] == ',')
                        throw new YamlException(line, "The list in brackets has an empty place: a value is missing before a comma.");
                    else
                    {
                        string token = Token(ref at, ",]");
                        string value = Unquote(token, line, out bool quoted);
                        node.Items.Add(!quoted && (value == "~" || value == "null")
                            ? new YamlNode { Line = line }
                            : new YamlNode { Line = line, Text = value, Quoted = quoted });
                    }
                    Skip(ref at);
                    if (at < s.Length && s[at] == ',')
                        at++;
                }
            }
            var map = new YamlNode { Line = line, Pairs = new List<KeyValuePair<string, YamlNode>>() };
            while (true)
            {
                Skip(ref at);
                if (at >= s.Length)
                    throw new YamlException(line, "The settings in braces are not closed with }.");
                if (s[at] == '}')
                {
                    at++;
                    return map;
                }
                string key = Unquote(Token(ref at, ":,}"), line, out _);
                if (key.Length == 0)
                    throw new YamlException(line, "In braces, a name is missing before the colon: {name: value}.");
                Skip(ref at);
                if (at >= s.Length || s[at] != ':')
                    throw new YamlException(line, $"In braces, \"{key}\" needs a value: {{{key}: value}}.");
                at++;
                Skip(ref at);
                YamlNode value;
                if (at < s.Length && (s[at] == '[' || s[at] == '{'))
                    value = Flow(s, ref at, line);
                else
                {
                    string text = Unquote(Token(ref at, ",}"), line, out bool quoted);
                    value = !quoted && (text == "~" || text == "null")
                        ? new YamlNode { Line = line }
                        : new YamlNode { Line = line, Text = text, Quoted = quoted };
                }
                if (map.Pairs.Any(p => p.Key == key))
                    throw new YamlException(line, $"\"{key}\" stands twice.");
                map.Pairs.Add(new KeyValuePair<string, YamlNode>(key, value));
                Skip(ref at);
                if (at < s.Length && s[at] == ',')
                    at++;
            }
        }
    }
}
