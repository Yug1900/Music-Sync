# Navidrome Playlist → Apple Music → iPod Sync

## Complete implementation specification and Codex handoff

**Status:** Requirements interview complete. Implementation has not started.  
**Target environment:** Windows, Apple Music for Windows, Apple Devices for Windows, Navidrome, and an SMB music library mounted as `M:`.  
**Authority rule:** This document distinguishes confirmed requirements from values that were never supplied. A Codex agent must not invent missing values or silently choose defaults.

---

## 1. Objective

Build an on-demand, one-click Windows workflow that prepares tracks from one fixed Navidrome playlist for an iPod.

The custom workflow ends after it has added and verified the required tracks in Apple Music. The user will then manually press **Sync** in Apple Devices. The workflow must not automate the final Apple Devices sync action.

The required pipeline is:

1. Read one configured Navidrome playlist through the Navidrome API.
2. Take a fixed snapshot of that playlist for the run.
3. Compare the snapshot with a persistent synchronization manifest and the reconciled Apple Music library.
4. Select only tracks that have not already been confirmed in Apple Music.
5. Copy their original FLAC files over SMB from the `M:` drive into a temporary working directory.
6. Begin transcoding individual FLAC files as soon as their copies complete; copying and transcoding may overlap.
7. Finish the copy/transcode stage for the batch before submitting any files to Apple Music.
8. Move all successfully transcoded ALAC files into Apple Music's automatic-import folder as one batch.
9. Start Apple Music if it is not already running.
10. Wait once for approximately 3–5 minutes for the whole batch. Do not wait separately after each track.
11. Check every submitted track against Apple Music's managed media folder.
12. Record and clean up only positively confirmed imports.
13. Keep unresolved import-folder files for recovery and report them.
14. Delete the normal temporary working directory when it is no longer needed for recovery.
15. Present a final summary. The user manually starts the iPod sync in Apple Devices.

---

## 2. Confirmed user workflow

### 2.1 Invocation

- The workflow is on-demand, not scheduled.
- Normal operation must be one click.
- One fixed Navidrome playlist is used for every run.
- The playlist is configured once and identified by **name**, not by Navidrome's internal playlist ID.
- If no playlist has the configured name, stop safely and report the problem.
- If more than one playlist has the configured name, stop safely and report the ambiguity.
- Never select the first matching playlist or guess.

### 2.2 Run consistency

- Capture the playlist once at the beginning of the run.
- Use that snapshot throughout the run.
- Playlist changes made after the snapshot apply on the next run.
- Do not continuously re-read the playlist while processing.

### 2.3 Definition of a missing track

A track is eligible for processing when all of the following are true:

- It appears in the run's Navidrome playlist snapshot.
- It is not recorded as successfully imported in the persistent synchronization manifest.
- It was not matched to an existing Apple Music track during the initial reconciliation.

The Apple Music automatic-import folder is not a source of truth for whether a track is missing.

### 2.4 Source files

- Navidrome's API supplies playlist and track information.
- The audio itself must not be downloaded through Navidrome.
- Original FLAC files must be read directly over SMB from the mounted `M:` drive.
- Eligible source FLACs are copied into a temporary working directory before transcoding.
- Do not transcode directly from `M:`.
- The exact relationship between the path returned by Navidrome and the path under `M:` must use the user's existing library layout. No exact subdirectory or rewrite rule was supplied in the captured interview; do not invent one.

---

## 3. Transcoding requirements

### 3.1 Important reference-script decision

The uploaded `Convert-FLAC-to-ALAC.ps1` script was provided only as an example of the user's current encoding behavior. **Do not call, import, wrap, modify, or depend on that script.** Implement the required transcoding behavior in the new workflow.

### 3.2 Required output

- Input: FLAC.
- Output codec: Apple Lossless Audio Codec (ALAC).
- Output container/extension: iPod-compatible `.m4a`.
- Output sample rate: 44.1 kHz.
- Output bit depth: 16-bit.
- Preserve source metadata.
- Preserve embedded artwork in an Apple/iPod-compatible form.

### 3.3 Bit-depth behavior derived from the example

- For 16-bit FLAC input: produce 16-bit/44.1 kHz ALAC with no dithering.
- For 24-bit FLAC input: produce 16-bit/44.1 kHz ALAC using triangular dithering.
- For 32-bit, unsupported, or unclassifiable input: skip the track and report it.
- If source bit depth cannot be determined reliably, skip and report. Do not assume that it is 24-bit.
- Do not use lossy compression as a fallback.
- Do not silently change the output profile to make a track fit.

