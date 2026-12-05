using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;

namespace mRemoteNG.Connection.Protocol.VNC
{
    /// <summary>
    /// DIAGNOSTIC, CI test branch only. Never part of the PR.
    ///
    /// VncSharp swallows every exception, so the one that desyncs the RFB stream is
    /// invisible. This writes each first-chance exception thrown with a VncSharp frame
    /// on the stack to vnc-exceptions.log next to the executable: time, thread, type,
    /// message, inner exception and the VncSharp frames.
    /// </summary>
    internal static class VncExceptionTrace
    {
        private const int MaxLinesPerMinute = 300;
        private static readonly object Gate = new();
        private static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "vnc-exceptions.log");
        private static int _installed;
        private static DateTime _windowStart = DateTime.UtcNow;
        private static int _windowCount;
        private static bool _suppressedNoticeWritten;

        [ThreadStatic] private static bool _inHandler;

        public static void Install()
        {
            if (Interlocked.Exchange(ref _installed, 1) == 1) return;
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
            Write($"{Stamp()} trace installed, pid {Environment.ProcessId}");
        }

        private static void OnFirstChance(object sender, FirstChanceExceptionEventArgs e)
        {
            if (_inHandler) return;
            _inHandler = true;
            try
            {
                string frames = VncSharpFrames(e.Exception);
                if (frames == null) return;

                Exception ex = e.Exception;
                var line = new StringBuilder();
                line.Append(Stamp()).Append(" T").Append(Environment.CurrentManagedThreadId).Append(' ')
                    .Append(ex.GetType().FullName).Append(" \"").Append(OneLine(ex.Message)).Append('"');
                if (ex.InnerException != null)
                    line.Append(" inner=").Append(ex.InnerException.GetType().FullName)
                        .Append(" \"").Append(OneLine(ex.InnerException.Message)).Append('"');
                line.Append(" at ").Append(frames);
                Write(line.ToString());
            }
            catch
            {
                // A diagnostic must never take the application down.
            }
            finally
            {
                _inHandler = false;
            }
        }

        /// <summary>VncSharp frames on the current stack, innermost first, or null if none.</summary>
        private static string VncSharpFrames(Exception ex)
        {
            var sb = new StringBuilder();
            int found = 0;

            // The throwing method, when the runtime has it.
            Type thrower = ex.TargetSite?.DeclaringType;
            if (IsVncSharp(thrower))
            {
                sb.Append(thrower.Name).Append('.').Append(ex.TargetSite.Name);
                found++;
            }

            foreach (StackFrame frame in new StackTrace(1, false).GetFrames())
            {
                System.Reflection.MethodBase method = frame.GetMethod();
                Type t = method?.DeclaringType;
                if (!IsVncSharp(t)) continue;
                if (found == 1 && method == ex.TargetSite) continue; // throw site already listed
                if (found > 0) sb.Append(" < ");
                sb.Append(t.Name).Append('.').Append(frame.GetMethod().Name);
                if (++found >= 6) break;
            }
            return found > 0 ? sb.ToString() : null;
        }

        private static bool IsVncSharp(Type t) =>
            t?.Namespace != null && t.Namespace.StartsWith("VncSharp", StringComparison.Ordinal);

        private static void Write(string line)
        {
            lock (Gate)
            {
                DateTime now = DateTime.UtcNow;
                if (now - _windowStart >= TimeSpan.FromMinutes(1))
                {
                    _windowStart = now;
                    _windowCount = 0;
                    _suppressedNoticeWritten = false;
                }
                if (++_windowCount > MaxLinesPerMinute)
                {
                    if (_suppressedNoticeWritten) return;
                    _suppressedNoticeWritten = true;
                    line = $"{Stamp()} rate limit reached, suppressing until the next minute";
                }
                File.AppendAllText(LogPath, line + Environment.NewLine);
            }
        }

        private static string Stamp() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");

        private static string OneLine(string s) =>
            s == null ? "" : s.Replace("\r", " ").Replace("\n", " ");
    }
}
