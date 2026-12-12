using System;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using OsLib;
using Xunit;

namespace JsonPit.Tests;

public sealed class ChangeBatchTests
{
	[Fact]
	public void SeedUsesFiveFlatBatchesAndFullChecksums()
	{
		var directory = RAIkeepTestEnvironment.LocalPath(Guid.NewGuid().ToString("N")).mkdir();
		var dirty = Enumerable.Range(1, 1200).Select(i => new PitItem($"seed-{i:0000}")
			{ ["Payload"] = new string('x', 320) }).ToList();
		var files = ChangeBatch.Publish(directory, "Test-pits-1", dirty);
		Assert.Equal(new[] { 256, 256, 256, 256, 176 }, files.Select(f => f.Payload.Count));
		foreach (var (file, payload) in files)
		{
			Assert.All(payload, item => Assert.IsType<JObject>(item));
			Assert.Equal(64, file.Name.Split('_').Last().Length);
			Assert.True(file.Length <= 256 * 1024);
		}
		ChangeBatch.Publish(directory, "Test-pits-1", dirty);
		Assert.Equal(5, directory.EnumerateFiles("*.json").Count());
	}

	[Fact]
	public void Utf8ByteBoundSplitsBeforeOverflowAndIsolatesOversize()
	{
		var dirty = new[] { 50000, 50000, 90000, 1 }.Select((size, i) => new PitItem($"A{i}")
			{ ["Value"] = new string('界', size) }).ToList();
		var batches = ChangeBatch.Encode(dirty).ToList();
		Assert.Equal(4, batches.Count);
		for (int i = 0; i < batches.Count; i++)
		{
			Assert.Single(PitJson.ParseArray(batches[i].Text));
			Assert.Equal(i == 2, Encoding.UTF8.GetByteCount(batches[i].Text) > 256 * 1024);
		}
		Assert.Equal(ChangeFile.CanonicalPayloadFor(dirty[0]).CanonicalPayload, ChangeBatch.Encode([dirty[0]]).Single().Text);
	}

	[Fact]
	public void InterruptedPublicationCannotOverwriteOrAcknowledgeAPartialBatch()
	{
		var directory = RAIkeepTestEnvironment.LocalPath(Guid.NewGuid().ToString("N")).mkdir();
		var dirty = Enumerable.Range(0, 257).Select(i => new PitItem($"A{i}")).ToList();
		var (modified, text) = ChangeBatch.Encode(dirty).Last();
		var stem = ChangeFile.ComposeName(modified, "Test-pits-1", CanonicalJson.Sha256Hex(text));
		var partial = new TextFile(directory, stem, "json");
		partial.WriteAllText(text[..^1]);
		Assert.Throws<JsonPitPersistenceException>(() => ChangeBatch.Publish(directory, "Test-pits-1", dirty));
		Assert.Equal(text[..^1], partial.ReadAllText());
		Assert.Null(ChangeFile.ReadValidated(partial));
		Assert.Empty(directory.EnumerateFiles("*.receipt"));
		partial.WriteAllText(text);
		Assert.Equal(2, ChangeBatch.Publish(directory, "Test-pits-1", dirty).Count);
	}

	[Theory]
	[InlineData("""[{"Id":"A"},{}]""")]
	[InlineData("""[{"Id":"A"},[false]]""")]
	[InlineData("""[{"Id":"A"},{"Id":"B","Modified":"broken"}]""")]
	public void InvalidBatchNeverReplaysAPrefix(string payload)
	{
		var directory = RAIkeepTestEnvironment.LocalPath(Guid.NewGuid().ToString("N")).mkdir();
		var stem = ChangeFile.ComposeName(DateTimeOffset.UtcNow, "Test-pits-1", CanonicalJson.Sha256Hex(payload));
		new TextFile(directory, stem, "json").WriteAllText(payload);
		using var pit = new Pit(directory);
		Assert.Empty(pit.HistoricItems);
		Assert.Empty(directory.EnumerateFiles("*.receipt"));
	}

	[Fact]
	[Trait("Category", "CloudEffect")]
	public void NonMasterCloudSaveFailsOnCollisionAndRetriesAllFragments()
	{
		var directory = ConfiguredCloudPits.CreateTimedPitRoot("collision-" + Guid.NewGuid().ToString("N"));
		try
		{
			using var pit = new Pit(directory, readOnly: false);
			TicketFixture.WriteMaster(pit.MasterFlag(), originator: "Remote-app-123");
			pit.Add(new PitItem("A"));
			pit.Add(new PitItem("B"));
			var dirty = pit.HistoricItems.Values.SelectMany(h => h.History).ToList();
			var (modified, text) = ChangeBatch.Encode(dirty).Single();
			var stem = ChangeFile.ComposeName(modified, pit.ExactProcessIdentity, CanonicalJson.Sha256Hex(text));
			var partial = new TextFile(directory, stem, "json");
			partial.WriteAllText("[");
			Assert.Throws<JsonPitPersistenceException>(() => pit.SaveWithOutcome());
			Assert.True(pit.Invalid());
			Assert.Equal("[", partial.ReadAllText());
			partial.WriteAllText(text);
			Assert.Equal(new(PitSaveOutcome.PublishedAsChanges, 2), pit.SaveWithOutcome());
			Assert.Empty(directory.EnumerateFiles("*.receipt"));
			Assert.False(pit.JsonFile.Exists());
		}
		finally { ConfiguredCloudPits.Cleanup(directory); }
	}
}
