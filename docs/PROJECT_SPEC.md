# DefLoadCache Project Spec

## Overview

DefLoadCache is a RimWorld 1.6 performance mod that caches the post-merge, post-patch XML definition tree and reuses it on repeat launches.

Primary goal:
- reduce startup time by skipping expensive XML file loading and XML patch execution on cache-hit launches

Non-goals:
- changing gameplay behavior
- caching fully built `DefDatabase` objects
- perfect content hashing of all mod files

## Repository Layout

- `sources/`
  - all C# source code
- `mod/`
  - runtime mod payload template
  - currently `mod/About/About.xml`
- `scripts/`
  - build and repo helper scripts
- `artifacts/`
  - generated build output
  - final mod package is emitted to `artifacts/DefLoadCache/`
- `DefLoadCache.csproj`
  - root project file

## Target Environment

- game: RimWorld `1.6`
- framework: `.NET Framework 4.8` (`net48`)
- patch/injection mechanism: Prepatcher `[FreePatch]`
- external compile-time package: `Krafs.Publicizer`

## External Dependencies

Resolved by `DefLoadCache.csproj` through local props or environment variables:

- `Assembly-CSharp.dll`
- `UnityEngine.CoreModule.dll`
- `0Harmony.dll`
- `0PrepatcherAPI.dll`

Configuration sources, in practice:
- `DefLoadCache.local.props`
- `RIMWORLD_DIR`
- `PREPATCHER_ASSEMBLIES_DIR`

Derived path:
- `RimWorldManagedDir = <RimWorldDir>\\RimWorldWin64_Data\\Managed`

## Build and Packaging

Build commands:

```powershell
dotnet restore DefLoadCache.csproj
dotnet build DefLoadCache.csproj -c Release
```

Helper entrypoint:

```bat
scripts\_build_release.bat
```

Build output:
- `artifacts/DefLoadCache/Assemblies/DefLoadCache.dll`
- `artifacts/DefLoadCache/About/About.xml`

Build behavior:
- `OutputPath` points directly into `artifacts/DefLoadCache/Assemblies/`
- `mod/About/**` is copied into `artifacts/DefLoadCache/About/`
- `BaseIntermediateOutputPath` is redirected to `artifacts/obj/`
- `Clean` removes the full `artifacts/` tree

## Runtime Architecture

Core files:
- `sources/Prepatcher/IlInjector.cs`
- `sources/Hook/CacheHook.cs`
- `sources/Fingerprint/ModlistFingerprint.cs`
- `sources/Cache/CacheStorage.cs`
- `sources/Cache/CacheFormat.cs`
- `sources/ModAttribution/ModAttributionTagger.cs`
- `sources/Diagnostics/DiagnosticDump.cs`
- `sources/Settings/DefLoadCacheMod.cs`

The mod works by injecting IL into `Verse.LoadedModManager` methods at compile/preload time through Prepatcher.

Injected targets:
- `LoadModXML`
- `ErrorCheckPatches`
- `ApplyPatches`
- `ClearCachedPatches`

## Pipeline Stages

### Stage G

Injected into `LoadModXML`.

Entry point:
- `CacheHook.ShouldSkipLoadModXML()`

Responsibilities:
- start pipeline stopwatch
- compute active modlist fingerprint early
- check whether a cache file already exists
- on hit, skip `LoadModXML` entirely and return an empty `List<LoadableXmlAsset>`

Why it matters:
- avoids reading thousands of mod XML files on repeat launches

### Stage A/B

Injected at the top of `ApplyPatches`.

Entry point:
- `CacheHook.HookFired()`

Responsibilities:
- log entry into the patch stage
- compute the fingerprint if Stage G did not already do it

### Stage D

Injected immediately after `HookFired()` in `ApplyPatches`.

Entry point:
- `CacheHook.TryLoadCached(XmlDocument xmlDoc, Dictionary<XmlNode, LoadableXmlAsset> assetlookup)`

Responsibilities:
- check if a cache exists for the already computed fingerprint
- on hit, stream the cached gzipped binary XML into the live `XmlDocument`
- rebuild `assetlookup`
- skip the original `ApplyPatches` body

### Stage C

Injected before every `ret` in `ApplyPatches`.

Entry point:
- `CacheHook.SaveToCache(XmlDocument xmlDoc, Dictionary<XmlNode, LoadableXmlAsset> assetlookup)`

Responsibilities:
- stamp mod-attribution metadata onto top-level def nodes
- serialize the merged patched XML to gzip
- write the cache file and metadata sidecar
- unstamp the live document so runtime state stays clean on miss-path runs

### Stage E

Optional diagnostic stage.

Entry point:
- `DiagnosticDump`

Responsibilities:
- dump a sorted snapshot of the final def state
- allow hit/miss comparison for correctness validation

## Cache Hit vs Cache Miss

### Cache Hit

Flow:
1. Stage G computes fingerprint and sees matching cache file.
2. `LoadModXML` returns an empty list.
3. `ApplyPatches` enters Stage D.
4. Cached document is loaded into the working `XmlDocument`.
5. `assetlookup` is rebuilt from embedded attribution data.
6. Original `ApplyPatches` is skipped.
7. `ClearCachedPatches` is skipped to avoid false patch-failure logging.
8. Downstream XML parsing continues against the cached document.

