# Getting Started with JsonPit 5.2.3

This guide is written for practical implementation work, especially when you want to use JsonPit from NuGet packages in another service such as OTW / AfricaStage.

It is based on the current JsonPit 5.2.3 code and tests in this repository.

## 4.x key decisions

- The supported cloud-backed provider claim for the package stack is `Dropbox`, `OneDrive`, `GoogleDrive`, and `ICloudDrive`.
- `PitItem.Id` is now the canonical framework identifier.
- Legacy persisted payloads that still contain `Name` without `Id` are normalized internally by copying `Name` into `Id`, while preserving `Name`.
- Future use of `Name` as an application-defined custom field remains supported outside the framework identifier contract.
- Remote-sync workflows can use OsLib's configurable propagation delay handling when file metadata must settle across providers.

## Purpose and Mental Model

JsonPit is a file-based, JSON-backed storage library for `Id`-identified items that need to be shared, synchronized, and reloaded across machines or processes without introducing a database server.

The core concepts are:

- `Pit`: a named container stored on disk
- `PitItem`: one `Id`-identified JSON object inside the pit
- `PitItems`: the history of versions for one item key

JsonPit is not a relational table abstraction.

Think of it like this:

- A `Pit` is closer to a synchronized JSON document store than to a SQL table.
- A `PitItem` is a JSON object identified by `Id`, with `Modified`, `Deleted`, `Note`, and application attributes.
- JsonPit keeps a revision history for each item key.

The user can add attributes of any name that fulfills the requirements of a valid JavaScript variable name except those reserved by JsonPit: Id, Modified, Note, Deleted.

Every projected item includes a string `Note`. The default on `new PitItem(id)` is an empty string.
An untouched default is omitted from the submitted change. Supplying a note explicitly,
including an empty string, adds its value to history. On a live item, `DeleteProperty("Note")`
clears the content to an empty string. Prior revisions retain their values. Rebuild C# callers
against the corrected constructor overloads so omitted arguments bind correctly.

That makes JsonPit useful when:

- the storage root lives in a synchronized cloud-backed directory
- multiple servers or machines may read and write over time
- the schema evolves gradually
- the data volume is small enough that file-based persistence is still the right tradeoff
 
 *<i>(the meaning of 'small enough' in this context may considerably change with the IO speed of your machine's file system and the size of your machine's memory.</i>

It is not trying to replace a transactional database.

## Package Setup

Use the coordinated NuGet package ids at version `5.2.3`:

- `JsonPit`
- `RaiUtils`
- `OsLibCore`

Typical install commands:

```bash
dotnet add package JsonPit --version 5.2.3
dotnet add package RaiUtils --version 5.2.3
dotnet add package OsLibCore --version 5.2.3
```

Typical namespaces in code:

```csharp
using JsonPit;
using Newtonsoft.Json.Linq;
using OsLib;
using RaiUtils;
```

Important naming detail:

- NuGet package id: `OsLibCore`
- C# namespace: `OsLib`
- NuGet package id: `RaiUtils`
- C# namespace: `RaiUtils`

## Storage Root and OsLib Configuration

JsonPit commonly uses OsLib for path selection, but the current approach is to read one explicit configured root from `Os.Config.Cloud` rather than relying on a preferred-root helper on `Os`.

For shared synchronized storage, configure OsLib explicitly rather than hard-coding machine-specific special cases.

Current OsLib default config location:

- `~/.config/RAIkeep.json5`

On macOS, enable your cloud clients first, then use Amafu to detect their local
folders. With Amafu 4.5.2 or later, we recommend creating convenient cloud shortcuts
during setup:

```bash
amafu detect --create-links --dry-run  # inspect the detected roots and proposed links
amafu init --create-links             # create a new configuration and the shortcuts
```

If you already have a configuration, create just the shortcuts instead:

```bash
amafu detect --create-links
```

Amafu creates `~/.CloudStorage` and provider links such as
`~/.CloudStorage/GoogleDrive` and `~/.CloudStorage/ICloudDrive`. The links point
to the detected cloud roots; files stay in their original locations.
`amafu init --create-links` writes the shortcut paths into the configuration;
plain `amafu init` writes the real provider paths. Preview with
`amafu init --create-links --dry-run`. Creating links with `detect` leaves an
existing configuration unchanged; use `amafu reconcile` and then
`amafu reconcile --apply` to migrate it with a backup. Matching links can be reused, and
existing files, directories, or links to different targets are never replaced.
Missing provider roots are not created or configured by this switch.

Run Amafu as your ordinary user, without `sudo`. `--dry-run` writes nothing.
Released Amafu 4.5.0 does not have `--create-links`; use `amafu init` alone with
that version, or upgrade to Amafu 4.5.2. See the
[Amafu cloud shortcut instructions](https://github.com/Burkhardt/Amafu/blob/main/README.md#cloud-shortcuts-452)
for details and Finder Favorites setup.

Typical cloud-root config example:

```json5
{
   Cloud: {
      GoogleDrive: "/Users/me/Library/CloudStorage/GoogleDrive/AfricaStage/"
   }
}
```

If your service is meant to work against a shared synchronized folder, prefer deriving the pit root from one explicit configured root.

Example:

```csharp
var configuredCloudRootText = (string?)Os.Config.Cloud?.GoogleDrive
   ?? throw new InvalidOperationException("Set Cloud.GoogleDrive in ~/.config/RAIkeep.json5 first.");

var configuredCloudRoot = new RaiPath(configuredCloudRootText);
```

## Quick Start From The WWWA Integration Test

If you want the simplest path to create a pit and seed it from the sample JSON5 data used by integration tests, use the same pattern as `WWWA_IntegrationTest_CloudDrive_Idempotency`.

Core path setup:

```csharp
var testDirInCloud = configuredCloudRoot / "RAIkeep" / "WwwaTests";
var personPitFile = new PitFile(testDirInCloud, "Person");
var personPit = new Pit(personPitFile);
```

Seed the pit from the copied sample file:

```csharp
var sampleDir = configuredCloudRoot / "RAIkeep" / "sample";
var personData = new TextFile(sampleDir, "Person", "json5").ReadAllText();
personPit.AddItems(personData);
personPit.Save();
```

Important test setup detail:

- The test project has an MSBuild target named `SyncSamplesToCloud` that copies `sample/*.json5` (and other files under `sample/**`) to the cloud sample directory after build.
- See [JsonPit/JsonPit.Tests/JsonPit.Tests.csproj](JsonPit/JsonPit.Tests/JsonPit.Tests.csproj) for the target configuration.

Reference implementation:

- [JsonPit/JsonPit.Tests/JsonPitRealWorldIntegrationTests.cs](JsonPit/JsonPit.Tests/JsonPitRealWorldIntegrationTests.cs#L22)

## Basic End-to-End Example

This is a minimal but realistic flow using the current API.

```csharp
using System;
using System.Collections.Generic;
using JsonPit;
using OsLib;
using RaiUtils;

var configuredCloudRootText = (string?)Os.Config.Cloud?.GoogleDrive
   ?? throw new InvalidOperationException("Set Cloud.GoogleDrive in ~/.config/RAIkeep.json5 first.");
var configuredCloudRoot = new RaiPath(configuredCloudRootText);

var pitRoot = configuredCloudRoot / "AfricaStage" / "OTW" / "person";
pitRoot.mkdir();

var people = new Pit(
   pitDirectory: pitRoot.Path,
   readOnly: false,
   autoload: true,
   backup: false);

var max = new PitItem("Max");
max.SetProperty(new { Email = "max@example.org" });
max.SetProperty(new { Phone = "+27-82-000-0000" });
max.SetProperty(new { ComPref = new[] { "WhatsApp", "Email" } });

people.Add(max);
people.Save();

var reloaded = new Pit(
   pitDirectory: pitRoot.Path,
   readOnly: false,
   autoload: true,
   backup: false);

var loadedMax = reloaded["Max"];
if (loadedMax == null)
   throw new InvalidOperationException("Expected person Max to exist.");

var email = loadedMax["Email"]?.ToString();
var phone = loadedMax["Phone"]?.ToString();
var comPref = loadedMax["ComPref"]?.ToObject<List<string>>() ?? new List<string>();

Console.WriteLine($"{loadedMax.Id}: {email} / {phone}");
Console.WriteLine(string.Join(", ", comPref));
```

What this does:

- opens or creates a pit rooted at a shared path
- creates a `PitItem` named `Max`
- adds application attributes
- saves the pit
- reopens it from disk
- reads the item back by key

## Recommended Server Usage Pattern

For application servers, JsonPit is most useful when a `Pit` is treated as a long-lived in-memory object, usually owned by a singleton service or a static field that lives for the lifetime of the server process.

That is the practical mental model:

- open the pit once during startup
- keep that `Pit` instance in memory
- answer normal requests from the in-memory `Pit`
- call `Save()` when it is useful and timely to persist and synchronize

In other words, request handling is primarily in-memory, not file-first.

The main benefit of using the JsonPit API rather than manipulating JSON files directly is that the `Pit`, `PitItem`, and related classes carry the burden of:

- representing the current item state in memory
- tracking item modifications and delete markers
- maintaining item history
- writing the canonical on-disk representation correctly
- merging synchronized changes from other writers when `Save()` / reload paths run

That means most feature code should not think in terms of “how do I rewrite the underlying JSON file safely?” It should think in terms of “how do I update the in-memory pit item correctly?”

## Persistence Model: [Asynchronous Persistence With Eventual Durability](https://github.com/Burkhardt/RAIkeep/blob/main/MANIFESTO.md#asynchronous-persistence-with-eventual-durability)

The better phrase for JsonPit is:

- [asynchronous persistence with eventual durability](https://github.com/Burkhardt/RAIkeep/blob/main/MANIFESTO.md#asynchronous-persistence-with-eventual-durability)

This is more accurate than loosely calling it a transactional system or pretending it offers immediate cross-machine consistency.

For a single server instance:

- the server typically reads from its in-memory `Pit`
- the server typically updates the in-memory `Pit`
- the response can usually be produced from memory without waiting for cloud synchronization

For multi-server synchronization:

- another server may not see your changes immediately
- cloud propagation takes time
- calling `Save()` is the moment where the current server writes its changes and also participates in picking up synchronized changes from other servers

So the practical promise is not real-time cross-server visibility. The practical promise is that the pit becomes durable and converges through the shared synchronized storage over time.

This is why JsonPit usually does not need database-style transactional thinking for a small service feature.

The usual application pattern is simpler:

- keep the working set in memory
- save at meaningful boundaries
- tolerate synchronization delay between machines
- reload or save again when cross-server freshness matters

## Updating an Existing Item

Current item lookups return live references. For a new ID, `Add(item)` adopts that exact item and its existing nested objects. Edits through those references append sparse fragments internally; Save persists accepted history. This behavior is introduced in 4.4.8.

Example:

```csharp
var max = people["Max"]
   ?? throw new InvalidOperationException("Max does not exist.");
max.SetProperty(new { Phone = "+27-82-111-2222" });
max["Instagram"] = "max.africastage";
people.Save();
```

Notes:

- `PitItem.SetProperty(...)` updates only the provided properties.
- Repeating the same sparse fragment leaves history unchanged. Explicitly clearing a default `Note` can add a revision even when the projected text was already empty.
- Explicit `Pit.Add(new PitItem(...))` sparse fragments remain supported. Later fragments update the established live item without replacing its identity.
- `PitItem.DeleteProperty(...)` appends a tombstone for an application property. Projected reads omit it, and earlier values remain in history. For `Note` it appends empty text. `Id`, `Modified`, and `Deleted` reject property deletion.
- Live items do not need to be added back after editing. `GetAt(...)` and exposed historical values are detached snapshots. Copies containing engine-managed lifecycle attributes are still rejected as client write payloads; genuine historical loaders use `AddHistorical(...)`.

## Mutation Tracking Mode

The default is `MutationTrackingMode.TrackedChangesWithFallback`. Both modes immediately track supported indexer and mutation-method edits. Fallback mode additionally detects edits that Newtonsoft does not notify, such as direct `JValue.Value` assignment, before persistence or replacement of live state.

**Unreported edits will receive their history timestamp when detected.** Several unreported edits can be coalesced into one final value. Until detection, the live value can differ from recorded history; detection timestamps can also affect precedence against another writer's changes.

For a server that consistently uses the tracked mutation API, set this once at startup, before constructing any Pits:

```csharp
Pit.DefaultMutationTrackingMode = MutationTrackingMode.TrackedChangesOnly;
```

Each instance captures its mode in the read-only `TrackingMode` property for its lifetime **in memory**. Nothing is persisted about the mode. A CLI and server can open the same pit files using different modes. Changing the static default does not affect existing instances. `TrackedChangesOnly` avoids fallback comparison passes; unreported edits are unsupported and are not guaranteed persistence in that mode.

Use `max["Name"] = "Max"`, rather than `((JValue)max["Name"]).Value = "Max"`, in normal application and agent-generated code. See [MUTATION_TRACKING.md](https://github.com/Burkhardt/JsonPit/blob/main/MUTATION_TRACKING.md) for the complete contract, costs, consistency limits, and supported paths.

## Removing Properties

JsonPit keeps item history append-only. Deleting a property through a live item appends its sparse tombstone internally:

```csharp
var max = people["Max"]
   ?? throw new InvalidOperationException("Max does not exist.");
max.DeleteProperty("Instagram");
people.Save();
```

Projected reads no longer contain the deleted property:

```csharp
var instagramIsPresent = max.ContainsKey("Instagram"); // false
```

The deletion is represented in history as a top-level `null` marker. During projection, that marker blocks older values of the same property from reappearing, but a later non-null value can introduce the property again.

For nested properties, use the explicit dot-path API:

```csharp
max.DeletePropertyPath("What.Chat");
people.Save();
```

`DeletePropertyPath(...)` treats dots as traversal separators. `DeleteProperty(...)` continues to treat its argument as one literal top-level property name, so a property actually named `What.Chat` remains addressable without ambiguity. Projected reads and exports omit nested tombstones and recursively omit parent objects left empty by the deletion.

## Flexible Attributes and Schema Evolution

JsonPit works well when your item shape evolves over time.

Example:

```csharp
var person = new PitItem("Max");

person.SetProperty(new { Email = "max@example.org" });
person.SetProperty(new { Phone = "+27-82-000-0000" });

people.Add(person);
people.Save();
```

Later you can add more attributes without a migration step:

```csharp
var laterUpdate = new PitItem("Max");
laterUpdate.SetProperty(new { Instagram = "max.africastage" });
laterUpdate.SetProperty(new
{
   Address = new
   {
      Street = "42 Long Street",
      City = "Cape Town",
      Country = "South Africa"
   }
});

people.Add(laterUpdate);
people.Save();
```

Alternatively, express the same update directly through the Pit's `ItemProperty` setter:

```csharp
people.ItemProperty = new
{
   Id = "Max",
   Instagram = "max.africastage",
   Address = new
   {
      Street = "42 Long Street",
      City = "Cape Town",
      Country = "South Africa"
   }
};

people.Save();
```

`Id` identifies the item receiving the update. This assignment appends one sparse fragment, preserving Max's existing email, phone, and earlier history. With live-reference tracking, existing references to Max also see the added attributes. `ItemProperty` belongs to `Pit` (`people`), so no separate `PitItem` construction or `Add(...)` call is needed.

You can also extend an item with raw JSON or `JObject` / `JArray` when needed:

```csharp
var dynamicUpdate = new PitItem("Max");
dynamicUpdate.ExtendWith(new JObject { { "Facebook", "max.africastage.fb" } });
people.Add(dynamicUpdate);
```

Recommended default:

- use `SetProperty(new { ... })` on an item, or `people.ItemProperty = new { Id = "Max", ... }` to submit a sparse update directly to the Pit
- use `Extend(...)` or `ExtendWith(...)` when you are already working with JSON objects or need dynamic merging behavior

## Lookup and Query Examples

JsonPit does not provide a database-style query language or indexes.

The recommended pattern is:

- get one item by id using `pit["Id"]` or `pit.Get("Id")`
- enumerate current items using `pit.AllUndeleted()`
- filter with LINQ in memory

### Get one item by id

```csharp
var max = people["Max"];
var alsoMax = people.Get("Max");
```

Practical difference:

- `people["Max"]` returns the current undeleted `PitItem` or `null`
- `people.Get("Max")` returns the current undeleted `JObject` view or `null`

For most application code, the indexer is the more convenient starting point.

### Enumerate all current items

```csharp
foreach (var item in people.AllUndeleted())
{
   Console.WriteLine(item["Id"]?.ToString());
}
```

Important nuance:

- `Pit` implements `IEnumerable<PitItems>`
- iterating `foreach (var entry in people)` gives you item histories, not just current items
- for normal application reads, prefer `AllUndeleted()`

### Filter items that have a given attribute

```csharp
var withInstagram = people
   .AllUndeleted()
   .Where(item => item["Instagram"] != null)
   .ToList();
```

### Simple attribute-based selection

```csharp
var whatsappFirst = people
   .AllUndeleted()
   .Where(item => item["ComPref"] is JArray prefs && prefs.Any(p => p?.ToString() == "WhatsApp"))
   .ToList();
```

### Enumerate keys

```csharp
foreach (var key in people.Keys)
{
   Console.WriteLine(key);
}
```

Use `Keys` when you want the known item names, and `AllUndeleted()` when you want current active item payloads.

## Historical Versions

JsonPit keeps per-item history.

For point-in-time retrieval:

```csharp
var older = people.GetAt("Max", DateTimeOffset.UtcNow.AddMinutes(-5));
```

That is useful when you explicitly care about the historical value at or before a given timestamp.

If you do not need history, ignore `PitItems` and `GetAt(...)` and focus on:

- `pit["Id"]`
- `pit.Add(item)`
- `pit.Save()`
- `pit.AllUndeleted()`

## Persistence and Storage Shape

Conceptually, a pit is persisted as a canonical `.pit` file plus supporting change files used for synchronized update flows.

The important operational picture is:

- you choose a pit root directory
- JsonPit writes the pit's canonical data there
- `Save()` persists current in-memory changes
- reopening the same pit path loads the existing data
- JsonPit can merge change files when synchronized updates arrive from other machines

In other words, JsonPit is designed to live comfortably inside shared folders such as:

- Google Drive
- Dropbox
- OneDrive
- iCloud Drive
- another synchronized directory chosen explicitly by your service

For typical application usage, think in terms of:

- one stable pit root per feature
- explicit `Save()` after meaningful changes
- reopening the same root to reload persisted state

## JsonPit + OsLib + RaiUtils

These packages are often used together.

### OsLib

Use OsLib for:

- explicit configured cloud roots via `Os.Config.Cloud`
- path helpers like `Os.UserHomeDir`, `Os.AppRootDir`, `Os.TempDir`, `Os.LocalBackupDir`
- file and directory abstractions such as `RaiFile`
- buffered cloud classification through `RaiPath.Cloud`

### RaiUtils

JsonPit depends on RaiUtils internally and you may use it alongside JsonPit for general utility functions in your application layer.

### RaiPath

`RaiPath` is the most practical helper when composing stable pit roots:

```csharp
var root = configuredCloudRoot / "AfricaStage" / "OTW" / "person";
root.mkdir();

var people = new Pit(root.Path, readOnly: false, autoload: true, backup: false);
```

That is preferable to scattering raw `Path.Combine(...)` calls mixed with machine-specific cloud folder assumptions.

## Practical Guidance and Caveats

### Good fit

JsonPit is a good fit when:

- the data set is small to moderate
- human-readable JSON on disk is useful
- the schema changes over time
- you want file-based sharing through synchronized storage
- you do not want to introduce a database server for a small feature

### Keep it simple

For a small backend feature, prefer:

- one pit per concept, for example `person`
- one item key per business identity, for example `Max`
- shallow, readable attribute names
- one stable shared root rather than ad hoc per-machine locations

### Concurrency

JsonPit is designed for synchronized multi-process and multi-machine scenarios, but it is not a transactional RDBMS.

Think in terms of:

- [asynchronous persistence with eventual durability](https://github.com/Burkhardt/RAIkeep/blob/main/MANIFESTO.md#asynchronous-persistence-with-eventual-durability)
- item version history
- merge/reload cycles
- explicit save boundaries

Do not assume database-style locking or cross-item transactions.

### Synchronization delays

If the pit lives in cloud-backed storage, changes may not appear instantly on another machine.

Design accordingly:

- save explicitly
- allow sync latency
- avoid immediate cross-server assumptions after a write unless you have your own retry or observer logic

If you keep one long-lived `Pit` instance per feature in your server process, this becomes much easier to reason about:

- local request handling stays simple and memory-based
- persistence becomes an explicit synchronization step
- cross-server freshness becomes a timing concern, not a local object-model concern

### Avoid machine-local special cases

If the goal is shared synchronized storage, avoid burying server-specific path logic in feature code.

Prefer:

- one configured root
- one consistent pit location convention
- OsLib config and path helpers

## PersonPit Example for OTW / AfricaStage

This is a practical example for a small backend feature where a `person` pit stores flexible person records.

```csharp
using System;
using System.Collections.Generic;
using JsonPit;
using OsLib;
using RaiUtils;

var configuredCloudRootText = (string?)Os.Config.Cloud?.GoogleDrive
   ?? throw new InvalidOperationException("Set Cloud.GoogleDrive in ~/.config/RAIkeep.json5 first.");
var configuredCloudRoot = new RaiPath(configuredCloudRootText);

var personPitRoot = configuredCloudRoot / "AfricaStage" / "OTW" / "person";
personPitRoot.mkdir();

var personPit = new Pit(
   pitDirectory: personPitRoot.Path,
   readOnly: false,
   autoload: true,
   backup: false);

var max = personPit["Max"] ?? new PitItem("Max");

max.SetProperty(new { Email = "max@example.org" });
max.SetProperty(new { Phone = "+27-82-000-0000" });
max.SetProperty(new { Instagram = "max.africastage" });
max.SetProperty(new { Facebook = "max.africastage.fb" });
max.SetProperty(new { ComPref = new[] { "WhatsApp", "Email" } });

personPit.Add(max);
personPit.Save();

max = personPit["Max"] ?? throw new InvalidOperationException("Max should exist after save.");
max.SetProperty(new
{
   Address = new
   {
      Street = "42 Long Street",
      City = "Cape Town",
      Province = "Western Cape",
      Country = "South Africa"
   }
});

personPit.Add(max);
personPit.Save();

var reloadedPersonPit = new Pit(
   pitDirectory: personPitRoot.Path,
   readOnly: false,
   autoload: true,
   backup: false);

var savedMax = reloadedPersonPit["Max"];
if (savedMax == null)
   throw new InvalidOperationException("Max should exist after reload.");

var savedEmail = savedMax["Email"]?.ToString();
var savedPhone = savedMax["Phone"]?.ToString();
var savedInstagram = savedMax["Instagram"]?.ToString();
var savedAddressCity = savedMax["Address"]?["City"]?.ToString();
var savedComPref = savedMax["ComPref"]?.ToObject<List<string>>() ?? new List<string>();

Console.WriteLine(savedEmail);
Console.WriteLine(savedPhone);
Console.WriteLine(savedInstagram);
Console.WriteLine(savedAddressCity);
Console.WriteLine(string.Join(", ", savedComPref));
```

This is a good starting shape for an OTW API because it keeps the model flexible:

- `Id` is the stable key
- common communication fields are simple attributes
- `ComPref` is a JSON array
- `Address` is a nested JSON object

That gives another implementation agent enough flexibility to start small without introducing a schema-migration burden too early.

## Recommended Usage Summary

If you are implementing a small JsonPit-backed feature from NuGet packages, start with this pattern:

1. Resolve a stable shared root with OsLib.
2. Build the pit path with `RaiPath`.
3. Open the pit once and keep it in a long-lived singleton/static server component.
4. Edit the live item with `SetProperty(new { ... })` or indexers, or append an explicit sparse fragment with `Pit.Add` / `Pit.ItemProperty`; do not submit a historical projection as a client update.
5. Read current items from memory with `pit["Id"]` or `pit.AllUndeleted()`.
6. Call `Save()` at useful persistence boundaries.
7. Treat cross-server behavior as
   [asynchronous persistence with eventual durability](https://github.com/Burkhardt/RAIkeep/blob/main/MANIFESTO.md#asynchronous-persistence-with-eventual-durability),
   not real-time synchronization.

## See Also

- [README.md](https://github.com/Burkhardt/JsonPit/blob/main/README.md)
- [JsonPit.cs](JsonPit.cs)
- [PitFile.cs](PitFile.cs)
- [JsonPit.Tests/UnitTests.cs](JsonPit.Tests/UnitTests.cs)
- [JsonPit.Tests/JsonPitRealWorldIntegrationTests.cs](JsonPit.Tests/JsonPitRealWorldIntegrationTests.cs)

## Seed receipts and recovery audit time (CR081)

`pits seed` reports source entries accepted as new fragments separately from
unchanged entries, after required local persistence completes. `Pit.Add` returning
true describes history acceptance, not immediate disk or cloud persistence.
Latest-fragment equality ignoring Modified remains the no-op policy for detached
client fragments; projected-state equality is not substituted.

C# `Dispose` / `ChangeFilesPublished` audit events record current UTC when validated
recovery-file publication is reported. The timestamp is not original mutation time,
a universal ledger of canonical saves, or confirmation of remote replication.

### Flagged saves and ticket return (CR095)

A successful canonical write returns the ticket with its exact originator, claim time, completion time and machine in `Master.flag`. An active held ticket protects the canonical file on either kind of storage. A refused saver can publish pending edits as change files.

On a local path an eligible owner writes immediately. The returning originator yields for `SyncPitDurationSeconds + BufferSeconds`, including across a reopen in the same process. A different local PID can use the returned ticket immediately. Local timing lookup uses `JsonPit/timing.json5` under the pit directory’s grandparent. Without overrides the cooldown is 60 + 5 = 65 seconds. The propagation wait for a local winner is zero throughout.

On a cloud path timing comes from `<configured cloud root>/JsonPit/timing.json5`. The whole returning machine yields for the cooldown. A new winner serves the CR090 flag and pit propagation windows and rechecks its claim before writing. Both save APIs expose the time spent waiting as `PitSaveResult.WaitedMs` in milliseconds.
