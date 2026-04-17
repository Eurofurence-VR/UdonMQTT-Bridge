using System.IO;
using System.Text;

namespace UdonMQTT_Bridge.Services
{
    /// <summary>
    /// Replaces Console.Out/Error with an intercepting writer that:
    /// 1. Forwards all output to the original console.
    /// 2. Writes timestamped lines to a log file.
    /// 3. Fires <see cref="LineWritten"/> for each complete line so the GUI can display it.
    /// </summary>
    public sealed class GuiConsoleCopy : IDisposable
    {
        private readonly TextWriter _originalOut;
        private readonly StreamWriter? _fileWriter;

        /// <summary>Fired (from any thread) for every line written to the console.</summary>
        public event Action<string>? LineWritten;

        public GuiConsoleCopy(string? logFilePath = null)
        {
            _originalOut = Console.Out;

            StreamWriter? fw = null;
            if (logFilePath != null)
            {
                try
                {
                    fw = new StreamWriter(File.Create(logFilePath), Encoding.UTF8) { AutoFlush = true };
                }
                catch { /* if log file can't be created just skip it */ }
            }
            _fileWriter = fw;

            var writer = new InterceptingWriter(_originalOut, fw, line => LineWritten?.Invoke(line));
            Console.SetOut(writer);
            Console.SetError(writer);
        }

        public void Dispose()
        {
            Console.SetOut(_originalOut);
            Console.SetError(_originalOut);
            _fileWriter?.Flush();
            _fileWriter?.Dispose();
        }

        // ── Inner writer ──────────────────────────────────────────────────────
        private sealed class InterceptingWriter : TextWriter
        {
            private readonly TextWriter _console;
            private readonly TextWriter? _file;
            private readonly Action<string> _onLine;
            private readonly StringBuilder _lineBuffer = new();

            public override Encoding Encoding => _console.Encoding;

            public InterceptingWriter(TextWriter console, TextWriter? file, Action<string> onLine)
            {
                _console = console;
                _file = file;
                _onLine = onLine;
            }

            // TextWriter routes single-arg WriteLine calls through here
            public override void WriteLine(string? value)
            {
                string ts = DateTime.Now.ToString("HH:mm:ss");
                string line = $"[{ts}] {value ?? ""}";
                _console.WriteLine(line);
                _file?.WriteLine(line);
                _onLine(line);
            }

            // Catch char-by-char writes (e.g. from Debug.Write)
            public override void Write(char value)
            {
                if (value == '\n')
                {
                    string buffered = _lineBuffer.ToString().TrimEnd('\r');
                    _lineBuffer.Clear();
                    if (buffered.Length > 0)
                        WriteLine(buffered);
                }
                else
                {
                    _lineBuffer.Append(value);
                    _console.Write(value);
                    _file?.Write(value);
                }
            }

            public override void Flush()
            {
                _console.Flush();
                _file?.Flush();
            }
        }
    }
}
