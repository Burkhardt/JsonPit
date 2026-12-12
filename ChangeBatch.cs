using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using OsLib;

namespace JsonPit;

/// <summary>CR100 write-ahead publication using the ordinary ChangeFile wire format.</summary>
internal static class ChangeBatch
{
	internal const int MaxFragments = 256;
	internal const int MaxBytes = 256 * 1024;

	internal static IEnumerable<(DateTimeOffset Modified, string Text)> Encode(IReadOnlyList<PitItem> dirty)
	{
		if (dirty.Count == 1)
		{
			yield return (dirty[0].Modified, ChangeFile.CanonicalPayloadFor(dirty[0]).CanonicalPayload);
			yield break;
		}
		var rows = new List<string>(MaxFragments);
		int bytes = 2; // outer brackets
		DateTimeOffset modified = default;
		foreach (var item in dirty.OrderBy(f => f.Id, StringComparer.Ordinal).ThenByDescending(f => f.Modified))
		{
			var row = CanonicalJson.Canonicalize(item);
			int size = Encoding.UTF8.GetByteCount(row);
			if (rows.Count > 0 && (rows.Count == MaxFragments || bytes + 1 + size > MaxBytes))
			{
				yield return (modified, "[" + string.Join(",", rows) + "]");
				rows.Clear();
				bytes = 2;
			}
			if (rows.Count == 0 || item.Modified > modified) modified = item.Modified;
			bytes += size + (rows.Count == 0 ? 0 : 1);
			rows.Add(row);
		}
		if (rows.Count > 0) yield return (modified, "[" + string.Join(",", rows) + "]");
	}

	internal static List<(RaiFile File, JArray Payload)> Publish(RaiPath directory, string identity, IReadOnlyList<PitItem> dirty)
	{
		var files = new List<(RaiFile, JArray)>();
		foreach (var (modified, text) in Encode(dirty))
		{
			var sha = CanonicalJson.Sha256Hex(text);
			var stem = ChangeFile.ComposeName(modified, identity, dirty.Count == 1 ? sha[..4] : sha);
			var file = new RaiFile(directory, stem, "json");
			file.mkdir();
			var bytes = Encoding.UTF8.GetBytes(text);
			if (!file.Exists()) file.WriteNewDurable(bytes);
			file.AwaitMaterializing();
			var payload = ChangeFile.ReadValidated(file);
			if (payload is null || !file.ReadAllBytes().AsSpan().SequenceEqual(bytes))
				throw new JsonPitPersistenceException($"ChangeFile verification failed for {file.FullName}");
			files.Add((file, payload));
		}
		return files;
	}
}
