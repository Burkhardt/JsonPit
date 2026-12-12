using System;
using System.Linq;
using System.Net.Http;
using Newtonsoft.Json.Linq;
using OsLib;

namespace JsonPit;

public sealed record PitTiming(TimeSpan Ticket, TimeSpan PitSync, TimeSpan FlagSync, TimeSpan Buffer)
{
	public static PitTiming Load(RaiPath pitDirectory)
	{
		var root = pitDirectory.Parent.Parent;
		if (pitDirectory.Cloud)
		{
			root = pitDirectory;
			while (root.Parent.Cloud && root.Parent.FullPath != root.FullPath) root = root.Parent;
		}
		var file = new TextFile(root / "JsonPit", "timing", "json5");
		JObject config;
		try { config = file.Exists() ? PitJson.ParseObject(file.ReadAllText()) : new JObject(); }
		catch (UnauthorizedAccessException denied) when (OperatingSystem.IsMacOS() && pitDirectory.Cloud &&
			(Os.RunSwitch("RAIKEEP_TEST_ENGENHO_TIMING") == "1" ||
			(AppContext.TryGetSwitch("JsonPit.TestEngenhoTiming", out var enabled) && enabled)))
		{
			var provider = Os.TestDataCloud;
			if (provider is null || root.Canonical().FullPath != Os.CloudRoot(provider).Canonical().FullPath) throw;
			try
			{
				var body = TestDaemon.Client.GetStringAsync("http://127.0.0.1:4042/timing?cloud=" +
					Uri.EscapeDataString(provider)).GetAwaiter().GetResult();
				config = TestTimingConfig(PitJson.ParseObject(body), provider, root);
			}
			catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
			{
				throw new UnauthorizedAccessException($"{denied.Message} Engenho timing unavailable: {ex.Message}", ex);
			}
		}
		TimeSpan Seconds(string key, int fallback)
		{
			if (config[key] is { } token && token.Type is not (JTokenType.Integer or JTokenType.Float))
				throw new FormatException($"Expected a number for {key}.");
			var value = config.Value<double?>(key) ?? fallback;
			if (!double.IsFinite(value) || value < 0 || value > int.MaxValue / 1000)
				throw new FormatException($"Invalid timing value for {key}.");
			return TimeSpan.FromSeconds(value);
		}
		var timing = new PitTiming(Seconds("TicketDurationSeconds", 120), Seconds("SyncPitDurationSeconds", 60),
			Seconds("SyncFlagDurationSeconds", 15), Seconds("BufferSeconds", 5));
		if (timing.Ticket <= timing.PitSync + timing.FlagSync + timing.Buffer)
			throw new FormatException("TicketDurationSeconds must exceed the combined propagation windows and buffer.");
		return timing;
	}

	private static class TestDaemon
	{
		internal static readonly HttpClient Client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
			{ Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 65536 };
	}

	// A daemon can read the same file with its own macOS grant. Never accept a different
	// config, role, root, or an incomplete response that would mix in compiled defaults.
	internal static JObject TestTimingConfig(JObject response, string provider, RaiPath root)
	{
		if ((string)response["raikeepConfigPath"] != Os.ConfigFileFullName ||
			response["clouds"] is not JArray { Count: 1 } clouds || clouds[0] is not JObject row ||
			(string)row["cloud"] != provider || row["present"]?.Type != JTokenType.Boolean || !(bool)row["present"] ||
			row["roles"] is not JArray roles || !roles.Any(role => (string)role == "TestDataCloud") ||
			row["cloudRoot"]?.Type != JTokenType.String || !RaiPath.IsRooted((string)row["cloudRoot"]) ||
			new RaiPath((string)row["cloudRoot"]).Canonical().FullPath != root.Canonical().FullPath ||
			(string)row["timingPath"] != ((string)row["cloudRoot"]).TrimEnd('/') + "/JsonPit/timing.json5")
			throw new UnauthorizedAccessException("Engenho did not return the configured TestDataCloud timing file.");
		var config = new JObject();
		foreach (var key in new[] { "TicketDurationSeconds", "SyncPitDurationSeconds", "SyncFlagDurationSeconds", "BufferSeconds" })
			config[key] = row[char.ToLowerInvariant(key[0]) + key[1..]] ?? throw new FormatException($"Missing {key} in Engenho timing.");
		return config;
	}
}

internal sealed record MasterTicket(string State, string Owner, DateTimeOffset Claimed, DateTimeOffset? Written, string Machine)
{
	public static MasterTicket Parse(string line)
	{
		var fields = line.Split('|');
		if (fields.Length == 2 && fields[0].Length > 0)
			return new("Held", fields[0], DateTimeOffset.Parse(fields[1]), null, "");
		if (fields.Length != 5 || fields[0] is not ("Held" or "Returned") || fields[1].Length == 0 ||
			(fields[0] == "Returned" && (fields[3].Length == 0 || fields[4].Length == 0)))
			throw new FormatException("Invalid Master.flag record.");
		return new(fields[0], fields[1], DateTimeOffset.Parse(fields[2]),
			fields[3].Length == 0 ? null : DateTimeOffset.Parse(fields[3]), fields[4]);
	}

	public override string ToString() => $"{State}|{Owner}|{Claimed:O}|{Written:O}|{Machine}";
}
