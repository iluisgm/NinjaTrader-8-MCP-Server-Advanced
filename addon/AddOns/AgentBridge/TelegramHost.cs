using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AgentBridge.Core.Json;
using AgentBridge.Core.Telegram;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    internal sealed class TelegramSnapshot
    {
        public bool Available, Enabled, Starting; public SupervisorState State; public string Reason, Directory;
        public int? ForeignPid; public TelegramStatus Status; public NotifierLocation Location;
        public DateTimeOffset? NextStart;
    }
    internal sealed class TelegramOperationException : Exception
    {
        public readonly string Code;
        public TelegramOperationException(string code) : base("Telegram operation unavailable.") { Code = code; }
    }

    /// <summary>Assembly-owned optional process. No routes, trading APIs or window ownership.</summary>
    internal static class TelegramHost
    {
        private static readonly object Gate = new object();
        private static readonly SemaphoreSlim Operations = new SemaphoreSlim(1, 1);
        private static readonly HashSet<Owned> Children = new HashSet<Owned>();
        private static readonly Queue<string> Diagnostics = new Queue<string>();
        private static BridgeHost owner;
        private static string directory, issue;
        private static WindowSettings settings = new WindowSettings();
        private static SupervisorPolicy policy = new SupervisorPolicy();
        private static NotifierLocation location;
        private static TelegramStatus status;
        private static Owned notifier;
        private static Timer watch;
        private static int epoch, ticking;
        private static bool machineBusy, jobWarning, initialized;
        private static int? foreignPid;

        private sealed class Owned
        {
            public Process Process; public JobObject Job; public DateTimeOffset Started;
            public readonly StringBuilder Output = new StringBuilder(); public readonly object BufferGate = new object();
            public readonly ManualResetEventSlim OutputEnded = new ManualResetEventSlim();
            public int Finished; public string[] Secrets; public Action<string> Line; public bool Managed;
        }
        private static void Fault(Exception ex)
        {
            lock (Gate) issue = "TELEGRAM_ERROR";
            try { BridgeLog.Error("Telegram: " + ex.GetType().Name + Where(ex)); } catch { }
        }
        /// <summary>First frame inside our own code as Type.Method; never a message, a path or a stack dump.</summary>
        private static string Where(Exception ex)
        {
            try
            {
                foreach (var frame in new StackTrace(ex, false).GetFrames() ?? new StackFrame[0])
                {
                    var method = frame.GetMethod(); var type = method == null ? null : method.DeclaringType; var ns = type == null ? null : type.Namespace;
                    if (ns != null && (ns.StartsWith("NinjaTrader.NinjaScript.AddOns.AgentBridge") || ns.StartsWith("AgentBridge.Core"))) return " in " + type.Name + "." + method.Name;
                }
            }
            catch { }
            return "";
        }
        /// <summary>Why an operation cannot run yet. Call under <see cref="Gate"/>.</summary>
        private static string NotReadyCode() { return owner == null ? "BRIDGE_NOT_RUNNING" : issue == null ? "TELEGRAM_STARTING" : "TELEGRAM_UNAVAILABLE"; }
        private static string Redact(string line, string[] secrets)
        {
            var safe = line ?? "";
            foreach (var secret in secrets ?? new string[0]) if (!string.IsNullOrEmpty(secret)) safe = safe.Replace(secret, "[REDACTED]").Replace(Uri.EscapeDataString(secret), "[REDACTED]");
            return Regex.Replace(safe, @"\b\d{6,}:[A-Za-z0-9:_-]{10,}", "[REDACTED]");
        }
        private static void Diagnostic(string line, string[] secrets)
        {
            var safe = Redact(line, secrets);
            if (safe.Length > 512) safe = safe.Substring(0, 512);
            lock (Gate) { Diagnostics.Enqueue(safe); while (Diagnostics.Count > 200) Diagnostics.Dequeue(); }
        }
        public static TelegramSnapshot Snapshot()
        {
            lock (Gate) return new TelegramSnapshot { Available = owner != null && initialized, Starting = owner != null && !initialized && issue == null, Enabled = settings.Enabled, Directory = directory,
                State = owner == null ? SupervisorState.Off : policy.State, Reason = issue ?? (policy.State == SupervisorState.NeedsAttention && status != null ? status.DisabledReason : null) ?? policy.Reason,
                Location = location, Status = status, NextStart = policy.NextStart, ForeignPid = policy.State == SupervisorState.Busy ? foreignPid : null };
        }
        private static int? ForeignPid()
        {
            try { var pid = BridgeJson.Parse(MetadataFile.Read(Path.Combine(directory, "telegram.lock"))).GetInt("pid"); return pid > 0 ? (int?)pid : null; }
            catch { return null; }
        }
        public static void StartIfEnabled(BridgeHost host)
        {
            try
            {
                int generation;
                lock (Gate) { if (owner != null) return; owner = host; initialized = false; directory = null; issue = null; location = null; status = null; generation = ++epoch; }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        // The same resolver BridgeHost.Start uses. Never the host's Dir property: it stays null until the bridge's own Task.Run reaches it.
                        var data = global::AgentBridge.Core.Config.DataDir.Resolve();
                        string warning; var loaded = WindowSettings.Load(data, out warning);
                        lock (Gate)
                        {
                            if (epoch != generation || owner != host) return;
                            directory = data; settings = loaded; initialized = true; policy = new SupervisorPolicy(); policy.Enable(loaded.Enabled, DateTimeOffset.UtcNow.AddSeconds(5));
                            issue = warning == null ? null : "SETTINGS_INVALID";
                            watch = new Timer(Tick, null, 5000, 2000);
                        }
                    }
                    catch (Exception ex) { Fault(ex); }
                });
            }
            catch (Exception ex) { Fault(ex); }
        }
        /// <summary>Signal and return. Dedicated background wait/kill cannot stall NinjaTrader's StopHost.</summary>
        public static void Stop()
        {
            try
            {
                Owned[] owned;
                lock (Gate) { ++epoch; owner = null; initialized = false; watch?.Dispose(); watch = null; policy.Enable(false, DateTimeOffset.UtcNow); owned = Children.ToArray(); notifier = null; }
                foreach (var child in owned) StopLater(child, 1000, false);
            }
            catch (Exception ex) { Fault(ex); }
        }
        private static void Tick(object ignored)
        {
            if (Interlocked.CompareExchange(ref ticking, 1, 0) != 0) return;
            if (!Operations.Wait(0)) { Interlocked.Exchange(ref ticking, 0); return; }
            try
            {
                int generation; Owned current; bool resolve, due;
                lock (Gate) { if (owner == null || machineBusy) return; generation = epoch; current = notifier; resolve = location == null; due = policy.Due(DateTimeOffset.UtcNow); }
                if (current != null)
                {
                    var read = ReadStatus(current); var foreign = ForeignPid();
                    lock (Gate)
                    {
                        if (generation != epoch || current != notifier) return;
                        if (read != null) status = read;
                        if (Exited(current))
                        {
                            var code = ExitCode(current); notifier = null; foreignPid = foreign; policy.Exited(code, DateTimeOffset.UtcNow); Finish(current);
                        }
                        else if (status != null && !status.Stale(DateTimeOffset.UtcNow)) { issue = null; if (status.Phase == "starting") policy.Started(); else policy.Observed(status.Phase != "running"); }
                        else if (DateTimeOffset.UtcNow - current.Started > TimeSpan.FromSeconds(15)) { policy.Observed(true); issue = "NOT_RESPONDING"; }
                    }
                    return;
                }
                if (resolve || due)
                {
                    var found = Locate(settings.Copy(), generation);
                    lock (Gate) { if (epoch != generation || owner == null) return; location = found; }
                }
                lock (Gate)
                {
                    if (epoch != generation || machineBusy || !policy.Due(DateTimeOffset.UtcNow)) return;
                    if (location == null || !location.Ready) { policy.CannotStart(location == null ? "NOTIFIER_MISSING" : location.Reason); return; }
                    policy.Started(); status = null; issue = null;
                }
                var started = Launch(location.NodePath, new[] { location.MainPath, "run", "--managed" }, generation, null);
                lock (Gate)
                {
                    if (epoch == generation && owner != null && settings.Enabled && !machineBusy) notifier = started;
                    else StopLater(started, 1000, false);
                }
            }
            catch (Exception ex)
            {
                Fault(ex); lock (Gate) if (owner != null && settings.Enabled && !machineBusy) policy.Exited(1, DateTimeOffset.UtcNow);
            }
            finally { Operations.Release(); Interlocked.Exchange(ref ticking, 0); }
        }
        private static TelegramStatus ReadStatus(Owned child)
        {
            try
            {
                var file = Path.Combine(directory, "telegram-status.json"); if (!File.Exists(file) || new FileInfo(file).Length > 65536) return null;
                var parsed = TelegramStatus.Parse(MetadataFile.Read(file));
                return parsed.Valid && parsed.Pid == child.Process.Id && parsed.StartedAt >= child.Started.AddSeconds(-2) ? parsed : null;
            }
            catch { return null; }
        }
        private static NotifierLocation Locate(WindowSettings candidate, int generation)
        {
            string data; lock (Gate) data = directory;
            return NotifierLocator.Locate(data, candidate, Environment.GetEnvironmentVariable("PATH"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), File.Exists, MetadataFile.Read,
                (node, args) => Probe(node, args, generation), global::AgentBridge.Core.BridgeInfo.BridgeVersion);
        }
        private static string Quote(string value)
        {
            if (value.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0) throw new FormatException("Invalid program argument.");
            return "\"" + value + "\"";
        }
        private static Owned Launch(string node, string[] args, int generation, Action<string> onLine, string[] secrets = null)
        {
            var start = new ProcessStartInfo(node, string.Join(" ", args.Select(Quote))) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            lock (Gate) { if (owner == null || epoch != generation) throw new OperationCanceledException(); start.EnvironmentVariables["NT8BRIDGE_DIR"] = directory; start.WorkingDirectory = directory; }
            foreach (var key in new[] { "NODE_OPTIONS", "NT8_TELEGRAM_TOKEN", "NT8_TELEGRAM_API_BASE" }) start.EnvironmentVariables.Remove(key);
            var child = new Owned { Process = new Process { StartInfo = start }, Started = DateTimeOffset.UtcNow, Secrets = secrets ?? new string[0], Line = onLine,
                Managed = args.Length == 3 && args[1] == "run" && args[2] == "--managed" };
            child.Process.OutputDataReceived += (sender, e) =>
            {
                if (e.Data == null) { child.OutputEnded.Set(); return; }
                try
                {
                    var safe = Redact(e.Data, child.Secrets);
                    lock (child.BufferGate) { if (child.Output.Length + safe.Length > 65536) { StopLater(child, 0, true); return; } child.Output.AppendLine(safe); }
                    child.Line?.Invoke(safe);
                }
                catch (Exception ex) { Fault(ex); StopLater(child, 0, true); }
            };
            child.Process.ErrorDataReceived += (sender, e) => { if (e.Data != null) Diagnostic(e.Data, child.Secrets); };
            try
            {
                child.Process.Start(); child.Job = new JobObject(child.Process);
                bool warn = false;
                lock (Gate)
                {
                    Children.Add(child);
                    if (!child.Job.Assigned && !jobWarning) { jobWarning = true; warn = true; }
                    if (epoch != generation || owner == null) { StopLater(child, 0, true); throw new OperationCanceledException(); }
                }
                if (warn) { Diagnostic("Job containment unavailable; relying on stdin shutdown.", null); try { BridgeLog.Info("Telegram process containment unavailable; stdin shutdown remains enabled."); } catch { } }
                child.Process.StandardInput.AutoFlush = true; child.Process.BeginOutputReadLine(); child.Process.BeginErrorReadLine();
                return child;
            }
            catch { Kill(child); throw; }
        }
        private static string Probe(string node, string[] args, int generation)
        {
            var child = Launch(node, args, generation, null);
            try
            {
                if (!child.Process.WaitForExit(4000)) throw new TimeoutException();
                child.OutputEnded.Wait(500);
                if (ExitCode(child) != 0) throw new InvalidOperationException("Program probe failed.");
                lock (child.BufferGate) return child.Output.ToString().Trim();
            }
            finally { Kill(child); }
        }
        private static bool Exited(Owned child) { try { return child.Process.HasExited; } catch { return true; } }
        private static int ExitCode(Owned child) { try { return child.Process.ExitCode; } catch { return 1; } }
        private static void Finish(Owned child)
        {
            if (Interlocked.Exchange(ref child.Finished, 1) != 0) return;
            child.Job?.Dispose(); lock (Gate) Children.Remove(child);
            try { child.Process.Dispose(); } catch { }
        }
        private static void Kill(Owned child)
        {
            child.Job?.Dispose(); try { if (!Exited(child)) child.Process.Kill(); } catch { }
            try { child.Process.WaitForExit(1500); } catch { } Finish(child);
        }
        private static void StopOwned(Owned child, int graceMs, bool quiet)
        {
            // Pipe writes can block on a hung child. Signal on a separate background thread so
            // the bounded wait/kill cannot be held behind that write (including machine requests).
            if (graceMs > 0) new Thread(() =>
            {
                try { child.Process.StandardInput.WriteLine(child.Managed ? quiet ? "stop quiet" : "stop" : "cancel"); child.Process.StandardInput.Close(); }
                catch { }
            }) { IsBackground = true, Name = "Telegram signal" }.Start();
            try { if (!Exited(child) && child.Process.WaitForExit(graceMs)) { Finish(child); return; } }
            catch { }
            Kill(child);
        }
        private static void StopLater(Owned child, int graceMs, bool quiet)
        {
            new Thread(() => StopOwned(child, graceMs, quiet)) { IsBackground = true, Name = "Telegram stop" }.Start();
        }
        private static void StopForOperation()
        {
            Owned current;
            lock (Gate) { machineBusy = true; policy.Enable(false, DateTimeOffset.UtcNow); current = notifier; notifier = null; }
            if (current != null) StopOwned(current, 8000, false);
        }
        public static Task SetEnabled(bool enabled)
        {
            return Task.Run(() =>
            {
                Operations.Wait();
                try
                {
                    WindowSettings next; string data; lock (Gate) { if (owner == null || !initialized) throw new TelegramOperationException(NotReadyCode()); next = settings.Copy(); data = directory; }
                    next.Enabled = enabled; next.Save(data);
                    if (!enabled) StopForOperation();
                    lock (Gate) { settings = next; machineBusy = false; status = null; issue = null; policy.Enable(enabled, DateTimeOffset.UtcNow); }
                    ActivityLog.Add("BRIDGE", enabled ? "You turned Telegram ON." : "You turned Telegram OFF.");
                    ThreadPool.QueueUserWorkItem(Tick);
                }
                catch (TelegramOperationException) { throw; }
                catch (Exception ex) { Fault(ex); throw new InvalidOperationException("Telegram setting could not be saved."); }
                finally { lock (Gate) machineBusy = false; Operations.Release(); }
            });
        }
        public static Task SetPaths(string node, string main)
        {
            return Task.Run(() =>
            {
                Operations.Wait(); bool restore = false; int generation = 0;
                try
                {
                    WindowSettings next; string data;
                    lock (Gate) { if (owner == null || !initialized) throw new TelegramOperationException(NotReadyCode()); next = settings.Copy(); restore = settings.Enabled; data = directory; generation = epoch; }
                    StopForOperation(); if (node != null) next.NodePath = node; if (main != null) next.NotifierPath = main;
                    var found = Locate(next, generation);
                    if (!found.Ready && !(main == null && node != null && found.NodeReady)) throw new InvalidOperationException("PROGRAM_VALIDATION_FAILED");
                    next.Save(data); lock (Gate) { settings = next; location = found; }
                    ActivityLog.Add("BRIDGE", "You changed Telegram program paths.");
                }
                catch (TelegramOperationException) { throw; }
                catch (Exception ex) { Fault(ex); throw new InvalidOperationException("Program validation failed. Choose Node 20+ and this build's Telegram main.js."); }
                finally { lock (Gate) { machineBusy = false; if (owner != null && epoch == generation) policy.Enable(restore, DateTimeOffset.UtcNow); } Operations.Release(); ThreadPool.QueueUserWorkItem(Tick); }
            });
        }

        public static Task<JsonValue> RunMachine(string command, JsonValue fields, Action<JsonValue> progress, CancellationToken cancellation)
        {
            return Task.Run(() =>
            {
                if (!new[] { "probe-token", "capture", "save", "config-get", "config-set", "doctor" }.Contains(command)) throw new TelegramOperationException("UNKNOWN_COMMAND");
                Operations.Wait(cancellation); bool restore = false, stopped = false, hadNotifier = false, restartRequested = false; int generation = 0; Owned child = null;
                try
                {
                    NotifierLocation found;
                    lock (Gate)
                    {
                        if (owner == null || !initialized) throw new TelegramOperationException(NotReadyCode());
                        generation = epoch; restore = settings.Enabled; found = location; hadNotifier = notifier != null;
                    }
                    // Atomic read-only config views do not restart the notifier every time the tab refreshes.
                    if (command != "config-get" && hadNotifier) { StopForOperation(); stopped = true; }
                    cancellation.ThrowIfCancellationRequested();
                    if (found == null || !found.Ready) { found = Locate(settings.Copy(), generation); lock (Gate) if (generation == epoch) location = found; }
                    if (!found.Ready) throw new TelegramOperationException(found.Reason ?? "NOTIFIER_MISSING");
                    MachineLine final = null; bool invalid = false; var resultGate = new object();
                    var secrets = fields.Has("token") ? new[] { fields.GetString("token") } : new string[0];
                    child = Launch(found.NodePath, new[] { found.MainPath, "machine", command }, generation, line =>
                    {
                        var parsed = MachineLine.Parse(line);
                        lock (resultGate)
                        {
                            if (!parsed.Valid || final != null) { invalid = true; return; }
                            if (parsed.Final) final = parsed;
                            else if (parsed.Data.Has("event") && parsed.Data.GetString("event") == "code") progress?.Invoke(parsed.Data);
                            else invalid = true;
                        }
                    }, secrets);
                    using (cancellation.Register(() => StopLater(child, 500, true)))
                    {
                        var request = MachineLine.Request(fields);
                        var deadline = DateTimeOffset.UtcNow.AddSeconds(command == "capture" ? 185 : 50);
                        // Cover the request write with the same deadline: a hung child may not
                        // drain stdin. Kill/close below releases the writer without blocking the UI.
                        new Thread(() =>
                        {
                            try { child.Process.StandardInput.WriteLine(request); }
                            catch { lock (resultGate) invalid = true; }
                        }) { IsBackground = true, Name = "Telegram request" }.Start();
                        while (!Exited(child))
                        {
                            cancellation.ThrowIfCancellationRequested();
                            lock (Gate) if (owner == null || generation != epoch) throw new OperationCanceledException();
                            lock (resultGate) if (invalid) throw new TelegramOperationException("PROTOCOL_FAILED");
                            if (DateTimeOffset.UtcNow >= deadline) throw new TelegramOperationException("TIMEOUT");
                            Thread.Sleep(50);
                        }
                        cancellation.ThrowIfCancellationRequested(); child.OutputEnded.Wait(500);
                        lock (resultGate)
                        {
                            if (ExitCode(child) != 0 || invalid || final == null) throw new TelegramOperationException("PROTOCOL_FAILED");
                            restartRequested = final.Ok && (command == "save" || command == "config-set");
                            if (command != "config-get") ActivityLog.Add("BRIDGE", final.Ok ? "You completed a Telegram window operation." : "A Telegram window operation was refused.");
                            return final.Data;
                        }
                    }
                }
                finally
                {
                    if (child != null) Kill(child);
                    lock (Gate) { if (stopped || restartRequested) { machineBusy = false; if (owner != null && generation == epoch) policy.Enable(restore, DateTimeOffset.UtcNow); } }
                    Operations.Release(); if (stopped || restartRequested) ThreadPool.QueueUserWorkItem(Tick);
                }
            });
        }
    }
}