### 3.4 Batch behavior

- Copying and transcoding form a pipeline: once an individual FLAC has completely copied to the temporary folder, its transcode may begin while later source files are still copying.
- Never transcode a partially copied source.
- Do not place ALAC files into Apple Music's import folder one at a time.
- Wait until all eligible tracks have completed or failed the copy/transcode stage.
- Then move every successfully transcoded ALAC output into the Apple Music import folder together as the run's import batch.
- A copy or transcode failure for one track must not stop other tracks.
- Failed tracks remain eligible for a later retry and must appear in the run report.

---

## 4. Apple Music import requirements

### 4.1 Import mechanism

- Use Apple Music's **Automatically Add to Music** import folder.
- Start Apple Music if it is not running.
- Submit the complete successful transcode batch together.
- Wait once for the batch, approximately 3–5 minutes.
- Do not wait per track.
- Do not treat placing a file in the import folder as proof that Apple Music imported it.

### 4.2 Required Apple Music setting

Before the first synchronization, require and validate that Apple Music copies added tracks into its managed media folder.

If this behavior cannot be validated, do not automatically delete files left in the import folder. Report the setup failure instead.

### 4.3 Positive import verification

An import is positively confirmed only when the workflow finds a corresponding file in Apple Music's managed media folder using the agreed evidence:

- track metadata;
- file/name evidence where applicable; and
- duration.

The exact duration tolerance was not supplied. It must be configurable or explicitly confirmed before implementation; do not silently choose a tolerance.

If exactly one plausible managed-media match is found:

- Mark the manifest entry as successfully imported.
- Treat the Apple Music managed-media copy as the durable destination copy.
- Delete any leftover copy of that confirmed track from the automatic-import folder.
- Delete its disposable temporary source/transcode files when no longer needed by the recovery journal.

If no plausible match is found:

- Do not mark the track as imported.
- Do not delete its file from the automatic-import folder.
- Record it as unresolved/failed for this run.
- Leave it available for a later recovery check.

If multiple plausible matches are found:

- Treat the result as ambiguous.
- Do not guess based on newest file, directory order, or first match.
- Do not delete the import-folder copy.
- Do not mark the track as successfully imported.
- Report the ambiguity for user review.

### 4.4 Partial-batch success

If only part of the batch imports successfully:

- Record successful tracks individually.
- Clean up only the confirmed tracks' temporary and import-folder copies.
- Leave unconfirmed import-folder copies in place.
- Do not resubmit unconfirmed tracks immediately during the same run.
- Do not treat the entire batch as failed.
- Include every unresolved track and reason in the final report.

---

## 5. Existing Apple Music library reconciliation

### 5.1 Known starting condition

- The user's existing Apple Music tracks originated from the Navidrome FLAC library.
- Those existing tracks were manually converted to ALAC.
- The initial manifest therefore cannot start empty without causing duplicate imports.

### 5.2 One-time reconciliation

Before normal incremental synchronization, perform a one-time comparison between Navidrome/library tracks and the existing Apple Music managed-media files.

Use:

- metadata, including at least artist, album, and title when present;
- filenames/names; and
- duration.

Requirements:

- Automatically accept unambiguous matches.
- Present ambiguous matches to the user for review.
- Persist the confirmed reconciliation results.
- After reconciliation, normal runs should process only genuinely missing tracks.
- Do not import an uncertain track merely to favor completeness.
- Do not silently skip an uncertain match without reporting it.

No review interface or report format was selected in the interview. The implementation must not assume a GUI, terminal UI, or file format without making that choice explicit.

---

## 6. Manifest and recovery journal

### 6.1 Persistent manifest identity

Use the Navidrome track ID as the primary manifest key. Also persist enough supporting evidence to diagnose ID changes or database rebuilds:

- Navidrome track ID;
- configured playlist name or playlist context;
- source path or relative path under the `M:` mapping;
- artist;
- album;
- title;
- duration;
- other metadata needed for reconciliation;
- processing/import status;
- Apple Music match evidence or managed-media path when confirmed;
- failure or ambiguity reason when applicable; and
- relevant timestamps.

