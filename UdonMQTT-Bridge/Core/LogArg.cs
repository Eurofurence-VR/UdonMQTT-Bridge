using System;
using System.Text;

namespace UdonMQTT
{
    /// <summary>
    /// Command arguments in the world's log lines (topics and payloads of SUB, RESUB, PUB, PUBR), written by
    /// UdonMQTTManager._u_LogArg: plain text with backslash escapes, so that a line holds one command and
    /// nothing in it can be taken for a line break or an argument separator.
    /// <list type="bullet">
    ///   <item><c>\\</c> backslash, <c>\s</c> space, <c>\n</c> <c>\r</c> <c>\t</c></item>
    ///   <item><c>\xHH</c> the other C0 controls, DEL and the C1 controls (U+0000..U+00FF)</item>
    ///   <item><c>\u2028</c> <c>\u2029</c> line and paragraph separator (any <c>\uHHHH</c> decodes)</item>
    ///   <item><c>\e</c> the empty string (the whole argument)</item>
    /// </list>
    /// Printable characters, Unicode included, are written as they are.
    /// </summary>
    internal static class LogArg
    {
        /// <summary>Decodes one argument; throws <see cref="FormatException"/> on a broken escape.</summary>
        public static string Decode(string arg)
        {
            if (string.IsNullOrEmpty(arg)) throw new FormatException("empty argument");
            if (arg == "\\e") return "";
            if (arg.IndexOf('\\') < 0) return arg;

            var sb = new StringBuilder(arg.Length);
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                if (++i >= arg.Length) throw new FormatException("argument ends in a backslash");
                switch (arg[i])
                {
                    case '\\': sb.Append('\\'); break;
                    case 's': sb.Append(' '); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'x': sb.Append(Hex(arg, i + 1, 2)); i += 2; break;
                    case 'u': sb.Append(Hex(arg, i + 1, 4)); i += 4; break;
                    default: throw new FormatException($"unknown escape \\{arg[i]}");
                }
            }
            return sb.ToString();
        }

        /// <summary>The world's encoding, for tests and tools.</summary>
        public static string Encode(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\\e";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case ' ': sb.Append("\\s"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\u2028': sb.Append("\\u2028"); break;
                    case '\u2029': sb.Append("\\u2029"); break;
                    default:
                        if (c < 0x20 || (c >= 0x7F && c <= 0x9F)) sb.Append("\\x").Append(((int)c).ToString("X2"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        static char Hex(string s, int start, int digits)
        {
            if (start + digits > s.Length) throw new FormatException("short escape");
            int v = 0;
            for (int i = start; i < start + digits; i++)
            {
                int d = s[i] switch
                {
                    >= '0' and <= '9' => s[i] - '0',
                    >= 'A' and <= 'F' => s[i] - 'A' + 10,
                    >= 'a' and <= 'f' => s[i] - 'a' + 10,
                    _ => throw new FormatException("bad hex digit in escape"),
                };
                v = v * 16 + d;
            }
            return (char)v;
        }
    }
}
