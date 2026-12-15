using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using OsLib;

namespace JsonPit;

public static partial class Revisions
{
	internal const string Marker = "$JsonPitDecision";
	internal const string Format = "JsonPit/4.8";
	public static bool IsDecision(PitItem row) => row[Marker] is JObject body && body["Format"] is JValue { Value: Format };

	internal static JObject Body(PitItem row)
	{
		var d = (JObject)row[Marker];
		if (row.Deleted || row.Count != 4 || d.Count != 6 || d.Properties().Any(p => p.Value.Type != JTokenType.String) ||
			d["Action"]?.Value<string>() is not ("Revoke" or "Reinstate") ||
			!Regex.IsMatch((string)d["DecisionId"] ?? "", @"\Ad1-[0-9a-f]{32}\z") ||
			!Regex.IsMatch((string)d["RevisionId"] ?? "", @"\Ar1-[0-9a-f]{64}\z") ||
			string.IsNullOrWhiteSpace((string)d["Reason"]) || string.IsNullOrWhiteSpace((string)d["Actor"]))
			throw new FormatException("Invalid revision decision.");
		return d;
	}

	internal static HashSet<string> Revoked(IEnumerable<PitItem> rows) =>
		rows.Where(IsDecision).GroupBy(r => (string)Body(r)["RevisionId"])
			.Where(g => (string)Body(g.OrderByDescending(r => r.Modified.UtcTicks)
				.ThenByDescending(r => (string)Body(r)["Action"] == "Revoke")
				.ThenByDescending(r => (string)Body(r)["DecisionId"], StringComparer.Ordinal).First())["Action"] == "Revoke")
			.Select(g => g.Key).ToHashSet();

	internal static IEnumerable<PitItem> Effective(IEnumerable<PitItem> rows, DateTimeOffset? at, HashSet<string> omit = null)
	{
		var visible = rows.Where(r => !at.HasValue || r.Modified <= at.Value).ToList();
		var removed = Revoked(visible);
		if (omit != null) removed.UnionWith(omit);
		return visible.Where(r => !IsDecision(r) && (removed.Count == 0 || !removed.Contains(RevisionId(r))));
	}

	public static JObject Audit(PitItems history)
	{
		var rows = history.Fragments;
		var removed = Revoked(rows);
		var revisions = new JArray();
		var decisions = new JArray();
		foreach (var row in rows)
		{
			var stamp = row.Modified.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
			if (IsDecision(row))
				decisions.Add(new JObject(Body(row)) { ["Id"] = row.Id, ["Modified"] = stamp });
			else
			{
				var id = RevisionId(row);
				revisions.Add(new JObject { ["RevisionId"] = id, ["Status"] = removed.Contains(id) ? "Revoked" : "Active",
					["Fragment"] = new JObject(row) { ["Modified"] = stamp } });
			}
		}
		return new JObject { ["Revisions"] = revisions, ["Decisions"] = decisions };
	}
}

public partial class Pit
{
	private bool decisionsEnabled, activating;
	private JArray ReadHistories(string text)
	{
		var root = PitJson.Parse(text);
		if (root is JObject obj && (string)obj["Format"] == Revisions.Format && obj["Histories"] is JArray rows)
		{
			decisionsEnabled = true;
			return rows;
		}
		if (decisionsEnabled || root is not JArray legacy || legacy.First is JObject)
			throw new FormatException("JSON file format is not compatible with JsonPit");
		return legacy;
	}

