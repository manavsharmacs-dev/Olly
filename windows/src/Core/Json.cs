using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OllyCore
{
    /// <summary>
    /// Tiny dependency-free JSON reader/writer (works on .NET Framework 4.8 and .NET 8).
    /// Objects → Dictionary&lt;string, object&gt;, arrays → List&lt;object&gt;,
    /// numbers → double, plus string / bool / null.
    /// </summary>
    public static class Json
    {
        // ---------- Parsing ----------

        public static object Parse(string text)
        {
            if (text == null) throw new FormatException("JSON text is null");
            var p = new Parser(text);
            p.SkipWs();
            object v = p.ReadValue(0);
            p.SkipWs();
            if (!p.AtEnd) throw new FormatException("Unexpected text after JSON value at " + p.Pos);
            return v;
        }

        /// <summary>Parse, returning null instead of throwing.</summary>
        public static object TryParse(string text)
        {
            try { return Parse(text); } catch { return null; }
        }

        private sealed class Parser
        {
            private readonly string s;
            public int Pos;
            public Parser(string text) { s = text; }
            public bool AtEnd => Pos >= s.Length;

            public void SkipWs()
            {
                while (Pos < s.Length && (s[Pos] == ' ' || s[Pos] == '\t' || s[Pos] == '\n' || s[Pos] == '\r')) Pos++;
            }

            private char Peek()
            {
                if (Pos >= s.Length) throw new FormatException("Unexpected end of JSON");
                return s[Pos];
            }

            public object ReadValue(int depth)
            {
                if (depth > 200) throw new FormatException("JSON nested too deeply");
                SkipWs();
                char c = Peek();
                switch (c)
                {
                    case '{': return ReadObject(depth);
                    case '[': return ReadArray(depth);
                    case '"': return ReadString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                        throw new FormatException("Unexpected character '" + c + "' at " + Pos);
                }
            }

            private void Expect(string word)
            {
                if (string.CompareOrdinal(s, Pos, word, 0, word.Length) != 0)
                    throw new FormatException("Expected '" + word + "' at " + Pos);
                Pos += word.Length;
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                var d = new Dictionary<string, object>();
                Pos++; // {
                SkipWs();
                if (Peek() == '}') { Pos++; return d; }
                while (true)
                {
                    SkipWs();
                    if (Peek() != '"') throw new FormatException("Expected property name at " + Pos);
                    string key = ReadString();
                    SkipWs();
                    if (Peek() != ':') throw new FormatException("Expected ':' at " + Pos);
                    Pos++;
                    d[key] = ReadValue(depth + 1);
                    SkipWs();
                    char c = Peek();
                    Pos++;
                    if (c == '}') return d;
                    if (c != ',') throw new FormatException("Expected ',' or '}' at " + (Pos - 1));
                }
            }

            private List<object> ReadArray(int depth)
            {
                var list = new List<object>();
                Pos++; // [
                SkipWs();
                if (Peek() == ']') { Pos++; return list; }
                while (true)
                {
                    list.Add(ReadValue(depth + 1));
                    SkipWs();
                    char c = Peek();
                    Pos++;
                    if (c == ']') return list;
                    if (c != ',') throw new FormatException("Expected ',' or ']' at " + (Pos - 1));
                }
            }

            private string ReadString()
            {
                Pos++; // opening quote
                var sb = new StringBuilder();
                while (true)
                {
                    if (Pos >= s.Length) throw new FormatException("Unterminated string");
                    char c = s[Pos++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (Pos >= s.Length) throw new FormatException("Unterminated escape");
                    char e = s[Pos++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (Pos + 4 > s.Length) throw new FormatException("Bad \\u escape");
                            int code = int.Parse(s.Substring(Pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                            sb.Append((char)code); // surrogate pairs arrive as two \u escapes and combine naturally
                            Pos += 4;
                            break;
                        default: throw new FormatException("Bad escape \\" + e);
                    }
                }
            }

            private double ReadNumber()
            {
                int start = Pos;
                if (s[Pos] == '-') Pos++;
                while (Pos < s.Length)
                {
                    char c = s[Pos];
                    if ((c >= '0' && c <= '9') || c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-') Pos++;
                    else break;
                }
                string num = s.Substring(start, Pos - start);
                if (!double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    throw new FormatException("Bad number '" + num + "'");
                return v;
            }
        }

        // ---------- Writing ----------

        public static string Serialize(object value)
        {
            var sb = new StringBuilder();
            Write(sb, value, 0);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object v, int depth)
        {
            if (depth > 200) throw new InvalidOperationException("Object nested too deeply");
            switch (v)
            {
                case null: sb.Append("null"); return;
                case string str: WriteString(sb, str); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case double d: WriteNumber(sb, d); return;
                case float f: WriteNumber(sb, f); return;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); return;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); return;
                case decimal m: sb.Append(m.ToString(CultureInfo.InvariantCulture)); return;
                case IDictionary dict:
                    sb.Append('{');
                    bool first = true;
                    foreach (DictionaryEntry e in dict)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        WriteString(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                        sb.Append(':');
                        Write(sb, e.Value, depth + 1);
                    }
                    sb.Append('}');
                    return;
                case IEnumerable list:
                    sb.Append('[');
                    bool firstItem = true;
                    foreach (object item in list)
                    {
                        if (!firstItem) sb.Append(',');
                        firstItem = false;
                        Write(sb, item, depth + 1);
                    }
                    sb.Append(']');
                    return;
                default:
                    WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture));
                    return;
            }
        }

        private static void WriteNumber(StringBuilder sb, double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) { sb.Append("null"); return; }
            if (d == Math.Floor(d) && Math.Abs(d) < 1e15) sb.Append(((long)d).ToString(CultureInfo.InvariantCulture));
            else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // ---------- Convenient accessors ----------

        public static Dictionary<string, object> Obj(object v) => v as Dictionary<string, object>;
        public static List<object> Arr(object v) => v as List<object>;
        public static string Str(object v) => v as string;

        public static double? Num(object v)
        {
            switch (v)
            {
                case double d: return d;
                case int i: return i;
                case long l: return l;
                case float f: return f;
                case string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double p): return p;
                default: return null;
            }
        }

        public static bool? Bool(object v) => v is bool b ? b : (bool?)null;

        /// <summary>Safe lookup: returns null if the dictionary is null or the key is missing.</summary>
        public static object Get(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            return d.TryGetValue(key, out object v) ? v : null;
        }

        /// <summary>Walks a path of keys and indexes, e.g. Path(obj, "choices", 0, "message").</summary>
        public static object Path(object root, params object[] path)
        {
            object cur = root;
            foreach (object step in path)
            {
                if (cur == null) return null;
                if (step is string key) cur = Get(Obj(cur), key);
                else if (step is int idx)
                {
                    var a = Arr(cur);
                    cur = (a != null && idx >= 0 && idx < a.Count) ? a[idx] : null;
                }
                else return null;
            }
            return cur;
        }
    }
}
