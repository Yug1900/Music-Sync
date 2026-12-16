# Music-Sync updates

For app changes, complete the full GitHub release workflow unless the user requests a narrower scope. For documentation or project instructions alone, commit and push without publishing a new app version.

1. Implement the change and test the affected behavior. Follow the [Windows build, test and signing instructions](native/README.md#build-and-test).
2. Check the latest GitHub release and tags. Bump the version in `native/Desktop/MusicSync.csproj` and add a dated entry to `CHANGELOG.md`. Use a patch bump for small fixes.
3. Build and test the versioned app. Commit the intended changes and push to `Yug1900/Music-Sync` on `main`. Confirm Windows CI passes for the release commit before publishing.
4. Package the self-contained Windows installer with bundled FFmpeg. Test in isolation, leaving the user's installation and music library untouched. Sign the installer with `native/SignRelease.cs` using the existing update key. Keep the private key out of Git and release assets.
5. Draft a GitHub release targeting the exact tested commit. Use the signer's version prefixed with `v` and include user-facing release notes. Upload `Music-Sync-Setup.exe` and `Music-Sync-Setup.exe.sig`. Verify both uploaded SHA-256 hashes against the local files and the installer hash against the signing output.
6. Publish as the latest stable release. Verify the public tag, commit, latest status and both assets. Report the release link, tests and any limitations.

If a required check or signing step fails, resolve it before publishing. If blocked, report what remains and leave any draft unpublished.
