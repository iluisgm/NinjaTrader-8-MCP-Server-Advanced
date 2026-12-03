using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using NinjaTrader.NinjaScript.AddOns.AgentBridge;

namespace AgentBridge.Preflight
{
    internal sealed class ProbeError : Exception
    {
        public readonly string Code;
        public ProbeError(string code) { Code = code; }
    }

    internal sealed class OwnedIdentity : IDisposable
    {
        public readonly Process Process;
        public readonly int Pid;
        public readonly DateTime StartedUtc;
        // Pin the process handle before doing anything that might outlive a PID reuse.
        public readonly IntPtr Handle;
        private bool owned;
        public void ConfirmOwnership() { owned = true; }
        public OwnedIdentity(Process process, bool owned = true)
        {
            Process = process; Handle = process.Handle; Pid = process.Id; StartedUtc = process.StartTime.ToUniversalTime(); this.owned = owned;
        }
        public bool Alive { get { return !Process.HasExited; } }
        public bool Wait(int milliseconds) { return Process.WaitForExit(Math.Max(0, milliseconds)); }
        public void Dispose()
        {
            try
            {
                if (owned && Alive && Process.Id == Pid && Process.StartTime.ToUniversalTime() == StartedUtc)
                {
                    if (!Native.TerminateProcess(Handle, 1)) throw new ProbeError("OWNED_CLEANUP_FAILED");
                    if (!Wait(2000)) throw new ProbeError("OWNED_CLEANUP_TIMEOUT");
                }
            }
            finally { Process.Dispose(); }
        }
    }

    internal static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetHandleInformation(IntPtr handle, out uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool TerminateProcess(IntPtr handle, uint code);
        internal static uint Flags(Socket socket)
        {
            uint flags; if (!GetHandleInformation(socket.Handle, out flags)) throw new ProbeError("HANDLE_QUERY_FAILED");
            return flags;
        }
    }

