# Engineering rules

- Preserve HARMOVUE branding, the music and video libraries, one playback service and two independent queues.
- Original media is read-only. Do not save tags back to files or add implicit deletion of user media. Fixtures and test profiles must be isolated: run every test switch with `LOCALMEDIA_DATA` pointing at a fresh folder.
- Use mature playback libraries; do not replace libmpv with a homemade decoder.
- Scripts take tool, cache, temp and output paths as parameters with repository-relative defaults (`.cache`, `artifacts`). They must run under Windows PowerShell 5.1 and PowerShell 7, never hard-code a personal drive or folder, never delete or overwrite existing output, and never package or touch `Data`.
- Visual quality, smooth core interaction and stable behavior are all acceptance requirements. Preserve the approved light/dark glass direction and keep layout, type hierarchy, spacing and control states consistent.
- Inspect the actual Windows application for UI changes, including normal/narrow windows, empty/loading/error states and keyboard focus. Include representative native screenshots; static mockups do not prove real playback or interaction.
- Keep cold-start, warm-path, backend PTS, PCM, physical audio and visible picture evidence separate. Compilation, assertions and synthetic traces do not replace real playback.
- Public source does not automatically clear bundled third-party binaries for release. Keep licenses, versions and source correspondence accurate. Do not commit personal paths, private diagnostics, credentials, media, Data, binaries or local maintenance archives.
- Releases are produced only by `tools/release.ps1` and follow `docs/RELEASING.md`: push the source commit and version tag, publish the verified Windows installer, the application source zip, SHA256 sums and dependency source access on GitHub Release, and verify the public downloads before marking the release complete.