File hashing was not requested or approved. Do not make hashing a required part of the design without stating it as a new proposal.

### 6.2 Append-only destination policy

- Once a track has been confirmed in Apple Music, never automatically regenerate, replace, or modify it because the source FLAC changed.
- If a matching ALAC already exists, leave it untouched.
- Removing a track from the Navidrome playlist must not remove it from Apple Music or the iPod.
- Never automatically delete Apple Music library tracks.
- Never automatically delete iPod tracks.
- Deletion permission applies only to disposable temporary files and positively confirmed leftover copies in Apple Music's import folder.

### 6.3 Per-track recovery journal

Maintain durable per-track progress so an interrupted run can resume safely. The implementation may choose internal state names, but it must distinguish at least:

- discovered/eligible;
- source copy in progress;
- source copy complete;
- transcode in progress;
- transcode complete;
- submitted to Apple Music import folder;
- positively confirmed in Apple Music;
- failed;
- unresolved; and
- ambiguous.

Recovery rules:

- A track positively confirmed in Apple Music must never be submitted again as a new import.
- On restart, validate artifacts before trusting an incomplete stage.
- Never transcode a partial source copy.
- Never treat a partial `.m4a` as a completed transcode.
- Resume reusable completed stages where validation proves the artifact is intact.
- Retry failed tracks on a later run unless they are explicitly excluded by a confirmed requirement.
- Do not erase recovery state merely because the previous process ended unexpectedly.
- The normal temporary folder may be deleted after a completed run only when no unresolved journal state depends on it.

The exact artifact-integrity test was not specified. Do not silently assume that file existence alone is sufficient.

---

## 7. Failure handling

### 7.1 General behavior

- Continue processing other tracks when one track fails.
- Never let one unreadable source file or transcode error abort the entire batch unless the failure invalidates the whole run, such as an ambiguous/missing configured playlist or unavailable required configuration.
- Record the stage and reason for every failure.
- Failed tracks remain eligible for a later retry.
- Never report success for a track until Apple Music import is positively confirmed.

### 7.2 Source and SMB failures

For a missing, unreadable, disconnected, or inaccessible `M:` source:

- Fail that track or, if the whole share is unavailable, fail the required source-access preflight.
- Do not substitute a Navidrome stream/download.
- Do not use a stale unrelated file with similar metadata.
- Continue other tracks only when their source files remain safely accessible.

### 7.3 Transcode failures

- Preserve diagnostic output in the run log/report.
- Do not place failed or partial outputs in Apple Music's import folder.
- Clean partial temporary outputs when safe, while retaining enough journal information for diagnosis/retry.

### 7.4 Apple Music failures

- If Apple Music cannot start, do not mark any queued track as imported.
- If managed-media copying is disabled or cannot be validated, stop before unsafe cleanup.
- If a batch is only partially imported, apply the partial-batch rules in Section 4.4.
- Never delete an unconfirmed import-folder copy.

---

## 8. Authentication and configuration

### 8.1 Navidrome authentication

- Use a dedicated Navidrome account or API credential suitable for unattended access.
- Store the credential in a local configuration file.
- The configuration file contains a readable credential and must therefore be protected using Windows file permissions.
- Restrict the file to the user's Windows account.
- Do not store the credential directly in source code.
- Do not print it in logs or reports.

The exact Navidrome authentication scheme and credential fields were not supplied. The implementation must verify what the user's Navidrome server supports and must not invent an API-token format.

### 8.2 Required configuration values

The implementation needs these values, but the captured interview did not provide exact strings for all of them:

- Navidrome server URL;
- Navidrome dedicated account/API credential fields;
- fixed playlist name;
- exact `M:` library root and any Navidrome-path-to-`M:` mapping rule;
- temporary workspace path;
- Apple Music automatic-import folder path;
- Apple Music managed-media folder path;
- transcoder/probe executable paths or discovery rule;
- exact batch wait duration within the user-specified 3–5 minute range;
- duration-match tolerance;
- metadata normalization/matching rules;
- manifest path;
- recovery-journal path;
- log/report path; and
- one-click shortcut location/name.

A Codex agent must obtain or discover these values safely. It must not fabricate them. Discovery must be read-only unless the user authorizes configuration changes.

### 8.3 Configuration validation

Before processing, validate at least:

