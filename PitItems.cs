using Newtonsoft.Json.Linq;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
namespace JsonPit;
/// <summary>
/// Base container holding a key identifier for item groups.
/// </summary>
public class ItemsBase(string key = null)
{
	/// <summary>Identifying id, i.e. JsonFileName from enclosing JsonFile</summary>
	public string Key = key;
}
/// <summary>
/// History stack of PitItem versions for a single key.
/// Immutable — Push returns a new instance, enabling lock-free CAS updates on ConcurrentDictionary.
/// Stack semantics: <c>History[0]</c> is the newest fragment, <c>History[^1]</c> the oldest.
/// </summary>
public class PitItems : ItemsBase, IEnumerable<PitItem>
{
	internal ImmutableList<PitItem> Fragments { get; private set; }
	private bool hasDecisions;
	/// <summary>Detached history snapshots; editing these cannot change accepted history.</summary>
	public ImmutableList<PitItem> History => Fragments.Select(item => item.Snapshot()).ToImmutableList();
	public ImmutableList<PitItem> Items => History;
	public int MaxCount { get; init; } = 10;
	public PitItems(string key, ImmutableList<PitItem> history, int maxCount = 5) : base(key)
	{
		Fragments = history?.Select(item => item.Snapshot()).ToImmutableList() ?? ImmutableList<PitItem>.Empty;
		MaxCount = maxCount;
		hasDecisions = Fragments.Any(Revisions.IsDecision);
	}
	public static PitItems Create(string key, int maxCount = 10) =>
		new(key, ImmutableList<PitItem>.Empty, maxCount);
	/// <summary>
	/// Deterministic history ordering (CR003, coordinated v3.13.2):
	/// <list type="number">
	/// <item>Primary: <c>Modified</c> descending (newest first).</item>
	/// <item>Equal timestamps: the fragment with fewer JSON properties sorts first and
	/// therefore has projection precedence for contradictory overlapping properties.</item>
	/// <item>Equal timestamp and property count: canonicalized fragment content supplies
	/// the final deterministic ordinal tie-break. This comparison is performed only for
	/// that final double-tie case; ordinary additions and projections do not pay it.</item>
	/// </list>
	/// Every participant therefore produces the same deterministic order from the same
	/// history regardless of fragment arrival order.
	/// </summary>
	public static int CompareFragments(PitItem a, PitItem b)
	{
		var byTime = b.Modified.CompareTo(a.Modified);
		if (byTime != 0) return byTime;
		var byPropertyCount = a.Count.CompareTo(b.Count);
		if (byPropertyCount != 0) return byPropertyCount;
		return string.CompareOrdinal(
			OsLib.CanonicalJson.Canonicalize(a),
			OsLib.CanonicalJson.Canonicalize(b));
	}
	/// <summary>
	/// Pushes a fragment onto the history using the deterministic ordering above.
	/// Replaying an exact fragment already present in this history is idempotent:
	/// the duplicate is ignored and does not consume another bounded-history slot.
	/// </summary>
	public PitItems Push(PitItem item)
	{
		// Exact replay idempotence: same timestamp and identical content → ignore.
		var decision = Revisions.IsDecision(item);
		if (decision) Revisions.Body(item);
		if (Fragments.Any(f => f.Modified.UtcTicks == item.Modified.UtcTicks && JToken.DeepEquals(f, item)
			&& Revisions.RevisionBytes(f) == Revisions.RevisionBytes(item)))
			return this;
		var newHistory = Fragments.Add(item.Snapshot()).Sort(CompareFragments);
		if (MaxCount > 0 && newHistory.Count > MaxCount)
			newHistory = newHistory.RemoveRange(MaxCount, newHistory.Count - MaxCount);
		return new PitItems(Key, ImmutableList<PitItem>.Empty, MaxCount) { Fragments = newHistory, hasDecisions = hasDecisions || decision };
	}
	internal PitItem LatestFragment() => hasDecisions ? Revisions.Effective(Fragments, null).FirstOrDefault() : Fragments.FirstOrDefault();
	private int FindProjectionStartIndex(DateTimeOffset? at)
	{
		if (Fragments.IsEmpty) return -1;
		if (at is null) return 0;
		for (int i = 0; i < Fragments.Count; i++)
			if (Fragments[i].Modified <= at.Value)
				return i;
		return -1;
	}
	/// <summary>
	/// Folds ordered history into a detached snapshot. The owning Pit uses this at
	/// acceptance/load/merge boundaries to update its live object; current indexers
	/// return that registered object without projecting again.
	/// </summary>
	/// <remarks>The following investigation note predates live-reference tracking.</remarks>
	/// <note author="RAI 10/02/2026">
	/// The returned object is a new instance and does not share references with the history. A change to
	/// that object like Pit["Max"].DeleteProperty("Instagram") will not be known to the container, only
	///  to the copy ... unless the copy is added back to the container; which then is a full copy;
	/// this has to be reconsidered. Check: does Pit["Max"] already create a Projection of all Attributes?
	/// Pit["Max"]["Instagram"] = null; // would this also create a projection ... a copy of Max
	/// assigning null is not the same as setting the Deleted flag on the property. But properties do not 
	/// have deleted flags, only PitItems do: Pit["Max"].Delete();
	/// </note>
	/// <param name="at"></param>
	/// <param name="withDeleted"></param>
	/// <returns></returns>
	public PitItem ProjectState(DateTimeOffset? at = null, bool withDeleted = false)
	{
		if (hasDecisions)
			return new PitItems(Key, Revisions.Effective(Fragments, at), 0).ProjectState(withDeleted: withDeleted);
		var startIndex = FindProjectionStartIndex(at);
		if (startIndex < 0) return null;
		var newest = Fragments[startIndex];
		if (newest.Deleted)
		{
			if (!withDeleted) return null;
			return new PitItem(new JObject
			{
				[nameof(PitItem.Id)] = newest.Id,
				[nameof(PitItem.Modified)] = newest.Modified,
				[nameof(PitItem.Note)] = "",
				[nameof(PitItem.Deleted)] = true
			});
		}
		// History is already deterministically sorted newest first. Fold the current
		// lifetime oldest first so later attributes/tombstones establish the live value.
		var accumulator = Fragments.Skip(startIndex)
			.TakeWhile(fragment => !fragment.Deleted)
			.Reverse()
			.SelectMany(fragment => fragment.Properties())
			.Aggregate(new JObject(), (state, property) =>
			{
				ApplyProjectedProperty(state, property.Name, property.Value);
				return state;
			});

		accumulator[nameof(PitItem.Id)] = newest.Id;
		accumulator[nameof(PitItem.Modified)] = newest.Modified;
		accumulator[nameof(PitItem.Deleted)] = false;
		accumulator[nameof(PitItem.Note)] ??= "";
		return new PitItem(accumulator);
	}
	internal static bool ApplyProjectedProperty(JObject target, string name, JToken value)
	{
		if (value is null || value.Type == JTokenType.Null)
		{
			target.Remove(name);
			return true;
		}

		if (value is not JObject patch)
		{
			target[name] = value.DeepClone();
			return false;
		}

		var nested = target[name] is JObject existing
			? existing
			: new JObject();
		var containsTombstone = false;
		foreach (var property in patch.Properties())
			containsTombstone |= ApplyProjectedProperty(nested, property.Name, property.Value);

		if (nested.HasValues)
			target[name] = nested;
		else if (containsTombstone)
			target.Remove(name);
		else
			target[name] = nested;
		return containsTombstone;
	}
	public PitItem Peek(DateTimeOffset? timestamp = null) => ProjectState(timestamp);
	public JObject Get(DateTimeOffset? timestamp = null) => ProjectState(timestamp);
	public int Count => Fragments.Count;
	public IEnumerator<PitItem> GetEnumerator() => History.GetEnumerator();
	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
	/// <summary>Compatibility constructor accepting any IEnumerable of PitItems.</summary>
	public PitItems(string key = null, IEnumerable<PitItem> value = null, int maxCount = 5) : base(key)
	{
		MaxCount = maxCount;
		Key = key;
		var list = ImmutableList<PitItem>.Empty;
		if (value is not null)
		{
			foreach (var v in value) list = list.Add(v.Snapshot());
			if (list.Count > 1) list = list.Sort(CompareFragments);
			Key = key ?? list.FirstOrDefault()?.Id;
		}
		Fragments = list;
		hasDecisions = Fragments.Any(Revisions.IsDecision);
	}
}
