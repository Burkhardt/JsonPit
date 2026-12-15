using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using OsLib;

namespace JsonPit;

/// <summary>CR101 identity uses tagged ASCII, UTF-8 string hex and IEEE binary64.</summary>
public static partial class Revisions
{
	internal static string Encode(JToken value) => value.Type switch
	{
		JTokenType.Object => "{" + string.Concat(((JObject)value).Properties().OrderBy(p => p.Name, StringComparer.Ordinal)
			.Select(p => Encode(new JValue(p.Name)) + Encode(p.Value))) + "}",
		JTokenType.Array => "[" + string.Concat(value.Children().Select(Encode)) + "]",
		JTokenType.String => "s" + Convert.ToHexStringLower(Encoding.UTF8.GetBytes((string)value)) + ";",
		JTokenType.Boolean => (bool)value ? "t" : "f",
		JTokenType.Integer => "i" + value.ToString(Newtonsoft.Json.Formatting.None) + ";",
		JTokenType.Float when double.IsFinite((double)value) =>
			"d" + BitConverter.DoubleToInt64Bits((double)value).ToString("x16", CultureInfo.InvariantCulture) + ";",
		JTokenType.Null => "n",
		_ => throw new ArgumentException("Unsupported revision value.")
	};

	internal static string RevisionBytes(PitItem item)
	{
		if (item.MissingRevisionTime) throw new ArgumentException("Revision identity unavailable without original Modified.");
		var data = new JObject(item) { ["Modified"] = item.Modified.UtcTicks };
		return Encode(data);
	}

	public static string RevisionId(PitItem item) => "r1-" + CanonicalJson.Sha256Hex(RevisionBytes(item));
}