- configuration file is present and readable by the intended account;
- credential is not exposed through permissive file permissions;
- Navidrome is reachable and authentication succeeds;
- exactly one playlist matches the configured name;
- `M:` and the configured source root are accessible;
- temporary directory can be created and has adequate free space;
- transcode/probe tools are available;
- Apple Music import and managed-media paths are valid;
- Apple Music's managed-copy behavior is enabled/validated; and
- manifest/journal storage is writable.

---

## 9. iPod and Apple Devices boundary

- The target previously recorded in the interview is a 32 GB third-generation iPod touch.
- The custom workflow prepares and imports music into Apple Music.
- The user manually presses **Sync** in Apple Devices.
- Do not use GUI automation to press Sync.
- Do not automatically remove music to make the collection fit.
- Do not automatically recompress ALAC to AAC or another lossy format to make it fit.
- If available capacity is insufficient, stop safely or report the capacity problem; never remediate it through deletion or compression.

The interview did not establish a reliable programmatic interface for reading iPod free space before the manual Apple Devices sync. The Codex agent must not claim that capacity preflight is implemented unless it can actually obtain trustworthy capacity data. Apple Devices' existing selection settings—whole library versus selected playlist—and the exact capacity-check mechanism remain external/unresolved.

---

## 10. Reporting and observability

Every run must produce a clear human-readable summary containing at least:

- configured playlist name;
- playlist snapshot size;
- already-confirmed tracks skipped;
- source files selected;
- copies completed and failed;
- transcodes completed, skipped, and failed;
- tracks submitted to Apple Music;
- imports positively confirmed;
- import-folder leftovers deleted after confirmation;
- unresolved import-folder files retained;
- ambiguous Apple Music matches;
- unsupported/unclassifiable source files;
- tracks left eligible for retry;
- temporary workspace cleanup outcome; and
- the next manual action: press Sync in Apple Devices when preparation is successful.

Logs must not expose the Navidrome password/token. The exact log format, rotation policy, and retention period were not specified.

---

## 11. Explicit non-goals and prohibitions

The implementation must not:

- reuse or edit the uploaded example converter;
- batch-convert the entire FLAC library;
- maintain a complete ALAC mirror of the whole library unless separately requested later;
- download audio through Navidrome;
- identify the playlist by internal ID;
- guess when the playlist name is absent or duplicated;
- re-read and mutate the active playlist snapshot mid-run;
- automatically replace previously imported tracks;
- automatically remove tracks that leave the Navidrome playlist;
- automatically delete Apple Music or iPod library tracks;
- use lossy compression;
- silently handle unsupported bit depth as 24-bit;
- infer import success from the presence or disappearance of a file in the import folder alone;
- delete unconfirmed import-folder files;
- retry unresolved Apple Music imports immediately in the same run;
- automate the final Apple Devices Sync button; or
- place credentials in source code or logs.

---

## 12. Acceptance criteria

### 12.1 Clean first incremental run after reconciliation

Given a fixed playlist containing tracks already reconciled plus several genuinely missing 16-bit and 24-bit FLACs:

- only missing tracks are selected;
- source files are copied from `M:` to temporary storage;
- transcoding begins for completed copies while later copies may continue;
- 16-bit inputs become 16-bit/44.1 kHz ALAC without dithering;
- 24-bit inputs become 16-bit/44.1 kHz ALAC with triangular dithering;
- metadata and embedded artwork survive;
- all successful ALACs are submitted to the Apple Music import folder as one batch;
- Apple Music is started if needed;
- one batch wait of 3–5 minutes occurs;
- each imported track is matched in the managed media folder;
- confirmed leftovers are removed from the import folder;
- manifest entries are committed only for confirmed imports;
- the temporary workspace is removed when no recovery state requires it; and
- the report tells the user to press Sync manually in Apple Devices.

### 12.2 Duplicate prevention

On the next run with the same playlist and no changes:

- no confirmed track is recopied, retranscoded, or resubmitted;
- the workflow reports that there are no missing tracks; and
- no Apple Music duplicate is created.

### 12.3 Playlist rename/missing/duplicate

- No exact name match: stop and report.
- Multiple exact name matches: stop and report.
- Never choose arbitrarily.

The interview did not define case sensitivity or Unicode normalization for playlist-name matching. This must be explicitly decided or exposed as configuration before coding the match.

### 12.4 Unsupported source

For a 32-bit or unclassifiable source:

- skip it;
- report it;
- do not create an output;
- do not assume a fallback bit depth; and
- continue other tracks.

### 12.5 Partial Apple Music import

When only some submitted tracks appear in managed media after the batch wait:

- confirmed tracks are recorded and their leftovers cleaned;
- unconfirmed files remain in the import folder;
- no immediate resubmission occurs;
- unresolved tracks remain recoverable; and
- the final report distinguishes confirmed and unresolved tracks.

### 12.6 Ambiguous managed-media match

When more than one plausible Apple Music file matches:

- do not guess;
- do not delete the import copy;
- do not mark the manifest entry confirmed; and
- report the ambiguity for review.

### 12.7 Interrupted run

After interruption during copy, transcode, submission, or verification:

- restart reads the durable journal;
- partial artifacts are not mistaken for completed artifacts;
- valid completed stages may resume;
- confirmed imports are not resubmitted; and
- no duplicate import is caused by recovery.

### 12.8 Source update and playlist removal

- A changed source FLAC for an already-confirmed track does not replace the Apple Music copy.
- A track removed from the Navidrome playlist remains in Apple Music and on the iPod.

---

## 13. Required implementation sequence for the Codex agent

1. Inspect the local environment and existing paths read-only.
2. Present every missing configuration value and unresolved matching rule; do not invent defaults.
3. Confirm the exact Navidrome API/authentication behavior against the user's installed server/version.
4. Confirm the path mapping from Navidrome track records to files under `M:`.
5. Confirm Apple Music import and managed-media locations and validate managed copying.
6. Design the manifest and journal schema around the confirmed identity and recovery requirements.
7. Implement one-time reconciliation separately from normal incremental sync.
8. Implement copy/transcode pipelining with batch-only Apple Music submission.
9. Implement positive import verification and conservative cleanup.
10. Add failure-isolation, restart, duplicate-prevention, and secret-redaction tests.
11. Test in a dry-run or non-destructive mode before placing real files into Apple Music's import folder.
12. Ask for explicit approval before the first live import if implementation work is requested.

---

## 14. Unresolved values and decisions—must not be assumed

These were not established in the captured interview:

1. Exact Navidrome server URL and version.
2. Exact Navidrome authentication protocol and credential fields.
3. Exact fixed playlist name.
4. Exact `M:` subroot and API-path-to-SMB-path mapping.
5. Case sensitivity and Unicode normalization for playlist-name matching.
6. Exact temporary, import, managed-media, manifest, journal, log, and shortcut paths.
7. Exact transcoder version/location and whether dependency installation is authorized.
8. Exact wait duration: the user specified a range of 3–5 minutes, not one value.
9. Exact duration tolerance and metadata normalization rules for matching.
10. Exact method for validating the integrity of resumed copied/transcoded artifacts.
11. Exact collision handling if the Apple Music import folder already contains a file with the same name.
12. Exact review interface for ambiguous first-time reconciliation matches.
13. Exact report format and log retention policy.
14. Exact concurrency limits for copying and transcoding.
15. Exact disk-space reserve for the temporary workspace.
16. Whether and how iPod free capacity can be read before the manual sync.
17. Existing Apple Devices selection configuration for what is synced to the iPod.
18. Whether dry-run mode, desktop notifications, or a visible progress UI are desired.

Until these are supplied or safely discovered, the implementation must expose them as explicit setup requirements rather than choosing values silently.

---

## 15. Source-reference behavior from the uploaded example

This section is evidence only; the script is not an implementation dependency.

The inspected example script:

- used `ffprobe` to read `bits_per_raw_sample`, sample format, sample rate, and channel count;
- accepted only reported 16-bit and 24-bit sources;
- used FFmpeg's ALAC encoder;
- resampled to 44.1 kHz and 16-bit;
- disabled dithering for 16-bit sources;
- used triangular dithering for 24-bit sources;
- copied input metadata;
- mapped embedded artwork and encoded it as attached JPEG artwork;
- wrote an iPod-compatible M4A container;
- created temporary partial outputs before final rename;
- preserved relative folder structure;
- skipped existing outputs;
- logged converted, skipped, and failed files; and
- skipped unsupported bit depths.

The new implementation may reproduce the relevant audio, metadata, artwork, and partial-output safety behavior, but must operate only on tracks selected by the Navidrome/manifest workflow and must not invoke the example script.
