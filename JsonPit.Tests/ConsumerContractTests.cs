using System;
using Newtonsoft.Json.Linq;
using OsLib;
using Xunit;

namespace JsonPit.Tests;

/// <summary>Single-host guarantees consumed by AIA. No propagation or expiry waits.</summary>
public class ConsumerContractTests
{
	private static RaiPath Directory() =>
		RAIkeepTestEnvironment.LocalPath(Guid.NewGuid().ToString("N"), "Activity").mkdir();

	private static Pit Seed()
	{
		var pit = new Pit(Directory(), readOnly: true, unflagged: true);
		pit.Add(new PitItem("A1")
		{
			["Who"] = new JObject { ["Owner"] = "O", ["Observer"] = "B" },
			["Steps"] = new JArray("old", "obsolete"),
			["Status"] = "Pending", ["UseCase"] = "Create"
		});
		return pit;
	}

	[Fact]
	public void G04_NestedDeltaAddsRoleAndRetainsBothSiblings()
	{
		using var pit = Seed();
		var delta = new PitItem("A1");
		delta.ExtendWith(new JObject { ["Who"] = new JObject { ["Auditor"] = "A" } });
		Assert.True(pit.Add(delta));
		var who = pit["A1"]["Who"];
		Assert.Equal("O", (string)who["Owner"]);
		Assert.Equal("B", (string)who["Observer"]);
		Assert.Equal("A", (string)who["Auditor"]);
		Assert.Single((JObject)pit.HistoricItems["A1"].History[0]["Who"]);
	}

	[Fact]
	public void G06_ArrayDeltaReplacesEveryPreviousEntry()
	{
		using var pit = Seed();
		var delta = new PitItem("A1");
		delta.ExtendWith(new JObject { ["Steps"] = new JArray("new") });
		Assert.True(pit.Add(delta));
		Assert.Equal("new", (string)Assert.Single((JArray)pit["A1"]["Steps"]));
	}

	[Fact]
	public void G07_SetAndDeleteAreSeparateRevisions()
	{
		using var pit = Seed();
		var item = pit["A1"];
		item.ExtendWith(new JObject { ["Status"] = "Doing" });
		item.DeletePropertyPath("UseCase");
		var history = pit.HistoricItems["A1"].History;
		Assert.Equal(3, history.Count);
		Assert.Equal("Doing", (string)history[1]["Status"]);
		Assert.Null(history[0]["Status"]);
		Assert.Null(history[1]["UseCase"]);
		Assert.Equal(JTokenType.Null, history[0]["UseCase"].Type);
		Assert.Equal("Doing", (string)pit["A1"]["Status"]);
		Assert.Null(pit["A1"]["UseCase"]);
	}

	private static void PeerWrite(Pit pit)
	{
		new TextFile(pit.JsonFile.FullName).WriteAllText(
			"""[[{"Id":"A1","Modified":"2025-01-01T00:00:00Z","Deleted":false,"Name":"Peer"}]]""");
		var written = DateTimeOffset.UtcNow.AddTicks(1);
		TicketFixture.WritePeerTicket(pit.MasterFlag(), new("Held", "Peer-app-123", written, written, "Peer"));
	}

#pragma warning disable RAI013 // Reload is the consumer operation under test.
	[Fact]
	public void G10_ReloadAdoptsPeerPayloadAndNextEditIsDurable()
	{
		var dir = Directory();
		new TextFile(dir, "Activity", "pit").WriteAllText("[]");
		using (var pit = new Pit(dir, readOnly: false))
		{
			PeerWrite(pit);
			Assert.True(pit.Reload());
			Assert.Equal("Peer", (string)pit["A1"]["Name"]);
			pit["A1"]["Status"] = "Doing";
			Assert.Equal(PitSaveOutcome.PublishedAsChanges, pit.SaveWithOutcome().Outcome);
		}
		using var reader = new Pit(dir);
		Assert.Equal("Peer", (string)reader["A1"]["Name"]);
		Assert.Equal("Doing", (string)reader["A1"]["Status"]);
	}

	[Fact]
	public void G11_ReloadAfterTicketLossPreservesUnsavedMutation()
	{
		var dir = Directory();
		new TextFile(dir, "Activity", "pit").WriteAllText("[]");
		using (var pit = new Pit(dir, readOnly: false))
		{
			Assert.True(TicketFixture.AttemptClaim(pit).Acquired);
			pit.Add(new PitItem("A1") { ["Status"] = "Unsaved" });
			Assert.True(pit.Invalid());
			Assert.Empty(dir.EnumerateFiles("*.json"));
			PeerWrite(pit);
			Assert.True(pit.Reload());
			Assert.Equal("Peer", (string)pit["A1"]["Name"]);
			Assert.Equal("Unsaved", (string)pit["A1"]["Status"]);
			Assert.Single(dir.EnumerateFiles("*.json"));
		}
		using var reader = new Pit(dir);
		Assert.Equal("Unsaved", (string)reader["A1"]["Status"]);
		Assert.Equal("Peer", (string)reader["A1"]["Name"]);
	}
#pragma warning restore RAI013
}
