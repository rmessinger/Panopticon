using System.IO;
using Panopticon.Network;
using Xunit;

namespace Panopticon.Tests.Network;

public class SkirmishSlotTests
{
    [Fact]
    public void DefaultTeam_IsNoTeamSentinel()
    {
        // -1 is the "no team" sentinel that PlayerManager.OnNewGame checks for. A freshly created
        // slot that nobody has assigned a team to must default to it, so that two unedited AI
        // opponents are wired as enemies rather than allies.
        var slot = new SkirmishSlot(0);

        Assert.Equal(-1, slot.Team);
    }

    [Fact]
    public void Persist_DefaultSlot_EmitsZeroStateWordAndKeepsOpen()
    {
        // The state is a byte-backed enum persisted as a UInt32. The three bytes above the
        // state must be zero on every run, not stack residue from the enum read.
        for (var i = 0; i < 64; i++)
        {
            var slot = new SkirmishSlot(0);

            using var stream = new MemoryStream();
            using (var writer = new StateWriter(stream, SageGame.CncGenerals))
            {
                StackResidue.Fill();
                slot.Persist(writer);
            }

            var bytes = stream.ToArray();
            Assert.Equal(new byte[] { 0, 0, 0, 0 }, bytes[..4]);
            Assert.Equal(SkirmishSlotState.Open, slot.State);
        }
    }
}
