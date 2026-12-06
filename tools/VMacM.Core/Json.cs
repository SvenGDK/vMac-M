// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace VMacM
{
    /// <summary>JSON, with .NET's own serializer, and readers of what it parses.</summary>
    public static class Json
    {
        static JavaScriptSerializer New() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };

        public static string Write(object value) => New().Serialize(value);

        public static Dictionary<string, object> Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return new Dictionary<string, object>();
            return New().Deserialize<Dictionary<string, object>>(text) ?? new Dictionary<string, object>();
        }

        public static object ParseAny(string text) => New().DeserializeObject(text);

        public static T Read<T>(string text) => New().Deserialize<T>(text);

        public static T Load<T>(string path) where T : new()
        {
            string p = Paths.Long(path);
            return File.Exists(p) ? Read<T>(File.ReadAllText(p, Encoding.UTF8)) ?? new T() : new T();
        }

        public static void Save(string path, object value)
        {
            string text = Pretty(Write(value));
            string tmp = Paths.Long(path + ".tmp");
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            string p = Paths.Long(path);
            if (File.Exists(p))
                File.Replace(tmp, p, null);
            else
                File.Move(tmp, p);
        }

        /// <summary>JSON with each value on a line of its own, as people read a settings file.</summary>
        public static string Pretty(string json)
        {
            var sb = new StringBuilder();
            int depth = 0;
            bool quoted = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (quoted)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < json.Length)
                        sb.Append(json[++i]);
                    else if (c == '"')
                        quoted = false;
                    continue;
                }
                switch (c)
                {
                    case '"':
                        quoted = true;
                        sb.Append(c);
                        break;
                    case '{':
                    case '[':
                        char close = c == '{' ? '}' : ']';
                        if (i + 1 < json.Length && json[i + 1] == close)
                        {
                            sb.Append(c).Append(close);
                            i++;
                            break;
                        }
                        sb.Append(c).Append('\n').Append(' ', ++depth * 2);
                        break;
                    case '}':
                    case ']':
                        sb.Append('\n').Append(' ', --depth * 2).Append(c);
                        break;
                    case ',':
                        sb.Append(c).Append('\n').Append(' ', depth * 2);
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    default:
                        sb.Append(c);
                        break;
                }
            }
            return sb.Append('\n').ToString();
        }

        // ----------------------------------------------------- reading parsed JSON

        public static object Get(this Dictionary<string, object> d, string key) =>
            d != null && d.TryGetValue(key, out object v) ? v : null;

        public static string Str(this Dictionary<string, object> d, string key) => Get(d, key) as string;

        public static double Num(this Dictionary<string, object> d, string key, double fallback = 0)
        {
            object v = Get(d, key);
            if (v == null)
                return fallback;
            try
            {
                return Convert.ToDouble(v, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return fallback;
            }
            catch (InvalidCastException)
            {
                return fallback;
            }
        }

        public static long Long(this Dictionary<string, object> d, string key, long fallback = 0) =>
            (long)Math.Round(Num(d, key, fallback));

        public static bool Bool(this Dictionary<string, object> d, string key, bool fallback = false) =>
            Get(d, key) is bool b ? b : fallback;

        public static Dictionary<string, object> Obj(this Dictionary<string, object> d, string key) =>
            Get(d, key) as Dictionary<string, object>;

        public static List<object> List(this Dictionary<string, object> d, string key)
        {
            var list = new List<object>();
            if (Get(d, key) is IEnumerable e && !(Get(d, key) is string))
                foreach (object o in e)
                    list.Add(o);
            return list;
        }
    }
}
