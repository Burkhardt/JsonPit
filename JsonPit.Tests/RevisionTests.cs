using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using OsLib;
using Xunit;

namespace JsonPit.Tests;

public class RevisionTests
{
	[Fact]
	public void CrossEngineIdentity()
	{
		var path = new RaiPath(AppContext.BaseDirectory);
		var vectors = PitJson.ParseArray(new TextFile(path, "cr101-identity", "json").ReadAllText());
		foreach (var vector in vectors)
		{
			var item = new PitItem((JObject)vector["Fragment"]);
			Assert.Equal((string)vector["Bytes"], Revisions.RevisionBytes(item));
			Assert.Equal((string)vector["RevisionId"], Revisions.RevisionId(item));
		}
		Assert.Equal(3, vectors.Select(v => (string)v["RevisionId"]).Distinct().Count());
	}

	private static PitItem Row(int ticks, string payload) =>
		new(PitJson.ParseObject("{\"Id\":\"V\",\"Modified\":\"2026-01-01T00:00:00." + ticks.ToString("D7") + "Z\"," + payload + "}"));

	private static PitItem Decision(int ticks, int index, string target, string action) => new(new JObject
	{
		["Id"] = "V", ["Modified"] = Row(ticks, "\"Value\":1").Modified,
		[Revisions.Marker] = new JObject
		{
			["Format"] = Revisions.Format, ["RevisionId"] = target, ["Action"] = action,
			["DecisionId"] = "d1-" + index.ToString("x32"), ["Reason"] = "review", ["Actor"] = "Host-test-1"
		}
	});

	[Fact]
	public void DeliveryAndExactTickTiePreserveDeletionHistory()
	{
		var first = Row(1, "\"Old\":42");
		var deletion = Row(2, "\"Deleted\":true");
		var recreation = Row(3, "\"New\":7");
		var target = Revisions.RevisionId(deletion);
		var decisions = new[] { Decision(4, 1, target, "Revoke"), Decision(4, 2, target, "Reinstate") };
		foreach (var order in new[] { decisions, decisions.Reverse().ToArray() })
		{
			var history = new PitItems("V", order, 0);
			Assert.Null(history.ProjectState());
			foreach (var item in new[] { recreation, deletion, first, deletion }) history = history.Push(item);
			Assert.Equal(5, history.Count);
			Assert.Equal(42, (int)history.ProjectState()["Old"]);
			Assert.True(history.ProjectState(deletion.Modified, true).Deleted);
			Assert.Null(history.Push(Decision(5, 3, target, "Reinstate")).ProjectState()["Old"]);
		}
	}

	[Fact]
	public void PreviewIsDetachedAndRespectsCutoff()
	{
		var directory = RAIkeepTestEnvironment.LocalPath(Guid.NewGuid().ToString("N"), "Driver").mkdir();
		var first = Row(1, "\"BestLapTime\":81430");
		var second = Row(2, "\"BestLapTime\":80410");
		var target = Revisions.RevisionId(second);
		var file = new TextFile(directory, "Driver", "pit");
		file.WriteAllText(new JArray { new JArray(first, second) }.ToString());
		var before = file.ReadAllText();
		using var pit = new Pit(directory, readOnly: true, unflagged: true);
		var live = pit["V"];
		Assert.Equal(81430, (int)pit.GetWithout("V", [target, target], second.Modified)["BestLapTime"]);
		Assert.Null(pit.GetWithout("V", [target, Revisions.RevisionId(first)]));
		Assert.Throws<ArgumentException>(() => pit.GetWithout("V", [target], first.Modified));
		Assert.Throws<ArgumentException>(() => pit.GetWithout("other", [target]));
		Assert.Throws<ArgumentException>(() => pit.GetWithout("V", ["short"]));
		Assert.Same(live, pit["V"]);
		Assert.Equal(80410, (int)live["BestLapTime"]);
		Assert.False(pit.Invalid());
		Assert.Single(directory.EnumerateFiles("*"));
		Assert.Equal(before, file.ReadAllText());
	}

	[Fact]
	public void DecisionsSurviveReopenAndPreserveBusinessTime()
	{
		var directory = RAIkeepTestEnvironment.LocalPath(Guid.NewGuid().ToString("N"), "Driver").mkdir();
		var first = Row(1, "\"Value\":1");
		var second = Row(2, "\"Value\":2");
		var target = Revisions.RevisionId(second);
		var model = new JObject { ["Format"] = Revisions.Format, ["Histories"] = new JArray { new JArray(first, second) } };
		new TextFile(directory, "Driver", "pit").WriteAllText(model.ToString());
		using (var pit = new Pit(directory, readOnly: false))
		{
			Assert.Throws<ArgumentException>(() => pit.Revoke("V", target, " "));
			Assert.Equal("Revoked", (string)pit.Revoke("V", target, "Track limits")["Status"]);
			Assert.Equal("Unchanged", (string)pit.Revoke("V", target, "Again")["Outcome"]);
			Assert.Equal(first.Modified, pit["V"].Modified);
			Assert.Throws<ArgumentException>(() => pit.Reinstate("V", "d1-" + new string('0', 32), "invalid"));
			Assert.Equal("Active", (string)pit.Reinstate("V", target, "Appeal")["Status"]);
		}
		using var reader = new Pit(directory, readOnly: true, unflagged: true);
		var history = reader.HistoricItems["V"];
		Assert.Equal(new[] { 1, 2, 1, 2 }, history.History.Reverse().Select(r => (int)reader.GetAt("V", r.Modified)["Value"]));
		Assert.Equal(second.Modified, reader["V"].Modified);
		Assert.Equal(new[] { "Appeal", "Track limits" }, Revisions.Audit(history)["Decisions"].Select(r => (string)r["Reason"]));
	}
}
