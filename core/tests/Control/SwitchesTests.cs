using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Control;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using Xunit;

namespace AgentBridge.Core.Tests.Control
{
    /// <summary>The Agent and Plans switches (D-039, DESIGN.md §9.1): state, the file, and the 423 gate on every route.</summary>
    public class SwitchesTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "ab-switches-" + Guid.NewGuid().ToString("N"));

        public SwitchesTests() { Directory.CreateDirectory(dir); }

        public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

        private Switches Load()
        {
            string warning;
            var s = Switches.Load(dir, out warning);
            Assert.Null(warning);
            return s;
        }

        [Fact]
        public void FirstStartBothOn()
        {
            var s = Load();
            Assert.True(s.AgentOn);
            Assert.True(s.PlansOn);
        }

        [Fact]
        public void UnreadableFileBothOffWithAWarning()
        {
            File.WriteAllText(Path.Combine(dir, Switches.FileName), "{ not json");
            string warning;
            var s = Switches.Load(dir, out warning);
            Assert.False(s.AgentOn);
            Assert.False(s.PlansOn);
            Assert.Contains("both OFF", warning);
        }

        [Fact]
        public void PlansOnInTheFileWithAgentOffLoadsAsOff()
        {
            File.WriteAllText(Path.Combine(dir, Switches.FileName), "{\"agentOn\":false,\"plansOn\":true}");
            Assert.False(Load().PlansOn);
        }

        [Fact]
        public void PauseTurnsBothOffAndSurvivesARestart()
        {
            var s = Load();
            string by = null;
            s.OnPlansOff = who => { by = who; return 3; };
            Assert.Equal(3, s.PauseAgent("agent"));
            Assert.Equal("agent", by);
            Assert.False(s.AgentOn);
            Assert.False(s.PlansOn);
            var again = Load();
            Assert.False(again.AgentOn);
            Assert.False(again.PlansOn);
        }

        [Fact]
        public void ResumeLeavesPlansOffAndPlansNeedTheAgentOn()
        {
            var s = Load();
            s.PauseAgent("window");
            Assert.Throws<InvalidOperationException>(() => s.TurnPlansOn());
            Assert.False(s.PlansOn);
            s.ResumeAgent();
            Assert.True(s.AgentOn);
            Assert.False(s.PlansOn);
            s.TurnPlansOn();
            Assert.True(Load().PlansOn);
        }

        [Fact]
        public void TheHookRunsOnlyWhenPlansWereOn()
        {
            var s = Switches.InMemory();
            int calls = 0;
            s.OnPlansOff = who => { calls++; return 1; };
            Assert.Equal(1, s.TurnPlansOff("agent"));
            Assert.Equal(0, s.TurnPlansOff("agent"));
            Assert.Equal(0, s.PauseAgent("agent"));
            Assert.Equal(1, calls);
        }

        [Fact]
        public void PauseRouteAnswersAndRejectsABody()
        {
            var s = Switches.InMemory();
            var data = s.HandlePause(new HttpRequest { Body = "{}" });
            Assert.Equal("{\"switches\":{\"agent\":false,\"plans\":false,\"orders\":\"dry\",\"manage\":\"dry\"},\"disarmed\":0}", data.ToString());
            Assert.Throws<UnknownFieldException>(() => s.HandleDisarmAll(new HttpRequest { Body = "{\"plans\":true}" }));
            var ex = Assert.Throws<BridgeException>(() => s.HandleDisarmAll(new HttpRequest { Body = "[]" }));
            Assert.Equal(ErrorCode.InvalidArgument, ex.Error);
        }

        /// <summary>Walks the whole route table: while paused only status and the two "off" routes get past the gate.</summary>
        [Fact]
        public void WhilePausedEveryOtherRouteIs423()
        {
            var s = Switches.InMemory();
            var reached = new List<string>();
            var handlers = Routes.All.ToDictionary(r => r, r => (Func<HttpRequest, JsonValue>)(req => { reached.Add(r); return JsonValue.NewObject(); }));
            var router = Routes.Build(handlers, () => "t", null, () => s.AgentOn);
            s.PauseAgent("agent");
            foreach (var route in Routes.All)
            {
                int sp = route.IndexOf(' ');
                var req = new HttpRequest { Method = route.Substring(0, sp) };
                req.SetTarget(route.Substring(sp + 1).Replace("{", "x").Replace("}", ""));
                var resp = router.Handle(req);
                if (Routes.AnswerWhilePaused.Contains(route)) Assert.Equal(200, resp.Status);
                else
                {
                    Assert.True(resp.Status == 423, route + " answered " + resp.Status);
                    Assert.Contains("\"code\":\"AGENT_PAUSED\"", resp.Body);
                }
            }
            Assert.Equal(Routes.AnswerWhilePaused.OrderBy(r => r), reached.OrderBy(r => r));
            s.ResumeAgent();
            var charts = new HttpRequest { Method = "GET" };
            charts.SetTarget("/v1/charts");
            Assert.Equal(200, router.Handle(charts).Status);
        }

        [Fact]
        public void NoRouteCanSwitchAnythingOn()
        {
            Assert.Equal(new[] { "GET /v1/status", "POST /v1/agent/pause", "POST /v1/plans/disarm-all", "POST /v1/ultra/off" }, Routes.AnswerWhilePaused.ToArray());
            var bad = new[] { "POST /v1/agent/resume", "POST /v1/plans/enable", "POST /v1/agent/unpause" };
            Assert.Equal(bad, Routes.ForbiddenViolations(bad));
        }

        // ---- D-050: plan orders and management, dry by default, window only ----

        [Fact]
        public void OrdersAndManageAreDryByDefault()
        {
            var s = Load();
            Assert.False(s.OrdersSim);
            Assert.False(s.ManageSim);
            Assert.Equal("dry", s.ToJson().GetString("orders"));
            Assert.Equal("dry", s.ToJson().GetString("manage"));
        }

        [Fact]
        public void OrdersSimIsSavedAndReloaded()
        {
            var s = Load();
            s.SetOrdersSim(true);
            s.SetManageSim(true);
            var again = Load();
            Assert.True(again.OrdersSim);
            Assert.True(again.ManageSim);
            Assert.Equal("sim", again.ToJson().GetString("orders"));
        }

        [Fact]
        public void AnOldFileWithoutTheOrderKeysIsDry()
        {
            File.WriteAllText(Path.Combine(dir, Switches.FileName), "{ \"agentOn\": true, \"plansOn\": true }");
            var s = Load();
            Assert.True(s.PlansOn);
            Assert.False(s.OrdersSim);
            Assert.False(s.ManageSim);
        }

        [Fact]
        public void AnUnreadableFileIsDry()
        {
            File.WriteAllText(Path.Combine(dir, Switches.FileName), "{ not json");
            string warning;
            var s = Switches.Load(dir, out warning);
            Assert.NotNull(warning);
            Assert.False(s.OrdersSim);
            Assert.False(s.ManageSim);
        }    }
}
