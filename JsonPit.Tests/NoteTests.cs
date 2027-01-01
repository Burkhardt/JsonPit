using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using OsLib;
using Xunit;

namespace JsonPit.Tests;

public sealed class NoteTests : IDisposable
{
	private readonly RaiPath root = RAIkeepTestEnvironment.LocalPath(Guid.NewGuid().ToString("N"), "Notes").mkdir();
	private Pit Open() => new Pit(root, readOnly: false, unflagged: true);
	public void Dispose() => root.rmdir(depth: 8, deleteFiles: true);

	[Theory]
	[InlineData(MutationTrackingMode.TrackedChangesOnly)]
	[InlineData(MutationTrackingMode.TrackedChangesWithFallback)]
	public void NoteIntentSurvivesAdoptionSparseChangesAndReopen(MutationTrackingMode mode)
	{
		var prior = Pit.DefaultMutationTrackingMode;
		try
		{
			Pit.DefaultMutationTrackingMode = mode;
			using var pit = Open();
			var item = new PitItem("A");
			Assert.Equal("", item.Note);
			pit.Add(item);
			Assert.Same(item, pit["A"]);
			item.DeleteProperty("Note");
			Assert.Equal("", pit.HistoricItems["A"].History[0].Note);
			item.Note = "old";
			var when = item.Modified;
			pit.Add(new PitItem("A") { ["School"] = "PLHS" });
			pit.Add(new PitItem("A", new { Other = true }));
			pit.Add(new PitItem("A", "{'Votes':{'7011':1}}"));
			item.DeleteProperty("Other");
			Assert.Equal("old", item.Note);
			Assert.All(pit.HistoricItems["A"].History.Take(4), f => Assert.False(f.ContainsKey("Note")));
			Assert.Throws<NullPropertyException>(() => item.Note = null);
			Assert.Throws<NullPropertyException>(() => new PitItem("B", comment: null));
			Assert.Equal("old", item.Note);
			var arrayPatch = new PitItem("A");
			arrayPatch.ExtendWith(new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["Note"] = "" }));
			foreach (var clear in new[] {
				arrayPatch,
				new PitItem("A", comment: ""), new PitItem("A") { Note = "" },
				new PitItem("A") { ["Note"] = "" }, new PitItem("A", new { Note = "" })
			})
			{
				pit.Add(clear);
				Assert.Equal("", item.Note);
				item.Note = "again";
			}
			item.DeleteProperty("Note");
			Assert.Equal("", item.Note);
			Assert.Equal("old", pit.GetAt("A", when).Note);
			pit.Save();
		}
		finally { Pit.DefaultMutationTrackingMode = prior; }
		using var reader = Open();
		Assert.Equal("", reader["A"].Note);
		Assert.Equal("", reader.HistoricItems["A"].History[0].Note);
		Assert.Equal("again", reader.HistoricItems["A"].History[1].Note);
	}
}
