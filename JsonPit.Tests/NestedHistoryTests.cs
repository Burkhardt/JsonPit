using System;
using System.Linq;
using OsLib;
using Xunit;

namespace JsonPit.Tests;

public sealed class NestedHistoryTests
{
	private const string First = """{"Id":"A","Modified":"2026-12-11T10:00:00Z","Name":"first","Old":1}""";
	private const string Other = """{"Id":"B","Modified":"2026-12-11T10:00:01Z","Name":"other"}""";
	private const string Last = """{"Id":"A","Modified":"2026-12-11T10:00:02Z","Name":"last","Old":null}""";

	[Theory]
	[InlineData("[[" + First + "],[" + Other + "],[" + Last + "]]")]
	[InlineData("[[" + Last + "," + Other + "," + First + "]]")]
	[InlineData("[[" + Last + "]," + Other + ",[" + First + "," + Last + "]]")]
	public void CanonicalGroups_ReplayEachFragmentById(string payload)
	{
		var directory = RAIkeepTestEnvironment.LocalPath(Guid.NewGuid().ToString("N"), "Revisions").mkdir();
		new TextFile(directory, "Revisions", "pit").WriteAllText(payload);
		using var pit = new Pit(directory);
		Assert.Equal(new[] { "last", "first" }, pit.HistoricItems["A"].History.Select(i => (string)i["Name"]));
		Assert.Equal("last", (string)pit["A"]["Name"]);
		Assert.Null(pit["A"]["Old"]);
		Assert.Equal("other", (string)pit["B"]["Name"]);
		Assert.Single(pit.HistoricItems["B"].History);
		Assert.Empty(directory.EnumerateFiles("*.flag"));
	}

	[Fact]
	public void InitialHistories_RepeatedKeysPreserveBothRevisions()
	{
		var directory = RAIkeepTestEnvironment.LocalPath(Guid.NewGuid().ToString("N"));
		var histories = new[] { First, Last }.Select(json => PitItems.Create("A").Push(new PitItem(PitJson.ParseObject(json))));
		using var pit = new Pit(directory, histories, autoload: false);
		Assert.Equal(new[] { "last", "first" }, pit.HistoricItems["A"].History.Select(i => (string)i["Name"]));
	}
}
