using System;
using System.Linq;
using AgentBridge.Core.Plans;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>D-044: the window's Archive, Archive all ended and Clear archive.</summary>
    public class ArchiveTests
    {
        private DateTimeOffset now = new DateTimeOffset(2026, 9, 25, 9, 40, 0, TimeSpan.FromHours(-4));

        private PlanStore Store(out Plan draft, out Plan armed, out Plan ended)
        {
            var s = new PlanStore(null, () => now);
            draft = s.CreateDraft(EvalFixture.Draft("{'close':'above','level':20000}"));
            var a = s.CreateDraft(EvalFixture.Draft("{'close':'above','level':20000}"));
            armed = s.Arm(a.PlanId, a.Revision, a.Hash, now, p => null).Plan;
            var e = s.CreateDraft(EvalFixture.Draft("{'close':'above','level':20000}"));
            s.Arm(e.PlanId, e.Revision, e.Hash, now, p => null);
            ended = s.Disarm(e.PlanId);
            return s;
        }

        [Fact]
        public void OnlyEndedPlansAreArchivedAndClearDeletesOnlyThem()
        {
            Plan draft, armed, ended;
            var s = Store(out draft, out armed, out ended);
            var done = s.Archive(new[] { draft.PlanId, armed.PlanId, ended.PlanId, "p_9999" }, now);
            Assert.Equal(new[] { ended.PlanId }, done.Select(p => p.PlanId).ToArray());
            Assert.Equal(now, s.Find(ended.PlanId).ArchivedAt);
            Assert.Null(s.Find(draft.PlanId).ArchivedAt);
            Assert.Empty(s.Archive(new[] { ended.PlanId }, now));   // already archived
            Assert.Equal(1, s.ClearArchive());
            Assert.Null(s.Find(ended.PlanId));
            Assert.NotNull(s.Find(draft.PlanId));
            Assert.NotNull(s.Find(armed.PlanId));
        }

        [Fact]
        public void ArchiveAllEndedAndTheFlagSurvivesSaveAndLoad()
        {
            Plan draft, armed, ended;
            var s = Store(out draft, out armed, out ended);
            Assert.DoesNotContain("archivedAt", s.ToJson());   // not written until a plan is archived (older bridges still read the file)
            Assert.Single(s.ArchiveAllEnded(now));
            var back = PlanStore.Parse(s.ToJson(), null, () => now);
            Assert.Equal(now, back.Find(ended.PlanId).ArchivedAt);
            Assert.Null(back.Find(armed.PlanId).ArchivedAt);
            Assert.DoesNotContain("archived", back.Find(ended.PlanId).ToJson(null).ToString());   // never on the wire
        }
    }
}