### Cache Miss

Flow:
1. No cache file matches the current fingerprint.
2. RimWorld runs the normal `LoadModXML` and `ApplyPatches` pipeline.
3. At the end of `ApplyPatches`, Stage C serializes and writes a new cache.

## Cache Format

File layout per fingerprint:
- `<fingerprint>.bxml.gz`
- `<fingerprint>.meta.json`

Storage root:
- `<RimWorld user data>/DefLoadCache`

Serialization:
- XML document saved as binary XML
- wrapped in `GZipStream`

Write semantics:
- temp file write
- `File.Replace` if destination exists
- otherwise `File.Move`

Retention:
- old cache files are pruned by last write time
- maximum count controlled by settings

## Fingerprint Design

Fingerprint entry point:
- `ModlistFingerprint.Compute()`

Final digest:
- SHA-256 hex string

Global inputs:
- RimWorld version
- cache format version
- active mod count

Per-mod inputs:
- `PackageId`
- `modVersion` from `About/About.xml`
- per-file metadata for every relevant XML in actual load folders
- per-file metadata for `Assemblies/*.dll`

Tracked file metadata:
- relative path
- byte length
- `LastWriteTimeUtc.Ticks`

Actual XML coverage:
- `Defs/**/*.xml`
- `Patches/**/*.xml`
- only within folders RimWorld actually loads via `foldersToLoadDescendingOrder`

DLL coverage:
- `Assemblies/*.dll`

Computation strategy:
- build one fragment per mod in parallel
- sort files deterministically inside each scanned folder
- feed fragments into the final SHA-256 sequentially in mod load order

## Why Per-File Metadata

The old coarse approach could miss a change in one file if another file still dominated the folder summary.

The current approach closes that practical hole by making each relevant file contribute independently.

This reliably detects:
- file add/remove
- rename or move inside tracked trees
- ordinary same-size edits when `mtime` changes
- changes to any tracked DLL

## Known Limits

This is still metadata-based invalidation, not content hashing.

It can miss a change if all of the following stay identical:
- path
- size
- `mtime`

Other current limits:
- `About.xml` is not hashed in full; only `<modVersion>` is read from it
- `EnumerateSortedFiles()` currently swallows directory-enumeration errors and returns an empty list, which can theoretically turn an I/O error into a false fingerprint
- sorting uses `OrdinalIgnoreCase`, which is acceptable for Windows but not the strictest cross-platform choice

## Asset Attribution Model

Problem:
- on cache hit, RimWorld no longer rebuilds the original `assetlookup` through the normal XML load path

Solution:
- before saving, Stage C stamps each top-level def node with `data-defloadcache-mod=<packageId>`
- on cache hit, Stage D reads these attributes and reconstructs `assetlookup`
- the attributes are then stripped from the live XML document

Important nuance:
- nodes without known source attribution remain unstamped
- this intentionally degrades to the same null-lookup behavior vanilla already tolerates

## Stage G Synthetic Assets

When Stage G skips `LoadModXML`, the original `assetlookup` can be empty.

To keep downstream code working, cache-hit logic can synthesize minimal `LoadableXmlAsset` instances using:
- `FormatterServices.GetUninitializedObject`
- reflection writes to readonly fields

Fields currently populated:
- `mod`
- `name`

This is a fragile compatibility point because it depends on RimWorld internals.

## Safety and Failure Behavior

Main safety decisions:
- public hook entry points are wrapped in `try/catch`
- on recoverable errors, the mod falls back to the normal RimWorld path
- corrupt cache reads trigger deletion of the problematic cache file
- post-mutation failures in `TryLoadCached()` are rethrown intentionally because the live `XmlDocument` is already altered and cannot safely resume vanilla execution

This is an explicit design tradeoff:
- prefer safe fallback before document mutation
- prefer hard failure over silently continuing with corrupted state after mutation

## Settings Surface

User-facing settings in `DefLoadCacheSettings`:
- `cacheEnabled`
- `skipModFileLoading`
- `skipPatchApplication`
- `maxCachedProfiles`
- `diagnosticDumpEnabled`

UI implementation:
- `sources/Settings/DefLoadCacheMod.cs`

These toggles map directly onto the runtime stages:
- Stage G can be disabled independently
- Stage D can be disabled independently

## Logging and Diagnostics

Logging wrapper:
- `sources/Log.cs`

Behavior:
- prefixes logs with `[DefLoadCache]`
- falls back to `Console.WriteLine` if `Verse.Log` is not yet usable

Diagnostic dump:
- writes `diagnostic-cache-hit.txt` or `diagnostic-cache-miss.txt`
- stored in the same cache root
- intended for diffing final def state between normal and cached runs

## Important Technical Risks

Most relevant current risks:
- metadata-only fingerprint cannot catch same-path same-size same-mtime edits
- swallowed directory-enumeration errors in fingerprinting may produce false cache validity
- synthetic `LoadableXmlAsset` creation depends on internal field layout
- IL injection depends on RimWorld method names, signatures, and control-flow shape

## Versioning Notes

Current cache versioning lever:
- `ModlistFingerprint.CacheFormatVersion = 4`

Any incompatible change to:
- cache serialization format
- attribution model
- fingerprint semantics

should bump `CacheFormatVersion` so old caches are invalidated automatically.
