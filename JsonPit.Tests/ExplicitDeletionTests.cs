using System;
using Newtonsoft.Json.Linq;
using OsLib;
using Xunit;

namespace JsonPit.Tests;

public sealed class ExplicitDeletionTests : IDisposable
{
	private readonly RaiPath root = RAIkeepTestEnvironment.LocalPath(Guid.NewGuid().ToString("N"), "School").mkdir();
	private readonly JObject data = PitJson.ParseObject(new TextFile(new RaiPath(AppContext.BaseDirectory), "cr124", "json").ReadAllText());
	private Pit Open() => new Pit(root, readOnly: false, unflagged: true);
	public void Dispose() => root.rmdir(depth: 8, deleteFiles: true);

	[Fact]
	public void ExplicitDeletionPreservesSchoolAndHistoricalName()
	{
		using var pit = Open();
		pit.Add(new PitItem("Other", data["school"][1].ToString()));
		pit["Other"].DeleteProperty("SchoolName");
		Assert.Equal("CMS", (string)pit["Other"]["School"]);
		Assert.Null(pit["Other"]["SchoolName"]);
		Assert.Equal("Correia Middle School", (string)pit.HistoricItems["Other"].History[1]["SchoolName"]);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	public void SchoolIntroductionAndUpdate(int index)
	{
		using (var pit = Open())
		{
			var item = new PitItem("S");
			item.ExtendWith((JObject)data["school"][index]);
			pit.Add(item);
			pit.Save();
			var before = item.DeepClone();
			Assert.Throws<NullPropertyException>(() => item.ExtendWith(new JArray(new JObject { ["New"] = true }, JValue.CreateNull())));
			Assert.Throws<NullPropertyException>(() => item.Merge((JObject)data["invalid"]));
			var invalid = (JObject)data["invalid"].DeepClone();
			invalid["Id"] = "S";
			var batch = new JArray(new JObject { ["Id"] = "first" }, invalid);
			Assert.Throws<NullPropertyException>(() => pit.AddItems(batch.ToString()));
			Assert.Null(pit.Get("first"));
			Assert.True(JToken.DeepEquals(before, item));
			Assert.Single(pit.HistoricItems["S"].History);
			pit.Save();
		}
		using var reopened = Open();
		var s = reopened["S"];
		Assert.Equal((string)data["school"][index]["School"], (string)s["School"]);
		s.ExtendWith((JObject)data["valid"]);
		Assert.Equal("PLHS", (string)s["School"]);
		Assert.Equal("Correia Middle School", (string)s["SchoolName"]);
		s.ExtendWith((JObject)data["pair"]);
		Assert.Equal("Point Loma High School", (string)s["SchoolName"]);
		s.DeleteProperty("SchoolName");
		Assert.Null(s["SchoolName"]);
	}

	private static PitItem DeletedFragment(string id)
	{
		var fragment = new PitItem(id) { Deleted = true };
		return fragment;
	}

	private sealed class Empty { public string Id { get; set; } public string F { get; set; } }

	[Fact]
	public void VascoPayloadsAndRawRemovalsAreRefused()
	{
		using var pit = Open();
		var item = new PitItem("S");
		item.ExtendWith((JObject)data["vasco"]);
		item.ExtendWith((JObject)data["live"]);
		pit.Add(item);
		var before = item.DeepClone();
		var dto = new { Prepared = true, What = (object)null };
		Assert.Throws<NullPropertyException>(() => item.SetProperty(dto));
		Assert.Throws<NullPropertyException>(() => item.SetProperty(new Empty { Id = "S" }));
		Assert.Throws<NullPropertyException>(() => new PitItem((JObject)data["mixed"]));
		Assert.Throws<NullPropertyException>(() => new PitItem("S", new { F = (string)null }));
		Assert.Throws<NullPropertyException>(() => pit.ItemProperty = new Empty { Id = "S" });
		Assert.Throws<NullPropertyException>(() => item.SetProperty(data["nested"].ToString()));
		Assert.Throws<NullPropertyException>(() => pit.Add(new PitItem("S") { ["F"] = data["mixed"]["What"].DeepClone() }));
		Assert.Throws<ProtectedAttributeException>(() => pit.Add(DeletedFragment("S")));
		Assert.ThrowsAny<ArgumentException>(() => ((JObject)item["Who"]).Remove("A"));
		Assert.True(JToken.DeepEquals(before, item));
		Assert.Single(pit.HistoricItems["S"].History);
		item.ExtendWith((JObject)data["values"]);
		Assert.True(JToken.DeepEquals(data["values"]["Data"], item["Data"]));
		item.DeletePropertyPath("Who.A");
		Assert.Single((JObject)pit.HistoricItems["S"].History[0]["Who"]);
		Assert.NotNull(item["Who"]["B"]);
	}

	[Fact]
	public void AssignmentReplacesWhileExtendMergesAndTypedDatesPreserveOffset()
	{
		var when = new DateTimeOffset(2026, 12, 30, 18, 0, 0, TimeSpan.FromHours(-8));
		using (var pit = Open())
		{
			pit.Add(new PitItem("S", new { Start = when }));
			var item = pit["S"];
			item.SetProperty(new { End = when });
			item.ExtendWith((JObject)data["votes"]);
			item.ExtendWith((JObject)data["vote"]);
			Assert.Equal("1", (string)item["Votes"]["p1"]["Rejected"]);
			Assert.Equal("5", (string)item["Votes"]["p2"]["Accepted"]);
			item["Votes"]["p1"] = new JObject { ["Accepted"] = "9" };
			Assert.Null(item["Votes"]["p1"]["Rejected"]);
			pit.Save();
		}
		using var read = Open();
		foreach (var key in new[] { "Start", "End" })
			Assert.Equal("2026-12-30T18:00:00-08:00", (string)read["S"][key]);
		Assert.Equal("5", (string)read["S"]["Votes"]["p2"]["Accepted"]);
		Assert.Null(read["S"]["Votes"]["p1"]["Rejected"]);
	}
}