	public Dictionary<string, PitItem> Preview(IEnumerable<string> without, string key = null, DateTimeOffset? at = null, bool withDeleted = false)
	{
		ArgumentNullException.ThrowIfNull(without);
		var omit = without.ToHashSet(StringComparer.Ordinal);
		if (omit.Count == 0) throw new ArgumentException("Supply a full RevisionId.");
		var unresolved = new HashSet<string>(omit);
		var result = new Dictionary<string, PitItem>(Comparer);
		foreach (var pair in HistoricItems.ToArray())
		{
			if (key != null && !Comparer.Equals(pair.Key, key)) continue;
			var rows = pair.Value.Fragments;
			foreach (var row in rows.Where(r => !Revisions.IsDecision(r) && (!at.HasValue || r.Modified <= at.Value)))
			{
				var id = Revisions.RevisionId(row);
				if (omit.Contains(id) && !unresolved.Remove(id)) throw new ArgumentException("Ambiguous RevisionId.");
			}
			var projected = new PitItems(pair.Key, Revisions.Effective(rows, at, omit), 0).ProjectState(withDeleted: withDeleted);
			if (projected != null) result.Add(pair.Key, projected);
		}
		if (unresolved.Count > 0) throw new ArgumentException("RevisionId unavailable for the selected item and time.");
		return result;
	}

	public PitItem GetWithout(string key, IEnumerable<string> without, DateTimeOffset? at = null, bool withDeleted = false)
		=> Preview(without, key, at, withDeleted).GetValueOrDefault(key);

	public JObject Revoke(string key, string revisionId, string reason) => Decide(key, revisionId, reason, true);
	public JObject Reinstate(string key, string revisionId, string reason) => Decide(key, revisionId, reason, false);

	private JObject Decide(string key, string target, string reason, bool revoke)
	{
		if (ReadOnly || unflagged || string.IsNullOrWhiteSpace(reason))
			throw new ArgumentException("A writable flagged pit and nonblank reason are required.");
		if (!HistoricItems.TryGetValue(key, out var history) ||
			history.Fragments.Count(r => !Revisions.IsDecision(r) && Revisions.RevisionId(r) == target) != 1)
			throw new ArgumentException("RevisionId unavailable for the selected item.");
		JObject Result(string outcome) => new() { ["RevisionId"] = target, ["Outcome"] = outcome,
			["Status"] = Revisions.Revoked(HistoricItems[key].Fragments).Contains(target) ? "Revoked" : "Active" };
		if (Invalid()) throw new InvalidOperationException("Save outstanding changes before deciding.");
		if (Revisions.Revoked(history.Fragments).Contains(target) == revoke) return Result("Unchanged");
		if (!decisionsEnabled)
		{
			if (Os.RunSwitch("RAIKEEP_ENABLE_REVOCATIONS") != "1")
				throw new ArgumentException("Activation requires a coordinated upgrade and RAIKEEP_ENABLE_REVOCATIONS=1.");
			activating = true;
			try
			{
				if (SaveWithOutcome(force: true).Outcome != PitSaveOutcome.Wrote)
					throw new InvalidOperationException("Activation requires the Master ticket.");
				var enabled = ReadCanonicalSnapshot();
				if (!decisionsEnabled || !enabled.TryGetValue(key, out var retained) ||
					!retained.Fragments.Any(r => !Revisions.IsDecision(r) && Revisions.RevisionId(r) == target))
					throw new InvalidOperationException("Activation could not verify the retained target.");
			}
			finally { activating = false; }
		}
		var body = new JObject { ["Format"] = Revisions.Format, ["DecisionId"] = "d1-" + Guid.NewGuid().ToString("N"),
			["Action"] = revoke ? "Revoke" : "Reinstate", ["RevisionId"] = target, ["Reason"] = reason, ["Actor"] = ExactProcessIdentity };
		var item = new PitItem(new JObject { ["Id"] = key, ["Modified"] = DateTimeOffset.UtcNow, ["Deleted"] = false, [Revisions.Marker] = body });
		if (!AddCore(item, false, decision: true)) throw new InvalidOperationException("Decision not appended.");
		var outcome = SaveWithOutcome().Outcome;
		if (outcome is not (PitSaveOutcome.Wrote or PitSaveOutcome.PublishedAsChanges))
			throw new InvalidOperationException("Decision was not persisted.");
		return Result(outcome.ToString());
	}
}