    internal sealed class Child : IDisposable
    {
        private readonly ConcurrentQueue<string> lines = new ConcurrentQueue<string>();
        private readonly AutoResetEvent changed = new AutoResetEvent(false);
        private int characters;
        public readonly OwnedIdentity Identity;
        public Child(string node, string directory)
        {
            var script = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "probe-child.cjs");
            var start = new ProcessStartInfo(node, Quote(script)) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = directory };
            start.EnvironmentVariables["NT8BRIDGE_DIR"] = directory;
            foreach (var key in new[] { "NODE_OPTIONS", "NT8_TELEGRAM_TOKEN", "NT8_TELEGRAM_API_BASE" }) start.EnvironmentVariables.Remove(key);
            var process = new Process { StartInfo = start };
            process.OutputDataReceived += (sender, e) =>
            {
                if (e.Data != null && Interlocked.Add(ref characters, e.Data.Length) <= 8192) lines.Enqueue(e.Data);
                changed.Set();
            };
            // Drain stderr without exposing messages, arguments, environment or private paths.
            process.ErrorDataReceived += (sender, e) => { if (e.Data != null) Interlocked.Add(ref characters, e.Data.Length); };
            process.Start(); Identity = new OwnedIdentity(process);
            try
            {
                process.StandardInput.AutoFlush = true; process.BeginOutputReadLine(); process.BeginErrorReadLine();
                var ready = Read("ready");
                int major;
                if (ready.GetInt("pid") != Identity.Pid || !int.TryParse(ready.GetString("node").Split('.')[0], out major) || major < 20)
                    throw new ProbeError("NODE_20_REQUIRED");
            }
            catch { Identity.Dispose(); throw; }
        }
        private static string Quote(string text)
        {
            if (text.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0) throw new ProbeError("INVALID_PROGRAM_PATH");
            return "\"" + text + "\"";
        }
        public void RequireAlive() { if (!Identity.Alive) throw new ProbeError("CHILD_EXITED_EARLY"); }
        public void Send(string line)
        {
            var write = Task.Run(() => Identity.Process.StandardInput.WriteLine(line));
            if (!write.Wait(500)) throw new ProbeError("INPUT_TIMEOUT");
        }
        public JsonValue Read(string expected)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 3000)
            {
                if (Volatile.Read(ref characters) > 8192) throw new ProbeError("OUTPUT_LIMIT");
                string line;
                if (lines.TryDequeue(out line))
                {
                    var value = BridgeJson.Parse(line);
                    if (value.GetString("event") != expected) throw new ProbeError("CHILD_PROTOCOL_FAILED");
                    return value;
                }
                RequireAlive(); changed.WaitOne(25);
            }
            throw new ProbeError("CHILD_TIMEOUT");
        }
        public void Stop()
        {
            if (Identity.Alive) { Send("stop"); if (!Identity.Wait(1200)) throw new ProbeError("CHILD_STOP_TIMEOUT"); }
        }
        public void Dispose()
        {
            try { if (Identity.Alive) { try { Stop(); } catch { /* Own pinned process is terminated below. */ } } }
            finally { Identity.Dispose(); }
            // Event handlers may still be draining, so do not dispose their signal prematurely.
        }
    }

    internal static class Program
    {
        private static string node, directory;
        private static readonly string[] SocketCases = { "P-PRE1 listener", "P-PRE1 accepted connection", "P-PRE1 positive control" };
        private static string Detail;
        private static int Main(string[] args)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || Environment.Version.Major != 4 || args.Length != 1 || !Path.IsPathRooted(args[0]) || !File.Exists(args[0]))
            { Console.WriteLine("C2: NOT_RUN (requires Windows net48 and an absolute native Node executable)"); return 2; }
            node = args[0]; directory = Path.Combine(Path.GetTempPath(), "nt8-preflight-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
            Console.WriteLine("Runtime: .NET Framework CLR " + Environment.Version + "; x64=" + Environment.Is64BitProcess);
            try
            {
                var pass = Run(SocketCases[0], () => Listener(false));
                pass = Run(SocketCases[1], Accepted) && pass;
                pass = Run(SocketCases[2], () => Listener(true)) && pass;
                if (!pass) { Console.WriteLine("P-PRE2 Job Object: NOT_RUN (P-PRE1 gate failed; no production fix attempted)"); return 1; }
                return Run("P-PRE2 Job Object", Job) ? 0 : 1;
            }
            finally
            {
                // This directory is generated here and receives no external path input or files.
                if (Directory.GetFiles(directory).Length == 0 && Directory.GetDirectories(directory).Length == 0) Directory.Delete(directory);
            }
        }
        private static bool Run(string name, Func<bool> test)
        {
            var clock = Stopwatch.StartNew(); Detail = null;
            try
            {
                var passed = test();
                Console.WriteLine(name + ": " + (passed ? "PASS" : "FAIL") + " (" + clock.ElapsedMilliseconds + " ms" + (Detail == null ? "" : "; " + Detail) + ")");
                return passed;
            }
            catch (Exception error)
            {
                var known = error as ProbeError;
                Console.WriteLine(name + ": FAIL (" + clock.ElapsedMilliseconds + " ms; " + (known == null ? "HARNESS_ERROR" : known.Code) + ")");
                return false;
            }
        }
        private static T Inspect<T>(LoopbackHttpServer server, string name)
        {
            // Test-only observation of the actual core socket; never changes production sources.
            var field = typeof(LoopbackHttpServer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new ProbeError("CORE_LAYOUT_CHANGED");
            return (T)field.GetValue(server);
        }
        private static bool CanBind(int port)
        {
            var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            try { listener.Start(); return true; }
            catch (SocketException error)
            {
                if (error.SocketErrorCode != SocketError.AddressAlreadyInUse && error.SocketErrorCode != SocketError.AccessDenied) throw;
                return false;
            }
            finally { listener.Stop(); }
        }
        private static bool Listener(bool control)
        {
            using (var server = new LoopbackHttpServer(0, "preflight-fixture-only", req => new HttpResponse(200, "{}")))
            {
                server.Start(); var port = server.BoundPort;
                var socket = Inspect<TcpListener>(server, "_listener").Server;
                var before = Native.Flags(socket);
                if (control && !Native.SetHandleInformation(socket.Handle, 1, 1)) throw new ProbeError("CONTROL_FLAG_FAILED");
                var inherited = (Native.Flags(socket) & 1) != 0;
                using (var child = new Child(node, directory))
                {
                    child.RequireAlive(); server.Stop();
                    var canBind = CanBind(port); child.RequireAlive();
                    child.Stop();
                    if (!CanBind(port)) throw new ProbeError("PORT_NOT_RELEASED_AFTER_CHILD");
                    Detail = "inherit-flag=" + ((before & 1) != 0 ? "set" : "clear") + (control ? "; forced=" + inherited + "; expected bind rejection=" + !canBind : "; rebind=" + canBind);
                    return control ? inherited && !canBind : canBind;
                }
            }
        }
        private static bool Accepted()
        {
            using (var entered = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            using (var server = new LoopbackHttpServer(0, "preflight-fixture-only", req =>
            {
                entered.Set(); release.Wait(15000); return new HttpResponse(200, "{}");
            }))
            using (var client = new TcpClient())
            {
                try
                {
                    server.Start();
                    if (!client.ConnectAsync(IPAddress.Loopback, server.BoundPort).Wait(3000)) throw new ProbeError("CONNECT_TIMEOUT");
                    var stream = client.GetStream(); stream.ReadTimeout = 1500; stream.WriteTimeout = 1000;
                    var request = Encoding.ASCII.GetBytes("GET /preflight HTTP/1.1\r\nHost: 127.0.0.1:" + server.BoundPort + "\r\nAuthorization: Bearer preflight-fixture-only\r\n\r\n");
                    stream.Write(request, 0, request.Length);
                    if (!entered.Wait(3000)) throw new ProbeError("ACCEPT_TIMEOUT");
                    var accepted = Inspect<ConcurrentDictionary<TcpClient, byte>>(server, "_open").Keys.Single();
                    var flags = Native.Flags(accepted.Client);
                    using (var child = new Child(node, directory))
                    {
                        child.RequireAlive(); accepted.Close();
                        bool closed;
                        try { closed = stream.ReadByte() == -1; }
                        catch (IOException error)
                        {
                            var socket = error.InnerException as SocketException;
                            if (socket == null || (socket.SocketErrorCode != SocketError.ConnectionReset && socket.SocketErrorCode != SocketError.TimedOut)) throw;
                            closed = socket.SocketErrorCode == SocketError.ConnectionReset;
                        }
                        child.RequireAlive(); Detail = "inherit-flag=" + ((flags & 1) != 0 ? "set" : "clear") + "; peer closed=" + closed;
                        return closed;
                    }
                }
                finally { release.Set(); }
            }
        }
        private static bool Job()
        {
            using (var child = new Child(node, directory))
            using (var job = new JobObject(child.Identity.Process))
            {
                if (!job.Assigned) { Detail = "ASSIGNMENT_UNAVAILABLE (containment unverified)"; return false; }
                child.Send("spawn"); var reply = child.Read("grandchild");
                using (var grandchild = new OwnedIdentity(Process.GetProcessById(reply.GetInt("pid")), false))
                {
                    if (grandchild.StartedUtc < child.Identity.StartedUtc || !grandchild.Alive) throw new ProbeError("GRANDCHILD_IDENTITY_FAILED");
                    child.Send("confirm");
                    if (child.Read("confirmed").GetInt("pid") != grandchild.Pid) throw new ProbeError("GRANDCHILD_CHANNEL_FAILED");
                    child.RequireAlive(); if (!grandchild.Alive) throw new ProbeError("GRANDCHILD_EXITED_EARLY");
                    grandchild.ConfirmOwnership(); // Only after the owned private pipe confirms this live identity.
                    var clock = Stopwatch.StartNew(); job.Dispose();
                    var rootGone = child.Identity.Wait(2000);
                    var descendantGone = grandchild.Wait((int)Math.Max(0, 2000 - clock.ElapsedMilliseconds));
                    Detail = "assigned; parent exited=" + rootGone + "; grandchild exited=" + descendantGone;
                    return rootGone && descendantGone && clock.ElapsedMilliseconds <= 2000;
                }
            }
        }
    }
}
